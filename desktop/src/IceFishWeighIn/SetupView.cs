using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using IceFishWeighIn.Core;
using static IceFishWeighIn.Ui;

namespace IceFishWeighIn;

/// <summary>Setup tab (Admin mode): tournament + species + youth divisions, public links, big-screen settings,
/// participant CSV import, CSV exports and the danger zone. The database enforces admin rights (PIN unlock).</summary>
sealed class SetupView : UserControl
{
    readonly WeighInService _svc;
    readonly Func<Window> _owner;
    bool _editingNew;
    Guid? _loadedFor;

    readonly TextBlock _title = H("Tournament Setup"), _setupMsg = Msg(), _divWarn = Text("", 12, fg: Warn);
    readonly TextBox _name = Box(null, "e.g. Ice Fish Fest 2027"), _year = Box(null, "2027", 100), _date = Box(null, "YYYY-MM-DD", 140);
    readonly ComboBox _status = Combo([new("setup", "Setup"), new("active", "Active"), new("closed", "Closed")], "setup", 140);
    readonly CheckBox _public = new() { Content = "Public leaderboard visible (no sign-in)" };
    readonly TextBox _species = Box(null, "Walleye, Perch, Pike, Crappie");
    readonly StackPanel _divRows = new() { Spacing = 6 };
    // Prizes by age group (tournaments.age_group_prizes): one collapsible block per age group.
    readonly StackPanel _prizeRows = new() { Spacing = 6 };
    readonly TextBlock _prizeWarn = Text("", 12, fg: Warn);
    readonly Dictionary<string, PrizeSet> _prizeDraft = [];
    readonly List<(string group, TextBox count, List<TextBox> texts, Expander exp, TextBlock summary)> _prizeUi = [];
    bool _prizesSupported = true;
    readonly List<(TextBox name, TextBox min, TextBox max, Control row)> _divs = [];

    readonly TextBox _speed = Box(null, "40", 90), _pause = Box(null, "5", 90), _hdr = Box(null, "https://… or assets/header.jpg");
    readonly TextBlock _screenMsg = Msg(), _links = Text("", 12);
    readonly StackPanel _linkButtons = new() { Orientation = Orientation.Horizontal, Spacing = 8 };

    readonly TextBlock _importMsg = Msg(), _importSummary = Text("", 12), _importFile = Hint("No file chosen");
    readonly ComboBox _source = Combo([new("preregistered", "Pre-registered"), new("walkup", "Walk-up")], "preregistered", 180);
    readonly StackPanel _importRows = new() { Spacing = 2 };
    readonly Border _importPreview;
    readonly Button _importGo;
    ImportPlan? _plan;

    readonly TextBlock _exportMsg = Msg(), _dzMsg = Msg();
    readonly Border _danger, _screenCard, _importCard, _exportCard;
    readonly PrinterSetupCard _printerCard;
    public Action? PrinterSaved { get; set; }

    public SetupView(WeighInService svc, Func<Window> owner)
    {
        _svc = svc; _owner = owner;
        _printerCard = new PrinterSetupCard(svc, () => PrinterSaved?.Invoke());
        _importGo = Btn("Import", Import, "primary");
        _importPreview = Card(Col(8, _importSummary, Field("These rows are", _source),
            new ScrollViewer { MaxHeight = 320, Content = _importRows }, Row(_importGo, Btn("Cancel", CancelImport))));
        _importPreview.IsVisible = false;
        _species.LostFocus += (_, _) => RenderPrizes();

        var tournament = Col(10,
            _title,
            Wrap(Field("Name", _name.With(w: 320)), Field("Year", _year), Field("Event date (ages as of)", _date), Field("Status", _status)),
            _public,
            Field("Species (comma separated, in display order)", _species, "Removing a species that already has weigh-ins keeps it."),
            Text("Youth divisions", 13, true),
            Hint("Overall is automatic – everyone is in it. Kids are also placed in the youth division that matches their age; adults are Overall only."),
            _divRows,
            Wrap(Btn("+ Add division", () => { AddDiv(new DivisionRow()); CheckDivs(); })),
            _divWarn,
            Text("Leaderboard prizes", 13, true),
            Hint("Set the prize count and labels for Overall, each youth division, and each species (new places start as \"Prize Winner\"; 0 = no prizes). Places 1 to the prize count show on the Leaderboard, Big Screen, and CSV export."),
            _prizeRows, _prizeWarn,
            Wrap(Btn("Save tournament", SaveTournament, "primary"), Btn("New tournament", NewTournament)),
            _setupMsg);

        _screenCard = Card(Col(10,
            _links, _linkButtons,
            Wrap(Field("Scroll speed (px/s, 5–400)", _speed), Field("Pause at top/bottom (s, 0–120)", _pause)),
            Field("Header image URL (optional)", _hdr, "Starts with https:// or assets/. Leave empty for the default header."),
            Row(Btn("Save big screen settings", SaveScreen, "primary")), _screenMsg), "Public links & big screen");

        _importCard = Card(Col(8,
            Hint("CSV with a header row: name (required), age or birth date, email, phone, hole tickets (1 or 2). Re-importing the same file never makes duplicates. Participant numbers are assigned automatically."),
            Row(Btn("Choose CSV file…", ChooseCsv), _importFile), _importMsg, _importPreview), "Import participants (CSV)");

        _exportCard = Card(Col(8,
            Wrap(Btn("Participants CSV", () => Export("participants", _svc.ExportParticipantsCsv)),
                 Btn("Weigh-ins CSV", () => Export("weigh-ins", _svc.ExportCatchesCsv)),
                 Btn("Leaderboard CSV", () => Export("leaderboard", _svc.ExportLeaderboardCsv))),
            _exportMsg), "Export");

        _danger = Card(Col(8, Text("Deleting a tournament removes its participants, weigh-ins and species for everyone. Export first.", 13),
            Row(Danger(Btn("Delete this tournament…", DeleteTournament))), _dzMsg), "Danger zone", new SolidColorBrush(Color.Parse("#fca5a5")));

        Content = new ScrollViewer
        {
            Content = new StackPanel
            {
                Margin = new Thickness(20), MaxWidth = 1000, HorizontalAlignment = HorizontalAlignment.Left,
                Children = { Card(tournament), _printerCard, _screenCard, _importCard, _exportCard, _danger },
            },
        };
    }

    // ------------------------------------------------------------------ fill
    public void Render()
    {
        if (!IsVisible) return;
        var t = _svc.Data.Tournament;
        var has = t != null && !_editingNew;
        _screenCard.IsVisible = _importCard.IsVisible = _exportCard.IsVisible = _danger.IsVisible = has;
        if (_editingNew) return;
        if (t == null) { if (_loadedFor != null || _divs.Count == 0) NewTournament(); return; }
        if (_loadedFor == t.Id) return; // don't overwrite what's being typed on every refresh
        _loadedFor = t.Id;
        _title.Text = "Tournament Setup – " + t.Name;
        _name.Text = t.Name; _year.Text = t.Year.ToString(); _date.Text = t.EventDate ?? "";
        SelectTag(_status, t.Status ?? "setup"); _public.IsChecked = t.PublicVisible;
        _species.Text = string.Join(", ", _svc.Data.Species.Select(s => s.Name));
        SetDivs(Divisions.Of(t, suggest: true));
        _prizesSupported = t.AgeGroupPrizes != null; LoadPrizes(t.AgeGroupPrizes);
        _speed.Text = (t.ScreenScrollSpeed ?? 40).ToString(); _pause.Text = (t.ScreenPauseSeconds ?? 5).ToString(); _hdr.Text = t.HeaderImageUrl ?? "";
        _links.Text = $"Public leaderboard: {_svc.PublicLeaderboardUrl}\nBig screen (TV, no sign-in): {_svc.BigScreenUrl}";
        _linkButtons.Children.Clear();
        _linkButtons.Children.Add(Btn("Open leaderboard", () => OpenUrl(_svc.PublicLeaderboardUrl)));
        _linkButtons.Children.Add(Btn("Copy leaderboard link", () => CopyAsync(this, _svc.PublicLeaderboardUrl)));
        _linkButtons.Children.Add(Btn("Open big screen", () => OpenUrl(_svc.BigScreenUrl)));
        _linkButtons.Children.Add(Btn("Copy big-screen link", () => CopyAsync(this, _svc.BigScreenUrl)));
        _setupMsg.Text = ""; _screenMsg.Text = ""; CancelImport();
    }

    /// <summary>Reload the form from the selected tournament (after a save, select change or species refresh).</summary>
    public void Reload() { _loadedFor = null; _editingNew = false; Render(); }

    void NewTournament()
    {
        _editingNew = true; _loadedFor = null;
        _title.Text = "New tournament";
        _name.Text = ""; _year.Text = DateTime.Now.Year.ToString(); _date.Text = "";
        SelectTag(_status, "setup"); _public.IsChecked = true;
        _species.Text = "Walleye, Perch, Pike, Crappie";
        SetDivs(Divisions.Defaults.Select(d => new DivisionRow { Name = d.Name, Min = d.Min, Max = d.Max }).ToList());
        _prizesSupported = true;
        LoadPrizes(Prizes.Defaults(Divisions.Defaults.Select(d => d.Name), WeighInService.ParseSpecies(_species.Text)));
        _setupMsg.Text = "";
        _screenCard.IsVisible = _importCard.IsVisible = _exportCard.IsVisible = _danger.IsVisible = false;
    }

    static void SelectTag(ComboBox c, string tag) =>
        c.SelectedItem = c.Items.OfType<ComboBoxItem>().FirstOrDefault(i => (string?)i.Tag == tag) ?? c.Items.OfType<ComboBoxItem>().First();

    // ------------------------------------------------------------------ divisions editor
    void SetDivs(List<DivisionRow> list) { _divs.Clear(); _divRows.Children.Clear(); foreach (var d in list) AddDiv(d); CheckDivs(); }

    void AddDiv(DivisionRow d)
    {
        var name = Box(d.Name, "Youth division name, e.g. Kids 12 & Under", 300);
        var min = Box(d.Min?.ToString(), "", 70); var max = Box(d.Max?.ToString(), "", 70);
        if (d.Suggested) min.Background = max.Background = new SolidColorBrush(Color.Parse("#fffbeb"));
        var row = Row(name, Text("Min", 12), min, Text("Max", 12), max);
        if (d.Suggested) row.Children.Add(Text("suggested – check & save", 12, fg: Warn, wrap: false));
        var rm = Btn("Remove"); rm.Foreground = Bad;
        row.Children.Add(rm);
        var entry = (name, min, max, (Control)row);
        rm.Click += (_, _) => { _divs.Remove(entry); _divRows.Children.Remove(row); CheckDivs(); RenderPrizes(); };
        foreach (var tb in new[] { name, min, max }) tb.TextChanged += (_, _) => CheckDivs();
        name.LostFocus += (_, _) => RenderPrizes();
        _divs.Add(entry); _divRows.Children.Add(row);
    }

    List<DivisionRow> ReadDivs(out string? err)
    {
        string? e0 = null;
        var list = new List<DivisionRow>();
        foreach (var (n, mi, ma, _) in _divs)
        {
            int? P(TextBox b, string what, string nm)
            {
                var s = (b.Text ?? "").Trim(); if (s.Length == 0) return null;
                if (int.TryParse(s, out var v)) return v;
                e0 ??= $"{(nm.Length > 0 ? nm : "Division")}: {what} must be a whole number."; return null;
            }
            var name = (n.Text ?? "").Trim();
            list.Add(new DivisionRow { Name = name, Min = P(mi, "Min", name), Max = P(ma, "Max", name) });
        }
        err = e0;
        return list;
    }

    // ------------------------------------------------------------------ prizes editor
    void LoadPrizes(Dictionary<string, PrizeSet>? saved)
    {
        _prizeDraft.Clear();
        foreach (var (k, v) in saved ?? []) _prizeDraft[k] = Prizes.Norm(v);
        _prizeWarn.Text = _prizesSupported ? "" : "Prize settings need the age_group_prizes database update before they can be saved.";
        RenderPrizes();
    }

    void ReadPrizeUi()
    {
        foreach (var (g, count, texts, _, _) in _prizeUi)
            _prizeDraft[g] = new PrizeSet { Count = int.TryParse((count.Text ?? "").Trim(), out var n) ? n : 0, Prizes = texts.Select(t => t.Text ?? "").ToList() };
    }

    List<string> PrizeGroups() => Prizes.Groups(ReadDivs(out _).Select(d => d.Name), WeighInService.ParseSpecies(_species.Text ?? ""));

    void RenderPrizes()
    {
        ReadPrizeUi();
        var open = _prizeUi.Where(x => x.exp.IsExpanded).Select(x => x.group).ToHashSet();
        _prizeUi.Clear(); _prizeRows.Children.Clear();
        foreach (var g in PrizeGroups())
        {
            var p = _prizeDraft.GetValueOrDefault(g) ?? new PrizeSet { Prizes = [] };
            var count = Box(p.Count.ToString(), "0", 80);
            var summary = Text("", 12, fg: Muted, wrap: false);
            void Sum() { var n = _prizeDraft.GetValueOrDefault(g)?.Count ?? 0; summary.Text = n > 0 ? $"{n} prize{(n == 1 ? "" : "s")}" : "no prizes"; }
            var list = new StackPanel { Spacing = 4 };
            var texts = new List<TextBox>();
            void Fill(PrizeSet ps)
            {
                list.Children.Clear(); texts.Clear();
                for (int i = 0; i < ps.Count; i++)
                {
                    var tb = Box(ps.Prizes![i], Prizes.Default, 260); tb.MaxLength = 80;
                    texts.Add(tb);
                    list.Children.Add(Row(Text($"Prize {i + 1}", 12, wrap: false), tb));
                }
            }
            Fill(Prizes.Norm(p));
            var entry = (g, count, texts, new Expander(), summary);
            count.TextChanged += (_, _) =>
            {
                if (!int.TryParse((count.Text ?? "").Trim(), out var n)) return;
                ReadPrizeUi();
                var resized = Prizes.Resize(_prizeDraft.GetValueOrDefault(g), n);
                _prizeDraft[g] = resized;
                Fill(resized); Sum();
                if (resized.Count > 0) entry.Item4.IsExpanded = true;
            };
            var body = Col(6, Row(Text("Prize count", 12, wrap: false), count), list);
            entry.Item4.Header = Row(Text(g, 13, true, wrap: false), summary);
            entry.Item4.Content = body;
            entry.Item4.HorizontalAlignment = HorizontalAlignment.Stretch;
            entry.Item4.IsExpanded = open.Contains(g) || p.Count > 0;
            _prizeUi.Add(entry);
            Sum();
            _prizeRows.Children.Add(entry.Item4);
        }
    }

    Dictionary<string, PrizeSet>? ReadPrizes()
    {
        if (!_prizesSupported) return null;
        ReadPrizeUi();
        var result = new Dictionary<string, PrizeSet>();
        foreach (var g in PrizeGroups())
            if (_prizeDraft.TryGetValue(g, out var p)) result[g] = Prizes.Norm(p);
        return result;
    }

    void CheckDivs() { var l = ReadDivs(out var err); _divWarn.Text = string.Join(" ", (err != null ? [err] : new List<string>()).Concat(Divisions.Warnings(l))); }

    // ------------------------------------------------------------------ actions
    async Task SaveTournament()
    {
        if (!_svc.AdminMode) { Say(_setupMsg, "Admin only", false); return; }
        var divs = ReadDivs(out var derr);
        if (derr != null) { Say(_setupMsg, derr, false); return; }
        var eventDate = NormDate(_date.Text, out var dateErr);
        if (dateErr != null) { Say(_setupMsg, dateErr, false); return; }
        Say(_setupMsg, "Saving…");
        try
        {
            var (_, message, ok) = await _svc.SaveTournamentAsync(_editingNew ? null : _svc.TournamentId, new TournamentForm
            {
                Name = _name.Text ?? "", YearText = _year.Text ?? "", EventDate = eventDate, Status = TagOf(_status) ?? "setup",
                PublicVisible = _public.IsChecked == true, SpeciesText = _species.Text ?? "", Divisions = divs,
                Prizes = ReadPrizes(),
            });
            if (message.StartsWith("Tournament saved")) Reload();
            Say(_setupMsg, message, ok);
        }
        catch (OfflineException) { Say(_setupMsg, "You're offline – setup changes need an internet connection.", false); }
        catch (Exception e) { Say(_setupMsg, e.Message, false); }
    }

    static string? NormDate(string? raw, out string? err)
    {
        err = null;
        if (string.IsNullOrWhiteSpace(raw)) return null;
        var (d, e) = Divisions.ParseEventDate(raw);
        if (e != null) err = "Event date: " + e.Replace("birth date ", "");
        return d;
    }

    async Task SaveScreen()
    {
        if (!_svc.AdminMode) { Say(_screenMsg, "Admin only", false); return; }
        Say(_screenMsg, "Saving…");
        try
        {
            var err = await _svc.SaveScreenSettingsAsync(_speed.Text ?? "", _pause.Text ?? "", _hdr.Text);
            Say(_screenMsg, err ?? "Saved – the big screen picks this up within about 15 seconds.", err == null);
        }
        catch (OfflineException) { Say(_screenMsg, "You're offline.", false); }
        catch (Exception e) { Say(_screenMsg, e.Message, false); }
    }

    async Task ChooseCsv()
    {
        var f = await OpenTextAsync(this);
        if (f is not { } file) return;
        _importFile.Text = "📄 " + file.name;
        var plan = _svc.BuildImport(file.text, out var err);
        if (err != null) { CancelImport(); Say(_importMsg, err, false); return; }
        _plan = plan;
        var news = plan.NewRows.ToList(); var warned = news.Count(p => p.Warnings.Count > 0);
        var t = _svc.Data.Tournament!;
        var lines = new List<string> { $"{plan.Items.Count} rows • {news.Count} to import • {plan.Items.Count - news.Count} skipped • {warned} with warnings • ages as of {plan.AsOf}{(t.EventDate != null ? " (event date)" : " (today – no event date set)")}" };
        if (plan.IdHeader != null) lines.Add($"Note: the file's “{plan.IdHeader}” column is ignored{(plan.IdsIgnored > 0 ? $" ({plan.IdsIgnored} value{(plan.IdsIgnored == 1 ? "" : "s")})" : "")} – participant numbers are always assigned automatically.");
        if (plan.DivHeader != null) lines.Add($"Note: the file's “{plan.DivHeader}” column is ignored – everyone is in Overall and kids are placed in their youth division from their age.");
        var tests = plan.Items.Count(p => p.Test);
        if (tests > 0) lines.Add($"{tests} row{(tests == 1 ? "" : "s")} look{(tests == 1 ? "s" : "")} like a test entry (a name starts with “Test”) – skipped.");
        if (plan.NoEmailCol || plan.NoPhoneCol) lines.Add($"This file has no {string.Join(" or ", new[] { plan.NoEmailCol ? "email" : null, plan.NoPhoneCol ? "phone" : null }.Where(x => x != null))} column – email and phone are required for every angler.");
        _importSummary.Text = string.Join("\n", lines);
        _importRows.Children.Clear();
        _importRows.Children.Add(Text("Line • Name • Age • Birth date → Age used • Youth division • Holes • Warnings", 12, true));
        foreach (var p in plan.Items)
        {
            var div = p.Division ?? (p.Status == "new" ? (p.OverallOnly ? "Overall only" : "—") : "");
            _importRows.Children.Add(Text($"{p.Line} • {p.Name} • {p.AgeRaw} • {p.BirthRaw} → {p.Age} • {div} • {p.Holes} • {string.Join("; ", p.Warnings)}{(p.Status != "new" ? $"  [{p.Status}]" : "")}", 12,
                fg: p.Status != "new" ? Muted : p.Warnings.Count > 0 ? Warn : Brushes.Black));
        }
        _importGo.Content = $"Import {news.Count}";
        _importGo.IsEnabled = news.Count > 0;
        _importPreview.IsVisible = true;
        _importMsg.Text = "";
    }

    void CancelImport() { _plan = null; _importPreview.IsVisible = false; _importRows.Children.Clear(); }

    async Task Import()
    {
        if (_plan == null) return;
        if (!_svc.AdminMode) { Say(_importMsg, "Admin only", false); return; }
        Say(_importMsg, $"Importing {_plan.NewRows.Count()}…");
        try
        {
            var m = await _svc.ImportAsync(_plan, TagOf(_source) ?? "preregistered");
            CancelImport(); _importFile.Text = "No file chosen";
            Say(_importMsg, m, !m.StartsWith("Stopped"));
        }
        catch (OfflineException) { Say(_importMsg, "You're offline – importing needs an internet connection.", false); }
        catch (Exception e) { Say(_importMsg, e.Message, false); }
    }

    async Task Export(string kind, Func<string> make)
    {
        try
        {
            if (await SaveTextAsync(this, _svc.ExportFileName(kind), make())) Say(_exportMsg, $"Saved {_svc.ExportFileName(kind)}.");
        }
        catch (Exception e) { Say(_exportMsg, e.Message, false); }
    }

    async Task DeleteTournament()
    {
        if (!_svc.AdminMode) return;
        if (!_svc.Online) { Say(_dzMsg, "You need to be online to delete a tournament.", false); return; }
        var r = await Dialogs.DeleteTournament(_owner(), _svc);
        if (r != null) { Reload(); Say(_setupMsg, r); }
    }
}

static class TextBoxExt
{
    public static TextBox With(this TextBox t, double w) { t.Width = w; return t; }
}
