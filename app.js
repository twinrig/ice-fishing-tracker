/* Ice Fishing Tournament Tracker – Supabase client
 * - Staff sign in with Supabase Auth; roles come from public.staff_roles.
 * - Gate / weigh writes go through an offline queue (localStorage) with client UUIDs.
 * - Staff stations get live updates via Supabase Realtime.
 * - Public viewers and the big screen poll the get_leaderboard RPC (small payload, version-aware).
 */
'use strict';

const CFG = window.IFT_CONFIG;
const sb = window.supabase.createClient(CFG.supabaseUrl, CFG.supabaseKey, {
  auth: { persistSession: true, autoRefreshToken: true, detectSessionInUrl: false }
});

// Two modes: Admin (everything; switching in needs the PIN) and Normal (registration, weigh-in incl. ticket edits,
// leaderboard, big screen, report issues). An admin account can use either; a normal account only Normal.
const ROLE_LABEL = { admin: 'Admin 🔒', normal: 'Normal' };
const ROLE_TABS = {
  admin: ['setup', 'participants', 'weighin', 'leaderboard', 'display', 'raffle', 'issues'],
  normal: ['participants', 'weighin', 'leaderboard', 'display'],
  public: ['leaderboard', 'display']
};
// Older cached roles (gate / weigh / screen) are Normal now.
function normalizeRoles(roles) { return [...new Set((roles || []).map(r => r === 'admin' ? 'admin' : 'normal'))]; }
function availableModes() { return S.roles.includes('admin') ? ['admin', 'normal'] : S.roles.includes('normal') ? ['normal'] : []; }
const LS = {
  get(k, d) { try { const v = localStorage.getItem(k); return v == null ? d : JSON.parse(v); } catch (e) { return d; } },
  set(k, v) { try { localStorage.setItem(k, JSON.stringify(v)); } catch (e) { console.warn('localStorage full?', e); } },
  del(k) { try { localStorage.removeItem(k); } catch (e) {} }
};

const S = {
  session: null, user: null, roles: [], role: 'public',
  tournaments: [], tid: null, t: null,
  species: [], configs: [], participants: [], catches: [], raffleWinners: [], raffleSales: null,
  online: navigator.onLine, channel: null, rtDown: false,
  currentParticipant: null, tab: null,
  board: { data: null, version: null, tid: null, timer: null, at: null },
  tkLimit: 50
};
const params = new URLSearchParams(location.search); // as loaded; use urlParam() for the live URL
const SCREEN_MODE = params.get('screen') === '1';
// Public leaderboard page (leaderboard only, no staff app): ?t=<id>&view=leaderboard, plus older shared links
// (?t=<id> on its own, or a #board=… hash). The full staff app keeps its screen in ?tab= instead.
const BOARD_MODE = !SCREEN_MODE && !params.has('tab') && (params.get('view') === 'leaderboard'
  || (params.has('t') && !params.has('view')) || (!params.has('view') && /(^#|&)board=/.test(location.hash)));
const KIOSK = SCREEN_MODE || BOARD_MODE; // read-only public pages: never load staff data or show staff controls
const TAB_NAMES = ['setup', 'participants', 'weighin', 'leaderboard', 'display', 'raffle', 'issues'];
function urlParam(k) { return new URLSearchParams(location.search).get(k); }
// The staff-app screen named in the URL (?tab=…; older full-app URLs used ?view=…).
function linkedView() {
  const v = urlParam('tab') || urlParam('view');
  if (TAB_NAMES.includes(v)) return v;
  return /(^#|&)board=/.test(location.hash) ? 'leaderboard' : null;
}
// Keep the tournament and screen in the address bar, so reloads and copied links land on the same screen.
function syncUrl() {
  const q = new URLSearchParams(location.search);
  if (S.tid) q.set('t', S.tid);
  if (BOARD_MODE) q.set('view', 'leaderboard');
  else if (S.tab && !SCREEN_MODE) { q.delete('view'); q.set('tab', S.tab); }
  const hash = S.tab === 'leaderboard' || KIOSK ? location.hash : '';
  const url = location.pathname + (q.toString() ? '?' + q.toString() : '') + hash;
  if (url !== location.pathname + location.search + location.hash) history.replaceState(null, '', url);
}

// ---------------------------------------------------------------- utils
function esc(s) { return String(s ?? '').replace(/[&<>"']/g, c => ({ '&': '&amp;', '<': '&lt;', '>': '&gt;', '"': '&quot;', "'": '&#39;' }[c])); }
function $(id) { return document.getElementById(id); }
function uuid() {
  if (crypto.randomUUID) return crypto.randomUUID();
  const b = crypto.getRandomValues(new Uint8Array(16));
  b[6] = (b[6] & 0x0f) | 0x40; b[8] = (b[8] & 0x3f) | 0x80;
  const h = [...b].map(x => x.toString(16).padStart(2, '0')).join('');
  return `${h.slice(0, 8)}-${h.slice(8, 12)}-${h.slice(12, 16)}-${h.slice(16, 20)}-${h.slice(20)}`;
}
async function hashUuid(text) { // deterministic UUID so re-imports are idempotent
  const d = new Uint8Array(await crypto.subtle.digest('SHA-256', new TextEncoder().encode(text))).slice(0, 16);
  d[6] = (d[6] & 0x0f) | 0x50; d[8] = (d[8] & 0x3f) | 0x80;
  const h = [...d].map(x => x.toString(16).padStart(2, '0')).join('');
  return `${h.slice(0, 8)}-${h.slice(8, 12)}-${h.slice(12, 16)}-${h.slice(16, 20)}-${h.slice(20)}`;
}
function formatLbs(lbs) { return `${(Number(lbs) || 0).toFixed(2)} lbs`; }
function round2(n) { return Math.round(Number(n) * 100) / 100; }
function msg(id, text, ok = true) { const el = $(id); if (!el) return; el.textContent = text; el.className = (el.className.replace(/text-(red|green)-\d+/g, '') + (ok ? ' text-green-700' : ' text-red-600')).trim(); }
function closeModal(id) { $(id)?.classList.add('hidden'); }
function openModal(id) { $(id)?.classList.remove('hidden'); }
function canReadData() { return S.roles.some(r => r === 'admin' || r === 'normal'); }
// Admin accounts always have gate/weigh/screen rights; admin-only rights need Admin mode (PIN-unlocked).
function hasRole(r) {
  if (r === 'admin') return S.roles.includes('admin') && S.role === 'admin';
  return S.roles.includes('admin') || S.roles.includes(r);
}
function parseCSV(text) {
  const rows = []; let row = [], cur = '', q = false;
  for (let i = 0; i < text.length; i++) {
    const c = text[i];
    if (q) {
      if (c === '"' && text[i + 1] === '"') { cur += '"'; i++; }
      else if (c === '"') q = false;
      else cur += c;
    } else if (c === '"') q = true;
    else if (c === ',') { row.push(cur.trim()); cur = ''; }
    else if (c === '\n' || c === '\r') {
      if (c === '\r' && text[i + 1] === '\n') i++;
      row.push(cur.trim()); cur = '';
      if (row.some(x => x !== '')) rows.push(row);
      row = [];
    } else cur += c;
  }
  row.push(cur.trim()); if (row.some(x => x !== '')) rows.push(row);
  return rows;
}
function toCSV(rows) {
  return rows.map(r => r.map(v => { const s = String(v ?? ''); return /[",\n\r]/.test(s) ? '"' + s.replace(/"/g, '""') + '"' : s; }).join(',')).join('\r\n');
}
function download(name, text) {
  const a = document.createElement('a');
  a.href = URL.createObjectURL(new Blob([text], { type: 'text/csv' }));
  a.download = name; document.body.appendChild(a); a.click(); a.remove();
  setTimeout(() => URL.revokeObjectURL(a.href), 1000);
}
function slug(s) { return String(s || 'tournament').toLowerCase().replace(/[^a-z0-9]+/g, '-').replace(/^-|-$/g, ''); }
function normCode(year, raw) {
  raw = String(raw || '').trim();
  if (raw.includes('_')) { const [y, n] = raw.split('_'); year = y; raw = n || ''; }
  raw = raw.replace(/\D/g, '');
  if (!year || !raw || Number(raw) === 0) return null;
  return `${year}_${raw.padStart(5, '0')}`;
}
function isNetErr(e) { return !!e && !e.code && /fetch|network|load failed|timeout|offline/i.test(e.message || String(e)); }
function isAuthErr(e) { return !!e && (e.code === 'PGRST301' || e.code === 'PGRST303' || /jwt/i.test(e.message || '')); }

// ---------------------------------------------------------------- online / queue
let Q = upgradeOps(LS.get('ift.queue', []));
let FAILED = upgradeOps(LS.get('ift.failed', []));
// Changes queued by an older version of the app (ounces, length, initials, check-in) are converted or dropped.
function upgradeOps(ops) {
  const out = [];
  for (const op of ops || []) {
    const strip = o => { if (!o) return o; delete o.length_in; delete o.staff_initials; delete o.check_in_status; delete o.checked_in_at; delete o.checked_in_by; return o; };
    if (op.table === 'catches' && op.kind === 'insert' && op.row && op.row.weight_oz != null && op.row.weight_lbs == null) {
      op.row.weight_lbs = Math.max(0.01, round2(op.row.weight_oz / 16)); delete op.row.weight_oz;
    }
    strip(op.row); strip(op.patch);
    if (op.kind === 'update' && (!op.patch || !Object.keys(op.patch).length)) continue; // check-in only update
    out.push(op);
  }
  return out;
}
let flushing = false;
function saveQueue() { LS.set('ift.queue', Q); LS.set('ift.failed', FAILED); renderConn(); }

function setOnline(v) { if (S.online !== v) { S.online = v; renderConn(); if (v) { flushQueue(); if (S.tid && canReadData()) loadTournamentData(); } } }
window.addEventListener('online', () => setOnline(true));
window.addEventListener('offline', () => setOnline(false));

function renderConn() {
  const on = S.online;
  $('netDot').className = 'w-2 h-2 rounded-full ' + (on ? 'bg-green-500' : 'bg-red-500');
  $('netText').textContent = on ? 'Online' : 'Offline – changes are saved on this device';
  $('netStatus').className = 'inline-flex items-center gap-1 px-2 py-1 rounded-full ' + (on ? 'bg-green-50 text-green-800' : 'bg-red-50 text-red-800');
  const pb = $('pendingBadge'), fb = $('failedBadge');
  pb.classList.toggle('hidden', !Q.length);
  pb.textContent = `${Q.length} waiting to sync` + (!S.session && Q.length ? ' (sign in)' : '');
  fb.classList.toggle('hidden', !FAILED.length);
  fb.textContent = `${FAILED.length} failed`;
}

function enqueue(op) {
  op.qid = uuid(); op.ts = Date.now(); op.tid = op.tid || S.tid;
  Q.push(op); saveQueue();
  applyLocal(op, true);
  flushQueue();
}

function applyLocal(op, pending) {
  if (op.tid !== S.tid) return;
  const arr = op.table === 'participants' ? S.participants : S.catches;
  if (op.kind === 'insert') {
    const i = arr.findIndex(x => x.id === op.row.id);
    const row = { ...op.row, _pending: pending };
    if (i >= 0) { if (arr[i]._pending || pending) arr[i] = { ...arr[i], ...row }; } else arr.push(row);
  } else if (op.kind === 'update') {
    const r = arr.find(x => x.id === op.id);
    if (r) Object.assign(r, op.patch, pending ? { _pending: true } : {});
  }
  saveCache(); refreshViews();
}

async function flushQueue(manual) {
  if (flushing) return;
  if (!S.session) { renderConn(); return; }
  flushing = true;
  let authRetry = 0;
  try {
    while (Q.length) {
      const op = Q[0];
      let res;
      try {
        if (op.kind === 'insert') {
          res = op.table === 'catches'
            ? await sb.from('catches').upsert(op.row, { onConflict: 'id', ignoreDuplicates: true }).select('id, status, ticket_no')
            : await sb.from(op.table).upsert(op.row, { onConflict: 'id', ignoreDuplicates: true });
          if (!res.error && op.table === 'catches' && res.data?.[0]) op.server = res.data[0];
        } else {
          res = await sb.from(op.table).update(op.patch).eq('id', op.id).select('id');
          if (!res.error && (!res.data || !res.data.length)) res = { error: { code: 'NOROWS', message: 'Not permitted, or the row does not exist' } };
        }
      } catch (e) { res = { error: { message: String(e) } }; }
      const e = res.error;
      if (!e) {
        Q.shift(); saveQueue();
        markSynced(op);
        if (!S.online) setOnline(true);
        continue;
      }
      if (isNetErr(e)) { setOnline(false); break; }
      if (isAuthErr(e) && authRetry++ < 1) { await sb.auth.refreshSession(); continue; }
      op.error = e.message || String(e); op.failedAt = Date.now();
      FAILED.push(op); Q.shift(); saveQueue();
      markSynced(op, true);
    }
  } finally {
    flushing = false; renderConn(); if (manual) renderQueue();
  }
}

function markSynced(op, failed) {
  if (op.tid !== S.tid) return;
  const arr = op.table === 'participants' ? S.participants : S.catches;
  const id = op.kind === 'insert' ? op.row.id : op.id;
  const r = arr.find(x => x.id === id);
  if (r) { if (failed) r._failed = true; if (op.server) Object.assign(r, op.server); if (!Q.some(q => (q.row?.id || q.id) === id)) delete r._pending; }
  saveCache(); refreshViews();
}

function openQueue() { renderQueue(); openModal('queueModal'); }
function describeOp(op) {
  if (op.table === 'participants' && op.kind === 'insert') return `New participant: ${op.row.display_name} ${op.row.participant_code || '(number pending)'}`;
  if (op.table === 'participants') return `Participant update (${Object.keys(op.patch).join(', ')})`;
  if (op.kind === 'insert') return `Weigh-in: ${formatLbs(op.row.weight_lbs)}`;
  const c = S.catches.find(x => x.id === op.id);
  return `Ticket ${c ? ticketLabel(c) : ''} ${op.patch.status === 'voided' ? 'void' : op.patch.status === 'active' ? 'restore' : 'edit'} (${Object.keys(op.patch).join(', ')})`;
}
function renderQueue() {
  const el = $('queueContent');
  const item = (op, f) => `<div class="border rounded p-2 ${f ? 'bg-red-50' : ''}">${esc(describeOp(op))}<div class="text-xs text-slate-500">${new Date(op.ts).toLocaleTimeString()}${f ? ' – ' + esc(op.error) : ''}</div></div>`;
  el.innerHTML = (Q.length ? `<div class="font-medium">Waiting (${Q.length})</div>` + Q.map(o => item(o)).join('') : '<div class="text-slate-500">Nothing waiting to sync.</div>')
    + (FAILED.length ? `<div class="font-medium mt-3">Failed (${FAILED.length})</div>` + FAILED.map(o => item(o, true)).join('') : '');
}
function retryFailed() { Q.push(...FAILED.map(o => { delete o.error; return o; })); FAILED = []; saveQueue(); flushQueue(true); }
function discardFailed() { if (!FAILED.length || !confirm('Discard failed changes? They will not be saved.')) return; FAILED = []; saveQueue(); renderQueue(); if (S.tid && canReadData()) loadTournamentData(); }

setInterval(() => { if (Q.length) flushQueue(); }, 15000);

// ---------------------------------------------------------------- auth
function openSignIn() { $('siMsg').textContent = ''; openModal('signInModal'); $('siEmail').focus(); }
async function signIn() {
  const email = $('siEmail').value.trim(), password = $('siPassword').value;
  if (!email || !password) return;
  $('siMsg').textContent = 'Signing in…';
  const { error } = await sb.auth.signInWithPassword({ email, password });
  if (error) { $('siMsg').textContent = error.message; return; }
  $('siPassword').value = '';
  closeModal('signInModal');
}
async function signOut() {
  if (Q.length && !confirm(`${Q.length} change(s) have not synced yet. They stay on this device and sync after the next sign-in. Sign out anyway?`)) return;
  if (S.role === 'admin') { try { await sb.rpc('lock_admin'); } catch (e) {} }
  clearAdminLocal();
  await sb.auth.signOut();
}
async function onSession(session) {
  S.session = session; S.user = session?.user || null;
  S.issues = null;
  if (S.user && !KIOSK) {
    const { data, error } = await sb.from('staff_roles').select('role, display_name').eq('user_id', S.user.id);
    if (!error) {
      S.roles = normalizeRoles(data.map(r => r.role)); LS.set('ift.roles.' + S.user.id, S.roles);
      S.staffName = data.find(r => r.display_name)?.display_name || ''; LS.set('ift.staffName.' + S.user.id, S.staffName);
    }
    else { S.roles = normalizeRoles(LS.get('ift.roles.' + S.user.id, [])); S.staffName = LS.get('ift.staffName.' + S.user.id, ''); }
  } else S.roles = [];
  await renderAuth();
  await loadTournamentList();
  if (S.session && !KIOSK) flushQueue();
}
async function renderAuth() {
  const signedIn = !!S.user;
  $('signInBtn').classList.toggle('hidden', signedIn || KIOSK);
  $('signOutBtn').classList.toggle('hidden', !signedIn);
  $('issueBtn').classList.toggle('hidden', !(signedIn && S.roles.length && !KIOSK)); // staff only; never on public pages
  $('userBadge').textContent = signedIn ? S.user.email + (S.roles.length ? '' : ' (no staff role yet)') : '';
  const rs = $('roleSelect');
  const roles = availableModes();
  rs.innerHTML = roles.map(r => `<option value="${r}">${ROLE_LABEL[r]}</option>`).join('');
  rs.classList.toggle('hidden', roles.length < 2); // only admin accounts get the Admin / Normal picker
  const saved = normalizeRoles([LS.get('ift.stationRole', null)].filter(Boolean))[0];
  let role = roles.includes(saved) ? saved : (roles[0] || 'public');
  // Admin mode survives a reload only while this sign-in's PIN unlock is still valid.
  if (role === 'admin' && !(await adminStillUnlocked())) role = firstWorkerRole(roles);
  if (roles.length) rs.value = role;
  // First render after page load: honour a shared link (?view=leaderboard / #board=…) if this mode can show it.
  // After a real sign-in/out, go to the new mode's home screen.
  const want = S.booted ? null : linkedView();
  S.booted = true;
  applyRole(role, true, want);
}
// Switching mode always opens that mode's home screen (every mode has the Leaderboard tab, so "keep the
// current tab" made the mode picker look like it did nothing).
function applyRole(role, silent, wantTab) {
  S.role = role || 'public';
  if (S.role === 'admin') { startAdminWatch(); loadIssues(true); } else { stopAdminWatch(); $('issuesBadge')?.classList.add('hidden'); }
  if ($('roleSelect').value !== S.role && [...$('roleSelect').options].some(o => o.value === S.role)) $('roleSelect').value = S.role;
  if (!silent && role !== 'public') LS.set('ift.stationRole', role);
  const allowed = ROLE_TABS[S.role] || ROLE_TABS.public;
  document.querySelectorAll('.tab-btn').forEach(b => b.classList.toggle('hidden', !allowed.includes(b.dataset.tab)));
  if (SCREEN_MODE) return showTab('display');
  if (BOARD_MODE) return showTab('leaderboard');
  showTab(allowed.includes(wantTab) ? wantTab : allowed[0]);
}

// ---- Admin PIN: switching INTO Admin mode needs the PIN (checked by the server, which then unlocks admin-only
// actions for this sign-in for up to 30 min, kept alive while in use). Leaving Admin mode or going idle locks it.
const ADMIN_IDLE_MIN = 10;
function firstWorkerRole(roles) { return roles.find(r => r !== 'admin') || 'public'; }
function adminKey() { return 'ift.adminUntil.' + (S.user?.id || ''); }
function clearAdminLocal() { LS.del(adminKey()); }
async function adminStillUnlocked() {
  if (!S.session) return false;
  if (!S.online) return LS.get(adminKey(), 0) > Date.now(); // offline reload: trust the last server answer until it expires
  const { data, error } = await sb.rpc('admin_unlock_status', { p_extend: false });
  if (error) return isNetErr(error) ? LS.get(adminKey(), 0) > Date.now() : false;
  if (data?.unlocked) LS.set(adminKey(), Date.parse(data.unlocked_until)); else clearAdminLocal();
  return !!data?.unlocked;
}
function requestRole(role) {
  if (role === S.role) return;
  if (role === 'admin') { $('roleSelect').value = S.role; return openAdminPin(); }
  if (S.role === 'admin') lockAdmin();
  applyRole(role);
}
function openAdminPin() {
  $('pinInput').value = ''; $('pinMsg').textContent = ''; $('pinGo').disabled = false;
  openModal('pinModal'); setTimeout(() => $('pinInput').focus(), 0);
}
function closeAdminPin() { closeModal('pinModal'); }
async function submitAdminPin() {
  const pin = $('pinInput').value.trim(); if (!pin) return;
  if (!S.online) return msg('pinMsg', 'Admin mode needs an internet connection to check the PIN.', false);
  $('pinGo').disabled = true; $('pinMsg').className = 'mt-2 text-sm'; $('pinMsg').textContent = 'Checking…';
  const { data, error } = await sb.rpc('verify_admin_pin', { p_pin: pin });
  $('pinGo').disabled = false; $('pinInput').value = '';
  if (error) return msg('pinMsg', isNetErr(error) ? 'Admin mode needs an internet connection to check the PIN.' : error.message, false);
  if (data?.ok) {
    LS.set(adminKey(), Date.parse(data.unlocked_until)); closeAdminPin();
    $('roleMsg').textContent = '';
    applyRole('admin');
    return;
  }
  const until = data?.locked_until ? new Date(data.locked_until).toLocaleTimeString([], { hour: 'numeric', minute: '2-digit' }) : '';
  const text = {
    wrong: `Wrong PIN. ${data.remaining} ${data.remaining === 1 ? 'try' : 'tries'} left before a 5-minute lockout.`,
    locked: `Too many wrong PINs. Try again after ${until}.`,
    no_pin: 'No admin PIN is set yet. Set it in Supabase: Table Editor → app_settings → admin_pin.',
    not_admin: 'This account is not an admin.',
    no_session: 'Please sign out and sign in again.'
  }[data?.reason] || 'Could not unlock admin mode.';
  msg('pinMsg', text, false);
  $('pinInput').focus();
}
function lockAdmin(reason) {
  clearAdminLocal();
  if (S.session) sb.rpc('lock_admin').then(() => {}, () => {});
  if (reason) $('roleMsg').textContent = reason;
}
function dropToWorkerMode(reason) {
  if (S.role !== 'admin') return;
  lockAdmin(reason);
  applyRole(firstWorkerRole(availableModes()));
}
let adminTimer = null, lastActivity = Date.now(), lastKeepAlive = 0;
['pointerdown', 'keydown', 'wheel', 'touchstart'].forEach(ev => document.addEventListener(ev, () => { lastActivity = Date.now(); }, { passive: true, capture: true }));
function startAdminWatch() {
  lastActivity = Date.now(); lastKeepAlive = Date.now();
  if (adminTimer) return;
  adminTimer = setInterval(checkAdminWatch, 30000);
}
function stopAdminWatch() { clearInterval(adminTimer); adminTimer = null; }
async function checkAdminWatch() {
  if (S.role !== 'admin') return stopAdminWatch();
  if (Date.now() - lastActivity > ADMIN_IDLE_MIN * 60000) return dropToWorkerMode(`Admin mode locked after ${ADMIN_IDLE_MIN} minutes without activity.`);
  if (Date.now() > LS.get(adminKey(), 0) && !S.online) return dropToWorkerMode('Admin mode expired.');
  if (S.online && Date.now() - lastKeepAlive > 4 * 60000) {
    lastKeepAlive = Date.now();
    const { data, error } = await sb.rpc('admin_unlock_status', { p_extend: true });
    if (!error && data) {
      if (data.unlocked) LS.set(adminKey(), Date.parse(data.unlocked_until));
      else dropToWorkerMode('Admin mode expired – enter the PIN again.');
    }
  }
}
document.addEventListener('visibilitychange', () => { if (!document.hidden && S.role === 'admin') { if (Date.now() - lastActivity > ADMIN_IDLE_MIN * 60000) dropToWorkerMode(`Admin mode locked after ${ADMIN_IDLE_MIN} minutes without activity.`); else checkAdminWatch(); } });
document.addEventListener('keydown', e => { if (e.key === 'Escape' && !$('pinModal').classList.contains('hidden')) closeAdminPin(); });

// ---------------------------------------------------------------- tournaments
async function loadTournamentList() {
  let list = [];
  if (S.roles.length) {
    const { data, error } = await sb.from('tournaments').select('id, name, year, status, public_visible').order('year', { ascending: false }).order('created_at', { ascending: false });
    if (!error) { list = data; LS.set('ift.tournaments', list); } else list = LS.get('ift.tournaments', []);
  } else {
    const { data, error } = await sb.rpc('list_public_tournaments');
    list = error ? LS.get('ift.publicTournaments', []) : data;
    if (!error) LS.set('ift.publicTournaments', list);
  }
  S.tournaments = list || [];
  const sel = $('tournamentSelect');
  sel.innerHTML = S.tournaments.length
    ? S.tournaments.map(t => `<option value="${t.id}">${esc(t.name)} (${t.year})${t.status === 'active' ? ' • live' : ''}</option>`).join('')
    : '<option value="">No tournaments yet</option>';
  // Keep the tournament already on screen (e.g. across sign-in), else the link's ?t=, else the last one picked here.
  const byId = id => id && S.tournaments.find(t => t.id === id);
  // A public page for a specific tournament never falls back to a different one: it shows "not available" instead.
  if (KIOSK && urlParam('t')) return selectTournament(urlParam('t'));
  const pick = byId(S.tid) || byId(urlParam('t')) || byId(LS.get('ift.tid', null))
    || S.tournaments.find(t => t.status === 'active') || S.tournaments[0];
  await selectTournament(pick ? pick.id : null);
}

async function selectTournament(tid) {
  S.tid = tid || null;
  $('tournamentSelect').value = S.tid || '';
  if (S.tid && !KIOSK) LS.set('ift.tid', S.tid); // a public link shouldn't change this laptop's remembered tournament
  syncUrl();
  S.board = { data: null, version: null, tid: S.tid, timer: S.board.timer, at: null, gen: S.board.gen };
  S.t = null; S.species = []; S.configs = []; S.participants = []; S.catches = [];
  if (S.tid && S.roles.length) {
    loadCache();
    await loadTournamentData();
    subscribeRealtime();
  } else {
    unsubscribeRealtime();
  }
  fillSetupForm(); refreshViews(); restartPolling(); updateHeaderImage();
}

function cacheKey() { return 'ift.cache2.' + S.tid; } // v2: decimal lbs, no check-in
function saveCache() {
  if (!S.tid || !S.t) return;
  LS.set(cacheKey(), { t: S.t, species: S.species, configs: S.configs,
    participants: S.participants.map(p => ({ ...p, _pending: undefined })), catches: S.catches.map(c => ({ ...c, _pending: undefined })), raffleWinners: S.raffleWinners || [], at: Date.now() });
}
function loadCache() {
  const c = LS.get(cacheKey(), null);
  if (!c) return;
  Object.assign(S, { t: c.t, species: c.species || [], configs: c.configs || [], participants: c.participants || [], catches: c.catches || [], raffleWinners: c.raffleWinners || [] });
  Q.filter(op => op.tid === S.tid).forEach(op => applyLocal(op, true));
}

async function fetchAll(table, tid) {
  const out = []; const size = 1000;
  for (let from = 0; ; from += size) {
    const { data, error } = await sb.from(table).select('*').eq('tournament_id', tid).order('created_at').range(from, from + size - 1);
    if (error) throw error;
    out.push(...data);
    if (data.length < size) return out;
  }
}

async function loadTournamentData() {
  const tid = S.tid; if (!tid) return;
  try {
    const [t, sp, cf] = await Promise.all([
      sb.from('tournaments').select('*').eq('id', tid).maybeSingle(),
      sb.from('species').select('*').eq('tournament_id', tid).order('sort_order').order('name'),
      sb.from('leaderboard_configs').select('*').eq('tournament_id', tid).order('sort_order').order('created_at')
    ]);
    if (!t.error && !t.data) { if (tid === S.tid) await forgetTournament(tid, true); return; } // deleted elsewhere
    for (const r of [t, sp, cf]) if (r.error) throw r.error;
    let parts = [], catches = [], raffleWinners = [];
    if (canReadData()) {
      const [pAll, cAll, rwRes] = await Promise.all([
        fetchAll('participants', tid),
        fetchAll('catches', tid),
        sb.from('raffle_winners').select('*').eq('tournament_id', tid).order('created_at', { ascending: false }).order('id', { ascending: false })
      ]);
      parts = pAll; catches = cAll; raffleWinners = rwRes.error ? [] : (rwRes.data || []);
      await loadRaffleSales(tid);
    }
    if (tid !== S.tid) return;
    Object.assign(S, { t: t.data, species: sp.data, configs: cf.data, participants: parts, catches, raffleWinners });
    Q.filter(op => op.tid === tid).forEach(op => applyLocal(op, true));
    saveCache(); setOnline(true);
    ensureCodePool(); updateHeaderImage();
  } catch (e) {
    if (isNetErr(e)) setOnline(false); else console.warn('Load failed:', e.message || e);
  }
  refreshViews();
}

// ---------------------------------------------------------------- realtime (staff only)
function unsubscribeRealtime() { if (S.channel) { sb.removeChannel(S.channel); S.channel = null; } $('liveStatus').textContent = ''; }
function subscribeRealtime() {
  unsubscribeRealtime();
  if (!S.tid || !canReadData() || !S.session) return;
  const tid = S.tid;
  const handler = table => payload => {
    if (tid !== S.tid) return;
    const arr = table === 'participants' ? S.participants : table === 'raffle_winners' ? S.raffleWinners : S.catches;
    if (payload.eventType === 'DELETE') {
      const i = arr.findIndex(x => x.id === payload.old.id); if (i >= 0) arr.splice(i, 1);
    } else {
      const row = payload.new; const i = arr.findIndex(x => x.id === row.id);
      const stillPending = Q.some(q => (q.row?.id || q.id) === row.id);
      if (i >= 0) arr[i] = { ...arr[i], ...row, _pending: stillPending || undefined }; else arr.push(row);
    }
    saveCache(); refreshViews();
  };
  S.channel = sb.channel('t-' + tid)
    .on('postgres_changes', { event: '*', schema: 'public', table: 'catches', filter: 'tournament_id=eq.' + tid }, handler('catches'))
    .on('postgres_changes', { event: '*', schema: 'public', table: 'participants', filter: 'tournament_id=eq.' + tid }, handler('participants'))
    .on('postgres_changes', { event: '*', schema: 'public', table: 'raffle_winners', filter: 'tournament_id=eq.' + tid }, handler('raffle_winners'))
    .on('postgres_changes', { event: 'DELETE', schema: 'public', table: 'tournaments' }, payload => { if (payload.old?.id) forgetTournament(payload.old.id); })
    .subscribe(status => {
      if (status === 'SUBSCRIBED') {
        $('liveStatus').textContent = '● Live updates on';
        if (S.rtDown) { S.rtDown = false; loadTournamentData(); } // catch up on anything missed
      } else if (['CHANNEL_ERROR', 'TIMED_OUT', 'CLOSED'].includes(status)) {
        S.rtDown = true; $('liveStatus').textContent = '○ Live updates reconnecting…';
      }
    });
}

// ---------------------------------------------------------------- tabs
function showTab(name) {
  S.tab = name;
  document.body.classList.toggle('lb-view', name === 'leaderboard');
  syncUrl();
  document.querySelectorAll('.tab').forEach(t => t.classList.add('hidden'));
  $('tab-' + name)?.classList.remove('hidden');
  document.querySelectorAll('.tab-btn').forEach(b => {
    const on = b.dataset.tab === name;
    b.classList.toggle('bg-blue-600', on); b.classList.toggle('text-white', on);
    b.classList.toggle('rounded-t', on); b.classList.toggle('text-slate-600', !on);
  });
  if (name !== 'display') stopDisplay();
  refreshViews(); restartPolling();
  if (name === 'participants') $('checkNum').focus();
  if (name === 'weighin') $('scanNum').focus();
  if (name === 'weighin' || name === 'setup') startHelperPoll(); else stopHelperPoll();
  if (name === 'display') startDisplay();
  if (name === 'issues') loadIssues();
}
function refreshViews() {
  const y = S.t?.year || '';
  $('checkYear').value = y; $('scanYear').value = y;
  populateSelects();
  if (S.tab === 'participants') renderParticipants();
  if (S.tab === 'weighin') renderRecentCatches();
  if (S.tab === 'leaderboard') renderLeaderboard();
  if (S.tab === 'display') renderDisplay();
  if (S.tab === 'raffle') renderRaffleAdmin();
}

// ---------------------------------------------------------------- leaderboard prizes
// tournaments.age_group_prizes = { "Overall": {count, prizes:[...]}, "<youth division>": {...}, "<species>": {...} }.
// Missing column / key = no prizes.
const PRIZE_DEFAULT = 'Prize Winner', PRIZE_MAX = 100, OVERALL_GROUP = 'Overall';
const PANFISH_SPECIES = new Set(['crappie', 'perch', 'bluegill']);
function parseSpeciesInput(raw) {
  const seen = new Set(), out = [];
  for (const s of String(raw || '').split(',').map(x => x.trim()).filter(Boolean)) {
    const k = s.toLowerCase(); if (!seen.has(k)) { seen.add(k); out.push(s); }
  }
  return out;
}
function defaultPrizes(divisions, species) {
  const out = {};
  out[OVERALL_GROUP] = { count: 20, prizes: ['$5,000', ...Array(19).fill(PRIZE_DEFAULT)] };
  for (const d of (divisions || [])) {
    const name = typeof d === 'string' ? d.trim() : String(d?.name || '').trim();
    if (!name || name.toLowerCase() === 'overall') continue;
    out[name] = { count: 15, prizes: ['$750', '$400', '$350', ...Array(12).fill(PRIZE_DEFAULT)] };
  }
  for (const s of (species || [])) {
    const name = String(s || '').trim();
    if (name && PANFISH_SPECIES.has(name.toLowerCase())) out[name] = { count: 1, prizes: [PRIZE_DEFAULT] };
  }
  return out;
}
function normPrizes(v) {
  const count = Math.max(0, Math.min(PRIZE_MAX, parseInt(v?.count, 10) || 0));
  const src = Array.isArray(v?.prizes) ? v.prizes : [];
  return { count, prizes: Array.from({ length: count }, (_, i) => (src[i] == null || String(src[i]).trim() === '' ? PRIZE_DEFAULT : String(src[i]))) };
}
function prizesFor(group, prizes) {
  if (!group || !prizes || typeof prizes !== 'object') return { count: 0, prizes: [] };
  return normPrizes(prizes[group]);
}
function prizeAt(p, rank) { return p && rank >= 1 && rank <= p.count ? (p.prizes[rank - 1] || PRIZE_DEFAULT) : ''; }
// Resize keeping existing custom text; new places default to "Prize Winner".
function resizePrizes(p, count) {
  count = Math.max(0, Math.min(PRIZE_MAX, parseInt(count, 10) || 0));
  const old = p?.prizes || [];
  return { count, prizes: Array.from({ length: count }, (_, i) => (old[i] == null || String(old[i]).trim() === '' ? PRIZE_DEFAULT : old[i])) };
}
function prizeGroupNames() {
  const seen = new Set(), out = [];
  const add = n => { const s = String(n || '').trim(); if (!s) return; const k = s.toLowerCase(); if (!seen.has(k)) { seen.add(k); out.push(s); } };
  add(OVERALL_GROUP);
  for (const d of readDivisionRows(true).list) add(d.name);
  for (const sp of parseSpeciesInput($('speciesList')?.value)) add(sp);
  return out;
}
const prizeDraft = {}; // group -> {count, prizes}; kept while editing Setup
function renderPrizeGroups(saved) {
  const box = $('prizeGroups'); if (!box) return;
  if (saved !== undefined) {
    for (const k of Object.keys(prizeDraft)) delete prizeDraft[k];
    for (const [k, v] of Object.entries(saved || {})) prizeDraft[k] = normPrizes(v);
  } else {
    readPrizeGroups(true);
  }
  box.innerHTML = prizeGroupNames().map(g => {
    const p = prizeDraft[g] || { count: 0, prizes: [] };
    const open = p.count > 0 ? ' open' : '';
    return `<details class="prize-group border rounded px-3 py-2"${open} data-group="${esc(g)}">
      <summary class="cursor-pointer text-sm font-medium flex flex-wrap items-center gap-2">${esc(g)}
        <span class="prize-summary text-xs font-normal text-slate-500">${p.count ? `${p.count} prize${p.count === 1 ? '' : 's'}` : 'no prizes'}</span></summary>
      <label class="text-xs flex items-center gap-2 mt-2">Prize count
        <input class="pz-count border rounded px-2 py-1 w-20" type="number" min="0" max="${PRIZE_MAX}" value="${p.count}" oninput="prizeCountChanged(this)"></label>
      <div class="pz-list grid grid-cols-1 sm:grid-cols-2 lg:grid-cols-3 gap-x-4 gap-y-1 mt-2">${prizeListHtml(p)}</div>
    </details>`;
  }).join('');
}
function prizeListHtml(p) {
  return p.prizes.map((t, i) => `<label class="text-xs flex items-center gap-2"><span class="w-14 shrink-0 text-slate-600">Prize ${i + 1}</span>
      <input class="pz-text border rounded px-2 py-1 flex-1 min-w-0" maxlength="80" value="${esc(t)}"></label>`).join('');
}
function prizeCountChanged(input) {
  const det = input.closest('.prize-group'), g = det.dataset.group;
  const cur = readPrizeGroup(det);
  const p = resizePrizes(cur, input.value);
  prizeDraft[g] = p;
  det.querySelector('.pz-list').innerHTML = prizeListHtml(p);
  det.querySelector('.prize-summary').textContent = p.count ? `${p.count} prize${p.count === 1 ? '' : 's'}` : 'no prizes';
  if (p.count > 0) det.open = true;
}
function readPrizeGroup(det) {
  const count = parseInt(det.querySelector('.pz-count').value, 10) || 0;
  return { count, prizes: [...det.querySelectorAll('.pz-text')].map(i => i.value) };
}
// Reads the editor. Returns { prizes: {group: {count, prizes}} } with lists sliced to count.
function readPrizeGroups(loose) {
  for (const det of document.querySelectorAll('#prizeGroups .prize-group')) prizeDraft[det.dataset.group] = readPrizeGroup(det);
  const out = {};
  for (const g of prizeGroupNames()) {
    const d = prizeDraft[g]; if (!d) continue;
    const count = Math.max(0, Math.min(PRIZE_MAX, parseInt(d.count, 10) || 0));
    if (!loose && (parseInt(d.count, 10) < 0)) return { error: `${g}: prize count can't be negative.` };
    if (count === 0) continue;
    out[g] = { count, prizes: Array.from({ length: count }, (_, i) => { const t = String(d.prizes[i] ?? '').trim(); return t || PRIZE_DEFAULT; }) };
  }
  return { prizes: out };
}

// ---------------------------------------------------------------- setup (admin)
function newTournamentForm() {
  S.editingNew = true;
  $('setupTitle').textContent = 'New Tournament';
  $('tName').value = ''; $('tYear').value = new Date().getFullYear(); $('tDate').value = '';
  $('tStatus').value = 'setup'; $('tPublic').checked = true;
  $('speciesList').value = 'Walleye, Perch, Pike, Crappie';
  renderDivisionRows(DEFAULT_DIVISIONS); // Overall is implicit (everyone); adults (18+) are only in Overall
  renderPrizeGroups(defaultPrizes(DEFAULT_DIVISIONS, parseSpeciesInput($('speciesList').value)));
  $('scrSpeed').value = 40; $('scrPause').value = 5; $('hdrUrl').value = ''; $('screenPreview').classList.add('hidden');
  $('setupMsg').textContent = ''; $('publicLinks').innerHTML = '';
  $('dangerZone').classList.add('hidden');
}
// ---- Youth divisions (age ranges). Overall is not a division: everyone is in it.
const DEFAULT_DIVISIONS = [{ name: 'Teenage 13 to 17', min: 13, max: 17 }, { name: 'Kids 12 & Under', min: null, max: 12 }];
function isOverallName(n) { return String(n || '').trim().toLowerCase() === 'overall'; }
// Ordered divisions for a tournament: [{name, min, max, suggested}]
function divisionsOf(t, suggest) {
  const names = t?.age_groups || [], ranges = t?.age_group_ranges || {};
  const list = names.map(n => ({ name: n, min: ranges[n]?.min ?? null, max: ranges[n]?.max ?? null, suggested: false }));
  if (suggest && !Object.keys(ranges).length) suggestRanges(list);
  return list;
}
// Guess ranges from names like "13 & Under", "14-18", "65+", "U12", "Adult" (only used when none are saved yet).
function suggestRanges(list) {
  for (const d of list) {
    const n = d.name.toLowerCase(); let m;
    if ((m = n.match(/(\d+)\s*(?:-|–|to)\s*(\d+)/))) { d.min = +m[1]; d.max = +m[2]; }
    else if ((m = n.match(/(\d+)\s*(?:&|and)?\s*(?:under|younger|below)/)) || (m = n.match(/(?:under|u)\s*(\d+)/))) d.max = +m[1];
    else if ((m = n.match(/(\d+)\s*(?:\+|&\s*(?:over|up|older)|and\s*(?:over|up|older)|plus)/))) d.min = +m[1];
    else continue;
    d.suggested = true;
  }
  for (const d of list.filter(d => d.min == null && d.max == null && /adult/i.test(d.name))) {
    const below = list.filter(x => x !== d && x.max != null).map(x => x.max), above = list.filter(x => x !== d && x.min != null && x.max == null).map(x => x.min);
    if (below.length) { d.min = Math.max(...below) + 1; if (above.length) d.max = Math.min(...above) - 1; d.suggested = true; }
  }
}
function renderDivisionRows(list) {
  $('divisionRows').innerHTML = list.map(d => `
    <div class="div-row flex flex-wrap gap-2 items-center">
      <input class="dv-name border rounded px-2 py-1 flex-1 min-w-[8rem]" value="${esc(d.name)}" placeholder="Youth division name, e.g. Kids 12 & Under">
      <label class="text-xs">Min <input class="dv-min border rounded px-2 py-1 w-16 ${d.suggested ? 'bg-amber-50' : ''}" type="number" min="0" max="120" value="${d.min ?? ''}"></label>
      <label class="text-xs">Max <input class="dv-max border rounded px-2 py-1 w-16 ${d.suggested ? 'bg-amber-50' : ''}" type="number" min="0" max="120" value="${d.max ?? ''}"></label>
      ${d.suggested ? '<span class="text-xs text-amber-700">suggested – check &amp; save</span>' : ''}
      <button type="button" onclick="this.closest('.div-row').remove(); checkDivisionRows(); renderPrizeGroups()" class="text-xs border px-2 py-1 rounded text-red-700">Remove</button>
    </div>`).join('');
  $('divisionRows').oninput = checkDivisionRows;
  $('divisionRows').onchange = () => renderPrizeGroups();
  checkDivisionRows();
}
function addDivisionRow() { const list = readDivisionRows(true).list; list.push({ name: '', min: null, max: null }); renderDivisionRows(list); renderPrizeGroups(); }
function readDivisionRows(loose) {
  const list = [...document.querySelectorAll('#divisionRows .div-row')].map(r => {
    const v = c => { const x = r.querySelector(c).value.trim(); return x === '' ? null : parseInt(x, 10); };
    return { name: r.querySelector('.dv-name').value.trim(), min: v('.dv-min'), max: v('.dv-max') };
  });
  if (loose) return { list };
  const named = list.filter(d => d.name);
  if (named.some(d => isOverallName(d.name))) return { error: 'Overall is automatic (everyone is in it) – remove it from the youth divisions.' };
  if (new Set(named.map(d => d.name.toLowerCase())).size !== named.length) return { error: 'Youth division names must be unique.' };
  const bad = named.find(d => d.min != null && d.max != null && d.min > d.max);
  if (bad) return { error: `${bad.name}: Min is greater than Max.` };
  return { list: named };
}
function checkDivisionRows() {
  const { list } = readDivisionRows(true); const w = [];
  const named = list.filter(d => d.name);
  if (named.some(d => isOverallName(d.name))) w.push('Overall is automatic (everyone is in it) – remove the "Overall" row.');
  const youth = named.filter(d => !isOverallName(d.name));
  youth.filter(d => d.min == null && d.max == null).forEach(d => w.push(`${d.name} has no age range, so nobody is placed there.`));
  for (let i = 0; i < youth.length; i++) for (let j = i + 1; j < youth.length; j++) {
    const a = youth[i], b = youth[j];
    if ((a.min != null || a.max != null) && (b.min != null || b.max != null) && (a.min ?? 0) <= (b.max ?? 999) && (b.min ?? 0) <= (a.max ?? 999))
      w.push(`${a.name} and ${b.name} overlap; the first one listed wins.`);
  }
  $('divisionWarn').textContent = w.join(' ');
}
// Mirrors private.division_for_age() so a laptop can show/print it before syncing.
function divisionForAge(t, age) {
  if (age == null || age === '' || isNaN(age)) return null;
  const d = divisionsOf(t).find(d => (d.min != null || d.max != null) && (d.min == null || age >= d.min) && (d.max == null || age <= d.max));
  return d ? d.name : null;
}
// Everybody is in Overall. Age/Divisions only cover some ages (e.g. 12 & Under, 13-17); anyone older than the
// oldest range is "Overall only" – that's normal, not an error.
function overallOnlyAge(t, age) {
  if (age == null) return false;
  const ds = divisionsOf(t).filter(d => d.min != null || d.max != null);
  return ds.length > 0 && ds.every(d => d.max != null) && age > Math.max(...ds.map(d => d.max));
}
// 'ok' (Overall + a youth division) | 'overall' (adult, Overall only) | 'noage' | 'nomatch' (an age no range covers)
function divisionState(p, t = S.t) {
  if (p.age_group) return 'ok';
  if (p.age == null) return 'noage';
  return overallOnlyAge(t, p.age) ? 'overall' : 'nomatch';
}
function needsDivisionFix(p) { const s = divisionState(p); return s === 'noage' || s === 'nomatch'; }
function divisionText(p) { return p.age_group ? `Overall + ${p.age_group}` : divisionState(p) === 'overall' ? 'Overall' : 'Overall (age missing)'; }
function divisionLabel(p) {
  const st = divisionState(p);
  if (st === 'overall') return '<span class="text-slate-600">Overall</span>';
  if (st === 'noage') return '<span class="text-red-700 font-medium">⚠ Age missing – needed to place kids in a youth division</span>';
  if (st === 'nomatch') return `<span class="text-red-700 font-medium">⚠ No youth division matches age ${p.age}</span>`;
  const unknown = S.t && !(S.t.age_groups || []).includes(p.age_group);
  return 'Overall + ' + esc(p.age_group) + (unknown ? ' <span class="text-xs bg-red-100 text-red-800 px-1 rounded">not in this tournament\'s youth divisions</span>' : '');
}
function holesText(p) { return p.hole_tickets === 2 ? 'Two hole ticket' : p.hole_tickets === 1 ? 'One hole ticket' : ''; }
function fillSetupForm() {
  $('dangerZone').classList.toggle('hidden', !(S.t && hasRole('admin')));
  if (S.t) $('dzName').textContent = S.t.name;
  if (!S.t) { if (!S.tid) newTournamentForm(); return; }
  S.editingNew = false;
  $('setupTitle').textContent = 'Tournament Setup – ' + S.t.name;
  $('tName').value = S.t.name; $('tYear').value = S.t.year; $('tDate').value = S.t.event_date || '';
  $('tStatus').value = S.t.status; $('tPublic').checked = !!S.t.public_visible;
  $('speciesList').value = S.species.map(s => s.name).join(', ');
  renderDivisionRows(divisionsOf(S.t, true));
  renderPrizeGroups(S.t.age_group_prizes || {});
  $('prizeWarn').textContent = 'age_group_prizes' in S.t ? '' : 'Prize settings need the age_group_prizes database update before they can be saved.';
  $('scrSpeed').value = S.t.screen_scroll_speed ?? 40; $('scrPause').value = S.t.screen_pause_seconds ?? 5; $('hdrUrl').value = S.t.header_image_url || '';
  const base = location.origin + location.pathname;
  $('screenPreview').href = `${base}?t=${S.t.id}&screen=1`; $('screenPreview').classList.remove('hidden');
  $('publicLinks').innerHTML = `Public leaderboard: <a class="text-blue-700 underline" href="${base}?t=${S.t.id}&view=leaderboard" target="_blank">${esc(base)}?t=${S.t.id}&amp;view=leaderboard</a><br>
    Big screen (TV, no sign-in): <a class="text-blue-700 underline" href="${base}?t=${S.t.id}&screen=1" target="_blank">${esc(base)}?t=${S.t.id}&amp;screen=1</a>`;
}
async function saveTournament() {
  if (!hasRole('admin')) return msg('setupMsg', 'Admin only', false);
  const year = parseInt($('tYear').value, 10);
  if (!year || year < 2020 || year > 2100) return msg('setupMsg', 'Year is required (2020–2100)', false);
  const row = {
    name: $('tName').value.trim() || 'Untitled', year, event_date: $('tDate').value || null,
    status: $('tStatus').value, public_visible: $('tPublic').checked,
  };
  const divs = readDivisionRows();
  if (divs.error) return msg('setupMsg', divs.error, false);
  row.age_groups = divs.list.map(d => d.name);
  row.age_group_ranges = Object.fromEntries(divs.list.map(d => [d.name, { min: d.min, max: d.max }]));
  const pz = readPrizeGroups();
  if (pz.error) return msg('setupMsg', pz.error, false);
  const prizesSupported = S.editingNew || !S.t || 'age_group_prizes' in S.t;
  if (prizesSupported) row.age_group_prizes = pz.prizes;
  const speciesNames = [...new Set($('speciesList').value.split(',').map(s => s.trim()).filter(Boolean))];
  msg('setupMsg', 'Saving…');
  let tid = S.editingNew ? null : S.tid;
  if (!tid) {
    const { data, error } = await sb.from('tournaments').insert(row).select().single();
    if (error) return msg('setupMsg', error.message, false);
    tid = data.id;
  } else {
    const { error } = await sb.from('tournaments').update(row).eq('id', tid);
    if (error) return msg('setupMsg', error.message, false);
  }
  // species diff
  const { data: existing, error: e1 } = await sb.from('species').select('*').eq('tournament_id', tid);
  if (e1) return msg('setupMsg', e1.message, false);
  const problems = [];
  for (const s of existing.filter(s => !speciesNames.includes(s.name))) {
    const { error } = await sb.from('species').delete().eq('id', s.id);
    if (error) problems.push(`${s.name} has weigh-ins and was kept`);
  }
  for (const [i, name] of speciesNames.entries()) {
    const ex = existing.find(s => s.name === name);
    const { error } = ex
      ? (ex.sort_order !== i ? await sb.from('species').update({ sort_order: i }).eq('id', ex.id) : { error: null })
      : await sb.from('species').insert({ tournament_id: tid, name, sort_order: i });
    if (error) problems.push(error.message);
  }
  S.editingNew = false;
  LS.set('ift.tid', tid);
  await loadTournamentList();
  await selectTournament(tid);
  msg('setupMsg', 'Tournament saved!' + (problems.length ? ' Note: ' + problems.join('; ') : ''), !problems.length);
}

async function saveScreenSettings() {
  if (!hasRole('admin')) return msg('screenMsg', 'Admin only', false);
  if (!S.t || S.editingNew) return msg('screenMsg', 'Save the tournament first.', false);
  const speed = parseInt($('scrSpeed').value, 10), pause = parseInt($('scrPause').value, 10), url = $('hdrUrl').value.trim() || null;
  if (!(speed >= 5 && speed <= 400)) return msg('screenMsg', 'Scroll speed must be 5–400 pixels per second.', false);
  if (!(pause >= 0 && pause <= 120)) return msg('screenMsg', 'Pause must be 0–120 seconds.', false);
  if (url && !/^(https:\/\/|assets\/)/i.test(url)) return msg('screenMsg', 'Header image URL must start with https:// or assets/', false);
  msg('screenMsg', 'Saving…');
  const { error } = await sb.from('tournaments').update({ screen_scroll_speed: speed, screen_pause_seconds: pause, header_image_url: url }).eq('id', S.tid);
  if (error) return msg('screenMsg', error.message, false);
  Object.assign(S.t, { screen_scroll_speed: speed, screen_pause_seconds: pause, header_image_url: url }); saveCache(); updateHeaderImage();
  msg('screenMsg', 'Saved – the big screen picks this up within about 15 seconds.');
}

// ---- Header graphic: the tournament's header_image_url, else assets/header.jpg / header.png, else the text title.
const HEADER_DEFAULTS = ['assets/header.jpg', 'assets/header.png'];
function updateHeaderImage() {
  const custom = S.t?.header_image_url || S.board.data?.tournament?.header_image_url || null;
  const list = [...new Set([custom, ...HEADER_DEFAULTS].filter(Boolean))], key = list.join('|');
  const img = $('headerImg'); if (!img || img.dataset.req === key) return;
  img.dataset.req = key;
  const show = ok => {
    $('headerBanner').classList.toggle('hidden', !ok); $('headerText').classList.toggle('hidden', ok);
    const tv = $('displayBanner'); if (tv) { tv.classList.toggle('hidden', !ok); if (ok) tv.src = img.src; }
  };
  let n = 0;
  img.onload = () => { if (img.dataset.req === key) show(true); };
  img.onerror = () => { if (img.dataset.req !== key) return; if (++n < list.length) img.src = list[n]; else show(false); };
  img.src = list[0];
}

// ---- Delete tournament (admin): typed-name confirmation, done server-side in one transaction.
function openDeleteTournament() {
  if (!S.t || !hasRole('admin')) return;
  if (!S.online) return msg('dzMsg', 'You need to be online to delete a tournament.', false);
  const n = (x, w) => `${x} ${w}${x === 1 ? '' : 's'}`;
  $('delName').textContent = S.t.name; $('delNameHint').textContent = S.t.name;
  $('delCounts').innerHTML = [n(S.participants.length, 'participant'), n(S.catches.length, 'weigh-in'),
    n(S.species.length, 'species').replace(/speciess/, 'species')].map(x => `<li>${esc(x)}</li>`).join('');
  $('delConfirm').value = ''; $('delMsg').textContent = ''; deleteConfirmChanged();
  S.deletingTid = S.t.id;
  openModal('deleteModal'); setTimeout(() => $('delConfirm').focus(), 0);
}
function closeDeleteTournament() { S.deletingTid = null; closeModal('deleteModal'); }
function deleteNameMatches() { return !!S.t && S.t.id === S.deletingTid && $('delConfirm').value.trim() === S.t.name.trim(); }
function deleteConfirmChanged() { $('delGo').disabled = !deleteNameMatches(); }
async function confirmDeleteTournament() {
  if (!deleteNameMatches()) return;
  const tid = S.t.id, typed = $('delConfirm').value.trim();
  $('delGo').disabled = true; $('delMsg').textContent = 'Deleting…';
  const { data, error } = await sb.rpc('delete_tournament', { p_tournament_id: tid, p_confirm_name: typed });
  if (error) { $('delMsg').textContent = error.message; deleteConfirmChanged(); return; }
  closeDeleteTournament();
  await forgetTournament(tid);
  msg('setupMsg', `Deleted "${data.name}" (${data.participants} participants, ${data.catches} weigh-ins).`);
}
document.addEventListener('keydown', e => { if (e.key === 'Escape' && !$('deleteModal').classList.contains('hidden')) closeDeleteTournament(); });
// Drop everything this laptop keeps for a tournament that no longer exists, then move to another one.
let forgetting = null;
async function forgetTournament(tid, purge = true) {
  if (forgetting === tid) return; forgetting = tid;
  try {
    if (!purge) { S.tournaments = S.tournaments.filter(t => t.id !== tid); if (S.tid === tid) S.tid = null; return await loadTournamentList(); }
    const dropped = Q.filter(op => op.tid === tid).length + FAILED.filter(op => op.tid === tid).length;
    Q = Q.filter(op => op.tid !== tid); FAILED = FAILED.filter(op => op.tid !== tid); saveQueue();
    LS.del('ift.cache2.' + tid); LS.del('ift.codes.' + tid);
    if (LS.get('ift.tid', null) === tid) LS.del('ift.tid');
    S.tournaments = S.tournaments.filter(t => t.id !== tid);
    if (S.tid === tid) {
      S.tid = null; S.t = null;
      const q = new URLSearchParams(location.search);
      if (q.get('t') === tid) { q.delete('t'); history.replaceState(null, '', location.pathname + (q.toString() ? '?' + q : '') + location.hash); }
    }
    if (BOARD_MODE || SCREEN_MODE) { // public pages: show a notice rather than silently jumping elsewhere
      S.board.data = { error: 'gone' }; refreshViews();
    } else await loadTournamentList();
    if (dropped) console.info(`Dropped ${dropped} unsynced change(s) for a deleted tournament.`);
  } finally { forgetting = null; }
}
async function tournamentStillExists(tid) {
  const { data, error } = await sb.from('tournaments').select('id').eq('id', tid).maybeSingle();
  return error ? true : !!data; // on errors assume it exists (offline etc.)
}

const FIRST_HEADERS = ['firstname', 'first', 'givenname', 'fname'], LAST_HEADERS = ['lastname', 'last', 'surname', 'familyname', 'lname'];
function normalizeHeader(x) { return String(x ?? '').toLowerCase().replace(/[^a-z]/g, ''); }
function headerIndex(headers, ...names) { return headers.findIndex(h => names.includes(h)); }
function readFile(input) {
  return new Promise((res, rej) => { const f = input.files[0]; if (!f) return rej(new Error('Please select a CSV file.')); const r = new FileReader(); r.onload = e => res(e.target.result); r.onerror = rej; r.readAsText(f); });
}

// ---- birth dates / ages
// "As of" date for ages: the tournament's event date, else today (local).
function asOfDate(t) {
  if (t?.event_date) return t.event_date;
  const d = new Date(); return `${d.getFullYear()}-${String(d.getMonth() + 1).padStart(2, '0')}-${String(d.getDate()).padStart(2, '0')}`;
}
function ageOn(birth, asOf) { // both 'YYYY-MM-DD'
  if (!birth || birth > asOf) return null;
  const [by, bm, bd] = birth.split('-').map(Number), [ay, am, ad] = asOf.split('-').map(Number);
  return ay - by - ((am < bm || (am === bm && ad < bd)) ? 1 : 0);
}
// Accepts YYYY-MM-DD (or / .), M/D/YYYY, MM/DD/YYYY, M/D/YY (US month-first). Returns {date} or {error}.
function parseBirthDate(raw, asOf) {
  const s = String(raw ?? '').trim(); if (!s) return { date: null };
  let y, m, d, k;
  if ((k = s.match(/^(\d{4})[-/.](\d{1,2})[-/.](\d{1,2})$/))) [y, m, d] = [+k[1], +k[2], +k[3]];
  else if ((k = s.match(/^(\d{1,2})[-/.](\d{1,2})[-/.](\d{4}|\d{2})$/))) {
    [m, d, y] = [+k[1], +k[2], +k[3]];
    if (k[3].length === 2) { // 2-digit year: newest century that doesn't put the birthday after the tournament date
      y += 2000;
      const iso = `${y}-${String(m).padStart(2, '0')}-${String(d).padStart(2, '0')}`;
      if (iso > asOf) y -= 100;
    }
  } else return { error: `"${s}" isn't a date format I recognize (use YYYY-MM-DD or M/D/YYYY)` };
  const dt = new Date(Date.UTC(y, m - 1, d));
  if (m < 1 || m > 12 || dt.getUTCFullYear() !== y || dt.getUTCMonth() !== m - 1 || dt.getUTCDate() !== d) return { error: `"${s}" isn't a real date` };
  const date = `${y}-${String(m).padStart(2, '0')}-${String(d).padStart(2, '0')}`;
  if (date > asOf) return { error: `birth date ${s} is after the tournament date` };
  if (ageOn(date, asOf) > 120) return { error: `birth date ${s} gives an age over 120` };
  return { date };
}

// Build an import plan (no network) so the admin sees ages, divisions and warnings before importing.
async function buildImportPlan(text, t, existing) {
  const rows = parseCSV(text);
  if (rows.length < 2) return { error: 'CSV appears empty or missing header.' };
  // Header matching: lower-case, letters only ("Ticket: Age" -> "ticketage"). Registration-system exports prefix
  // headers with the object, e.g. "Ticket: First Name" / "Order: Phone Number"; a leading "ticket"/"order" is dropped
  // only when the plain header doesn't match, so formats that work today keep working. Empty header columns are ignored.
  const h = rows[0].map(normalizeHeader);
  const bare = x => x.replace(/^(ticket|order)(?=[a-z])/, '');
  const find = (pred) => { let i = h.findIndex(x => x !== '' && pred(x)); if (i === -1) i = h.findIndex(x => x !== '' && bare(x) !== x && pred(bare(x))); return i; };
  const any = (...names) => find(x => names.includes(x));
  const bi = any('birthdate', 'dob', 'dateofbirth', 'birthday', 'bday', 'born');
  const fi = any('firstname', 'first', 'givenname', 'fname'), li = any('lastname', 'last', 'surname', 'familyname', 'lname');
  // A full-name column contains "name" but isn't a first/last-name column ("firstname"/"ticketlastname" contain "name" too).
  const isPart = x => x !== '' && (FIRST_HEADERS.includes(x) || LAST_HEADERS.includes(x) || ((bare(x) !== x) && (FIRST_HEADERS.includes(bare(x)) || LAST_HEADERS.includes(bare(x)))));
  const namePred = x => x.includes('name') && !isPart(x);
  let ni = h.findIndex((x, i) => x !== '' && i !== bi && namePred(x));
  if (ni === -1) ni = h.findIndex((x, i) => x !== '' && i !== bi && bare(x) !== x && namePred(bare(x)));
  const splitName = ni === -1 && (fi >= 0 || li >= 0);
  const yi = any('age', 'ageyears', 'years');
  const ai = find(x => x.includes('division') || x.includes('group')); // ignored: divisions are automatic
  const ei = any('email', 'emailaddress', 'mail'), pi = any('phone', 'phonenumber', 'cell', 'cellphone', 'mobile');
  const hi = find(x => /^(holetickets?|holes|numberofholes|holecount|tickettype|ticket|tickets|items?|itemname|ticketname|product|products)$/.test(x));
  const ci = any('id', 'code', 'participantid', 'participantcode', 'number'); // ignored: numbers are always assigned
  if (ni === -1 && !splitName) return { error: 'CSV must have a "name" column (or "first name" / "last name" columns).' };
  const asOf = asOfDate(t), seen = new Set(existing), plan = [];
  for (const [n, r] of rows.slice(1).entries()) {
    const first = splitName && fi >= 0 ? (r[fi] || '').trim() : '', last = splitName && li >= 0 ? (r[li] || '').trim() : '';
    const name = splitName ? [first, last].filter(Boolean).join(' ') : (r[ni] || '').trim();
    const item = { line: n + 2, name, warnings: [], status: 'new' };
    plan.push(item);
    if (!name) { item.status = 'skip'; item.warnings.push('no name – skipped'); continue; }
    // Test entries (e.g. "Test 1A"): first or last name starts with "Test". Skipped by default.
    const parts = splitName ? [first, last] : name.split(/\s+/);
    if (parts.some(x => /^test/i.test(x))) { item.test = true; item.status = 'skip'; item.warnings.push('looks like a test entry – skipped'); continue; }
    item.code = null; // participant numbers are always assigned by the server
    if (ci >= 0 && (r[ci] || '').trim()) item.ignoredId = r[ci].trim();
    item.email = ei >= 0 ? (r[ei] || '').trim() || null : null; item.phone = pi >= 0 ? (r[pi] || '').trim() || null : null;
    item.id = await hashUuid([t.id, name.toLowerCase(), (item.email || '').toLowerCase(), item.phone || '', item.code || ''].join('|'));
    if (seen.has(item.id)) { item.status = 'already'; item.warnings.push('already imported – skipped'); continue; }
    seen.add(item.id);
    item.ageRaw = yi >= 0 ? (r[yi] || '').trim() : '';
    item.birthRaw = bi >= 0 ? (r[bi] || '').trim() : '';
    const fileAge = /^\d{1,3}$/.test(item.ageRaw) && +item.ageRaw <= 120 ? +item.ageRaw : null;
    if (item.ageRaw && fileAge == null) item.warnings.push(`age "${item.ageRaw}" isn't a whole number 0–120 – ignored`);
    const b = parseBirthDate(item.birthRaw, asOf);
    if (b.error) item.warnings.push(b.error + (fileAge != null ? ' – using the age column' : ' – age left blank'));
    item.birth = b.date || null;
    const birthAge = item.birth ? ageOn(item.birth, asOf) : null;
    if (birthAge != null && fileAge != null && birthAge !== fileAge) {
      // The database derives age from a stored birth date, so keep the birth date out when the age column wins.
      item.warnings.push(`age column says ${fileAge}, birth date gives ${birthAge} on ${asOf} – using the age column (birth date not saved)`);
      item.birth = null;
    }
    item.age = fileAge ?? birthAge;
    if (!item.email) item.warnings.push('email missing');
    else if (!validEmail(item.email)) item.warnings.push(`email "${item.email}" doesn't look right`);
    if (!item.phone) item.warnings.push('phone missing');
    else if (!validPhone(item.phone)) item.warnings.push(`phone "${item.phone}" doesn't look right`);
    item.holesRaw = hi >= 0 ? (r[hi] || '').trim() : '';
    item.holes = parseHoles(item.holesRaw);
    if (item.holesRaw && item.holes == null) item.warnings.push(`hole tickets "${item.holesRaw}" isn't 1 or 2 – left blank`);
    item.division = divisionForAge(t, item.age);
    if (item.age == null && !item.birthRaw && !item.ageRaw) item.warnings.push('no age or birth date (Overall only until an age is added)');
    item.overallOnly = !item.division && overallOnlyAge(t, item.age);
    if (!item.division && !item.overallOnly && item.age != null) item.warnings.push(`no youth division matches age ${item.age}`);
  }
  return { plan, asOf, hasBirth: bi >= 0, hasAge: yi >= 0, idsIgnored: plan.filter(p => p.ignoredId).length, idHeader: ci >= 0 ? rows[0][ci] : null,
    divHeader: ai >= 0 && ai !== ni ? rows[0][ai] : null, noEmailCol: ei < 0, noPhoneCol: pi < 0 };
}

async function previewParticipantsCSV() {
  if (!S.t) return msg('importMsg', 'Save the tournament first.', false);
  let text; try { text = await readFile($('csvFile')); } catch (e) { return msg('importMsg', e.message, false); }
  const res = await buildImportPlan(text, S.t, S.participants.map(p => p.id));
  if (res.error) { cancelImport(); return msg('importMsg', res.error, false); }
  S.importPlan = res;
  const plan = res.plan, newRows = plan.filter(p => p.status === 'new'), warned = newRows.filter(p => p.warnings.length), tests = plan.filter(p => p.test);
  $('importMsg').textContent = '';
  $('importSummary').innerHTML = `${plan.length} rows • <b>${newRows.length} to import</b> • ${plan.length - newRows.length} skipped • `
    + `<span class="${warned.length ? 'text-amber-700 font-medium' : ''}">${warned.length} with warnings</span> • ages as of ${esc(res.asOf)}${S.t.event_date ? ' (event date)' : ' (today – no event date set)'}`
    + (res.idHeader ? `<div class="mt-1 text-slate-600">Note: the file's “${esc(res.idHeader)}” column is ignored${res.idsIgnored ? ` (${res.idsIgnored} value${res.idsIgnored === 1 ? '' : 's'})` : ''} – participant numbers are always assigned automatically.</div>` : '')
    + (res.divHeader ? `<div class="mt-1 text-slate-600">Note: the file's “${esc(res.divHeader)}” column is ignored – everyone is in Overall and kids are placed in their youth division from their age.</div>` : '')
    + (tests.length ? `<div class="mt-1 text-amber-700 font-medium">${tests.length} row${tests.length === 1 ? '' : 's'} look${tests.length === 1 ? 's' : ''} like a test entry (a name starts with “Test”) – skipped.</div>` : '')
    + (res.noEmailCol || res.noPhoneCol ? `<div class="mt-1 text-amber-700 font-medium">This file has no ${[res.noEmailCol && 'email', res.noPhoneCol && 'phone'].filter(Boolean).join(' or ')} column – email and phone are required for every angler.</div>` : '');
  $('importRows').innerHTML = plan.map(p => `<tr class="border-t ${p.status !== 'new' ? 'text-slate-400' : p.warnings.length ? 'bg-amber-50' : ''}">
      <td class="p-1">${p.line}</td><td class="p-1">${esc(p.name)}</td><td class="p-1">${esc(p.ageRaw || '')}</td><td class="p-1">${esc(p.birthRaw || '')}</td>
      <td class="p-1 font-medium">${p.age ?? ''}</td><td class="p-1">${p.division ? esc(p.division) : (p.status === 'new' ? (p.overallOnly ? '<span class="text-slate-500">Overall only</span>' : '<span class="text-red-700">—</span>') : '')}</td>
      <td class="p-1">${p.holes ?? ''}</td>
      <td class="p-1 ${p.status === 'new' ? 'text-amber-800' : ''}">${p.warnings.map(esc).join('; ')}</td></tr>`).join('');
  $('importGo').textContent = `Import ${newRows.length}`;
  $('importGo').disabled = !newRows.length;
  $('importPreview').classList.remove('hidden');
}
function csvChosen(quiet) {
  const f = $('csvFile').files[0], el = $('csvFileName');
  el.textContent = f ? `📄 ${f.name}` : 'No file chosen';
  el.className = 'font-medium truncate ' + (f ? 'text-slate-900' : 'text-slate-500');
  if (f && !quiet) previewParticipantsCSV(); else if (!f) cancelImport();
}
function setupFileDrop() {
  const z = $('csvDrop'); if (!z) return;
  const on = e => { e.preventDefault(); z.classList.add('ring-4', 'ring-blue-300', 'bg-blue-100'); };
  const off = () => z.classList.remove('ring-4', 'ring-blue-300', 'bg-blue-100');
  ['dragenter', 'dragover'].forEach(ev => z.addEventListener(ev, on));
  ['dragleave', 'dragend'].forEach(ev => z.addEventListener(ev, off));
  z.addEventListener('drop', e => {
    e.preventDefault(); off();
    const f = e.dataTransfer && e.dataTransfer.files && e.dataTransfer.files[0]; if (!f) return;
    if (!/\.csv$/i.test(f.name) && f.type && !/csv|text/.test(f.type)) return msg('importMsg', 'Please drop a .csv file.', false);
    const dt = new DataTransfer(); dt.items.add(f); $('csvFile').files = dt.files; csvChosen();
  });
}
document.addEventListener('DOMContentLoaded', setupFileDrop);
if (document.readyState !== 'loading') setupFileDrop();
function cancelImport() { S.importPlan = null; $('importPreview').classList.add('hidden'); $('importRows').innerHTML = ''; }

async function importParticipantsCSV() {
  const res = S.importPlan; if (!res) return;
  const source = $('csvSource').value;
  const out = res.plan.filter(p => p.status === 'new').map(p => ({ id: p.id, tournament_id: S.tid, display_name: p.name,
    age: p.age, birth_date: p.birth, age_group: p.division, age_group_override: false, hole_tickets: p.holes,
    email: p.email, phone: p.phone, participant_code: p.code, source }));
  if (!out.length) return msg('importMsg', 'Nothing new to import (already imported?).');
  msg('importMsg', `Importing ${out.length}…`);
  for (let i = 0; i < out.length; i += 200) {
    const { error } = await sb.from('participants').upsert(out.slice(i, i + 200), { onConflict: 'id', ignoreDuplicates: true });
    if (error) return msg('importMsg', `Stopped after ${i} rows: ${error.message}`, false);
  }
  $('csvFile').value = ''; csvChosen(true); cancelImport();
  await loadTournamentData();
  const missing = S.participants.filter(needsDivisionFix).length, noContact = out.filter(p => !p.email || !p.phone).length;
  msg('importMsg', `Imported ${out.length} participants.` + (missing ? ` ${missing} participant(s) have no age – they're flagged on the Participants tab.` : '')
    + (noContact ? ` ${noContact} imported without an email or phone – add them on the Participants tab.` : ''));
}

function exportParticipants() {
  const rows = [['id', 'name', 'age', 'birth_date', 'youth_division', 'hole_tickets', 'email', 'phone', 'source', 'created_at']]
    .concat(S.participants.slice().sort((a, b) => (a.participant_code || '').localeCompare(b.participant_code || ''))
      .map(p => [p.participant_code, p.display_name, p.age ?? '', p.birth_date ?? '', p.age_group ?? '', p.hole_tickets ?? '', p.email, p.phone, p.source, p.created_at]));
  download(`${slug(S.t?.name)}-participants.csv`, toCSV(rows));
}
function exportCatches() {
  const pById = Object.fromEntries(S.participants.map(p => [p.id, p])), sById = Object.fromEntries(S.species.map(s => [s.id, s]));
  const rows = [['ticket_no', 'ticket_code', 'ticket_id', 'id', 'name', 'youth_division', 'species', 'lbs', 'station', 'weighed_at', 'status', 'void_reason', 'note', 'last_changed_at']]
    .concat(S.catches.slice().sort((a, b) => (a.weighed_at || '').localeCompare(b.weighed_at || '')).map(c => {
      const p = pById[c.participant_id] || {};
      return [c.ticket_no, ticketCode(c), c.id, p.participant_code, p.display_name, p.age_group, sById[c.species_id]?.name, Number(c.weight_lbs).toFixed(2), c.station, c.weighed_at, c.status, c.void_reason, c.note, c.updated_at];
    }));
  download(`${slug(S.t?.name)}-weigh-ins.csv`, toCSV(rows));
}
function exportLeaderboard() {
  const data = currentBoards();
  const rows = [['board', 'section', 'rank', 'name', 'species', 'lbs', 'weighed_at', 'prize']];
  (data?.boards || []).forEach(b => boardSections(b).forEach(sec => {
    const pz = prizesFor(sec.name || b.title, data?.tournament?.age_group_prizes);
    sec.rows.forEach(r => rows.push([b.title, sec.name || '', r.rank, r.name, r.species, Number(r.lbs).toFixed(2), r.weighed_at || '', prizeAt(pz, r.rank)]));
  }));
  download(`${slug(S.t?.name || data?.tournament?.name)}-leaderboard.csv`, toCSV(rows));
}

// ---------------------------------------------------------------- gate
// Two-column species toggles (radio: exactly one). Used on weigh-in and the ticket edit form.
function renderSpeciesPicker(boxId, hiddenId, selectedId) {
  const box = $(boxId), hidden = $(hiddenId); if (!box || !hidden) return;
  const sel = selectedId || '';
  hidden.value = sel;
  if (!S.species.length) {
    box.innerHTML = '<p class="text-sm text-slate-500 col-span-2">No species set up for this tournament.</p>';
    return;
  }
  box.innerHTML = S.species.map((s, i) => {
    const on = s.id === sel;
    return `<button type="button" role="radio" aria-checked="${on}" data-species-id="${s.id}"
      tabindex="${on || (!sel && i === 0) ? 0 : -1}" class="species-btn">${esc(s.name)}</button>`;
  }).join('');
  if (!box._bound) {
    box._bound = true;
    box.addEventListener('click', e => {
      const btn = e.target.closest('[data-species-id]');
      if (btn && box.contains(btn)) selectSpecies(boxId, hiddenId, btn.dataset.speciesId, false);
    });
    box.addEventListener('keydown', e => speciesPickerKey(e, boxId, hiddenId));
  }
}
function selectSpecies(boxId, hiddenId, id, moveFocus) {
  const box = $(boxId), hidden = $(hiddenId); if (!box || !hidden) return;
  hidden.value = id || '';
  [...box.querySelectorAll('[data-species-id]')].forEach((b, i) => {
    const on = b.dataset.speciesId === hidden.value;
    b.setAttribute('aria-checked', on);
    b.tabIndex = on || (!hidden.value && i === 0) ? 0 : -1;
    if (moveFocus && on) b.focus();
  });
}
function speciesPickerKey(e, boxId, hiddenId) {
  const btns = [...($(boxId)?.querySelectorAll('[data-species-id]') || [])];
  if (!btns.length) return;
  const i = Math.max(0, btns.findIndex(b => b === document.activeElement || b.getAttribute('aria-checked') === 'true'));
  let n = i;
  if (e.key === 'ArrowRight' || e.key === 'ArrowDown') { e.preventDefault(); n = (i + 1) % btns.length; }
  else if (e.key === 'ArrowLeft' || e.key === 'ArrowUp') { e.preventDefault(); n = (i - 1 + btns.length) % btns.length; }
  else if (e.key === 'Home') { e.preventDefault(); n = 0; }
  else if (e.key === 'End') { e.preventDefault(); n = btns.length - 1; }
  else if (e.key === ' ' || e.key === 'Enter') { e.preventDefault(); selectSpecies(boxId, hiddenId, btns[i].dataset.speciesId, true); return; }
  else return;
  selectSpecies(boxId, hiddenId, btns[n].dataset.speciesId, true);
}
function populateSelects() {
  // Keep a pick only while the weigh-in form is already open (live refresh). A new lookup starts empty.
  const formOpen = $('weighForm') && !$('weighForm').classList.contains('hidden');
  renderSpeciesPicker('speciesPicker', 'species', formOpen ? $('species').value : '');
}

function codePoolKey() { return 'ift.codes.' + S.tid; }
async function ensureCodePool() {
  if (!S.tid || !hasRole('normal') || !S.online || !S.session) return;
  const used = new Set(S.participants.map(p => p.participant_code));
  let pool = LS.get(codePoolKey(), []).filter(c => !used.has(c));
  if (pool.length < 10) {
    const { data, error } = await sb.rpc('reserve_participant_codes', { p_tournament_id: S.tid, p_count: 25 });
    if (!error && data) pool = pool.concat(data);
  }
  LS.set(codePoolKey(), pool);
  $('codePoolInfo').textContent = pool.length ? `${pool.length} badge numbers reserved on this laptop for offline walk-ups.` : '';
}
function takeCode() {
  const pool = LS.get(codePoolKey(), []);
  const used = new Set(S.participants.map(p => p.participant_code));
  let code = null;
  while (pool.length && !code) { const c = pool.shift(); if (!used.has(c)) code = c; }
  LS.set(codePoolKey(), pool);
  return code;
}

function openWalkup() { openParticipantModal(null); }
function openParticipantModal(id) {
  if (!S.t) return alert('Select or create a tournament first');
  const p = id ? S.participants.find(x => x.id === id) : null;
  S.editingParticipant = p ? p.id : null;
  populateSelects();
  $('pmTitle').textContent = p ? `Edit ${p.participant_code || 'participant'}` : 'New Walk-up';
  $('pmSave').textContent = p ? 'Save' : 'Create + Print Card';
  $('wName').value = p?.display_name || ''; $('wYears').value = p?.age ?? ''; $('wBirth').value = p?.birth_date || '';
  $('wYears').disabled = !!p?.birth_date;
  $('wEmail').value = p?.email || ''; $('wPhone').value = p?.phone || '';
  if ($('wNotes')) $('wNotes').value = p?.notes || '';
  document.querySelectorAll('input[name="wHoles"]').forEach(r => { r.checked = String(p?.hole_tickets ?? '') === r.value; });
  $('wMsg').textContent = '';
  updateDivisionPreview(); openModal('modal'); $('wName').focus();
}
function validEmail(v) { return /^[^\s@,;]+@[^\s@,;]+\.[^\s@,;]{2,}$/.test(String(v || '').trim()); }
function validPhone(v) { const d = String(v || '').replace(/\D/g, ''); return d.length >= 7 && d.length <= 15; }
function parseHoles(v) {
  const t = String(v ?? '').trim().toLowerCase(); if (!t) return null;
  if (/^(1|one|single|1[\s-]*holes?|one[\s-]*holes?)( ticket)?$/.test(t)) return 1;
  if (/^(2|two|double|2[\s-]*holes?|two[\s-]*holes?)( ticket)?$/.test(t)) return 2;
  return null;
}
function readAge(v) { v = String(v ?? '').trim(); return /^\d{1,3}$/.test(v) && +v <= 120 ? parseInt(v, 10) : null; }
function birthChanged() {
  const b = $('wBirth').value;
  $('wYears').disabled = !!b;
  if (b) { const a = ageOn(b, asOfDate(S.t)); $('wYears').value = a ?? ''; }
  updateDivisionPreview();
}
function updateDivisionPreview() {
  const el = $('wDivPreview'); if (!el) return;
  const age = readAge($('wYears').value), d = divisionForAge(S.t, age);
  el.innerHTML = d ? `<span class="text-green-700">Overall + ${esc(d)}</span>`
    : overallOnlyAge(S.t, age) ? '<span class="text-slate-600">Overall (adult)</span>'
    : `<span class="text-red-700">${age == null ? 'Enter an age or birth date – kids are placed in their youth division automatically' : '⚠ No youth division matches age ' + age}</span>`;
}
function saveParticipantModal() {
  const bad = (text, field) => { $('wMsg').textContent = text; field?.focus(); };
  const name = $('wName').value.trim(); if (!name) return bad('Enter the full name.', $('wName'));
  const birth = $('wBirth').value || null;
  if (birth && (birth > asOfDate(S.t) || ageOn(birth, asOfDate(S.t)) > 120)) return bad('That birth date is after the tournament date or more than 120 years ago.', $('wBirth'));
  const yearsRaw = $('wYears').value.trim(), age = birth ? ageOn(birth, asOfDate(S.t)) : readAge(yearsRaw);
  if (!birth && !yearsRaw) return bad('Enter the age (or birth date).', $('wYears'));
  if (!birth && age == null) return bad('Age must be a whole number from 0 to 120.', $('wYears'));
  const email = $('wEmail').value.trim(), phone = $('wPhone').value.trim();
  if (!email) return bad('Email is required.', $('wEmail'));
  if (!validEmail(email)) return bad('That email doesn\'t look right (e.g. name@example.com).', $('wEmail'));
  if (!phone) return bad('Phone number is required.', $('wPhone'));
  if (!validPhone(phone)) return bad('Enter a phone number with at least 7 digits.', $('wPhone'));
  const holes = document.querySelector('input[name="wHoles"]:checked')?.value;
  if (!holes) return bad('Choose a one hole or two hole ticket.');
  const notes = ($('wNotes')?.value || '').trim() || null;
  const fields = { display_name: name, age, birth_date: birth, age_group: divisionForAge(S.t, age), age_group_override: false,
    email, phone, hole_tickets: Number(holes), notes };
  closeModal('modal');
  if (S.editingParticipant) {
    const editedId = S.editingParticipant;
    enqueue({ kind: 'update', table: 'participants', id: editedId, patch: fields });
    if (S.currentParticipant?.id === editedId) {
      S.currentParticipant = S.participants.find(x => x.id === editedId) || S.currentParticipant;
      renderCurrentParticipantInfo();
    }
    return;
  }
  const row = { id: uuid(), tournament_id: S.tid, participant_code: takeCode(), ...fields, source: 'walkup', created_at: new Date().toISOString() };
  enqueue({ kind: 'insert', table: 'participants', row });
  if (row.participant_code) printParticipantCard(row);
  else alert('Saved. No reserved badge number was available on this laptop, so the number will be assigned when it syncs. Print the card from the list after that.');
  ensureCodePool();
}

function renderParticipants() {
  const el = $('participantList'); if (!el) return;
  if (!canReadData()) { el.innerHTML = '<p class="text-slate-500">Sign in with a staff account.</p>'; return; }
  const f = $('partFilter').value.trim().toLowerCase();
  const list = S.participants.filter(p => f === '!' ? needsDivisionFix(p) : !f || p.display_name.toLowerCase().includes(f) || (p.participant_code || '').includes(f))
    .sort((a, b) => (a.participant_code || 'z').localeCompare(b.participant_code || 'z'));
  const noDiv = S.participants.filter(needsDivisionFix).length, adults = S.participants.filter(p => divisionState(p) === 'overall').length;
  const noContact = S.participants.filter(p => !p.email || !p.phone).length;
  const holes = n => S.participants.filter(p => p.hole_tickets === n).length;
  const raffleTotal = S.participants.reduce((sum, p) => sum + (Number(p.raffle_tickets) || 0), 0);
  $('partCount').innerHTML = `${S.participants.length} registered` + (adults ? ` • ${adults} adult${adults === 1 ? '' : 's'} (Overall only)` : '')
    + (holes(1) || holes(2) ? ` • ${holes(1)} one-hole / ${holes(2)} two-hole` : '')
    + (raffleSalesText() ? ` • ${raffleSalesText()}` : '')
    + (noDiv ? ` • <button class="text-red-700 underline" onclick="$('partFilter').value='!';renderParticipants()">${noDiv} need an age</button>` : '')
    + (noContact ? ` • <span class="text-amber-700">${noContact} missing email/phone</span>` : '');
  el.innerHTML = list.slice(0, 300).map(p => `
    <div class="flex justify-between items-center border rounded p-3 ${p._failed ? 'border-red-400' : ''}">
      <div>
        <div class="font-medium">${esc(p.display_name)} ${Number(p.raffle_tickets) > 0 ? `<span class="ml-1 text-xs bg-blue-100 text-blue-800 px-2 py-0.5 rounded-full font-semibold">${Number(p.raffle_tickets)} raffle</span>` : ''} ${p._pending ? '<span class="text-xs text-amber-700">(not synced)</span>' : ''}</div>
        <div class="text-sm text-slate-500">ID: ${esc(p.participant_code || 'pending')} • Age ${p.age ?? '—'} • ${divisionLabel(p)} • ${p.hole_tickets ? holesText(p) : '<span class="text-amber-700">ticket type not set</span>'}${!p.email || !p.phone ? ` • <span class="text-amber-700">⚠ missing ${[!p.email && 'email', !p.phone && 'phone'].filter(Boolean).join(' & ')}</span>` : ''}</div>
        ${p.notes ? `<div class="text-xs text-slate-500 mt-0.5">Note: ${esc(p.notes)}</div>` : ''}
      </div>
      <div class="flex gap-2">
        <button onclick="openParticipantModal('${p.id}')" class="text-sm px-3 py-1 bg-slate-200 rounded">Edit</button>
        <button onclick="openRaffleModal('${p.id}')" class="text-sm px-3 py-1 bg-amber-100 hover:bg-amber-200 text-amber-900 rounded font-medium" ${p.participant_code ? '' : 'disabled'}>Raffle</button>
        <button onclick="printParticipantCardById('${p.id}')" class="text-sm px-3 py-1 bg-blue-100 rounded" ${p.participant_code ? '' : 'disabled'}>Print Card</button>
      </div>
    </div>`).join('') + (list.length > 300 ? `<p class="text-xs text-slate-500">Showing 300 of ${list.length}. Use the filter.</p>` : '')
    || '<p class="text-slate-500">No participants yet. Add a walk-up or import a CSV.</p>';
}
function findParticipant() {
  const code = normCode(S.t?.year, $('checkNum').value);
  if (!code) return msg('findResult', 'Enter a participant number', false);
  const p = S.participants.find(x => x.participant_code === code);
  if (!p) return msg('findResult', 'Not found: ' + code, false);
  msg('findResult', `Found: ${p.display_name} (${divisionText(p)})`);
  $('partFilter').value = code; renderParticipants();
  $('checkNum').value = '';
  printParticipantCard(p);
}

// ---------------------------------------------------------------- printing
function showPrintPreview(html) { $('printPreviewContent').innerHTML = html; $('printArea').innerHTML = html; openModal('printPreviewModal'); }
function doPrint() {
  const card = !!document.querySelector('#printArea .print-card');
  if (card) anglerCardPageCss(true);
  try { window.print(); } catch (e) { alert('Print dialog blocked. Use the browser menu to print.'); }
  if (card && !S.keepTicketPage) anglerCardPageCss(false);
}
function printParticipantCardById(id) { const p = S.participants.find(x => x.id === id); if (p?.participant_code) printParticipantCard(p); }
// The full badge code as stored (e.g. "2026_00042"), like desktop BadgeData.NumberText.
function anglerNumberText(code) {
  const c = String(code || '').trim();
  return c || 'pending';
}
// Age group · holes line, like desktop BadgeData.GroupText(): youth division or "Adult" (Overall only), plus "1 Hole" / "2 Holes".
function anglerGroupText(p) {
  const bits = [];
  if (p.age_group) bits.push(String(p.age_group).trim());
  else if (divisionState(p) === 'overall') bits.push('Adult');
  if (p.hole_tickets === 1) bits.push('1 Hole');
  else if (p.hole_tickets === 2) bits.push('2 Holes');
  if (Number(p.raffle_tickets) > 0) bits.push(`${Number(p.raffle_tickets)} Raffle`);
  return bits.filter(Boolean).join(' · ');
}
function anglerCardHtml(p) {
  return `<div class="print-card"><div class="ac-body">
      <div class="ac-name">${esc(p.display_name)}</div>
      ${anglerGroupText(p) ? `<div class="ac-group">${esc(anglerGroupText(p))}</div>` : ''}
      <svg class="ac-bc" data-code="${esc(p.participant_code || '')}"></svg>
      <div class="ac-num">${esc(anglerNumberText(p.participant_code))}</div>
    </div></div>`;
}
// Crisp black-and-white vector stubbed raffle ticket icon (thermal monochrome, matches desktop BadgeRenderer.DrawRaffleIcon).
function raffleTicketIconSvg() {
  return `<svg class="rf-icon" viewBox="0 0 68 44" xmlns="http://www.w3.org/2000/svg" aria-hidden="true">
    <path d="M8,3 L60,3 Q65,3 65,8 L65,14 A8,8 0 0,0 65,30 L65,36 Q65,41 60,41 L8,41 Q3,41 3,36 L3,30 A8,8 0 0,0 3,14 L3,8 Q3,3 8,3 Z" fill="none" stroke="#000" stroke-width="3.6" stroke-linejoin="round"/>
    <line x1="46" y1="6" x2="46" y2="38" stroke="#000" stroke-width="2.6" stroke-dasharray="4.5,3.5"/>
    <polygon points="26,10 29.3,17.2 37.2,18.2 31.4,23.6 32.9,31.4 26,27.6 19.1,31.4 20.6,23.6 14.8,18.2 22.7,17.2" fill="#000"/>
  </svg>`;
}
function formatRaffleTimestamp(iso) {
  const when = iso ? new Date(iso) : new Date();
  return when.toLocaleString('en-US', { month: 'short', day: 'numeric', year: 'numeric', hour: 'numeric', minute: '2-digit', timeZone: 'America/Chicago', timeZoneName: 'short' });
}
function raffleTicketHtml(p, purchasedAt) {
  return `<div class="print-card raffle-card"><div class="ac-body">
      <div class="rf-top">${raffleTicketIconSvg()}<div class="ac-name">${esc(p.display_name)}</div></div>
      <svg class="ac-bc" data-code="${esc(p.participant_code || '')}"></svg>
      <div class="rf-foot"><span class="rf-num">${esc(anglerNumberText(p.participant_code))}</span> &bull; ${esc(formatRaffleTimestamp(purchasedAt))}</div>
    </div></div>`;
}
function renderCardBarcodes() {
  document.querySelectorAll('#printPreviewContent .ac-bc, #printArea .ac-bc').forEach(svg => {
    const code = svg.dataset.code || '';
    if (!code) return;
    try { JsBarcode(svg, code, { format: 'CODE128', width: 2, height: 60, margin: 0, displayValue: false }); } catch (e) {}
  });
  fitAnglerCardNames();
}
function printParticipantCard(p) {
  showPrintPreview(anglerCardHtml(p));
  setTimeout(renderCardBarcodes, 30);
}
function printRafflePurchase(p, quantity, purchasedAt) {
  const labels = [];
  for (let i = 0; i < quantity; i++) labels.push(raffleTicketHtml(p, purchasedAt));
  labels.push(anglerCardHtml(p));
  showPrintPreview(labels.join(''));
  setTimeout(renderCardBarcodes, 30);
}
// Long names, group lines, and raffle footers shrink to fit the 59 mm content width.
function fitAnglerCardNames() {
  document.querySelectorAll('#printPreviewContent .ac-name, #printArea .ac-name, #printPreviewContent .ac-group, #printArea .ac-group, #printPreviewContent .rf-foot, #printArea .rf-foot').forEach(el => {
    el.style.fontSize = '';
    const isRaffleName = el.classList.contains('ac-name') && el.closest('.raffle-card');
    const pt = el.classList.contains('rf-foot') ? 7.8 : el.classList.contains('ac-group') ? 9 : isRaffleName ? 13.5 : 15;
    const body = el.closest('.ac-body') || el.parentElement;
    const max = isRaffleName ? (body.clientWidth - 30) : body.clientWidth;
    if (max > 0 && el.scrollWidth > max) el.style.fontSize = (pt * max / el.scrollWidth * 0.96) + 'pt';
  });
}
// Page size 62 × 29 mm only while angler/raffle tickets print.
function anglerCardPageCss(on) {
  let pg = $('ticketPageCss');
  if (!pg) { pg = document.createElement('style'); pg.id = 'ticketPageCss'; document.head.appendChild(pg); }
  if (!on) { pg.textContent = ''; return; }
  const multi = document.querySelectorAll('#printArea .print-card').length > 1;
  const boxRule = multi
    ? 'html, body, #printArea { width: 62mm; height: auto; overflow: visible; }'
    : 'html, body, #printArea { width: 62mm; height: 29mm; overflow: hidden; }';
  const hide = '@media print { html, body { background: #fff !important; margin: 0 !important; padding: 0 !important; } body > *:not(#printArea) { display: none !important; } #printArea { position: static !important; margin: 0; padding: 0; } ' + boxRule + ' }';
  pg.textContent = '@page { size: 62mm 29mm; margin: 0; } ' + hide;
}

// Raffle pricing (same formula as private.raffle_price_dollars and desktop RafflePricing):
// 1 for $20, 3 for $40, 10 for $100; bundles are applied within one purchase, and a custom quantity
// never costs more than a larger bundle (e.g. 2 = $40, 4 = $60, 7..9 = $100).
const RAFFLE_PRICE_NOTE = '1 for $20 · 3 for $40 · 10 for $100';
function rafflePriceDollars(q) {
  q = Math.floor(Number(q));
  if (!(q >= 1)) return 0;
  const tens = Math.floor(q / 10), rem = q % 10;
  return tens * 100 + Math.min(100, Math.floor(rem / 3) * 40 + (rem % 3) * 20);
}
function raffleDollarsText(d) { return '$' + Number(d || 0).toLocaleString('en-US'); }
// Total raffle sales for the tournament (staff only; raffle_purchases is not readable by the public).
async function loadRaffleSales(tid = S.tid) {
  if (!tid || !canReadData()) { S.raffleSales = null; return; }
  try {
    const rows = [];
    for (let from = 0; ; from += 1000) { // raffle_purchases has purchased_at, not created_at
      const { data, error } = await sb.from('raffle_purchases').select('quantity, amount_dollars').eq('tournament_id', tid).order('purchased_at').range(from, from + 999);
      if (error) throw error;
      rows.push(...data);
      if (data.length < 1000) break;
    }
    if (tid !== S.tid) return;
    S.raffleSales = { tickets: rows.reduce((n, r) => n + (Number(r.quantity) || 0), 0),
      dollars: rows.reduce((n, r) => n + (r.amount_dollars != null ? Number(r.amount_dollars) : rafflePriceDollars(r.quantity)), 0) };
  } catch (e) { /* keep the last known totals */ }
}
function raffleSalesText() {
  const tickets = S.participants.reduce((sum, p) => sum + (Number(p.raffle_tickets) || 0), 0);
  if (!tickets && !S.raffleSales?.tickets) return '';
  const n = S.raffleSales ? S.raffleSales.tickets : tickets;
  return n + ' raffle ticket' + (n === 1 ? '' : 's') + ' sold' + (S.raffleSales ? ' · ' + raffleDollarsText(S.raffleSales.dollars) : '');
}

// ---- Raffle ticket purchase modal (Participants tab)
function openRaffleModal(id) {
  const p = S.participants.find(x => x.id === id);
  if (!p || !p.participant_code) return;
  S.raffleParticipantId = id;
  const cur = Number(p.raffle_tickets) || 0;
  $('rfModalTitle').textContent = 'Purchase Raffle Tickets – ' + p.display_name;
  $('rfModalInfo').textContent = `Badge: ${p.participant_code} • Current raffle tickets: ${cur}`;
  $('rfQty').value = '1';
  $('rfModalMsg').textContent = '';
  $('rfBuyBtn').disabled = false;
  updateRaffleSummary();
  openModal('raffleModal');
  setTimeout(() => { $('rfQty').focus(); $('rfQty').select(); }, 0);
}
function closeRaffleModal() { S.raffleParticipantId = null; closeModal('raffleModal'); }
function setRaffleQty(n) { $('rfQty').value = String(n); updateRaffleSummary(); $('rfQty').focus(); }
function updateRaffleSummary() {
  const p = S.participants.find(x => x.id === S.raffleParticipantId);
  const q = parseInt($('rfQty').value, 10);
  const cur = Number(p?.raffle_tickets) || 0;
  if (Number.isInteger(q) && q >= 1 && q <= 500) {
    const price = rafflePriceDollars(q);
    $('rfModalSummary').textContent = `${q} raffle ticket${q === 1 ? '' : 's'} = ${raffleDollarsText(price)}. Prints ${q} raffle ticket${q === 1 ? '' : 's'} + 1 updated angler ticket (new total: ${cur + q} Raffle).`;
    $('rfBuyBtn').textContent = `Buy & Print ${q} Ticket${q === 1 ? '' : 's'} (${raffleDollarsText(price)})`;
    $('rfBuyBtn').disabled = false;
  } else {
    $('rfModalSummary').textContent = 'Enter a whole number between 1 and 500.';
    $('rfBuyBtn').textContent = 'Buy & Print';
    $('rfBuyBtn').disabled = true;
  }
}
async function submitRafflePurchase() {
  const p = S.participants.find(x => x.id === S.raffleParticipantId);
  if (!p) return;
  const q = parseInt($('rfQty').value, 10);
  if (!Number.isInteger(q) || q < 1 || q > 500) return msg('rfModalMsg', 'Enter a whole number between 1 and 500.', false);
  if (!S.online) return msg('rfModalMsg', 'Raffle purchases need an internet connection so counts stay synced across stations.', false);
  $('rfBuyBtn').disabled = true;
  msg('rfModalMsg', 'Saving purchase…');
  const { data, error } = await sb.rpc('purchase_raffle_tickets', { p_participant_id: p.id, p_quantity: q });
  $('rfBuyBtn').disabled = false;
  if (error) return msg('rfModalMsg', isNetErr(error) ? 'Network error – try again when online.' : error.message, false);
  p.raffle_tickets = Number(data?.raffle_tickets ?? ((Number(p.raffle_tickets) || 0) + q));
  const purchasedAt = data?.purchased_at || new Date().toISOString();
  saveCache();
  renderParticipants();
  closeRaffleModal();
  printRafflePurchase(p, q, purchasedAt);
  loadRaffleSales().then(() => { if (S.tab === 'participants') renderParticipants(); });
}
document.addEventListener('keydown', e => { if (e.key === 'Escape' && !$('raffleModal')?.classList.contains('hidden')) closeRaffleModal(); });
// Weigh ticket: default is 62×85 mm DK-22205 continuous (see @page in printWeighTicketBrowser).
// Ticket format is per-device (localStorage). 'dk11209' is the 62×29 mm die-cut portrait layout.
function ticketFormat() { return LS.get('ift.ticketFormat', 'dk22205') === 'dk11209' ? 'dk11209' : 'dk22205'; }
function setTicketFormat(v) {
  LS.set('ift.ticketFormat', v === 'dk11209' ? 'dk11209' : 'dk22205');
  if ($('ticketFormat')) $('ticketFormat').value = ticketFormat();
}
// Same shape as desktop CentralTime.FormatShort: "Dec 2, 8:42 PM" (no year).
function formatShortWeighTime(d) {
  const when = d ? new Date(d) : new Date();
  if (isNaN(when.getTime())) return '';
  return when.toLocaleString('en-US', { month: 'short', day: 'numeric', hour: 'numeric', minute: '2-digit' });
}
function weighTicketHtml(p, c, { reprint = false, weigher = '', test = false } = {}) {
  if (ticketFormat() === 'dk11209') return weighTicketHtmlDk11209(p, c, { reprint, weigher, test });
  const sp = S.species.find(s => s.id === c.species_id)?.name || (test ? 'TEST' : '');
  const when = c.weighed_at ? new Date(c.weighed_at) : new Date();
  const dt = when.toLocaleDateString(undefined, { month: 'short', day: 'numeric', year: 'numeric' }) + ' ' +
    when.toLocaleTimeString(undefined, { hour: 'numeric', minute: '2-digit' });
  const by = [c.station && 'Station ' + c.station, weigher && 'Weighed by ' + weigher].filter(Boolean).join(' • ');
  return `<div class="print-ticket">
      <img src="assets/logo-ice-fish-fest.jpg" alt="" class="tk-logo">
      <div class="tk-event">${esc(S.t?.name || 'Ice Fish Fest')}</div>
      <div class="tk-title">${test ? 'TEST PRINT' : 'WEIGH TICKET'}${!test && reprint ? ' – REPRINT' : ''}</div>
      <div class="tk-name">${esc(p.display_name)}</div>
      <div class="tk-badge tk-angler-no">${esc(p.participant_code || 'pending')}</div>
      ${p.age_group ? `<div class="tk-badge">${esc(p.age_group)}</div>` : ''}
      <div class="tk-species">${esc(sp)}</div>
      <div class="tk-weight">${formatLbs(c.weight_lbs)}</div>
      <div class="tk-when">${esc(dt)}</div>
      ${by ? `<div class="tk-by">${esc(by)}</div>` : ''}
      ${c.status === 'voided' ? '<div class="tk-void">VOIDED – does not count</div>' : ''}
    </div>`;
}
function weighTicketHtmlDk11209(p, c, { test = false } = {}) {
  const sp = S.species.find(s => s.id === c.species_id)?.name || (test ? 'TEST' : '');
  const no = test ? 'TEST' : (p.participant_code || 'pending');
  const voided = c.status === 'voided'
    ? '<div class="tk-void">VOIDED</div>' : '';
  return `<div class="print-ticket print-ticket-dk11209">
      <div class="tk-portrait">
        <img src="assets/logo-ice-fish-fest.jpg" alt="" class="tk-logo">
        ${voided}
        <div class="tk-name tk-fit">${esc(p.display_name || '')}</div>
        <div class="tk-species tk-fit">${esc(sp)}</div>
        <div class="tk-weight tk-fit">${esc(formatLbs(c.weight_lbs))}</div>
        <div class="tk-no tk-fit">${esc(no)}</div>
        <div class="tk-when tk-fit">${esc(formatShortWeighTime(c.weighed_at))}</div>
      </div>
    </div>`;
}
// Shrink DK-11209 fields to the 23 mm column (condense slightly, then drop point size).
// Names wrap only at spaces (max 3 lines), matching desktop RenderDk11209.
function fitDk11209Ticket(root) {
  const portrait = root && root.querySelector('.tk-portrait');
  if (!portrait) return;
  function fitWrapped(el, maxLines) {
    if (!el) return;
    const cs = getComputedStyle(el);
    const max = el.clientWidth;
    const start = parseFloat(cs.fontSize);
    if (!max || !start) return;
    const words = (el.textContent || '').trim().split(/\s+/).filter(Boolean);
    function measureWidth(text, sizePx) {
      const span = document.createElement('span');
      span.style.cssText = 'position:absolute;left:-9999px;top:0;white-space:nowrap;font-weight:' + cs.fontWeight +
        ';font-size:' + sizePx + 'px;font-family:' + cs.fontFamily;
      span.textContent = text;
      document.body.appendChild(span);
      const w = span.getBoundingClientRect().width;
      span.remove();
      return w;
    }
    function wrap(sizePx, scaleX) {
      const lines = [];
      let line = '';
      const fits = (s) => measureWidth(s, sizePx) * scaleX <= max + 0.5;
      for (const w of words) {
        const trial = line ? (line + ' ' + w) : w;
        if (!line || fits(trial)) line = trial;
        else { lines.push(line); line = w; }
      }
      if (line) lines.push(line);
      const tooWide = lines.some((l) => !fits(l));
      return { lines: lines.length ? lines : [''], tooWide };
    }
    let size = start, scaleX = 1, result = wrap(size, 1);
    if (result.tooWide || result.lines.length > maxLines) { scaleX = 0.78; result = wrap(size, scaleX); }
    const min = Math.max(7, start * 0.45);
    while ((result.tooWide || result.lines.length > maxLines) && size > min) {
      size -= 0.4;
      result = wrap(size, 0.78);
      scaleX = 0.78;
    }
    if (result.lines.length > maxLines) result = { lines: [(el.textContent || '').trim()], tooWide: true };
    el.style.fontSize = size + 'px';
    el.textContent = '';
    result.lines.slice(0, maxLines).forEach((line) => {
      const div = document.createElement('div');
      div.className = 'tk-name-line';
      div.textContent = line;
      const need = max / Math.max(1, measureWidth(line, size));
      if (need < 0.999) {
        div.style.transformOrigin = 'center top';
        div.style.transform = 'scaleX(' + Math.min(1, Math.max(need, 0.5)) + ')';
      }
      el.appendChild(div);
    });
  }
  fitWrapped(portrait.querySelector('.tk-name'), 3);
  fitWrapped(portrait.querySelector('.tk-species'), 2);
  portrait.querySelectorAll('.tk-fit:not(.tk-name):not(.tk-species)').forEach((el) => {

    const max = el.clientWidth;
    if (!max) return;
    el.style.transform = '';
    el.style.transformOrigin = 'center top';
    el.style.fontSize = '';
    el.style.whiteSpace = 'nowrap';
    const start = parseFloat(getComputedStyle(el).fontSize);
    if (!start) return;
    if (el.scrollWidth > max) {
      const need = max / el.scrollWidth;
      if (need >= 0.78) { el.style.transform = 'scaleX(' + need + ')'; return; }
      el.style.transform = 'scaleX(0.78)';
    }
    let size = start;
    const min = Math.max(7, start * 0.45);
    while (el.scrollWidth * 0.78 > max + 0.5 && size > min) {
      size -= 0.4;
      el.style.fontSize = size + 'px';
    }
  });
  // Keep the 62 mm portrait on one label if a long voided ticket still overflows.
  let guard = 0;
  while (portrait.scrollHeight > portrait.clientHeight + 1 && guard++ < 25) {
    portrait.querySelectorAll('.tk-logo, .tk-void, .tk-fit, .tk-name-line').forEach((el) => {
      if (el.classList.contains('tk-logo')) {
        const w = parseFloat(getComputedStyle(el).width) || el.clientWidth;
        if (w) el.style.width = (w * 0.96) + 'px';
        el.style.marginBottom = '0.7mm';
      } else {
        const fs = parseFloat(getComputedStyle(el).fontSize);
        if (fs) el.style.fontSize = (fs * 0.96) + 'px';
        if (el.classList.contains('tk-void') || el.classList.contains('tk-fit')) el.style.marginBottom = '0.7mm';
      }
    });
  }
}
function autoPrintOn() { return LS.get('ift.autoPrint', true) !== false; }
function setAutoPrint(on) { LS.set('ift.autoPrint', !!on); }
function usePrintHelper() { return LS.get('ift.usePrintHelper', true) !== false; }
function setUsePrintHelper(on) {
  LS.set('ift.usePrintHelper', !!on);
  if ($('usePrintHelper')) $('usePrintHelper').checked = !!on;
  helperStatus(true);
}
function helperUrl() { return (CFG.printHelperUrl || 'http://127.0.0.1:17777').replace(/\/$/, ''); }
function shortPrinterName(s) {
  return String(s || '').replace(/^Brother\s+/i, '').replace(/\s+Printer$/i, '').trim() || s || 'printer';
}
function updatePrinterStatus() {
  // Same read-only status on Weigh-in and on Setup → Printer.
  for (const id of ['printerStatus', 'printerStatusSetup']) updatePrinterStatusEl($(id));
}
function updatePrinterStatusEl(el) {
  if (!el) return;
  if (!usePrintHelper()) { el.textContent = 'Using browser print'; el.className = 'text-slate-600'; return; }
  const st = S.helper && S.helper.status;
  if (!S.helper) { el.textContent = 'Checking printer…'; el.className = 'text-slate-600'; return; }
  if (!st || !st.ok) { el.textContent = 'Using browser print'; el.className = 'text-slate-600'; return; }
  if (st.mode === 'direct') {
    if (!st.printer_found) {
      el.textContent = 'Printer not found: ' + (st.direct_target || st.printer || '');
      el.className = 'text-amber-700';
      return;
    }
    const name = shortPrinterName(st.direct_model || st.printer) || 'QL';
    el.textContent = 'Printer: ' + name + ' (direct) ready';
    el.className = 'text-green-700';
    return;
  }
  if (!st.sumatra_found) { el.textContent = 'SumatraPDF not found — open 127.0.0.1:17777/status'; el.className = 'text-amber-700'; return; }
  if (!st.printer_found) { el.textContent = 'Printer not found: ' + (st.printer || ''); el.className = 'text-amber-700'; return; }
  el.textContent = 'Printer: ' + shortPrinterName(st.printer) + ' ready';
  el.className = 'text-green-700';
}
async function helperStatus(force) {
  if (!usePrintHelper()) { S.helper = { at: Date.now(), status: null }; updatePrinterStatus(); return null; }
  if (!force && S.helper && (Date.now() - S.helper.at < 15000)) { updatePrinterStatus(); return S.helper.status; }
  try {
    const r = await fetch(helperUrl() + '/status', { method: 'GET', cache: 'no-store' });
    if (!r.ok) throw new Error('status ' + r.status);
    S.helper = { at: Date.now(), status: await r.json() };
  } catch (e) {
    S.helper = { at: Date.now(), status: null };
  }
  updatePrinterStatus();
  return S.helper.status;
}
function startHelperPoll() {
  stopHelperPoll();
  helperStatus(true);
  S.helperTimer = setInterval(() => helperStatus(false), 20000);
}
function stopHelperPoll() { if (S.helperTimer) { clearInterval(S.helperTimer); S.helperTimer = null; } }

async function ticketLogoDataUrl() {
  if (ticketLogoDataUrl.cache) return ticketLogoDataUrl.cache;
  try {
    const img = new Image();
    img.crossOrigin = 'anonymous';
    img.src = 'assets/logo-ice-fish-fest.jpg';
    await img.decode();
    // Printed at 34 x 17 mm; 300 dpi is enough and keeps the PDF small.
    const w = Math.round(34 / 25.4 * 300), h = Math.round(17 / 25.4 * 300);
    const cnv = document.createElement('canvas');
    cnv.width = w; cnv.height = h;
    const ctx = cnv.getContext('2d');
    ctx.filter = 'grayscale(1) contrast(1.4)';
    ctx.drawImage(img, 0, 0, w, h);
    ticketLogoDataUrl.cache = cnv.toDataURL('image/jpeg', 0.7);
  } catch (e) {
    ticketLogoDataUrl.cache = '';
  }
  return ticketLogoDataUrl.cache;
}
// Same thermal silhouette as desktop DrawThermalLogo: near-white paper is dropped, the rest is ink, then trimmed.
async function ticketLogoThermalDataUrl() {
  if (ticketLogoThermalDataUrl.cache !== undefined) return ticketLogoThermalDataUrl.cache;
  try {
    const img = new Image();
    img.crossOrigin = 'anonymous';
    img.src = 'assets/logo-ice-fish-fest.jpg';
    await img.decode();
    const src = document.createElement('canvas');
    src.width = img.naturalWidth; src.height = img.naturalHeight;
    const sctx = src.getContext('2d');
    sctx.drawImage(img, 0, 0);
    const data = sctx.getImageData(0, 0, src.width, src.height);
    const d = data.data;
    let x0 = src.width, y0 = src.height, x1 = -1, y1 = -1;
    for (let y = 0; y < src.height; y++)
    for (let x = 0; x < src.width; x++) {
      const i = (y * src.width + x) * 4;
      const a = d[i + 3], luma = (d[i] * 299 + d[i + 1] * 587 + d[i + 2] * 114) / 1000;
      if (a < 16 || luma >= 250) { d[i] = d[i + 1] = d[i + 2] = 255; d[i + 3] = 255; continue; }
      d[i] = d[i + 1] = d[i + 2] = 0; d[i + 3] = 255;
      if (x < x0) x0 = x; if (y < y0) y0 = y;
      if (x > x1) x1 = x; if (y > y1) y1 = y;
    }
    if (x1 < x0) { ticketLogoThermalDataUrl.cache = ''; return ticketLogoThermalDataUrl.cache; }
    sctx.putImageData(data, 0, 0);
    const w = x1 - x0 + 1, h = y1 - y0 + 1;
    const out = document.createElement('canvas');
    out.width = w; out.height = h;
    out.getContext('2d').drawImage(src, x0, y0, w, h, 0, 0, w, h);
    ticketLogoThermalDataUrl.cache = out.toDataURL('image/png');
  } catch (e) {
    ticketLogoThermalDataUrl.cache = '';
  }
  return ticketLogoThermalDataUrl.cache;
}
async function applyDk11209Logo(root) {
  const url = await ticketLogoThermalDataUrl();
  if (!url || !root) return;
  root.querySelectorAll('.print-ticket-dk11209 .tk-logo').forEach((img) => {
    img.src = url;
    img.classList.add('tk-thermal');
    img.style.filter = 'none';
  });
}
// 62 x 85 mm PDF of the same weigh ticket (for the local print helper).
// DK-11209 uses a 62 x 29 mm landscape page with the portrait layout rotated 90° CCW.

// Direct QL mode: a 300 dpi PNG of the same 62x85 mm ticket (732x1004 px, including
// the 18-dot unprintable sides). The helper crops to 696 printable dots and builds
// the Brother raster itself. This avoids bundling a PDF rasterizer.
function ticketMmToPx(mm) { return mm * 300 / 25.4; }

// Portrait 29×62 mm (as held), then 90° CCW onto a 62×29 mm landscape canvas — same
// mapping as desktop ToPrintableRows. Padding is the driver's unprintable 35-dot
// (29 mm axis) and 18-dot (62 mm axis) margins.
async function renderDk11209Canvas(p, c, opts = {}) {
  const mm = ticketMmToPx;
  const pw = Math.round(mm(29)), ph = Math.round(mm(62));
  const portrait = document.createElement('canvas');
  portrait.width = pw; portrait.height = ph;
  const ctx = portrait.getContext('2d');
  ctx.fillStyle = '#ffffff';
  ctx.fillRect(0, 0, pw, ph);
  ctx.fillStyle = '#000000';
  ctx.textAlign = 'center';
  ctx.textBaseline = 'alphabetic';
  const padX = mm(3), padY = mm(1.5);
  const tw = pw - padX * 2, cx = pw / 2;
  let y = padY;
  function setFont(bold, sizePt) {
    const pxSize = sizePt * (300 / 72);
    ctx.font = (bold ? 'bold ' : 'normal ') + pxSize + 'px Helvetica, Arial, sans-serif';
    return pxSize;
  }
  function metrics() {
    const m = ctx.measureText('Hg');
    const ascent = m.actualBoundingBoxAscent || (parseFloat(ctx.font) * 0.8);
    const descent = m.actualBoundingBoxDescent || (parseFloat(ctx.font) * 0.2);
    return { ascent, descent, size: ascent + descent };
  }
  function fitAndDraw(str, sizePt, leading) {
    if (!str) return;
    setFont(true, sizePt);
    let scaleX = 1, size = sizePt * (300 / 72);
    let w = ctx.measureText(str).width;
    if (w > tw && tw > 0) {
      const need = tw / w;
      if (need >= 0.78) scaleX = need;
      else { scaleX = 0.78; size *= need / 0.78; ctx.font = 'bold ' + size + 'px Helvetica, Arial, sans-serif'; }
    }
    const { ascent } = metrics();
    y += ascent;
    ctx.save();
    ctx.translate(cx, y);
    ctx.scale(scaleX, 1);
    ctx.fillText(str, 0, 0);
    ctx.restore();
    y += size * (leading || 1.1) - ascent + 0;
  }
  function wrap(str, sizePt) {
    setFont(true, sizePt);
    const words = String(str || '').split(/\s+/).filter(Boolean);
    const lines = [];
    let line = '';
    for (const word of words) {
      const trial = line ? (line + ' ' + word) : word;
      if (!line || ctx.measureText(trial).width <= tw) line = trial;
      else { lines.push(line); line = word; }
    }
    if (line) lines.push(line);
    return lines.length ? lines : [];
  }
  const sp = S.species.find(s => s.id === c.species_id)?.name || (opts.test ? 'TEST' : '');
  const no = opts.test ? 'TEST' : (p.participant_code || 'pending');
  const logo = await ticketLogoThermalDataUrl();
  if (logo) {
    const img = await new Promise((resolve) => {
      const i = new Image();
      i.onload = () => resolve(i);
      i.onerror = () => resolve(null);
      i.src = logo;
    });
    if (img) {
      const maxW = Math.min(tw, mm(22)), maxH = mm(11);
      let lw = maxW, lh = lw * (img.height / img.width);
      if (lh > maxH) { lh = maxH; lw = lh * (img.width / img.height); }
      ctx.drawImage(img, cx - lw / 2, y, lw, lh);
      y += lh + (c.status === 'voided' ? mm(1) : mm(1.5));
    }
  }
  if (c.status === 'voided') {
    const boxH = mm(4.2);
    ctx.lineWidth = 2;
    ctx.strokeStyle = '#000000';
    ctx.strokeRect(padX, y, tw, boxH);
    setFont(true, 11);
    const { ascent, descent } = metrics();
    ctx.fillText('VOIDED', cx, y + (boxH + ascent - descent) / 2);
    y += boxH + mm(0.85);
  }
  const name = String(p.display_name || '').trim();
  let nameLines = wrap(name, 20);
  if (nameLines.length > 3) nameLines = [name];
  nameLines.slice(0, 3).forEach((line) => { fitAndDraw(line, 20, 1.08); });
  y += mm(1.2);
  let spLines = wrap(String(sp).toUpperCase(), 15);
  if (spLines.length > 2) spLines = [String(sp).toUpperCase()];
  spLines.slice(0, 2).forEach((line) => { fitAndDraw(line, 15, 1.1); });
  y += mm(1.2);
  fitAndDraw(formatLbs(c.weight_lbs), 24, 1.1);
  y += mm(1.2);
  fitAndDraw(no, 15, 1.1);
  y += mm(1.2);
  fitAndDraw(formatShortWeighTime(c.weighed_at), 13, 1.1);

  const out = document.createElement('canvas');
  out.width = ph; out.height = pw;
  const octx = out.getContext('2d');
  octx.translate(0, pw);
  octx.rotate(-Math.PI / 2);
  octx.drawImage(portrait, 0, 0);
  return out;
}

async function weighTicketPng(p, c, opts = {}) {
  if (ticketFormat() === 'dk11209') {
    const canvas = await renderDk11209Canvas(p, c, opts);
    return new Promise((resolve, reject) => {
      canvas.toBlob((b) => b ? resolve(b) : reject(new Error('could not render ticket PNG')), 'image/png');
    });
  }
  const W = Math.round(ticketMmToPx(62));
  const H = Math.round(ticketMmToPx(85));
  const canvas = document.createElement('canvas');
  canvas.width = W;
  canvas.height = H;
  const ctx = canvas.getContext('2d');
  ctx.fillStyle = '#ffffff';
  ctx.fillRect(0, 0, W, H);
  ctx.fillStyle = '#000000';
  ctx.textAlign = 'center';
  ctx.textBaseline = 'alphabetic';
  const px = ticketMmToPx;
  const cx = px(31), width = px(58), left = px(2);
  let y = px(2);
  function setFont(style, sizePt) {
    const pxSize = sizePt * (300 / 72);
    const family = style.indexOf('courier') >= 0 ? '"Courier New", Courier, monospace' : 'Helvetica, Arial, sans-serif';
    const weight = style.indexOf('bold') >= 0 ? 'bold' : 'normal';
    ctx.font = weight + ' ' + pxSize + 'px ' + family;
    return pxSize;
  }
  function wrapText(str, maxW) {
    const words = String(str || '').split(/\s+/);
    const lines = [];
    let line = '';
    for (const w of words) {
      const trial = line ? (line + ' ' + w) : w;
      if (!line || ctx.measureText(trial).width <= maxW) line = trial;
      else { lines.push(line); line = w; }
    }
    if (line) lines.push(line);
    return lines.length ? lines : [''];
  }
  const sp = S.species.find(s => s.id === c.species_id)?.name || (opts.test ? 'TEST' : '');
  const when = c.weighed_at ? new Date(c.weighed_at) : new Date();
  const dt = when.toLocaleDateString(undefined, { month: 'short', day: 'numeric', year: 'numeric' }) + ' ' +
    when.toLocaleTimeString(undefined, { hour: 'numeric', minute: '2-digit' });
  const by = [c.station && 'Station ' + c.station, opts.weigher && 'Weighed by ' + opts.weigher].filter(Boolean).join(' • ');
  const logo = await ticketLogoDataUrl();
  if (logo) {
    const img = await new Promise((resolve) => {
      const i = new Image();
      i.onload = () => resolve(i);
      i.onerror = () => resolve(null);
      i.src = logo;
    });
    if (img) ctx.drawImage(img, px((62 - 34) / 2), y, px(34), px(17));
    y += px(18);
  }
  setFont('bold', 9);
  ctx.fillText(String(S.t?.name || 'Ice Fish Fest'), cx, y + px(3), width);
  y += px(6);
  setFont('bold', 8);
  ctx.fillText(opts.test ? 'TEST PRINT' : ('WEIGH TICKET' + (opts.reprint ? ' – REPRINT' : '')), cx, y + px(3));
  y += px(6);
  setFont('bold', 15);
  const nameLines = wrapText(String(p.display_name || ''), width);
  nameLines.forEach((line, i) => ctx.fillText(line, cx, y + px(4) + i * px(6)));
  y += px(5) + nameLines.length * px(6);
  setFont('bold', 11);
  ctx.fillText(String(p.participant_code || 'pending'), cx, y, width);
  if (p.age_group) { y += px(4.5); setFont('normal', 9); ctx.fillText(String(p.age_group), cx, y, width); }
  y += px(7);
  setFont('bold', 13);
  ctx.fillText(String(sp).toUpperCase(), cx, y, width);
  y += px(9);
  setFont('bold', 26);
  ctx.fillText(formatLbs(c.weight_lbs), cx, y);
  y += px(8);
  setFont('normal', 9);
  ctx.fillText(dt, cx, y);
  y += px(5);
  if (by) { setFont('normal', 8); ctx.fillText(by, cx, y, width); y += px(5); }
  if (c.status === 'voided') {
    setFont('bold', 11);
    ctx.strokeStyle = '#000000';
    ctx.lineWidth = 2;
    ctx.strokeRect(left, y, width, px(8));
    ctx.fillText('VOIDED – does not count', cx, y + px(5.5));
  }
  return new Promise((resolve, reject) => {
    canvas.toBlob((b) => b ? resolve(b) : reject(new Error('could not render ticket PNG')), 'image/png');
  });
}

async function weighTicketPdf(p, c, opts = {}) {
  const jsPDF = window.jspdf && window.jspdf.jsPDF;
  if (!jsPDF) throw new Error('jsPDF is not loaded');
  if (ticketFormat() === 'dk11209') {
    const canvas = await renderDk11209Canvas(p, c, opts);
    const doc = new jsPDF({ unit: 'mm', format: [62, 29], orientation: 'landscape', compress: true });
    doc.addImage(canvas.toDataURL('image/png'), 'PNG', 0, 0, 62, 29);
    return doc.output('blob');
  }
  const doc = new jsPDF({ unit: 'mm', format: [62, 85], orientation: 'portrait', compress: true });
  const sp = S.species.find(s => s.id === c.species_id)?.name || (opts.test ? 'TEST' : '');
  const when = c.weighed_at ? new Date(c.weighed_at) : new Date();
  const dt = when.toLocaleDateString(undefined, { month: 'short', day: 'numeric', year: 'numeric' }) + ' ' +
    when.toLocaleTimeString(undefined, { hour: 'numeric', minute: '2-digit' });
  const by = [c.station && 'Station ' + c.station, opts.weigher && 'Weighed by ' + opts.weigher].filter(Boolean).join(' • ');
  const cx = 31, left = 2, width = 58;
  let y = 2;
  const logo = await ticketLogoDataUrl();
  if (logo) { doc.addImage(logo, 'JPEG', (62 - 34) / 2, y, 34, 17); y += 18; }
  doc.setTextColor(0, 0, 0);
  doc.setFont('helvetica', 'bold');
  doc.setFontSize(9);
  doc.text(String(S.t?.name || 'Ice Fish Fest'), cx, y + 3, { align: 'center', maxWidth: width });
  y += 6;
  doc.setFontSize(8);
  doc.text(opts.test ? 'TEST PRINT' : ('WEIGH TICKET' + (opts.reprint ? ' – REPRINT' : '')), cx, y + 3, { align: 'center' });
  y += 6;
  doc.setFontSize(15);
  const nameLines = doc.splitTextToSize(String(p.display_name || ''), width);
  doc.text(nameLines, cx, y + 4, { align: 'center' });
  y += 5 + nameLines.length * 6;
  doc.setFont('helvetica', 'bold');
  doc.setFontSize(11);
  doc.text(String(p.participant_code || 'pending'), cx, y, { align: 'center', maxWidth: width });
  if (p.age_group) { y += 4.5; doc.setFont('helvetica', 'normal'); doc.setFontSize(9); doc.text(String(p.age_group), cx, y, { align: 'center', maxWidth: width }); }
  y += 7;
  doc.setFont('helvetica', 'bold');
  doc.setFontSize(13);
  doc.text(String(sp).toUpperCase(), cx, y, { align: 'center', maxWidth: width });
  y += 9;
  doc.setFontSize(26);
  doc.text(formatLbs(c.weight_lbs), cx, y, { align: 'center' });
  y += 8;
  doc.setFont('helvetica', 'normal');
  doc.setFontSize(9);
  doc.text(dt, cx, y, { align: 'center' });
  y += 5;
  if (by) { doc.setFontSize(8); doc.text(by, cx, y, { align: 'center', maxWidth: width }); y += 5; }
  if (c.status === 'voided') {
    doc.setFont('helvetica', 'bold');
    doc.setFontSize(11);
    doc.rect(left, y, width, 8);
    doc.text('VOIDED – does not count', cx, y + 5.5, { align: 'center' });
  }
  return doc.output('blob');
}
function helperIsReady(st) {
  if (!st || !st.ok || !st.printer_found) return false;
  if (st.mode === 'direct') return true;
  return !!st.sumatra_found;
}
// The helper-error row exists on Weigh-in (day-to-day) and on Setup → Printer (Test print).
function clearHelperPrintError() {
  S.pendingBrowserPrint = null;
  for (const id of ['printHelperError', 'printHelperErrorSetup']) { const box = $(id); if (box) box.classList.add('hidden'); }
}
function showHelperPrintError(message, p, c, opts) {
  S.pendingBrowserPrint = { p, c, opts };
  const m = message || 'The ticket was sent to the print helper, but it did not confirm. If nothing came out, use Print with browser.';
  for (const [id, tid] of [['printHelperError', 'printHelperErrorText'], ['printHelperErrorSetup', 'printHelperErrorTextSetup']]) {
    const text = $(tid); if (text) text.textContent = m;
    const box = $(id); if (box) box.classList.remove('hidden');
  }
}
async function printPendingWithBrowser() {
  const pending = S.pendingBrowserPrint;
  clearHelperPrintError();
  if (!pending) return;
  const via = await printWeighTicket(pending.p, pending.c, { ...pending.opts, forceBrowser: true });
  if (via === 'browser') msg(printMsgId(), 'Sent to the browser print dialog.');
}
async function sendToHelper(blob, contentType, query) {
  const url = helperUrl() + '/print' + (query ? '?' + query : '');
  const r = await fetch(url, { method: 'POST', headers: { 'Content-Type': contentType || 'application/pdf' }, body: blob });
  let detail = '';
  try { detail = await r.text(); } catch (e) {}
  if (!r.ok) {
    let errMsg = 'print failed (' + r.status + ')';
    try { const j = JSON.parse(detail); if (j && j.error) errMsg = j.error; } catch (e) { if (detail) errMsg = detail; }
    const err = new Error(errMsg);
    err.helperResponded = true;
    throw err;
  }
}

// Prints from the local helper when it is running and ready. window.print is used only when
// the helper was unreachable or not ready *before* sending, or when the user clicks
// "Print with browser". Never auto-fall-back after a POST has been sent (the helper may
// still print, and Sumatra can take several seconds).
async function printWeighTicket(p, c, opts = {}) {
  // Online: wait briefly for the server-assigned ticket # so it's on the paper (offline prints the code only).
  if (!c.ticket_no && S.online && !opts.reprint && !opts.test && !opts.forceBrowser) {
    for (let i = 0; i < 25 && !c.ticket_no; i++) {
      await new Promise(r => setTimeout(r, 100));
      const live = S.catches.find(x => x.id === c.id); if (live?.ticket_no) c = { ...c, ticket_no: live.ticket_no };
    }
  }
  if (!opts.forceBrowser && usePrintHelper()) {
    const st = await helperStatus(true);
    if (helperIsReady(st)) {
      try {
        if (st.mode === 'direct' && ticketFormat() !== 'dk11209') {
          const png = await weighTicketPng(p, c, opts);
          try {
            await sendToHelper(png, 'image/png');
          } catch (e) {
            if (!st.sumatra_found) throw e;
            const pdf = await weighTicketPdf(p, c, opts);
            await sendToHelper(pdf, 'application/pdf', 'engine=windows');
          }
        } else {
          const pdf = await weighTicketPdf(p, c, opts);
          await sendToHelper(pdf, 'application/pdf', st.mode === 'direct' ? 'engine=windows' : '');
        }
        S.printCount = (S.printCount || 0) + 1;
        clearHelperPrintError();
        setTimeout(() => { if (S.tab === 'weighin' && $('ticketModal')?.classList.contains('hidden')) $('scanNum')?.focus(); }, 0);
        return 'helper';
      } catch (e) {
        // POST was attempted. Do not call window.print — the helper may already have queued a job.
        console.warn('print helper error after send; not falling back automatically', e);
        showHelperPrintError((e && e.message) ? ('Print helper: ' + e.message + '. If nothing printed, use Print with browser.') : 'Print helper did not confirm. If nothing printed, use Print with browser.', p, c, opts);
        return 'helper-error';
      }
    }
  }
  return printWeighTicketBrowser(p, c, opts);
}
async function printWeighTicketBrowser(p, c, opts = {}) {
  const area = $('printArea');
  area.innerHTML = weighTicketHtml(p, c, opts);
  if (ticketFormat() === 'dk11209') await applyDk11209Logo(area);
  await Promise.all([...area.querySelectorAll('img')].map(img => (img.decode ? img.decode() : Promise.resolve()).catch(() => {})));
  if (ticketFormat() === 'dk11209') fitDk11209Ticket(area);
  S.printCount = (S.printCount || 0) + 1;
  // Page size only while a ticket prints (badge cards keep their own setup).
  let pg = $('ticketPageCss');
  if (!pg) { pg = document.createElement('style'); pg.id = 'ticketPageCss'; document.head.appendChild(pg); }
  const hide = '@media print { html, body { background: #fff !important; margin: 0 !important; padding: 0 !important; } body > *:not(#printArea) { display: none !important; } #printArea { position: static !important; margin: 0; padding: 0; } }';
  if (ticketFormat() === 'dk11209') {
    pg.textContent = '@page { size: 62mm 29mm; margin: 0; } ' + hide +
      ' @media print { html, body, #printArea { width: 62mm; height: 29mm; overflow: hidden; } }';
  } else {
    pg.textContent = '@page { size: 62mm 85mm; margin: 2mm; } ' + hide;
  }
  doPrint();
  if (!S.keepTicketPage) pg.textContent = '';
  setTimeout(() => { if (S.tab === 'weighin' && $('ticketModal')?.classList.contains('hidden')) $('scanNum')?.focus(); }, 0);
  return 'browser';
}
// Test print is on Setup → Printer; messages go to the tab the user is on.
function printMsgId() { return S.tab === 'setup' ? 'printerSetupMsg' : 'weighMsg'; }
async function testPrintTicket() {
  const p = { display_name: 'TEST PRINT', participant_code: '0000_00000', age_group: '' };
  const c = { id: '00000000-0000-0000-0000-000000000001', ticket_no: 0, species_id: '', weight_lbs: 0, weighed_at: new Date().toISOString(), status: 'active', station: 'Test' };
  const id = printMsgId();
  try {
    const via = await printWeighTicket(p, c, { test: true, weigher: 'test' });
    if (via === 'helper') msg(id, 'Test ticket sent to the printer.');
    else if (via === 'browser') msg(id, 'Test ticket: using browser print.');
    // helper-error already set the error row + message
  } catch (e) {
    msg(id, 'Test print failed: ' + (e.message || e), false);
  }
}
function reprintLastTicket() {
  const lt = S.lastTicket; if (!lt) return msg('weighMsg', 'No ticket printed on this laptop yet.', false);
  const c = S.catches.find(x => x.id === lt.cid) || lt.c; const p = S.participants.find(x => x.id === c.participant_id) || lt.p;
  printWeighTicket(p, c, { reprint: true, weigher: lt.weigher });
}
function updateReprintBtn() { const b = $('reprintLastBtn'); if (b) b.disabled = !S.lastTicket; }

// ---------------------------------------------------------------- weigh
function saveStationName() { LS.set('ift.station', $('stationName').value.trim()); }
function lookupParticipant() {
  const code = normCode(S.t?.year, $('scanNum').value);
  if (!code) return msg('weighMsg', 'Enter the participant number', false);
  const p = S.participants.find(x => x.participant_code === code);
  if (!p) return msg('weighMsg', 'Participant not found: ' + code, false);
  S.currentParticipant = p;
  $('species').value = '';
  $('weightLbs').value = '';
  $('weighForm').classList.remove('hidden');
  renderCurrentParticipantInfo();
  $('weighMsg').textContent = '';
  populateSelects();
  $('scanNum').value = ''; $('weightLbs').focus();
}
function renderCurrentParticipantInfo() {
  const p = S.currentParticipant; if (!p || !$('pInfo')) return;
  const bits = [p.display_name, divisionText(p), p.hole_tickets ? holesText(p) : null, p.participant_code || 'pending'].filter(Boolean);
  $('pInfo').textContent = bits.join(' • ');
}
function editCurrentParticipant() {
  if (S.currentParticipant) openParticipantModal(S.currentParticipant.id);
}
function speciesName(id) { return S.species.find(s => s.id === id)?.name || 'that species'; }
// Every weigh-in counts (an angler can weigh several fish, even of the same species); each leaderboard uses the
// angler's best fish for that board.
function submitWeighIn() {
  const p = S.currentParticipant; if (!p) return;
  const total = round2(parseFloat($('weightLbs').value));
  if (!(total > 0)) return msg('weighMsg', 'Enter a weight in pounds (e.g. 2.35)', false);
  if (total > 500) return msg('weighMsg', 'Weight must be 500 lbs or less', false);
  if (!S.species.length) return msg('weighMsg', 'No species set up for this tournament', false);
  if (!$('species').value) return msg('weighMsg', 'Pick a species', false);
  const row = {
    id: uuid(), tournament_id: S.tid, participant_id: p.id, species_id: $('species').value, weight_lbs: total,
    station: $('stationName').value.trim() || null, weighed_at: new Date().toISOString(), source: 'station', status: 'active'
  };
  enqueue({ kind: 'insert', table: 'catches', row: { ...row } });
  const local = S.catches.find(c => c.id === row.id); if (local) local.recorded_by = S.user?.id;
  const weigher = S.staffName || S.user?.email || '';
  S.lastTicket = { cid: row.id, c: { ...row }, p, weigher }; updateReprintBtn();
  if (autoPrintOn()) printWeighTicket(p, { ...row }, { weigher });
  $('weightLbs').value = '';
  $('species').value = '';
  $('weighForm').classList.add('hidden'); S.currentParticipant = null;
  msg('weighMsg', `Recorded ${speciesName(row.species_id)} ${formatLbs(total)} for ${p.display_name}`);
  $('scanNum').focus();
}
// ---- Find / edit weigh tickets (weigh + admin). Edits go through the offline queue as absolute-value updates.
function ticketCode(c) { return c.id.replace(/-/g, '').slice(0, 8).toUpperCase(); }
function ticketLabel(c) { return c.ticket_no ? `#${c.ticket_no}` : '#…'; }
function canEditTickets() { return hasRole('normal'); }
function ticketMatches(c, q, p, sp) {
  if (!q) return true;
  const year = S.t?.year;
  return q.split(/\s+/).every(tok => {
    const t = tok.toLowerCase();
    if (/^#\d+$/.test(t)) return String(c.ticket_no) === t.slice(1);
    if (/^\d{4}_\d+$/.test(t)) return p?.participant_code === normCode(year, t);
    if (/^\d+$/.test(t)) return String(c.ticket_no) === t || (p?.participant_code && Number(p.participant_code.split('_')[1]) === Number(t));
    if (/^[0-9a-f]{4,8}$/i.test(t) && ticketCode(c).toLowerCase().startsWith(t)) return true;
    return [p?.display_name, sp?.name, c.station, c.note].some(v => (v || '').toLowerCase().includes(t));
  });
}
function renderRecentCatches() {
  const el = $('recentCatches'); if (!el) return;
  const pById = Object.fromEntries(S.participants.map(p => [p.id, p])), sById = Object.fromEntries(S.species.map(s => [s.id, s]));
  const q = ($('tkSearch')?.value || '').trim(), showVoid = $('tkShowVoid')?.checked;
  const limit = S.tkLimit || 50;
  const all = S.catches.filter(c => (showVoid || c.status !== 'voided' || q) && ticketMatches(c, q, pById[c.participant_id], sById[c.species_id]))
    .sort((a, b) => (b.weighed_at || '').localeCompare(a.weighed_at || '') || (b.ticket_no || 1e9) - (a.ticket_no || 1e9));
  const list = all.slice(0, limit), edit = canEditTickets();
  $('tkCount').textContent = q ? `${all.length} match${all.length === 1 ? '' : 'es'}` : `${S.catches.length} ticket${S.catches.length === 1 ? '' : 's'} • newest first`;
  $('tkMore').classList.toggle('hidden', all.length <= limit);
  el.innerHTML = list.map(c => {
    const p = pById[c.participant_id], v = c.status === 'voided';
    const edited = c.updated_at && c.created_at && (new Date(c.updated_at) - new Date(c.created_at) > 2000);
    const inner = `<div class="flex justify-between items-start gap-2">
        <div class="min-w-0">
          <div class="font-medium truncate ${v ? 'line-through text-slate-400' : ''}">${esc(p?.display_name || '?')} <span class="text-xs text-slate-500 font-mono">${esc(p?.participant_code || '')}</span></div>
          <div class="text-xs text-slate-500">${ticketLabel(c)} • ${new Date(c.weighed_at).toLocaleTimeString([], { hour: 'numeric', minute: '2-digit' })} • ${esc(sById[c.species_id]?.name || '')}${c.station ? ' • ' + esc(c.station) : ''}
            ${v ? '<span class="text-red-700">• voided</span>' : ''}${edited && !v ? ' • <span class="text-blue-700">edited</span>' : ''}${c._pending ? ' • <span class="text-amber-700">not synced</span>' : ''}${c._failed ? ' • <span class="text-red-700">sync failed</span>' : ''}</div>
          ${c.note ? `<div class="text-xs text-slate-600 italic truncate">${esc(c.note)}</div>` : ''}
        </div>
        <div class="font-bold whitespace-nowrap ${v ? 'line-through text-slate-400' : ''}">${formatLbs(c.weight_lbs)}</div>
      </div>`;
    return edit ? `<button type="button" onclick="openTicket('${c.id}')" class="tk-row block w-full text-left border-b py-2 px-1 hover:bg-slate-50 active:bg-slate-100">${inner}</button>`
      : `<div class="border-b py-2 px-1">${inner}</div>`;
  }).join('') || `<p class="text-slate-500 py-2">${q ? 'No tickets match.' : 'No weigh-ins yet.'}</p>`;
  if (S.ticketId && !$('ticketModal').classList.contains('hidden')) refreshTicketHeader();
}
function openTicket(id) {
  const c = S.catches.find(x => x.id === id); if (!c || !canEditTickets()) return;
  S.ticketId = id;
  $('tkAngler').innerHTML = S.participants.slice().sort((a, b) => a.display_name.localeCompare(b.display_name))
    .map(p => `<option value="${p.id}">${esc(p.display_name)} — ${esc(p.participant_code || 'no #')}${p.age_group ? ' (' + esc(p.age_group) + ')' : ''}</option>`).join('');
  $('tkAngler').value = c.participant_id;
  renderSpeciesPicker('tkSpeciesPicker', 'tkSpecies', c.species_id);
  $('tkWeight').value = Number(c.weight_lbs).toFixed(2); $('tkNote').value = c.note || '';
  $('tkMsg').textContent = ''; showVoidConfirm(false); refreshTicketHeader();
  openModal('ticketModal'); loadTicketHistory(id);
}
function refreshTicketHeader() {
  const c = S.catches.find(x => x.id === S.ticketId); if (!c) return closeTicket();
  const v = c.status !== 'active';
  $('tkTitle').textContent = `Ticket ${ticketLabel(c)}`;
  $('tkMeta').textContent = `Code ${ticketCode(c)} • weighed ${new Date(c.weighed_at).toLocaleString([], { dateStyle: 'short', timeStyle: 'short' })}${c.station ? ' at ' + c.station : ''}${c._pending ? ' • not synced yet' : ''}`;
  $('tkVoided').classList.toggle('hidden', !v);
  $('tkVoided').textContent = v ? `Voided${c.void_reason ? ': ' + c.void_reason : ''}. It doesn't count on any leaderboard.` : '';
  $('tkVoided').className = `${v ? '' : 'hidden '}bg-red-50 text-red-800 rounded p-2 text-sm mb-3`;
  $('tkVoidBtn').classList.toggle('hidden', c.status === 'voided'); $('tkRestoreBtn').classList.toggle('hidden', !v);
  if (v) showVoidConfirm(false);
}
function closeTicket() { S.ticketId = null; closeModal('ticketModal'); }
function showVoidConfirm(on) {
  $('tkVoidConfirm').classList.toggle('hidden', !on); $('tkVoidReason').value = ''; $('tkVoidGo').disabled = true;
  if (on) setTimeout(() => $('tkVoidReason').focus(), 0);
}
function saveTicket() {
  const c = S.catches.find(x => x.id === S.ticketId); if (!c) return;
  const w = round2(parseFloat($('tkWeight').value));
  if (!(w > 0) || w > 500) return msg('tkMsg', 'Enter a weight between 0.01 and 500 lbs', false);
  if (!$('tkSpecies').value) return msg('tkMsg', 'Pick a species', false);
  const want = { participant_id: $('tkAngler').value, species_id: $('tkSpecies').value, weight_lbs: w, note: $('tkNote').value.trim().slice(0, 200) || null };
  const patch = {};
  for (const [k, v] of Object.entries(want)) if (k === 'weight_lbs' ? round2(c[k]) !== v : (c[k] ?? null) !== v) patch[k] = v;
  if (!Object.keys(patch).length) return msg('tkMsg', 'Nothing changed.');
  enqueue({ kind: 'update', table: 'catches', id: c.id, patch });
  msg('weighMsg', `Saved ticket ${ticketLabel(c)}${S.online ? '' : ' (will sync when back online)'}.`);
  closeTicket();
}
function voidTicket() {
  const c = S.catches.find(x => x.id === S.ticketId); const reason = $('tkVoidReason').value.trim();
  if (!c || !reason) return;
  enqueue({ kind: 'update', table: 'catches', id: c.id, patch: { status: 'voided', void_reason: reason.slice(0, 200) } });
  msg('weighMsg', `Voided ticket ${ticketLabel(c)}.`); closeTicket();
}
function restoreTicket() {
  const c = S.catches.find(x => x.id === S.ticketId); if (!c) return;
  if (!confirm(`Restore ticket ${ticketLabel(c)}? It will count on the leaderboards.`)) return;
  enqueue({ kind: 'update', table: 'catches', id: c.id, patch: { status: 'active', void_reason: null } });
  msg('weighMsg', `${ticketLabel(c)} counts again.`); closeTicket();
}
function reprintTicket() {
  const c = S.catches.find(x => x.id === S.ticketId); const p = c && S.participants.find(x => x.id === c.participant_id);
  if (c && p) printWeighTicket(p, c, { reprint: true, weigher: S.lastTicket?.cid === c.id ? S.lastTicket.weigher : '' });
}
async function loadTicketHistory(id) {
  const el = $('tkHistory');
  const pName = pid => S.participants.find(p => p.id === pid)?.display_name || '?';
  const sName = sid => S.species.find(s => s.id === sid)?.name || '?';
  const fmt = (k, [a, b]) => k === 'weight_lbs' ? `weight ${Number(a).toFixed(2)} → ${Number(b).toFixed(2)} lbs`
    : k === 'species_id' ? `species ${sName(a)} → ${sName(b)}` : k === 'participant_id' ? `angler ${pName(a)} → ${pName(b)}`
    : k === 'note' ? `note “${a || ''}” → “${b || ''}”` : k === 'void_reason' ? (b ? `reason: ${b}` : '') : '';
  const pend = Q.filter(op => op.table === 'catches' && op.kind === 'update' && op.id === id)
    .map(op => `<div class="text-amber-700">Waiting to sync: ${esc(Object.keys(op.patch).join(', '))}</div>`).join('');
  el.innerHTML = pend + '<div>Loading…</div>';
  if (!S.online) { el.innerHTML = pend + '<div>History is available when online.</div>'; return; }
  const { data, error } = await sb.from('catch_history').select('*').eq('catch_id', id).order('changed_at');
  if (S.ticketId !== id) return;
  if (error) { el.innerHTML = pend + `<div>Couldn't load history (${esc(error.message)}).</div>`; return; }
  const rows = (data || []).map(h => {
    const what = Object.entries(h.changes).map(([k, v]) => fmt(k, v)).filter(Boolean).join('; ');
    const verb = h.action === 'void' ? 'Voided' : h.action === 'restore' ? 'Restored' : 'Edited';
    return `<div>${new Date(h.changed_at).toLocaleString([], { dateStyle: 'short', timeStyle: 'short' })} • <b>${verb}</b> by ${esc(h.changed_by_email || 'unknown')}${what ? ' – ' + esc(what) : ''}</div>`;
  });
  el.innerHTML = pend + (rows.join('') || '<div>No changes since it was weighed.</div>');
}
document.addEventListener('keydown', e => { if (e.key === 'Escape' && !$('ticketModal').classList.contains('hidden')) closeTicket(); });

// ---------------------------------------------------------------- leaderboards
// Same logic as private.leaderboard() in the database, run locally for staff (instant + offline).
// Fixed boards: Overall (everyone), Youth Divisions (a section per division), Species (a section per species).
// Each angler counts with ONE fish per board: their biggest fish (any species) for Overall and Youth Divisions,
// their biggest fish of that species for each Species section. Kids are in Overall AND their youth division.
function bestFishRows(active, pById, sById, speciesId, group, topN, adultOnly = false) {
  const best = {};
  for (const c of active) {
    if (speciesId && c.species_id !== speciesId) continue;
    const b = best[c.participant_id], w = Number(c.weight_lbs);
    if (!b || w > b.w || (w === b.w && ((c.weighed_at || '') < (b.c.weighed_at || '') || ((c.weighed_at || '') === (b.c.weighed_at || '') && (c.ticket_no || 1e9) < (b.c.ticket_no || 1e9)))))
      best[c.participant_id] = { w, c };
  }
  const list = Object.values(best).map(b => ({
      p: pById[b.c.participant_id], lbs: round2(b.w), species: sById[b.c.species_id]?.name || '',
      at: b.c.weighed_at || '', ticket: b.c.ticket_no || 1e9
    }))
    .filter(x => x.p && (!group || x.p.age_group === group) && (!adultOnly || divisionState(x.p) === 'overall'))
    // Heavier fish first; equal weights: the earlier weigh-in wins a better (unique) rank.
    .sort((a, b) => b.lbs - a.lbs || (a.at || '').localeCompare(b.at || '') || a.ticket - b.ticket || a.p.display_name.localeCompare(b.p.display_name));
  return (topN ? list.slice(0, topN) : list).map((x, i) => ({ rank: i + 1, name: x.p.display_name, species: x.species, lbs: x.lbs, weighed_at: x.at }));
}
function computeBoards() {
  if (!S.t) return null;
  const active = S.catches.filter(c => c.status === 'active');
  const pById = Object.fromEntries(S.participants.map(p => [p.id, p])), sById = Object.fromEntries(S.species.map(s => [s.id, s]));
  const boards = [
    { key: 'overall', title: 'Overall', rows: bestFishRows(active, pById, sById, null, null) },
    { key: 'youth', title: 'Youth Divisions', rows: [], groups: (S.t.age_groups || []).map(g => ({ name: g, rows: bestFishRows(active, pById, sById, null, g) })) },
    { key: 'species', title: 'Species', rows: [], groups: S.species.map(s => ({ name: s.name, rows: bestFishRows(active, pById, sById, s.id, null) })) }
  ];
  const t = S.t;
  return { tournament: { id: t.id, name: t.name, year: t.year, status: t.status, header_image_url: t.header_image_url,
    age_group_prizes: t.age_group_prizes || {},
    screen: { scroll_speed: t.screen_scroll_speed, pause_seconds: t.screen_pause_seconds } }, boards, raffle_winners: S.raffleWinners || [], local: true };
}
const BOARD_NOTE = {
  overall: "Everyone – each angler's single biggest fish (any species).",
  youth: "Each angler's single biggest fish (any species). Kids also appear in Overall.",
  species: "Each angler's biggest fish of that species.",
  raffle: "Raffle prize winners drawn during the tournament."
};
// A board is either plain ({rows}) or grouped ({groups:[{name, rows}]}) – one section per species / age group.
function boardSections(b) { return b.groups ? b.groups : [{ name: null, rows: b.rows || [] }]; }
function boardHasData(b) { return boardSections(b).some(s => s.rows.length); }
// Place-list markup shared by the Leaderboard page and the big screen (navy theme, rank badge, species/weight columns).
// size: 'page' (Leaderboard tab), 'tv-lg' (Overall on the TV), 'tv' (youth/species on the TV). limit: TV top N, or all rows.
function formatBoardTime(iso) {
  if (!iso) return '';
  return new Date(iso).toLocaleTimeString('en-US', { hour: 'numeric', minute: '2-digit', timeZone: 'America/Chicago' });
}
function placeRows(rows, { limit, showSpecies = true, size = 'page', prizes = null } = {}) {
  const list = limit != null ? rows.slice(0, limit) : rows;
  const tv = size === 'tv-lg' || size === 'tv', big = size === 'tv-lg';
  const rowCls = tv
    ? `flex items-baseline gap-3 md:gap-4 border-b border-[color:var(--tv-line)] ${big ? 'py-2' : 'py-1 text-2xl'}`
    : 'flex items-baseline gap-2 sm:gap-3 md:gap-4 border-b border-[color:var(--tv-line)] py-2 text-base md:text-xl';
  const spCls = tv ? `${big ? 'w-44' : 'w-32'} truncate text-sky-200` : 'w-20 sm:w-28 md:w-40 truncate text-sky-200';
  const tmCls = tv ? `${big ? 'w-28' : 'w-24'} shrink-0 whitespace-nowrap text-sky-200` : 'w-[4.75rem] sm:w-20 shrink-0 whitespace-nowrap text-sky-200';
  const wtCls = tv ? `${big ? 'w-36' : 'w-28'} text-right font-bold whitespace-nowrap` : 'w-16 sm:w-24 md:w-28 text-right font-bold whitespace-nowrap';
  const empty = tv ? '<p class="text-sky-200/60 text-xl py-1">No fish yet</p>' : '<p class="text-sky-200/70 py-2">No fish yet</p>';
  const showPrize = !!prizes && prizes.count > 0;
  const pzCls = tv ? `${big ? 'w-80' : 'w-64'} shrink-0 truncate text-amber-300` : 'w-24 sm:w-40 md:w-56 shrink-0 truncate text-amber-300';
  return list.map(r => { const pz = showPrize ? prizeAt(prizes, r.rank) : ''; return `<div class="${rowCls}">
      <span class="flex-1 min-w-0 truncate board-name"><span class="${r.rank === 1 ? 'rank-1' : ''}">${r.rank}.</span> ${esc(r.name)}</span>
      ${showSpecies ? `<span class="${spCls}">${esc(r.species || '')}</span>` : ''}
      <span class="${tmCls}">${esc(formatBoardTime(r.weighed_at))}</span>
      <span class="${wtCls}">${formatLbs(r.lbs)}</span>${showPrize ? `<span class="${pzCls} prize-cell" title="${esc(pz)}">${pz ? '🏆 ' + esc(pz) : ''}</span>` : ''}</div>`; }).join('')
    || empty;
}
function placeHead(showSpecies, showPrize = false) {
  return `<div class="flex gap-2 sm:gap-3 md:gap-4 pb-1 border-b border-[color:var(--tv-line)] text-xs uppercase tracking-wide text-sky-200/80"><span class="flex-1">Angler</span>${showSpecies ? '<span class="w-20 sm:w-28 md:w-40">Species</span>' : ''}<span class="w-[4.75rem] sm:w-20 shrink-0" title="Weigh-in time, Central">Time</span><span class="w-16 sm:w-24 md:w-28 text-right">Weight</span>${showPrize ? '<span class="w-24 sm:w-40 md:w-56 shrink-0">Prize</span>' : ''}</div>`;
}
// One button per display: Overall, each youth division, each species. Selection lives in #board=<slug>.
function boardDisplays(data) {
  const boards = data?.boards || [], out = [];
  const prizes = data?.tournament?.age_group_prizes;
  const add = (slugName, title, key, rows, showSpecies) => out.push({ slug: slugName, title, key, rows: rows || [], showSpecies,
    prizes: prizesFor(title, prizes) });
  const overall = boards.find(b => b.key === 'overall');
  if (overall) add('overall', 'Overall', 'overall', overall.rows, true);
  for (const g of (boards.find(b => b.key === 'youth')?.groups || [])) add(slug(g.name) || 'youth', g.name, 'youth', g.rows, true);
  for (const g of (boards.find(b => b.key === 'species')?.groups || [])) add(slug(g.name) || 'species', g.name, 'species', g.rows, false);
  out.push({ slug: 'raffle', title: 'Raffle Winners', key: 'raffle', rows: data?.raffle_winners || [], showSpecies: false, prizes: null });
  const seen = {};
  out.forEach((d, i) => { seen[d.slug] = (seen[d.slug] || 0) + 1; if (seen[d.slug] > 1) d.slug += '-' + i; });
  return out;
}
function resolveBoardSlug(displays, raw) {
  if (raw && displays.some(d => d.slug === raw)) return raw;
  if (raw === 'youth') return displays.find(d => d.key === 'youth')?.slug;   // older #board=youth
  if (raw === 'species') return displays.find(d => d.key === 'species')?.slug; // older #board=species
  return displays.find(d => d.slug === 'overall')?.slug || displays[0]?.slug;
}
function currentBoardSlug() { const m = location.hash.match(/board=([^&]+)/); return m ? decodeURIComponent(m[1]) : null; }
function selectBoard(slugName) { history.replaceState(null, '', location.pathname + location.search + '#board=' + encodeURIComponent(slugName)); renderLeaderboard(); }
window.addEventListener('hashchange', () => {
  if (/(^#|&)board=/.test(location.hash) && S.tab !== 'leaderboard' && (ROLE_TABS[S.role] || ROLE_TABS.public).includes('leaderboard')) return showTab('leaderboard');
  if (S.tab === 'leaderboard') renderLeaderboard();
});
window.addEventListener('popstate', () => {
  const t = urlParam('t'); if (t && t !== S.tid && S.tournaments.some(x => x.id === t)) selectTournament(t);
  if (KIOSK) return;
  const v = linkedView(); if (v && v !== S.tab && (ROLE_TABS[S.role] || ROLE_TABS.public).includes(v)) showTab(v);
});
function currentBoards() { return canReadData() && S.t ? computeBoards() : S.board.data; }

function raffleWinnerRows(rows, size = 'page') {
  const tv = size === 'tv';
  const rowCls = tv
    ? 'flex items-baseline gap-4 border-b border-[color:var(--tv-line)] py-2 text-2xl'
    : 'flex items-baseline gap-3 md:gap-4 border-b border-[color:var(--tv-line)] py-2.5 text-base md:text-xl';
  if (!rows || !rows.length) {
    return tv ? '<p class="text-sky-200/60 text-xl py-1">No raffle winners yet</p>' : '<p class="text-sky-200/70 py-3">No raffle winners announced yet.</p>';
  }
  return rows.map((r, i) => `<div class="${rowCls}">
      <span class="flex-1 min-w-0 truncate font-medium"><span class="text-sky-300 mr-1.5">${i + 1}.</span>${esc(r.winner_name)}</span>
      <span class="flex-1 min-w-0 truncate text-amber-300 font-semibold text-right">🏆 ${esc(r.prize_name)}</span>
    </div>`).join('');
}
function raffleWinnerHead() {
  return '<div class="flex gap-3 md:gap-4 pb-1 border-b border-[color:var(--tv-line)] text-xs uppercase tracking-wide text-sky-200/80"><span class="flex-1">Winner</span><span class="flex-1 text-right">Prize</span></div>';
}
function renderLeaderboard() {
  const data = currentBoards();
  $('boardHeading').textContent = data?.tournament ? `${data.tournament.name} – Leaderboard` : 'Leaderboard';
  if (BOARD_MODE && data?.tournament) document.title = `${data.tournament.name} – Leaderboard`;
  $('boardUpdated').textContent = data?.local ? 'Live (this station)' : (S.board.at ? 'Updated ' + S.board.at.toLocaleTimeString() + ` • refreshes every ${CFG.publicPollSeconds}s` : '');
  if (!data || data.error) $('boardTabs').innerHTML = '';
  if (!data) { $('boardContent').innerHTML = `<p class="text-sky-200/80">${S.tid ? 'Loading…' : 'No public tournament yet.'}</p>`; return; }
  if (data.error) { $('boardContent').innerHTML = '<p class="text-sky-200/80">This leaderboard isn\'t available – the tournament may have been deleted or hidden from the public.</p>'; return; }
  const displays = boardDisplays(data);
  if (!displays.length) { $('boardTabs').innerHTML = ''; $('boardContent').innerHTML = '<p class="text-sky-200/80">No leaderboards configured.</p>'; return; }
  const want = resolveBoardSlug(displays, currentBoardSlug());
  const idx = Math.max(0, displays.findIndex(d => d.slug === want));
  $('boardTabs').innerHTML = displays.map((d, i) => `<button role="tab" aria-selected="${i === idx}" onclick="selectBoard('${d.slug}')"
      class="px-3 py-2 rounded-full text-sm focus:outline-none focus:ring-2 focus:ring-sky-300 ${i === idx ? 'bg-[color:var(--brand-cyan)] text-[color:var(--tv-bg)] font-semibold' : 'border border-[color:var(--tv-line)] text-sky-200 hover:border-sky-300 hover:text-white'}">${esc(d.title)}</button>`).join('');
  const d = displays[idx], n = d.rows.length;
  if (d.key === 'raffle') {
    $('boardContent').innerHTML = `
      <div class="text-2xl md:text-3xl font-bold uppercase tracking-wider text-sky-300 border-b-2 border-sky-700 pb-1 mb-2">${esc(d.title)}</div>
      <div class="text-xs text-sky-200/70 mb-3">${esc(BOARD_NOTE.raffle)}${n ? ` • ${n} winner${n === 1 ? '' : 's'}` : ''}</div>
      ${raffleWinnerHead()}
      ${raffleWinnerRows(d.rows, 'page')}`;
  } else {
    $('boardContent').innerHTML = `
      <div class="text-2xl md:text-3xl font-bold uppercase tracking-wider text-sky-300 border-b-2 border-sky-700 pb-1 mb-2">${esc(d.title)}</div>
      <div class="text-xs text-sky-200/70 mb-3">${esc(BOARD_NOTE[d.key] || '')}${n ? ` • ${n} angler${n === 1 ? '' : 's'}` : ''}</div>
      ${placeHead(d.showSpecies, !!d.prizes && d.prizes.count > 0)}
      ${placeRows(d.rows, { showSpecies: d.showSpecies, size: 'page', prizes: d.prizes })}`;
  }
  const active = $('boardTabs').children[idx];
  if (active && S.lastBoardIdx !== idx) { const c = $('boardTabs'); c.scrollLeft = active.offsetLeft - (c.clientWidth - active.offsetWidth) / 2; S.lastBoardIdx = idx; }
}

// Public / big-screen polling: one small RPC, skipped payload when nothing changed.
async function pollBoard() {
  if (!S.tid || document.hidden) return;
  const tid = S.tid;
  const { data, error } = await sb.rpc('get_leaderboard', { p_tournament_id: tid, p_known_version: S.board.tid === tid ? S.board.version : null });
  if (tid !== S.tid) return;
  if (error) { if (isNetErr(error)) setOnline(false); return; }
  if (!S.online) setOnline(true);
  S.board.at = new Date(); S.board.tid = tid;
  if (data.error === 'not_found') { // deleted (or hidden from the public) since we picked it
    if (canReadData()) { if (!(await tournamentStillExists(tid))) return forgetTournament(tid, true); }
    else if (!KIOSK) {
      const r = await sb.rpc('list_public_tournaments');
      if (!r.error && !(r.data || []).some(x => x.id === tid)) return forgetTournament(tid, false);
    }
  }
  if (!data.unchanged) { S.board.data = data; S.board.version = data.v ?? null; updateHeaderImage(); }
  if (S.tab === 'leaderboard') renderLeaderboard();
  if (S.tab === 'display') renderDisplay();
}
function restartPolling() {
  clearTimeout(S.board.timer); S.board.timer = null;
  const gen = S.board.gen = (S.board.gen || 0) + 1; // stops older loops still waiting on a request
  const needs = (S.tab === 'display') || (S.tab === 'leaderboard' && !canReadData());
  if (!needs || !S.tid) return;
  const secs = S.tab === 'display' ? CFG.screenPollSeconds : CFG.publicPollSeconds;
  const loop = async () => {
    if (gen !== S.board.gen) return;
    await pollBoard();
    if (gen !== S.board.gen) return;
    S.board.timer = setTimeout(loop, (secs + Math.random() * 5) * 1000); // jitter spreads load
  };
  loop();
}
document.addEventListener('visibilitychange', () => { if (!document.hidden) restartPolling(); });

// ---- Big screen: top 10 Overall, top 5 per youth division, top 3 per species on one page that scrolls
// (pause at the top, scroll down, pause at the bottom, fade back to the top). Speed / pause are set in Setup.
const TV_TOP = { overall: 10, youth: 5, species: 3 };
const TV = { raf: null, y: 0, phase: 'top', until: 0, last: 0, html: '' };
function startDisplay() {
  TV.y = 0; TV.phase = 'top'; TV.until = 0; TV.last = 0; TV.html = '';
  renderDisplay();
  if (!TV.raf) TV.raf = requestAnimationFrame(tvTick);
}
function stopDisplay() { if (TV.raf) cancelAnimationFrame(TV.raf); TV.raf = null; }
function tvSettings() {
  const t = S.board.data?.tournament?.screen || {};
  const speed = Number(t.scroll_speed ?? S.t?.screen_scroll_speed ?? 40), pause = Number(t.pause_seconds ?? S.t?.screen_pause_seconds ?? 5);
  return { speed: speed > 0 ? speed : 40, pause: pause >= 0 ? pause : 5 };
}
function tvTick(now) {
  TV.raf = requestAnimationFrame(tvTick);
  const vp = $('displayViewport'), inner = $('displayBoard'); if (!vp || !inner || S.tab !== 'display') return;
  const dt = TV.last ? Math.min(0.25, (now - TV.last) / 1000) : 0; TV.last = now;
  const { speed, pause } = tvSettings(), max = Math.max(0, inner.scrollHeight - vp.clientHeight);
  if (!TV.until) TV.until = now + pause * 1000;
  if (max <= 1) { TV.y = 0; TV.phase = 'top'; TV.until = now + pause * 1000; }
  else if (TV.phase === 'top' && now >= TV.until) TV.phase = 'scroll';
  else if (TV.phase === 'scroll') { TV.y = Math.min(max, TV.y + speed * dt); if (TV.y >= max) { TV.phase = 'bottom'; TV.until = now + pause * 1000; } }
  else if (TV.phase === 'bottom' && now >= TV.until) { TV.phase = 'fade'; TV.until = now + 450; inner.classList.add('tv-fade'); }
  else if (TV.phase === 'fade' && now >= TV.until) { TV.y = 0; TV.phase = 'top'; TV.until = now + pause * 1000; inner.classList.remove('tv-fade'); }
  if (TV.y > max) TV.y = max;
  inner.style.transform = `translateY(${-Math.round(TV.y)}px)`;
}
function tvRows(rows, n, big, showSpecies = true, prizes = null) {
  return placeRows(rows, { limit: n, showSpecies, size: big ? 'tv-lg' : 'tv', prizes });
}
function tvHtml(data) {
  const boards = data?.boards || [], by = k => boards.find(b => b.key === k);
  const head = t => `<div class="text-3xl md:text-4xl font-bold uppercase tracking-wider text-sky-300 border-b-2 border-sky-700 pb-1 mb-2">${esc(t)}</div>`;
  const sub = n => `<div class="text-2xl font-semibold uppercase tracking-wide text-sky-200 mt-3 mb-1">${esc(n)}</div>`;
  const overall = by('overall'), youth = by('youth'), species = by('species');
  let h = '';
  const allPrizes = data?.tournament?.age_group_prizes;
  if (overall) {
    const pz = prizesFor(OVERALL_GROUP, allPrizes), n = Math.max(TV_TOP.overall, pz.count);
    const shown = overall.rows.slice(0, n);
    let body;
    if (shown.length > 8) {
      const split = Math.ceil(shown.length / 2);
      body = `<div class="grid grid-cols-2 gap-x-16"><div>${tvRows(shown.slice(0, split), null, false, true, pz)}</div><div>${tvRows(shown.slice(split), null, false, true, pz)}</div></div>`;
    } else body = tvRows(shown, null, true, true, pz);
    h += `<section class="mb-10 tv-age-slide" data-group="Overall">${head('Overall – Top ' + n)}${body}</section>`;
  }
  // Youth divisions: one full-width slide per division, so every group fits on a 1920×1080 TV and
  // rank, full name, species, time, weight and prize text all stay readable.
  if (youth?.groups?.length) for (const g of youth.groups) {
    // Show at least every prize place for this division (never fewer than the usual top 5).
    const pz = prizesFor(g.name, allPrizes), n = Math.max(TV_TOP.youth, pz.count);
    const shown = g.rows.slice(0, n);
    let body;
    if (shown.length > 8) {
      const split = Math.ceil(shown.length / 2);
      body = `<div class="grid grid-cols-2 gap-x-16"><div>${tvRows(shown.slice(0, split), null, false, true, pz)}</div><div>${tvRows(shown.slice(split), null, false, true, pz)}</div></div>`;
    } else body = tvRows(shown, null, true, true, pz);
    h += `<section class="mb-10 tv-age-slide" data-group="${esc(g.name)}">${head(g.name + ' – Top ' + n)}${body}</section>`;
  }
  if (species?.groups?.length) h += `<section class="mb-10">${head('Species – Top ' + TV_TOP.species)}<div class="grid grid-cols-1 xl:grid-cols-2 gap-x-10">${species.groups.map(g => { const pz = prizesFor(g.name, allPrizes), n = Math.max(TV_TOP.species, pz.count); return `<div>${sub(g.name)}${tvRows(g.rows, n, false, false, pz)}</div>`; }).join('')}</div></section>`;
  if (data?.raffle_winners?.length) h += `<section class="mb-10">${head('Raffle Prize Winners')}${raffleWinnerRows(data.raffle_winners, 'tv')}</section>`;
  return h;
}
function renderDisplay() {
  const data = S.board.data; // the TV always uses the polled RPC
  $('displayTournament').textContent = data?.tournament ? `${data.tournament.name} (${data.tournament.year})` : '';
  $('displayTitle').textContent = 'LIVE LEADERBOARD';
  const html = !data || data.error || !(data.boards || []).length
    ? `<p class="text-center text-sky-200/80">${data?.error ? 'This leaderboard isn\'t available.' : data ? 'No leaderboards yet.' : 'Loading…'}</p>`
    : tvHtml(data);
  if (html !== TV.html) { TV.html = html; $('displayBoard').innerHTML = html; } // keep the scroll position across refreshes
  $('displayUpdated').textContent = S.board.at ? 'Updated ' + S.board.at.toLocaleTimeString() : '';
  if (S.tab === 'display' && !TV.raf) TV.raf = requestAnimationFrame(tvTick);
}

// ---------------------------------------------------------------- report an issue (staff) / issues (admin)
// Stored in public.issues. Any staff account can report and see its own reports; admins (Admin mode) see and
// triage all of them. Context (screen, mode, tournament, browser, app version) is attached automatically.
const ISSUE_STATUS = { open: 'Open', in_progress: 'In progress', done: 'Done', wont_fix: "Won't fix" };
const ISSUE_TYPE = { bug: 'Bug', feature: 'Feature', question: 'Question' };
const ISSUE_PRI = { low: 'Low', normal: 'Normal', high: 'High' };
function toast(text, ok = true) {
  const el = $('toast'); el.textContent = text;
  el.className = `fixed bottom-4 left-1/2 -translate-x-1/2 z-[60] ${ok ? 'bg-green-700' : 'bg-red-700'} text-white px-4 py-3 rounded-lg shadow-lg text-sm max-w-[90vw]`;
  clearTimeout(toast.t); toast.t = setTimeout(() => el.classList.add('hidden'), 5000);
}
function issueContext() {
  return {
    view: S.tab, mode: S.role, tournament_id: S.tid, tournament_name: S.t?.name || S.tournaments.find(t => t.id === S.tid)?.name || null,
    url: location.pathname + location.search, app_version: CFG.appVersion || null,
    user_agent: navigator.userAgent.slice(0, 400), screen: `${window.innerWidth}x${window.innerHeight}`,
    online: S.online, waiting_to_sync: Q.length, failed_to_sync: FAILED.length,
    local_time: new Date().toString().slice(0, 60)
  };
}
function openIssueModal() {
  if (!S.user || !S.roles.length) return;
  $('issT').value = ''; $('issDesc').value = ''; $('issType').value = 'bug'; $('issPri').value = 'normal'; $('issMsg').textContent = '';
  $('issName').value = LS.get('ift.reporterName', '') || S.user.email || '';
  $('issCtx').textContent = Object.entries(issueContext()).map(([k, v]) => `${k}: ${v ?? ''}`).join('\n');
  $('issGo').disabled = false;
  openModal('issueModal'); setTimeout(() => $('issT').focus(), 0);
  loadMyIssues();
}
function closeIssueModal() { closeModal('issueModal'); }
async function submitIssue() {
  const title = $('issT').value.trim(), description = $('issDesc').value.trim(), name = $('issName').value.trim();
  if (title.length < 3) { $('issMsg').textContent = 'Please enter a short title (at least 3 characters).'; return $('issT').focus(); }
  if (!S.online) { $('issMsg').textContent = "You're offline – reports need an internet connection. Try again when you're back online."; return; }
  $('issGo').disabled = true; $('issMsg').textContent = '';
  const row = { title, description, type: $('issType').value, priority: $('issPri').value, reporter_name: name || null,
    reporter_email: S.user.email || null, reported_by: S.user.id, context: issueContext() };
  const { error } = await sb.from('issues').insert(row);
  $('issGo').disabled = false;
  if (error) { $('issMsg').textContent = isNetErr(error) ? "Couldn't reach the server – try again in a moment." : error.message; return; }
  if (name) LS.set('ift.reporterName', name);
  closeIssueModal();
  toast('Thanks – your report was sent. You can check its status under "Report an issue" → Your reports.');
  if (S.tab === 'issues') loadIssues();
}
async function loadMyIssues() {
  const el = $('issMine'); el.innerHTML = '<div class="text-slate-500">Loading…</div>';
  const { data, error } = await sb.from('issues').select('id, created_at, title, type, status, admin_notes')
    .eq('reported_by', S.user.id).order('created_at', { ascending: false }).limit(20);
  if (error) { el.innerHTML = `<div class="text-slate-500">${S.online ? "Couldn't load your reports." : 'Available when online.'}</div>`; return; }
  el.innerHTML = (data || []).map(i => `<div class="border rounded p-2">
      <div class="flex justify-between gap-2"><span class="font-medium truncate">${esc(i.title)}</span>${issueStatusChip(i.status)}</div>
      <div class="text-xs text-slate-500">${ISSUE_TYPE[i.type] || esc(i.type)} • ${new Date(i.created_at).toLocaleString([], { dateStyle: 'short', timeStyle: 'short' })}</div>
      ${i.admin_notes ? `<div class="text-xs text-slate-700 mt-1 whitespace-pre-wrap"><b>Admin notes:</b> ${esc(i.admin_notes)}</div>` : ''}
    </div>`).join('') || '<div class="text-slate-500">No reports yet.</div>';
}
function issueStatusChip(st) {
  const cls = { open: 'bg-amber-100 text-amber-800', in_progress: 'bg-blue-100 text-blue-800', done: 'bg-green-100 text-green-800', wont_fix: 'bg-slate-200 text-slate-700' }[st] || 'bg-slate-100';
  return `<span class="text-xs px-2 py-0.5 rounded-full whitespace-nowrap ${cls}">${ISSUE_STATUS[st] || esc(st)}</span>`;
}
async function loadIssues(countOnly) {
  if (!hasRole('admin') || !S.online) { if (!countOnly) renderIssues(); return; }
  const { data, error } = await sb.from('issues').select('*').order('created_at', { ascending: false }).limit(1000);
  if (error) { if (!countOnly) $('issList').innerHTML = `<p class="text-red-600">Couldn't load issues: ${esc(error.message)}</p>`; return; }
  S.issues = data || [];
  updateIssuesBadge();
  if (S.tab === 'issues') renderIssues();
}
function updateIssuesBadge() {
  const n = (S.issues || []).filter(i => i.status === 'open').length, b = $('issuesBadge');
  b.textContent = n; b.classList.toggle('hidden', !n || S.role !== 'admin');
}
function renderIssues() {
  const el = $('issList'); if (!el) return;
  if (!hasRole('admin')) { el.innerHTML = '<p class="text-slate-500">Switch to Admin mode to see all issues.</p>'; $('issCounts').textContent = ''; return; }
  if (!S.issues) { el.innerHTML = `<p class="text-slate-500">${S.online ? 'Loading…' : 'Issues are available when online.'}</p>`; return; }
  const all = S.issues, f = $('issFilter').value;
  const c = st => all.filter(i => i.status === st).length;
  $('issCounts').innerHTML = `<b>${c('open')} open</b> • ${c('in_progress')} in progress • ${c('done')} done • ${c('wont_fix')} won't fix • ${all.length} total`;
  const list = all.filter(i => f === 'all' || (f === 'active' ? ['open', 'in_progress'].includes(i.status) : i.status === f));
  const sel = (cls, map, cur) => `<select class="${cls} border rounded px-2 py-1">${Object.entries(map).map(([k, v]) => `<option value="${k}" ${k === cur ? 'selected' : ''}>${v}</option>`).join('')}</select>`;
  el.innerHTML = list.map(i => {
    const ctx = i.context || {};
    const ctxText = Object.entries(ctx).map(([k, v]) => `${k}: ${typeof v === 'object' ? JSON.stringify(v) : v ?? ''}`).join('\n');
    return `<div class="border rounded-lg p-3 ${i.priority === 'high' && i.status === 'open' ? 'border-red-300' : ''}" data-issue="${i.id}">
      <div class="flex flex-wrap justify-between gap-2">
        <div class="font-semibold min-w-0 break-words">${esc(i.title)}</div>
        <div class="flex gap-1 items-center">${issueStatusChip(i.status)}<span class="text-xs px-2 py-0.5 rounded-full ${i.priority === 'high' ? 'bg-red-100 text-red-800' : 'bg-slate-100 text-slate-700'}">${ISSUE_PRI[i.priority] || esc(i.priority)}</span></div>
      </div>
      <div class="text-xs text-slate-500">${ISSUE_TYPE[i.type] || esc(i.type)} • ${esc(i.reporter_name || '')}${i.reporter_email && i.reporter_email !== i.reporter_name ? ' &lt;' + esc(i.reporter_email) + '&gt;' : ''} • ${new Date(i.created_at).toLocaleString([], { dateStyle: 'short', timeStyle: 'short' })}${ctx.view ? ` • ${esc(ctx.view)} / ${esc(ctx.mode || '')}` : ''}${ctx.tournament_name ? ' • ' + esc(ctx.tournament_name) : ''}</div>
      ${i.description ? `<div class="text-sm mt-2 whitespace-pre-wrap break-words">${esc(i.description)}</div>` : ''}
      ${ctxText ? `<details class="text-xs text-slate-500 mt-1"><summary class="cursor-pointer">Details</summary><pre class="whitespace-pre-wrap bg-slate-50 rounded p-2 mt-1">${esc(ctxText)}</pre></details>` : ''}
      <div class="flex flex-wrap gap-2 items-end mt-2 text-sm">
        <label class="text-xs text-slate-600">Status<br>${sel('is-status', ISSUE_STATUS, i.status)}</label>
        <label class="text-xs text-slate-600">Priority<br>${sel('is-pri', ISSUE_PRI, i.priority)}</label>
        <label class="text-xs text-slate-600 flex-1 min-w-[12rem]">Admin notes (the reporter can see these)
          <textarea class="is-notes w-full border rounded px-2 py-1 text-sm" rows="2" maxlength="4000">${esc(i.admin_notes || '')}</textarea></label>
        <button onclick="saveIssue('${i.id}')" class="bg-blue-600 text-white px-3 py-1.5 rounded">Save</button>
      </div>
      ${i.updated_at && i.updated_at !== i.created_at && new Date(i.updated_at) - new Date(i.created_at) > 2000 ? `<div class="text-xs text-slate-400 mt-1">Updated ${new Date(i.updated_at).toLocaleString([], { dateStyle: 'short', timeStyle: 'short' })}</div>` : ''}
    </div>`;
  }).join('') || '<p class="text-slate-500">No issues here.</p>';
}
async function saveIssue(id) {
  if (!hasRole('admin')) return;
  const box = document.querySelector(`[data-issue="${id}"]`);
  const patch = { status: box.querySelector('.is-status').value, priority: box.querySelector('.is-pri').value, admin_notes: box.querySelector('.is-notes').value.trim() || null };
  const { data, error } = await sb.from('issues').update(patch).eq('id', id).select().maybeSingle();
  if (error || !data) return toast(error ? error.message : 'Not saved – Admin mode may have locked. Enter the PIN again.', false);
  const i = S.issues.findIndex(x => x.id === id); if (i >= 0) S.issues[i] = data;
  updateIssuesBadge(); renderIssues(); toast('Issue saved.');
}
document.addEventListener('keydown', e => { if (e.key === 'Escape' && !$('issueModal').classList.contains('hidden')) closeIssueModal(); });


// ---------------------------------------------------------------- raffle winners (admin)
let rfLinkedParticipantId = null;
function onRaffleWinnerNameInput() {
  if (!rfLinkedParticipantId) return;
  const p = S.participants.find(x => x.id === rfLinkedParticipantId);
  if (!p || p.display_name.toLowerCase() !== $('rfWinnerName').value.trim().toLowerCase()) rfLinkedParticipantId = null;
}
function lookupRaffleAngler() {
  const raw = ($('rfLookup')?.value || '').trim();
  if (!raw) { $('rfLookupMsg').textContent = ''; return; }
  const code = normCode(S.t?.year, raw);
  const p = (code && S.participants.find(x => x.participant_code === code))
    || S.participants.find(x => x.display_name.toLowerCase().includes(raw.toLowerCase()));
  if (!p) { $('rfLookupMsg').textContent = 'No participant found for "' + raw + '"'; return; }
  rfLinkedParticipantId = p.id;
  $('rfWinnerName').value = p.display_name;
  $('rfLookupMsg').textContent = `Auto-filled from ${p.display_name} (${p.participant_code || 'no #'})`;
  $('rfLookup').value = '';
  $('rfPrizeName').focus();
}
function renderRaffleAdmin() {
  const el = $('rfList'); if (!el) return;
  if (!hasRole('admin')) { el.innerHTML = '<p class="text-slate-500">Admin mode required.</p>'; return; }
  const list = (S.raffleWinners || []).slice().sort((a, b) => (b.created_at || '').localeCompare(a.created_at || ''));
  $('rfCount').textContent = `${list.length} winner${list.length === 1 ? '' : 's'}`;
  if ($('rfSales')) $('rfSales').textContent = 'Raffle sales: ' + (raffleSalesText() || 'no raffle tickets sold yet') + ' • ' + RAFFLE_PRICE_NOTE;
  el.innerHTML = list.map(w => `
    <div class="border rounded-lg p-3 flex flex-wrap gap-2 items-center" data-rw="${w.id}">
      <input class="rw-name flex-1 min-w-[10rem] border rounded px-2.5 py-1.5 text-sm" value="${esc(w.winner_name)}" maxlength="120" aria-label="Winner name">
      <input class="rw-prize flex-1 min-w-[12rem] border rounded px-2.5 py-1.5 text-sm" value="${esc(w.prize_name)}" maxlength="160" aria-label="Prize name">
      <button type="button" onclick="saveRaffleWinner('${w.id}')" class="px-3 py-1.5 bg-blue-600 text-white rounded text-sm">Save</button>
      <button type="button" onclick="deleteRaffleWinner('${w.id}')" class="px-3 py-1.5 border border-red-300 text-red-700 hover:bg-red-50 rounded text-sm">Delete</button>
    </div>`).join('') || '<p class="text-slate-500 text-sm">No raffle winners added yet.</p>';
}
async function addRaffleWinner() {
  if (!hasRole('admin') || !S.tid) return;
  const winner_name = $('rfWinnerName').value.trim();
  const prize_name = $('rfPrizeName').value.trim();
  if (!winner_name) return msg('rfMsg', 'Enter a winner name.', false);
  if (!prize_name) return msg('rfMsg', 'Enter a prize name.', false);
  if (!S.online) return msg('rfMsg', 'Adding raffle winners requires an internet connection.', false);
  $('rfAddBtn').disabled = true;
  const { data, error } = await sb.from('raffle_winners').insert({
    tournament_id: S.tid, winner_name, prize_name, participant_id: rfLinkedParticipantId || null
  }).select().single();
  $('rfAddBtn').disabled = false;
  if (error) return msg('rfMsg', error.message, false);
  S.raffleWinners = [data, ...(S.raffleWinners || []).filter(x => x.id !== data.id)];
  rfLinkedParticipantId = null;
  $('rfWinnerName').value = ''; $('rfPrizeName').value = ''; $('rfLookupMsg').textContent = '';
  saveCache(); renderRaffleAdmin();
  msg('rfMsg', `Added ${winner_name} — ${prize_name}.`);
  $('rfWinnerName').focus();
}
async function saveRaffleWinner(id) {
  if (!hasRole('admin')) return;
  const box = document.querySelector(`[data-rw="${id}"]`);
  if (!box) return;
  const winner_name = box.querySelector('.rw-name').value.trim();
  const prize_name = box.querySelector('.rw-prize').value.trim();
  if (!winner_name || !prize_name) return toast('Winner name and prize name are required.', false);
  const { data, error } = await sb.from('raffle_winners').update({ winner_name, prize_name }).eq('id', id).select().maybeSingle();
  if (error || !data) return toast(error ? error.message : 'Not saved – Admin mode may have locked. Enter the PIN again.', false);
  const i = S.raffleWinners.findIndex(x => x.id === id);
  if (i >= 0) S.raffleWinners[i] = data;
  saveCache(); renderRaffleAdmin(); toast('Raffle winner updated.');
}
async function deleteRaffleWinner(id) {
  if (!hasRole('admin')) return;
  if (!confirm('Remove this raffle winner from the leaderboard?')) return;
  const { error } = await sb.from('raffle_winners').delete().eq('id', id);
  if (error) return toast(error.message, false);
  S.raffleWinners = (S.raffleWinners || []).filter(x => x.id !== id);
  saveCache(); renderRaffleAdmin(); toast('Raffle winner removed.');
}

// ---------------------------------------------------------------- startup
document.addEventListener('DOMContentLoaded', async () => {
  if (SCREEN_MODE) document.body.classList.add('screen-mode');
  if (BOARD_MODE) { document.body.classList.add('board-mode'); document.title = 'Leaderboard'; }
  $('stationName').value = LS.get('ift.station', '') || '';
  if ($('autoPrint')) $('autoPrint').checked = autoPrintOn();
  if ($('usePrintHelper')) $('usePrintHelper').checked = usePrintHelper();
  if ($('ticketFormat')) $('ticketFormat').value = ticketFormat();
  updateReprintBtn();
  renderConn();
  const { data } = await sb.auth.getSession();
  await onSession(data.session);
  sb.auth.onAuthStateChange((event, session) => {
    if (event === 'SIGNED_IN' && session?.user?.id !== S.user?.id) setTimeout(() => onSession(session), 0);
    else if (event === 'SIGNED_OUT') setTimeout(() => { unsubscribeRealtime(); onSession(null); }, 0);
    else if (session) S.session = session;
  });
});
