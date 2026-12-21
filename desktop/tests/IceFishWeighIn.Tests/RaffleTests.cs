using IceFishWeighIn.Core;
using IceFishWeighIn.Core.Printing;
using SkiaSharp;
using ZXing;
using ZXing.Common;
using ZXing.OneD;
using Xunit;

namespace IceFishWeighIn.Tests;

public class RaffleTests
{
    static readonly Tournament Tourney = new()
    {
        Id = Guid.NewGuid(),
        Name = "Ice Fish Fest 2026",
        Year = 2026,
        AgeGroups = ["Kids 12 & Under", "Teenage 13 to 17"],
        AgeGroupRanges = new() { ["Kids 12 & Under"] = new DivisionRange { Min = 0, Max = 12 }, ["Teenage 13 to 17"] = new DivisionRange { Min = 13, Max = 17 } },
    };

    [Fact]
    public void AnglerGroupText_OmitsRaffleWhenZero_IncludesCountWhenPositive()
    {
        var p0 = new Participant { DisplayName = "Liam Richter", ParticipantCode = "2026_00026", AgeGroup = "Kids 12 & Under", HoleTickets = 1, RaffleTickets = 0 };
        Assert.Equal("Kids 12 & Under · 1 Hole", BadgeData.GroupText(p0, Tourney));

        var p5 = new Participant { DisplayName = "Liam Richter", ParticipantCode = "2026_00026", AgeGroup = "Kids 12 & Under", HoleTickets = 1, RaffleTickets = 5 };
        Assert.Equal("Kids 12 & Under · 1 Hole · 5 Raffle", BadgeData.GroupText(p5, Tourney));

        var adult = new Participant { DisplayName = "Chris Hammer", ParticipantCode = "2026_00007", AgeGroup = null, Age = 42, HoleTickets = 2, RaffleTickets = 3 };
        Assert.Equal("Adult · 2 Holes · 3 Raffle", BadgeData.GroupText(adult, Tourney));
    }

    [Fact]
    public void BadgeData_From_CopiesRaffleTickets()
    {
        var p = new Participant { DisplayName = "Liam Richter", ParticipantCode = "2026_00026", AgeGroup = "Kids 12 & Under", HoleTickets = 1, RaffleTickets = 5 };
        var d = BadgeData.From(p, Tourney);
        Assert.Equal(5, d.RaffleTickets);
        Assert.Equal("Kids 12 & Under · 1 Hole · 5 Raffle", d.GroupLine);
    }

    [Fact]
    public void RaffleTicketData_FormatsNumberAndTimestamp()
    {
        var p = new Participant { DisplayName = "Liam Richter", ParticipantCode = "2026_00026" };
        var when = new DateTimeOffset(2026, 12, 21, 23, 15, 0, TimeSpan.Zero); // 5:15 PM CST
        var rt = RaffleTicketData.From(p, when);
        Assert.Equal("Liam Richter", rt.Name);
        Assert.Equal("2026_00026", rt.NumberText);
        Assert.Contains("Dec 21, 2026", rt.TimestampText);
        Assert.Contains("5:15 PM", rt.TimestampText);
    }

    [Fact]
    public void RenderRaffleTicket_ProducesValid62x29MmDimensionsAndScannableCode128()
    {
        var when = new DateTimeOffset(2026, 12, 21, 23, 15, 0, TimeSpan.Zero);
        var rt = new RaffleTicketData { Name = "Liam Richter", Code = "2026_00026", PurchasedAt = when };

        using var printable = BadgeRenderer.RenderRaffleTicket(rt);
        Assert.Equal(BadgeRenderer.Width, printable.Width);
        Assert.Equal(BadgeRenderer.Height, printable.Height);

        using var label = BadgeRenderer.RenderRaffleTicketLabel(rt);
        Assert.Equal(BadgeRenderer.LabelWidth, label.Width);
        Assert.Equal(BadgeRenderer.LabelHeight, label.Height);

        // Verify Code 128 barcode scans back to the exact angler code
        var pixels = new byte[printable.Width * printable.Height];
        for (int y = 0; y < printable.Height; y++)
            for (int x = 0; x < printable.Width; x++)
                pixels[y * printable.Width + x] = printable.GetPixel(x, y).Red;
        var lum = new PlanarYUVLuminanceSource(pixels, printable.Width, printable.Height, 0, 0, printable.Width, printable.Height, false);
        var bin = new BinaryBitmap(new HybridBinarizer(lum));
        var decoded = new Code128Reader().decode(bin);
        Assert.NotNull(decoded);
        Assert.Equal("2026_00026", decoded!.Text);

        // Verify PNG and Brother QL raster job generation succeed
        var png = BadgeRenderer.RenderRaffleTicketPng(rt);
        Assert.True(png.Length > 1000);
        var job = TicketPrinter.BuildRaffleTicketJob(QlRaster.QL800, rt, QlMedia.Dk11209);
        Assert.True(job.Length > 100);
    }

    [Fact]
    public void RenderRaffleTicket_DrawsIconAndFooterInk()
    {
        var rt = new RaffleTicketData { Name = "Liam Richter", Code = "2026_00026", PurchasedAt = new DateTimeOffset(2026, 12, 21, 23, 15, 0, TimeSpan.Zero) };
        using var bmp = BadgeRenderer.RenderRaffleTicket(rt);
        int topInk = 0, bottomInk = 0;
        for (int y = 0; y < 80; y++)
            for (int x = 0; x < bmp.Width; x++)
                if (TicketRenderer.IsBlack(bmp.GetPixel(x, y))) topInk++;
        for (int y = 200; y < bmp.Height; y++)
            for (int x = 0; x < bmp.Width; x++)
                if (TicketRenderer.IsBlack(bmp.GetPixel(x, y))) bottomInk++;
        Assert.True(topInk > 300, $"Expected top row ink (icon + name), got {topInk}");
        Assert.True(bottomInk > 100, $"Expected bottom row ink (badge # + timestamp), got {bottomInk}");
    }

    [Fact]
    public void RaffleWinnerModel_RoundTripsJsonSnakeCase()
    {
        var id = Guid.NewGuid();
        var tid = Guid.NewGuid();
        var pid = Guid.NewGuid();
        var json = $$"""{"id":"{{id}}","tournament_id":"{{tid}}","winner_name":"Jane Doe","prize_name":"Vexilar FLX-28","participant_id":"{{pid}}","created_at":"2026-12-21T23:00:00Z"}""";
        var w = System.Text.Json.JsonSerializer.Deserialize<RaffleWinner>(json, Json.Options);
        Assert.NotNull(w);
        Assert.Equal(id, w!.Id);
        Assert.Equal(tid, w.TournamentId);
        Assert.Equal("Jane Doe", w.WinnerName);
        Assert.Equal("Vexilar FLX-28", w.PrizeName);
        Assert.Equal(pid, w.ParticipantId);
    }

    [Fact]
    public void ParticipantModel_DeserializesRaffleTickets()
    {
        var json = """{"id":"00000000-0000-0000-0000-000000000001","tournament_id":"00000000-0000-0000-0000-000000000002","participant_code":"2026_00026","display_name":"Liam Richter","raffle_tickets":7}""";
        var p = System.Text.Json.JsonSerializer.Deserialize<Participant>(json, Json.Options);
        Assert.NotNull(p);
        Assert.Equal(7, p!.RaffleTickets);
    }

    [Theory]
    [InlineData(1, 20)]
    [InlineData(2, 40)]
    [InlineData(3, 40)]
    [InlineData(4, 60)]
    [InlineData(6, 80)]
    [InlineData(7, 100)]
    [InlineData(10, 100)]
    [InlineData(11, 120)]
    [InlineData(13, 140)]
    [InlineData(20, 200)]
    [InlineData(5, 80)]
    [InlineData(9, 100)]
    [InlineData(23, 240)]
    public void RafflePricing_BundleMath(int q, int dollars) => Assert.Equal(dollars, RafflePricing.PriceDollars(q));

    [Fact]
    public void RafflePricing_NeverCostsMoreThanALargerBundle_AndFormatsDollars()
    {
        for (int q = 1; q <= 500; q++)
            for (int bigger = q + 1; bigger <= 500; bigger++)
                Assert.True(RafflePricing.PriceDollars(q) <= RafflePricing.PriceDollars(bigger), $"{q} costs more than {bigger}");
        Assert.Equal(0, RafflePricing.PriceDollars(0));
        Assert.Equal("$1,200", RafflePricing.Dollars(1200));
    }
}
