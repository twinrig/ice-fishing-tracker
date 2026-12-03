using System.Buffers.Binary;
using IceFishWeighIn.Core;
using IceFishWeighIn.Core.Printing;
using SkiaSharp;

namespace IceFishWeighIn.Tests;

public class Dk11209Tests
{
    [Fact]
    public void FromPaperKeepsContinuousAsDefault()
    {
        Assert.Same(QlMedia.Continuous62, QlMedia.FromPaper(null));
        Assert.Same(QlMedia.Continuous62, QlMedia.FromPaper("letter"));
        Assert.Same(QlMedia.Continuous62, QlMedia.FromPaper("label"));
        Assert.Same(QlMedia.Continuous62, QlMedia.FromPaper(""));
        Assert.Same(QlMedia.Dk11209, QlMedia.FromPaper("dk11209"));
        Assert.Same(QlMedia.Dk11209, QlMedia.FromPaper("DK11209"));
        Assert.False(QlMedia.Continuous62.IsDieCut);
        Assert.True(QlMedia.Dk11209.IsDieCut);
    }

    [Fact]
    public void SettingsRoundTripPaper()
    {
        var dir = Path.Combine(Path.GetTempPath(), "ifw-paper-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        var path = Path.Combine(dir, "settings.json");
        new StationSettings { Paper = "dk11209", PrintMode = PrintMode.Direct, DirectModel = "QL-1060N" }.Save(path);
        var text = File.ReadAllText(path);
        Assert.Contains("\"paper\": \"dk11209\"", text);
        var s = StationSettings.Load(path);
        Assert.Equal("dk11209", s.Paper);
        Assert.Equal(QlMedia.Dk11209, QlMedia.FromPaper(s.Paper));
    }

    [Theory]
    [InlineData("QL-800")]
    [InlineData("QL-500")]
    [InlineData("QL-1060N")]
    public void DieCutHeaderMatchesManual(string modelName)
    {
        var model = QlRaster.ResolveModel(modelName);
        var ticket = TicketData.TestTicket("A");
        var job = TicketPrinter.BuildJob(model, ticket, QlMedia.Dk11209);

        // Pin layout for 62×29 die-cut is the same as 62 mm continuous (manual tables).
        Assert.Equal(QlRaster.PrintableDots, 696);
        if (model.Name is "QL-800" or "QL-500") Assert.Equal((12, 12, 90), (model.LeftPins, model.RightPins, model.BytesPerRow));
        else Assert.Equal((56, 544, 162), (model.LeftPins, model.RightPins, model.BytesPerRow));

        int p = job.AsSpan().IndexOf(new byte[] { 0x1B, 0x69, 0x7A });
        Assert.True(p >= 0);
        p += 3;
        byte n1 = job[p++];
        Assert.True((n1 & 0x02) != 0 && (n1 & 0x04) != 0 && (n1 & 0x08) != 0 && (n1 & 0x80) != 0, $"flags {n1:X2}");
        Assert.Equal(QlRaster.MediaTypeDieCut, job[p++]); // 0x0B
        Assert.Equal(62, job[p++]);                      // width mm (across the head)
        Assert.Equal(29, job[p++]);                      // length mm (feed)
        Assert.Equal((uint)271, BinaryPrimitives.ReadUInt32LittleEndian(job.AsSpan(p, 4)));
        p += 4;
        Assert.Equal(new byte[] { 0, 0 }, job[p..(p + 2)]); p += 2;
        Assert.Equal(new byte[] { 0x1B, 0x69, 0x4D, 0x40 }, job[p..(p + 4)]); p += 4; // auto cut
        Assert.Equal(new byte[] { 0x1B, 0x69, 0x41, 0x01 }, job[p..(p + 4)]); p += 4;
        Assert.Equal(new byte[] { 0x1B, 0x69, 0x4B, 0x08 }, job[p..(p + 4)]); p += 4; // cut at end, 300 dpi
        p = job.AsSpan().IndexOf(new byte[] { 0x1B, 0x69, 0x64 });
        Assert.True(p >= 0);
        Assert.Equal(0, BinaryPrimitives.ReadUInt16LittleEndian(job.AsSpan(p + 3, 2))); // die-cut feed margin is 0
        Assert.Equal(0x1A, job[^1]);
    }

    [Fact]
    public void DefaultBuildJobStillSendsContinuous62()
    {
        var job = QlRaster.BuildJob(QlRaster.QL800, [Enumerable.Repeat(true, QlRaster.PrintableDots).ToArray()]);
        int p = job.AsSpan().IndexOf(new byte[] { 0x1B, 0x69, 0x7A }) + 4;
        Assert.Equal(new byte[] { QlRaster.MediaTypeContinuous, 62, 0 }, job[p..(p + 3)]);
        int d = job.AsSpan().IndexOf(new byte[] { 0x1B, 0x69, 0x64 });
        Assert.Equal(QlRaster.FeedMarginDots, BinaryPrimitives.ReadUInt16LittleEndian(job.AsSpan(d + 3, 2)));
    }

    [Fact]
    public void DieCutJobPadsOrCropsTo271Rows()
    {
        var shortJob = QlRaster.BuildJob(QlRaster.QL800, [Enumerable.Repeat(true, 696).ToArray()], QlMedia.Dk11209);
        int p = shortJob.AsSpan().IndexOf(new byte[] { 0x1B, 0x69, 0x7A }) + 7;
        Assert.Equal((uint)271, BinaryPrimitives.ReadUInt32LittleEndian(shortJob.AsSpan(p, 4)));

        var longRows = Enumerable.Range(0, 400).Select(_ => new bool[696]).ToList();
        var longJob = QlRaster.BuildJob(QlRaster.QL1060N, longRows, QlMedia.Dk11209);
        p = longJob.AsSpan().IndexOf(new byte[] { 0x1B, 0x69, 0x7A }) + 7;
        Assert.Equal((uint)271, BinaryPrimitives.ReadUInt32LittleEndian(longJob.AsSpan(p, 4)));
    }

    [Fact]
    public void CompactTicketIsPortraitWithLogoAndReducedFields()
    {
        var d = SampleTicket();
        using var bmp = TicketRenderer.Render(d, QlMedia.Dk11209);
        Assert.Equal((271, 696), (bmp.Width, bmp.Height));
        var rows = TicketRenderer.ToPrintableRows(bmp);
        Assert.Equal(271, rows.Count);
        Assert.All(rows, r => Assert.Equal(696, r.Length));
        Assert.Contains(rows.SelectMany(r => r), ink => ink);

        // No QR (the compact ticket no longer encodes the ticket code).
        var lum = new byte[bmp.Width * bmp.Height];
        for (int y = 0; y < bmp.Height; y++)
            for (int x = 0; x < bmp.Width; x++)
                lum[y * bmp.Width + x] = TicketRenderer.IsBlack(bmp.GetPixel(x, y)) ? (byte)0 : (byte)255;
        var src = new ZXing.RGBLuminanceSource(lum, bmp.Width, bmp.Height, ZXing.RGBLuminanceSource.BitmapFormat.Gray8);
        var qr = new ZXing.QrCode.QRCodeReader().decode(
            new ZXing.BinaryBitmap(new ZXing.Common.HybridBinarizer(src)),
            new Dictionary<ZXing.DecodeHintType, object> { [ZXing.DecodeHintType.TRY_HARDER] = true });
        Assert.Null(qr);

        // As held (portrait) the logo is at the top; after the 90° CCW pack that is the left of the raster
        // (head axis), which is the top of the label when the 62 mm side is vertical.
        int topInk = 0, restInk = 0;
        for (int y = 0; y < 696; y++)
        for (int x = 0; x < 271; x++)
        {
            if (!TicketRenderer.IsBlack(bmp.GetPixel(x, y))) continue;
            if (y < 180) topInk++;
            else restInk++;
        }
        Assert.True(topInk > 200, $"expected the thresholded logo at the top of the portrait (ink={topInk})");
        Assert.True(restInk > 200, "expected the name / details stacked below the logo");

        int leftInk = 0, midInk = 0, rightInk = 0;
        for (int y = 0; y < 271; y++)
        for (int x = 0; x < 696; x++)
        {
            if (!rows[y][x]) continue;
            if (x < 230) leftInk++;
            else if (x > 450) rightInk++;
            else midInk++;
        }
        Assert.True(leftInk > 200, $"90° CCW should put the logo at raster x=0 (left/top), ink={leftInk}");
        Assert.True(midInk + rightInk > 200, "name / details should occupy the rest of the 62 mm axis");

        // Station, badge, weigher, ticket code, reprint mark, event name, and age group are omitted.
        using var same = TicketRenderer.Render(d with
        {
            EventName = "Other Derby", Code = "FFFFFFFF", Badge = "9999_99999",
            AgeGroup = "Adult", Station = "Z", Weigher = "Pat", Reprint = true,
        }, QlMedia.Dk11209);
        Assert.True(PixelsEqual(bmp, same));

        using var renamed = TicketRenderer.Render(d with { AnglerName = "Jessica Davis" }, QlMedia.Dk11209);
        using var reweighed = TicketRenderer.Render(d with { WeightLbs = 1.50m }, QlMedia.Dk11209);
        using var retimed = TicketRenderer.Render(d with { WeighedAt = d.WeighedAt.AddHours(2) }, QlMedia.Dk11209);
        using var renumbered = TicketRenderer.Render(d with { TicketNo = 21 }, QlMedia.Dk11209);
        using var respecied = TicketRenderer.Render(d with { Species = "Northern" }, QlMedia.Dk11209);
        Assert.False(PixelsEqual(bmp, renamed));
        Assert.False(PixelsEqual(bmp, reweighed));
        Assert.False(PixelsEqual(bmp, retimed));
        Assert.False(PixelsEqual(bmp, renumbered));
        Assert.False(PixelsEqual(bmp, respecied));

        // The render is the upright portrait (as held); ToPrintableRows maps it 90° CCW onto the raster.
        Assert.True(bmp.Height > bmp.Width);
    }

    static bool PixelsEqual(SKBitmap a, SKBitmap b)
    {
        if (a.Width != b.Width || a.Height != b.Height) return false;
        for (int y = 0; y < a.Height; y++)
            for (int x = 0; x < a.Width; x++)
                if (a.GetPixel(x, y) != b.GetPixel(x, y)) return false;
        return true;
    }

    static TicketData SampleTicket() => TicketData.From(
        new Catch { Id = Guid.Parse("abcdef12-0000-0000-0000-000000000000"), WeightLbs = 4.56m, TicketNo = 17, WeighedAt = DateTimeOffset.Parse("2026-02-07T15:00:00Z"), Station = "A" },
        new Participant { DisplayName = "Christopher Hammer", ParticipantCode = "2026_00042", AgeGroup = "Teenage 13 to 17" },
        new Species { Name = "Walleye" },
        new Tournament { Name = "Ice Fish Fest 2026" },
        "Chris", reprint: false);

    /// <summary>v0.2.1's printed DK-11209 label only showed a mirrored crop of the left ~271 dots
    /// (the print-area *length*), with the right ~65% blank. This locks that the job we send is a
    /// full 696×271 raster (the 271×696 portrait ticket rotated 90° CCW) — render → raster → decode
    /// must fill the head-axis width.</summary>
    [Theory]
    [InlineData("QL-800")]
    [InlineData("QL-500")]
    [InlineData("QL-1060N")]
    public void DieCutJobDecodesToFullWidth(string modelName)
    {
        var model = QlRaster.ResolveModel(modelName);
        var d = SampleTicket();
        using var bmp = TicketRenderer.Render(d, QlMedia.Dk11209);
        Assert.Equal((271, 696), (bmp.Width, bmp.Height));
        var source = TicketRenderer.ToPrintableRows(bmp);
        Assert.Equal(271, source.Count);
        var job = QlRaster.BuildJob(model, source, QlMedia.Dk11209);
        var decoded = QlRaster.DecodePrintableRows(model, job);
        Assert.Equal(271, decoded.Count);
        Assert.All(decoded, r => Assert.Equal(QlRaster.PrintableDots, r.Length));
        for (int y = 0; y < decoded.Count; y++)
            Assert.Equal(source[y], decoded[y]);

        int minX = QlRaster.PrintableDots, maxX = -1, ink = 0, inkRight = 0;
        for (int y = 0; y < decoded.Count; y++)
        for (int x = 0; x < QlRaster.PrintableDots; x++)
        {
            if (!decoded[y][x]) continue;
            ink++;
            if (x < minX) minX = x;
            if (x > maxX) maxX = x;
            if (x >= 348) inkRight++;
        }
        int width = maxX - minX + 1;
        Assert.True(ink > 0, "decoded raster is blank");
        Assert.True(width >= (int)(0.85 * QlRaster.PrintableDots),
            $"decoded ink only spans {width} of 696 dots (bbox {minX}-{maxX}); must fill the label width, not a left ~271-dot strip");
        Assert.True(maxX > 500 && inkRight > 0,
            $"content stops at x={maxX} (right-half ink={inkRight}); v0.2.1's misprint was clipped around x=271");

        // Layout is still a full-width landscape job (logo on the left, name/details to the right).
        // No QR on this ticket.
    }

    [Fact]
    public async Task BadgeCardsAreRefusedOnDieCut()
    {
        var printer = new TicketPrinter(() => new StationSettings
        {
            PrintMode = PrintMode.Direct, DirectModel = "QL-1060N",
            DirectTarget = "tcp://127.0.0.1:9100", Paper = "dk11209",
        });
        var ex = await Assert.ThrowsAsync<PrintException>(() => printer.PrintBitmapAsync(
            () => new SKBitmap(732, 1050), 350, "Badge"));
        Assert.False(ex.Sent);
        Assert.Contains("DK-11209", ex.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void Ql1060NDieCutJobBytesMatchSeriesManual()
    {
        // Brother QL-500…1060N raster command reference v6.00, command details + 3.1 print-data sequence.
        // Walk every header byte of a real QL-1060N DK-11209 job (not just the pin map).
        var job = TicketPrinter.BuildJob(QlRaster.QL1060N, TicketData.TestTicket("A"), QlMedia.Dk11209);
        var m = QlRaster.QL1060N;
        Assert.Equal(162, m.BytesPerRow);
        Assert.Equal(1296, m.RowPins);
        Assert.Equal(200, m.InvalidateBytes);
        Assert.Equal((56, 544), (m.LeftPins, m.RightPins));

        Assert.Equal(200 + 2 + 4 + 13 + 4 + 4 + 4 + 5 + 271 * (3 + 162) + 1, job.Length);
        Assert.All(job[..200], b => Assert.Equal(0, b)); // invalid command, 200 nulls (350 is QL-1050 only)
        int p = 200;
        Assert.Equal(new byte[] { 0x1B, 0x40 }, job[p..(p + 2)]); p += 2;                         // ESC @
        Assert.Equal(new byte[] { 0x1B, 0x69, 0x61, 0x01 }, job[p..(p + 4)]); p += 4;             // ESC i a 1
        Assert.Equal(new byte[] { 0x1B, 0x69, 0x7A }, job[p..(p + 3)]); p += 3;
        Assert.Equal(0xCE, job[p++]);                                                             // 0x80|0x40|0x08|0x04|0x02
        Assert.Equal(new byte[] { 0x0B, 62, 29 }, job[p..(p + 3)]); p += 3;
        Assert.Equal((uint)271, BinaryPrimitives.ReadUInt32LittleEndian(job.AsSpan(p, 4))); p += 4;
        Assert.Equal(new byte[] { 0, 0 }, job[p..(p + 2)]); p += 2;
        Assert.Equal(new byte[] { 0x1B, 0x69, 0x4D, 0x40 }, job[p..(p + 4)]); p += 4;             // auto cut
        Assert.Equal(new byte[] { 0x1B, 0x69, 0x41, 0x01 }, job[p..(p + 4)]); p += 4;             // cut every 1
        Assert.Equal(new byte[] { 0x1B, 0x69, 0x4B, 0x08 }, job[p..(p + 4)]); p += 4;             // cut at end, 300 dpi
        Assert.Equal(new byte[] { 0x1B, 0x69, 0x64, 0x00, 0x00 }, job[p..(p + 5)]); p += 5;       // die-cut margin 0
        Assert.NotEqual(0x4D, job[p]); // no M (compression) command; default after ESC @ is off
        for (int i = 0; i < 271; i++)
        {
            Assert.Equal(new byte[] { 0x67, 0x00, 162 }, job[p..(p + 3)]); p += 3;                 // g 0 0xA2, not 0x5A
            p += 162;
        }
        Assert.Equal(job.Length - 1, p);
        Assert.Equal(0x1A, job[p]); // print with feeding (last page)
    }

    [Fact]
    public void CalibrationPatternFillsPrintAreaAndHasCornerMarks()
    {
        using var bmp = TicketRenderer.RenderDk11209Calibration();
        Assert.Equal((696, 271), (bmp.Width, bmp.Height));
        var rows = TicketRenderer.ToPrintableRows(bmp);
        Assert.Equal(271, rows.Count);
        Assert.All(rows, r => Assert.Equal(696, r.Length));

        Assert.True(rows[0].All(x => x), "top border");
        Assert.True(rows[270].All(x => x), "bottom border");
        Assert.True(rows.All(r => r[0] && r[695]), "left and right borders");
        Assert.True(rows[0][0] && rows[270][695], "diagonal reaches both corners");

        // Ruler ticks at 0, 50, 100, ... along the top (already in the border at y=0; tick body at y=1).
        for (int x = 0; x < 696; x += 50)
            Assert.True(rows[1][x], $"missing ruler tick at x={x}");

        // "TOP-LEFT" lives in the upper-left; "BOTTOM-RIGHT" in the lower-right — not swapped.
        int leftInk = 0, rightInk = 0, topInk = 0, bottomInk = 0;
        for (int y = 20; y < 90; y++)
        for (int x = 10; x < 250; x++)
            if (rows[y][x]) topInk++;
        for (int y = 200; y < 268; y++)
        for (int x = 400; x < 690; x++)
            if (rows[y][x]) bottomInk++;
        for (int y = 0; y < 271; y++)
        for (int x = 0; x < 696; x++)
        {
            if (!rows[y][x]) continue;
            if (x < 348) leftInk++; else rightInk++;
        }
        Assert.True(topInk > 50, "TOP-LEFT text/arrow missing");
        Assert.True(bottomInk > 50, "BOTTOM-RIGHT text missing");
        Assert.True(leftInk > 0 && rightInk > 0 && rightInk > leftInk / 4,
            $"calibration must use both halves of the 696-dot width (left={leftInk}, right={rightInk})");

        var job = TicketPrinter.BuildCalibrationJob(QlRaster.QL1060N);
        int z = job.AsSpan().IndexOf(new byte[] { 0x1B, 0x69, 0x7A });
        Assert.Equal(new byte[] { 0x0B, 62, 29 }, job[(z + 4)..(z + 7)]);
        Assert.Equal((uint)271, BinaryPrimitives.ReadUInt32LittleEndian(job.AsSpan(z + 7, 4)));
        var decoded = QlRaster.DecodePrintableRows(QlRaster.QL1060N, job);
        Assert.Equal(271, decoded.Count);
        Assert.Equal(rows, decoded);
    }

    [Fact]
    public async Task CalibrationRequiresDirectMode()
    {
        var printer = new TicketPrinter(() => new StationSettings { PrintMode = PrintMode.Windows, Printer = "X", Paper = "dk11209" });
        var ex = await Assert.ThrowsAsync<PrintException>(() => printer.PrintCalibrationAsync());
        Assert.False(ex.Sent);
        Assert.Contains("Direct", ex.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void V022PackingOverlapsPhysicalWindowInFirst208Dots()
    {
        // Hypothesis confirmed by the v0.2.2 calibration photo: the 62 mm media on this 1296-pin
        // QL-1060N sits at pins 56..751, not 544..1239. Packing at the official 544 (v0.2.1/v0.2.2)
        // leaves only pins 544..751 on the label = 208 dots, the left of our 696-dot image, at the
        // right-hand end of the label, with no extra horizontal mirror (ruler 0 inward, 200 at the end).
        const int physicalLeft = 56, physicalRight = 751, oldLeft = 544;
        var pack = new QlPack(oldLeft, Mirror: false);
        var print = new bool[696];
        for (int i = 0; i < 696; i++) print[i] = i % 17 == 0; // unique sequence
        var line = QlRaster.PackRow(QlRaster.QL1060N, print, pack);

        bool Bit(int pin) => (line[pin / 8] & (0x80 >> (pin % 8))) != 0;
        int visible = 0;
        int first = -1, last = -1;
        for (int pin = physicalLeft; pin <= physicalRight; pin++)
        {
            if (!Bit(pin)) continue;
            visible++;
            if (first < 0) first = pin;
            last = pin;
        }
        Assert.Equal(oldLeft, first); // first visible image pin is 544
        Assert.True(last <= physicalRight);
        int overlap = physicalRight - oldLeft + 1;
        Assert.Equal(208, overlap);
        // Those 208 pins are image[0..207] unmirrored.
        for (int i = 0; i < overlap; i++)
            Assert.Equal(print[i], Bit(oldLeft + i));
        // Past the physical window our leftover image pins are off the label.
        Assert.True(Bit(oldLeft + overlap) == print[overlap] || oldLeft + overlap > physicalRight);
        Assert.Equal(print.Take(overlap).Count(b => b), visible);
    }

    [Fact]
    public void Default1060NPackingFillsThePhysical62mmWindow()
    {
        var print = new bool[696];
        print[0] = print[207] = print[208] = print[695] = true;
        var line = QlRaster.PackRow(QlRaster.QL1060N, print); // default 56, mirror on
        bool Bit(int pin) => (line[pin / 8] & (0x80 >> (pin % 8))) != 0;
        // Row is reversed in the 56..751 window: image[0] lands at pin 751, image[695] at pin 56.
        Assert.True(Bit(56 + 695) && Bit(56 + 695 - 207) && Bit(56 + 695 - 208) && Bit(56));
        Assert.False(Bit(55));
        Assert.False(Bit(56 + 696)); // pin 752 is the first past the 62 mm window
        Assert.Equal(751, 56 + 695);
        Assert.Equal(
            QlRaster.PackRow(QlRaster.QL1060N, print, new QlPack(56, Mirror: true)),
            line);
    }

    [Fact]
    public void PackMirrorAndSettingsOverrideRoundTrip()
    {
        var print = new bool[696];
        print[0] = true; // only the first printable dot
        var mirrored = QlRaster.PackRow(QlRaster.QL1060N, print, new QlPack(56, Mirror: true));
        bool Bit(byte[] line, int pin) => (line[pin / 8] & (0x80 >> (pin % 8))) != 0;
        Assert.False(Bit(mirrored, 56));          // left edge is image[695], white
        Assert.True(Bit(mirrored, 56 + 695));    // right edge is image[0]

        var s = new StationSettings { Ql1060nLeftPins = 544, Ql1060nMirror = false };
        Assert.Equal(544, QlPack.For(QlRaster.QL1060N, s).ResolveLeft(QlRaster.QL1060N));
        Assert.False(QlPack.For(QlRaster.QL1060N, s).ResolveMirror(QlRaster.QL1060N));
        Assert.Equal(QlPack.Default, QlPack.For(QlRaster.QL800, s)); // 800 ignores these
        Assert.Equal(QlPack.Default, QlPack.For(QlRaster.QL500, s)); // 500 ignores these, keeps model mirror
        Assert.True(QlPack.For(QlRaster.QL500, s).ResolveMirror(QlRaster.QL500));
        // A fresh settings object (and a settings.json that lacks the keys) gets 56 + mirror on.
        var fresh = QlPack.For(QlRaster.QL1060N, new StationSettings());
        Assert.Equal(56, fresh.ResolveLeft(QlRaster.QL1060N));
        Assert.True(fresh.ResolveMirror(QlRaster.QL1060N));
        Assert.True(new StationSettings().Ql1060nMirror);

        var dir = Path.Combine(Path.GetTempPath(), "ifw-pack-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        var path = Path.Combine(dir, "settings.json");
        new StationSettings { Ql1060nLeftPins = 56, Ql1060nMirror = true, PrintMode = PrintMode.Direct, DirectModel = "QL-1060N" }.Save(path);
        var text = File.ReadAllText(path);
        Assert.Contains("\"ql1060n_left_pins\": 56", text);
        Assert.Contains("\"ql1060n_mirror\": true", text);
        var loaded = StationSettings.Load(path);
        Assert.Equal(56, loaded.Ql1060nLeftPins);
        Assert.True(loaded.Ql1060nMirror);

        var missingPath = Path.Combine(dir, "missing-keys.json");
        File.WriteAllText(missingPath, "{ \"print_mode\": \"direct\", \"direct_model\": \"QL-1060N\" }");
        var missing = StationSettings.Load(missingPath);
        Assert.Null(missing.Ql1060nLeftPins);
        Assert.True(missing.Ql1060nMirror);
        var fromMissing = QlPack.For(QlRaster.QL1060N, missing);
        Assert.Equal(56, fromMissing.ResolveLeft(QlRaster.QL1060N));
        Assert.True(fromMissing.ResolveMirror(QlRaster.QL1060N));

        // QL-800 packing is unchanged and never mirrored, even if 1060N settings say otherwise.
        var eight = new bool[696];
        eight[0] = true;
        var eightLine = QlRaster.PackRow(QlRaster.QL800, eight, QlPack.For(QlRaster.QL800, new StationSettings { Ql1060nMirror = true }));
        bool EightBit(int pin) => (eightLine[pin / 8] & (0x80 >> (pin % 8))) != 0;
        Assert.True(EightBit(12));
        Assert.False(EightBit(12 + 695));
    }
}
