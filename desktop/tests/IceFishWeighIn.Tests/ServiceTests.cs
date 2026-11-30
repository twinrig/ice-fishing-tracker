using System.Net;
using System.Text;
using IceFishWeighIn.Core;

namespace IceFishWeighIn.Tests;

/// <summary>Fake Supabase: records requests, answers with a scripted function.</summary>
sealed class FakeHandler(Func<HttpRequestMessage, string, HttpResponseMessage> respond) : HttpMessageHandler
{
    public List<(HttpMethod method, string url, string body)> Calls { get; } = [];
    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage r, CancellationToken ct)
    {
        var body = r.Content == null ? "" : await r.Content.ReadAsStringAsync(ct);
        Calls.Add((r.Method, r.RequestUri!.PathAndQuery, body));
        return respond(r, body);
    }
    public static HttpResponseMessage Json(string json, HttpStatusCode code = HttpStatusCode.OK) =>
        new(code) { Content = new StringContent(json, Encoding.UTF8, "application/json") };
}

public class ServiceTests
{
    static (WeighInService svc, FakeHandler fake, Participant p, Species s) Make(Func<HttpRequestMessage, string, HttpResponseMessage> respond)
    {
        var dir = Path.Combine(Path.GetTempPath(), "ifw-svc-" + Guid.NewGuid().ToString("N"));
        var store = new LocalStore(dir);
        var fake = new FakeHandler(respond);
        var api = new SupabaseClient(new HttpClient(fake), url: "https://fake.supabase.co");
        api.RestoreSession(new Session { AccessToken = "tok", RefreshToken = "ref", UserId = Guid.NewGuid(), ExpiresAt = DateTimeOffset.UtcNow.AddHours(1) });
        var svc = new WeighInService(api, store);
        var tid = Guid.NewGuid();
        var p = new Participant { Id = Guid.NewGuid(), TournamentId = tid, DisplayName = "A", ParticipantCode = "2026_00001" };
        var s = new Species { Id = Guid.NewGuid(), Name = "Walleye" };
        store.SaveCache(tid, new TournamentCache { Tournament = new Tournament { Id = tid, Name = "T", Year = 2026 }, Species = [s], Participants = [p] });
        // select tournament from cache without network: RefreshAsync will fail fast on the fake if not scripted
        typeof(WeighInService).GetMethod("LoadFromCache", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!.Invoke(svc, [tid]);
        return (svc, fake, p, s);
    }

    [Fact]
    public async Task UploadsAndGetsServerTicketNumber()
    {
        var (svc, fake, p, s) = Make((r, body) => FakeHandler.Json($"[{{\"id\":\"x\",\"status\":\"active\",\"ticket_no\":17}}]", HttpStatusCode.Created));
        var c = await svc.RecordWeighInAsync(p, s.Id, 2.35m);
        Assert.Equal(17, c.TicketNo);
        Assert.Empty(svc.Queue);
        Assert.Empty(new LocalStore(svc.Store.Dir).LoadQueue());
        var call = Assert.Single(fake.Calls);
        Assert.Contains("on_conflict=id", call.url);
        Assert.Contains("\"weight_lbs\":2.35", call.body);
        Assert.DoesNotContain("ticket_no", call.body);
    }

    [Fact]
    public async Task OfflineKeepsWeighInQueuedOnDisk()
    {
        var (svc, _, p, s) = Make((_, _) => throw new HttpRequestException("no route to host"));
        var c = await svc.RecordWeighInAsync(p, s.Id, 1.5m);
        Assert.Null(c.TicketNo);
        Assert.True(c.Pending);
        Assert.False(svc.Online);
        var onDisk = new LocalStore(svc.Store.Dir).LoadQueue();
        Assert.Equal(c.Id, Assert.Single(onDisk).Catch.Id);
    }

    [Fact]
    public async Task ServerRejectionMovesToFailed()
    {
        var (svc, _, p, s) = Make((_, _) => FakeHandler.Json("{\"code\":\"23503\",\"message\":\"violates foreign key\"}", HttpStatusCode.Conflict));
        await svc.RecordWeighInAsync(p, s.Id, 1.5m);
        Assert.Empty(svc.Queue);
        var f = Assert.Single(svc.Failed);
        Assert.Contains("foreign key", f.Error);
    }

    [Fact]
    public async Task DuplicateUploadReadsRowBack()
    {
        var (svc, fake, p, s) = Make((r, _) => r.Method == HttpMethod.Post ? FakeHandler.Json("[]", HttpStatusCode.Created)
            : FakeHandler.Json("[{\"id\":\"x\",\"status\":\"active\",\"ticket_no\":5}]"));
        var c = await svc.RecordWeighInAsync(p, s.Id, 1.5m);
        Assert.Equal(5, c.TicketNo);
        Assert.Equal(2, fake.Calls.Count);
        Assert.Contains($"id=eq.{c.Id}", fake.Calls[1].url);
    }

    [Fact]
    public async Task PrintFailureBeforeSendingIsNotCountedAsPrinted()
    {
        var (svc, _, p, s) = Make((_, _) => throw new HttpRequestException("offline"));
        var settings = svc.Settings.Clone();
        settings.PrintMode = PrintMode.Direct; settings.DirectTarget = "tcp://127.0.0.1:1"; settings.DirectModel = "QL-800";
        svc.SaveSettings(settings);
        var c = await svc.RecordWeighInAsync(p, s.Id, 1.5m);
        var ex = await Assert.ThrowsAsync<IceFishWeighIn.Core.Printing.PrintException>(() => svc.PrintAsync(c));
        Assert.False(ex.Sent);
        Assert.Equal(0, svc.TimesPrinted(c.Id));
    }
}
