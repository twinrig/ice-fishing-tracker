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
    [InlineData("QL-1060N")]
    public void DieCutHeaderMatchesManual(string modelName)
    {
        var model = QlRaster.ResolveModel(modelName);
        var ticket = TicketData.TestTicket("A");
        var job = TicketPrinter.BuildJob(model, ticket, QlMedia.Dk11209);

        // Pin layout for 62×29 die-cut is the same as 62 mm continuous (manual tables).
        Assert.Equal(QlRaster.PrintableDots, 696);
        if (model.Name == "QL-800") Assert.Equal((12, 12, 90), (model.LeftPins, model.RightPins, model.BytesPerRow));
        else Assert.Equal((544, 56, 162), (model.LeftPins, model.RightPins, model.BytesPerRow));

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
    public void CompactTicketDimensionsAndQr()
    {
        var d = TicketData.From(
            new Catch { Id = Guid.Parse("abcdef12-0000-0000-0000-000000000000"), WeightLbs = 4.56m, TicketNo = 17, WeighedAt = DateTimeOffset.Parse("2026-02-07T15:00:00Z"), Station = "A" },
            new Participant { DisplayName = "Christopher Hammer", ParticipantCode = "2026_00042", AgeGroup = "Teenage 13 to 17" },
            new Species { Name = "Walleye" },
            new Tournament { Name = "Ice Fish Fest 2026" },
            "Chris", reprint: false);
        using var bmp = TicketRenderer.Render(d, QlMedia.Dk11209);
        Assert.Equal((732, 271), (bmp.Width, bmp.Height));
        var rows = TicketRenderer.ToPrintableRows(bmp);
        Assert.Equal(271, rows.Count);
        Assert.All(rows, r => Assert.Equal(696, r.Length));
        Assert.Contains(rows.SelectMany(r => r), ink => ink); // not a blank label

        var lum = new byte[bmp.Width * bmp.Height];
        for (int y = 0; y < bmp.Height; y++)
            for (int x = 0; x < bmp.Width; x++)
                lum[y * bmp.Width + x] = TicketRenderer.IsBlack(bmp.GetPixel(x, y)) ? (byte)0 : (byte)255;
        var src = new ZXing.RGBLuminanceSource(lum, bmp.Width, bmp.Height, ZXing.RGBLuminanceSource.BitmapFormat.Gray8);
        var qr = new ZXing.QrCode.QRCodeReader().decode(
            new ZXing.BinaryBitmap(new ZXing.Common.HybridBinarizer(src)),
            new Dictionary<ZXing.DecodeHintType, object> { [ZXing.DecodeHintType.TRY_HARDER] = true });
        Assert.Equal("ABCDEF12", qr?.Text);
    }
}
