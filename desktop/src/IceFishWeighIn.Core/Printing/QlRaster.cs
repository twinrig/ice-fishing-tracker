// Brother QL raster command language for 62 mm media at 300 dpi. C# port of
// print-helper/qlraster.go for DK-22205 continuous (same bytes, same golden tests).
// Also supports DK-11209 62×29 mm die-cut. Command bytes and 62 mm pin layouts come
// from Brother's Raster Command References (QL-800/810W/820NWB v1.01; QL-500…1060N v6.00).
using System.Buffers.Binary;

namespace IceFishWeighIn.Core.Printing;

public sealed record QlModel(string Name, int BytesPerRow, int LeftPins, int RightPins, int InvalidateBytes, bool TwoColor, bool Mirror = false)
{
    public int RowPins => BytesPerRow * 8;
}

/// <summary>Per-job pin placement on the print head. Null <see cref="LeftPins"/> or
/// <see cref="Mirror"/> fall back to the model default. QL-800 should leave this at
/// <see cref="Default"/> so each model applies its own pin map and mirror default. QL-800 is
/// 12+696+12, mirrored (hardware-verified on a QL-800 / DK-11209 in v0.2.14, which printed an
/// unmirrored row backwards). QL-500 is the same pin map with the row mirrored (hardware-verified on
/// a QL-500 / DK-11209 in v0.2.5). QL-1060N defaults to 56+696+544, mirrored.</summary>
public sealed record QlPack(int? LeftPins = null, bool? Mirror = null, bool AutoCut = true)
{
    public static readonly QlPack Default = new();

    public int ResolveLeft(QlModel model)
    {
        int left = LeftPins ?? model.LeftPins;
        if (left < 0 || left + QlRaster.PrintableDots > model.RowPins)
            throw new ArgumentException(
                $"Raster left margin {left} is out of range for {model.Name} ({model.RowPins}-pin head, {QlRaster.PrintableDots} printable).");
        return left;
    }

    public bool ResolveMirror(QlModel model) => Mirror ?? model.Mirror;

    /// <summary>QL-1060N uses the station settings (default 56, mirror on). Other models (QL-800 and QL-500 mirrored) ignore them and use the model default.
    /// <paramref name="autoCut"/> false clears every cut command in the raster header (backup / audit printer).</summary>
    public static QlPack For(QlModel model, IceFishWeighIn.Core.StationSettings? s, bool autoCut = true)
    {
        bool cut = autoCut && (s?.AutoCut ?? true);
        int? left = s?.RasterLeftPinsOverride;
        bool? mirror = s?.RasterMirrorOverride;
        if (model.Name == "QL-1060N" && s != null) { left ??= s.Ql1060nLeftPins; mirror ??= s.Ql1060nMirror; }
        if (left == null && mirror == null) return cut ? Default : new QlPack(AutoCut: false);
        return new QlPack(left, mirror, cut);
    }
}

/// <summary>What goes in ESC i z (media type / width / length) and ESC i d (feed margin).
/// DK-22205 (default) is 62 mm continuous; DK-11209 is the 62×29 mm die-cut address label.</summary>
public sealed record QlMedia(string Id, string Name, byte Type, byte WidthMm, byte LengthMm, int PrintableLengthDots, int FeedMarginDots, int HeightHundredths)
{
    public bool IsDieCut => Type == QlRaster.MediaTypeDieCut;

    /// <summary>62 mm continuous tape (DK-22205). Default, and the v0.1 / v0.2.0 job bytes.</summary>
    public static readonly QlMedia Continuous62 = new("label", "DK-22205 62 mm continuous",
        QlRaster.MediaTypeContinuous, 62, 0, QlRaster.TicketHeightDots, QlRaster.FeedMarginDots, 335);

    /// <summary>DK-11209, media ID 274: 62 × 29 mm die-cut address label (2.4" × 1.1").
    /// Width is across the head — the same 62 mm / 696 printable pins as DK-22205 — and 29 mm is the
    /// feed length. Not 29 mm tape (that is DK-11201 / DK-22210). Print area 58.9 × 22.9 mm =
    /// 696 × 271 dots, width offset 18 dots, length offset 35 dots, from the QL-800 v1.01 and
    /// QL-500…1060N v6.00 raster manuals. ESC i d feed margin must be 0 on die-cut.</summary>
    public static readonly QlMedia Dk11209 = new("dk11209", "DK-11209 62×29 mm die-cut",
        QlRaster.MediaTypeDieCut, 62, 29, 271, 0, 114);

    /// <summary>"dk11209" selects the die-cut label; "label", "letter" and anything else stay on DK-22205
    /// so existing settings keep the same job the printer already accepts.</summary>
    public static QlMedia FromPaper(string? paper) =>
        string.Equals(paper, "dk11209", StringComparison.OrdinalIgnoreCase) ? Dk11209 : Continuous62;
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
    /// <summary>ESC i z media type for die-cut (both QL-800 and QL-1060N command references). The
    /// QL-800 status response uses 4Bh, but the print-information command is 0Bh — the same way we
    /// already send 0Ah (not 4Ah) for continuous tape.</summary>
    public const byte MediaTypeDieCut = 0x0B;
    public const byte MediaWidthMm = 62;

    /// <summary>QL-800 / 810W(c) / 820NWB: 720-pin (90-byte) head, 12 + 696 + 12 on 62 mm tape, mirrored.
    /// A v0.2.14 Direct USB test print with the QL-800 model selected came out horizontally mirrored.</summary>
    public static readonly QlModel QL800 = new("QL-800", 90, 12, 12, 400, true, true);
    /// <summary>QL-500 / 550: same 720-pin (90-byte) head and 12+696+12 pin table as the QL-800, but
    /// the row is mirrored. A v0.2.5 Direct print on a QL-500 (USB RAW, command stream identical to
    /// the QL-800 path, no compression command) was accepted and cut correctly, but the portrait
    /// ticket came out horizontally mirrored. The command set stays the QL-800 sequence (400-byte
    /// invalidate, ESC i K 0x08); only packing differs.</summary>
    public static readonly QlModel QL500 = new("QL-500", 90, 12, 12, 400, false, true);
    /// <summary>QL-1060N / 1050: 1296-pin (162-byte) head. The official raster manual lists
    /// 544+696+56 for 62 mm tape, but a v0.2.2 calibration print showed the media at the other end
    /// of the head (pins 56–751). A v0.2.3 print with left margin 56 and Mirror horizontally on
    /// filled the DK-11209 label with unmirrored text, so the 1060N row is reversed on the head.
    /// Default packing is therefore 56+696+544, mirrored. The same layout applies to DK-22205
    /// (same 62 mm pin table). QL-800 stays 12+696+12, mirrored (since v0.2.15).</summary>
    public static readonly QlModel QL1060N = new("QL-1060N", 162, 56, 544, 200, false, true);

    public static QlModel ResolveModel(string? name)
    {
        var n = (name ?? "").Trim().ToUpperInvariant().Replace(" ", "");
        if (n.Length == 0) throw new ArgumentException("Set the printer model (QL-800, QL-500, or QL-1060N).");
        bool Has(params string[] s) => s.Any(n.Contains);
        if (Has("QL-1060", "QL1060", "QL-1050", "QL1050")) return QL1060N;
        if (Has("QL-500", "QL500", "QL-550", "QL550")) return QL500;
        if (Has("QL-800", "QL800", "QL-810", "QL810", "QL-820", "QL820")) return QL800;
        throw new ArgumentException($"Unknown printer model \"{name}\" (use QL-800, QL-500, or QL-1060N).");
    }

    public static QlModel? ResolveModelOrNull(string? name) { try { return ResolveModel(name); } catch (ArgumentException) { return null; } }

    /// <summary>Complete raster job for one ticket: black only, auto-cut at the end unless <c>pack.AutoCut</c> is false.
    /// <paramref name="media"/> defaults to 62 mm continuous (DK-22205) so existing callers and
    /// golden tests stay byte-identical.</summary>
    public static byte[] BuildJob(QlModel model, IReadOnlyList<bool[]> rows, QlMedia? media = null, QlPack? pack = null)
        => BuildMultiPageJob(model, [rows], media, pack);

    /// <summary>One raster job containing several labels. The printer is initialized only once.
    /// Brother's raster references require the control codes (print information, cutting, margins)
    /// at the beginning of every page. Each page before the last ends with FF (0x0C); the last ends
    /// with Control-Z (0x1A). With AutoCut on, the printer cuts after every label; QL-500 has no
    /// automatic cutter and prints the labels consecutively.</summary>
    public static byte[] BuildMultiPageJob(QlModel model, IReadOnlyList<IReadOnlyList<bool[]>> pages, QlMedia? media = null, QlPack? pack = null)
    {
        media ??= QlMedia.Continuous62;
        pack ??= QlPack.Default;
        if (pages.Count == 0 || pages.Any(p => p.Count == 0)) throw new ArgumentException("No ticket rows to print.");
        _ = pack.ResolveLeft(model); // validates the window
        if (model.LeftPins + PrintableDots + model.RightPins != model.RowPins)
            throw new InvalidOperationException($"Internal pin layout error for {model.Name}");
        // Die-cut labels must be exactly the print-area length (271 rows for DK-11209). Pad or crop
        // so the ESC i z raster count always matches the loaded media and the printer won't flash red.
        var buf = new MemoryStream(model.InvalidateBytes + pages.Sum(p =>
            40 + (media.IsDieCut ? media.PrintableLengthDots : p.Count) * (model.BytesPerRow + 3)));
        buf.Write(new byte[model.InvalidateBytes]);
        buf.Write([0x1B, 0x40]);             // ESC @ initialize
        IReadOnlyList<bool[]>? cachedRows = null;
        byte[]? cachedRaster = null;
        Span<byte> four = stackalloc byte[4];
        Span<byte> two = stackalloc byte[2];
        for (int page = 0; page < pages.Count; page++)
        {
            var rows = pages[page];
            if (media.IsDieCut && rows.Count != media.PrintableLengthDots)
                rows = FitRows(rows, media.PrintableLengthDots);
            buf.Write([0x1B, 0x69, 0x61, 0x01]); // ESC i a 1: raster mode
            // ESC i z: print information (recovery on, quality, type+width+length valid)
            byte n1 = 0x80 | 0x40 | 0x08 | 0x04 | 0x02;
            buf.Write([0x1B, 0x69, 0x7A, n1, media.Type, media.WidthMm, media.LengthMm]);
            BinaryPrimitives.WriteUInt32LittleEndian(four, (uint)rows.Count);
            buf.Write(four);
            buf.Write([page == 0 ? (byte)0 : (byte)1, 0]); // starting page / other page, reserved
            // Cutting. Three commands can make a QL cut, so a no-cut job (backup / audit printer) clears all of them:
            //   ESC i M  various mode:    bit 6 (0x40) = auto cut
            //   ESC i A  cut every N:     N pages between cuts (only acts when auto cut is on)
            //   ESC i K  expanded mode:   bit 3 (0x08) = cut at end
            // With auto cut off the printer stops after feeding the label, so tickets stay joined on the roll.
            bool cut = pack.AutoCut;
            buf.Write([0x1B, 0x69, 0x4D, cut ? (byte)0x40 : (byte)0x00]); // ESC i M
            buf.Write([0x1B, 0x69, 0x41, cut ? (byte)0x01 : (byte)0x00]); // ESC i A
            buf.Write([0x1B, 0x69, 0x4B, cut ? (byte)0x08 : (byte)0x00]); // ESC i K
            BinaryPrimitives.WriteUInt16LittleEndian(two, (ushort)media.FeedMarginDots);
            buf.Write([0x1B, 0x69, 0x64]);
            buf.Write(two);                      // 3 mm on continuous; 0 on die-cut (manual requirement)
            // Compression (M n) is listed as job-data step 7 for QL-580N/650TD/1050/1060N. We do not send
            // it: ESC @ "clears the mode settings", and n=0 (no-compression) is the default. The QL-800
            // does not support the command. Explicit "M 00" would change QL-1060N job bytes; leave it
            // out so a calibration print uses the same plan as v0.2.1. Do not send M 02 (TIFF) unless
            // rows are PackBits-compressed. The overview example "g 0 0x5A" / "168 bytes" for the
            // QL-1050/1060N is a copy-paste typo; the command definition is n=162 (0xA2) for 1296 pins.
            if (cachedRaster != null && ReferenceEquals(cachedRows, pages[page]))
            {
                buf.Write(cachedRaster);
            }
            else
            {
                int start = (int)buf.Position;
                foreach (var row in rows)
                {
                    var line = PackRow(model, row, pack);
                    buf.Write([0x67, 0x00, (byte)model.BytesPerRow]); // g 0 n: uncompressed raster line
                    buf.Write(line);
                }
                if (pages.Count > 1)
                {
                    cachedRows = pages[page];
                    cachedRaster = buf.GetBuffer().AsSpan(start, (int)buf.Position - start).ToArray();
                }
            }
            // FF: print a non-final page. Control-Z: print the last page with feed (and cut).
            buf.WriteByte(page == pages.Count - 1 ? (byte)0x1A : (byte)0x0C);
        }
        return buf.ToArray();
    }

    /// <summary>Packs 696 printable dots into a full head row, left-to-right, MSB first.</summary>
    public static byte[] PackRow(QlModel model, bool[] print, QlPack? pack = null)
    {
        pack ??= QlPack.Default;
        if (print.Length != PrintableDots) throw new ArgumentException($"Row is {print.Length} dots, want {PrintableDots}");
        var output = new byte[model.BytesPerRow];
        int left = pack.ResolveLeft(model);
        bool mirror = pack.ResolveMirror(model);
        for (int i = 0; i < print.Length; i++)
        {
            int src = mirror ? print.Length - 1 - i : i;
            if (!print[src]) continue;
            int pin = left + i;
            if (pin < 0 || pin >= model.RowPins) continue;
            output[pin / 8] |= (byte)(0x80 >> (pin % 8));
        }
        return output;
    }

    /// <summary>Unpacks a job from <see cref="BuildJob"/> back to 696-dot printable rows, using the
    /// same pin map and MSB-first bit order as <see cref="PackRow"/>. Used to verify the bytes we
    /// send (not what a particular printer firmware might do with them).</summary>
    public static List<bool[]> DecodePrintableRows(QlModel model, byte[] job, QlPack? pack = null)
    {
        pack ??= QlPack.Default;
        if (job.Length < 4) throw new ArgumentException("Job is too short to contain a raster line.");
        int n = model.BytesPerRow;
        int left = pack.ResolveLeft(model);
        bool mirror = pack.ResolveMirror(model);
        var prefix = new byte[] { 0x67, 0x00, (byte)n };
        int p = job.AsSpan().IndexOf(prefix);
        if (p < 0) throw new ArgumentException($"No uncompressed {n}-byte raster lines in this job.");
        var rows = new List<bool[]>();
        while (p + 3 + n <= job.Length && job[p] == 0x67 && job[p + 1] == 0x00 && job[p + 2] == n)
        {
            var line = job.AsSpan(p + 3, n);
            var row = new bool[PrintableDots];
            for (int x = 0; x < PrintableDots; x++)
            {
                int pin = left + x;
                bool bit = pin >= 0 && pin < n * 8 && (line[pin / 8] & (0x80 >> (pin % 8))) != 0;
                row[mirror ? PrintableDots - 1 - x : x] = bit;
            }
            rows.Add(row);
            p += 3 + n;
        }
        return rows;
    }

    static List<bool[]> FitRows(IReadOnlyList<bool[]> rows, int n)
    {
        var list = rows.Take(n).ToList();
        while (list.Count < n) list.Add(new bool[PrintableDots]);
        return list;
    }
}
