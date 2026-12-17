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
        var nameLines = Wrap(d.AnglerName, true, 15);
        for (int i = 0; i < nameLines.Count; i++) Text(nameLines[i], true, 15, y + Px(4) + i * Px(6));
        y += Px(5) + nameLines.Count * Px(6);
        BadgeCode(c, d.Badge, cx, y, maxW, 11);
        if (!string.IsNullOrEmpty(d.AgeGroup)) { y += Px(4.5); Text(d.AgeGroup!, false, 9, y); }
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

    /// <summary>1-bit rows for the QL raster: crops a 732-dot tape image to the 696 printable dots.
    /// A DK-11209 portrait ticket (271×696, as held) is rotated 90° counter-clockwise first so the
    /// 696-dot head axis is the long side and the 271-dot feed axis is the short side. Calibration
    /// (696×271) and DK-22205 (732×1004) are unchanged.</summary>
    public static List<bool[]> ToPrintableRows(SKBitmap bmp)
    {
        // Portrait DK-11209: dest(x,y) = src(W-1-y, x). On the v0.2.4 photo (62 mm side vertical,
        // landscape text reading downward) that puts the top of this portrait at the top of the
        // label and the text left-to-right across the 29 mm width.
        if (bmp.Width == 271 && bmp.Height == QlRaster.PrintableDots)
        {
            int srcW = bmp.Width;
            var rows = new List<bool[]>(srcW);
            for (int y = 0; y < srcW; y++)
            {
                var row = new bool[QlRaster.PrintableDots];
                for (int x = 0; x < QlRaster.PrintableDots; x++)
                    row[x] = IsBlack(bmp.GetPixel(srcW - 1 - y, x));
                rows.Add(row);
            }
            return rows;
        }
        var cropped = new List<bool[]>(bmp.Height);
        int w = bmp.Width;
        for (int y = 0; y < bmp.Height; y++)
        {
            var row = new bool[QlRaster.PrintableDots];
            for (int x = 0; x < QlRaster.PrintableDots; x++)
            {
                int sx = w == QlRaster.PrintableDots ? x : Math.Min(w - 1, (x + QlRaster.UnprintableSide) * w / QlRaster.TapeWidthDots);
                row[x] = IsBlack(bmp.GetPixel(sx, y));
            }
            cropped.Add(row);
        }
        return cropped;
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

    /// <summary>Portrait weigh ticket for DK-11209, drawn as held: 29 mm wide × 62 mm tall
    /// (271×696 printable dots). Logo at the top, then name, species, weight, ticket #, and a short
    /// weigh-in time, stacked, with text horizontal. <see cref="ToPrintableRows"/> rotates this 90°
    /// counter-clockwise onto the 696 (head) × 271 (feed) raster. That rotation was taken from the
    /// v0.2.4 print photographed with the 62 mm side vertical and the old landscape text reading
    /// downward — the same hold, now with the text upright left to right. Calibration and DK-22205
    /// are not rotated.</summary>
    public static SKBitmap RenderDk11209(TicketData d)
    {
        const int w = 271, h = QlRaster.PrintableDots; // 29 mm × 62 mm as held
        var bmp = new SKBitmap(w, h, SKColorType.Rgba8888, SKAlphaType.Premul);
        using var c = new SKCanvas(bmp);
        c.Clear(SKColors.White);
        const int pad = 14;
        bool voided = d.Voided;
        float left = pad, right = w - pad, tw = right - left, cx = w / 2f;
        float y = pad;

        if (Logo.Value is { } logo)
        {
            var (_, lh) = DrawThermalLogo(c, logo, left + (tw - Math.Min(tw, 240)) / 2f, y, maxW: Math.Min(tw, 240), maxH: 130);
            y += lh + (voided ? 12 : 18);
        }
        if (voided)
        {
            using var box = new SKPaint { Color = SKColors.Black, Style = SKPaintStyle.Stroke, StrokeWidth = 2 };
            c.DrawRect(left, y, tw, 40, box);
            using var vp = Make(true, 13);
            c.DrawText("VOIDED", cx, y + 20 + (Ascent(vp) - Descent(vp)) / 2, vp);
            y += 40 + 10;
        }

        SKPaint Make(bool bold, double pt) => new()
        {
            Color = SKColors.Black, IsAntialias = true, Typeface = Face(bold),
            TextSize = (float)(pt * 300 / 72), TextAlign = SKTextAlign.Center,
        };
        static float Ascent(SKPaint p) => -p.FontMetrics.Ascent;
        static float Descent(SKPaint p) => p.FontMetrics.Descent;

        void Line(SKPaint paint, string s, float leading = 1.1f, float extraAfter = 0)
        {
            if (string.IsNullOrEmpty(s)) return;
            float savedSize = paint.TextSize, savedScale = paint.TextScaleX;
            var mw = paint.MeasureText(s);
            if (mw > tw && tw > 0)
            {
                // Prefer slightly condensed, taller glyphs over shrinking the point size on a 29 mm width.
                const float minScaleX = 0.78f;
                float need = tw / mw;
                if (need >= minScaleX) paint.TextScaleX = need;
                else { paint.TextScaleX = minScaleX; paint.TextSize *= need / minScaleX; }
            }
            y += Ascent(paint);
            c.DrawText(s, cx, y, paint);
            y += paint.TextSize * leading - Ascent(paint) + extraAfter;
            paint.TextSize = savedSize;
            paint.TextScaleX = savedScale;
        }
        List<string> Wrap(string s, SKPaint paint)
        {
            var lines = new List<string>(); var line = "";
            foreach (var word in s.Split(' ', StringSplitOptions.RemoveEmptyEntries))
            {
                var trial = line.Length == 0 ? word : line + " " + word;
                if (line.Length == 0 || paint.MeasureText(trial) <= tw) line = trial;
                else { lines.Add(line); line = word; }
            }
            if (line.Length > 0) lines.Add(line);
            return lines.Count > 0 ? lines : [""];
        }

        var name = (d.AnglerName ?? "").Trim();
        var species = d.Species.Length > 0 ? d.Species.ToUpperInvariant() : "";
        var weight = Codes.FormatLbs(d.WeightLbs);
        var when = CentralTime.FormatShort(d.WeighedAt);

        using var namePaint = Make(true, 20);
        var nameLines = name.Length == 0 ? new List<string>() : Wrap(name, namePaint);
        if (nameLines.Count > 3) nameLines = [name]; // shrink-to-fit one line if very long
        using var speciesPaint = Make(true, 15);
        using var weightPaint = Make(true, 24);
        using var noPaint = Make(true, 18);
        using var timePaint = Make(true, 13);

        const float gap = 14;
        foreach (var line in nameLines.Take(3))
            Line(namePaint, line, leading: 1.08f);
        y += gap;
        Line(speciesPaint, species);
        y += gap;
        Line(weightPaint, weight);
        y += gap;
        BadgeCode(c, d.Test ? "TEST" : d.Badge, cx, y + noPaint.TextSize * 0.78f, tw, 15);
        y += noPaint.TextSize * 1.1f;
        y += 14;
        Line(timePaint, when);

        return bmp;
    }

    /// <summary>The angler's full badge code (e.g. 2026_00042), bold and centered, baseline <paramref name="baseline"/>.
    /// Shrinks to fit <paramref name="maxW"/>. Each "_" is drawn as a solid black bar 4 dots thick on the baseline
    /// (the font's own underscore is a faint ~1.5-dot line at these sizes), like the angler ticket.</summary>
    static void BadgeCode(SKCanvas c, string? code, float cx, float baseline, float maxW, double pt)
    {
        var s = string.IsNullOrWhiteSpace(code) ? "pending" : code.Trim();
        using var paint = new SKPaint
        {
            Color = SKColors.Black, IsAntialias = true, Typeface = Face(true),
            TextSize = (float)(pt * 300 / 72), TextAlign = SKTextAlign.Left,
        };
        var w = paint.MeasureText(s);
        if (w > maxW && w > 0) paint.TextSize *= maxW / w;
        float x = cx - paint.MeasureText(s) / 2;
        using var solid = new SKPaint { Color = SKColors.Black, IsAntialias = false, Style = SKPaintStyle.Fill };
        const float thick = BadgeRenderer.UnderscoreDots;
        int i = 0;
        while (i < s.Length)
        {
            int j = s.IndexOf('_', i);
            if (j < 0) j = s.Length;
            if (j > i)
            {
                var part = s[i..j];
                c.DrawText(part, x, baseline, paint);
                x += paint.MeasureText(part);
            }
            while (j < s.Length && s[j] == '_')
            {
                float adv = paint.MeasureText("_");
                float inset = MathF.Max(1, adv * 0.08f);
                c.DrawRect(MathF.Round(x + inset), MathF.Round(baseline - thick + 1), MathF.Max(2, adv - 2 * inset), thick, solid);
                x += adv;
                j++;
            }
            i = j;
        }
    }

    /// <summary>Draws <paramref name="logo"/> as a solid black thermal silhouette (near-white paper is
    /// dropped; everything else is ink), trimmed and fitted into the box. Returns the drawn size.</summary>
    static (float W, float H) DrawThermalLogo(SKCanvas c, SKBitmap logo, float x, float y, float maxW, float maxH)
    {
        int srcW = logo.Width, srcH = logo.Height;
        int x0 = srcW, y0 = srcH, x1 = -1, y1 = -1;
        for (int sy = 0; sy < srcH; sy++)
        for (int sx = 0; sx < srcW; sx++)
        {
            var p = logo.GetPixel(sx, sy);
            if (p.Alpha < 16) continue;
            int luma = (p.Red * 299 + p.Green * 587 + p.Blue * 114) / 1000;
            if (luma >= 250) continue;
            if (sx < x0) x0 = sx; if (sy < y0) y0 = sy;
            if (sx > x1) x1 = sx; if (sy > y1) y1 = sy;
        }
        if (x1 < x0) return (0, 0);
        int tw = x1 - x0 + 1, th = y1 - y0 + 1;
        float scale = Math.Min(maxW / tw, maxH / th);
        int dw = Math.Max(1, (int)Math.Round(tw * scale)), dh = Math.Max(1, (int)Math.Round(th * scale));
        using var outBmp = new SKBitmap(dw, dh, SKColorType.Rgba8888, SKAlphaType.Premul);
        outBmp.Erase(SKColors.Transparent);
        for (int dy = 0; dy < dh; dy++)
        for (int dx = 0; dx < dw; dx++)
        {
            int sx = x0 + Math.Min(tw - 1, dx * tw / dw);
            int sy = y0 + Math.Min(th - 1, dy * th / dh);
            var p = logo.GetPixel(sx, sy);
            if (p.Alpha < 16) continue;
            int luma = (p.Red * 299 + p.Green * 587 + p.Blue * 114) / 1000;
            if (luma < 240) outBmp.SetPixel(dx, dy, SKColors.Black);
        }
        c.DrawBitmap(outBmp, x, y);
        return (dw, dh);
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
