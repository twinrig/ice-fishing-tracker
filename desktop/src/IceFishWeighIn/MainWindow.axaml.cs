using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using IceFishWeighIn.Core;
using IceFishWeighIn.Core.Printing;

namespace IceFishWeighIn;

public sealed record RecentItem(Catch Catch, string Line1, string Line2, IBrush Line2Brush, string Weight);

public partial class MainWindow : Window
{
    readonly WeighInService _svc;
    Participant? _angler;
    Guid? _speciesId;
    Catch? _lastCatch;          // shown in the preview; Reprint uses it
    Catch? _printProblemCatch;  // a ticket whose print needs a manual decision
    bool _busy, _suppressTournamentChange, _suppressMode;
    readonly DispatcherTimer _syncTimer, _refreshTimer, _printerTimer, _adminTimer;
    readonly ParticipantsView _participants;
    readonly SetupView _setup;
    readonly RaffleView _raffle;
    readonly IssuesView _issues;
    SettingsWindow? _settingsWindow;
    DateTimeOffset _lastActivity = DateTimeOffset.UtcNow;
    int _ticketLimit = 50;
    (Version version, string url)? _update;

    public MainWindow() : this(new WeighInService()) { }

    public MainWindow(WeighInService svc)
    {
        _svc = svc;
        InitializeComponent();
        _svc.Changed += () => Dispatcher.UIThread.Post(Render);
        _participants = new ParticipantsView(_svc, () => this);
        _setup = new SetupView(_svc, () => this);
        _raffle = new RaffleView(_svc);
        _issues = new IssuesView(_svc, ReportIssue);
        ParticipantsTab.Content = _participants; SetupTab.Content = _setup; RaffleTab.Content = _raffle; IssuesTab.Content = _issues;
        MainArea.SelectionChanged += async (_, e) =>
        {
            if (e.Source != MainArea) return;
            RenderViews();
            if (MainArea.SelectedItem == RaffleTab && _svc.AdminMode) await _raffle.Load();
            if (MainArea.SelectedItem == IssuesTab && _svc.AdminMode) await _issues.Load();
        };
        ModeBox.SelectionChanged += async (_, _) => await ChangeMode();
        ReportButton.Click += async (_, _) => await ReportIssue();
        TicketSearch.TextChanged += (_, _) => { _ticketLimit = 50; RenderRecent(); };
        ShowVoided.IsCheckedChanged += (_, _) => RenderRecent();
        MoreButton.Click += (_, _) => { _ticketLimit += 100; RenderRecent(); };
        OpenTicketButton.Click += async (_, _) => { if (RecentList.SelectedItem is RecentItem r) await OpenTicket(r.Catch); };
        RecentList.DoubleTapped += async (_, _) => { if (RecentList.SelectedItem is RecentItem r) await OpenTicket(r.Catch); };
        // Admin mode locks after 10 minutes without keyboard / mouse use (like the web app).
        AddHandler(KeyDownEvent, (_, _) => _lastActivity = DateTimeOffset.UtcNow, RoutingStrategies.Tunnel, handledEventsToo: true);
        AddHandler(PointerPressedEvent, (_, _) => _lastActivity = DateTimeOffset.UtcNow, RoutingStrategies.Tunnel, handledEventsToo: true);
        AddHandler(PointerMovedEvent, (_, _) => _lastActivity = DateTimeOffset.UtcNow, RoutingStrategies.Tunnel, handledEventsToo: true);

        SignInButton.Click += async (_, _) => await SignIn();
        PasswordInput.KeyDown += async (_, e) => { if (e.Key == Key.Enter) await SignIn(); };
        SignOutButton.Click += async (_, _) => await SignOut();
        SettingsButton.Click += async (_, _) => await OpenSettings();
        FindButton.Click += (_, _) => FindAngler();
        AnglerInput.KeyDown += (_, e) => { if (e.Key == Key.Enter) FindAngler(); };
        AnglerResults.SelectionChanged += (_, _) => { if (AnglerResults.SelectedItem is ListBoxItem { Tag: Participant p }) SelectAngler(p); };
        EditAnglerButton.Click += async (_, _) => await EditCurrentAngler();
        CancelAnglerButton.Click += (_, _) => ClearAngler(focus: true);
        WeightInput.KeyDown += async (_, e) => { if (e.Key == Key.Enter) await Save(); };
        SaveButton.Click += async (_, _) => await Save();
        PrintAgainButton.Click += async (_, _) => { if (_printProblemCatch is { } c) await Print(c, manual: true); };
        ReprintButton.Click += async (_, _) => { if (RecentList.SelectedItem is RecentItem r) await Print(r.Catch, manual: true); };
        RecentList.SelectionChanged += (_, _) => { ReprintButton.IsEnabled = OpenTicketButton.IsEnabled = RecentList.SelectedItem is RecentItem; if (RecentList.SelectedItem is RecentItem r) ShowPreview(r.Catch); };
        RefreshButton.Click += async (_, _) => { await _svc.FlushAsync(); await _svc.RefreshAsync(); await CheckPrinter(); };
        TournamentBox.SelectionChanged += async (_, _) =>
        {
            if (_suppressTournamentChange || TournamentBox.SelectedItem is not Tournament t || t.Id == _svc.TournamentId) return;
            ClearAngler(focus: false);
            await _svc.SelectTournamentAsync(t.Id);
            _setup.Reload();
        };
        QueueChip.Click += async (_, _) => { await Dialogs.Queue(this, _svc); Render(); };
        FailedChip.Click += async (_, _) => { await Dialogs.Queue(this, _svc); Render(); };
        BannerButton.Click += (_, _) => { if (_update is { } u) OpenUrl(u.url); };

        _syncTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(15) };
        _syncTimer.Tick += async (_, _) => { if (_svc.Queue.Count > 0) await _svc.FlushAsync(); };
        _refreshTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(45) };
        _refreshTimer.Tick += async (_, _) => await _svc.RefreshAsync();
        _printerTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(20) };
        _printerTimer.Tick += async (_, _) => await CheckPrinter();
        _adminTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(30) };
        _adminTimer.Tick += async (_, _) => { if (_svc.AdminMode) { await _svc.AdminWatchAsync(_lastActivity); if (_svc.AdminMode && MainArea.SelectedItem != IssuesTab) await LoadIssueCount(); } };

        Opened += async (_, _) => await Start();
        Closing += (_, e) =>
        {
            if (_svc.Queue.Count > 0)
                Log.Write($"Closing with {_svc.Queue.Count} changes waiting; they stay in queue.json and upload next time.");
        };
    }

    async Task Start()
    {
        Render();
        try { await _svc.StartAsync(); }
        catch (Exception e) { Log.Write("Start: " + e); }
        Render();
        _syncTimer.Start(); _refreshTimer.Start(); _printerTimer.Start(); _adminTimer.Start();
        if (_svc.AdminMode) await LoadIssueCount();
        await CheckPrinter();
        if (_svc.Queue.Count > 0) _ = _svc.FlushAsync();
        if (_svc.Settings.CheckForUpdates)
        {
            _update = await UpdateChecker.CheckAsync();
            Render();
        }
        FocusStart();
    }

    void FocusStart() { if (_svc.NeedsSignIn) EmailInput.Focus(); else AnglerInput.Focus(); }

    // ------------------------------------------------------------------ rendering
    void Render()
    {
        var signedIn = !_svc.NeedsSignIn && _svc.Profile != null;
        SignInPanel.IsVisible = !signedIn;
        MainArea.IsVisible = signedIn;
        SignOutButton.IsVisible = TournamentBox.IsVisible = ReportButton.IsVisible = signedIn;
        SettingsButton.IsVisible = signedIn && _svc.AdminMode;
        _settingsWindow?.EnforceAdmin();
        ModeBox.IsVisible = signedIn && _svc.IsAdminAccount;
        _suppressMode = true;
        ModeBox.SelectedItem = ModeBox.Items.OfType<ComboBoxItem>().FirstOrDefault(i => (string?)i.Tag == (_svc.AdminMode ? "admin" : "normal"));
        _suppressMode = false;
        AdminChip.IsVisible = _svc.AdminMode;
        AdminText.Text = _svc.AdminUntil is { } until ? $"Admin mode (unlocked until {CentralTime.FormatTime(until)})" : "Admin mode";
        SetupTab.IsVisible = RaffleTab.IsVisible = IssuesTab.IsVisible = _svc.AdminMode;
        if (!_svc.AdminMode && (MainArea.SelectedItem == SetupTab || MainArea.SelectedItem == RaffleTab || MainArea.SelectedItem == IssuesTab)) MainArea.SelectedItem = WeighTab;
        var openIssues = _svc.OpenIssueCount;
        IssuesBadge.IsVisible = openIssues > 0; IssuesBadgeText.Text = openIssues.ToString();
        if (_svc.Notice is { } notice) { _svc.Notice = null; Say(notice, false); }
        UserText.Text = signedIn ? _svc.Weigher : "";
        StationText.Text = string.IsNullOrWhiteSpace(_svc.Settings.Station) ? "" : "Station " + _svc.Settings.Station;

        // tournaments
        var list = _svc.Profile?.Tournaments ?? [];
        _suppressTournamentChange = true;
        if (!ReferenceEquals(TournamentBox.ItemsSource, list)) TournamentBox.ItemsSource = list;
        TournamentBox.SelectedItem = list.FirstOrDefault(t => t.Id == _svc.TournamentId);
        _suppressTournamentChange = false;

        // connection + queue
        var q = _svc.Queue.Count;
        NetChip.Background = new SolidColorBrush(Color.Parse(_svc.Online ? "#dcfce7" : "#fee2e2"));
        NetText.Text = _svc.Online ? "● Online" : "● Offline – weigh-ins are saved on this laptop";
        QueueChip.IsVisible = q > 0;
        QueueChip.Content = $"{q} waiting to upload" + (_svc.NeedsSignIn ? " (sign in)" : "");
        FailedChip.IsVisible = _svc.Failed.Count > 0;
        FailedChip.Content = $"{_svc.Failed.Count} failed to upload";

        // banner: errors first, then update notice
        if (_svc.LastError is { } err) { Banner.IsVisible = true; BannerText.Text = err; BannerButton.IsVisible = false; }
        else if (_update is { } u) { Banner.IsVisible = true; BannerText.Text = $"A newer weigh-in app (v{u.version}) is available. Finish this weigh-in, then update."; BannerButton.Content = "Open download page"; BannerButton.IsVisible = true; }
        else Banner.IsVisible = false;

        RenderSpecies();
        RenderRecent();
        RenderViews();
        if (_lastCatch != null && RecentList.SelectedItem == null) ShowPreview(_svc.Data.Catches.FirstOrDefault(c => c.Id == _lastCatch.Id) ?? _lastCatch);
    }

    List<Species>? _renderedSpecies;
    void RenderSpecies()
    {
        var species = _svc.Data.Species;
        if (_renderedSpecies != null && _renderedSpecies.Select(s => (s.Id, s.Name)).SequenceEqual(species.Select(s => (s.Id, s.Name)))) return;
        _renderedSpecies = species.ToList();
        if (_speciesId != null && !species.Any(s => s.Id == _speciesId)) _speciesId = null;
        SpeciesGrid.ItemsSource = species.Select(s =>
        {
            var b = new ToggleButton { Content = s.Name, Tag = s.Id, IsChecked = s.Id == _speciesId };
            b.Classes.Add("species");
            b.Click += (_, _) => PickSpecies(s.Id);
            return b;
        }).ToList();
    }

    void PickSpecies(Guid? id)
    {
        _speciesId = id;
        foreach (var b in SpeciesGrid.ItemsSource?.OfType<ToggleButton>() ?? [])
            b.IsChecked = id != null && (Guid)b.Tag! == id; // single choice
        if (id != null) WeightInput.Focus();
    }

    void RenderViews()
    {
        if (MainArea.SelectedItem == ParticipantsTab) _participants.Render();
        else if (MainArea.SelectedItem == SetupTab) _setup.Render();
        else if (MainArea.SelectedItem == RaffleTab) _raffle.Render();
        else if (MainArea.SelectedItem == IssuesTab) _issues.Render();
    }

    void RenderRecent()
    {
        var selected = (RecentList.SelectedItem as RecentItem)?.Catch.Id;
        var q = (TicketSearch.Text ?? "").Trim();
        var all = _svc.SearchTickets(q, ShowVoided.IsChecked == true);
        TicketCount.Text = q.Length > 0 ? $"{all.Count} match{(all.Count == 1 ? "" : "es")}" : $"{_svc.Data.Catches.Count} ticket{(_svc.Data.Catches.Count == 1 ? "" : "s")} • newest first";
        MoreButton.IsVisible = all.Count > _ticketLimit;
        var items = all.Take(_ticketLimit).Select(c =>
        {
            var p = _svc.ParticipantById(c.ParticipantId);
            var edited = c.UpdatedAt is { } u && c.CreatedAt is { } cr && (u - cr).TotalSeconds > 2;
            var status = c.Failed ? "upload failed" : c.Pending ? "not synced" : c.Status == "voided" ? "voided" : c.Status == "held" ? "held" : edited ? "edited" : "";
            var printed = _svc.TimesPrinted(c.Id) switch { 0 => "", 1 => "printed", var n => $"printed ×{n}" };
            var line2 = string.Join(" • ", new[] { Codes.TicketLabel(c), CentralTime.FormatTime(c.WeighedAt), _svc.SpeciesById(c.SpeciesId)?.Name, c.Station, status, printed, c.Note }
                .Where(x => !string.IsNullOrEmpty(x)));
            var brush = c.Failed || c.Status == "voided" ? Brushes.Firebrick : c.Pending ? Brushes.DarkOrange : Brushes.SlateGray;
            return new RecentItem(c, $"{p?.DisplayName ?? "?"}  {p?.ParticipantCode}", line2, brush, Codes.FormatLbs(c.WeightLbs) + (c.Status == "voided" ? " (void)" : ""));
        }).ToList();
        RecentList.ItemsSource = items;
        if (selected != null) RecentList.SelectedItem = items.FirstOrDefault(i => i.Catch.Id == selected);
    }

    async Task OpenTicket(Catch c)
    {
        var m = await Dialogs.Ticket(this, _svc, c, x => Print(x, manual: true));
        if (m != null) Say(m);
        Render();
    }

    // ------------------------------------------------------------------ modes / issues
    async Task ChangeMode()
    {
        if (_suppressMode) return;
        var want = (ModeBox.SelectedItem as ComboBoxItem)?.Tag as string;
        if (want == "admin" && !_svc.AdminMode)
        {
            if (await Dialogs.AdminPin(this, _svc)) { _lastActivity = DateTimeOffset.UtcNow; await LoadIssueCount(); }
        }
        else if (want == "normal" && _svc.AdminMode) _svc.UseNormalMode();
        Render();
    }

    async Task LoadIssueCount()
    {
        try { await _svc.LoadIssuesAsync(); } catch (Exception e) { Log.Write("Issues: " + e.Message); }
        Render();
    }

    async Task ReportIssue()
    {
        var view = MainArea.SelectedItem == ParticipantsTab ? "participants" : MainArea.SelectedItem == SetupTab ? "setup" : MainArea.SelectedItem == RaffleTab ? "raffle" : MainArea.SelectedItem == IssuesTab ? "issues" : "weighin";
        var ctx = _svc.IssueContext(view);
        ctx["screen"] = $"{(int)Bounds.Width}x{(int)Bounds.Height}";
        await Dialogs.Issue(this, _svc, ctx);
        if (_svc.AdminMode) await LoadIssueCount();
    }

    void ShowPreview(Catch c)
    {
        try
        {
            var png = TicketRenderer.RenderPng(_svc.TicketFor(c, reprint: false), QlMedia.FromPaper(_svc.Settings.Paper));
            using var ms = new MemoryStream(png);
            TicketPreview.Source = new Bitmap(ms);
        }
        catch (Exception e) { Log.Write("Preview: " + e.Message); }
    }

    void Say(string text, bool ok = true)
    {
        MessageText.Text = text;
        MessageText.Foreground = ok ? Brushes.DarkGreen : Brushes.Firebrick;
    }

    // ------------------------------------------------------------------ auth
    async Task SignIn()
    {
        if (_busy) return;
        var email = EmailInput.Text?.Trim() ?? ""; var pw = PasswordInput.Text ?? "";
        if (email.Length == 0 || pw.Length == 0) { SignInMessage.Text = "Enter your email and password."; return; }
        _busy = true; SignInButton.IsEnabled = false; SignInMessage.Text = "Signing in…";
        try
        {
            await _svc.SignInAsync(email, pw);
            PasswordInput.Text = ""; SignInMessage.Text = "";
            MainArea.SelectedItem = WeighTab; _setup.Reload();
        }
        catch (OfflineException) { SignInMessage.Text = "Can't reach the server. Check the Wi-Fi and try again."; }
        catch (ApiException e) { SignInMessage.Text = e.Message; }
        catch (Exception e) { SignInMessage.Text = e.Message; Log.Write("SignIn: " + e); }
        finally { _busy = false; SignInButton.IsEnabled = true; Render(); FocusStart(); }
    }

    async Task SignOut()
    {
        if (_svc.Queue.Count > 0)
        {
            if (!await Dialogs.Confirm(this, "Sign out?", $"{_svc.Queue.Count} change(s) haven't uploaded yet. They stay on this laptop and upload after the next sign-in. Sign out anyway?", "Sign out")) return;
            Say($"{_svc.Queue.Count} changes are still waiting to upload. They stay on this laptop and upload after the next sign-in.", ok: false);
        }
        ClearAngler(focus: false);
        await _svc.SignOutAsync();
        Render(); FocusStart();
    }

    async Task OpenSettings()
    {
        if (_svc.NeedsSignIn || _svc.Profile == null || !_svc.AdminMode) { Render(); return; }
        var dlg = new SettingsWindow(_svc, () => { Render(); _ = CheckPrinter(); });
        _settingsWindow = dlg;
        // Using the Settings window also counts as activity for the Admin idle lock.
        dlg.AddHandler(KeyDownEvent, (_, _) => _lastActivity = DateTimeOffset.UtcNow, RoutingStrategies.Tunnel, handledEventsToo: true);
        dlg.AddHandler(PointerPressedEvent, (_, _) => _lastActivity = DateTimeOffset.UtcNow, RoutingStrategies.Tunnel, handledEventsToo: true);
        dlg.AddHandler(PointerMovedEvent, (_, _) => _lastActivity = DateTimeOffset.UtcNow, RoutingStrategies.Tunnel, handledEventsToo: true);
        try { await dlg.ShowDialog(this); }
        finally { _settingsWindow = null; }
        Render();
        await CheckPrinter();
    }

    // ------------------------------------------------------------------ weigh-in
    void FindAngler()
    {
        var text = AnglerInput.Text?.Trim() ?? "";
        if (text.Length == 0) { Say("Enter the badge number or a name.", false); return; }
        var exact = _svc.FindParticipant(text);
        if (exact != null && text.Any(char.IsDigit)) { SelectAngler(exact); return; }
        var matches = _svc.SearchParticipants(text).ToList();
        if (matches.Count == 1) { SelectAngler(matches[0]); return; }
        if (matches.Count == 0) { Say(_svc.Data.Participants.Count == 0 ? "No participants loaded for this tournament yet." : $"No angler matches \"{text}\".", false); AnglerResults.IsVisible = false; return; }
        AnglerResults.ItemsSource = matches.Select(p => new ListBoxItem
        {
            Content = $"{p.DisplayName} — {p.ParticipantCode ?? "no #"}{(string.IsNullOrEmpty(p.AgeGroup) ? "" : $" ({p.AgeGroup})")}", Tag = p,
        }).ToList();
        AnglerResults.IsVisible = true;
        Say($"{matches.Count} anglers match – pick one.");
    }

    void SelectAngler(Participant p)
    {
        _angler = p;
        AnglerResults.IsVisible = false;
        AnglerInput.Text = "";
        UpdateAnglerHeader(p);
        PickSpecies(null);           // fresh species pick for every fish
        WeightInput.Text = "";
        WeighPanel.IsVisible = true;
        Say("");
        (SpeciesGrid.ItemsSource?.OfType<ToggleButton>().FirstOrDefault() as Control ?? WeightInput).Focus();
    }

    void UpdateAnglerHeader(Participant p)
    {
        AnglerName.Text = p.DisplayName;
        var holes = Divisions.HolesText(p.HoleTickets);
        AnglerInfo.Text = string.Join(" • ", new[]
        {
            $"Badge {p.ParticipantCode ?? "pending"}",
            string.IsNullOrEmpty(p.AgeGroup) ? "Overall" : "Overall + " + p.AgeGroup,
            holes,
        }.Where(x => !string.IsNullOrEmpty(x)));
    }

    async Task EditCurrentAngler()
    {
        if (_angler is not { } cur) return;
        var r = await Dialogs.Participant(this, _svc, cur);
        if (r?.Participant is not { } updated) return;
        _angler = updated;
        UpdateAnglerHeader(updated);
        RenderRecent();
        Say($"Saved {updated.DisplayName}{(_svc.Online ? "" : " (will sync when back online)")}.");
    }

    void ClearAngler(bool focus)
    {
        _angler = null; PickSpecies(null); WeightInput.Text = "";
        WeighPanel.IsVisible = false; AnglerResults.IsVisible = false;
        if (focus) AnglerInput.Focus();
    }

    async Task Save()
    {
        if (_busy || _angler is not { } p) return;
        if (_svc.Data.Species.Count == 0) { Say("No species set up for this tournament.", false); return; }
        if (_speciesId is not Guid sid) { Say("Pick a species.", false); return; }
        var err = WeighInService.ValidateWeight(WeightInput.Text, out var lbs);
        if (err != null) { Say(err, false); WeightInput.Focus(); return; }

        _busy = true; SaveButton.IsEnabled = false; // one click = one weigh-in
        try
        {
            var c = await _svc.RecordWeighInAsync(p, sid, lbs);
            _lastCatch = c; RecentList.SelectedItem = null; ShowPreview(c);
            var where = c.TicketNo is int n ? $"Ticket #{n}" : _svc.Online ? "uploading…" : "saved on this laptop – uploads when back online";
            Say($"Recorded {_svc.SpeciesById(sid)?.Name} {Codes.FormatLbs(lbs)} for {p.DisplayName} ({where}).");
            ClearAngler(focus: true);
            ShowBackupWarning(null);
            if (_svc.Settings.AutoPrint && _svc.Settings.PrintMode != PrintMode.Off) await Print(c, manual: false, withBackup: true);
        }
        catch (Exception e) { Say("Not saved: " + e.Message, false); Log.Write("Save: " + e); }
        finally { _busy = false; SaveButton.IsEnabled = true; Render(); }
    }

    void ShowBackupWarning(string? text)
    {
        BackupWarningText.Text = text == null ? "" : "⚠ " + text + " The weigh-in is saved.";
        BackupWarningText.IsVisible = text != null;
    }

    /// <summary>Prints on the primary printer. Only a new weigh-in (<paramref name="withBackup"/>) also sends a
    /// copy to the backup / audit printer; reprints go to the primary only. A backup failure is shown as a
    /// non-blocking warning and never changes the weigh-in or the primary print result.</summary>
    async Task Print(Catch c, bool manual, bool withBackup = false)
    {
        PrintProblem.IsVisible = false; _printProblemCatch = null;
        try
        {
            _svc.ClearBackupWarning();
            await _svc.PrintAsync(c, withBackup);
            if (manual) Say($"Ticket {Codes.TicketLabel(c)} sent to the printer.");
            if (withBackup && _svc.BackupWarning is { } w) { ShowBackupWarning(w); Log.Write(w); }
        }
        catch (PrintException e)
        {
            _printProblemCatch = c;
            PrintProblem.IsVisible = true;
            PrintProblemText.Text = e.Sent
                ? $"The printer may not have finished: {e.Message} Check the printer first – only click if nothing came out (it will say REPRINT)."
                : $"Not printed: {e.Message}";
            PrintAgainButton.Content = e.Sent ? "Nothing came out – print again" : "Print this ticket";
            Log.Write($"Print {c.Id}: sent={e.Sent} {e.Message}");
            if (withBackup && _svc.BackupWarning is { } w2) { ShowBackupWarning(w2); Log.Write(w2); }
        }
        catch (Exception e) { PrintProblem.IsVisible = true; _printProblemCatch = c; PrintProblemText.Text = "Print failed: " + e.Message; Log.Write("Print: " + e); }
        finally { AnglerInput.Focus(); }
    }

    async Task CheckPrinter()
    {
        var st = await _svc.Printer.CheckAsync();
        PrinterText.Text = "Printer: " + st.Text;
        PrinterChip.Background = new SolidColorBrush(Color.Parse(st.Ready ? "#dcfce7" : "#fef3c7"));
    }

    static void OpenUrl(string url)
    {
        try { System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(url) { UseShellExecute = true }); } catch { }
    }
}
