using System.Security.Cryptography;
using System.Text;

namespace IceFishWeighIn.Core;

public static class Csv
{
    /// <summary>Same parser as the web (quotes, "" escapes, CR/LF, blank rows dropped, cells trimmed).</summary>
    public static List<List<string>> Parse(string text)
    {
        var rows = new List<List<string>>(); var row = new List<string>(); var cur = new StringBuilder(); bool q = false;
        for (int i = 0; i < text.Length; i++)
        {
            char c = text[i];
            if (q)
            {
                if (c == '"' && i + 1 < text.Length && text[i + 1] == '"') { cur.Append('"'); i++; }
                else if (c == '"') q = false;
                else cur.Append(c);
            }
            else if (c == '"') q = true;
            else if (c == ',') { row.Add(cur.ToString().Trim()); cur.Clear(); }
            else if (c == '\n' || c == '\r')
            {
                if (c == '\r' && i + 1 < text.Length && text[i + 1] == '\n') i++;
                row.Add(cur.ToString().Trim()); cur.Clear();
                if (row.Any(x => x != "")) rows.Add(row);
                row = [];
            }
            else cur.Append(c);
        }
        row.Add(cur.ToString().Trim()); if (row.Any(x => x != "")) rows.Add(row);
        return rows;
    }

    public static string Write(IEnumerable<IEnumerable<object?>> rows) =>
        string.Join("\r\n", rows.Select(r => string.Join(",", r.Select(v =>
        {
            var s = v switch { null => "", bool b => b ? "true" : "false", IFormattable f => f.ToString(null, System.Globalization.CultureInfo.InvariantCulture), _ => v.ToString() ?? "" };
            return s.IndexOfAny(['"', ',', '\n', '\r']) >= 0 ? "\"" + s.Replace("\"", "\"\"") + "\"" : s;
        }))));

    /// <summary>Port of the web's hashUuid(): SHA-256 → UUID with version 5 / RFC variant bits, so a CSV
    /// imported on the website and here produces the same participant ids (re-imports never duplicate).</summary>
    public static Guid HashUuid(string text)
    {
        var d = SHA256.HashData(Encoding.UTF8.GetBytes(text))[..16];
        d[6] = (byte)((d[6] & 0x0f) | 0x50); d[8] = (byte)((d[8] & 0x3f) | 0x80);
        var h = Convert.ToHexString(d).ToLowerInvariant();
        return Guid.Parse($"{h[..8]}-{h[8..12]}-{h[12..16]}-{h[16..20]}-{h[20..]}");
    }

    public static string Slug(string? s)
    {
        var r = System.Text.RegularExpressions.Regex.Replace((s ?? "tournament").ToLowerInvariant(), "[^a-z0-9]+", "-").Trim('-');
        return r;
    }
}

public sealed class ImportItem
{
    public int Line { get; set; }
    public string Name { get; set; } = "";
    public string Status { get; set; } = "new"; // new | skip | already
    public List<string> Warnings { get; } = [];
    public Guid Id { get; set; }
    public string? Email { get; set; }
    public string? Phone { get; set; }
    public string AgeRaw { get; set; } = "";
    public string BirthRaw { get; set; } = "";
    public string? Birth { get; set; }
    public int? Age { get; set; }
    public string HolesRaw { get; set; } = "";
    public int? Holes { get; set; }
    public string? Division { get; set; }
    public bool OverallOnly { get; set; }
    public string? IgnoredId { get; set; }
    /// <summary>First or last name starts with "Test": flagged and skipped by default.</summary>
    public bool Test { get; set; }
}

public sealed class ImportPlan
{
    static readonly string[] FirstHeaders = ["firstname", "first", "givenname", "fname"];
    static readonly string[] LastHeaders = ["lastname", "last", "surname", "familyname", "lname"];
    public static string NormalizeHeader(string? x) => new((x ?? "").ToLowerInvariant().Where(c => c is >= 'a' and <= 'z').ToArray());

    public List<ImportItem> Items { get; } = [];
    public string AsOf { get; set; } = "";
    public string? IdHeader { get; set; }
    public int IdsIgnored { get; set; }
    public string? DivHeader { get; set; }
    public bool NoEmailCol { get; set; }
    public bool NoPhoneCol { get; set; }
    public IEnumerable<ImportItem> NewRows => Items.Where(i => i.Status == "new");

    /// <summary>Port of the web's buildImportPlan() (no network).</summary>
    public static ImportPlan Build(string text, Tournament t, IEnumerable<Guid> existing, out string? error)
    {
        error = null;
        var plan = new ImportPlan();
        var rows = Csv.Parse(text);
        if (rows.Count < 2) { error = "CSV appears empty or missing header."; return plan; }
        // Same header matching as the web's buildImportPlan(): lower-case, letters only. Registration-system exports
        // prefix headers ("Ticket: First Name", "Order: Phone Number"); a leading "ticket"/"order" is dropped only when
        // the plain header doesn't match, so formats that work today keep working. Empty header columns are ignored.
        var h = rows[0].Select(NormalizeHeader).ToList();
        static string Bare(string x) => System.Text.RegularExpressions.Regex.Replace(x, "^(ticket|order)(?=[a-z])", "");
        int Find(Func<string, bool> pred)
        {
            int i = h.FindIndex(x => x.Length > 0 && pred(x));
            if (i == -1) i = h.FindIndex(x => x.Length > 0 && Bare(x) != x && pred(Bare(x)));
            return i;
        }
        int Any(params string[] names) => Find(names.Contains);
        int bi = Any("birthdate", "dob", "dateofbirth", "birthday", "bday", "born");
        int fi = Any("firstname", "first", "givenname", "fname"), li = Any("lastname", "last", "surname", "familyname", "lname");
        // A full-name column contains "name" but isn't a first/last-name column.
        bool IsPart(string x) => x.Length > 0 && (FirstHeaders.Contains(x) || LastHeaders.Contains(x)
            || (Bare(x) != x && (FirstHeaders.Contains(Bare(x)) || LastHeaders.Contains(Bare(x)))));
        bool NamePred(string x) => x.Contains("name") && !IsPart(x);
        int ni = h.FindIndex(x => x.Length > 0 && NamePred(x)); if (ni == bi && ni >= 0) ni = h.FindIndex(ni + 1, x => x.Length > 0 && NamePred(x));
        if (ni == -1)
        {
            ni = h.FindIndex(x => x.Length > 0 && Bare(x) != x && NamePred(Bare(x)));
            if (ni == bi && ni >= 0) ni = h.FindIndex(ni + 1, x => x.Length > 0 && Bare(x) != x && NamePred(Bare(x)));
        }
        bool splitName = ni == -1 && (fi >= 0 || li >= 0);
        int yi = Any("age", "ageyears", "years");
        int ai = Find(x => x.Contains("division") || x.Contains("group"));
        int ei = Any("email", "emailaddress", "mail"), pi = Any("phone", "phonenumber", "cell", "cellphone", "mobile");
        int hi = Find(x => System.Text.RegularExpressions.Regex.IsMatch(x, "^(holetickets?|holes|numberofholes|holecount|tickettype|ticket|tickets|items?|itemname|ticketname|product|products)$"));
        int ci = Any("id", "code", "participantid", "participantcode", "number");
        if (ni == -1 && !splitName) { error = "CSV must have a \"name\" column (or \"first name\" / \"last name\" columns)."; return plan; }
        plan.AsOf = Divisions.AsOfDate(t);
        var seen = new HashSet<Guid>(existing);
        string Cell(List<string> r, int i) => i >= 0 && i < r.Count ? r[i].Trim() : "";
        foreach (var (r, n) in rows.Skip(1).Select((r, n) => (r, n)))
        {
            var first = splitName && fi >= 0 ? Cell(r, fi) : "";
            var last = splitName && li >= 0 ? Cell(r, li) : "";
            var item = new ImportItem { Line = n + 2, Name = splitName ? string.Join(" ", new[] { first, last }.Where(x => x.Length > 0)) : Cell(r, ni) };
            plan.Items.Add(item);
            if (item.Name.Length == 0) { item.Status = "skip"; item.Warnings.Add("no name – skipped"); continue; }
            // Test entries (e.g. "Test 1A"): first or last name starts with "Test". Skipped by default.
            var parts = splitName ? [first, last] : item.Name.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
            if (parts.Any(x => x.StartsWith("test", StringComparison.OrdinalIgnoreCase)))
            {
                item.Test = true; item.Status = "skip"; item.Warnings.Add("looks like a test entry – skipped"); continue;
            }
            if (Cell(r, ci).Length > 0) item.IgnoredId = Cell(r, ci);
            item.Email = Cell(r, ei) is { Length: > 0 } e ? e : null;
            item.Phone = Cell(r, pi) is { Length: > 0 } p ? p : null;
            item.Id = Csv.HashUuid(string.Join("|", t.Id.ToString(), item.Name.ToLowerInvariant(), (item.Email ?? "").ToLowerInvariant(), item.Phone ?? "", ""));
            if (seen.Contains(item.Id)) { item.Status = "already"; item.Warnings.Add("already imported – skipped"); continue; }
            seen.Add(item.Id);
            item.AgeRaw = Cell(r, yi); item.BirthRaw = Cell(r, bi);
            int? fileAge = System.Text.RegularExpressions.Regex.IsMatch(item.AgeRaw, @"^\d{1,3}$") && int.Parse(item.AgeRaw) <= 120 ? int.Parse(item.AgeRaw) : null;
            if (item.AgeRaw.Length > 0 && fileAge == null) item.Warnings.Add($"age \"{item.AgeRaw}\" isn't a whole number 0–120 – ignored");
            var (date, berr) = Divisions.ParseBirthDate(item.BirthRaw, plan.AsOf);
            if (berr != null) item.Warnings.Add(berr + (fileAge != null ? " – using the age column" : " – age left blank"));
            item.Birth = date;
            var birthAge = item.Birth != null ? Divisions.AgeOn(item.Birth, plan.AsOf) : null;
            if (birthAge != null && fileAge != null && birthAge != fileAge)
            {
                item.Warnings.Add($"age column says {fileAge}, birth date gives {birthAge} on {plan.AsOf} – using the age column (birth date not saved)");
                item.Birth = null;
            }
            item.Age = fileAge ?? birthAge;
            if (item.Email == null) item.Warnings.Add("email missing");
            else if (!Divisions.ValidEmail(item.Email)) item.Warnings.Add($"email \"{item.Email}\" doesn't look right");
            if (item.Phone == null) item.Warnings.Add("phone missing");
            else if (!Divisions.ValidPhone(item.Phone)) item.Warnings.Add($"phone \"{item.Phone}\" doesn't look right");
            item.HolesRaw = Cell(r, hi); item.Holes = Divisions.ParseHoles(item.HolesRaw);
            if (item.HolesRaw.Length > 0 && item.Holes == null) item.Warnings.Add($"hole tickets \"{item.HolesRaw}\" isn't 1 or 2 – left blank");
            item.Division = Divisions.ForAge(t, item.Age);
            if (item.Age == null && item.BirthRaw.Length == 0 && item.AgeRaw.Length == 0) item.Warnings.Add("no age or birth date (Overall only until an age is added)");
            item.OverallOnly = item.Division == null && Divisions.OverallOnlyAge(t, item.Age);
            if (item.Division == null && !item.OverallOnly && item.Age != null) item.Warnings.Add($"no youth division matches age {item.Age}");
        }
        plan.IdHeader = ci >= 0 ? rows[0][ci] : null;
        plan.IdsIgnored = plan.Items.Count(i => i.IgnoredId != null);
        plan.DivHeader = ai >= 0 && ai != ni ? rows[0][ai] : null;
        plan.NoEmailCol = ei < 0; plan.NoPhoneCol = pi < 0;
        return plan;
    }
}
