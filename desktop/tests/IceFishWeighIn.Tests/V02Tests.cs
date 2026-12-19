using System.Net;
using System.Text.Json.Nodes;
using IceFishWeighIn.Core;
using IceFishWeighIn.Core.Printing;
using SkiaSharp;

namespace IceFishWeighIn.Tests;

public class V02Tests
{
    static readonly Tournament T = new()
    {
        Id = Guid.Parse("11111111-1111-1111-1111-111111111111"), Name = "Fest", Year = 2026, EventDate = "2026-02-07",
        AgeGroups = ["Teenage 13 to 17", "Kids 12 & Under"],
        AgeGroupRanges = new() { ["Teenage 13 to 17"] = new() { Min = 13, Max = 17 }, ["Kids 12 & Under"] = new() { Max = 12 } },
    };

    [Fact]
    public void HashUuidMatchesWebCrypto()
    {
        // Values from the web's hashUuid() algorithm (Node crypto, same bytes).
        Assert.Equal(Guid.Parse("bae6c541-90d4-5f88-a50f-a72fdfa1384a"), Csv.HashUuid("abc|jane doe|j@x.com|555|"));
        Assert.Equal(Guid.Parse("2d711642-b726-5044-8162-7ca9fbac32f5"), Csv.HashUuid("x"));
    }

    [Fact]
    public void CsvRoundTrip()
    {
        var rows = Csv.Parse("a,b\r\n\"x, y\",\"he said \"\"hi\"\"\"\n\n , \n3,4");
        Assert.Equal(3, rows.Count);
        Assert.Equal(["x, y", "he said \"hi\""], rows[1]);
        Assert.Equal("a,\"b,c\",,1.5,\"q\"\"\"\r\nz", Csv.Write([["a", "b,c", null, 1.5m, "q\""], ["z"]]));
        Assert.Equal("ice-fish-fest-2026", Csv.Slug("Ice Fish Fest 2026!"));
    }

    [Fact]
    public void DivisionsAndAges()
    {
        Assert.Equal("Kids 12 & Under", Divisions.ForAge(T, 9));
        Assert.Equal("Teenage 13 to 17", Divisions.ForAge(T, 17));
        Assert.Null(Divisions.ForAge(T, 30));
        Assert.True(Divisions.OverallOnlyAge(T, 30));
        Assert.Equal(12, Divisions.AgeOn("2013-02-08", "2026-02-07"));
        Assert.Equal(13, Divisions.AgeOn("2013-02-07", "2026-02-07"));
        Assert.True(Divisions.ValidEmail("a@b.co")); Assert.False(Divisions.ValidEmail("a@b"));
        Assert.True(Divisions.ValidPhone("(555) 123-4567")); Assert.False(Divisions.ValidPhone("12345"));
        Assert.Null(Divisions.Validate([new() { Name = "A", Min = 5, Max = 10 }, new() { Name = "B", Min = 8, Max = 12 }], out _));
        Assert.Contains("A and B overlap; the first one listed wins.", Divisions.Warnings([new() { Name = "A", Min = 5, Max = 10 }, new() { Name = "B", Min = 8, Max = 12 }]));
        Assert.Equal("B: Min is greater than Max.", Divisions.Validate([new() { Name = "B", Min = 12, Max = 8 }], out _));
        Assert.Null(Divisions.Validate(Divisions.Defaults, out var named));
        Assert.Equal(2, named.Count);
    }

    [Fact]
    public void ImportPlanIsDeterministic()
    {
        var csv = "Name,Age,Email,Phone,Holes\nJane Doe,9,j@x.com,5551234567,2\nJane Doe,9,j@x.com,5551234567,2\n,5,,,\nBob,40,b@x.com,5559876543,1";
        var plan = ImportPlan.Build(csv, T, [], out var err);
        Assert.Null(err);
        var news = plan.NewRows.ToList();
        Assert.Equal(2, news.Count);
        Assert.Equal("Kids 12 & Under", news[0].Division);
        Assert.Equal(2, news[0].Holes);
        Assert.Equal(Csv.HashUuid($"{T.Id}|jane doe|j@x.com|5551234567|"), news[0].Id);
        var again = ImportPlan.Build(csv, T, news.Select(n => n.Id), out _);
        Assert.Empty(again.NewRows);
    }

    [Fact]
    public void AnglerTicketBarcodeDecodesToBadgeNumber()
    {
        var d = BadgeData.From(new Participant { DisplayName = "Jane Sample", ParticipantCode = "2026_00042", AgeGroup = "Kids 12 & Under", Age = 9, HoleTickets = 2 }, T);
        Assert.Equal("2026_00042", d.NumberText);
        using var bmp = BadgeRenderer.Render(d);
        Assert.Equal((696, 271), (bmp.Width, bmp.Height));
        Assert.Equal("2026_00042", DecodeCode128(bmp));
        // The raster job for an angler ticket: 271 rows (29 mm), continuous by default.
        var job = QlRaster.BuildJob(QlRaster.QL800, BadgeRenderer.ToPrintableRows(bmp));
        Assert.Equal(400 + 2 + 4 + 13 + 4 + 4 + 4 + 5 + 271 * (90 + 3) + 1, job.Length);
    }

    internal static string? DecodeCode128(SKBitmap bmp)
    {
        var lum = new byte[bmp.Width * bmp.Height];
        for (int y = 0; y < bmp.Height; y++) for (int x = 0; x < bmp.Width; x++) lum[y * bmp.Width + x] = TicketRenderer.IsBlack(bmp.GetPixel(x, y)) ? (byte)0 : (byte)255;
        var src = new ZXing.RGBLuminanceSource(lum, bmp.Width, bmp.Height, ZXing.RGBLuminanceSource.BitmapFormat.Gray8);
        var hints = new Dictionary<ZXing.DecodeHintType, object> { [ZXing.DecodeHintType.TRY_HARDER] = true };
        return new ZXing.OneD.Code128Reader().decode(new ZXing.BinaryBitmap(new ZXing.Common.HybridBinarizer(src)), hints)?.Text;
    }

    // ------------------------------------------------------------------ service (fake Supabase)
    static (WeighInService svc, FakeHandler fake, Participant p, Species s) Make(Func<HttpRequestMessage, string, HttpResponseMessage> respond, string role = "normal")
    {
        var dir = Path.Combine(Path.GetTempPath(), "ifw-v02-" + Guid.NewGuid().ToString("N"));
        var store = new LocalStore(dir);
        var fake = new FakeHandler(respond);
        var api = new SupabaseClient(new HttpClient(fake), url: "https://fake.supabase.co");
        var uid = Guid.NewGuid();
        api.RestoreSession(new Session { AccessToken = "tok", RefreshToken = "ref", UserId = uid, Email = "me@x.com", ExpiresAt = DateTimeOffset.UtcNow.AddHours(1) });
        var svc = new WeighInService(api, store);
        typeof(WeighInService).GetProperty("Profile")!.SetValue(svc, new CachedProfile { UserId = uid, Email = "me@x.com", Roles = [role], Tournaments = [T] });
        var p = new Participant { Id = Guid.NewGuid(), TournamentId = T.Id, DisplayName = "Jane Doe", ParticipantCode = "2026_00042" };
        var s = new Species { Id = Guid.NewGuid(), Name = "Walleye" };
        store.SaveCache(T.Id, new TournamentCache { Tournament = T, Species = [s], Participants = [p] });
        typeof(WeighInService).GetMethod("LoadFromCache", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!.Invoke(svc, [T.Id]);
        return (svc, fake, p, s);
    }

    [Fact]
    public void RolesMatchWeb()
    {
        Assert.Equal(["normal"], WeighInService.NormalizeRoles(["gate", "weigh", "screen"]));
        var (n, _, _, _) = Make((_, _) => FakeHandler.Json("[]"));
        Assert.Equal(["normal"], n.AvailableModes);
        Assert.False(n.AdminMode);
        var (a, _, _, _) = Make((_, _) => FakeHandler.Json("[]"), "admin");
        Assert.Equal(["admin", "normal"], a.AvailableModes);
        Assert.False(a.AdminMode); // admin rights need the PIN
    }

    [Theory]
    [InlineData("{\"ok\":false,\"reason\":\"wrong\",\"remaining\":2}", "Wrong PIN. 2 tries left before a 5-minute lockout.")]
    [InlineData("{\"ok\":false,\"reason\":\"no_pin\"}", "No admin PIN is set yet. Set it in Supabase: Table Editor → app_settings → admin_pin.")]
    [InlineData("{\"ok\":false,\"reason\":\"no_session\"}", "Please sign out and sign in again.")]
    [InlineData("{\"ok\":true,\"unlocked_until\":\"2026-11-30T12:00:00+00:00\"}", null)]
    public async Task AdminPinReasons(string reply, string? expected)
    {
        var (svc, fake, _, _) = Make((_, _) => FakeHandler.Json(reply), "admin");
        Assert.Equal(expected, await svc.UnlockAdminAsync("1234"));
        Assert.Contains("/rpc/verify_admin_pin", fake.Calls[0].url);
        Assert.Equal(expected == null, svc.AdminMode);
        if (svc.AdminMode)
        {
            await svc.LockAdminAsync(null);
            Assert.False(svc.AdminMode);
            Assert.Contains(fake.Calls, c => c.url.Contains("/rpc/lock_admin"));
        }
    }

    [Fact]
    public async Task NormalAccountCannotUnlock()
    {
        var (svc, fake, _, _) = Make((_, _) => FakeHandler.Json("{}"));
        Assert.Equal("This account is not an admin.", await svc.UnlockAdminAsync("1234"));
        Assert.Empty(fake.Calls);
    }

    [Fact]
    public void TicketSearchMatchesWebRules()
    {
        var (svc, _, p, s) = Make((_, _) => throw new HttpRequestException("offline"));
        var c = new Catch { Id = Guid.Parse("abcdef12-0000-0000-0000-000000000000"), TournamentId = T.Id, ParticipantId = p.Id, SpeciesId = s.Id, WeightLbs = 2m, TicketNo = 7, Station = "North", Note = "big one" };
        Assert.True(svc.TicketMatches(c, "#7"));
        Assert.False(svc.TicketMatches(c, "#8"));
        Assert.True(svc.TicketMatches(c, "42"));          // badge number
        Assert.True(svc.TicketMatches(c, "7"));           // ticket number
        Assert.True(svc.TicketMatches(c, "2026_42"));
        Assert.True(svc.TicketMatches(c, "abcd"));        // ticket code prefix
        Assert.True(svc.TicketMatches(c, "jane walleye"));
        Assert.True(svc.TicketMatches(c, "north big"));
        Assert.False(svc.TicketMatches(c, "jane perch"));
    }

    [Fact]
    public async Task EditVoidRestoreQueueAbsolutePatches()
    {
        var (svc, fake, p, s) = Make((r, body) => r.Method == HttpMethod.Patch
            ? FakeHandler.Json("[" + JsonNode.Parse(body)!.AsObject().Aggregate(new JsonObject { ["id"] = "abcdef12-0000-0000-0000-000000000000",
                ["tournament_id"] = T.Id.ToString(), ["participant_id"] = "00000000-0000-0000-0000-000000000001", ["species_id"] = "00000000-0000-0000-0000-000000000002",
                ["weight_lbs"] = 2.0, ["weighed_at"] = "2026-02-07T15:00:00+00:00", ["status"] = "active", ["ticket_no"] = 7 },
                (o, kv) => { o[kv.Key] = kv.Value?.DeepClone(); return o; }).ToJsonString() + "]")
            : FakeHandler.Json("[]"));
        var c = new Catch { Id = Guid.Parse("abcdef12-0000-0000-0000-000000000000"), TournamentId = T.Id, ParticipantId = p.Id, SpeciesId = s.Id, WeightLbs = 2m, TicketNo = 7, WeighedAt = DateTimeOffset.UtcNow };
        svc.Data.Catches.Add(c);
        Assert.Equal("Nothing changed.", svc.EditTicket(c, p.Id, s.Id, "2.00", ""));
        Assert.Equal("Enter a weight between 0.01 and 500 lbs", svc.EditTicket(c, p.Id, s.Id, "501", ""));
        Assert.Null(svc.EditTicket(c, p.Id, s.Id, "2.5", " note "));
        await svc.FlushAsync();
        var patch = fake.Calls.Last(x => x.method == HttpMethod.Patch);
        Assert.Contains($"catches?id=eq.{c.Id}", patch.url);
        Assert.Equal("{\"weight_lbs\":2.5,\"note\":\"note\"}", patch.body);
        svc.VoidTicket(svc.Data.Catches.First(x => x.Id == c.Id), "duplicate");
        await svc.FlushAsync();
        Assert.Equal("{\"status\":\"voided\",\"void_reason\":\"duplicate\"}", fake.Calls.Last(x => x.method == HttpMethod.Patch).body);
        Assert.Equal("voided", svc.Data.Catches.First(x => x.Id == c.Id).Status);
        svc.RestoreTicket(svc.Data.Catches.First(x => x.Id == c.Id));
        await svc.FlushAsync();
        Assert.Equal("{\"status\":\"active\",\"void_reason\":null}", fake.Calls.Last(x => x.method == HttpMethod.Patch).body);
        Assert.Empty(svc.Queue);
    }

    [Fact]
    public async Task UpdateThatChangesNoRowsFails()
    {
        var (svc, _, p, s) = Make((_, _) => FakeHandler.Json("[]"));
        var c = new Catch { Id = Guid.NewGuid(), TournamentId = T.Id, ParticipantId = p.Id, SpeciesId = s.Id, WeightLbs = 2m, WeighedAt = DateTimeOffset.UtcNow };
        svc.Data.Catches.Add(c);
        svc.VoidTicket(c, "x");
        await svc.FlushAsync();
        Assert.Empty(svc.Queue);
        Assert.Contains("Not permitted", Assert.Single(svc.Failed).Error);
    }

    [Fact]
    public async Task WalkupUsesReservedNumberAndWorksOffline()
    {
        var (svc, _, _, _) = Make((_, _) => throw new HttpRequestException("offline"));
        svc.Store.SaveCodePool(T.Id, ["2026_00042", "2026_00043"]); // 42 is taken → skipped
        var bad = svc.SaveParticipant(null, new ParticipantForm { Name = "Kid", AgeText = "9", Email = "k@x.com", Phone = "555", Holes = 1 });
        Assert.Equal("Enter a phone number with at least 7 digits.", bad.Error);
        var r = svc.SaveParticipant(null, new ParticipantForm { Name = "Kid", AgeText = "9", Email = "k@x.com", Phone = "5551234567", Holes = 1 });
        Assert.Null(r.Error);
        Assert.True(r.Created);
        Assert.Equal("2026_00043", r.Participant!.ParticipantCode);
        Assert.Equal("Kids 12 & Under", r.Participant.AgeGroup);
        Assert.True(r.Participant.Pending);
        await svc.FlushAsync();
        var op = Assert.Single(new LocalStore(svc.Store.Dir).LoadQueue());
        Assert.Equal(("insert", "participants", "walkup"), (op.Kind, op.Table, op.Row!["source"]!.ToString()));
        Assert.False(op.Row.ContainsKey("age_group_override") && op.Row["age_group_override"]!.GetValue<bool>());
        Assert.Empty(svc.Store.LoadCodePool(T.Id));
    }

    [Fact]
    public void NormalStaffCanEditParticipantDayOfPreservingBadgeAndId()
    {
        var (svc, _, orig, _) = Make((_, _) => throw new HttpRequestException("offline"));
        Assert.False(svc.AdminMode);
        var edited = svc.SaveParticipant(orig.Id, new ParticipantForm
        {
            Name = "Jane Updated", AgeText = "14", Email = "jane2@example.com", Phone = "5559876543",
            Holes = 2, Notes = "upgraded at gate",
        });
        Assert.Null(edited.Error);
        Assert.False(edited.Created);
        Assert.Equal(orig.Id, edited.Participant!.Id);
        Assert.Equal(orig.ParticipantCode, edited.Participant.ParticipantCode);
        Assert.Equal("Jane Updated", edited.Participant.DisplayName);
        Assert.Equal("Teenage 13 to 17", edited.Participant.AgeGroup);
        Assert.Equal(2, edited.Participant.HoleTickets);
        Assert.Equal("upgraded at gate", edited.Participant.Notes);
        var op = Assert.Single(svc.Queue);
        Assert.Equal(("update", "participants", orig.Id), (op.Kind, op.Table, op.Id));
        Assert.False(op.Patch!.ContainsKey("participant_code"));
    }

    [Fact]
    public async Task WalkupUploadsWithIgnoreDuplicates()
    {
        var (svc, fake, _, _) = Make((r, _) => r.Method == HttpMethod.Post ? new HttpResponseMessage(HttpStatusCode.Created)
            : FakeHandler.Json($"[{{\"id\":\"{Guid.Empty}\",\"tournament_id\":\"{T.Id}\",\"display_name\":\"Kid\",\"participant_code\":\"2026_00099\"}}]"));
        var r = svc.SaveParticipant(null, new ParticipantForm { Name = "Kid", BirthDate = "2016-01-01", Email = "k@x.com", Phone = "5551234567", Holes = 2 });
        Assert.Null(r.Error);
        Assert.Equal(10, r.Participant!.Age);
        await svc.FlushAsync();
        var post = fake.Calls.First(c => c.method == HttpMethod.Post && c.url.StartsWith("/rest/v1/participants"));
        Assert.Contains("on_conflict=id", post.url);
        Assert.Empty(svc.Queue);
    }

    [Fact]
    public async Task IssueReportCarriesContext()
    {
        var (svc, fake, _, _) = Make((_, _) => new HttpResponseMessage(HttpStatusCode.Created));
        await Assert.ThrowsAsync<ApiException>(() => svc.SubmitIssueAsync("x", "", "bug", "normal", null, svc.IssueContext("weighin")));
        await svc.SubmitIssueAsync("Printer jam", "details", "bug", "high", "Chris", svc.IssueContext("weighin"));
        var body = JsonNode.Parse(Assert.Single(fake.Calls).body)!;
        Assert.Equal("me@x.com", body["reporter_email"]!.ToString());
        Assert.Equal("windows-app", body["context"]!["url"]!.ToString());
        Assert.Equal("weighin", body["context"]!["view"]!.ToString());
    }

    [Fact]
    public void ExportsUseWebColumns()
    {
        var (svc, _, p, s) = Make((_, _) => throw new HttpRequestException("offline"));
        svc.Data.Catches.Add(new Catch { Id = Guid.NewGuid(), TournamentId = T.Id, ParticipantId = p.Id, SpeciesId = s.Id, WeightLbs = 3.1m, TicketNo = 1, WeighedAt = DateTimeOffset.Parse("2026-02-07T15:00:00Z") });
        Assert.StartsWith("id,name,age,birth_date,youth_division,hole_tickets,email,phone,source,created_at\r\n2026_00042,Jane Doe", svc.ExportParticipantsCsv());
        Assert.StartsWith("ticket_no,ticket_code,ticket_id,id,name,youth_division,species,lbs,station,weighed_at,status,void_reason,note,last_changed_at\r\n1,", svc.ExportCatchesCsv());
        var lb = svc.ExportLeaderboardCsv();
        Assert.Contains("Overall,,1,Jane Doe,Walleye,3.10,2026-02-07T15:00:00.000Z", lb);
        Assert.Contains("Species,Walleye,1,Jane Doe,Walleye,3.10", lb);
        Assert.Equal("fest-participants.csv", svc.ExportFileName("participants"));
    }

    [Fact]
    public void V01QueueFileStillLoads()
    {
        var dir = Path.Combine(Path.GetTempPath(), "ifw-v01-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        var id = Guid.NewGuid();
        File.WriteAllText(Path.Combine(dir, "queue.json"), $"[{{\"catch\":{{\"id\":\"{id}\",\"tournament_id\":\"{T.Id}\",\"participant_id\":\"{Guid.NewGuid()}\",\"species_id\":\"{Guid.NewGuid()}\",\"weight_lbs\":1.5,\"weighed_at\":\"2026-02-07T15:00:00Z\"}},\"queued_at\":\"2026-02-07T15:00:00Z\",\"attempts\":1}}]");
        var op = Assert.Single(new LocalStore(dir).LoadQueue());
        Assert.Equal(("insert", "catches", id, T.Id), (op.Kind, op.Table, op.TargetId, op.Tid!.Value));
    }
}
