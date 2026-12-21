using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using IceFishWeighIn.Core;
using static IceFishWeighIn.Ui;

namespace IceFishWeighIn;

/// <summary>Raffle tab (Admin mode): enter, edit, and delete raffle prize winners displayed on the Leaderboard & Big Screen.</summary>
sealed class RaffleView : UserControl
{
    readonly WeighInService _svc;
    readonly TextBox _lookup = Box(null, "Optional: scan/type badge # to auto-fill winner", 240);
    readonly TextBox _winner = Box(null, "Winner name", 260, maxLen: 120);
    readonly TextBox _prize = Box(null, "Prize name (e.g. Vexilar FLX-28)", 300, maxLen: 160);
    readonly TextBlock _lookupMsg = Hint(""), _msg = Msg(), _counts = Text("", 13);
    readonly StackPanel _list = new() { Spacing = 0 };
    Guid? _linkedParticipantId;
    List<RaffleWinner>? _shown;

    public RaffleView(WeighInService svc)
    {
        _svc = svc;
        _lookup.KeyDown += (_, e) => { if (e.Key == Key.Enter) LookupAngler(); };
        _winner.TextChanged += (_, _) =>
        {
            if (_linkedParticipantId is { } pid)
            {
                var p = _svc.ParticipantById(pid);
                if (p == null || !string.Equals(p.DisplayName, (_winner.Text ?? "").Trim(), StringComparison.OrdinalIgnoreCase))
                    _linkedParticipantId = null;
            }
        };
        _prize.KeyDown += async (_, e) => { if (e.Key == Key.Enter) await AddWinner(); };

        Content = new ScrollViewer
        {
            Content = new StackPanel
            {
                Margin = new Thickness(20), MaxWidth = 1000, HorizontalAlignment = HorizontalAlignment.Left, Spacing = 0,
                Children =
                {
                    Card(Col(8,
                        Wrap(_lookup, Btn("Fill from badge #", LookupAngler)),
                        _lookupMsg,
                        Wrap(_winner, _prize, Btn("+ Add winner", AddWinner, "primary")),
                        _msg), "Add raffle prize winner"),
                    Card(Col(8,
                        Wrap(_counts, Btn("Refresh", Load)),
                        _list), "Raffle prize winners (live on Leaderboard & Big Screen)"),
                },
            },
        };
    }

    void LookupAngler()
    {
        var q = (_lookup.Text ?? "").Trim();
        if (q.Length == 0) { _lookupMsg.Text = ""; return; }
        var p = _svc.FindParticipant(q);
        if (p == null) { _lookupMsg.Text = "No participant found for " + q; return; }
        _linkedParticipantId = p.Id;
        _winner.Text = p.DisplayName;
        _lookupMsg.Text = $"Filled from {p.DisplayName} ({p.ParticipantCode})";
        _lookup.Text = "";
        _prize.Focus();
    }

    async Task AddWinner()
    {
        var w = (_winner.Text ?? "").Trim();
        var pr = (_prize.Text ?? "").Trim();
        if (w.Length == 0) { Say(_msg, "Enter a winner name.", false); _winner.Focus(); return; }
        if (pr.Length == 0) { Say(_msg, "Enter a prize name.", false); _prize.Focus(); return; }
        try
        {
            await _svc.AddRaffleWinnerAsync(w, pr, _linkedParticipantId);
            _winner.Text = ""; _prize.Text = ""; _lookupMsg.Text = ""; _linkedParticipantId = null;
            _shown = null;
            Say(_msg, $"Added {w} — {pr}.");
            Render();
            _winner.Focus();
        }
        catch (Exception e) { Say(_msg, e.Message, false); }
    }

    public async Task Load()
    {
        try { await _svc.LoadRaffleWinnersAsync(); _shown = null; Render(); }
        catch (OfflineException) { Render(); }
        catch (Exception e) { Say(_msg, "Couldn't load raffle winners: " + e.Message, false); }
    }

    public void Render()
    {
        if (!IsVisible) return;
        if (!_svc.AdminMode) { _list.Children.Clear(); _counts.Text = "Switch to Admin mode to manage raffle winners."; _shown = null; return; }
        var all = _svc.RaffleWinners ?? _svc.Data.RaffleWinners;
        _counts.Text = $"{all.Count} winner{(all.Count == 1 ? "" : "s")}" + (_svc.RaffleSalesText() is { Length: > 0 } rs ? " • Raffle sales: " + rs : "") + " • " + RafflePricing.Note;
        if (_shown != null && _shown.SequenceEqual(all)) return;
        _shown = [.. all];
        _list.Children.Clear();
        foreach (var w in all) _list.Children.Add(RowFor(w));
        if (all.Count == 0) _list.Children.Add(Hint("No raffle winners added yet."));
    }

    Control RowFor(RaffleWinner w)
    {
        var name = Box(w.WinnerName, "Winner name", 220, maxLen: 120);
        var prize = Box(w.PrizeName, "Prize name", 260, maxLen: 160);
        var rowMsg = Msg();
        var save = Btn("Save", async () =>
        {
            try
            {
                await _svc.UpdateRaffleWinnerAsync(w.Id, name.Text ?? "", prize.Text ?? "");
                _shown = null;
                Say(rowMsg, "Saved.");
                Render();
            }
            catch (Exception e) { Say(rowMsg, e.Message, false); }
        }, "primary");
        var del = Btn("Delete", async () =>
        {
            try
            {
                await _svc.DeleteRaffleWinnerAsync(w.Id);
                _shown = null;
                Render();
            }
            catch (Exception e) { Say(rowMsg, e.Message, false); }
        }, "danger");
        return new Border
        {
            BorderBrush = Line, BorderThickness = new Thickness(0, 0, 0, 1), Padding = new Thickness(0, 8),
            Child = Col(4,
                Wrap(name, prize, save, del),
                Hint("Added " + CentralTime.Format(w.CreatedAt)),
                rowMsg),
        };
    }
}
