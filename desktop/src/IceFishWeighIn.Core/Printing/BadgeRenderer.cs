using SkiaSharp;
using ZXing;
using ZXing.Common;
using ZXing.QrCode.Internal;

namespace IceFishWeighIn.Core.Printing;

/// <summary>What goes on an angler ticket (badge card): the name and the badge number. The 62×29 mm ticket
/// shows only those and a Code 128 barcode of the badge number (same content as the web's printParticipantCard()).</summary>
public sealed record BadgeData
{
    public string TournamentName { get; init; } = "Tournament";
    public string Name { get; init; } = "";
    public string Details { get; init; } = "";
    public string Code { get; init; } = "";

    public static BadgeData From(Participant p, Tournament? t)
    {
        var bits = new List<string>();
        if (!string.IsNullOrEmpty(p.AgeGroup)) bits.Add(p.AgeGroup!);
        if (p.Age != null) bits.Add("Age " + p.Age);
        if (p.HoleTickets is 1 or 2) bits.Add(Divisions.HolesText(p.HoleTickets));
        return new() { TournamentName = t?.Name ?? "Tournament", Name = p.DisplayName, Details = string.Join(" • ", bits), Code = p.ParticipantCode ?? "", GroupLine = GroupText(p, t), RaffleTickets = Math.Max(0, p.RaffleTickets) };
    }

    /// <summary>Age group / division line under the name: the youth division (e.g. "Kids 12 & Under"), or
    /// "Adult" when the angler is in Overall only, plus the hole count ("1 Hole" / "2 Holes"), joined with " · ".
    /// Missing parts are left out with no stray separator.</summary>
    public string GroupLine { get; init; } = "";
    public int RaffleTickets { get; init; }

    public static string GroupText(Participant p, Tournament? t)
    {
        var bits = new List<string>();
        if (!string.IsNullOrEmpty(p.AgeGroup)) bits.Add(p.AgeGroup!.Trim());
        else if (Divisions.State(p, t) == "overall") bits.Add("Adult");
        if (p.HoleTickets == 1) bits.Add("1 Hole");
        else if (p.HoleTickets == 2) bits.Add("2 Holes");
        if (p.RaffleTickets > 0) bits.Add($"{p.RaffleTickets} Raffle");
        return string.Join(" · ", bits.Where(b => b.Length > 0));
    }

    /// <summary>The angler number as printed under the barcode: the full badge code as stored
    /// (e.g. "2026_00042"), the same value the barcode carries.</summary>
    public string NumberText => Code.Trim().Length > 0 ? Code.Trim() : "pending";
}


/// <summary>What goes on a single physical raffle ticket (62 × 29 mm landscape, 1 label per purchased ticket):
/// a monochrome raffle ticket icon, the angler's name, Code 128 barcode of the angler ID, badge code, and purchase timestamp.</summary>
public sealed record RaffleTicketData
{
    public string Name { get; init; } = "";
    public string Code { get; init; } = "";
    public DateTimeOffset PurchasedAt { get; init; } = DateTimeOffset.UtcNow;

    public static RaffleTicketData From(Participant p, DateTimeOffset purchasedAt) =>
        new() { Name = p.DisplayName, Code = p.ParticipantCode ?? "", PurchasedAt = purchasedAt };

    public string NumberText => Code.Trim().Length > 0 ? Code.Trim() : "pending";
    public string TimestampText => CentralTime.Format(PurchasedAt);
}

/// <summary>Angler ticket, 62 mm wide × 29 mm tall (landscape) at 300 dpi, black on white, top to bottom:
/// the angler's name, the age group / hole count line, a Code 128 barcode of the full badge number
/// (e.g. 2026_00042), and the angler number (#) small underneath. No QR code.
/// <see cref="Render"/> draws the printable area only, 696 × 271 dots — exactly the DK-11209 print area,
/// already in the printer's orientation (62 mm across the head, 29 mm feed), so no rotation is needed.
/// <see cref="RenderLabel"/> adds the unprintable label edges (18 dots each side, 35 top/bottom) for a
/// full 732 × 343 dot (62 × 29 mm) picture used by the preview and Windows-driver printing.</summary>
public static class BadgeRenderer
{
    public const int Width = QlRaster.PrintableDots;          // 696
    public const int Height = 271;                            // DK-11209 printable length
    public const int LabelWidth = QlRaster.TapeWidthDots;     // 732
    public const int LabelHeight = 343;                       // 29 mm at 300 dpi = 342.5
    public const int LabelTop = (LabelHeight - Height) / 2;   // 36
    public const int HeightHundredths = 114;                  // 29 mm
    /// <summary>Quiet zone on each side of the barcode, in modules (Code 128 asks for at least 10).</summary>
    public const int QuietModules = 10;

    public static BitMatrix Code128(string code) =>
        new MultiFormatWriter().encode(code, BarcodeFormat.CODE_128, 0, 1, new Dictionary<EncodeHintType, object> { [EncodeHintType.MARGIN] = 0 });

    public static BitMatrix Qr(string code) =>
        new MultiFormatWriter().encode(code, BarcodeFormat.QR_CODE, 0, 0, new Dictionary<EncodeHintType, object>
        { [EncodeHintType.ERROR_CORRECTION] = ErrorCorrectionLevel.H, [EncodeHintType.MARGIN] = 0 });

    /// <summary>Largest whole-dot module width (at most 6) that leaves <see cref="QuietModules"/> modules of
    /// white on each side inside <paramref name="maxW"/> dots. Never below 2.</summary>
    public static int ModuleWidth(int symbolModules, float maxW)
    {
        for (int m = 6; m > 2; m--)
            if ((symbolModules + 2 * QuietModules) * m <= maxW) return m;
        return 2;
    }

    /// <summary>Printable-area image, 696 × 271.</summary>
    public static SKBitmap Render(BadgeData d)
    {
        var bmp = new SKBitmap(Width, Height, SKColorType.Rgba8888, SKAlphaType.Premul);
        using var c = new SKCanvas(bmp);
        c.Clear(SKColors.White);
        const float pad = 10;
        float maxW = Width - 2 * pad, cx = Width / 2f;

        using var black = new SKPaint { Color = SKColors.Black, IsAntialias = false, Style = SKPaintStyle.Fill };
        SKPaint Make(bool bold, double pt, bool mono = false) => new()
        {
            Color = SKColors.Black, IsAntialias = true, Typeface = TicketRenderer.Face(bold, mono),
            TextSize = (float)(pt * 300 / 72), TextAlign = SKTextAlign.Center,
        };
        void Fit(SKPaint p, string s)
        {
            var w = p.MeasureText(s);
            if (w > maxW && w > 0)
            {
                float need = maxW / w;
                if (need >= 0.8f) p.TextScaleX = need; else { p.TextScaleX = 0.8f; p.TextSize *= need / 0.8f; }
            }
        }

        var name = (d.Name ?? "").Trim();
        var group = (d.GroupLine ?? "").Trim();
        var number = d.NumberText;
        using var namePaint = Make(true, 15);
        using var groupPaint = Make(false, 9);
        using var numPaint = Make(true, 9); // small, under the barcode
        Fit(namePaint, name);
        Fit(groupPaint, group);
        Fit(numPaint, number);

        // Barcode: whole-dot modules, 10-module quiet zones, bars ~8.5 mm tall.
        BitMatrix? bc = null;
        int module = 0;
        if (d.Code.Trim().Length > 0)
        {
            try { bc = Code128(d.Code.Trim()); module = ModuleWidth(bc.Width, maxW); } catch { bc = null; }
        }
        const float barH = 100;

        static float H(SKPaint p) => -p.FontMetrics.Ascent + p.FontMetrics.Descent;
        float nameH = name.Length > 0 ? H(namePaint) : 0;
        float groupH = group.Length > 0 ? H(groupPaint) : 0;
        float numH = H(numPaint);
        float bcH = bc != null ? barH : 0;
        const float gapName = 4, gapBar = 10, gapNum = 5;
        float total = nameH + (group.Length > 0 ? gapName + groupH : 0) + (bc != null ? gapBar + bcH : 0) + gapNum + numH;
        float y = MathF.Max(3, (Height - total) / 2);

        if (name.Length > 0)
        {
            y += -namePaint.FontMetrics.Ascent;
            c.DrawText(name, cx, y, namePaint);
            y += namePaint.FontMetrics.Descent;
        }
        if (group.Length > 0)
        {
            y += gapName - groupPaint.FontMetrics.Ascent;
            c.DrawText(group, cx, y, groupPaint);
            y += groupPaint.FontMetrics.Descent;
        }
        if (bc != null)
        {
            y += gapBar;
            float bw = bc.Width * module, bx = MathF.Round(cx - bw / 2);
            for (int x = 0; x < bc.Width; x++)
                if (bc[x, 0]) c.DrawRect(bx + x * module, y, module, barH, black);
            y += barH;
        }
        y += gapNum - numPaint.FontMetrics.Ascent;
        DrawNumber(c, number, cx, y, numPaint, black);
        return bmp;
    }

    /// <summary>Thickness of the drawn underscore in the badge code, in dots (300 dpi).</summary>
    public const int UnderscoreDots = 4;

    /// <summary>Draws the badge code centered at <paramref name="cx"/> on baseline <paramref name="baseline"/>.
    /// Liberation Sans' underscore sits below the baseline and is only ~1.5 dots thick at 9 pt, so at 300 dpi
    /// it comes out as a faint gray line (or is clipped near the bottom edge). Each "_" is therefore drawn as a
    /// solid black bar <see cref="UnderscoreDots"/> dots thick, sitting on the baseline like the digits, spanning
    /// the underscore's advance width.</summary>
    static void DrawNumber(SKCanvas c, string s, float cx, float baseline, SKPaint paint, SKPaint black)
    {
        int u = s.IndexOf('_');
        if (u < 0) { c.DrawText(s, cx, baseline, paint); return; }
        var saved = paint.TextAlign;
        paint.TextAlign = SKTextAlign.Left;
        float scaleX = paint.TextScaleX;
        float total = paint.MeasureText(s);
        float x = MathF.Round(cx - total / 2);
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
                float adv = paint.MeasureText("_") ;
                float inset = MathF.Max(1, adv * 0.08f);
                float top = baseline - UnderscoreDots + 1; // bottom row sits on the baseline
                // keep the bar inside the bitmap
                if (top + UnderscoreDots > c.DeviceClipBounds.Bottom) top = c.DeviceClipBounds.Bottom - UnderscoreDots;
                c.DrawRect(MathF.Round(x + inset), MathF.Round(top), MathF.Max(2, adv * scaleX - 2 * inset), UnderscoreDots, black);
                x += adv;
                j++;
            }
            i = j;
        }
        paint.TextAlign = saved;
    }

    /// <summary>Full label as held, 732 × 343 (62 × 29 mm), with the printable image centered.</summary>
    public static SKBitmap RenderLabel(BadgeData d)
    {
        var label = new SKBitmap(LabelWidth, LabelHeight, SKColorType.Rgba8888, SKAlphaType.Premul);
        label.Erase(SKColors.White);
        using var printable = Render(d);
        using var c = new SKCanvas(label);
        c.DrawBitmap(printable, QlRaster.UnprintableSide, LabelTop);
        return label;
    }

    /// <summary>Raster rows for the angler ticket: the 696 × 271 printable image, one row per feed step.
    /// Landscape already, so unlike the portrait weigh ticket it is not rotated.</summary>
    public static List<bool[]> ToPrintableRows(SKBitmap printable)
    {
        if (printable.Width != Width || printable.Height != Height)
            throw new ArgumentException($"Angler ticket is {printable.Width}×{printable.Height}, want {Width}×{Height}.");
        var rows = new List<bool[]>(Height);
        for (int y = 0; y < Height; y++)
        {
            var row = new bool[Width];
            for (int x = 0; x < Width; x++) row[x] = TicketRenderer.IsBlack(printable.GetPixel(x, y));
            rows.Add(row);
        }
        return rows;
    }

    public static byte[] RenderPng(BadgeData d)
    {
        using var bmp = RenderLabel(d);
        using var img = SKImage.FromBitmap(bmp);
        using var data = img.Encode(SKEncodedImageFormat.Png, 100);
        return data.ToArray();
    }

    /// <summary>Draws a crisp monochrome black-and-white stubbed raffle ticket icon (notched ends,
    /// dashed stub perforation, and 5-point star) suitable for 300 dpi thermal printing.</summary>
    public static void DrawRaffleIcon(SKCanvas c, float x, float y, float w, float h, SKPaint black)
    {
        float r = MathF.Min(w, h) * 0.14f;
        float notchR = h * 0.21f;
        float midY = y + h / 2f;

        using var outline = new SKPath();
        // Top edge
        outline.MoveTo(x + r, y);
        outline.LineTo(x + w - r, y);
        outline.QuadTo(x + w, y, x + w, y + r);
        // Right edge down to notch
        outline.LineTo(x + w, midY - notchR);
        // Right semicircular inward notch
        outline.ArcTo(new SKRect(x + w - notchR, midY - notchR, x + w + notchR, midY + notchR), -90, -180, false);
        outline.LineTo(x + w, y + h - r);
        outline.QuadTo(x + w, y + h, x + w - r, y + h);
        // Bottom edge
        outline.LineTo(x + r, y + h);
        outline.QuadTo(x, y + h, x, y + h - r);
        // Left edge up to notch
        outline.LineTo(x, midY + notchR);
        // Left semicircular inward notch
        outline.ArcTo(new SKRect(x - notchR, midY - notchR, x + notchR, midY + notchR), 90, -180, false);
        outline.LineTo(x, y + r);
        outline.QuadTo(x, y, x + r, y);
        outline.Close();

        float strokeW = MathF.Max(2.5f, h * 0.085f);
        using var stroke = new SKPaint { Color = SKColors.Black, IsAntialias = true, Style = SKPaintStyle.Stroke, StrokeWidth = strokeW, StrokeJoin = SKStrokeJoin.Round };
        c.DrawPath(outline, stroke);

        // Perforated stub divider line on the right third
        float perfX = x + w * 0.68f;
        using var dash = new SKPaint
        {
            Color = SKColors.Black, IsAntialias = true, Style = SKPaintStyle.Stroke,
            StrokeWidth = MathF.Max(2f, strokeW * 0.75f),
            PathEffect = SKPathEffect.CreateDash([MathF.Max(3f, h * 0.11f), MathF.Max(2.5f, h * 0.09f)], 0),
        };
        c.DrawLine(perfX, y + strokeW * 1.2f, perfX, y + h - strokeW * 1.2f, dash);

        // 5-point solid black star centered in the main ticket body (left of perforation)
        float starCx = x + (perfX - x) * 0.54f;
        float starCy = midY;
        float outerR = MathF.Min((perfX - x) * 0.30f, h * 0.31f);
        float innerR = outerR * 0.44f;
        using var star = new SKPath();
        for (int i = 0; i < 10; i++)
        {
            double ang = -Math.PI / 2 + i * Math.PI / 5;
            float rad = i % 2 == 0 ? outerR : innerR;
            float px = starCx + (float)(Math.Cos(ang) * rad);
            float py = starCy + (float)(Math.Sin(ang) * rad);
            if (i == 0) star.MoveTo(px, py); else star.LineTo(px, py);
        }
        star.Close();
        using var fill = new SKPaint { Color = SKColors.Black, IsAntialias = true, Style = SKPaintStyle.Fill };
        c.DrawPath(star, fill);
    }

    /// <summary>Raffle ticket printable-area image, 696 × 271 (300 dpi):
    /// top row = crisp monochrome raffle ticket icon + angler name, middle = Code 128 barcode,
    /// bottom row = badge number + purchase timestamp.</summary>
    public static SKBitmap RenderRaffleTicket(RaffleTicketData d)
    {
        var bmp = new SKBitmap(Width, Height, SKColorType.Rgba8888, SKAlphaType.Premul);
        using var c = new SKCanvas(bmp);
        c.Clear(SKColors.White);
        const float pad = 10;
        float maxW = Width - 2 * pad, cx = Width / 2f;

        using var black = new SKPaint { Color = SKColors.Black, IsAntialias = false, Style = SKPaintStyle.Fill };
        SKPaint Make(bool bold, double pt, SKTextAlign align = SKTextAlign.Center) => new()
        {
            Color = SKColors.Black, IsAntialias = true, Typeface = TicketRenderer.Face(bold, false),
            TextSize = (float)(pt * 300 / 72), TextAlign = align,
        };
        static void FitTo(SKPaint p, string s, float limit)
        {
            var w = p.MeasureText(s);
            if (w > limit && w > 0)
            {
                float need = limit / w;
                if (need >= 0.78f) p.TextScaleX = need;
                else { p.TextScaleX = 0.78f; p.TextSize *= need / 0.78f; }
            }
        }

        var name = (d.Name ?? "").Trim();
        var number = d.NumberText;
        var stamp = (d.TimestampText ?? "").Trim();

        // Top header: monochrome raffle ticket icon (68×44 dots) + angler name
        const float iconW = 68f, iconH = 44f, iconGap = 14f;
        using var namePaint = Make(true, 14, SKTextAlign.Left);
        FitTo(namePaint, name, maxW - iconW - iconGap);
        using var numPaint = Make(true, 8.5, SKTextAlign.Center);
        using var stampPaint = Make(false, 8, SKTextAlign.Center);

        var footerText = stamp.Length > 0 ? $"{number}  •  {stamp}" : number;
        FitTo(numPaint, number, maxW * 0.48f);
        FitTo(stampPaint, stamp, maxW * 0.56f);

        BitMatrix? bc = null;
        int module = 0;
        if (d.Code.Trim().Length > 0)
        {
            try { bc = Code128(d.Code.Trim()); module = ModuleWidth(bc.Width, maxW); } catch { bc = null; }
        }
        const float barH = 104f;
        static float H(SKPaint p) => -p.FontMetrics.Ascent + p.FontMetrics.Descent;
        float topH = MathF.Max(iconH, name.Length > 0 ? H(namePaint) : 0);
        float footH = MathF.Max(H(numPaint), H(stampPaint));
        const float gapTop = 10f, gapFoot = 10f;
        float total = topH + (bc != null ? gapTop + barH : 0) + gapFoot + footH;
        float y = MathF.Max(4, (Height - total) / 2f);

        // Draw icon + name centered together on the top row
        float nameW = name.Length > 0 ? namePaint.MeasureText(name) : 0;
        float rowW = iconW + (nameW > 0 ? iconGap + nameW : 0);
        float rx = MathF.Max(pad, cx - rowW / 2f);
        float iconY = y + (topH - iconH) / 2f;
        DrawRaffleIcon(c, rx, iconY, iconW, iconH, black);
        if (name.Length > 0)
        {
            float nameBase = y + (topH - H(namePaint)) / 2f - namePaint.FontMetrics.Ascent;
            c.DrawText(name, rx + iconW + iconGap, nameBase, namePaint);
        }
        y += topH;

        // Draw Code 128 barcode
        if (bc != null)
        {
            y += gapTop;
            float bw = bc.Width * module, bx = MathF.Round(cx - bw / 2f);
            for (int x = 0; x < bc.Width; x++)
                if (bc[x, 0]) c.DrawRect(bx + x * module, y, module, barH, black);
            y += barH;
        }

        // Draw badge number (with solid underscore bar) and timestamp cleanly on the bottom row
        y += gapFoot;
        float footBase = y - numPaint.FontMetrics.Ascent;
        if (stamp.Length > 0)
        {
            float sepW = stampPaint.MeasureText("  •  ");
            float numW = numPaint.MeasureText(number);
            float stW = stampPaint.MeasureText(stamp);
            float combined = numW + sepW + stW;
            if (combined > maxW)
            {
                float s = maxW / combined;
                numPaint.TextSize *= s; stampPaint.TextSize *= s;
                sepW = stampPaint.MeasureText("  •  ");
                numW = numPaint.MeasureText(number);
                stW = stampPaint.MeasureText(stamp);
                combined = numW + sepW + stW;
            }
            float fx = MathF.Round(cx - combined / 2f);
            DrawNumber(c, number, fx + numW / 2f, footBase, numPaint, black);
            stampPaint.TextAlign = SKTextAlign.Left;
            c.DrawText("  •  " + stamp, fx + numW, footBase, stampPaint);
        }
        else
        {
            DrawNumber(c, number, cx, footBase, numPaint, black);
        }
        return bmp;
    }

    /// <summary>Full raffle ticket label as held, 732 × 343 (62 × 29 mm).</summary>
    public static SKBitmap RenderRaffleTicketLabel(RaffleTicketData d)
    {
        var label = new SKBitmap(LabelWidth, LabelHeight, SKColorType.Rgba8888, SKAlphaType.Premul);
        label.Erase(SKColors.White);
        using var printable = RenderRaffleTicket(d);
        using var c = new SKCanvas(label);
        c.DrawBitmap(printable, QlRaster.UnprintableSide, LabelTop);
        return label;
    }

    public static byte[] RenderRaffleTicketPng(RaffleTicketData d)
    {
        using var bmp = RenderRaffleTicketLabel(d);
        using var img = SKImage.FromBitmap(bmp);
        using var data = img.Encode(SKEncodedImageFormat.Png, 100);
        return data.ToArray();
    }
}
