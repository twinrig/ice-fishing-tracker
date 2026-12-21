using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using IceFishWeighIn.Core;
using static IceFishWeighIn.Ui;

namespace IceFishWeighIn;

/// <summary>Participants tab (Normal mode and up): find by number (+ badge card), filter, counts, walk-up / edit.</summary>
sealed class ParticipantsView : UserControl
{
    readonly WeighInService _svc;
    readonly Func<Window> _owner;
    readonly TextBox _find = Box(null, "Participant number, e.g. 42", 220), _filter = Box(null, "Filter by name or number ( ! = needs an age )", 360);
    readonly TextBlock _findMsg = Msg(), _summary = Hint(""), _pool = Hint(""), _listInfo = Hint("");
    readonly StackPanel _list = new() { Spacing = 0 };
    int _limit = 200;

    public ParticipantsView(WeighInService svc, Func<Window> owner)
    {
        _svc = svc; _owner = owner;
        _find.KeyDown += async (_, e) => { if (e.Key == Key.Enter) await Find(); };
        _filter.TextChanged += (_, _) => { _limit = 200; Render(); };
        var more = Btn("Show more", () => { _limit += 500; Render(); });
        Content = new ScrollViewer
        {
            Content = new StackPanel
            {
                Margin = new Thickness(20), Spacing = 0, MaxWidth = 1000, HorizontalAlignment = HorizontalAlignment.Left,
                Children =
                {
                    Card(Col(8, Wrap(_find, Btn("Find & show card", Find, "primary"), Btn("+ Walk-up registration", Walkup)), _findMsg, _pool), "Check in / badge cards"),
                    Card(Col(8, _filter, _summary, _listInfo, _list, more), "Participants"),
                },
            },
        };
        more.IsVisible = false;
        _more = more;
    }
    readonly Button _more;

    async Task Find()
    {
        var p = _svc.FindParticipant(_find.Text ?? "");
        if ((_find.Text ?? "").Trim().Length == 0) { Say(_findMsg, "Enter a participant number", false); return; }
        if (p == null) { Say(_findMsg, "Not found: " + (Codes.NormalizeParticipantCode(_svc.Data.Tournament?.Year, _find.Text) ?? _find.Text), false); return; }
        Say(_findMsg, $"Found: {p.DisplayName} ({Divisions.Text(p, _svc.Data.Tournament)})");
        _filter.Text = p.ParticipantCode; _find.Text = "";
        await Dialogs.Badge(_owner(), _svc, p);
    }

    async Task Walkup()
    {
        if (_svc.Data.Tournament == null) { Say(_findMsg, "Select or create a tournament first", false); return; }
        var r = await Dialogs.Participant(_owner(), _svc, null);
        if (r?.Participant is not { } p) return;
        Render();
        if (p.ParticipantCode != null) await Dialogs.Badge(_owner(), _svc, p);
        else await Dialogs.Confirm(_owner(), "Saved", "Saved. No reserved badge number was available on this laptop, so the number will be assigned when it syncs. Print the card from the list after that.");
    }

    async Task Edit(Participant p)
    {
        var r = await Dialogs.Participant(_owner(), _svc, p);
        if (r != null) { Say(_findMsg, $"Saved {r.Participant?.DisplayName ?? p.DisplayName}{(_svc.Online ? "" : " (will sync when back online)")}."); Render(); }
    }

    public void Render()
    {
        if (!IsVisible) return;
        var t = _svc.Data.Tournament;
        _pool.Text = _svc.CodePoolCount is int n and > 0 ? $"{n} badge numbers reserved on this laptop for offline walk-ups." : "";
        if (t == null) { _summary.Text = "Select a tournament."; _list.Children.Clear(); return; }
        _summary.Text = _svc.ParticipantSummary();
        var all = _svc.FilterParticipants(_filter.Text ?? "");
        _listInfo.Text = (_filter.Text ?? "").Trim().Length > 0 ? $"{all.Count} match{(all.Count == 1 ? "" : "es")}" : "";
        _list.Children.Clear();
        foreach (var p in all.Take(_limit)) _list.Children.Add(RowFor(p, t));
        if (all.Count == 0) _list.Children.Add(Hint(_svc.Data.Participants.Count == 0 ? "No participants yet." : "No participants match."));
        _more.IsVisible = all.Count > _limit;
    }

    Control RowFor(Participant p, Tournament t)
    {
        var st = Divisions.State(p, t);
        var div = st switch
        {
            "overall" => Text("Overall", 12, fg: Muted),
            "noage" => Text("⚠ Age missing – needed to place kids in a youth division", 12, true, Bad),
            "nomatch" => Text($"⚠ No youth division matches age {p.Age}", 12, true, Bad),
            _ => Text("Overall + " + p.AgeGroup + ((t.AgeGroups ?? []).Contains(p.AgeGroup!) ? "" : "  (not in this tournament's youth divisions)"), 12),
        };
        var info = string.Join(" • ", new[] { p.Age != null ? "Age " + p.Age : null, Divisions.HolesText(p.HoleTickets), p.Email, p.Phone, !string.IsNullOrWhiteSpace(p.Notes) ? "Note: " + p.Notes : null }.Where(x => !string.IsNullOrEmpty(x)));
        var flags = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 4 };
        if (p.Pending) flags.Children.Add(Chip("not synced", "#fef3c7"));
        if (p.Failed) flags.Children.Add(Chip("sync failed", "#fee2e2", "#991b1b"));
        if (p.RaffleTickets > 0) flags.Children.Add(Chip($"{p.RaffleTickets} raffle", "#dbeafe", "#1e40af"));
        if (string.IsNullOrEmpty(p.Email) || string.IsNullOrEmpty(p.Phone)) flags.Children.Add(Chip("missing email/phone", "#fef3c7"));
        var raffle = Btn("Raffle", async () => { if (await Dialogs.PurchaseRaffle(_owner(), _svc, p)) Render(); });
        raffle.IsEnabled = p.ParticipantCode != null;
        var print = Btn("Print Card", async () => await Dialogs.Badge(_owner(), _svc, p));
        print.IsEnabled = p.ParticipantCode != null;
        var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto"), Margin = new Thickness(0, 6) };
        var left = Col(1, Row(Text(p.DisplayName, 15, true, wrap: false), Text(p.ParticipantCode ?? "number pending", 12, fg: Muted, wrap: false), flags), div, Hint(info));
        grid.Children.Add(left);
        var buttons = Row(Btn("Edit", () => Edit(p)), raffle, print);
        Grid.SetColumn(buttons, 1);
        grid.Children.Add(buttons);
        return new Border { BorderBrush = Line, BorderThickness = new Thickness(0, 0, 0, 1), Child = grid };
    }
}
