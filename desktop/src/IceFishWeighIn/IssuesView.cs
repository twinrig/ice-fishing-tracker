using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using IceFishWeighIn.Core;
using static IceFishWeighIn.Ui;

namespace IceFishWeighIn;

/// <summary>Issues tab (Admin mode): every report, with status / priority / admin notes.</summary>
sealed class IssuesView : UserControl
{
    readonly WeighInService _svc;
    readonly ComboBox _filter = Combo([new("active", "Open + in progress"), new("open", "Open"), new("in_progress", "In progress"), new("done", "Done"), new("wont_fix", "Won't fix"), new("all", "All")], "active", 200);
    readonly TextBlock _counts = Text("", 13), _msg = Msg();
    readonly StackPanel _list = new() { Spacing = 0 };
    List<Issue>? _shown;

    public IssuesView(WeighInService svc, Func<Task> report)
    {
        _svc = svc;
        _filter.SelectionChanged += (_, _) => { _shown = null; Render(); };
        Content = new ScrollViewer
        {
            Content = new StackPanel
            {
                Margin = new Thickness(20), MaxWidth = 1000, HorizontalAlignment = HorizontalAlignment.Left, Spacing = 8,
                Children = { H("Issues"), Wrap(_filter, Btn("Refresh", Load), Btn("+ Report an issue", report)), _counts, _msg, _list },
            },
        };
    }

    public async Task Load()
    {
        try { await _svc.LoadIssuesAsync(); _shown = null; Render(); _msg.Text = ""; }
        catch (OfflineException) { _msg.Text = ""; Render(); }
        catch (Exception e) { Say(_msg, "Couldn't load issues: " + e.Message, false); }
    }

    public void Render()
    {
        if (!IsVisible) return;
        if (!_svc.AdminMode) { _list.Children.Clear(); _counts.Text = "Switch to Admin mode to see all issues."; _shown = null; return; }
        var all = _svc.Issues;
        if (all == null) { _counts.Text = _svc.Online ? "Loading…" : "Issues are available when online."; return; }
        int C(string st) => all.Count(i => i.Status == st);
        _counts.Text = $"{C("open")} open • {C("in_progress")} in progress • {C("done")} done • {C("wont_fix")} won't fix • {all.Count} total";
        var f = TagOf(_filter) ?? "active";
        var list = all.Where(i => f == "all" || (f == "active" ? i.Status is "open" or "in_progress" : i.Status == f)).ToList();
        if (_shown != null && _shown.SequenceEqual(list)) return; // keep edits in progress
        _shown = list;
        _list.Children.Clear();
        foreach (var i in list) _list.Children.Add(Card(i));
        if (list.Count == 0) _list.Children.Add(Hint("No issues here."));
    }

    Control Card(Issue i)
    {
        var ctx = i.Context ?? [];
        var status = Combo(Issue.Statuses, i.Status, 150);
        var pri = Combo(Issue.Priorities, i.Priority, 120);
        var notes = Box(i.AdminNotes, "Admin notes (the reporter can see these)", multi: true, maxLen: 4000);
        notes.MinWidth = 320;
        var msg = Msg();
        var save = Btn("Save", async () =>
        {
            try
            {
                var err = await _svc.SaveIssueAsync(i.Id, TagOf(status)!, TagOf(pri)!, notes.Text);
                Say(msg, err ?? "Issue saved.", err == null);
                if (err == null) { _shown = null; Render(); }
            }
            catch (OfflineException) { Say(msg, "You're offline.", false); }
            catch (Exception e) { Say(msg, e.Message, false); }
        }, "primary");
        var meta = $"{Issue.Types.GetValueOrDefault(i.Type, i.Type)} • {i.ReporterName}{(i.ReporterEmail != null && i.ReporterEmail != i.ReporterName ? $" <{i.ReporterEmail}>" : "")} • {CentralTime.Format(i.CreatedAt)}"
            + (ctx["view"] != null ? $" • {ctx["view"]} / {ctx["mode"]}" : "") + (ctx["tournament_name"] != null ? " • " + ctx["tournament_name"] : "");
        var body = Col(6,
            Row(Text(i.Title, 15, true), Chip(Issue.Statuses.GetValueOrDefault(i.Status, i.Status), Dialogs.StatusBg(i.Status)),
                Chip(Issue.Priorities.GetValueOrDefault(i.Priority, i.Priority), i.Priority == "high" ? "#fee2e2" : "#f1f5f9", i.Priority == "high" ? "#991b1b" : "#334155")),
            Hint(meta));
        if (!string.IsNullOrWhiteSpace(i.Description)) body.Children.Add(Text(i.Description, 13));
        if (ctx.Count > 0) body.Children.Add(new Expander { Header = "Details", Content = Text(string.Join("\n", ctx.Select(kv => $"{kv.Key}: {kv.Value}")), 11, fg: Muted) });
        body.Children.Add(Wrap(Field("Status", status), Field("Priority", pri), Field("Admin notes", notes), save));
        body.Children.Add(msg);
        if (i.UpdatedAt is { } u && (u - i.CreatedAt).TotalSeconds > 2) body.Children.Add(Hint("Updated " + CentralTime.Format(u)));
        return Ui.Card(body, border: i.Priority == "high" && i.Status == "open" ? new SolidColorBrush(Color.Parse("#fca5a5")) : null);
    }
}
