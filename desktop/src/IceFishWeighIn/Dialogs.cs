using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using IceFishWeighIn.Core;
using IceFishWeighIn.Core.Printing;
using static IceFishWeighIn.Ui;

namespace IceFishWeighIn;

/// <summary>Base for the small modal dialogs (Esc closes).</summary>
public class Dlg : Window
{
    public readonly StackPanel Body = new() { Spacing = 10, Margin = new Thickness(20) };
    public Dlg(string title, double width = 520)
    {
        Title = title; Width = width; SizeToContent = SizeToContent.Height; CanResize = false;
        WindowStartupLocation = WindowStartupLocation.CenterOwner; ShowInTaskbar = false;
        MaxHeight = 900;
        Content = new ScrollViewer { Content = Body };
        KeyDown += (_, e) => { if (e.Key == Key.Escape) Close(); };
    }
}

public static class Dialogs
{
    public static async Task<bool> Confirm(Window owner, string title, string text, string ok = "OK", bool danger = false)
    {
        var d = new Dlg(title, 440); bool result = false;
        var okB = Btn(ok, () => { result = true; d.Close(); }, danger ? null : "primary");
        if (danger) Danger(okB);
        d.Body.Children.Add(Text(text));
        d.Body.Children.Add(Row(okB, Btn("Cancel", () => d.Close())));
        await d.ShowDialog(owner);
        return result;
    }

    // ------------------------------------------------------------------ admin PIN
    public static async Task<bool> AdminPin(Window owner, WeighInService svc)
    {
        var d = new Dlg("Admin mode", 400); bool ok = false;
        var pin = new TextBox { PasswordChar = '●', Watermark = "Admin PIN" };
        var msg = Msg();
        async Task Go()
        {
            Say(msg, "Checking…");
            var err = await svc.UnlockAdminAsync(pin.Text ?? "");
            if (err == null) { ok = true; d.Close(); return; }
            Say(msg, err, false); pin.Text = ""; pin.Focus();
        }
        pin.KeyDown += async (_, e) => { if (e.Key == Key.Enter) await Go(); };
        d.Body.Children.Add(H("Enter the admin PIN"));
        d.Body.Children.Add(Hint($"Admin mode unlocks setup, import, exports, delete and the issues list for this sign-in. It locks after {WeighInService.AdminIdleMinutes} minutes without activity."));
        d.Body.Children.Add(pin);
        d.Body.Children.Add(msg);
        d.Body.Children.Add(Row(Btn("Unlock", Go, "primary"), Btn("Cancel", () => d.Close())));
        d.Opened += (_, _) => pin.Focus();
        await d.ShowDialog(owner);
        return ok;
    }

    // ------------------------------------------------------------------ badge card preview + print
    public static async Task Badge(Window owner, WeighInService svc, Participant p)
    {
        var d = new Dlg("Angler ticket – " + p.DisplayName, 440);
        var msg = Msg();
        if (string.IsNullOrEmpty(p.ParticipantCode))
            d.Body.Children.Add(Text("This participant has no badge number yet – it's assigned when the registration uploads. Print the card from the Participants list after that."));
        else
        {
            using (var ms = new MemoryStream(BadgeRenderer.RenderPng(BadgeData.From(p, svc.Data.Tournament))))
                d.Body.Children.Add(new Border { BorderBrush = Line, BorderThickness = new Thickness(1), HorizontalAlignment = HorizontalAlignment.Center,
                    Child = new Image { Source = new Bitmap(ms), Width = 366, Height = 171 } });
            var print = Btn("Print card", async () =>
            {
                Say(msg, "Printing…");
                try { await svc.PrintBadgeAsync(p); Say(msg, "Sent to the printer."); }
                catch (PrintException e) { Say(msg, (e.Sent ? "The printer may not have finished: " : "Not printed: ") + e.Message, false); }
            }, "primary");
            d.Body.Children.Add(Row(print, Btn("Close", () => d.Close())));
            d.Opened += (_, _) => print.Focus();
        }
        d.Body.Children.Add(msg);
        if (string.IsNullOrEmpty(p.ParticipantCode)) d.Body.Children.Add(Btn("Close", () => d.Close()));
        await d.ShowDialog(owner);
    }


    // ------------------------------------------------------------------ purchase raffle tickets + print
    public static async Task<bool> PurchaseRaffle(Window owner, WeighInService svc, Participant p)
    {
        var d = new Dlg("Purchase raffle tickets – " + p.DisplayName, 480);
        bool purchased = false;
        var current = Text($"Badge: {p.ParticipantCode ?? "pending"}  •  Current raffle tickets: {p.RaffleTickets}", 13, fg: Muted);
        var qtyBox = Box("1", "Quantity (1–500)", 110);
        var summary = Text("", 13);
        var go = Btn("Buy & Print", () => { }, "primary");
        var msg = Msg();

        int ParseQty() => int.TryParse((qtyBox.Text ?? "").Trim(), out var q) ? q : 0;
        void UpdateSummary()
        {
            int q = ParseQty();
            if (q >= 1 && q <= 500)
            {
                int price = RafflePricing.PriceDollars(q);
                summary.Text = $"{q} raffle ticket{(q == 1 ? "" : "s")} = {RafflePricing.Dollars(price)}. Will print {q} raffle ticket{(q == 1 ? "" : "s")} + 1 updated angler ticket (new total: {p.RaffleTickets + q} Raffle).";
                go.Content = $"Buy & Print {q} Ticket{(q == 1 ? "" : "s")} ({RafflePricing.Dollars(price)})";
            }
            else
            {
                summary.Text = "Enter a whole number between 1 and 500.";
                go.Content = "Buy & Print";
            }
        }
        qtyBox.TextChanged += (_, _) => UpdateSummary();
        Button Quick(int n) => Btn($"{n} ({RafflePricing.Dollars(RafflePricing.PriceDollars(n))})", () => { qtyBox.Text = n.ToString(); qtyBox.Focus(); });
        UpdateSummary();
        async Task Submit()
        {
            int q = ParseQty();
            if (q < 1 || q > 500) { Say(msg, "Enter a quantity between 1 and 500.", false); qtyBox.Focus(); return; }
            if (string.IsNullOrEmpty(p.ParticipantCode)) { Say(msg, "This participant has no badge number yet.", false); return; }
            go.IsEnabled = false;
            try
            {
                Say(msg, "Saving purchase…");
                var res = await svc.PurchaseRaffleTicketsAsync(p, q);
                purchased = true;
                current.Text = $"Badge: {p.ParticipantCode}  •  Current raffle tickets: {res.TotalTickets}";
                Say(msg, $"Saved! Printing {q} raffle ticket{(q == 1 ? "" : "s")} + 1 updated angler ticket…");
                await svc.PrintRafflePurchaseAsync(p, q, res.PurchasedAt);
                Say(msg, $"Sold {q} raffle ticket{(q == 1 ? "" : "s")} for {RafflePricing.Dollars(res.AmountDollars ?? RafflePricing.PriceDollars(q))}. Printed {q} raffle ticket{(q == 1 ? "" : "s")} + updated angler ticket ({res.TotalTickets} Raffle).");
                _ = svc.LoadRaffleSalesAsync();
                UpdateSummary();
            }
            catch (PrintException e)
            {
                Say(msg, "Purchase saved, but printing failed: " + e.Message, false);
            }
            catch (Exception e)
            {
                Say(msg, e.Message, false);
            }
            finally { go.IsEnabled = true; }
        }
        go.Click += async (_, _) => await Submit();
        qtyBox.KeyDown += async (_, e) => { if (e.Key == Key.Enter) await Submit(); };

        // Live preview of a single raffle ticket
        if (!string.IsNullOrEmpty(p.ParticipantCode))
        {
            using var ms = new MemoryStream(BadgeRenderer.RenderRaffleTicketPng(RaffleTicketData.From(p, DateTimeOffset.UtcNow)));
            d.Body.Children.Add(new Border
            {
                BorderBrush = Line, BorderThickness = new Thickness(1), HorizontalAlignment = HorizontalAlignment.Center,
                Child = new Image { Source = new Bitmap(ms), Width = 366, Height = 171 },
            });
        }

        d.Body.Children.Add(current);
        d.Body.Children.Add(Hint(RafflePricing.Note));
        d.Body.Children.Add(Wrap(Quick(1), Quick(3), Quick(10), qtyBox));
        d.Body.Children.Add(summary);
        d.Body.Children.Add(Row(go, Btn("Close", () => d.Close())));
        d.Body.Children.Add(msg);
        d.Opened += (_, _) => qtyBox.Focus();
        await d.ShowDialog(owner);
        return purchased;
    }

    // ------------------------------------------------------------------ walk-up / edit participant
    /// <summary>Returns the saved participant (null if cancelled).</summary>
    public static async Task<WeighInService.SaveResult?> Participant(Window owner, WeighInService svc, Participant? p)
    {
        var t = svc.Data.Tournament;
        var d = new Dlg(p == null ? "Walk-up registration" : "Edit participant", 520);
        WeighInService.SaveResult? result = null;
        var name = Box(p?.DisplayName, "Full name");
        var years = Box(p?.BirthDate == null ? p?.Age?.ToString() : "", "Age in years", 120);
        var birth = Box(p?.BirthDate, "YYYY-MM-DD or MM/DD/YYYY", 200);
        var email = Box(p?.Email, "name@example.com");
        var phone = Box(p?.Phone, "Phone");
        var notes = Box(p?.Notes, "Optional day-of notes", maxLen: 300);
        var h1 = new RadioButton { Content = "One hole ticket", GroupName = "holes", IsChecked = p?.HoleTickets == 1 };
        var h2 = new RadioButton { Content = "Two hole ticket", GroupName = "holes", IsChecked = p?.HoleTickets == 2 };
        var preview = Text("", 13);
        var msg = Msg();
        var asOf = Divisions.AsOfDate(t);
        int? AgeNow(out string? birthIso, out string? err)
        {
            var (date, e) = Divisions.ParseBirthDate(birth.Text, asOf);
            birthIso = date; err = e;
            return date != null ? Divisions.AgeOn(date, asOf) : Divisions.ReadAge(years.Text);
        }
        void Update()
        {
            var age = AgeNow(out var b, out var e);
            years.IsEnabled = b == null;
            if (b != null) years.Text = age?.ToString();
            if (e != null) { preview.Text = e; preview.Foreground = Bad; return; }
            var div = Divisions.ForAge(t, age);
            (preview.Text, preview.Foreground) = div != null ? ("Overall + " + div, Ok)
                : Divisions.OverallOnlyAge(t, age) ? ("Overall (adult)", Muted)
                : age == null ? ("Enter an age or birth date – kids are placed in their youth division automatically", Bad)
                : ($"⚠ No youth division matches age {age}", Bad);
        }
        birth.TextChanged += (_, _) => Update();
        years.TextChanged += (_, _) => Update();
        void Save()
        {
            AgeNow(out var b, out var e);
            if (e != null) { Say(msg, e, false); birth.Focus(); return; }
            var r = svc.SaveParticipant(p?.Id, new ParticipantForm
            {
                Name = name.Text ?? "", AgeText = years.Text ?? "", BirthDate = b, Email = email.Text ?? "", Phone = phone.Text ?? "",
                Holes = h1.IsChecked == true ? 1 : h2.IsChecked == true ? 2 : null,
                Notes = notes.Text ?? "",
            });
            if (r.Error != null) { Say(msg, r.Error, false); return; }
            result = r; d.Close();
        }
        d.Body.Children.Add(Field("Name", name));
        d.Body.Children.Add(Wrap(Field("Age (years)", years), Field($"…or birth date (age on {asOf})", birth)));
        d.Body.Children.Add(preview);
        d.Body.Children.Add(Field("Email", email));
        d.Body.Children.Add(Field("Phone", phone));
        d.Body.Children.Add(Field("Hole tickets", Row(h1, h2)));
        d.Body.Children.Add(Field("Notes (optional)", notes));
        if (p?.ParticipantCode != null) d.Body.Children.Add(Hint("Badge number " + p.ParticipantCode));
        d.Body.Children.Add(msg);
        d.Body.Children.Add(Row(Btn("Save", Save, "primary"), Btn("Cancel", () => d.Close())));
        d.Opened += (_, _) => name.Focus();
        Update();
        await d.ShowDialog(owner);
        return result;
    }

    // ------------------------------------------------------------------ ticket: edit / void / restore / reprint / history
    /// <summary>Returns a message for the main screen (null if nothing done).</summary>
    public static async Task<string?> Ticket(Window owner, WeighInService svc, Catch c0, Func<Catch, Task> reprint)
    {
        var c = c0;
        var d = new Dlg("Ticket " + Codes.TicketLabel(c), 560);
        string? result = null;
        var voided = c.Status != "active";
        var people = svc.Data.Participants.OrderBy(x => x.DisplayName, StringComparer.CurrentCultureIgnoreCase)
            .Select(x => KeyValuePair.Create(x.Id.ToString(), $"{x.DisplayName} — {x.ParticipantCode ?? "no #"}{(x.AgeGroup != null ? $" ({x.AgeGroup})" : "")}"));
        var angler = Combo(people, c.ParticipantId.ToString()); angler.HorizontalAlignment = HorizontalAlignment.Stretch;
        var species = Combo(svc.Data.Species.Select(s => KeyValuePair.Create(s.Id.ToString(), s.Name)), c.SpeciesId.ToString(), 240);
        var weight = Box(c.WeightLbs.ToString("0.00", System.Globalization.CultureInfo.InvariantCulture), "lbs", 140);
        var note = Box(c.Note, "Note (optional)", maxLen: 200);
        var msg = Msg();
        var history = Col(4);
        d.Body.Children.Add(Hint($"Code {Codes.TicketCode(c.Id)} • weighed {CentralTime.Format(c.WeighedAt)}{(c.Station != null ? " at " + c.Station : "")}{(c.Pending ? " • not synced yet" : "")}"));
        if (voided)
            d.Body.Children.Add(new Border { Background = new SolidColorBrush(Color.Parse("#fef2f2")), Padding = new Thickness(8), CornerRadius = new CornerRadius(6),
                Child = Text($"Voided{(c.VoidReason != null ? ": " + c.VoidReason : "")}. It doesn't count on any leaderboard.", fg: Bad) });
        d.Body.Children.Add(Field("Angler", angler));
        d.Body.Children.Add(Wrap(Field("Species", species), Field("Weight (lbs)", weight)));
        d.Body.Children.Add(Field("Note", note));
        d.Body.Children.Add(msg);
        void Save()
        {
            var err = svc.EditTicket(c, Guid.Parse(TagOf(angler)!), TagOf(species) is string s ? Guid.Parse(s) : null, weight.Text ?? "", note.Text);
            if (err == "Nothing changed.") { Say(msg, err); return; }
            if (err != null) { Say(msg, err, false); return; }
            result = $"Saved ticket {Codes.TicketLabel(c)}{(svc.Online ? "" : " (will sync when back online)")}."; d.Close();
        }
        var voidReason = Box(null, "Reason (required), e.g. duplicate weigh-in", maxLen: 200);
        var voidPanel = Col(6, voidReason, Row(Danger(Btn("Confirm void", () =>
        {
            if (string.IsNullOrWhiteSpace(voidReason.Text)) { Say(msg, "Enter a reason.", false); voidReason.Focus(); return; }
            svc.VoidTicket(c, voidReason.Text); result = $"Voided ticket {Codes.TicketLabel(c)}."; d.Close();
        })), Btn("Keep it", () => { })));
        voidPanel.IsVisible = false;
        ((Button)((StackPanel)voidPanel.Children[1]).Children[1]).Click += (_, _) => voidPanel.IsVisible = false;
        var buttons = Wrap(Btn("Save changes", Save, "primary"));
        if (!voided) buttons.Children.Add(Danger(Btn("Void…", () => { voidPanel.IsVisible = true; voidReason.Focus(); })));
        else buttons.Children.Add(Btn("Restore", async () =>
        {
            if (!await Confirm(d, "Restore ticket", $"Restore ticket {Codes.TicketLabel(c)}? It will count on the leaderboards.", "Restore")) return;
            svc.RestoreTicket(c); result = $"{Codes.TicketLabel(c)} counts again."; d.Close();
        }));
        buttons.Children.Add(Btn("Reprint", async () => { await reprint(c); Say(msg, "Reprint sent."); }));
        buttons.Children.Add(Btn("Close", () => d.Close()));
        foreach (var b in buttons.Children) b.Margin = new Thickness(0, 0, 8, 6);
        d.Body.Children.Add(buttons);
        d.Body.Children.Add(voidPanel);
        d.Body.Children.Add(Text("History", 14, true));
        d.Body.Children.Add(history);
        d.Opened += async (_, _) =>
        {
            foreach (var op in svc.PendingUpdatesFor(c.Id)) history.Children.Add(Text("Waiting to sync: " + string.Join(", ", op.Patch?.Select(k => k.Key) ?? []), 12, fg: Warn));
            if (!svc.Online) { history.Children.Add(Hint("History is available when online.")); return; }
            var loading = Hint("Loading…"); history.Children.Add(loading);
            try
            {
                var rows = await svc.TicketHistoryAsync(c.Id);
                history.Children.Remove(loading);
                foreach (var h in rows) history.Children.Add(Text(svc.DescribeHistory(h), 12));
                if (rows.Count == 0) history.Children.Add(Hint("No changes since it was weighed."));
            }
            catch (Exception e) { loading.Text = $"Couldn't load history ({e.Message})."; }
        };
        await d.ShowDialog(owner);
        return result;
    }

    // ------------------------------------------------------------------ report an issue
    public static async Task Issue(Window owner, WeighInService svc, System.Text.Json.Nodes.JsonObject context)
    {
        var d = new Dlg("Report an issue", 600);
        var title = Box(null, "Short title, e.g. Ticket printer cuts off the weight", maxLen: 200);
        var type = Combo(Core.Issue.Types, "bug", 160);
        var pri = Combo(Core.Issue.Priorities, "normal", 160);
        var desc = Box(null, "What happened? What did you expect?", multi: true, maxLen: 8000);
        var name = Box(svc.Settings.ReporterName ?? svc.Profile?.Email, "Your name");
        var msg = Msg();
        var mine = Col(6);
        var send = Btn("Send report", (Action?)null, "primary");
        send.Click += async (_, _) =>
        {
            if ((title.Text ?? "").Trim().Length < 3) { Say(msg, "Please enter a short title (at least 3 characters).", false); title.Focus(); return; }
            if (!svc.Online) { Say(msg, "You're offline – reports need an internet connection. Try again when you're back online.", false); return; }
            Say(msg, "Sending…");
            try
            {
                await svc.SubmitIssueAsync(title.Text ?? "", desc.Text ?? "", TagOf(type)!, TagOf(pri)!, name.Text, context);
                d.Close();
                await Confirm(owner, "Thanks", "Your report was sent. You can check its status under \"Report an issue\" → Your reports.");
            }
            catch (OfflineException) { Say(msg, "Couldn't reach the server – try again in a moment.", false); }
            catch (Exception e) { Say(msg, e.Message, false); }
        };
        d.Body.Children.Add(Field("Title", title));
        d.Body.Children.Add(Wrap(Field("Type", type), Field("Priority", pri)));
        d.Body.Children.Add(Field("Description", desc));
        d.Body.Children.Add(Field("Your name", name));
        d.Body.Children.Add(new Expander { Header = "Details sent with the report", Content = Text(string.Join("\n", context.Select(kv => $"{kv.Key}: {kv.Value}")), 11, fg: Muted) });
        d.Body.Children.Add(msg);
        d.Body.Children.Add(Row(send, Btn("Cancel", () => d.Close())));
        d.Body.Children.Add(Text("Your reports", 14, true));
        d.Body.Children.Add(mine);
        d.Opened += async (_, _) =>
        {
            title.Focus();
            try
            {
                var list = await svc.MyIssuesAsync();
                foreach (var i in list)
                    mine.Children.Add(Card(Col(2,
                        Row(Text(i.Title, 13, true), Chip(Core.Issue.Statuses.GetValueOrDefault(i.Status, i.Status), StatusBg(i.Status))),
                        Hint($"{Core.Issue.Types.GetValueOrDefault(i.Type, i.Type)} • {CentralTime.Format(i.CreatedAt)}"),
                        i.AdminNotes != null ? Text("Admin notes: " + i.AdminNotes, 12) : new Control())));
                if (list.Count == 0) mine.Children.Add(Hint("No reports yet."));
            }
            catch { mine.Children.Add(Hint(svc.Online ? "Couldn't load your reports." : "Available when online.")); }
        };
        await d.ShowDialog(owner);
    }

    public static string StatusBg(string st) => st switch { "open" => "#fef3c7", "in_progress" => "#dbeafe", "done" => "#dcfce7", _ => "#e2e8f0" };

    // ------------------------------------------------------------------ upload queue
    public static async Task Queue(Window owner, WeighInService svc)
    {
        var d = new Dlg("Changes waiting to upload", 620);
        var list = Col(4);
        var msg = Msg();
        bool confirmDiscard = false;
        Button discard = null!;
        void Fill()
        {
            list.Children.Clear();
            list.Children.Add(Text($"{svc.Queue.Count} waiting", 14, true));
            foreach (var op in svc.Queue) list.Children.Add(Text("• " + svc.Describe(op), 12));
            if (svc.Failed.Count > 0)
            {
                list.Children.Add(Text($"{svc.Failed.Count} rejected by the server", 14, true, Bad));
                foreach (var op in svc.Failed) list.Children.Add(Text($"• {svc.Describe(op)} – {op.Error}", 12, fg: Bad));
            }
            discard.IsVisible = svc.Failed.Count > 0;
        }
        discard = Danger(Btn("Discard rejected…", () =>
        {
            if (!confirmDiscard) { confirmDiscard = true; discard.Content = "Click again to discard (they won't be saved)"; return; }
            svc.DiscardFailed(); confirmDiscard = false; discard.Content = "Discard rejected…"; Fill();
        }));
        d.Body.Children.Add(Hint("Changes are saved on this laptop first and upload in order. Rejected ones need a decision: try again (e.g. after Admin mode or a fix), or discard."));
        d.Body.Children.Add(list);
        d.Body.Children.Add(msg);
        d.Body.Children.Add(Wrap(Btn("Upload now", async () => { await svc.FlushAsync(); Fill(); Say(msg, svc.Online ? "Done." : "Still offline.", svc.Online); }, "primary"),
            Btn("Try rejected again", async () => { await svc.RetryFailedAsync(); Fill(); }), discard, Btn("Close", () => d.Close())));
        Fill();
        await d.ShowDialog(owner);
    }

    // ------------------------------------------------------------------ delete tournament
    public static async Task<string?> DeleteTournament(Window owner, WeighInService svc)
    {
        var t = svc.Data.Tournament; if (t == null) return null;
        string? result = null;
        var d = new Dlg("Delete tournament", 480);
        string N(int x, string w) => $"{x} {w}{(x == 1 || w == "species" ? "" : "s")}";
        var typed = Box(null, t.Name);
        var msg = Msg();
        var go = Danger(Btn("Delete forever", async () =>
        {
            Say(msg, "Deleting…");
            try { result = await svc.DeleteTournamentAsync(typed.Text ?? ""); d.Close(); }
            catch (Exception e) { Say(msg, e.Message, false); }
        }));
        go.IsEnabled = false;
        typed.TextChanged += (_, _) => go.IsEnabled = (typed.Text ?? "").Trim() == t.Name.Trim();
        d.Body.Children.Add(Text($"This permanently deletes \"{t.Name}\" and everything in it:", bold: true));
        d.Body.Children.Add(Text($"• {N(svc.Data.Participants.Count, "participant")}\n• {N(svc.Data.Catches.Count, "weigh-in")}\n• {N(svc.Data.Species.Count, "species")}"));
        d.Body.Children.Add(Text("Export anything you need first. This can't be undone.", fg: Bad));
        d.Body.Children.Add(Field($"Type the tournament name ({t.Name}) to confirm", typed));
        d.Body.Children.Add(msg);
        d.Body.Children.Add(Row(go, Btn("Cancel", () => d.Close())));
        d.Opened += (_, _) => typed.Focus();
        await d.ShowDialog(owner);
        return result;
    }
}
