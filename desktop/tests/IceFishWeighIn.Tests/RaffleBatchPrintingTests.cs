using System.Buffers.Binary;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using IceFishWeighIn.Core;
using IceFishWeighIn.Core.Printing;

namespace IceFishWeighIn.Tests;

public class RaffleBatchPrintingTests : IDisposable
{
    readonly string _dir = Path.Combine(Path.GetTempPath(), "ifw-raffle-batch-" + Guid.NewGuid().ToString("N"));
    public void Dispose() { try { Directory.Delete(_dir, true); } catch { } }

    static readonly DateTimeOffset When = new(2026, 12, 21, 23, 15, 0, TimeSpan.Zero);
    static readonly RaffleTicketData Ticket = new() { Name = "Liam Richter", Code = "2026_00026", PurchasedAt = When };

    static List<bool[]> Rows(int n = 120, int pin = 0) => Enumerable.Range(0, n).Select(y =>
    {
        var row = new bool[QlRaster.PrintableDots];
        row[pin] = true; row[3 + y % 400] = true; row[695 - y % 20] = y % 2 == 0;
        return row;
    }).ToList();

    sealed record Page(byte[] Media, uint RasterCount, byte PageFlag, byte Reserved, byte[] Cutting, ushort Margin, List<byte[]> Lines, byte End);

    static List<Page> Parse(QlModel model, byte[] job)
    {
        int p = 0;
        byte[] Take(int n)
        {
            Assert.True(p + n <= job.Length, "Unexpected end of raster job.");
            var b = job[p..(p + n)];
            p += n;
            return b;
        }
        void Expect(byte[] expected) => Assert.Equal(expected, Take(expected.Length));

        Expect(new byte[model.InvalidateBytes]);
        Expect([0x1B, 0x40]);
        var pages = new List<Page>();
        while (p < job.Length)
        {
            Expect([0x1B, 0x69, 0x61, 0x01]);
            Expect([0x1B, 0x69, 0x7A, 0xCE]);
            var media = Take(3);
            uint count = BinaryPrimitives.ReadUInt32LittleEndian(Take(4));
            byte flag = Take(1)[0], reserved = Take(1)[0];
            var cutting = Take(12);
            Expect([0x1B, 0x69, 0x64]);
            ushort margin = BinaryPrimitives.ReadUInt16LittleEndian(Take(2));
            var lines = new List<byte[]>();
            for (int i = 0; i < count; i++)
            {
                Expect([0x67, 0x00, (byte)model.BytesPerRow]);
                lines.Add(Take(model.BytesPerRow));
            }
            byte end = Take(1)[0];
            Assert.Contains(end, new byte[] { 0x0C, 0x1A });
            if (end == 0x1A) Assert.Equal(job.Length, p);
            pages.Add(new Page(media, count, flag, reserved, cutting, margin, lines, end));
        }
        return pages;
    }

    [Theory]
    [InlineData("QL-800", "dk11209", true, "37007FBBB10CB28100E72FEC40F20EAD41E0C024ABB7A904855F7F635DAB0627")]
    [InlineData("QL-800", "dk11209", false, "4D8747E114915E6B49BCA8DE1E7CCFAC9B0E8059083713A5D5A80FC3C08FA33D")]
    [InlineData("QL-800", "label", true, "C54E11B8BAA6D1AD3B021917B48A8ECA0B9B53CF386D3CEF11BE3C125DAE9606")]
    [InlineData("QL-800", "label", false, "CC79331DE9589B5351B67904521EE81E88EE806B72A614069F6D9B2D945533CC")]
    [InlineData("QL-500", "dk11209", true, "37007FBBB10CB28100E72FEC40F20EAD41E0C024ABB7A904855F7F635DAB0627")]
    [InlineData("QL-500", "dk11209", false, "4D8747E114915E6B49BCA8DE1E7CCFAC9B0E8059083713A5D5A80FC3C08FA33D")]
    [InlineData("QL-500", "label", true, "C54E11B8BAA6D1AD3B021917B48A8ECA0B9B53CF386D3CEF11BE3C125DAE9606")]
    [InlineData("QL-500", "label", false, "CC79331DE9589B5351B67904521EE81E88EE806B72A614069F6D9B2D945533CC")]
    [InlineData("QL-1060N", "dk11209", true, "351A588781B2E1C8D0C68AED3C891960F430699661F5A77C431B91283EF13A91")]
    [InlineData("QL-1060N", "dk11209", false, "4791F5DC7D49874B6851C689A3430B90C292515A73D9AD1EC5DAECC8D4541C30")]
    [InlineData("QL-1060N", "label", true, "5ADCA7A7BFE44A695BEC8952D386E124FDE2A6D856EB0D052C75B4C70DBDD2F4")]
    [InlineData("QL-1060N", "label", false, "A6D0709B776DD434C8175854E87CF9C54FB3CC6FD013E32F47E05E99EFA513AB")]
    public void SingleTicketMatchesV0215Bytes(string model, string paper, bool cut, string hash)
    {
        var m = QlRaster.ResolveModel(model);
        var media = QlMedia.FromPaper(paper);
        var rows = Rows();
        var pack = new QlPack(AutoCut: cut);
        var single = QlRaster.BuildJob(m, rows, media, pack);
        Assert.Equal(hash, Convert.ToHexString(SHA256.HashData(single)));
        Assert.Equal(single, QlRaster.BuildMultiPageJob(m, [rows], media, pack));
    }

    [Theory]
    [InlineData("QL-800", "dk11209", true, 3)]
    [InlineData("QL-800", "label", true, 10)]
    [InlineData("QL-500", "dk11209", true, 3)]
    [InlineData("QL-500", "label", false, 3)]
    [InlineData("QL-1060N", "dk11209", true, 3)]
    [InlineData("QL-1060N", "label", false, 2)]
    public void MultiPageJobInitializesOnceAndCutsEachLabel(string model, string paper, bool cut, int count)
    {
        var m = QlRaster.ResolveModel(model);
        var media = QlMedia.FromPaper(paper);
        var input = Enumerable.Range(0, count).Select(i => (IReadOnlyList<bool[]>)Rows(120 + i, 20 + i)).ToList();
        var job = QlRaster.BuildMultiPageJob(m, input, media, new QlPack(AutoCut: cut));
        var pages = Parse(m, job);

        Assert.Equal(count, pages.Count);
        Assert.Equal(count - 1, pages.Count(p => p.End == 0x0C));
        Assert.Equal(1, pages.Count(p => p.End == 0x1A));
        Assert.Equal(0x1A, job[^1]);
        for (int i = 0; i < count; i++)
        {
            var page = pages[i];
            Assert.Equal(new byte[] { media.Type, media.WidthMm, media.LengthMm }, page.Media);
            Assert.Equal(i == 0 ? 0 : 1, page.PageFlag);
            Assert.Equal(0, page.Reserved);
            Assert.Equal(cut
                ? new byte[] { 0x1B, 0x69, 0x4D, 0x40, 0x1B, 0x69, 0x41, 0x01, 0x1B, 0x69, 0x4B, 0x08 }
                : new byte[] { 0x1B, 0x69, 0x4D, 0x00, 0x1B, 0x69, 0x41, 0x00, 0x1B, 0x69, 0x4B, 0x00 }, page.Cutting);
            Assert.Equal(media.FeedMarginDots, page.Margin);
            Assert.Equal(media.IsDieCut ? 271 : 120 + i, page.Lines.Count);
            Assert.Equal((uint)page.Lines.Count, page.RasterCount);
            Assert.Equal(i == count - 1 ? 0x1A : 0x0C, page.End);

            var single = Parse(m, QlRaster.BuildJob(m, input[i], media, new QlPack(AutoCut: cut)))[0];
            Assert.Equal(single.Lines.Count, page.Lines.Count);
            for (int y = 0; y < page.Lines.Count; y++)
                Assert.Equal(single.Lines[y], page.Lines[y]);

            // Default orientation is mirrored on every supported model.
            int mirroredPin = QlRaster.PrintableDots - 1 - (20 + i);
            int pin = m.LeftPins + mirroredPin;
            Assert.NotEqual(0, page.Lines[1][pin / 8] & (0x80 >> (pin % 8)));
        }
    }

    [Theory]
    [InlineData("QL-800", true)]
    [InlineData("QL-800", false)]
    [InlineData("QL-500", true)]
    [InlineData("QL-1060N", false)]
    public void RepeatedRaffleTicketsRespectPackingAndCropDieCutRows(string model, bool mirror)
    {
        var m = QlRaster.ResolveModel(model);
        var pack = new QlPack(LeftPins: 4, Mirror: mirror);
        var rows = Rows(300);
        rows[0] = new bool[QlRaster.PrintableDots];
        rows[0][0] = true;
        var pages = Parse(m, QlRaster.BuildMultiPageJob(m, [rows, rows, rows], QlMedia.Dk11209, pack));
        Assert.Equal(3, pages.Count);
        foreach (var page in pages)
        {
            Assert.Equal(271, page.Lines.Count);
            int pin = 4 + (mirror ? QlRaster.PrintableDots - 1 : 0);
            var expected = new byte[m.BytesPerRow];
            expected[pin / 8] = (byte)(0x80 >> (pin % 8));
            Assert.Equal(expected, page.Lines[0]);
            Assert.Equal(pages[0].Lines, page.Lines);
        }
    }

    [Fact]
    public void EmptyMultiPageJobsAreRejected()
    {
        Assert.Throws<ArgumentException>(() => QlRaster.BuildMultiPageJob(QlRaster.QL800, []));
        Assert.Throws<ArgumentException>(() => QlRaster.BuildMultiPageJob(QlRaster.QL800, [Rows(), new List<bool[]>()]));
    }

    WeighInService Make(StationSettings s)
    {
        Directory.CreateDirectory(_dir);
        s.Save(Path.Combine(_dir, "settings.json"));
        var svc = new WeighInService(new SupabaseClient(url: "http://127.0.0.1:9"), new LocalStore(_dir));
        svc.Data.Tournament = new Tournament { Name = "Sample Derby" };
        return svc;
    }

    [Theory]
    [InlineData("QL-800", 1)]
    [InlineData("QL-800", 3)]
    [InlineData("QL-800", 10)]
    [InlineData("QL-500", 3)]
    [InlineData("QL-1060N", 3)]
    public async Task PurchaseSendsOneRaffleJobThenUpdatedAnglerTicket(string model, int quantity)
    {
        using var printer = new FakePrinter();
        var s = new StationSettings { PrintMode = PrintMode.Direct, DirectModel = model, DirectTarget = $"tcp://127.0.0.1:{printer.Port}", Paper = "dk11209" };
        var svc = Make(s);
        var p = new Participant { DisplayName = Ticket.Name, ParticipantCode = Ticket.Code, RaffleTickets = quantity + 2 };
        await svc.PrintRafflePurchaseAsync(p, quantity, When);
        await printer.WaitFor(2);
        await Task.Delay(100);

        Assert.Equal(2, printer.Count);
        var m = QlRaster.ResolveModel(model);
        var pages = Parse(m, printer.Jobs[0]);
        Assert.Equal(quantity, pages.Count);
        var single = Parse(m, TicketPrinter.BuildRaffleTicketJob(m, Ticket, QlMedia.Dk11209, QlPack.For(m, s)))[0];
        foreach (var page in pages) Assert.Equal(single.Lines, page.Lines);
        if (quantity == 1)
            Assert.Equal(TicketPrinter.BuildRaffleTicketJob(m, Ticket, QlMedia.Dk11209), printer.Jobs[0]);
        Assert.Equal(TicketPrinter.BuildAnglerTicketJob(m, BadgeData.From(p, svc.Data.Tournament), QlMedia.Dk11209, QlPack.For(m, s)), printer.Jobs[1]);
    }

    [Fact]
    public async Task UnreachablePrinterPreservesNotSentError()
    {
        var l = new TcpListener(IPAddress.Loopback, 0);
        l.Start();
        int port = ((IPEndPoint)l.LocalEndpoint).Port;
        l.Stop();
        var svc = Make(new StationSettings { PrintMode = PrintMode.Direct, DirectModel = "QL-800", DirectTarget = $"tcp://127.0.0.1:{port}", Paper = "dk11209" });
        var p = new Participant { DisplayName = Ticket.Name, ParticipantCode = Ticket.Code };
        var e = await Assert.ThrowsAsync<PrintException>(() => svc.PrintRafflePurchaseAsync(p, 3, When));
        Assert.False(e.Sent);
    }

    [Fact]
    public async Task CancelledOrDisabledPurchasePrintsNothing()
    {
        using var printer = new FakePrinter();
        var svc = Make(new StationSettings { PrintMode = PrintMode.Direct, DirectModel = "QL-800", DirectTarget = $"tcp://127.0.0.1:{printer.Port}", Paper = "dk11209" });
        var p = new Participant { DisplayName = Ticket.Name, ParticipantCode = Ticket.Code };
        using var cts = new CancellationTokenSource();
        cts.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => svc.PrintRafflePurchaseAsync(p, 3, When, cts.Token));
        svc.Settings.PrintMode = PrintMode.Off;
        var e = await Assert.ThrowsAsync<PrintException>(() => svc.PrintRafflePurchaseAsync(p, 3, When));
        Assert.False(e.Sent);
        await Task.Delay(100);
        Assert.Equal(0, printer.Count);
    }
}
