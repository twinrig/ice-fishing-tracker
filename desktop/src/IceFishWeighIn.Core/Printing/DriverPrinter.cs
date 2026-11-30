using System.Drawing;
using System.Drawing.Printing;

namespace IceFishWeighIn.Core.Printing;

/// <summary>Normal Windows-driver printing (e.g. the MFC-J5010DW inkjet for alpha testing, or a QL through
/// its driver). No print dialog (StandardPrintController). The ticket prints at actual size, 62 x 85 mm.</summary>
public static class DriverPrinter
{
    public static IReadOnlyList<string> InstalledPrinters()
    {
        if (!OperatingSystem.IsWindows()) return [];
        try { return PrinterSettings.InstalledPrinters.Cast<string>().ToList(); } catch { return []; }
    }

    public static bool Exists(string name) =>
        OperatingSystem.IsWindows() && InstalledPrinters().Any(p => string.Equals(p, name, StringComparison.OrdinalIgnoreCase));

    /// <param name="paper">"letter" = top-left of the printer's default paper; "label" = 62x85 mm page (QL driver).</param>
    /// <param name="heightHundredths">Page height in 1/100 inch: 335 for the 85 mm ticket, 350 for a 3.5 in badge card.</param>
    public static void Print(string printerName, byte[] ticketPng, string paper, int heightHundredths = 335, string documentName = "Ice Fish Fest ticket")
    {
        if (!OperatingSystem.IsWindows()) throw new PrintException("Windows printing only works on Windows.", sent: false);
        using var ms = new MemoryStream(ticketPng);
        using var img = new Bitmap(ms);
        using var doc = new PrintDocument();
        doc.PrinterSettings.PrinterName = printerName;
        if (!doc.PrinterSettings.IsValid) throw new PrintException($"Printer \"{printerName}\" not found.", sent: false);
        doc.DocumentName = documentName;
        doc.PrintController = new StandardPrintController(); // no "Printing…" dialog
        doc.OriginAtMargins = false;
        doc.DefaultPageSettings.Color = false;
        doc.DefaultPageSettings.Margins = new Margins(0, 0, 0, 0);
        doc.DefaultPageSettings.Landscape = false;
        const int wHund = 244; // 62 mm in 1/100 inch
        int hHund = heightHundredths; // 85 mm ticket = 335
        if (string.Equals(paper, "label", StringComparison.OrdinalIgnoreCase))
        {
            var match = doc.PrinterSettings.PaperSizes.Cast<PaperSize>()
                .FirstOrDefault(p => Math.Abs(p.Width - wHund) <= 4 && (p.Height == 0 || p.Height >= hHund - 4))
                ?? doc.PrinterSettings.PaperSizes.Cast<PaperSize>().FirstOrDefault(p => p.PaperName.Contains("62", StringComparison.Ordinal));
            doc.DefaultPageSettings.PaperSize = match ?? new PaperSize(hHund == 335 ? "Ticket 62x85mm" : $"Label 62mm x {hHund / 100.0:0.##}in", wHund, hHund);
        }
        doc.PrintPage += (_, e) =>
        {
            var g = e.Graphics!;
            g.PageUnit = GraphicsUnit.Display; // 1/100 inch
            g.InterpolationMode = System.Drawing.Drawing2D.InterpolationMode.NearestNeighbor;
            // Hard margins: draw at the top-left of the printable area, actual size, never scaled to the page.
            g.DrawImage(img, new RectangleF(0, 0, wHund, hHund));
            e.HasMorePages = false;
        };
        try { doc.Print(); }
        catch (Exception ex) { throw new PrintException("Windows print failed: " + ex.Message, sent: true, ex); }
    }
}
