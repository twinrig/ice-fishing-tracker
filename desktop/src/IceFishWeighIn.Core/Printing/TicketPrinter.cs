using SkiaSharp;
using System.Net.Sockets;

namespace IceFishWeighIn.Core.Printing;

public sealed record PrinterStatus(bool Ready, string Text);

/// <summary>Sends one ticket to the configured printer. Exactly one attempt per call — never retries
/// or falls back to another path on its own, so a ticket can't come out twice.</summary>
public sealed class TicketPrinter(Func<StationSettings> settings)
{
    public async Task PrintAsync(TicketData ticket, CancellationToken ct = default)
    {
        var s = settings();
        switch (s.PrintMode)
        {
            case PrintMode.Off:
                throw new PrintException("Printing is off (Settings).", sent: false);
            case PrintMode.Direct:
            {
                QlModel model;
                DirectTarget target;
                try { model = QlRaster.ResolveModel(s.DirectModel); target = DirectTarget.Parse(s.DirectTarget); }
                catch (Exception e) { throw new PrintException(e.Message, sent: false); }
                var job = await Task.Run(() => BuildJob(model, ticket, QlMedia.FromPaper(s.Paper), QlPack.For(model, s)), ct);
                if (target.IsTcp) await SendTcpAsync(target, job, ct);
                else await Task.Run(() => RawSpooler.Write(s.Printer, job), ct);
                break;
            }
            default:
            {
                var media = QlMedia.FromPaper(s.Paper);
                var png = await Task.Run(() => TicketRenderer.RenderPng(ticket, media), ct);
                await Task.Run(() => DriverPrinter.Print(s.Printer, png, s.Paper, media.HeightHundredths), ct);
                break;
            }
        }
    }

    /// <summary>Prints an angler ticket (62 × 29 mm: name, #, Code 128) through the same printer paths.
    /// One attempt, no fallback — same rules as tickets. Direct raster: DK-11209 die-cut or DK-22205
    /// continuous, whichever paper is selected (271 rows either way). Windows driver: the full 62 × 29 mm
    /// label image on a 62 × 29 mm page.</summary>
    public async Task PrintAnglerTicketAsync(BadgeData card, CancellationToken ct = default)
    {
        var s = settings();
        switch (s.PrintMode)
        {
            case PrintMode.Off:
                throw new PrintException("Printing is off (Settings).", sent: false);
            case PrintMode.Direct:
            {
                QlModel model;
                DirectTarget target;
                try { model = QlRaster.ResolveModel(s.DirectModel); target = DirectTarget.Parse(s.DirectTarget); }
                catch (Exception e) { throw new PrintException(e.Message, sent: false); }
                var media = QlMedia.FromPaper(s.Paper);
                var job = await Task.Run(() => BuildAnglerTicketJob(model, card, media, QlPack.For(model, s)), ct);
                if (target.IsTcp) await SendTcpAsync(target, job, ct);
                else await Task.Run(() => RawSpooler.Write(s.Printer, job), ct);
                break;
            }
            default:
            {
                var png = await Task.Run(() => BadgeRenderer.RenderPng(card), ct);
                await Task.Run(() => DriverPrinter.Print(s.Printer, png, s.Paper, BadgeRenderer.HeightHundredths, "Ice Fish Fest angler ticket"), ct);
                break;
            }
        }
    }

    /// <summary>Prints one physical raffle ticket (62 × 29 mm: raffle icon, angler name, Code 128 barcode, timestamp).</summary>
    public Task PrintRaffleTicketAsync(RaffleTicketData ticket, CancellationToken ct = default)
        => PrintRaffleTicketsAsync(ticket, 1, ct);

    /// <summary>Prints all raffle tickets of one purchase as a single multi-page job, in one attempt.</summary>
    public async Task PrintRaffleTicketsAsync(RaffleTicketData ticket, int quantity, CancellationToken ct = default)
    {
        if (quantity < 1) throw new PrintException("Quantity must be at least 1.", sent: false);
        var s = settings();
        try
        {
            switch (s.PrintMode)
            {
                case PrintMode.Off:
                    throw new PrintException("Printing is off (Settings).", sent: false);
                case PrintMode.Direct:
                {
                    QlModel model;
                    DirectTarget target;
                    try { model = QlRaster.ResolveModel(s.DirectModel); target = DirectTarget.Parse(s.DirectTarget); }
                    catch (Exception e) { throw new PrintException(e.Message, sent: false); }
                    var media = QlMedia.FromPaper(s.Paper);
                    var job = await Task.Run(() => BuildRaffleTicketsJob(model, ticket, quantity, media, QlPack.For(model, s)), ct);
                    if (target.IsTcp) await SendTcpAsync(target, job, ct, quantity);
                    else await Task.Run(() => RawSpooler.Write(s.Printer, job), ct);
                    break;
                }
                default:
                {
                    var png = await Task.Run(() => BadgeRenderer.RenderRaffleTicketPng(ticket), ct);
                    await Task.Run(() => DriverPrinter.Print(s.Printer, png, s.Paper, BadgeRenderer.HeightHundredths, "Ice Fish Fest raffle ticket", quantity), ct);
                    break;
                }
            }
        }
        catch (PrintException e) when (quantity > 1 && e.Sent)
        {
            throw new PrintException($"{e.Message} Some of the {quantity} raffle tickets may have printed. Check the printed tickets before printing any again.", sent: true, e);
        }
    }

    public static byte[] BuildRaffleTicketJob(QlModel model, RaffleTicketData ticket, QlMedia? media = null, QlPack? pack = null)
        => BuildRaffleTicketsJob(model, ticket, 1, media, pack);

    public static byte[] BuildRaffleTicketsJob(QlModel model, RaffleTicketData ticket, int quantity, QlMedia? media = null, QlPack? pack = null)
    {
        if (quantity < 1) throw new ArgumentOutOfRangeException(nameof(quantity));
        using var bmp = BadgeRenderer.RenderRaffleTicket(ticket);
        var rows = BadgeRenderer.ToPrintableRows(bmp);
        return QlRaster.BuildMultiPageJob(model, Enumerable.Repeat<IReadOnlyList<bool[]>>(rows, quantity).ToList(), media ?? QlMedia.Continuous62, pack);
    }

    public static byte[] BuildAnglerTicketJob(QlModel model, BadgeData card, QlMedia? media = null, QlPack? pack = null)
    {
        using var bmp = BadgeRenderer.Render(card);
        return QlRaster.BuildJob(model, BadgeRenderer.ToPrintableRows(bmp), media ?? QlMedia.Continuous62, pack);
    }

    public static byte[] BuildJob(QlModel model, TicketData ticket, QlMedia? media = null, QlPack? pack = null)
    {
        media ??= QlMedia.Continuous62;
        using var bmp = TicketRenderer.Render(ticket, media);
        return QlRaster.BuildJob(model, TicketRenderer.ToPrintableRows(bmp), media, pack);
    }

    /// <summary>Direct-only 696×271 DK-11209 calibration job (border, ruler, corner labels, diagonal).
    /// Uses the current Direct model and target, always die-cut media — the loaded roll must be DK-11209.</summary>
    public async Task PrintCalibrationAsync(CancellationToken ct = default)
    {
        var s = settings();
        if (s.PrintMode != PrintMode.Direct)
            throw new PrintException("The calibration pattern is a Direct raster job. Set Printing to Direct (tcp://…:9100 or USB).", sent: false);
        QlModel model;
        DirectTarget target;
        try { model = QlRaster.ResolveModel(s.DirectModel); target = DirectTarget.Parse(s.DirectTarget); }
        catch (Exception e) { throw new PrintException(e.Message, sent: false); }
        var job = await Task.Run(() => BuildCalibrationJob(model, QlPack.For(model, s)), ct);
        if (target.IsTcp) await SendTcpAsync(target, job, ct);
        else await Task.Run(() => RawSpooler.Write(s.Printer, job), ct);
    }

    public static byte[] BuildCalibrationJob(QlModel model, QlPack? pack = null)
    {
        using var bmp = TicketRenderer.RenderDk11209Calibration();
        return QlRaster.BuildJob(model, TicketRenderer.ToPrintableRows(bmp), QlMedia.Dk11209, pack);
    }

    public static Task SendTcpAsync(DirectTarget t, byte[] job, CancellationToken ct = default) => SendTcpAsync(t, job, ct, 1);

    static async Task SendTcpAsync(DirectTarget t, byte[] job, CancellationToken ct, int pages)
    {
        using var client = new TcpClient();
        using (var connectCts = CancellationTokenSource.CreateLinkedTokenSource(ct))
        {
            connectCts.CancelAfter(TimeSpan.FromSeconds(5));
            try { await client.ConnectAsync(t.Host, t.Port, connectCts.Token); }
            catch (Exception e) { throw new PrintException($"Can't reach the printer at {t}: {e.Message}", sent: false, e); }
        }
        try
        {
            using var writeCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            writeCts.CancelAfter(TimeSpan.FromSeconds(30 + 5 * (pages - 1))); // allow time for the printer to consume a multi-label job
            var stream = client.GetStream();
            await stream.WriteAsync(job, writeCts.Token);
            await stream.FlushAsync(writeCts.Token);
            client.Client.Shutdown(SocketShutdown.Send);
        }
        catch (Exception e) { throw new PrintException($"Printer at {t} stopped mid-ticket: {e.Message}", sent: true, e); }
    }

    public async Task<PrinterStatus> CheckAsync()
    {
        var s = settings();
        try
        {
            switch (s.PrintMode)
            {
                case PrintMode.Off: return new(false, "Printing off");
                case PrintMode.Direct:
                {
                    var model = QlRaster.ResolveModel(s.DirectModel);
                    var t = DirectTarget.Parse(s.DirectTarget);
                    if (t.IsTcp)
                    {
                        using var c = new TcpClient();
                        using var cts = new CancellationTokenSource(TimeSpan.FromMilliseconds(800));
                        try { await c.ConnectAsync(t.Host, t.Port, cts.Token); }
                        catch { return new(false, $"{model.Name} not reachable at {t.Host}"); }
                        return new(true, $"{model.Name} (direct, {t.Host}, {QlMedia.FromPaper(s.Paper).Name}) ready");
                    }
                    if (!OperatingSystem.IsWindows()) return new(false, "USB printing needs Windows");
                    return DriverPrinter.Exists(s.Printer) ? new(true, $"{model.Name} (direct, USB, {QlMedia.FromPaper(s.Paper).Name}) ready") : new(false, $"Printer not found: {s.Printer}");
                }
                default:
                    if (!OperatingSystem.IsWindows()) return new(false, "Windows printing needs Windows");
                    return DriverPrinter.Exists(s.Printer) ? new(true, $"{ShortName(s.Printer)} ready") : new(false, $"Printer not found: {s.Printer}");
            }
        }
        catch (Exception e) { return new(false, e.Message); }
    }

    public static string ShortName(string s)
    {
        var n = System.Text.RegularExpressions.Regex.Replace(s ?? "", @"^Brother\s+|\s+Printer$", "", System.Text.RegularExpressions.RegexOptions.IgnoreCase).Trim();
        return n.Length > 0 ? n : s ?? "printer";
    }
}
