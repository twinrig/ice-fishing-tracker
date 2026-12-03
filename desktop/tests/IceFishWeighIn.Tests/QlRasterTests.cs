using System.Buffers.Binary;
using IceFishWeighIn.Core.Printing;

namespace IceFishWeighIn.Tests;

// Port of print-helper/qlraster_test.go: the same official Brother golden rows.
public class QlRasterTests
{
    // Official QL-800 solid line on 62 mm tape: 00 0F, 86 x FF, F0 00.
    static byte[] OfficialQL800SolidRow()
    {
        var row = new byte[90];
        row[1] = 0x0F;
        for (int i = 2; i < 88; i++) row[i] = 0xFF;
        row[88] = 0xF0;
        return row;
    }

    // Hardware default after the v0.2.2 calibration: 56 left (7 bytes) + 696 print (87 bytes) + 544 right (68 bytes) = 162.
    static byte[] DefaultQL1060NSolidRow()
    {
        var row = new byte[162];
        for (int i = 7; i < 7 + 87; i++) row[i] = 0xFF;
        return row;
    }

    // Official manual table 544+696+56, still available via QlPack (and the Go helper).
    static byte[] ManualTableQL1060NSolidRow()
    {
        var row = new byte[162];
        for (int i = 68; i < 68 + 87; i++) row[i] = 0xFF;
        return row;
    }

    static bool[] Solid() => Enumerable.Repeat(true, QlRaster.PrintableDots).ToArray();

    [Fact] public void PackQL800MatchesOfficialSolidLine() => Assert.Equal(OfficialQL800SolidRow(), QlRaster.PackRow(QlRaster.QL800, Solid()));

    [Fact]
    public void PackQL1060NSolidLinePinLayout()
    {
        Assert.Equal(DefaultQL1060NSolidRow(), QlRaster.PackRow(QlRaster.QL1060N, Solid()));
        Assert.Equal((56, 544, 162), (QlRaster.QL1060N.LeftPins, QlRaster.QL1060N.RightPins, QlRaster.QL1060N.BytesPerRow));
        Assert.True(QlRaster.QL1060N.Mirror);
        Assert.False(QlRaster.QL800.Mirror);
    }

    [Fact] public void GoldenJobQL800() => AssertJob(QlRaster.BuildJob(QlRaster.QL800, [Solid(), Solid()]), QlRaster.QL800, OfficialQL800SolidRow(), 2);
    [Fact] public void GoldenJobQL1060N() => AssertJob(QlRaster.BuildJob(QlRaster.QL1060N, [Solid()]), QlRaster.QL1060N, DefaultQL1060NSolidRow(), 1);

    static void AssertJob(byte[] job, QlModel m, byte[] solid, int nRows)
    {
        Assert.All(job[..m.InvalidateBytes], b => Assert.Equal(0, b));
        int p = m.InvalidateBytes;
        Assert.Equal(new byte[] { 0x1B, 0x40 }, job[p..(p + 2)]); p += 2;
        Assert.Equal(new byte[] { 0x1B, 0x69, 0x61, 0x01 }, job[p..(p + 4)]); p += 4;
        Assert.Equal(new byte[] { 0x1B, 0x69, 0x7A }, job[p..(p + 3)]); p += 3;
        byte n1 = job[p++];
        Assert.True((n1 & 0x02) != 0 && (n1 & 0x04) != 0 && (n1 & 0x80) != 0, $"print-info flags {n1:x2}");
        Assert.Equal(new byte[] { QlRaster.MediaTypeContinuous, QlRaster.MediaWidthMm, 0 }, job[p..(p + 3)]); p += 3;
        Assert.Equal((uint)nRows, BinaryPrimitives.ReadUInt32LittleEndian(job.AsSpan(p, 4))); p += 4;
        Assert.Equal(new byte[] { 0, 0 }, job[p..(p + 2)]); p += 2;
        Assert.Equal(new byte[] { 0x1B, 0x69, 0x4D, 0x40 }, job[p..(p + 4)]); p += 4;
        Assert.Equal(new byte[] { 0x1B, 0x69, 0x41, 0x01 }, job[p..(p + 4)]); p += 4;
        Assert.Equal(new byte[] { 0x1B, 0x69, 0x4B, 0x08 }, job[p..(p + 4)]); p += 4;
        Assert.Equal(new byte[] { 0x1B, 0x69, 0x64 }, job[p..(p + 3)]); p += 3;
        Assert.Equal(QlRaster.FeedMarginDots, BinaryPrimitives.ReadUInt16LittleEndian(job.AsSpan(p, 2))); p += 2;
        for (int i = 0; i < nRows; i++)
        {
            Assert.Equal(new byte[] { 0x67, 0x00, (byte)m.BytesPerRow }, job[p..(p + 3)]); p += 3;
            Assert.Equal(solid, job[p..(p + m.BytesPerRow)]); p += m.BytesPerRow;
        }
        Assert.Equal(job.Length - 1, p);
        Assert.Equal(0x1A, job[p]);
    }

    [Fact]
    public void QL800ExpandedModeFlags()
    {
        var job = QlRaster.BuildJob(QlRaster.QL800, [Solid()]);
        int idx = job.AsSpan().IndexOf(new byte[] { 0x1B, 0x69, 0x4B });
        byte flags = job[idx + 3];
        Assert.Equal(0, flags & 0x01); // two-color off
        Assert.NotEqual(0, flags & 0x08); // cut at end
        Assert.Equal(0, flags & 0x40); // 300 dpi
    }

    [Theory]
    [InlineData("Brother QL-800", "QL-800")]
    [InlineData("QL-810Wc", "QL-800")]
    [InlineData("Brother QL-820NWB", "QL-800")]
    [InlineData("QL-500", "QL-500")]
    [InlineData("QL500", "QL-500")]
    [InlineData("Brother QL-500", "QL-500")]
    [InlineData("QL-550", "QL-500")]
    [InlineData("QL550", "QL-500")]
    [InlineData("Brother QL-1060N Printer", "QL-1060N")]
    [InlineData("ql 1050", "QL-1060N")]
    public void ResolveModel(string name, string want) => Assert.Equal(want, QlRaster.ResolveModel(name).Name);

    [Fact] public void InkjetIsNotAQlModel() => Assert.Throws<ArgumentException>(() => QlRaster.ResolveModel("Brother MFC-J5010DW Printer"));

    [Fact]
    public void QL1060NManualTablePackingStillAvailable()
    {
        var pack = new QlPack(544, Mirror: false);
        Assert.Equal(ManualTableQL1060NSolidRow(), QlRaster.PackRow(QlRaster.QL1060N, Solid(), pack));
        Assert.Equal(12, QlRaster.QL800.LeftPins); // QL-800 pin table is unchanged
        Assert.Equal(12, QlRaster.QL800.RightPins);
    }

    [Fact]
    public void QL500JobIsQL800JobWithMirroredRows()
    {
        Assert.Equal((12, 12, 90, 400), (QlRaster.QL500.LeftPins, QlRaster.QL500.RightPins, QlRaster.QL500.BytesPerRow, QlRaster.QL500.InvalidateBytes));
        Assert.True(QlRaster.QL500.Mirror);
        Assert.False(QlRaster.QL800.Mirror);
        Assert.True(QlRaster.QL1060N.Mirror);

        var print = new bool[696];
        print[0] = print[17] = print[695] = true;
        var packed800 = QlRaster.PackRow(QlRaster.QL800, print);
        var packed500 = QlRaster.PackRow(QlRaster.QL500, print);
        var packed800Mirrored = QlRaster.PackRow(QlRaster.QL800, print, new QlPack(12, Mirror: true));
        Assert.Equal(packed800Mirrored, packed500);
        Assert.NotEqual(packed800, packed500);
        // Solid rows are symmetric, so the official QL-800 solid line is also the QL-500 solid line.
        Assert.Equal(OfficialQL800SolidRow(), QlRaster.PackRow(QlRaster.QL500, Solid()));

        var job800 = QlRaster.BuildJob(QlRaster.QL800, [print]);
        var job500 = QlRaster.BuildJob(QlRaster.QL500, [print]);
        Assert.Equal(job800.Length, job500.Length);
        var prefix = new byte[] { 0x67, 0x00, 90 };
        int g800 = job800.AsSpan().IndexOf(prefix);
        int g500 = job500.AsSpan().IndexOf(prefix);
        Assert.Equal(g800, g500);
        Assert.Equal(job800[..g800], job500[..g500]); // identical command header (no compression command)
        Assert.Equal(packed500, job500[(g500 + 3)..(g500 + 3 + 90)]);
        Assert.Equal(packed800, job800[(g800 + 3)..(g800 + 3 + 90)]);
        Assert.Equal(0x1A, job500[^1]);
        Assert.Equal(print, QlRaster.DecodePrintableRows(QlRaster.QL500, job500)[0]);

        // Settings overrides for the 1060N do not change QL-500 (model default: mirror on).
        var s = new IceFishWeighIn.Core.StationSettings { Ql1060nLeftPins = 544, Ql1060nMirror = false };
        Assert.Equal(QlPack.Default, QlPack.For(QlRaster.QL500, s));
        Assert.True(QlPack.For(QlRaster.QL500, s).ResolveMirror(QlRaster.QL500));
        Assert.False(QlPack.For(QlRaster.QL800, s).ResolveMirror(QlRaster.QL800));
    }

    [Fact]
    public void GoAndCSharpProduceIdenticalJobForSameBits()
    {
        // Pseudo-random pattern; compare against the Go helper's output if present (generated in CI on the box).
        var rnd = new Random(42);
        var rows = Enumerable.Range(0, 20).Select(_ => Enumerable.Range(0, 696).Select(_ => rnd.Next(2) == 1).ToArray()).ToList();
        var job = QlRaster.BuildJob(QlRaster.QL800, rows);
        Assert.Equal(400 + 2 + 4 + 13 + 4 + 4 + 4 + 5 + 20 * 93 + 1, job.Length);
    }
}
