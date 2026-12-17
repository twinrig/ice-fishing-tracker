using IceFishWeighIn.Core;
using IceFishWeighIn.Core.Printing;
using SkiaSharp;

namespace IceFishWeighIn.Tests;

/// <summary>62 × 29 mm angler ticket: name, # and a Code 128 barcode only (no QR).</summary>
public class AnglerTicketTests
{
    static BadgeData Sample(string name = "Jane Sample", string code = "2027_00042") =>
        BadgeData.From(new Participant { DisplayName = name, ParticipantCode = code, AgeGroup = "Kids 12 & Under", Age = 9, HoleTickets = 2 },
            new Tournament { Name = "Sample Derby" });

    [Theory]
    [InlineData("2027_00042", "2027_00042")]
    [InlineData("2027_01234", "2027_01234")]
    [InlineData("2026_00007", "2026_00007")]
    [InlineData(" 2026_00088 ", "2026_00088")]
    [InlineData("", "pending")]
    public void NumberTextIsFullBadgeCode(string code, string want) =>
        Assert.Equal(want, new BadgeData { Code = code }.NumberText);

    [Fact]
    public void SizeIsLandscape62By29()
    {
        using var p = BadgeRenderer.Render(Sample());
        Assert.Equal((696, 271), (p.Width, p.Height));
        Assert.True(p.Width > p.Height);
        using var label = BadgeRenderer.RenderLabel(Sample());
        Assert.Equal((732, 343), (label.Width, label.Height)); // 62 × 29 mm at 300 dpi
        Assert.Equal(114, BadgeRenderer.HeightHundredths);
    }

    [Theory]
    [InlineData("2027_00042")]
    [InlineData("2027_01234")]
    [InlineData("2026_00001")]
    public void BarcodeDecodesToFullBadgeNumberAndLookupFindsIt(string code)
    {
        using var bmp = BadgeRenderer.Render(Sample(code: code));
        Assert.Equal(code, V02Tests.DecodeCode128(bmp));
        // The weigh-in lookup normalizes the scanned text to the stored badge number.
        Assert.Equal(code, Codes.NormalizeParticipantCode(int.Parse(code[..4]), V02Tests.DecodeCode128(bmp)));
    }

    [Fact]
    public void NoQrCodeOnTheTicket()
    {
        using var bmp = BadgeRenderer.Render(Sample());
        var lum = new byte[bmp.Width * bmp.Height];
        for (int y = 0; y < bmp.Height; y++) for (int x = 0; x < bmp.Width; x++) lum[y * bmp.Width + x] = TicketRenderer.IsBlack(bmp.GetPixel(x, y)) ? (byte)0 : (byte)255;
        var src = new ZXing.RGBLuminanceSource(lum, bmp.Width, bmp.Height, ZXing.RGBLuminanceSource.BitmapFormat.Gray8);
        var hints = new Dictionary<ZXing.DecodeHintType, object> { [ZXing.DecodeHintType.TRY_HARDER] = true };
        ZXing.Result? qr = null;
        try { qr = new ZXing.MultiFormatReader().decode(new ZXing.BinaryBitmap(new ZXing.Common.HybridBinarizer(src)),
            new Dictionary<ZXing.DecodeHintType, object> { [ZXing.DecodeHintType.TRY_HARDER] = true, [ZXing.DecodeHintType.POSSIBLE_FORMATS] = new List<ZXing.BarcodeFormat> { ZXing.BarcodeFormat.QR_CODE } }); }
        catch (ZXing.ReaderException) { }
        Assert.Null(qr);
    }

    [Fact]
    public void BarcodeHasWholeDotModulesAndTenModuleQuietZones()
    {
        using var bmp = BadgeRenderer.Render(Sample());
        // Find the barcode band: rows whose ink spans more than half the width (text lines are narrower).
        int Span(int y) { int a = -1, b = -1; for (int x = 0; x < bmp.Width; x++) if (TicketRenderer.IsBlack(bmp.GetPixel(x, y))) { if (a < 0) a = x; b = x; } return a < 0 ? 0 : b - a + 1; }
        var band = Enumerable.Range(0, bmp.Height).Where(y => Span(y) > bmp.Width * 0.65).ToList();
        Assert.NotEmpty(band);
        int top = band[0], bottom = band[^1];
        Assert.Equal(bottom - top + 1, band.Count); // one contiguous band
        Assert.True(bottom - top + 1 >= 100, $"bars {bottom - top + 1} dots tall"); // ~8.5 mm
        int mid = (top + bottom) / 2;
        int first = -1, last = -1;
        for (int x = 0; x < bmp.Width; x++) if (TicketRenderer.IsBlack(bmp.GetPixel(x, mid))) { if (first < 0) first = x; last = x; }
        var sym = BadgeRenderer.Code128("2027_00042");
        int module = BadgeRenderer.ModuleWidth(sym.Width, 676);
        Assert.True(module >= 3, $"module {module}");
        Assert.Equal(sym.Width * module, last - first + 1);
        Assert.True(first >= BadgeRenderer.QuietModules * module, $"left quiet {first}");
        Assert.True(bmp.Width - 1 - last >= BadgeRenderer.QuietModules * module, $"right quiet {bmp.Width - 1 - last}");
        // Every run of bars/spaces is a whole number of modules.
        int run = 0; bool prev = TicketRenderer.IsBlack(bmp.GetPixel(first, mid));
        for (int x = first; x <= last + 1; x++)
        {
            bool b = x <= last && TicketRenderer.IsBlack(bmp.GetPixel(x, mid));
            if (b == prev) { run++; continue; }
            Assert.Equal(0, run % module);
            run = 1; prev = b;
        }
    }

    [Fact]
    public void ContentStaysInsideThePrintableArea()
    {
        using var bmp = BadgeRenderer.Render(Sample("Bartholomew Featherstonehaugh-Montgomery", "2027_01234"));
        for (int y = 0; y < bmp.Height; y++)
            for (int x = 0; x < bmp.Width; x++)
                if ((x < 4 || x >= bmp.Width - 4 || y < 3 || y >= bmp.Height - 3) && TicketRenderer.IsBlack(bmp.GetPixel(x, y)))
                    Assert.Fail($"ink at edge ({x},{y})");
    }

    [Theory]
    [InlineData("QL-800")]
    [InlineData("QL-500")]
    [InlineData("QL-1060N")]
    public void DieCutJobIsDk11209AndNotRotated(string modelName)
    {
        var model = QlRaster.ResolveModel(modelName);
        var pack = new QlPack(model.Name == "QL-1060N" ? 56 : null, null);
        var d = Sample();
        var job = TicketPrinter.BuildAnglerTicketJob(model, d, QlMedia.Dk11209, pack);
        int p = job.AsSpan().IndexOf(new byte[] { 0x1B, 0x69, 0x7A });
        Assert.Equal(QlRaster.MediaTypeDieCut, job[p + 4]);
        Assert.Equal(62, job[p + 5]);
        Assert.Equal(29, job[p + 6]);
        Assert.Equal(271u, System.Buffers.Binary.BinaryPrimitives.ReadUInt32LittleEndian(job.AsSpan(p + 7, 4)));

        // Decoded rows equal the landscape image as drawn (no rotation), through the model's pin map / mirror.
        var rows = QlRaster.DecodePrintableRows(model, job, pack);
        Assert.Equal(271, rows.Count);
        using var bmp = BadgeRenderer.Render(d);
        for (int y = 0; y < 271; y++)
            for (int x = 0; x < 696; x++)
                Assert.True(rows[y][x] == TicketRenderer.IsBlack(bmp.GetPixel(x, y)), $"{modelName} ({x},{y})");
    }

    [Fact]
    public void ContinuousJobIsUnchangedMediaWith271Rows()
    {
        var job = TicketPrinter.BuildAnglerTicketJob(QlRaster.QL800, Sample());
        int p = job.AsSpan().IndexOf(new byte[] { 0x1B, 0x69, 0x7A });
        Assert.Equal(QlRaster.MediaTypeContinuous, job[p + 4]);
        Assert.Equal(271, QlRaster.DecodePrintableRows(QlRaster.QL800, job).Count);
    }

    [Fact]
    public async Task AnglerTicketPrintsOnDieCutNow()
    {
        // Unreachable address: the job is built and sending fails, but it is no longer refused up front.
        var printer = new TicketPrinter(() => new StationSettings
        {
            PrintMode = PrintMode.Direct, DirectModel = "QL-1060N", DirectTarget = "tcp://127.0.0.1:9", Paper = "dk11209",
        });
        var ex = await Assert.ThrowsAsync<PrintException>(() => printer.PrintAnglerTicketAsync(Sample()));
        Assert.DoesNotContain("need 62 mm continuous", ex.Message);
    }

    [Fact]
    public void WeighTicketRasterIsUnchangedShape()
    {
        using var portrait = TicketRenderer.Render(TicketData.TestTicket("A"), QlMedia.Dk11209);
        Assert.Equal((271, 696), (portrait.Width, portrait.Height));
        Assert.Equal(271, TicketRenderer.ToPrintableRows(portrait).Count);
    }

    static readonly Tournament TT = new()
    {
        Name = "Sample Derby", AgeGroups = ["Kids 12 & Under", "Teenage 13 to 17"],
    };

    [Fact]
    public void GroupLineShowsDivisionAndHoles()
    {
        Assert.Equal("Kids 12 & Under · 2 Holes", BadgeData.GroupText(new Participant { AgeGroup = "Kids 12 & Under", Age = 9, HoleTickets = 2 }, TT));
        Assert.Equal("Teenage 13 to 17 · 1 Hole", BadgeData.GroupText(new Participant { AgeGroup = "Teenage 13 to 17", Age = 15, HoleTickets = 1 }, TT));
        Assert.Equal("Kids 12 & Under", BadgeData.GroupText(new Participant { AgeGroup = "Kids 12 & Under", Age = 9 }, TT));
        Assert.Equal("2 Holes", BadgeData.GroupText(new Participant { HoleTickets = 2 }, TT)); // age missing: holes only, no separator
        Assert.Equal("", BadgeData.GroupText(new Participant(), TT));
        Assert.Equal("Kids 12 & Under · 2 Holes", Sample().GroupLine);
    }

    [Fact]
    public void AdultShowsAdultWhenTournamentRangesSaySo()
    {
        var t = new Tournament { Name = "Sample Derby", AgeGroups = ["Kids 12 & Under"],
            AgeGroupRanges = new Dictionary<string, DivisionRange> { ["Kids 12 & Under"] = new() { Min = 0, Max = 12 } } };
        Assert.Equal("Adult · 1 Hole", BadgeData.GroupText(new Participant { Age = 40, HoleTickets = 1 }, t));
    }

    [Fact]
    public void LayoutOrderIsNameGroupBarcodeNumber()
    {
        using var bmp = BadgeRenderer.Render(Sample());
        // Row bands with ink, separated by blank rows.
        var bands = new List<(int Top, int Bottom)>();
        bool inBand = false;
        for (int y = 0; y < bmp.Height; y++)
        {
            bool ink = false;
            for (int x = 0; x < bmp.Width && !ink; x++) ink = TicketRenderer.IsBlack(bmp.GetPixel(x, y));
            if (ink && !inBand) bands.Add((y, y));
            else if (ink) bands[^1] = (bands[^1].Top, y);
            inBand = ink;
        }
        Assert.Equal(4, bands.Count); // name, group line, barcode, #
        int Span(int y) { int a = -1, b = -1; for (int x = 0; x < bmp.Width; x++) if (TicketRenderer.IsBlack(bmp.GetPixel(x, y))) { if (a < 0) a = x; b = x; } return a < 0 ? 0 : b - a + 1; }
        var bar = bands[2];
        Assert.True(bar.Bottom - bar.Top + 1 >= 90, "barcode is the tall band");
        Assert.True(Span((bar.Top + bar.Bottom) / 2) > bmp.Width / 2);
        int numH = bands[3].Bottom - bands[3].Top + 1;
        int nameH = bands[0].Bottom - bands[0].Top + 1;
        Assert.True(numH < nameH * 0.75, $"# height {numH} vs name {nameH}"); // # is small
        Assert.True(bands[3].Top > bar.Bottom);   // # under the barcode
        Assert.True(bands[1].Top > bands[0].Bottom && bands[1].Bottom < bar.Top); // group between name and barcode
    }

    [Theory]
    [InlineData("Jane Sample", "Kids 12 & Under", 2)]
    [InlineData("Jane Sample", null, 0)]
    [InlineData("Bartholomew Featherstonehaugh-Montgomery", "Teenage 13 to 17", 1)]
    public void UnderscoreInBadgeCodeIsSolidBlackAndNotClipped(string name, string? group, int holes)
    {
        var d = BadgeData.From(new Participant { DisplayName = name, ParticipantCode = "2026_00042", AgeGroup = group, Age = 9, HoleTickets = holes == 0 ? null : holes }, TT);
        using var bmp = BadgeRenderer.Render(d);
        // Number band = last band of inked rows.
        bool Ink(int x, int y) => TicketRenderer.IsBlack(bmp.GetPixel(x, y));
        bool RowInk(int y) => Enumerable.Range(0, bmp.Width).Any(x => Ink(x, y));
        int bottom = bmp.Height - 1;
        while (bottom > 0 && !RowInk(bottom)) bottom--;
        int top = bottom;
        while (top > 0 && RowInk(top - 1)) top--;
        // Widest gap between glyphs in the upper half of the digits is where "_" sits.
        int half = top + (bottom - top) / 2;
        var gaps = new List<(int A, int B)>();
        int? start = null;
        for (int x = 0; x <= bmp.Width; x++)
        {
            bool ink = x < bmp.Width && Enumerable.Range(top, half - top).Any(y => Ink(x, y));
            if (!ink && start == null) start = x;
            if (ink && start != null) { gaps.Add((start.Value, x - 1)); start = null; }
        }
        int x0 = Enumerable.Range(0, bmp.Width).First(x => Enumerable.Range(top, bottom - top + 1).Any(y => Ink(x, y)));
        int x1 = Enumerable.Range(0, bmp.Width).Last(x => Enumerable.Range(top, bottom - top + 1).Any(y => Ink(x, y)));
        var gap = gaps.Where(g => g.A > x0 && g.B < x1).OrderByDescending(g => g.B - g.A).First();
        // Count fully black rows across the middle of the gap.
        int xm = (gap.A + gap.B) / 2;
        var blackRows = Enumerable.Range(top, bmp.Height - top).Where(y => Ink(xm, y)).ToList();
        Assert.True(blackRows.Count >= 3, $"underscore is {blackRows.Count} black rows thick");
        Assert.True(blackRows[^1] <= bmp.Height - 2, $"underscore reaches row {blackRows[^1]} of {bmp.Height}");
        foreach (int y in blackRows)
            for (int x = gap.A + 3; x <= gap.B - 3; x++)
                Assert.True(bmp.GetPixel(x, y).Red < 40, $"underscore pixel ({x},{y}) is gray");
        // The bar sits on the baseline: its bottom is within a dot of the digits' bottom.
        int digitBottom = Enumerable.Range(top, bottom - top + 1).Last(y => Ink(x0 + 2, y) || Ink(x1 - 2, y));
        Assert.True(Math.Abs(blackRows[^1] - digitBottom) <= 2, $"underscore bottom {blackRows[^1]}, digits bottom {digitBottom}");
    }
}
