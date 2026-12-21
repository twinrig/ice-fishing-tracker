using System.Text.Json;
using System.Text.Json.Nodes;
using IceFishWeighIn.Core.Printing;

namespace IceFishWeighIn.Core;

/// <summary>The staff station: sign-in, Admin/Normal mode, tournament data (cached for offline), the upload
/// queue and printing. Rules stay in the database: ticket numbers come from the catches trigger, participant
/// numbers / ages / divisions from the participants triggers, permissions from RLS + the admin PIN unlock,
/// and leaderboards from get_leaderboard. Client-side checks only mirror the web app's form checks.</summary>
public sealed partial class WeighInService
{
    public SupabaseClient Api { get; }
    public LocalStore Store { get; }
    public StationSettings Settings { get; private set; }
    public TicketPrinter Printer { get; }

    public CachedProfile? Profile { get; private set; }
    public TournamentCache Data { get; private set; } = new();
    public Guid? TournamentId { get; private set; }
    public bool Online { get; private set; } = true;
    public bool NeedsSignIn => Api.Session == null;
    public List<PendingOp> Queue { get; private set; }
    public List<PendingOp> Failed { get; private set; }
    public string? LastError { get; private set; }
    /// <summary>One-off notice for the UI (e.g. "Admin mode locked after 10 minutes without activity.").</summary>
    public string? Notice { get; set; }

    readonly Dictionary<Guid, int> _printed;
    readonly SemaphoreSlim _flushLock = new(1, 1), _loadLock = new(1, 1);

    public event Action? Changed;
    void Notify() => Changed?.Invoke();

    string SettingsPath => Path.Combine(Store.Dir, "settings.json");

    public WeighInService(SupabaseClient? api = null, LocalStore? store = null)
    {
        Store = store ?? new LocalStore();
        Api = api ?? new SupabaseClient();
        Settings = StationSettings.Load(SettingsPath);
        Printer = new TicketPrinter(() => Settings);
        Queue = Store.LoadQueue();
        Failed = Store.LoadFailed();
        _printed = Store.LoadPrinted();
        Api.SessionChanged += s => Store.SaveSession(s);
    }

    public void SaveSettings(StationSettings s)
    {
        Settings = s;
        s.Save(SettingsPath);
        Notify();
    }
    void PersistSettings() => Settings.Save(SettingsPath);

    public string Weigher => Profile?.DisplayName ?? Profile?.Email ?? "";

    // ------------------------------------------------------------------ roles (same model as the web)
    /// <summary>admin stays admin; every other role (normal, older gate/weigh/screen) is Normal.</summary>
    public static List<string> NormalizeRoles(IEnumerable<string> roles) => roles.Select(r => r == "admin" ? "admin" : "normal").Distinct().ToList();
    public List<string> Roles => NormalizeRoles(Profile?.Roles ?? []);
    public bool IsStaff => Roles.Count > 0;
    public bool IsAdminAccount => Roles.Contains("admin");
    /// <summary>Modes this account can use: admin accounts get Admin + Normal; others Normal only.</summary>
    public List<string> AvailableModes => IsAdminAccount ? ["admin", "normal"] : Roles.Contains("normal") ? ["normal"] : [];
    public string Mode { get; private set; } = "normal";
    /// <summary>Admin-only screens/actions: an admin account, in Admin mode (PIN-unlocked).</summary>
    public bool AdminMode => Mode == "admin" && IsAdminAccount;
    /// <summary>Normal rights (registration, weigh-in incl. ticket edits): any staff account.</summary>
    public bool CanWork => IsStaff;

    // ------------------------------------------------------------------ start / auth
    public async Task StartAsync()
    {
        var s = Store.LoadSession();
        Profile = Store.LoadProfile();
        if (s == null || Profile == null || Profile.UserId != s.UserId) { Api.RestoreSession(null); Profile = null; Notify(); return; }
        Api.RestoreSession(s);
        var tid = Settings.TournamentId ?? Profile.Tournaments.FirstOrDefault()?.Id;
        if (tid is Guid t) LoadFromCache(t);
        try
        {
            await Api.RefreshAsync();
            await LoadProfileAsync();
            SetOnline(true);
        }
        catch (OfflineException) { SetOnline(false); }
        catch (ApiException) { await SignOutAsync(); return; }
        await RestoreModeAsync();
        await SelectTournamentAsync(PickTournament());
    }

    public async Task SignInAsync(string email, string password)
    {
        await Api.SignInAsync(email.Trim(), password);
        try { await LoadProfileAsync(); }
        catch { await Api.SignOutAsync(); Profile = null; throw; }
        SetOnline(true);
        await RestoreModeAsync();
        await SelectTournamentAsync(PickTournament());
        _ = FlushAsync();
    }

    public async Task SignOutAsync()
    {
        if (AdminMode) { try { await Api.RpcAsync("lock_admin", new { }); } catch { } }
        SetModeLocal("normal", null);
        await Api.SignOutAsync();
        Profile = null;
        Store.SaveProfile(null);
        Notify();
    }

    async Task LoadProfileAsync()
    {
        var s = Api.Session!;
        var roles = await Api.GetAsync<StaffRole>($"staff_roles?select=role,display_name&user_id=eq.{s.UserId}");
        if (NormalizeRoles(roles.Select(r => r.Role)).Count == 0)
            throw new ApiException(403, "no_role", "This account isn't set up as tournament staff (no staff role yet). Ask an admin to add it.");
        var tournaments = await Api.GetAsync<Tournament>("tournaments?select=id,name,year,status,public_visible&order=year.desc,created_at.desc");
        Profile = new CachedProfile
        {
            UserId = s.UserId, Email = s.Email, Roles = roles.Select(r => r.Role).Distinct().ToList(),
            DisplayName = roles.Select(r => r.DisplayName).FirstOrDefault(n => !string.IsNullOrWhiteSpace(n)),
            Tournaments = tournaments,
        };
        Store.SaveProfile(Profile);
        Notify();
    }

    public async Task ReloadTournamentListAsync()
    {
        try { await LoadProfileAsync(); SetOnline(true); }
        catch (OfflineException) { SetOnline(false); }
    }

    Guid? PickTournament()
    {
        var list = Profile?.Tournaments ?? [];
        return list.FirstOrDefault(t => t.Id == TournamentId)?.Id
            ?? list.FirstOrDefault(t => t.Id == Settings.TournamentId)?.Id
            ?? list.FirstOrDefault(t => t.Status == "active")?.Id
            ?? list.FirstOrDefault()?.Id;
    }

    // ------------------------------------------------------------------ tournament data
    public async Task SelectTournamentAsync(Guid? tid)
    {
        TournamentId = tid;
        if (tid is Guid t && Settings.TournamentId != t) { Settings.TournamentId = t; PersistSettings(); }
        if (tid is Guid id) LoadFromCache(id); else Data = new TournamentCache();
        Notify();
        await RefreshAsync();
    }

    void LoadFromCache(Guid tid)
    {
        TournamentId = tid;
        Data = Store.LoadCache(tid) ?? new TournamentCache { Tournament = Profile?.Tournaments.FirstOrDefault(x => x.Id == tid) };
        MergeLocal();
    }

    public async Task RefreshAsync()
    {
        if (TournamentId is not Guid tid || Api.Session == null) return;
        if (!await _loadLock.WaitAsync(0)) return;
        try
        {
            var t = (await Api.GetAsync<Tournament>($"tournaments?select=*&id=eq.{tid}")).FirstOrDefault();
            if (t == null)
            {
                LastError = "This tournament no longer exists or isn't visible to this account.";
                ForgetTournament(tid);
                await ReloadTournamentListAsync();
                TournamentId = null;
                Notify();
                return;
            }
            var species = await Api.GetAsync<Species>($"species?select=id,name,sort_order&tournament_id=eq.{tid}&order=sort_order,name");
            var parts = await Api.GetAllAsync<Participant>("participants", $"tournament_id=eq.{tid}", "created_at,id");
            var catches = await Api.GetAllAsync<Catch>("catches", $"tournament_id=eq.{tid}", "created_at,id");
            if (TournamentId != tid) return;
            Data = new TournamentCache { Tournament = t, Species = species, Participants = parts, Catches = catches };
            Store.SaveCache(tid, Data);
            MergeLocal();
            LastError = null;
            SetOnline(true);
            _ = EnsureCodePoolAsync();
            _ = LoadRaffleSalesAsync();
        }
        catch (OfflineException) { SetOnline(false); }
        catch (ApiException e) { LastError = e.Message; if (e.IsAuth) await SignOutAsync(); }
        finally { _loadLock.Release(); Notify(); }
    }

    /// <summary>Drop everything this laptop keeps for a tournament that no longer exists.</summary>
    void ForgetTournament(Guid tid)
    {
        Queue.RemoveAll(o => o.Tid == tid); Failed.RemoveAll(o => o.Tid == tid);
        Store.SaveQueue(Queue); Store.SaveFailed(Failed);
        Store.DeleteCache(tid);
        if (Settings.TournamentId == tid) { Settings.TournamentId = null; PersistSettings(); }
        if (Profile != null) { Profile.Tournaments.RemoveAll(t => t.Id == tid); Store.SaveProfile(Profile); }
        if (TournamentId == tid) Data = new TournamentCache();
    }

    void SetOnline(bool v) { if (Online != v) { Online = v; Notify(); } }

    // ------------------------------------------------------------------ local view of queued changes
    /// <summary>Show queued (and failed) changes on top of the server rows.</summary>
    void MergeLocal()
    {
        if (TournamentId is not Guid tid) return;
        foreach (var c in Data.Catches) { c.Pending = false; c.Failed = false; }
        foreach (var p in Data.Participants) { p.Pending = false; p.Failed = false; }
        foreach (var op in Queue.Where(o => o.Tid == tid)) ApplyLocal(op, pending: true);
        foreach (var op in Failed.Where(o => o.Tid == tid))
        {
            if (op.Kind == "insert") ApplyLocal(op, pending: false);
            if (op.Table == "catches") { if (Data.Catches.FirstOrDefault(c => c.Id == op.TargetId) is { } c) c.Failed = true; }
            else if (Data.Participants.FirstOrDefault(p => p.Id == op.TargetId) is { } p) p.Failed = true;
        }
    }

    void ApplyLocal(PendingOp op, bool pending)
    {
        if (op.Tid != TournamentId) return;
        if (op.Table == "catches")
        {
            if (op.Kind == "insert" && op.Catch != null)
            {
                var i = Data.Catches.FindIndex(c => c.Id == op.Catch.Id);
                if (i < 0) { op.Catch.Pending = pending; Data.Catches.Add(op.Catch); }
                else if (pending) Data.Catches[i].Pending = true;
            }
            else if (op.Kind == "update" && op.Patch != null)
            {
                var i = Data.Catches.FindIndex(c => c.Id == op.Id);
                if (i >= 0) { var m = MergePatch(Data.Catches[i], op.Patch); m.Pending = pending || Data.Catches[i].Pending; Data.Catches[i] = m; }
            }
        }
        else if (op.Table == "participants")
        {
            if (op.Kind == "insert" && op.Row != null)
            {
                var p = op.Row.Deserialize<Participant>(Json.Options)!;
                var i = Data.Participants.FindIndex(x => x.Id == p.Id);
                if (i < 0) { p.Pending = pending; Data.Participants.Add(p); }
                else if (pending) Data.Participants[i].Pending = true;
            }
            else if (op.Kind == "update" && op.Patch != null)
            {
                var i = Data.Participants.FindIndex(x => x.Id == op.Id);
                if (i >= 0) { var m = MergePatch(Data.Participants[i], op.Patch); m.Pending = pending || Data.Participants[i].Pending; Data.Participants[i] = m; }
            }
        }
    }

    internal static T MergePatch<T>(T obj, JsonObject patch)
    {
        var j = JsonSerializer.SerializeToNode(obj, Json.Options)!.AsObject();
        foreach (var kv in patch) j[kv.Key] = kv.Value?.DeepClone();
        return j.Deserialize<T>(Json.Options)!;
    }

    // ------------------------------------------------------------------ lookups
    public Participant? FindParticipant(string raw)
    {
        var code = Codes.NormalizeParticipantCode(Data.Tournament?.Year, raw);
        return code == null ? null : Data.Participants.FirstOrDefault(p => p.ParticipantCode == code);
    }

    public IEnumerable<Participant> SearchParticipants(string text)
    {
        var q = (text ?? "").Trim();
        if (q.Length == 0) return [];
        var code = Codes.NormalizeParticipantCode(Data.Tournament?.Year, q);
        return Data.Participants
            .Where(p => (code != null && p.ParticipantCode == code) || p.DisplayName.Contains(q, StringComparison.OrdinalIgnoreCase)
                        || (p.ParticipantCode ?? "").Contains(q, StringComparison.OrdinalIgnoreCase))
            .OrderBy(p => p.DisplayName, StringComparer.OrdinalIgnoreCase).Take(50);
    }

    public Species? SpeciesById(Guid id) => Data.Species.FirstOrDefault(s => s.Id == id);
    public Participant? ParticipantById(Guid id) => Data.Participants.FirstOrDefault(p => p.Id == id);

    public IEnumerable<Catch> RecentCatches(int limit = 100) => Data.Catches
        .OrderByDescending(c => c.WeighedAt).ThenByDescending(c => c.TicketNo ?? int.MaxValue).Take(limit);

    // ------------------------------------------------------------------ weigh-in
    public static string? ValidateWeight(string? text, out decimal lbs)
    {
        lbs = 0;
        if (!decimal.TryParse((text ?? "").Trim(), System.Globalization.NumberStyles.Number, System.Globalization.CultureInfo.InvariantCulture, out var w))
            return "Enter a weight in pounds (e.g. 2.35)";
        w = Math.Round(w, 2, MidpointRounding.AwayFromZero);
        if (w <= 0) return "Enter a weight in pounds (e.g. 2.35)";
        if (w > 500) return "Weight must be 500 lbs or less";
        lbs = w;
        return null;
    }

    /// <summary>Saves the weigh-in to the local queue first, then uploads. When online, waits up to ~3 s for
    /// the server's ticket number so it can go on the paper.</summary>
    public async Task<Catch> RecordWeighInAsync(Participant p, Guid speciesId, decimal lbs)
    {
        if (TournamentId is not Guid tid) throw new InvalidOperationException("Pick a tournament first.");
        if (!Data.Species.Any(s => s.Id == speciesId)) throw new InvalidOperationException("Pick a species.");
        var c = new Catch
        {
            Id = Guid.NewGuid(), TournamentId = tid, ParticipantId = p.Id, SpeciesId = speciesId, WeightLbs = lbs,
            Station = string.IsNullOrWhiteSpace(Settings.Station) ? null : Settings.Station.Trim(),
            WeighedAt = DateTimeOffset.UtcNow, Pending = true,
        };
        Queue.Add(new PendingOp { Kind = "insert", Table = "catches", Catch = c, TournamentId = tid });
        Store.SaveQueue(Queue);
        Data.Catches.Add(c);
        Notify();
        var flush = FlushAsync();
        await Task.WhenAny(flush, Task.Delay(3000));
        return c;
    }

    /// <summary>Queue any other change (participant insert, ticket/participant update) and try to upload.</summary>
    void Enqueue(PendingOp op)
    {
        op.TournamentId ??= TournamentId;
        Queue.Add(op);
        Store.SaveQueue(Queue);
        ApplyLocal(op, pending: true);
        Notify();
        _ = FlushAsync();
    }

    public async Task FlushAsync()
    {
        if (Api.Session == null || Queue.Count == 0) return;
        if (!await _flushLock.WaitAsync(0)) return;
        try
        {
            while (Queue.Count > 0)
            {
                var op = Queue[0];
                try
                {
                    op.Attempts++;
                    await UploadAsync(op);
                    Queue.RemoveAt(0);
                    Store.SaveQueue(Queue);
                    if (StillQueuedAny(op)) MergeLocal(); // later queued edits of the same row stay visible
                    SetOnline(true);
                }
                catch (OfflineException) { SetOnline(false); Store.SaveQueue(Queue); break; }
                catch (ApiException e) when (e.IsAuth) { LastError = "Sign in again to upload waiting changes."; await SignOutAsync(); break; }
                catch (ApiException e)
                {
                    op.Error = e.Message;
                    Queue.RemoveAt(0); Failed.Add(op);
                    Store.SaveQueue(Queue); Store.SaveFailed(Failed);
                    MarkFailed(op);
                }
                Notify();
            }
        }
        finally { _flushLock.Release(); Notify(); }
    }

    async Task UploadAsync(PendingOp op)
    {
        if (op.Table == "catches" && op.Kind == "insert" && op.Catch != null)
        {
            var (ticketNo, status) = await Api.UpsertCatchAsync(op.Catch);
            op.Catch.TicketNo = ticketNo;
            if (status != null) op.Catch.Status = status;
            op.Catch.Pending = false;
            if (op.Catch.TournamentId == TournamentId)
            {
                var i = Data.Catches.FindIndex(x => x.Id == op.Catch.Id);
                if (i >= 0) { Data.Catches[i].TicketNo = ticketNo; if (status != null) Data.Catches[i].Status = status; Data.Catches[i].Pending = StillQueued(op); }
                else Data.Catches.Add(op.Catch);
                Store.SaveCache(op.Catch.TournamentId, Data);
            }
            return;
        }
        if (op.Table == "participants" && op.Kind == "insert" && op.Row != null)
        {
            await Api.InsertIgnoreDuplicatesAsync("participants", new[] { op.Row });
            var id = op.TargetId;
            var server = (await Api.GetAsync<Participant>($"participants?select=*&id=eq.{id}")).FirstOrDefault();
            if (server != null) ReplaceLocal(server, StillQueued(op));
            return;
        }
        if (op.Kind == "update" && op.Patch != null && op.Id is Guid uid)
        {
            var rows = await Api.PatchAsync<JsonObject>($"{op.Table}?id=eq.{uid}", op.Patch);
            if (rows.Count == 0) throw new ApiException(403, "NOROWS", "Not permitted, or the row does not exist");
            if (op.Table == "catches") ReplaceLocal(rows[0].Deserialize<Catch>(Json.Options)!, StillQueued(op));
            else ReplaceLocal(rows[0].Deserialize<Participant>(Json.Options)!, StillQueued(op));
            return;
        }
        throw new ApiException(400, "bad_op", "Unknown queued change");
    }

    bool StillQueuedAny(PendingOp done) => Queue.Any(o => o.TargetId == done.TargetId);
    bool StillQueued(PendingOp done) => Queue.Any(o => o != done && o.TargetId == done.TargetId);

    void ReplaceLocal(Catch c, bool pending)
    {
        if (c.TournamentId != TournamentId) return;
        var i = Data.Catches.FindIndex(x => x.Id == c.Id);
        c.Pending = pending;
        if (i >= 0) Data.Catches[i] = c; else Data.Catches.Add(c);
        Store.SaveCache(c.TournamentId, Data);
    }

    void ReplaceLocal(Participant p, bool pending)
    {
        if (p.TournamentId != TournamentId) return;
        var i = Data.Participants.FindIndex(x => x.Id == p.Id);
        p.Pending = pending;
        if (i >= 0) Data.Participants[i] = p; else Data.Participants.Add(p);
        Store.SaveCache(p.TournamentId, Data);
    }

    void MarkFailed(PendingOp op)
    {
        if (op.Table == "catches") { if (Data.Catches.FirstOrDefault(c => c.Id == op.TargetId) is { } c) { c.Pending = false; c.Failed = true; } }
        else if (Data.Participants.FirstOrDefault(p => p.Id == op.TargetId) is { } p) { p.Pending = false; p.Failed = true; }
    }

    public string Describe(PendingOp op)
    {
        if (op.Table == "participants" && op.Kind == "insert")
            return $"New participant: {op.Row?["display_name"]} {op.Row?["participant_code"]?.ToString() ?? "(number pending)"}";
        if (op.Table == "participants") return $"Participant update ({string.Join(", ", op.Patch?.Select(k => k.Key) ?? [])})";
        if (op.Kind == "insert" && op.Catch != null)
            return $"Weigh-in: {ParticipantById(op.Catch.ParticipantId)?.DisplayName ?? "?"} {Codes.FormatLbs(op.Catch.WeightLbs)} ({CentralTime.FormatTime(op.Catch.WeighedAt)})";
        var c = Data.Catches.FirstOrDefault(x => x.Id == op.Id);
        var st = op.Patch?["status"]?.ToString();
        return $"Ticket {(c != null ? Codes.TicketLabel(c) : "")} {(st == "voided" ? "void" : st == "active" ? "restore" : "edit")} ({string.Join(", ", op.Patch?.Select(k => k.Key) ?? [])})";
    }

    public async Task RetryFailedAsync()
    {
        foreach (var f in Failed) f.Error = null;
        Queue.AddRange(Failed); Failed.Clear();
        Store.SaveQueue(Queue); Store.SaveFailed(Failed);
        MergeLocal();
        Notify();
        await FlushAsync();
    }

    public void DiscardFailed()
    {
        Failed.Clear(); Store.SaveFailed(Failed);
        if (TournamentId is Guid tid) { Data = Store.LoadCache(tid) ?? new TournamentCache(); MergeLocal(); }
        Notify();
        _ = RefreshAsync();
    }

    // ------------------------------------------------------------------ printing
    public int TimesPrinted(Guid catchId) => _printed.TryGetValue(catchId, out var n) ? n : 0;

    public TicketData TicketFor(Catch c, bool reprint) =>
        TicketData.From(c, ParticipantById(c.ParticipantId), SpeciesById(c.SpeciesId), Data.Tournament, Weigher, reprint);

    /// <summary>One print attempt. Any print after the first is marked REPRINT on the paper.</summary>
    public async Task PrintAsync(Catch c, bool withBackup = false)
    {
        if (!withBackup) { await PrintPrimaryAsync(c); return; }
        Exception? primaryError = null;
        try { await PrintPrimaryAsync(c); }
        catch (Exception e) { primaryError = e; }
        var warning = await PrintBackupAsync(c);
        if (primaryError != null)
        {
            System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(primaryError).Throw();
        }
        BackupWarning = warning;
    }

    /// <summary>Set by the last weigh-in print that included the backup printer: a message when the backup copy
    /// failed (the weigh-in and the primary print are not affected), otherwise null.</summary>
    public string? BackupWarning { get; private set; }

    public void ClearBackupWarning() => BackupWarning = null;

    /// <summary>Sends a copy of the weigh ticket to the backup / audit printer when it is enabled.
    /// Never throws: returns null on success or when disabled, or a warning message on failure.</summary>
    public async Task<string?> PrintBackupAsync(Catch c)
    {
        var b = Settings.BackupPrinter;
        if (b is not { Enabled: true } || b.PrintMode == PrintMode.Off) return null;
        try
        {
            var bs = b.ToStationSettings(Settings);
            var backup = BackupPrinterFactory?.Invoke(() => bs) ?? new TicketPrinter(() => bs);
            // The audit copy is the original ticket, never marked REPRINT.
            await backup.PrintAsync(TicketFor(c, reprint: false)).WaitAsync(BackupTimeout);
            return null;
        }
        catch (Exception e)
        {
            return "Backup / audit printer failed: " + (e is TimeoutException ? "it timed out." : e.Message);
        }
    }

    /// <summary>Tests can swap in a fake backup printer (TicketPrinter is sealed, so this is only useful for wrappers).</summary>
    public Func<Func<StationSettings>, TicketPrinter>? BackupPrinterFactory { get; set; }
    public TimeSpan BackupTimeout { get; set; } = TimeSpan.FromSeconds(45);

    async Task PrintPrimaryAsync(Catch c)
    {
        var reprint = TimesPrinted(c.Id) > 0;
        var ticket = TicketFor(c, reprint);
        _printed[c.Id] = TimesPrinted(c.Id) + 1;
        Store.SavePrinted(_printed);
        try { await Printer.PrintAsync(ticket); }
        catch (PrintException e) when (!e.Sent)
        {
            if ((_printed[c.Id] -= 1) <= 0) _printed.Remove(c.Id);
            Store.SavePrinted(_printed);
            throw;
        }
        finally { Notify(); }
    }

    /// <summary>Angler ticket, 62 × 29 mm (name, #, Code 128 barcode; no QR).</summary>
    public Task PrintBadgeAsync(Participant p)
    {
        if (string.IsNullOrEmpty(p.ParticipantCode)) throw new PrintException("This participant has no badge number yet (it's assigned when it uploads).", sent: false);
        var card = BadgeData.From(p, Data.Tournament);
        return Printer.PrintAnglerTicketAsync(card);
    }
}
