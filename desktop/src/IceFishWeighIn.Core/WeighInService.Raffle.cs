using System.Text.Json.Nodes;
using IceFishWeighIn.Core.Printing;

namespace IceFishWeighIn.Core;

public sealed record RafflePurchaseResult(Guid PurchaseId, int Quantity, int TotalTickets, DateTimeOffset PurchasedAt, int? AmountDollars = null);

public sealed record RaffleSales(int Tickets, int Dollars);

public sealed partial class WeighInService
{
    public List<RaffleWinner>? RaffleWinners { get; private set; }
    /// <summary>Raffle tickets sold and dollars collected for the current tournament (from raffle_purchases); null until loaded.</summary>
    public RaffleSales? RaffleSalesTotals { get; private set; }

    sealed class RafflePurchaseRow { public int Quantity { get; set; } public int? AmountDollars { get; set; } }

    /// <summary>Loads raffle sales totals. Before the pricing migration, amount_dollars doesn't exist yet,
    /// so it falls back to pricing each purchase's quantity locally.</summary>
    public async Task LoadRaffleSalesAsync(CancellationToken ct = default)
    {
        if (TournamentId is not { } tid) { RaffleSalesTotals = null; return; }
        List<RafflePurchaseRow> rows;
        try { rows = await Api.GetAllAsync<RafflePurchaseRow>("raffle_purchases", $"tournament_id=eq.{tid}", "purchased_at.asc", ct); }
        catch (ApiException)
        {
            try { rows = await Api.GetAsync<RafflePurchaseRow>($"raffle_purchases?select=quantity&tournament_id=eq.{tid}&order=purchased_at.asc&limit=10000", ct); }
            catch { return; }
        }
        catch (OfflineException) { return; }
        if (TournamentId != tid) return;
        RaffleSalesTotals = new RaffleSales(rows.Sum(r => Math.Max(0, r.Quantity)), rows.Sum(r => r.AmountDollars ?? RafflePricing.PriceDollars(r.Quantity)));
        Notify();
    }

    /// <summary>"12 raffle tickets sold · $240", or "" when nothing has been sold.</summary>
    public string RaffleSalesText()
    {
        int tickets = Data.Participants.Sum(p => Math.Max(0, p.RaffleTickets));
        var s = RaffleSalesTotals;
        if (tickets == 0 && (s?.Tickets ?? 0) == 0) return "";
        int n = s?.Tickets ?? tickets;
        return $"{n} raffle ticket{(n == 1 ? "" : "s")} sold" + (s != null ? " · " + RafflePricing.Dollars(s.Dollars) : "");
    }

    /// <summary>Atomically records a raffle ticket purchase for a participant via the Supabase RPC
    /// and updates the local cached participant's running total.</summary>
    public async Task<RafflePurchaseResult> PurchaseRaffleTicketsAsync(Participant p, int quantity, CancellationToken ct = default)
    {
        if (quantity < 1 || quantity > 500)
            throw new ArgumentOutOfRangeException(nameof(quantity), "Quantity must be between 1 and 500.");
        if (string.IsNullOrEmpty(p.ParticipantCode))
            throw new InvalidOperationException("This participant has no badge number yet.");
        var r = await Api.RpcAsync("purchase_raffle_tickets", new { p_participant_id = p.Id, p_quantity = quantity }, ct);
        if (r == null) throw new InvalidOperationException("No response from raffle purchase RPC.");
        int total = r["raffle_tickets"]?.GetValue<int>() ?? (p.RaffleTickets + quantity);
        var purchasedAt = DateTimeOffset.TryParse(r["purchased_at"]?.ToString(), out var dt) ? dt : DateTimeOffset.UtcNow;
        var purchaseId = Guid.TryParse(r["id"]?.ToString(), out var pid) ? pid : Guid.NewGuid();

        var local = Data.Participants.FirstOrDefault(x => x.Id == p.Id);
        if (local != null) local.RaffleTickets = total;
        p.RaffleTickets = total;
        if (TournamentId is { } tid) Store.SaveCache(tid, Data);
        Notify();
        int? amount = r["amount_dollars"] is JsonNode an && an.GetValueKind() == System.Text.Json.JsonValueKind.Number ? an.GetValue<int>() : null;
        _ = LoadRaffleSalesAsync();
        return new RafflePurchaseResult(purchaseId, quantity, total, purchasedAt, amount);
    }

    /// <summary>Prints <paramref name="quantity"/> physical raffle tickets (1 label per ticket purchased)
    /// and immediately afterwards prints 1 updated angler ticket showing the new raffle ticket total.</summary>
    public async Task PrintRafflePurchaseAsync(Participant p, int quantity, DateTimeOffset purchasedAt, CancellationToken ct = default)
    {
        if (quantity < 1 || quantity > 500)
            throw new PrintException("Quantity must be between 1 and 500.", sent: false);
        if (string.IsNullOrEmpty(p.ParticipantCode))
            throw new PrintException("This participant has no badge number yet (it's assigned when it uploads).", sent: false);
        var ticket = RaffleTicketData.From(p, purchasedAt);
        for (int i = 0; i < quantity; i++)
            await Printer.PrintRaffleTicketAsync(ticket, ct);
        await PrintBadgeAsync(p);
    }

    public async Task LoadRaffleWinnersAsync(CancellationToken ct = default)
    {
        if (TournamentId is not { } tid) { RaffleWinners = []; Notify(); return; }
        var rows = await Api.GetAsync<RaffleWinner>($"raffle_winners?select=*&tournament_id=eq.{tid}&order=created_at.desc,id.desc", ct);
        RaffleWinners = rows;
        Data.RaffleWinners = rows;
        await LoadRaffleSalesAsync(ct);
        Store.SaveCache(tid, Data);
        Notify();
    }

    public async Task<RaffleWinner> AddRaffleWinnerAsync(string winnerName, string prizeName, Guid? participantId = null, CancellationToken ct = default)
    {
        if (!AdminMode) throw new InvalidOperationException("Switch to Admin mode to add raffle winners.");
        if (TournamentId is not { } tid) throw new InvalidOperationException("Select a tournament first.");
        winnerName = (winnerName ?? "").Trim();
        prizeName = (prizeName ?? "").Trim();
        if (winnerName.Length == 0) throw new ArgumentException("Enter a winner name.");
        if (prizeName.Length == 0) throw new ArgumentException("Enter a prize name.");
        var rows = await Api.PostAsync<RaffleWinner>("raffle_winners", new
        {
            tournament_id = tid,
            winner_name = winnerName,
            prize_name = prizeName,
            participant_id = participantId,
        }, ct: ct);
        var created = rows.FirstOrDefault() ?? throw new InvalidOperationException("Could not save raffle winner.");
        RaffleWinners = [created, .. (RaffleWinners ?? [])];
        Data.RaffleWinners = RaffleWinners;
        Store.SaveCache(tid, Data);
        Notify();
        return created;
    }

    public async Task<RaffleWinner> UpdateRaffleWinnerAsync(Guid id, string winnerName, string prizeName, CancellationToken ct = default)
    {
        if (!AdminMode) throw new InvalidOperationException("Switch to Admin mode to edit raffle winners.");
        winnerName = (winnerName ?? "").Trim();
        prizeName = (prizeName ?? "").Trim();
        if (winnerName.Length == 0) throw new ArgumentException("Enter a winner name.");
        if (prizeName.Length == 0) throw new ArgumentException("Enter a prize name.");
        var rows = await Api.PatchAsync<RaffleWinner>($"raffle_winners?id=eq.{id}", new
        {
            winner_name = winnerName,
            prize_name = prizeName,
        }, ct);
        var updated = rows.FirstOrDefault() ?? throw new InvalidOperationException("Not saved – Admin mode may have locked. Enter the PIN again.");
        if (RaffleWinners != null)
        {
            int idx = RaffleWinners.FindIndex(x => x.Id == id);
            if (idx >= 0) RaffleWinners[idx] = updated;
        }
        if (TournamentId is { } tid) { Data.RaffleWinners = RaffleWinners ?? []; Store.SaveCache(tid, Data); }
        Notify();
        return updated;
    }

    public async Task DeleteRaffleWinnerAsync(Guid id, CancellationToken ct = default)
    {
        if (!AdminMode) throw new InvalidOperationException("Switch to Admin mode to delete raffle winners.");
        await Api.DeleteAsync($"raffle_winners?id=eq.{id}", ct);
        if (RaffleWinners != null) RaffleWinners.RemoveAll(x => x.Id == id);
        if (TournamentId is { } tid) { Data.RaffleWinners = RaffleWinners ?? []; Store.SaveCache(tid, Data); }
        Notify();
    }
}
