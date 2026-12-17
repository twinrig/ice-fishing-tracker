using System.Text.Json;
using System.Text.Json.Nodes;

namespace IceFishWeighIn.Core;

public sealed class TournamentForm
{
    public string Name { get; set; } = "";
    public string YearText { get; set; } = "";
    public string? EventDate { get; set; }
    public string Status { get; set; } = "setup";
    public bool PublicVisible { get; set; } = true;
    public string SpeciesText { get; set; } = "";
    public List<DivisionRow> Divisions { get; set; } = [];
    /// <summary>Prizes by age group; null = don't change / don't send (e.g. database without the column).</summary>
    public Dictionary<string, PrizeSet>? Prizes { get; set; }
}

/// <summary>Admin setup (needs Admin mode; RLS enforces it): tournament settings, species, youth divisions,
/// big-screen settings, CSV import / exports, delete tournament (delete_tournament RPC).</summary>
public sealed partial class WeighInService
{
    void RequireAdmin() { if (!AdminMode) throw new ApiException(403, "admin", "Admin only – switch to Admin mode (PIN)."); }

    public static List<string> ParseSpecies(string text) =>
        text.Split(',').Select(s => s.Trim()).Where(s => s.Length > 0).Distinct().ToList();

    /// <summary>Creates (tid == null) or updates a tournament and syncs its species list. Returns (tournament id, message).</summary>
    public async Task<(Guid tid, string message, bool ok)> SaveTournamentAsync(Guid? tid, TournamentForm f)
    {
        RequireAdmin();
        if (!int.TryParse(f.YearText.Trim(), out var year) || year < 2020 || year > 2100) return (tid ?? Guid.Empty, "Year is required (2020–2100)", false);
        var err = Divisions.Validate(f.Divisions, out var divs);
        if (err != null) return (tid ?? Guid.Empty, err, false);
        var row = new JsonObject
        {
            ["name"] = string.IsNullOrWhiteSpace(f.Name) ? "Untitled" : f.Name.Trim(),
            ["year"] = year,
            ["event_date"] = string.IsNullOrWhiteSpace(f.EventDate) ? null : f.EventDate,
            ["status"] = f.Status,
            ["public_visible"] = f.PublicVisible,
            ["age_groups"] = new JsonArray(divs.Select(d => (JsonNode?)JsonValue.Create(d.Name)).ToArray()),
            ["age_group_ranges"] = new JsonObject(divs.Select(d => KeyValuePair.Create(d.Name, (JsonNode?)new JsonObject { ["min"] = d.Min, ["max"] = d.Max }))),
        };
        // A new tournament with no prizes leaves the column at its default, so creating still works before the migration.
        if (f.Prizes != null && (tid != null || f.Prizes.Values.Any(p => Prizes.Norm(p).Count > 0)))
        {
            var groups = Prizes.Groups(divs.Select(d => d.Name));
            var po = new JsonObject();
            foreach (var g in groups)
                if (f.Prizes.TryGetValue(g, out var ps) && Prizes.Norm(ps) is { Count: > 0 } n)
                    po[g] = new JsonObject { ["count"] = n.Count, ["prizes"] = new JsonArray(n.Prizes!.Select(x => (JsonNode?)JsonValue.Create(x.Trim().Length == 0 ? Prizes.Default : x.Trim())).ToArray()) };
            row["age_group_prizes"] = po;
        }
        var speciesNames = ParseSpecies(f.SpeciesText);
        Guid id;
        if (tid is not Guid existingId)
        {
            var created = await Api.PostAsync<Tournament>("tournaments?select=*", row);
            id = created.Single().Id;
        }
        else
        {
            var updated = await Api.PatchAsync<Tournament>($"tournaments?id=eq.{existingId}&select=*", row);
            if (updated.Count == 0) return (existingId, "Not saved – Admin mode may have locked. Enter the PIN again.", false);
            id = existingId;
        }
        var existing = await Api.GetAsync<Species>($"species?select=id,name,sort_order&tournament_id=eq.{id}");
        var problems = new List<string>();
        foreach (var s in existing.Where(s => !speciesNames.Contains(s.Name)))
        {
            try { await Api.DeleteAsync($"species?id=eq.{s.Id}"); }
            catch (ApiException) { problems.Add($"{s.Name} has weigh-ins and was kept"); }
        }
        for (int i = 0; i < speciesNames.Count; i++)
        {
            var name = speciesNames[i];
            var ex = existing.FirstOrDefault(s => s.Name == name);
            try
            {
                if (ex != null) { if (ex.SortOrder != i) await Api.PatchAsync<JsonObject>($"species?id=eq.{ex.Id}", new { sort_order = i }); }
                else await Api.PostAsync<JsonObject>("species", new { tournament_id = id, name, sort_order = i }, "return=minimal");
            }
            catch (ApiException e) { problems.Add(e.Message); }
        }
        await ReloadTournamentListAsync();
        await SelectTournamentAsync(id);
        return (id, "Tournament saved!" + (problems.Count > 0 ? " Note: " + string.Join("; ", problems) : ""), problems.Count == 0);
    }

    public async Task<string?> SaveScreenSettingsAsync(string speedText, string pauseText, string? url)
    {
        RequireAdmin();
        if (Data.Tournament is not { } t) return "Save the tournament first.";
        if (!int.TryParse(speedText.Trim(), out var speed) || speed < 5 || speed > 400) return "Scroll speed must be 5–400 pixels per second.";
        if (!int.TryParse(pauseText.Trim(), out var pause) || pause < 0 || pause > 120) return "Pause must be 0–120 seconds.";
        url = string.IsNullOrWhiteSpace(url) ? null : url.Trim();
        if (url != null && !System.Text.RegularExpressions.Regex.IsMatch(url, "^(https://|assets/)", System.Text.RegularExpressions.RegexOptions.IgnoreCase))
            return "Header image URL must start with https:// or assets/";
        var rows = await Api.PatchAsync<Tournament>($"tournaments?id=eq.{t.Id}&select=*", new { screen_scroll_speed = speed, screen_pause_seconds = pause, header_image_url = url });
        if (rows.Count == 0) return "Not saved – Admin mode may have locked. Enter the PIN again.";
        Data.Tournament = rows[0]; Store.SaveCache(t.Id, Data); Notify();
        return null;
    }

    /// <summary>delete_tournament RPC (typed-name confirmation, one transaction). Returns a summary.</summary>
    public async Task<string> DeleteTournamentAsync(string typedName)
    {
        RequireAdmin();
        if (Data.Tournament is not { } t) throw new InvalidOperationException("No tournament selected.");
        var r = await Api.RpcAsync("delete_tournament", new { p_tournament_id = t.Id, p_confirm_name = typedName.Trim() });
        ForgetTournament(t.Id);
        TournamentId = null;
        await ReloadTournamentListAsync();
        await SelectTournamentAsync(PickTournament());
        return $"Deleted \"{r?["name"]}\" ({r?["participants"]} participants, {r?["catches"]} weigh-ins).";
    }

    public string PublicLeaderboardUrl => $"https://twinrig.github.io/ice-fishing-tracker/?t={TournamentId}&view=leaderboard";
    public string BigScreenUrl => $"https://twinrig.github.io/ice-fishing-tracker/?t={TournamentId}&screen=1";

    // ------------------------------------------------------------------ import
    public ImportPlan BuildImport(string csvText, out string? error)
    {
        if (Data.Tournament is not { } t) { error = "Save the tournament first."; return new ImportPlan(); }
        return ImportPlan.Build(csvText, t, Data.Participants.Select(p => p.Id), out error);
    }

    /// <summary>Upserts the plan's new rows in batches of 200 (ignore duplicates); numbers are assigned by the server.</summary>
    public async Task<string> ImportAsync(ImportPlan plan, string source)
    {
        if (TournamentId is not Guid tid) return "Select a tournament first.";
        var rows = plan.NewRows.Select(p => new JsonObject
        {
            ["id"] = p.Id.ToString(), ["tournament_id"] = tid.ToString(), ["display_name"] = p.Name, ["age"] = p.Age, ["birth_date"] = p.Birth,
            ["age_group"] = p.Division, ["age_group_override"] = false, ["hole_tickets"] = p.Holes, ["email"] = p.Email, ["phone"] = p.Phone,
            ["participant_code"] = null, ["source"] = source,
        }).ToList();
        if (rows.Count == 0) return "Nothing new to import (already imported?).";
        for (int i = 0; i < rows.Count; i += 200)
        {
            try { await Api.InsertIgnoreDuplicatesAsync("participants", new JsonArray(rows.Skip(i).Take(200).Select(r => (JsonNode)r).ToArray())); }
            catch (ApiException e) { return $"Stopped after {i} rows: {e.Message}"; }
        }
        await RefreshAsync();
        var missing = Data.Participants.Count(p => Divisions.NeedsFix(p, Data.Tournament));
        var noContact = rows.Count(r => r["email"] == null || r["phone"] == null);
        return $"Imported {rows.Count} participants."
            + (missing > 0 ? $" {missing} participant(s) have no age – they're flagged on the Participants tab." : "")
            + (noContact > 0 ? $" {noContact} imported without an email or phone – add them on the Participants tab." : "");
    }

    // ------------------------------------------------------------------ exports (same columns as the web)
    public string ExportFileName(string kind) => $"{Csv.Slug(Data.Tournament?.Name)}-{kind}.csv";

    public string ExportParticipantsCsv() => Csv.Write(
        new[] { new object?[] { "id", "name", "age", "birth_date", "youth_division", "hole_tickets", "email", "phone", "source", "created_at" } }
        .Concat(Data.Participants.OrderBy(p => p.ParticipantCode ?? "", StringComparer.Ordinal).Select(p => new object?[]
            { p.ParticipantCode, p.DisplayName, p.Age, p.BirthDate, p.AgeGroup, p.HoleTickets, p.Email, p.Phone, p.Source, Iso(p.CreatedAt) })));

    public string ExportCatchesCsv() => Csv.Write(
        new[] { new object?[] { "ticket_no", "ticket_code", "ticket_id", "id", "name", "youth_division", "species", "lbs", "station", "weighed_at", "status", "void_reason", "note", "last_changed_at" } }
        .Concat(Data.Catches.OrderBy(c => c.WeighedAt).Select(c =>
        {
            var p = ParticipantById(c.ParticipantId);
            return new object?[] { c.TicketNo, Codes.TicketCode(c.Id), c.Id, p?.ParticipantCode, p?.DisplayName, p?.AgeGroup, SpeciesById(c.SpeciesId)?.Name,
                c.WeightLbs.ToString("0.00", System.Globalization.CultureInfo.InvariantCulture), c.Station, Iso(c.WeighedAt), c.Status, c.VoidReason, c.Note, Iso(c.UpdatedAt) };
        })));

    static string? Iso(DateTimeOffset? t) => t?.UtcDateTime.ToString("yyyy-MM-dd'T'HH:mm:ss.fff'Z'");

    /// <summary>Leaderboard CSV. Like the web's staff view, it ranks from this station's copy of the data with the
    /// same rules as the database's leaderboard (port of computeBoards/bestFishRows), so it works offline and for
    /// tournaments that aren't public.</summary>
    public string ExportLeaderboardCsv()
    {
        if (Data.Tournament is null) throw new InvalidOperationException("No tournament selected.");
        var data = LocalBoards();
        var rows = new List<object?[]> { new object?[] { "board", "section", "rank", "name", "species", "lbs", "weighed_at", "prize" } };
        foreach (var b in data["boards"]!.AsArray())
        {
            var sections = b!["groups"] is JsonArray g ? g.Select(x => (x!["name"]?.ToString() ?? "", x["rows"]!.AsArray())) : [("", b["rows"]!.AsArray())];
            foreach (var (name, rs) in sections)
            {
                var pz = b["key"]?.ToString() == "youth" ? Prizes.For(Data.Tournament?.AgeGroupPrizes, name) : null;
                foreach (var r in rs)
                    rows.Add([b["title"]?.ToString(), name, r!["rank"]?.ToString(), r["name"]?.ToString(), r["species"]?.ToString(),
                        decimal.Parse(r["lbs"]!.ToString(), System.Globalization.CultureInfo.InvariantCulture).ToString("0.00", System.Globalization.CultureInfo.InvariantCulture),
                        r["weighed_at"]?.ToString() ?? "", Prizes.At(pz, int.Parse(r["rank"]!.ToString()))]);
            }
        }
        return Csv.Write(rows);
    }

    /// <summary>Port of the web's computeBoards()/bestFishRows().</summary>
    JsonObject LocalBoards()
    {
        var active = Data.Catches.Where(c => c.Status == "active").ToList();
        JsonArray Best(Guid? speciesId, string? group, bool adultOnly = false)
        {
            var best = new Dictionary<Guid, Catch>();
            foreach (var c in active)
            {
                if (speciesId != null && c.SpeciesId != speciesId) continue;
                if (!best.TryGetValue(c.ParticipantId, out var b) || c.WeightLbs > b.WeightLbs
                    || (c.WeightLbs == b.WeightLbs && (c.WeighedAt < b.WeighedAt || (c.WeighedAt == b.WeighedAt && (c.TicketNo ?? int.MaxValue) < (b.TicketNo ?? int.MaxValue)))))
                    best[c.ParticipantId] = c;
            }
            var list = best.Values.Select(c => (c, p: ParticipantById(c.ParticipantId))).Where(x => x.p != null && (group == null || x.p.AgeGroup == group)
                    && (!adultOnly || Divisions.State(x.p, Data.Tournament) == "overall"))
                .OrderByDescending(x => Math.Round(x.c.WeightLbs, 2)).ThenBy(x => x.c.WeighedAt).ThenBy(x => x.c.TicketNo ?? int.MaxValue).ThenBy(x => x.p!.DisplayName, StringComparer.Ordinal)
                .Select((x, i) => (JsonNode)new JsonObject { ["rank"] = i + 1, ["name"] = x.p!.DisplayName, ["species"] = SpeciesById(x.c.SpeciesId)?.Name ?? "",
                    ["lbs"] = Math.Round(x.c.WeightLbs, 2), ["weighed_at"] = Iso(x.c.WeighedAt) });
            return new JsonArray(list.ToArray());
        }
        return new JsonObject
        {
            ["boards"] = new JsonArray(
                new JsonObject { ["key"] = "overall", ["title"] = "Overall", ["rows"] = Best(null, null) },
                new JsonObject { ["key"] = "youth", ["title"] = "Youth Divisions", ["rows"] = new JsonArray(),
                    ["groups"] = new JsonArray(
                        ((Data.Tournament?.AgeGroups ?? []).Any(g => g.Equals(Prizes.Adult, StringComparison.OrdinalIgnoreCase)) ? [] : new List<JsonNode?> { new JsonObject { ["name"] = Prizes.Adult, ["rows"] = Best(null, null, true) } })
                        .Concat((Data.Tournament?.AgeGroups ?? []).Select(g => (JsonNode?)new JsonObject { ["name"] = g, ["rows"] = Best(null, g) })).ToArray()) },
                new JsonObject { ["key"] = "species", ["title"] = "Species", ["rows"] = new JsonArray(),
                    ["groups"] = new JsonArray(Data.Species.Select(s => (JsonNode)new JsonObject { ["name"] = s.Name, ["rows"] = Best(s.Id, null) }).ToArray()) }),
        };
    }

    // ------------------------------------------------------------------ issues
    public JsonObject IssueContext(string view) => new()
    {
        ["view"] = view, ["mode"] = Mode, ["tournament_id"] = TournamentId?.ToString(), ["tournament_name"] = Data.Tournament?.Name,
        ["url"] = "windows-app", ["app_version"] = "weighin-app " + UpdateChecker.Current.ToString(3),
        ["user_agent"] = $"IceFishWeighIn/{UpdateChecker.Current.ToString(3)} ({System.Runtime.InteropServices.RuntimeInformation.OSDescription})",
        ["screen"] = null, ["online"] = Online, ["waiting_to_sync"] = Queue.Count, ["failed_to_sync"] = Failed.Count,
        ["local_time"] = DateTimeOffset.Now.ToString("ddd MMM dd yyyy HH:mm:ss zzz", System.Globalization.CultureInfo.InvariantCulture),
    };

    public async Task SubmitIssueAsync(string title, string description, string type, string priority, string? name, JsonObject context)
    {
        if (title.Trim().Length < 3) throw new ApiException(400, "title", "Please enter a short title (at least 3 characters).");
        var s = Api.Session ?? throw new ApiException(401, "no_session", "Sign in first.");
        await Api.PostAsync<JsonObject>("issues", new JsonObject
        {
            ["title"] = title.Trim(), ["description"] = description.Trim(), ["type"] = type, ["priority"] = priority,
            ["reporter_name"] = string.IsNullOrWhiteSpace(name) ? null : name.Trim(), ["reporter_email"] = s.Email,
            ["reported_by"] = s.UserId.ToString(), ["context"] = context,
        }, "return=minimal");
        if (!string.IsNullOrWhiteSpace(name)) { Settings.ReporterName = name.Trim(); PersistSettings(); }
    }

    public Task<List<Issue>> MyIssuesAsync() =>
        Api.GetAsync<Issue>($"issues?select=id,created_at,title,type,status,admin_notes&reported_by=eq.{Api.Session?.UserId}&order=created_at.desc&limit=20");

    public List<Issue>? Issues { get; private set; }
    public int OpenIssueCount => AdminMode ? (Issues ?? []).Count(i => i.Status == "open") : 0;

    public async Task LoadIssuesAsync()
    {
        if (!AdminMode) { Issues = null; return; }
        Issues = await Api.GetAsync<Issue>("issues?select=*&order=created_at.desc&limit=1000");
        Notify();
    }

    public async Task<string?> SaveIssueAsync(Guid id, string status, string priority, string? notes)
    {
        RequireAdmin();
        var rows = await Api.PatchAsync<Issue>($"issues?id=eq.{id}&select=*", new { status, priority, admin_notes = string.IsNullOrWhiteSpace(notes) ? null : notes.Trim() });
        if (rows.Count == 0) return "Not saved – Admin mode may have locked. Enter the PIN again.";
        var i = Issues?.FindIndex(x => x.Id == id) ?? -1;
        if (i >= 0) Issues![i] = rows[0];
        Notify();
        return null;
    }
}
