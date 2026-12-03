using SkiaSharp;

namespace IceFishWeighIn.Core.Printing;

/// <summary>What goes on a weigh ticket.</summary>
public sealed record TicketData
{
    public string EventName { get; init; } = "Ice Fish Fest";
    public int? TicketNo { get; init; }
    public string Code { get; init; } = "";
    public string AnglerName { get; init; } = "";
    public string? Badge { get; init; }
    public string? AgeGroup { get; init; }
    public string Species { get; init; } = "";
    public decimal WeightLbs { get; init; }
    public DateTimeOffset WeighedAt { get; init; }
    public string? Station { get; init; }
    public string? Weigher { get; init; }
    public bool Voided { get; init; }
    public bool Reprint { get; init; }
    public bool Test { get; init; }
    public bool Pending { get; init; }

    public static TicketData From(Catch c, Participant? p, Species? s, Tournament? t, string? weigher, bool reprint) => new()
    {
        EventName = t?.Name ?? "Ice Fish Fest",
        TicketNo = c.TicketNo,
        Code = Codes.TicketCode(c.Id),
        AnglerName = p?.DisplayName ?? "?",
        Badge = p?.ParticipantCode,
        AgeGroup = p?.AgeGroup,
        Species = s?.Name ?? "",
        WeightLbs = c.WeightLbs,
        WeighedAt = c.WeighedAt,
        Station = c.Station,
        Weigher = weigher,
        Voided = c.Status == "voided",
        Reprint = reprint,
        Pending = c.TicketNo == null,
    };

    public static TicketData TestTicket(string? station) => new()
    {
        EventName = "Ice Fish Fest", TicketNo = 0, Code = "00000000", AnglerName = "TEST PRINT", Badge = "0000_00000",
        Species = "TEST", WeightLbs = 0, WeighedAt = DateTimeOffset.Now, Station = station ?? "Test", Test = true,
    };
}

/// <summary>Draws the 62 x 85 mm weigh ticket at 300 dpi (732 x 1004 px), black on white — the same
/// layout as the web app's weighTicketPng(). The raster path crops the 18-dot unprintable edges.</summary>
public static class TicketRenderer
{
    public const int Width = QlRaster.TapeWidthDots;   // 732
    public const int Height = QlRaster.TicketHeightDots; // 1004
    static float Px(double mm) => (float)(mm * 300 / 25.4);

    static readonly Lazy<SKBitmap?> Logo = new(() =>
    {
        try
        {
            using var s = typeof(TicketRenderer).Assembly.GetManifestResourceStream("ticket-logo.jpg");
            return s == null ? null : SKBitmap.Decode(s);
        }
        catch { return null; }
    });

    internal static SKTypeface Face(bool bold, bool mono = false)
    {
        var style = bold ? SKFontStyle.Bold : SKFontStyle.Normal;
        foreach (var fam in mono ? new[] { "Courier New", "Liberation Mono", "DejaVu Sans Mono" } : new[] { "Arial", "Helvetica", "Liberation Sans", "DejaVu Sans" })
        {
            var tf = SKTypeface.FromFamilyName(fam, style);
            if (tf != null && string.Equals(tf.FamilyName, fam, StringComparison.OrdinalIgnoreCase)) return tf;
        }
        return SKTypeface.FromFamilyName(null, style) ?? SKTypeface.Default;
    }

    public static SKBitmap Render(TicketData d, QlMedia? media = null)
    {
        if (media?.IsDieCut == true) return RenderDk11209(d);
        var bmp = new SKBitmap(Width, Height, SKColorType.Rgba8888, SKAlphaType.Premul);
        using var c = new SKCanvas(bmp);
        c.Clear(SKColors.White);
        float cx = Px(31), maxW = Px(58), left = Px(2);
        float y = Px(2);

        void Text(string s, bool bold, double pt, float baseline, bool mono = false, bool upper = false)
        {
            if (upper) s = s.ToUpperInvariant();
            using var paint = new SKPaint
            {
                Color = SKColors.Black, IsAntialias = true, Typeface = Face(bold, mono),
                TextSize = (float)(pt * 300 / 72), TextAlign = SKTextAlign.Center,
            };
            var w = paint.MeasureText(s);
            if (w > maxW) paint.TextSize *= maxW / w; // shrink to fit, like canvas fillText(maxWidth)
            c.DrawText(s, cx, baseline, paint);
        }

        List<string> Wrap(string s, bool bold, double pt)
        {
            using var paint = new SKPaint { Typeface = Face(bold), TextSize = (float)(pt * 300 / 72) };
            var lines = new List<string>(); var line = "";
            foreach (var word in s.Split(' ', StringSplitOptions.RemoveEmptyEntries))
            {
                var trial = line.Length == 0 ? word : line + " " + word;
                if (line.Length == 0 || paint.MeasureText(trial) <= maxW) line = trial;
                else { lines.Add(line); line = word; }
            }
            if (line.Length > 0) lines.Add(line);
            return lines.Count > 0 ? lines : [""];
        }

        if (Logo.Value is { } logo)
        {
            using var lp = new SKPaint { FilterQuality = SKFilterQuality.High, IsAntialias = true };
            c.DrawBitmap(logo, SKRect.Create(Px((62 - 34) / 2.0), y, Px(34), Px(17)), lp);
            y += Px(18);
        }
        Text(d.EventName, true, 9, y + Px(3));
        y += Px(6);
        Text(d.Test ? "TEST PRINT" : "WEIGH TICKET" + (d.Reprint ? " – REPRINT" : ""), true, 8, y + Px(3));
        y += Px(6);
        var no = d.TicketNo is int n && !d.Test ? $"Ticket #{n}" : d.Test ? "Ticket" : "Ticket # pending";
        Text($"{no}  {d.Code}", true, 10, y + Px(3));
        y += Px(8);
        var nameLines = Wrap(d.AnglerName, true, 15);
        for (int i = 0; i < nameLines.Count; i++) Text(nameLines[i], true, 15, y + Px(4) + i * Px(6));
        y += Px(5) + nameLines.Count * Px(6);
        Text("Badge " + (d.Badge ?? "pending") + (string.IsNullOrEmpty(d.AgeGroup) ? "" : " • " + d.AgeGroup), false, 9, y, mono: true);
        y += Px(7);
        Text(d.Species, true, 13, y, upper: true);
        y += Px(9);
        Text(Codes.FormatLbs(d.WeightLbs), true, 26, y);
        y += Px(8);
        Text(CentralTime.Format(d.WeighedAt), false, 9, y);
        y += Px(5);
        var by = string.Join(" • ", new[] { string.IsNullOrWhiteSpace(d.Station) ? null : "Station " + d.Station,
            string.IsNullOrWhiteSpace(d.Weigher) ? null : "Weighed by " + d.Weigher }.Where(x => x != null));
        if (by.Length > 0) { Text(by, false, 8, y); y += Px(5); }
        if (d.Voided)
        {
            using var box = new SKPaint { Color = SKColors.Black, Style = SKPaintStyle.Stroke, StrokeWidth = 2 };
            c.DrawRect(left, y, maxW, Px(8), box);
            Text("VOIDED – does not count", true, 11, y + Px(5.5));
        }
        return bmp;
    }

    public static byte[] RenderPng(TicketData d, QlMedia? media = null)
    {
        using var bmp = Render(d, media);
        using var img = SKImage.FromBitmap(bmp);
        using var data = img.Encode(SKEncodedImageFormat.Png, 100);
        return data.ToArray();
    }

    /// <summary>1-bit rows for the QL raster: crops the 732-dot tape to the 696 printable dots.</summary>
    public static List<bool[]> ToPrintableRows(SKBitmap bmp)
    {
        var rows = new List<bool[]>(bmp.Height);
        int w = bmp.Width;
        for (int y = 0; y < bmp.Height; y++)
        {
            var row = new bool[QlRaster.PrintableDots];
            for (int x = 0; x < QlRaster.PrintableDots; x++)
            {
                int sx = w == QlRaster.PrintableDots ? x : Math.Min(w - 1, (x + QlRaster.UnprintableSide) * w / QlRaster.TapeWidthDots);
                row[x] = IsBlack(bmp.GetPixel(sx, y));
            }
            rows.Add(row);
        }
        return rows;
    }

    /// <summary>Same threshold as the Go helper (16-bit premultiplied Rec.601 luma below 0x8000; mostly
    /// transparent pixels are paper), computed the same way so both produce identical bytes.</summary>
    public static bool IsBlack(SKColor c)
    {
        uint a = c.Alpha * 257u;
        if (a < 0x4000) return false;
        uint r = c.Red * 257u * a / 0xFFFF, g = c.Green * 257u * a / 0xFFFF, b = c.Blue * 257u * a / 0xFFFF;
        uint y = (r * 299 + g * 587 + b * 114) / 1000;
        return y < 0x8000;
    }

    /// <summary>Compact landscape ticket for DK-11209 (print area 58.9 × 22.9 mm = 732 × 271 including
    /// the 18-dot unprintable sides, which ToPrintableRows crops). Angler, weight, ticket # / code, and a
    /// QR of the ticket code, sized to fit the short 29 mm feed length. No logo — it wouldn't fit.</summary>
    public static SKBitmap RenderDk11209(TicketData d)
    {
        const int w = Width, h = 271; // print-area length for DK-11209 (696×271 after side crop)
        var bmp = new SKBitmap(w, h, SKColorType.Rgba8888, SKAlphaType.Premul);
        using var c = new SKCanvas(bmp);
        c.Clear(SKColors.White);
        float left = QlRaster.UnprintableSide + 6, right = w - QlRaster.UnprintableSide - 6;
        const int qrSize = 118;
        float qrX = left, qrY = 16;
        if (!string.IsNullOrEmpty(d.Code))
        {
            var qr = BadgeRenderer.Qr(d.Code);
            int cell = Math.Max(3, qrSize / qr.Width);
            float qw = qr.Width * cell, qx = qrX + (qrSize - qw) / 2, qy = qrY + (qrSize - qw) / 2;
            using var ink = new SKPaint { Color = SKColors.Black, IsAntialias = false, Style = SKPaintStyle.Fill };
            for (int row = 0; row < qr.Height; row++)
                for (int col = 0; col < qr.Width; col++)
                    if (qr[col, row]) c.DrawRect(qx + col * cell, qy + row * cell, cell, cell, ink);
        }
        float tx = left + qrSize + 12, tw = right - tx;

        (SKPaint paint, float width) Make(string s, bool bold, double pt, bool mono = false)
        {
            var paint = new SKPaint
            {
                Color = SKColors.Black, IsAntialias = true, Typeface = Face(bold, mono),
                TextSize = (float)(pt * 300 / 72), TextAlign = SKTextAlign.Left,
            };
            return (paint, paint.MeasureText(s));
        }
        void Draw(string s, bool bold, double pt, float x, float baseline, SKTextAlign align = SKTextAlign.Left, bool mono = false, float? max = null)
        {
            var (paint, mw) = Make(s, bold, pt, mono);
            using (paint)
            {
                paint.TextAlign = align;
                var limit = max ?? (align == SKTextAlign.Left ? right - x : x - left);
                if (mw > limit && limit > 0) paint.TextSize *= limit / mw;
                c.DrawText(s, x, baseline, paint);
            }
        }
        List<string> Wrap(string s, bool bold, double pt, float maxW)
        {
            using var paint = new SKPaint { Typeface = Face(bold), TextSize = (float)(pt * 300 / 72) };
            var lines = new List<string>(); var line = "";
            foreach (var word in s.Split(' ', StringSplitOptions.RemoveEmptyEntries))
            {
                var trial = line.Length == 0 ? word : line + " " + word;
                if (line.Length == 0 || paint.MeasureText(trial) <= maxW) line = trial;
                else { lines.Add(line); line = word; }
            }
            if (line.Length > 0) lines.Add(line);
            return lines.Count > 0 ? lines : [""];
        }

        var title = d.Test ? "TEST PRINT" : "WEIGH TICKET" + (d.Reprint ? " – REPRINT" : "");
        Draw(d.EventName, true, 7, tx, 28, max: tw * 0.62f);
        Draw(title, true, 7, right, 28, SKTextAlign.Right, max: tw * 0.36f);

        const double namePt = 13;
        var nameLines = Wrap(d.AnglerName, true, namePt, tw);
        if (nameLines.Count > 2) { nameLines = [d.AnglerName]; } // shrink-to-fit one line if very long
        float nameSize = (float)(namePt * 300 / 72); // ~54
        float nameTop = 48;
        for (int i = 0; i < nameLines.Count && i < 2; i++)
            Draw(nameLines[i], true, nameLines.Count > 1 ? 11 : namePt, tx, nameTop + nameSize + i * (nameSize + 4), max: tw);

        float infoY = nameTop + (nameLines.Count > 1 ? 2 : 1) * (nameSize + 4) + nameSize + 8;
        var no = d.TicketNo is int n && !d.Test ? $"#{n}" : d.Test ? "TEST" : "# pending";
        var ticket = $"{no}  {d.Code}";
        var species = d.Species.Length > 0 ? d.Species.ToUpperInvariant() : "";
        var weight = Codes.FormatLbs(d.WeightLbs);
        var rightText = string.IsNullOrEmpty(species) ? weight : species + "  " + weight;
        var (wp, ww) = Make(rightText, true, 13);
        wp.Dispose();
        float weightMax = Math.Min(ww, tw * 0.48f);
        Draw(rightText, true, 13, right, infoY, SKTextAlign.Right, max: weightMax);
        Draw(ticket, true, 10, tx, infoY, mono: true, max: tw - weightMax - 16);

        var by = string.Join(" • ", new[]
        {
            string.IsNullOrEmpty(d.Badge) ? null : "Badge " + d.Badge + (string.IsNullOrEmpty(d.AgeGroup) ? "" : " • " + d.AgeGroup),
            CentralTime.Format(d.WeighedAt),
            string.IsNullOrWhiteSpace(d.Station) ? null : "Station " + d.Station,
            string.IsNullOrWhiteSpace(d.Weigher) ? null : d.Weigher,
        }.Where(x => x != null));
        float footY = Math.Min(infoY + 36, d.Voided ? h - 48 : h - 14);
        if (by.Length > 0) Draw(by, false, 6.5, tx, footY, max: tw);

        if (d.Voided)
        {
            using var box = new SKPaint { Color = SKColors.Black, Style = SKPaintStyle.Stroke, StrokeWidth = 2 };
            c.DrawRect(left, h - 34, right - left, 26, box);
            Draw("VOIDED – does not count", true, 9, (left + right) / 2, h - 15, SKTextAlign.Center);
        }
        return bmp;
    }

    /// <summary>696×271 calibration pattern for DK-11209: a 1-dot border around the printable
    /// area, a top ruler (ticks every 50 dots), a corner-to-corner diagonal, and "TOP-LEFT" /
    /// "BOTTOM-RIGHT" so a printed label shows which pins fired and whether the image is mirrored.</summary>
    public static SKBitmap RenderDk11209Calibration()
    {
        const int w = QlRaster.PrintableDots, h = 271;
        var bmp = new SKBitmap(w, h, SKColorType.Rgba8888, SKAlphaType.Premul);
        using var c = new SKCanvas(bmp);
        c.Clear(SKColors.White);

        void Dot(int x, int y)
        {
            if ((uint)x < w && (uint)y < h) bmp.SetPixel(x, y, SKColors.Black);
        }
        void Line(int x0, int y0, int x1, int y1)
        {
            int dx = Math.Abs(x1 - x0), sx = x0 < x1 ? 1 : -1;
            int dy = -Math.Abs(y1 - y0), sy = y0 < y1 ? 1 : -1;
            int err = dx + dy;
            while (true)
            {
                Dot(x0, y0);
                if (x0 == x1 && y0 == y1) break;
                int e2 = 2 * err;
                if (e2 >= dy) { err += dy; x0 += sx; }
                if (e2 <= dx) { err += dx; y0 += sy; }
            }
        }

        Line(0, 0, w - 1, h - 1); // diagonal, corner to corner

        const int tickH = 14;
        for (int x = 0; x < w; x += 50)
        {
            Line(x, 0, x, tickH);
            var label = x.ToString();
            using var tp = new SKPaint
            {
                Color = SKColors.Black, IsAntialias = false, Typeface = Face(true),
                TextSize = 16, TextAlign = x == 0 ? SKTextAlign.Left : SKTextAlign.Center,
            };
            float lx = x == 0 ? 3 : x;
            if (x + tp.MeasureText(label) / 2 > w - 2) { tp.TextAlign = SKTextAlign.Right; lx = Math.Min(x, w - 2); }
            c.DrawText(label, lx, tickH + 15, tp);
        }

        // Arrow pointing at the top-left printable corner, then large "TOP-LEFT".
        Line(6, 48, 6, 8);
        Line(6, 8, 46, 8);
        Line(6, 8, 16, 18);
        Line(6, 8, 16, 4);
        using (var title = new SKPaint
        {
            Color = SKColors.Black, IsAntialias = false, Typeface = Face(true),
            TextSize = 28, TextAlign = SKTextAlign.Left,
        })
            c.DrawText("TOP-LEFT", 20, 72, title);

        using (var br = new SKPaint
        {
            Color = SKColors.Black, IsAntialias = false, Typeface = Face(true),
            TextSize = 22, TextAlign = SKTextAlign.Right,
        })
            c.DrawText("BOTTOM-RIGHT", w - 8, h - 14, br);

        // 1-dot border last so nothing overwrites the print-area edge.
        for (int x = 0; x < w; x++) { Dot(x, 0); Dot(x, h - 1); }
        for (int y = 0; y < h; y++) { Dot(0, y); Dot(w - 1, y); }
        return bmp;
    }
}
