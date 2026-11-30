using SkiaSharp;
using ZXing;
using ZXing.Common;
using ZXing.QrCode.Internal;

namespace IceFishWeighIn.Core.Printing;

/// <summary>What goes on a participant badge card (same content as the web's printParticipantCard()).</summary>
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
        return new() { TournamentName = t?.Name ?? "Tournament", Name = p.DisplayName, Details = string.Join(" • ", bits), Code = p.ParticipantCode ?? "" };
    }
}

/// <summary>Badge card, 62 mm wide x 3.5 in tall at 300 dpi (732 x 1050 px), black on white: tournament, name,
/// division / age / holes, CODE128 barcode, QR code (error correction H, like qrcodejs) and the number.</summary>
public static class BadgeRenderer
{
    public const int Width = QlRaster.TapeWidthDots; // 732
    public const int Height = 1050;                   // 3.5 in
    public const int HeightHundredths = 350;
    const float Left = QlRaster.UnprintableSide + 12, Right = Width - QlRaster.UnprintableSide - 12;

    public static BitMatrix Code128(string code) =>
        new MultiFormatWriter().encode(code, BarcodeFormat.CODE_128, 0, 1, new Dictionary<EncodeHintType, object> { [EncodeHintType.MARGIN] = 0 });

    public static BitMatrix Qr(string code) =>
        new MultiFormatWriter().encode(code, BarcodeFormat.QR_CODE, 0, 0, new Dictionary<EncodeHintType, object>
        { [EncodeHintType.ERROR_CORRECTION] = ErrorCorrectionLevel.H, [EncodeHintType.MARGIN] = 0 });

    public static SKBitmap Render(BadgeData d)
    {
        var bmp = new SKBitmap(Width, Height, SKColorType.Rgba8888, SKAlphaType.Premul);
        using var c = new SKCanvas(bmp);
        c.Clear(SKColors.White);
        float cx = Width / 2f, maxW = Right - Left, y = 40;
        using var black = new SKPaint { Color = SKColors.Black, IsAntialias = false, Style = SKPaintStyle.Fill };

        void Text(string s, bool bold, double pt, bool mono = false)
        {
            using var paint = new SKPaint
            {
                Color = SKColors.Black, IsAntialias = true, Typeface = TicketRenderer.Face(bold, mono),
                TextSize = (float)(pt * 300 / 72), TextAlign = SKTextAlign.Center,
            };
            var w = paint.MeasureText(s);
            if (w > maxW) paint.TextSize *= maxW / w;
            var m = paint.FontMetrics;
            y += -m.Ascent;
            c.DrawText(s, cx, y, paint);
            y += m.Descent + 10;
        }

        Text(d.TournamentName, true, 11);
        y += 8;
        Text(d.Name, true, 18);
        if (d.Details.Length > 0) Text(d.Details, false, 9);
        y += 20;

        if (d.Code.Length > 0)
        {
            var bc = Code128(d.Code);
            int module = Math.Max(2, Math.Min(5, (int)(maxW / (bc.Width + 20))));
            float bw = bc.Width * module, bx = MathF.Round(cx - bw / 2), bh = 170;
            for (int x = 0; x < bc.Width; x++)
                if (bc[x, 0]) c.DrawRect(bx + x * module, y, module, bh, black);
            y += bh + 30;

            var qr = Qr(d.Code);
            int cell = Math.Max(4, 300 / qr.Width);
            float qw = qr.Width * cell, qx = MathF.Round(cx - qw / 2);
            for (int qy = 0; qy < qr.Height; qy++)
                for (int qx2 = 0; qx2 < qr.Width; qx2++)
                    if (qr[qx2, qy]) c.DrawRect(qx + qx2 * cell, y + qy * cell, cell, cell, black);
            y += qw + 24;
        }
        Text(d.Code.Length > 0 ? d.Code : "pending", true, 14, mono: true);
        return bmp;
    }

    public static byte[] RenderPng(BadgeData d)
    {
        using var bmp = Render(d);
        using var img = SKImage.FromBitmap(bmp);
        using var data = img.Encode(SKEncodedImageFormat.Png, 100);
        return data.ToArray();
    }
}
