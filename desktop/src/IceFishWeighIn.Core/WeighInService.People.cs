using System.Text.Json.Nodes;

namespace IceFishWeighIn.Core;

public sealed class ParticipantForm
{
    public string Name { get; set; } = "";
    public string AgeText { get; set; } = "";
    /// <summary>"YYYY-MM-DD" or null/empty.</summary>
    public string? BirthDate { get; set; }
    public string Email { get; set; } = "";
    public string Phone { get; set; } = "";
    public int? Holes { get; set; }
    public string Notes { get; set; } = "";
}

/// <summary>Participants (Normal mode): walk-ups, edits, badge numbers reserved for offline use, and
/// weigh-ticket search / edit / void / restore (absolute-value updates through the same queue as the web).</summary>
public sealed partial class WeighInService
{
    // ------------------------------------------------------------------ badge number pool
    public int CodePoolCount => TournamentId is Guid t ? Store.LoadCodePool(t).Count : 0;

    /// <summary>Keeps ≥10 numbers reserved on this laptop (reserve_participant_codes), so offline walk-ups get a badge.</summary>
    public async Task EnsureCodePoolAsync()
    {
        if (TournamentId is not Guid tid || !CanWork || !Online || Api.Session == null) return;
        var used = Data.Participants.Select(p => p.ParticipantCode).ToHashSet();
        var pool = Store.LoadCodePool(tid).Where(c => !used.Contains(c)).ToList();
        if (pool.Count < 10)
        {
            try
            {
                var r = await Api.RpcAsync("reserve_participant_codes", new { p_tournament_id = tid, p_count = 25 });
                if (r is JsonArray a) pool.AddRange(a.Select(x => x!.GetValue<string>()));
            }
            catch (Exception) { }
        }
        Store.SaveCodePool(tid, pool);
        Notify();
    }

    string? TakeCode()
    {
        if (TournamentId is not Guid tid) return null;
        var pool = Store.LoadCodePool(tid);
        var used = Data.Participants.Select(p => p.ParticipantCode).ToHashSet();
        string? code = null;
        while (pool.Count > 0 && code == null) { var c = pool[0]; pool.RemoveAt(0); if (!used.Contains(c)) code = c; }
        Store.SaveCodePool(tid, pool);
        return code;
    }

    // ------------------------------------------------------------------ walk-up / edit
    public sealed record SaveResult(string? Error, Participant? Participant, bool Created);

    /// <summary>Same checks as the web's walk-up form. The server re-derives age (from birth date) and division.</summary>
    public SaveResult SaveParticipant(Guid? editingId, ParticipantForm f)
    {
        if (TournamentId is not Guid tid || Data.Tournament is not { } t) return new("Select a tournament first", null, false);
        var name = f.Name.Trim();
        if (name.Length == 0) return new("Enter the full name.", null, false);
        var asOf = Divisions.AsOfDate(t);
        var birth = string.IsNullOrWhiteSpace(f.BirthDate) ? null : f.BirthDate.Trim();
        if (birth != null && (string.CompareOrdinal(birth, asOf) > 0 || Divisions.AgeOn(birth, asOf) > 120))
            return new("That birth date is after the tournament date or more than 120 years ago.", null, false);
        var yearsRaw = f.AgeText.Trim();
        var age = birth != null ? Divisions.AgeOn(birth, asOf) : Divisions.ReadAge(yearsRaw);
        if (birth == null && yearsRaw.Length == 0) return new("Enter the age (or birth date).", null, false);
        if (birth == null && age == null) return new("Age must be a whole number from 0 to 120.", null, false);
        var email = f.Email.Trim(); var phone = f.Phone.Trim();
        if (email.Length == 0) return new("Email is required.", null, false);
        if (!Divisions.ValidEmail(email)) return new("That email doesn't look right (e.g. name@example.com).", null, false);
        if (phone.Length == 0) return new("Phone number is required.", null, false);
        if (!Divisions.ValidPhone(phone)) return new("Enter a phone number with at least 7 digits.", null, false);
        if (f.Holes is not (1 or 2)) return new("Choose a one hole or two hole ticket.", null, false);

        var notes = string.IsNullOrWhiteSpace(f.Notes) ? null : f.Notes.Trim();
        var fields = new JsonObject
        {
            ["display_name"] = name, ["age"] = age, ["birth_date"] = birth, ["age_group"] = Divisions.ForAge(t, age),
            ["age_group_override"] = false, ["email"] = email, ["phone"] = phone, ["hole_tickets"] = f.Holes,
            ["notes"] = notes,
        };
        if (editingId is Guid id)
        {
            Enqueue(new PendingOp { Kind = "update", Table = "participants", Id = id, Patch = fields, TournamentId = tid });
            return new(null, ParticipantById(id), false);
        }
        var row = new JsonObject
        {
            ["id"] = Guid.NewGuid().ToString(), ["tournament_id"] = tid.ToString(), ["participant_code"] = TakeCode(),
        };
        foreach (var kv in fields) row[kv.Key] = kv.Value?.DeepClone();
        row["source"] = "walkup";
        row["created_at"] = DateTimeOffset.UtcNow.ToString("o");
        Enqueue(new PendingOp { Kind = "insert", Table = "participants", Row = row, TournamentId = tid });
        _ = EnsureCodePoolAsync();
        return new(null, ParticipantById(Guid.Parse(row["id"]!.GetValue<string>())), true);
    }

    /// <summary>Participants list filter: name / number text, or "!" for anglers who need an age.</summary>
    public List<Participant> FilterParticipants(string filter)
    {
        var f = (filter ?? "").Trim().ToLowerInvariant();
        return Data.Participants
            .Where(p => f == "!" ? Divisions.NeedsFix(p, Data.Tournament)
                : f.Length == 0 || p.DisplayName.ToLowerInvariant().Contains(f) || (p.ParticipantCode ?? "").Contains(f))
            .OrderBy(p => p.ParticipantCode ?? "z", StringComparer.Ordinal).ToList();
    }

    public string ParticipantSummary()
    {
        var ps = Data.Participants; var t = Data.Tournament;
        int adults = ps.Count(p => Divisions.State(p, t) == "overall"), noDiv = ps.Count(p => Divisions.NeedsFix(p, t));
        int noContact = ps.Count(p => string.IsNullOrEmpty(p.Email) || string.IsNullOrEmpty(p.Phone));
        int h1 = ps.Count(p => p.HoleTickets == 1), h2 = ps.Count(p => p.HoleTickets == 2);
        var parts = new List<string> { $"{ps.Count} registered" };
        if (adults > 0) parts.Add($"{adults} adult{(adults == 1 ? "" : "s")} (Overall only)");
        if (h1 + h2 > 0) parts.Add($"{h1} one-hole / {h2} two-hole");
        if (RaffleSalesText() is { Length: > 0 } rs) parts.Add(rs);
        if (noDiv > 0) parts.Add($"{noDiv} need an age");
        if (noContact > 0) parts.Add($"{noContact} missing email/phone");
        return string.Join(" • ", parts);
    }

    // ------------------------------------------------------------------ tickets
    /// <summary>Port of the web's ticketMatches(): #12 = ticket number, 2026_00042 = badge, plain digits = ticket
    /// number or badge, 4–8 hex = ticket code prefix, otherwise name / species / station / note text.</summary>
    public bool TicketMatches(Catch c, string q)
    {
        if (string.IsNullOrWhiteSpace(q)) return true;
        var p = ParticipantById(c.ParticipantId); var sp = SpeciesById(c.SpeciesId); var year = Data.Tournament?.Year;
        return q.Split(' ', StringSplitOptions.RemoveEmptyEntries).All(tok =>
        {
            var t = tok.ToLowerInvariant();
            if (System.Text.RegularExpressions.Regex.IsMatch(t, @"^#\d+$")) return c.TicketNo?.ToString() == t[1..];
            if (System.Text.RegularExpressions.Regex.IsMatch(t, @"^\d{4}_\d+$")) return p?.ParticipantCode == Codes.NormalizeParticipantCode(year, t);
            if (System.Text.RegularExpressions.Regex.IsMatch(t, @"^\d+$"))
                return c.TicketNo?.ToString() == t || (p?.ParticipantCode is { } pc && pc.Contains('_')
                    && decimal.TryParse(pc.Split('_')[1], out var n) && decimal.TryParse(t, out var tn) && n == tn);
            if (System.Text.RegularExpressions.Regex.IsMatch(t, "^[0-9a-f]{4,8}$") && Codes.TicketCode(c.Id).ToLowerInvariant().StartsWith(t)) return true;
            return new[] { p?.DisplayName, sp?.Name, c.Station, c.Note }.Any(v => (v ?? "").ToLowerInvariant().Contains(t));
        });
    }

    public List<Catch> SearchTickets(string q, bool showVoid) => Data.Catches
        .Where(c => (showVoid || c.Status != "voided" || !string.IsNullOrWhiteSpace(q)) && TicketMatches(c, q))
        .OrderByDescending(c => c.WeighedAt).ThenByDescending(c => c.TicketNo ?? 1_000_000_000).ToList();

    /// <summary>Returns an error, "Nothing changed.", or null when queued.</summary>
    public string? EditTicket(Catch c, Guid participantId, Guid? speciesId, string weightText, string? note)
    {
        if (!decimal.TryParse((weightText ?? "").Trim(), System.Globalization.NumberStyles.Number, System.Globalization.CultureInfo.InvariantCulture, out var w0))
            return "Enter a weight between 0.01 and 500 lbs";
        var w = Math.Round(w0, 2, MidpointRounding.AwayFromZero);
        if (!(w > 0) || w > 500) return "Enter a weight between 0.01 and 500 lbs";
        if (speciesId is not Guid sid) return "Pick a species";
        var n = (note ?? "").Trim(); if (n.Length > 200) n = n[..200];
        string? newNote = n.Length == 0 ? null : n;
        var patch = new JsonObject();
        if (c.ParticipantId != participantId) patch["participant_id"] = participantId.ToString();
        if (c.SpeciesId != sid) patch["species_id"] = sid.ToString();
        if (Math.Round(c.WeightLbs, 2) != w) patch["weight_lbs"] = w;
        if ((c.Note ?? null) != newNote) patch["note"] = newNote;
        if (patch.Count == 0) return "Nothing changed.";
        Enqueue(new PendingOp { Kind = "update", Table = "catches", Id = c.Id, Patch = patch, TournamentId = c.TournamentId });
        return null;
    }

    public void VoidTicket(Catch c, string reason)
    {
        var r = reason.Trim(); if (r.Length == 0) return; if (r.Length > 200) r = r[..200];
        Enqueue(new PendingOp { Kind = "update", Table = "catches", Id = c.Id, TournamentId = c.TournamentId,
            Patch = new JsonObject { ["status"] = "voided", ["void_reason"] = r } });
    }

    public void RestoreTicket(Catch c) =>
        Enqueue(new PendingOp { Kind = "update", Table = "catches", Id = c.Id, TournamentId = c.TournamentId,
            Patch = new JsonObject { ["status"] = "active", ["void_reason"] = null } });

    public IEnumerable<PendingOp> PendingUpdatesFor(Guid id) => Queue.Where(o => o.Kind == "update" && o.Id == id);

    public Task<List<CatchHistory>> TicketHistoryAsync(Guid id) =>
        Api.GetAsync<CatchHistory>($"catch_history?select=*&catch_id=eq.{id}&order=changed_at");

    public string DescribeHistory(CatchHistory h)
    {
        string Fmt(string k, JsonNode? v)
        {
            var a = v?[0]; var b = v?[1];
            string S(JsonNode? x) => x?.ToString() ?? "";
            return k switch
            {
                "weight_lbs" => $"weight {decimal.Parse(S(a).Length == 0 ? "0" : S(a), System.Globalization.CultureInfo.InvariantCulture):0.00} → {decimal.Parse(S(b).Length == 0 ? "0" : S(b), System.Globalization.CultureInfo.InvariantCulture):0.00} lbs",
                "species_id" => $"species {(Guid.TryParse(S(a), out var x1) ? SpeciesById(x1)?.Name : null) ?? "?"} → {(Guid.TryParse(S(b), out var x2) ? SpeciesById(x2)?.Name : null) ?? "?"}",
                "participant_id" => $"angler {(Guid.TryParse(S(a), out var y1) ? ParticipantById(y1)?.DisplayName : null) ?? "?"} → {(Guid.TryParse(S(b), out var y2) ? ParticipantById(y2)?.DisplayName : null) ?? "?"}",
                "note" => $"note “{S(a)}” → “{S(b)}”",
                "void_reason" => S(b).Length > 0 ? $"reason: {S(b)}" : "",
                _ => "",
            };
        }
        var what = string.Join("; ", (h.Changes ?? []).Select(kv => Fmt(kv.Key, kv.Value)).Where(x => x.Length > 0));
        var verb = h.Action == "void" ? "Voided" : h.Action == "restore" ? "Restored" : "Edited";
        return $"{CentralTime.ToCentral(h.ChangedAt):M/d/yy h:mm tt} • {verb} by {h.ChangedByEmail ?? "unknown"}{(what.Length > 0 ? " – " + what : "")}";
    }
}
