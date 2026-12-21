using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;

namespace IceFishWeighIn.Core;

public static class Json
{
    public static readonly JsonSerializerOptions Options = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower,
        DefaultIgnoreCondition = JsonIgnoreCondition.Never,
        WriteIndented = false,
        NumberHandling = JsonNumberHandling.AllowReadingFromString,
    };
    public static readonly JsonSerializerOptions Indented = new(Options) { WriteIndented = true };
}

public sealed class DivisionRange
{
    public int? Min { get; set; }
    public int? Max { get; set; }
}

public sealed class Tournament
{
    public Guid Id { get; set; }
    public string Name { get; set; } = "";
    public int Year { get; set; }
    public string? Status { get; set; }
    /// <summary>"YYYY-MM-DD" or null.</summary>
    public string? EventDate { get; set; }
    public bool PublicVisible { get; set; } = true;
    public List<string>? AgeGroups { get; set; }
    public Dictionary<string, DivisionRange>? AgeGroupRanges { get; set; }
    public int? ScreenScrollSpeed { get; set; }
    public int? ScreenPauseSeconds { get; set; }
    public string? HeaderImageUrl { get; set; }
    /// <summary>Leaderboard prizes keyed by board/section name ("Overall", youth division, or species).
    /// Null when the database doesn't have the age_group_prizes column yet; {} = no prizes.</summary>
    public Dictionary<string, PrizeSet>? AgeGroupPrizes { get; set; }
    public override string ToString() => $"{Name} ({Year}){(Status == "active" ? " • live" : "")}";
}

public sealed class PrizeSet
{
    public int Count { get; set; }
    public List<string>? Prizes { get; set; }
}

public static class Prizes
{
    public const string Default = "Prize Winner";
    public const int Max = 100;
    public const string Overall = "Overall";
    static readonly HashSet<string> PanfishSpecies = new(StringComparer.OrdinalIgnoreCase) { "Crappie", "Perch", "Bluegill" };

    public static PrizeSet Norm(PrizeSet? v)
    {
        int count = Math.Clamp(v?.Count ?? 0, 0, Max);
        var src = v?.Prizes ?? [];
        return new PrizeSet { Count = count, Prizes = Enumerable.Range(0, count).Select(i => i < src.Count && !string.IsNullOrWhiteSpace(src[i]) ? src[i] : Default).ToList() };
    }

    public static PrizeSet For(Dictionary<string, PrizeSet>? all, string? group) =>
        string.IsNullOrEmpty(group) || all == null || !all.TryGetValue(group, out var v) ? new PrizeSet { Prizes = [] } : Norm(v);

    public static string At(PrizeSet? p, int rank) => p != null && rank >= 1 && rank <= p.Count ? (p.Prizes ?? []).ElementAtOrDefault(rank - 1) ?? Default : "";

    /// <summary>Resize keeping existing custom text; new places default to "Prize Winner"; extra places are dropped.</summary>
    public static PrizeSet Resize(PrizeSet? p, int count)
    {
        count = Math.Clamp(count, 0, Max);
        var old = p?.Prizes ?? [];
        return new PrizeSet { Count = count, Prizes = Enumerable.Range(0, count).Select(i => i < old.Count && !string.IsNullOrWhiteSpace(old[i]) ? old[i] : Default).ToList() };
    }

    /// <summary>Leaderboard sections that can have prizes: Overall, each youth division, and each species (no separate Adult board).</summary>
    public static List<string> Groups(IEnumerable<string> divisions, IEnumerable<string>? species = null)
    {
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var outList = new List<string>();
        void Add(string? n)
        {
            var s = (n ?? "").Trim();
            if (s.Length > 0 && seen.Add(s)) outList.Add(s);
        }
        Add(Overall);
        foreach (var d in divisions) Add(d);
        if (species != null) foreach (var sp in species) Add(sp);
        return outList;
    }

    /// <summary>Default tournament prize structure: Overall (1st $5,000, 2nd–20th Prize Winner),
    /// each youth division (1st $750, 2nd $400, 3rd $350, 4th–15th Prize Winner),
    /// and panfish species Crappie/Perch/Bluegill (1st Prize Winner).</summary>
    public static Dictionary<string, PrizeSet> Defaults(IEnumerable<string> divisions, IEnumerable<string>? species = null)
    {
        var result = new Dictionary<string, PrizeSet>
        {
            [Overall] = new PrizeSet { Count = 20, Prizes = ["$5,000", .. Enumerable.Repeat(Default, 19)] },
        };
        foreach (var raw in divisions)
        {
            var name = (raw ?? "").Trim();
            if (name.Length == 0 || name.Equals(Overall, StringComparison.OrdinalIgnoreCase)) continue;
            result[name] = new PrizeSet { Count = 15, Prizes = ["$750", "$400", "$350", .. Enumerable.Repeat(Default, 12)] };
        }
        if (species != null)
        {
            foreach (var raw in species)
            {
                var name = (raw ?? "").Trim();
                if (name.Length > 0 && PanfishSpecies.Contains(name))
                    result[name] = new PrizeSet { Count = 1, Prizes = [Default] };
            }
        }
        return result;
    }
}

public sealed class Species
{
    public Guid Id { get; set; }
    public string Name { get; set; } = "";
    public int SortOrder { get; set; }
}

public sealed class Participant
{
    public Guid Id { get; set; }
    public Guid TournamentId { get; set; }
    public string? ParticipantCode { get; set; }
    public string DisplayName { get; set; } = "";
    public string? AgeGroup { get; set; }
    public int? Age { get; set; }
    /// <summary>"YYYY-MM-DD" or null.</summary>
    public string? BirthDate { get; set; }
    public string? Email { get; set; }
    public string? Phone { get; set; }
    public int? HoleTickets { get; set; }
    public int RaffleTickets { get; set; }
    public string? Notes { get; set; }
    public string? Source { get; set; }
    public DateTimeOffset? CreatedAt { get; set; }

    [JsonIgnore] public bool Pending { get; set; }
    [JsonIgnore] public bool Failed { get; set; }
}

public sealed class CatchHistory
{
    public Guid Id { get; set; }
    public Guid CatchId { get; set; }
    public DateTimeOffset ChangedAt { get; set; }
    public string? Action { get; set; }
    public string? ChangedByEmail { get; set; }
    public JsonObject? Changes { get; set; }
}

public sealed class RaffleWinner
{
    public Guid Id { get; set; }
    public Guid TournamentId { get; set; }
    public string WinnerName { get; set; } = "";
    public string PrizeName { get; set; } = "";
    public Guid? ParticipantId { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset? UpdatedAt { get; set; }
}

public sealed class Issue
{
    public Guid Id { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset? UpdatedAt { get; set; }
    public string Title { get; set; } = "";
    public string? Description { get; set; }
    public string Type { get; set; } = "bug";
    public string Priority { get; set; } = "normal";
    public string Status { get; set; } = "open";
    public string? ReporterName { get; set; }
    public string? ReporterEmail { get; set; }
    public string? AdminNotes { get; set; }
    public JsonObject? Context { get; set; }

    public static readonly Dictionary<string, string> Statuses = new() { ["open"] = "Open", ["in_progress"] = "In progress", ["done"] = "Done", ["wont_fix"] = "Won't fix" };
    public static readonly Dictionary<string, string> Types = new() { ["bug"] = "Bug", ["feature"] = "Feature", ["question"] = "Question" };
    public static readonly Dictionary<string, string> Priorities = new() { ["low"] = "Low", ["normal"] = "Normal", ["high"] = "High" };
}

/// <summary>A weigh-in. Id is generated on this laptop (so uploads are idempotent); TicketNo is assigned by the server.</summary>
public sealed class Catch
{
    public Guid Id { get; set; }
    public Guid TournamentId { get; set; }
    public Guid ParticipantId { get; set; }
    public Guid SpeciesId { get; set; }
    public decimal WeightLbs { get; set; }
    public string? Station { get; set; }
    public DateTimeOffset WeighedAt { get; set; }
    public string Source { get; set; } = "station";
    public string Status { get; set; } = "active";
    public int? TicketNo { get; set; }
    public string? VoidReason { get; set; }
    public string? Note { get; set; }
    public DateTimeOffset? CreatedAt { get; set; }
    public DateTimeOffset? UpdatedAt { get; set; }

    [JsonIgnore] public bool Pending { get; set; }
    [JsonIgnore] public bool Failed { get; set; }

    /// <summary>The row sent to Supabase on insert (same columns the web app sends).</summary>
    public object ToInsertRow() => new
    {
        id = Id, tournament_id = TournamentId, participant_id = ParticipantId, species_id = SpeciesId,
        weight_lbs = WeightLbs, station = Station, weighed_at = WeighedAt.UtcDateTime.ToString("o"),
        source = "station", status = "active",
    };
}

public sealed class StaffRole
{
    public string Role { get; set; } = "";
    public string? DisplayName { get; set; }
}

public static class Codes
{
    /// <summary>Same as the web's normCode(): "42" + year 2026 → "2026_00042"; "2026_42" → "2026_00042".</summary>
    public static string? NormalizeParticipantCode(int? year, string? raw)
    {
        var r = (raw ?? "").Trim();
        string? y = year?.ToString();
        if (r.Contains('_'))
        {
            var parts = r.Split('_', 2);
            y = parts[0];
            r = parts.Length > 1 ? parts[1] : "";
        }
        r = new string(r.Where(char.IsAsciiDigit).ToArray());
        if (string.IsNullOrEmpty(y) || r.Length == 0 || r.TrimStart('0').Length == 0) return null;
        y = new string(y.Where(char.IsAsciiDigit).ToArray());
        if (y.Length == 0) return null;
        return $"{y}_{r.PadLeft(5, '0')}";
    }

    /// <summary>Same as the web's ticketCode(): first 8 hex digits of the weigh-in id, upper case.</summary>
    public static string TicketCode(Guid id) => id.ToString("N")[..8].ToUpperInvariant();

    public static string TicketLabel(Catch c) => c.TicketNo is int n ? $"#{n}" : "# pending";

    public static string FormatLbs(decimal lbs) => $"{lbs:0.00} lbs";
}

public static class CentralTime
{
    static readonly TimeZoneInfo Zone = Find();
    static TimeZoneInfo Find()
    {
        foreach (var id in new[] { "America/Chicago", "Central Standard Time" })
            try { return TimeZoneInfo.FindSystemTimeZoneById(id); } catch { }
        return TimeZoneInfo.Local;
    }
    public static DateTime ToCentral(DateTimeOffset t) => TimeZoneInfo.ConvertTime(t, Zone).DateTime;
    public static string Abbrev(DateTimeOffset t) => Zone.IsDaylightSavingTime(t) ? "CDT" : "CST";
    /// <summary>e.g. "Nov 30, 2026 4:46 AM CST"</summary>
    public static string Format(DateTimeOffset t) =>
        ToCentral(t).ToString("MMM d, yyyy h:mm tt", System.Globalization.CultureInfo.InvariantCulture) + " " + Abbrev(t);
    public static string FormatTime(DateTimeOffset t) =>
        ToCentral(t).ToString("h:mm tt", System.Globalization.CultureInfo.InvariantCulture);
    /// <summary>e.g. "Dec 2, 8:42 PM" — short weigh-in time for the compact DK-11209 ticket.</summary>
    public static string FormatShort(DateTimeOffset t) =>
        ToCentral(t).ToString("MMM d, h:mm tt", System.Globalization.CultureInfo.InvariantCulture);
}
