using IceFishWeighIn.Core;
using IceFishWeighIn.Core.Printing;
using SkiaSharp;

namespace IceFishWeighIn.Tests;

/// <summary>Issue "weight ticket 1": the weigh ticket shows the angler's full badge code (2026_00042)
/// instead of the weigh ticket #.</summary>
public class WeighTicketAnglerNumberTests
{
    static TicketData Sample(string badge = "2026_00042", int? no = 17) => TicketData.From(
        new Catch { Id = Guid.Parse("abcdef12-0000-0000-0000-000000000000"), WeightLbs = 4.35m, TicketNo = no, WeighedAt = DateTimeOffset.Parse("2026-02-07T19:42:00Z"), Station = "1" },
        new Participant { DisplayName = "Jane Sample", ParticipantCode = badge, AgeGroup = "Adult" },
        new Species { Name = "Walleye" }, new Tournament { Name = "Sample Derby" }, "Pat", reprint: false);

    static bool Same(SKBitmap a, SKBitmap b)
    {
        if (a.Width != b.Width || a.Height != b.Height) return false;
        for (int y = 0; y < a.Height; y++)
            for (int x = 0; x < a.Width; x++)
                if (a.GetPixel(x, y) != b.GetPixel(x, y)) return false;
        return true;
    }

    [Theory]
    [InlineData("dk11209")]
    [InlineData("label")]
    public void TicketNumberDoesNotChangeTheWeighTicket(string paper)
    {
        var media = QlMedia.FromPaper(paper);
        using var a = TicketRenderer.Render(Sample(no: 17), media);
        using var b = TicketRenderer.Render(Sample(no: 987) with { Code = "FFFFFFFF" }, media);
        using var c = TicketRenderer.Render(Sample(no: null), media);
        Assert.True(Same(a, b), "changing the weigh ticket # / code must not change the printed ticket");
        Assert.True(Same(a, c), "a pending ticket # must not change the printed ticket");
    }

    [Theory]
    [InlineData("dk11209")]
    [InlineData("label")]
    public void AnglerBadgeCodeIsPrinted(string paper)
    {
        var media = QlMedia.FromPaper(paper);
        using var a = TicketRenderer.Render(Sample("2026_00042"), media);
        using var b = TicketRenderer.Render(Sample("2026_00043"), media);
        Assert.False(Same(a, b), "the angler badge code must appear on the weigh ticket");
    }

    [Fact]
    public void PortraitDk11209Stays29By62Upright()
    {
        using var bmp = TicketRenderer.Render(Sample(), QlMedia.Dk11209);
        Assert.Equal((271, 696), (bmp.Width, bmp.Height));
        Assert.True(bmp.Height > bmp.Width);
        var rows = TicketRenderer.ToPrintableRows(bmp);
        Assert.Equal(271, rows.Count);
        Assert.All(rows, r => Assert.Equal(696, r.Length));
    }

    [Fact]
    public void UnderscoreInBadgeCodeIsSolidBlackOnPortraitTicket()
    {
        using var bmp = TicketRenderer.RenderDk11209(Sample());
        bool Ink(int x, int y) => TicketRenderer.IsBlack(bmp.GetPixel(x, y));
        bool RowInk(int y) => Enumerable.Range(0, bmp.Width).Any(x => Ink(x, y));
        // Bands of ink top→bottom: logo, name lines, species, weight, badge code, time. Badge code = second from bottom.
        var bands = new List<(int Top, int Bottom)>();
        int? start = null;
        for (int y = 0; y <= bmp.Height; y++)
        {
            bool ink = y < bmp.Height && RowInk(y);
            if (ink && start == null) start = y;
            if (!ink && start != null) { bands.Add((start.Value, y - 1)); start = null; }
        }
        Assert.True(bands.Count >= 5, $"bands: {bands.Count}");
        var (top, bottom) = bands[^2];
        int half = top + (bottom - top) / 2;
        // Gaps between glyphs in the upper half; the widest inner gap is the "_".
        var gaps = new List<(int A, int B)>();
        int? g = null;
        for (int x = 0; x <= bmp.Width; x++)
        {
            bool ink = x < bmp.Width && Enumerable.Range(top, half - top).Any(y => Ink(x, y));
            if (!ink && g == null) g = x;
            if (ink && g != null) { gaps.Add((g.Value, x - 1)); g = null; }
        }
        int x0 = Enumerable.Range(0, bmp.Width).First(x => Enumerable.Range(top, bottom - top + 1).Any(y => Ink(x, y)));
        int x1 = Enumerable.Range(0, bmp.Width).Last(x => Enumerable.Range(top, bottom - top + 1).Any(y => Ink(x, y)));
        var gap = gaps.Where(q => q.A > x0 && q.B < x1).OrderByDescending(q => q.B - q.A).First();
        int xm = (gap.A + gap.B) / 2;
        var blackRows = Enumerable.Range(top, bottom - top + 1).Where(y => Ink(xm, y)).ToList();
        Assert.True(blackRows.Count >= 3, $"underscore is only {blackRows.Count} black rows thick");
        Assert.True(blackRows[^1] >= bottom - 3, "underscore should sit on the baseline");
        // Not faint: every pixel across the middle of the bar is solid black.
        // Solid, not faint: the core of the bar (away from its anti-aliased ends) is solid black.
        int core = Math.Max(1, (gap.B - gap.A + 1) / 4);
        foreach (int y in blackRows)
            for (int x = gap.A + core; x <= gap.B - core; x++)
                Assert.True(bmp.GetPixel(x, y).Red < 64, $"underscore pixel ({x},{y}) is not solid black");
    }
}
