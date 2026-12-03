using IceFishWeighIn.Core;
using IceFishWeighIn.Core.Printing;
using SkiaSharp;

namespace IceFishWeighIn.Tests;

public class CoreTests
{
    [Theory]
    [InlineData(2026, "42", "2026_00042")]
    [InlineData(2026, "00042", "2026_00042")]
    [InlineData(2026, "2025_7", "2025_00007")]
    [InlineData(2026, " 2026_00123 ", "2026_00123")]
    [InlineData(2026, "0", null)]
    [InlineData(2026, "", null)]
    [InlineData(null, "42", null)]
    public void ParticipantCodeMatchesWeb(int? year, string raw, string? want) => Assert.Equal(want, Codes.NormalizeParticipantCode(year, raw));

    [Fact] public void TicketCodeMatchesWeb() => Assert.Equal("1A2B3C4D", Codes.TicketCode(Guid.Parse("1a2b3c4d-0000-4000-8000-000000000000")));

    [Theory]
    [InlineData("usb", false, "", 0)]
    [InlineData("", false, "", 0)]
    [InlineData("tcp://192.168.1.115:9100", true, "192.168.1.115", 9100)]
    [InlineData("tcp://192.168.1.115", true, "192.168.1.115", 9100)]
    [InlineData("192.168.1.115", true, "192.168.1.115", 9100)]
    [InlineData("raw://printer.local:9101/", true, "printer.local", 9101)]
    public void DirectTargetParse(string s, bool tcp, string host, int port)
    {
        var t = DirectTarget.Parse(s);
        Assert.Equal((tcp, host, port), (t.IsTcp, t.Host, t.Port));
    }

    [Fact] public void DirectTargetRejectsHttp() => Assert.Throws<FormatException>(() => DirectTarget.Parse("http://1.2.3.4"));

    [Theory]
    [InlineData("2.35", null, 2.35)]
    [InlineData("2.355", null, 2.36)]
    [InlineData("0", "Enter a weight in pounds (e.g. 2.35)", 0)]
    [InlineData("abc", "Enter a weight in pounds (e.g. 2.35)", 0)]
    [InlineData("501", "Weight must be 500 lbs or less", 0)]
    public void WeightValidation(string text, string? err, double want)
    {
        Assert.Equal(err, WeighInService.ValidateWeight(text, out var lbs));
        Assert.Equal((decimal)want, lbs);
    }

    [Fact]
    public void CentralTimeFormatting()
    {
        var t = new DateTimeOffset(2026, 11, 30, 10, 46, 0, TimeSpan.Zero);
        Assert.Equal("Nov 30, 2026 4:46 AM CST", CentralTime.Format(t));
        Assert.Equal("Nov 30, 4:46 AM", CentralTime.FormatShort(t));
        var summer = new DateTimeOffset(2026, 7, 4, 17, 0, 0, TimeSpan.Zero);
        Assert.Equal("Jul 4, 2026 12:00 PM CDT", CentralTime.Format(summer));
        Assert.Equal("Jul 4, 12:00 PM", CentralTime.FormatShort(summer));
    }

    [Fact]
    public void TicketRendersAt300DpiAndRasterizes()
    {
        var d = new TicketData
        {
            EventName = "Ice Fish Fest 2026", TicketNo = 123, Code = "1A2B3C4D", AnglerName = "Christopher Hammer",
            Badge = "2026_00042", AgeGroup = "13-17", Species = "Walleye", WeightLbs = 4.56m,
            WeighedAt = DateTimeOffset.UtcNow, Station = "A", Weigher = "Chris",
        };
        using var bmp = TicketRenderer.Render(d);
        Assert.Equal((732, 1004), (bmp.Width, bmp.Height));
        var rows = TicketRenderer.ToPrintableRows(bmp);
        Assert.Equal(1004, rows.Count);
        Assert.All(rows, r => Assert.Equal(696, r.Length));
        int black = rows.Sum(r => r.Count(b => b));
        Assert.InRange(black, 5_000, 300_000); // has ink, isn't solid
        var job = QlRaster.BuildJob(QlRaster.QL1060N, rows);
        Assert.Equal(200 + 2 + 4 + 13 + 4 + 4 + 4 + 5 + 1004 * 165 + 1, job.Length);
        Directory.CreateDirectory("out-tickets");
        File.WriteAllBytes("out-tickets/ticket.png", TicketRenderer.RenderPng(d));
        File.WriteAllBytes("out-tickets/ticket-pending.png", TicketRenderer.RenderPng(d with { TicketNo = null, Pending = true, Reprint = true }));
    }

    [Fact]
    public void CropMatchesGoHelper()
    {
        using var bmp = new SKBitmap(732, 1);
        for (int x = 0; x < 732; x++) bmp.SetPixel(x, 0, SKColors.White);
        bmp.SetPixel(0, 0, SKColors.Black); bmp.SetPixel(731, 0, SKColors.Black); // unprintable → cropped
        bmp.SetPixel(18, 0, SKColors.Black); bmp.SetPixel(18 + 695, 0, SKColors.Black);
        var r = TicketRenderer.ToPrintableRows(bmp)[0];
        Assert.True(r[0] && r[695]);
        Assert.Equal(2, r.Count(b => b));
    }

    [Fact]
    public void QueueAndSettingsPersist()
    {
        var dir = Path.Combine(Path.GetTempPath(), "ifw-test-" + Guid.NewGuid().ToString("N"));
        var store = new LocalStore(dir);
        var c = new Catch { Id = Guid.NewGuid(), TournamentId = Guid.NewGuid(), ParticipantId = Guid.NewGuid(), SpeciesId = Guid.NewGuid(), WeightLbs = 1.25m, WeighedAt = DateTimeOffset.UtcNow };
        store.SaveQueue([new PendingOp { Catch = c }]);
        var back = new LocalStore(dir).LoadQueue();
        Assert.Single(back);
        Assert.Equal(c.Id, back[0].Catch!.Id);
        Assert.Equal(1.25m, back[0].Catch!.WeightLbs);

        var s = new StationSettings { Station = "A", PrintMode = PrintMode.Direct, DirectTarget = "tcp://192.168.1.115:9100", DirectModel = "QL-1060N" };
        var path = Path.Combine(dir, "settings.json");
        s.Save(path);
        Assert.Contains("\"print_mode\": \"direct\"", File.ReadAllText(path));
        var s2 = StationSettings.Load(path);
        Assert.Equal((PrintMode.Direct, "QL-1060N", "A"), (s2.PrintMode, s2.DirectModel, s2.Station));
        File.WriteAllText(path, "{ not json");
        Assert.Equal(PrintMode.Windows, StationSettings.Load(path).PrintMode);
        Directory.Delete(dir, true);
    }

    [Fact]
    public void InsertRowHasOnlyWebColumns()
    {
        var c = new Catch { Id = Guid.NewGuid(), TournamentId = Guid.NewGuid(), ParticipantId = Guid.NewGuid(), SpeciesId = Guid.NewGuid(), WeightLbs = 3.1m, WeighedAt = DateTimeOffset.UtcNow, TicketNo = 9 };
        var json = System.Text.Json.JsonSerializer.Serialize(c.ToInsertRow());
        foreach (var k in new[] { "id", "tournament_id", "participant_id", "species_id", "weight_lbs", "station", "weighed_at", "source", "status" })
            Assert.Contains($"\"{k}\"", json);
        Assert.DoesNotContain("ticket_no", json); // server assigns ticket numbers
        Assert.DoesNotContain("recorded_by", json); // server sets it from the signed-in user
    }

    [Fact] public void RefusesSecretKeys() => Assert.Throws<InvalidOperationException>(() => new SupabaseClient(key: "sb_secret_abc"));

    [Fact]
    public async Task TcpPrintSendsWholeJobAndReportsNotSentWhenUnreachable()
    {
        var listener = new System.Net.Sockets.TcpListener(System.Net.IPAddress.Loopback, 0);
        listener.Start();
        int port = ((System.Net.IPEndPoint)listener.LocalEndpoint).Port;
        var job = TicketPrinter.BuildJob(QlRaster.QL800, TicketData.TestTicket("T"));
        var recv = Task.Run(async () =>
        {
            using var c = await listener.AcceptTcpClientAsync();
            using var ms = new MemoryStream();
            await c.GetStream().CopyToAsync(ms);
            return ms.ToArray();
        });
        await TicketPrinter.SendTcpAsync(new DirectTarget(true, "127.0.0.1", port), job);
        Assert.Equal(job, await recv);
        listener.Stop();
        var ex = await Assert.ThrowsAsync<PrintException>(() => TicketPrinter.SendTcpAsync(new DirectTarget(true, "127.0.0.1", port), job));
        Assert.False(ex.Sent);
    }
}

public class LiveSupabaseTests
{
    // Anonymous, read-only checks against the real project (skipped automatically when offline).
    [Fact]
    public async Task WrongPasswordGivesFriendlyErrorAndAnonRpcWorks()
    {
        var api = new SupabaseClient();
        try
        {
            var list = await api.RpcAsync("list_public_tournaments", new { });
            Assert.NotNull(list);
            var ex = await Assert.ThrowsAsync<ApiException>(() => api.SignInAsync("nobody-" + Guid.NewGuid().ToString("N")[..8] + "@example.com", "wrong-password-123"));
            Assert.Equal("Wrong email or password.", ex.Message);
        }
        catch (OfflineException) { /* no network on this machine */ }
    }
}
