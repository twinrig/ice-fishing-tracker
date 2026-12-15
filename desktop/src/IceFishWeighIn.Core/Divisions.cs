using System.Globalization;
using System.Text.RegularExpressions;

namespace IceFishWeighIn.Core;

public sealed class DivisionRow
{
    public string Name { get; set; } = "";
    public int? Min { get; set; }
    public int? Max { get; set; }
    public bool Suggested { get; set; }
}

/// <summary>Youth divisions and ages — ports of the web app's helpers. These are only for previews and
/// form checks; the database (private.participant_age / division_for_age triggers) decides the stored values.</summary>
public static class Divisions
{
    public static readonly List<DivisionRow> Defaults =
        [new() { Name = "Teenage 13 to 17", Min = 13, Max = 17 }, new() { Name = "Kids 12 & Under", Min = null, Max = 12 }];

    public static bool IsOverallName(string? n) => string.Equals((n ?? "").Trim(), "overall", StringComparison.OrdinalIgnoreCase);

    public static List<DivisionRow> Of(Tournament? t, bool suggest = false)
    {
        var ranges = t?.AgeGroupRanges ?? [];
        var list = (t?.AgeGroups ?? []).Select(n => new DivisionRow
        {
            Name = n, Min = ranges.GetValueOrDefault(n)?.Min, Max = ranges.GetValueOrDefault(n)?.Max,
        }).ToList();
        if (suggest && ranges.Count == 0) SuggestRanges(list);
        return list;
    }

    /// <summary>Guess ranges from names like "13 &amp; Under", "14-18", "65+", "U12", "Adult".</summary>
    public static void SuggestRanges(List<DivisionRow> list)
    {
        foreach (var d in list)
        {
            var n = d.Name.ToLowerInvariant(); Match m;
            if ((m = Regex.Match(n, @"(\d+)\s*(?:-|–|to)\s*(\d+)")).Success) { d.Min = int.Parse(m.Groups[1].Value); d.Max = int.Parse(m.Groups[2].Value); }
            else if ((m = Regex.Match(n, @"(\d+)\s*(?:&|and)?\s*(?:under|younger|below)")).Success || (m = Regex.Match(n, @"(?:under|u)\s*(\d+)")).Success) d.Max = int.Parse(m.Groups[1].Value);
            else if ((m = Regex.Match(n, @"(\d+)\s*(?:\+|&\s*(?:over|up|older)|and\s*(?:over|up|older)|plus)")).Success) d.Min = int.Parse(m.Groups[1].Value);
            else continue;
            d.Suggested = true;
        }
        foreach (var d in list.Where(d => d.Min == null && d.Max == null && Regex.IsMatch(d.Name, "adult", RegexOptions.IgnoreCase)).ToList())
        {
            var below = list.Where(x => x != d && x.Max != null).Select(x => x.Max!.Value).ToList();
            var above = list.Where(x => x != d && x.Min != null && x.Max == null).Select(x => x.Min!.Value).ToList();
            if (below.Count > 0) { d.Min = below.Max() + 1; if (above.Count > 0) d.Max = above.Min() - 1; d.Suggested = true; }
        }
    }

    /// <summary>Validate the setup form's rows (same messages as the web). Returns error or the named rows.</summary>
    public static string? Validate(IEnumerable<DivisionRow> rows, out List<DivisionRow> named)
    {
        named = rows.Where(d => !string.IsNullOrWhiteSpace(d.Name)).Select(d => new DivisionRow { Name = d.Name.Trim(), Min = d.Min, Max = d.Max }).ToList();
        if (named.Any(d => IsOverallName(d.Name))) return "Overall is automatic (everyone is in it) – remove it from the youth divisions.";
        if (named.Select(d => d.Name.ToLowerInvariant()).Distinct().Count() != named.Count) return "Youth division names must be unique.";
        var bad = named.FirstOrDefault(d => d.Min != null && d.Max != null && d.Min > d.Max);
        if (bad != null) return $"{bad.Name}: Min is greater than Max.";
        if (named.Any(d => d.Min is < 0 or > 120 || d.Max is < 0 or > 120)) return "Ages must be 0–120.";
        return null;
    }

    public static List<string> Warnings(IEnumerable<DivisionRow> rows)
    {
        var w = new List<string>();
        var named = rows.Where(d => !string.IsNullOrWhiteSpace(d.Name)).ToList();
        if (named.Any(d => IsOverallName(d.Name))) w.Add("Overall is automatic (everyone is in it) – remove the \"Overall\" row.");
        var youth = named.Where(d => !IsOverallName(d.Name)).ToList();
        foreach (var d in youth.Where(d => d.Min == null && d.Max == null)) w.Add($"{d.Name} has no age range, so nobody is placed there.");
        for (int i = 0; i < youth.Count; i++)
            for (int j = i + 1; j < youth.Count; j++)
            {
                var a = youth[i]; var b = youth[j];
                if ((a.Min != null || a.Max != null) && (b.Min != null || b.Max != null) && (a.Min ?? 0) <= (b.Max ?? 999) && (b.Min ?? 0) <= (a.Max ?? 999))
                    w.Add($"{a.Name} and {b.Name} overlap; the first one listed wins.");
            }
        return w;
    }

    /// <summary>Mirrors private.division_for_age().</summary>
    public static string? ForAge(Tournament? t, int? age)
    {
        if (age == null) return null;
        return Of(t).FirstOrDefault(d => (d.Min != null || d.Max != null) && (d.Min == null || age >= d.Min) && (d.Max == null || age <= d.Max))?.Name;
    }

    public static bool OverallOnlyAge(Tournament? t, int? age)
    {
        if (age == null) return false;
        var ds = Of(t).Where(d => d.Min != null || d.Max != null).ToList();
        return ds.Count > 0 && ds.All(d => d.Max != null) && age > ds.Max(d => d.Max!.Value);
    }

    /// <summary>"ok" | "overall" (adult) | "noage" | "nomatch"</summary>
    public static string State(Participant p, Tournament? t)
    {
        if (!string.IsNullOrEmpty(p.AgeGroup)) return "ok";
        if (p.Age == null) return "noage";
        return OverallOnlyAge(t, p.Age) ? "overall" : "nomatch";
    }
    public static bool NeedsFix(Participant p, Tournament? t) => State(p, t) is "noage" or "nomatch";
    public static string Text(Participant p, Tournament? t) =>
        !string.IsNullOrEmpty(p.AgeGroup) ? $"Overall + {p.AgeGroup}" : State(p, t) == "overall" ? "Overall" : "Overall (age missing)";
    public static string Label(Participant p, Tournament? t) => State(p, t) switch
    {
        "overall" => "Overall",
        "noage" => "⚠ Age missing – needed to place kids in a youth division",
        "nomatch" => $"⚠ No youth division matches age {p.Age}",
        _ => "Overall + " + p.AgeGroup + (t != null && !(t.AgeGroups ?? []).Contains(p.AgeGroup!) ? " (not in this tournament's youth divisions)" : ""),
    };
    public static string HolesText(int? h) => h == 2 ? "Two hole ticket" : h == 1 ? "One hole ticket" : "";

    // ------------------------------------------------------------------ ages / dates
    /// <summary>Ages are as of the event date, else today (local).</summary>
    public static string AsOfDate(Tournament? t) => !string.IsNullOrEmpty(t?.EventDate) ? t!.EventDate! : DateTime.Now.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

    public static int? AgeOn(string? birth, string asOf)
    {
        if (string.IsNullOrEmpty(birth) || string.CompareOrdinal(birth, asOf) > 0) return null;
        var b = birth.Split('-').Select(int.Parse).ToArray(); var a = asOf.Split('-').Select(int.Parse).ToArray();
        return a[0] - b[0] - ((a[1] < b[1] || (a[1] == b[1] && a[2] < b[2])) ? 1 : 0);
    }

    /// <summary>Tournament event date: the same input formats as <see cref="ParseBirthDate"/>, normalized to
    /// YYYY-MM-DD, invalid dates rejected. Unlike a birth date there is no age limit and future dates are fine
    /// (a 2027 event date is not "an age over 120"). A 2-digit year means 2000+YY.</summary>
    public static (string? date, string? error) ParseEventDate(string? raw)
    {
        var s = (raw ?? "").Trim();
        if (s.Length == 0) return (null, null);
        int y, m, d; Match k;
        if ((k = Regex.Match(s, @"^(\d{4})[-/.](\d{1,2})[-/.](\d{1,2})$")).Success)
        { y = int.Parse(k.Groups[1].Value); m = int.Parse(k.Groups[2].Value); d = int.Parse(k.Groups[3].Value); }
        else if ((k = Regex.Match(s, @"^(\d{1,2})[-/.](\d{1,2})[-/.](\d{4}|\d{2})$")).Success)
        {
            m = int.Parse(k.Groups[1].Value); d = int.Parse(k.Groups[2].Value); y = int.Parse(k.Groups[3].Value);
            if (k.Groups[3].Value.Length == 2) y += 2000;
        }
        else return (null, $"\"{s}\" isn't a date format I recognize (use YYYY-MM-DD or M/D/YYYY)");
        if (m < 1 || m > 12 || d < 1 || y < 1 || d > DateTime.DaysInMonth(Math.Clamp(y, 1, 9999), m)) return (null, $"\"{s}\" isn't a real date");
        return ($"{y:D4}-{m:D2}-{d:D2}", null);
    }

    /// <summary>YYYY-MM-DD (or / .), M/D/YYYY, MM/DD/YYYY, M/D/YY (US month-first). Returns (date, error).</summary>
    public static (string? date, string? error) ParseBirthDate(string? raw, string asOf)
    {
        var s = (raw ?? "").Trim();
        if (s.Length == 0) return (null, null);
        int y, m, d; Match k;
        if ((k = Regex.Match(s, @"^(\d{4})[-/.](\d{1,2})[-/.](\d{1,2})$")).Success)
        { y = int.Parse(k.Groups[1].Value); m = int.Parse(k.Groups[2].Value); d = int.Parse(k.Groups[3].Value); }
        else if ((k = Regex.Match(s, @"^(\d{1,2})[-/.](\d{1,2})[-/.](\d{4}|\d{2})$")).Success)
        {
            m = int.Parse(k.Groups[1].Value); d = int.Parse(k.Groups[2].Value); y = int.Parse(k.Groups[3].Value);
            if (k.Groups[3].Value.Length == 2)
            {
                y += 2000;
                if (string.CompareOrdinal($"{y:D4}-{m:D2}-{d:D2}", asOf) > 0) y -= 100;
            }
        }
        else return (null, $"\"{s}\" isn't a date format I recognize (use YYYY-MM-DD or M/D/YYYY)");
        if (m < 1 || m > 12 || d < 1 || y < 1 || d > DateTime.DaysInMonth(Math.Clamp(y, 1, 9999), m)) return (null, $"\"{s}\" isn't a real date");
        var date = $"{y:D4}-{m:D2}-{d:D2}";
        if (string.CompareOrdinal(date, asOf) > 0) return (null, $"birth date {s} is after the tournament date");
        if (AgeOn(date, asOf) > 120) return (null, $"birth date {s} gives an age over 120");
        return (date, null);
    }

    public static int? ReadAge(string? v)
    {
        v = (v ?? "").Trim();
        return Regex.IsMatch(v, @"^\d{1,3}$") && int.Parse(v) <= 120 ? int.Parse(v) : null;
    }

    public static bool ValidEmail(string? v) => Regex.IsMatch((v ?? "").Trim(), @"^[^\s@,;]+@[^\s@,;]+\.[^\s@,;]{2,}$");
    public static bool ValidPhone(string? v) { var n = (v ?? "").Count(char.IsAsciiDigit); return n >= 7 && n <= 15; }

    public static int? ParseHoles(string? v)
    {
        var t = (v ?? "").Trim().ToLowerInvariant();
        if (t.Length == 0) return null;
        if (Regex.IsMatch(t, @"^(1|one|single|1[\s-]*holes?|one[\s-]*holes?)( ticket)?$")) return 1;
        if (Regex.IsMatch(t, @"^(2|two|double|2[\s-]*holes?|two[\s-]*holes?)( ticket)?$")) return 2;
        return null;
    }
}
