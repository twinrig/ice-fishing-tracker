using IceFishWeighIn.Core.Printing;

namespace IceFishWeighIn.Core;

/// <summary>The weigh-in station: sign-in, tournament data (cached for offline), the upload queue and printing.
/// Rules stay in the database: ticket numbers come from the server's catches trigger, divisions from the
/// participants table, and leaderboards/tie-breaks from get_leaderboard on the web.</summary>
public sealed class WeighInService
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
    public List<PendingWeighIn> Queue { get; private set; }
    public List<PendingWeighIn> Failed { get; private set; }
    public string? LastError { get; private set; }

    readonly Dictionary<Guid, int> _printed;
    readonly SemaphoreSlim _flushLock = new(1, 1), _loadLock = new(1, 1);

    /// <summary>Raised after any state change (data, queue, online). UI re-renders.</summary>
    public event Action? Changed;
    void Notify() => Changed?.Invoke();

    public WeighInService(SupabaseClient? api = null, LocalStore? store = null)
    {
        Store = store ?? new LocalStore();
        Api = api ?? new SupabaseClient();
        Settings = StationSettings.Load(Path.Combine(Store.Dir, "settings.json"));
        Printer = new TicketPrinter(() => Settings);
        Queue = Store.LoadQueue();
        Failed = Store.LoadFailed();
        _printed = Store.LoadPrinted();
        Api.SessionChanged += s => Store.SaveSession(s);
    }

    public void SaveSettings(StationSettings s)
    {
        Settings = s;
        s.Save(Path.Combine(Store.Dir, "settings.json"));
        Notify();
    }

    public string Weigher => Profile?.DisplayName ?? Profile?.Email ?? "";

    // ------------------------------------------------------------------ start / auth
    /// <summary>Restore the saved session. Works offline with the cached profile + data.</summary>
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
        catch (ApiException) { await SignOutAsync(); return; } // refresh token revoked/expired
        await SelectTournamentAsync(PickTournament());
    }

    public async Task SignInAsync(string email, string password)
    {
        await Api.SignInAsync(email.Trim(), password);
        try { await LoadProfileAsync(); }
        catch { await Api.SignOutAsync(); Profile = null; throw; }
        SetOnline(true);
        await SelectTournamentAsync(PickTournament());
        _ = FlushAsync();
    }

    public async Task SignOutAsync()
    {
        await Api.SignOutAsync();
        Profile = null;
        Store.SaveProfile(null);
        Notify();
    }

    async Task LoadProfileAsync()
    {
        var s = Api.Session!;
        var roles = await Api.GetAsync<StaffRole>($"staff_roles?select=role,display_name&user_id=eq.{s.UserId}");
        if (!roles.Any(r => r.Role is "admin" or "normal"))
            throw new ApiException(403, "no_role", "This account isn't set up as tournament staff. Ask an admin to add it.");
        var tournaments = await Api.GetAsync<Tournament>("tournaments?select=id,name,year,status&order=year.desc,created_at.desc");
        Profile = new CachedProfile
        {
            UserId = s.UserId, Email = s.Email, Roles = roles.Select(r => r.Role).Distinct().ToList(),
            DisplayName = roles.Select(r => r.DisplayName).FirstOrDefault(n => !string.IsNullOrWhiteSpace(n)),
            Tournaments = tournaments,
        };
        Store.SaveProfile(Profile);
        Notify();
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
        if (tid is Guid t && Settings.TournamentId != t) { Settings.TournamentId = t; Settings.Save(Path.Combine(Store.Dir, "settings.json")); }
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

    /// <summary>Reload species, participants and weigh-ins from Supabase (no-op offline).</summary>
    public async Task RefreshAsync()
    {
        if (TournamentId is not Guid tid || Api.Session == null) return;
        if (!await _loadLock.WaitAsync(0)) return;
        try
        {
            var t = (await Api.GetAsync<Tournament>($"tournaments?select=id,name,year,status&id=eq.{tid}")).FirstOrDefault();
            if (t == null) { LastError = "This tournament no longer exists or isn't visible to this account."; Notify(); return; }
            var species = await Api.GetAsync<Species>($"species?select=id,name,sort_order&tournament_id=eq.{tid}&order=sort_order,name");
            var parts = await Api.GetAllAsync<Participant>("participants", $"tournament_id=eq.{tid}", "created_at,id");
            var catches = await Api.GetAllAsync<Catch>("catches", $"tournament_id=eq.{tid}", "created_at,id");
            if (TournamentId != tid) return;
            Data = new TournamentCache { Tournament = t, Species = species, Participants = parts, Catches = catches };
            Store.SaveCache(tid, Data);
            MergeLocal();
            LastError = null;
            SetOnline(true);
        }
        catch (OfflineException) { SetOnline(false); }
        catch (ApiException e) { LastError = e.Message; if (e.IsAuth) await SignOutAsync(); }
        finally { _loadLock.Release(); Notify(); }
    }

    /// <summary>Show weigh-ins that haven't uploaded yet (and failed ones) alongside server rows.</summary>
    void MergeLocal()
    {
        if (TournamentId is not Guid tid) return;
        var byId = Data.Catches.ToDictionary(c => c.Id);
        foreach (var c in Data.Catches) { c.Pending = false; c.Failed = false; }
        foreach (var q in Queue.Where(q => q.Catch.TournamentId == tid))
            if (!byId.ContainsKey(q.Catch.Id)) { q.Catch.Pending = true; q.Catch.Failed = false; Data.Catches.Add(q.Catch); byId[q.Catch.Id] = q.Catch; }
        foreach (var f in Failed.Where(q => q.Catch.TournamentId == tid))
            if (!byId.ContainsKey(f.Catch.Id)) { f.Catch.Failed = true; Data.Catches.Add(f.Catch); byId[f.Catch.Id] = f.Catch; }
    }

    void SetOnline(bool v) { if (Online != v) { Online = v; Notify(); } }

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

    /// <summary>Saves the weigh-in to the local queue first (so it survives a crash or no Wi-Fi), then uploads.
    /// When online, waits up to ~3 s for the server's ticket number so it can go on the paper.</summary>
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
        Queue.Add(new PendingWeighIn { Catch = c });
        Store.SaveQueue(Queue);
        Data.Catches.Add(c);
        Notify();
        var flush = FlushAsync();
        await Task.WhenAny(flush, Task.Delay(3000));
        return c;
    }

    /// <summary>Uploads queued weigh-ins in order. Network trouble → stay queued; server rejection → Failed list.</summary>
    public async Task FlushAsync()
    {
        if (Api.Session == null || Queue.Count == 0) return;
        if (!await _flushLock.WaitAsync(0)) return;
        try
        {
            while (Queue.Count > 0)
            {
                var item = Queue[0];
                try
                {
                    item.Attempts++;
                    var (ticketNo, status) = await Api.UpsertCatchAsync(item.Catch);
                    item.Catch.TicketNo = ticketNo;
                    if (status != null) item.Catch.Status = status;
                    item.Catch.Pending = false;
                    Queue.RemoveAt(0);
                    Store.SaveQueue(Queue);
                    UpdateCachedCatch(item.Catch);
                    SetOnline(true);
                }
                catch (OfflineException) { SetOnline(false); Store.SaveQueue(Queue); break; }
                catch (ApiException e) when (e.IsAuth) { LastError = "Sign in again to upload waiting weigh-ins."; await SignOutAsync(); break; }
                catch (ApiException e)
                {
                    item.Error = e.Message;
                    item.Catch.Pending = false; item.Catch.Failed = true;
                    Queue.RemoveAt(0); Failed.Add(item);
                    Store.SaveQueue(Queue); Store.SaveFailed(Failed);
                }
                Notify();
            }
        }
        finally { _flushLock.Release(); Notify(); }
    }

    void UpdateCachedCatch(Catch c)
    {
        if (c.TournamentId != TournamentId) return;
        var i = Data.Catches.FindIndex(x => x.Id == c.Id);
        if (i >= 0) Data.Catches[i] = c; else Data.Catches.Add(c);
        Store.SaveCache(c.TournamentId, Data);
    }

    public async Task RetryFailedAsync()
    {
        foreach (var f in Failed) { f.Error = null; f.Catch.Failed = false; f.Catch.Pending = true; }
        Queue.AddRange(Failed); Failed.Clear();
        Store.SaveQueue(Queue); Store.SaveFailed(Failed);
        Notify();
        await FlushAsync();
    }

    public void DiscardFailed()
    {
        var ids = Failed.Select(f => f.Catch.Id).ToHashSet();
        Failed.Clear(); Store.SaveFailed(Failed);
        Data.Catches.RemoveAll(c => ids.Contains(c.Id) && c.Failed);
        Notify();
    }

    // ------------------------------------------------------------------ printing
    public int TimesPrinted(Guid catchId) => _printed.TryGetValue(catchId, out var n) ? n : 0;

    public TicketData TicketFor(Catch c, bool reprint) =>
        TicketData.From(c, ParticipantById(c.ParticipantId), SpeciesById(c.SpeciesId), Data.Tournament, Weigher, reprint);

    /// <summary>One print attempt. Any print after the first is marked REPRINT on the paper.
    /// The count is recorded before sending, so a crash mid-print can't lead to a silent second copy.</summary>
    public async Task PrintAsync(Catch c)
    {
        var reprint = TimesPrinted(c.Id) > 0;
        var ticket = TicketFor(c, reprint);
        _printed[c.Id] = TimesPrinted(c.Id) + 1;
        Store.SavePrinted(_printed);
        try { await Printer.PrintAsync(ticket); }
        catch (PrintException e) when (!e.Sent)
        {
            // nothing reached the printer: undo the count so the next try isn't labelled REPRINT
            if ((_printed[c.Id] -= 1) <= 0) _printed.Remove(c.Id);
            Store.SavePrinted(_printed);
            throw;
        }
        finally { Notify(); }
    }
}
