// Brother QL raster command language for 62 mm continuous tape (DK-22205) and a
// 62x85 mm ticket at 300 dpi. C# port of print-helper/qlraster.go (same bytes,
// same golden tests). Command bytes and 62 mm pin layouts come from Brother's
// Raster Command References (QL-800/810W/820NWB v1.01; QL-500…1060N v6.00).
// Roll size is hard-coded to 62 mm on purpose (no size setting).
using System.Buffers.Binary;

namespace IceFishWeighIn.Core.Printing;

public sealed record QlModel(string Name, int BytesPerRow, int LeftPins, int RightPins, int InvalidateBytes, bool TwoColor)
{
    public int RowPins => BytesPerRow * 8;
}

public static class QlRaster
{
    public const int TicketWidthMm = 62;
    public const int TicketHeightMm = 85;
    public const int Dpi = 300;
    /// <summary>62 mm tape is 732 dots at 300 dpi; 18 dots each side are unprintable.</summary>
    public const int TapeWidthDots = 732;
    public const int PrintableDots = 696;
    public const int UnprintableSide = 18;
    public const int TicketHeightDots = 1004;
    public const int FeedMarginDots = 35; // 3 mm
    public const byte MediaTypeContinuous = 0x0A;
    public const byte MediaWidthMm = 62;

    /// <summary>QL-800 / 810W(c) / 820NWB: 720-pin (90-byte) head, 12 + 696 + 12 on 62 mm tape.</summary>
    public static readonly QlModel QL800 = new("QL-800", 90, 12, 12, 400, true);
    /// <summary>QL-1060N / 1050: 1296-pin (162-byte) head, 544 + 696 + 56 on 62 mm tape.</summary>
    public static readonly QlModel QL1060N = new("QL-1060N", 162, 544, 56, 200, false);

    public static QlModel ResolveModel(string? name)
    {
        var n = (name ?? "").Trim().ToUpperInvariant().Replace(" ", "");
        if (n.Length == 0) throw new ArgumentException("Set the printer model (QL-800 or QL-1060N).");
        bool Has(params string[] s) => s.Any(n.Contains);
        if (Has("QL-1060", "QL1060", "QL-1050", "QL1050")) return QL1060N;
        if (Has("QL-800", "QL800", "QL-810", "QL810", "QL-820", "QL820")) return QL800;
        throw new ArgumentException($"Unknown printer model \"{name}\" (use QL-800 or QL-1060N).");
    }

    public static QlModel? ResolveModelOrNull(string? name) { try { return ResolveModel(name); } catch (ArgumentException) { return null; } }

    /// <summary>Complete raster job for one ticket: black only, auto-cut at the end.</summary>
    public static byte[] BuildJob(QlModel model, IReadOnlyList<bool[]> rows)
    {
        if (rows.Count == 0) throw new ArgumentException("No ticket rows to print.");
        if (model.LeftPins + PrintableDots + model.RightPins != model.RowPins)
            throw new InvalidOperationException($"Internal pin layout error for {model.Name}");
        var buf = new MemoryStream(model.InvalidateBytes + 40 + rows.Count * (model.BytesPerRow + 3));
        buf.Write(new byte[model.InvalidateBytes]);
        buf.Write([0x1B, 0x40]);             // ESC @ initialize
        buf.Write([0x1B, 0x69, 0x61, 0x01]); // ESC i a 1: raster mode
        // ESC i z: print information (recovery on, quality, type+width+length valid)
        byte n1 = 0x80 | 0x40 | 0x08 | 0x04 | 0x02;
        buf.Write([0x1B, 0x69, 0x7A, n1, MediaTypeContinuous, MediaWidthMm, 0]);
        Span<byte> four = stackalloc byte[4];
        BinaryPrimitives.WriteUInt32LittleEndian(four, (uint)rows.Count);
        buf.Write(four);
        buf.Write([0, 0]);                   // starting page, reserved
        buf.Write([0x1B, 0x69, 0x4D, 0x40]); // ESC i M: auto cut
        buf.Write([0x1B, 0x69, 0x41, 0x01]); // ESC i A: cut every 1
        buf.Write([0x1B, 0x69, 0x4B, 0x08]); // ESC i K: cut at end, two-color off, 300 dpi
        Span<byte> two = stackalloc byte[2];
        BinaryPrimitives.WriteUInt16LittleEndian(two, FeedMarginDots);
        buf.Write([0x1B, 0x69, 0x64]);
        buf.Write(two);                      // 3 mm feed margin
        foreach (var row in rows)
        {
            var line = PackRow(model, row);
            buf.Write([0x67, 0x00, (byte)model.BytesPerRow]); // g 0 n: uncompressed raster line
            buf.Write(line);
        }
        buf.WriteByte(0x1A); // Control-Z: print with feed (and cut)
        return buf.ToArray();
    }

    /// <summary>Packs 696 printable dots into a full head row, left-to-right, MSB first.</summary>
    public static byte[] PackRow(QlModel model, bool[] print)
    {
        if (print.Length != PrintableDots) throw new ArgumentException($"Row is {print.Length} dots, want {PrintableDots}");
        var output = new byte[model.BytesPerRow];
        for (int i = 0; i < print.Length; i++)
        {
            if (!print[i]) continue;
            int pin = model.LeftPins + i;
            if (pin < 0 || pin >= model.RowPins) continue;
            output[pin / 8] |= (byte)(0x80 >> (pin % 8));
        }
        return output;
    }
}
