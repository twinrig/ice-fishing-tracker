using System.Net;
using System.Net.Sockets;
using IceFishWeighIn.Core;
using IceFishWeighIn.Core.Printing;

namespace IceFishWeighIn.Tests;

/// <summary>Issue "weigh 2": Brother QL auto-cut bytes and the backup / audit printer.</summary>
public class BackupPrinterTests
{
    static List<bool[]> Rows(int n) => Enumerable.Range(0, n).Select(_ => new bool[QlRaster.PrintableDots]).ToList();

    /// <summary>Returns the bytes after invalidate + ESC @ + ESC i a + ESC i z, i.e. starting at ESC i M.</summary>
    static byte[] AfterPrintInfo(QlModel m, byte[] job)
    {
        int p = m.InvalidateBytes + 2 + 4 + 13;
        return job[p..];
    }

    [Theory]
    [InlineData("QL-1060N", "dk11209")]
    [InlineData("QL-1060N", "label")]
    [InlineData("QL-800", "dk11209")]
    [InlineData("QL-800", "label")]
    [InlineData("QL-500", "dk11209")]
    [InlineData("QL-500", "label")]
    public void CutCommandsAreSetWhenAutoCutOnAndClearedWhenOff(string model, string paper)
    {
        var m = QlRaster.ResolveModel(model);
        var media = QlMedia.FromPaper(paper);
        var rows = Rows(media.IsDieCut ? 271 : 400);
        var on = AfterPrintInfo(m, QlRaster.BuildJob(m, rows, media, QlPack.Default));
        var onExplicit = AfterPrintInfo(m, QlRaster.BuildJob(m, rows, media, new QlPack(AutoCut: true)));
        var off = AfterPrintInfo(m, QlRaster.BuildJob(m, rows, media, new QlPack(AutoCut: false)));

        Assert.Equal(new byte[] { 0x1B, 0x69, 0x4D, 0x40, 0x1B, 0x69, 0x41, 0x01, 0x1B, 0x69, 0x4B, 0x08 }, on[..12]);
        Assert.Equal(on, onExplicit); // default stays byte-identical
        Assert.Equal(new byte[] { 0x1B, 0x69, 0x4D, 0x00, 0x1B, 0x69, 0x41, 0x00, 0x1B, 0x69, 0x4B, 0x00 }, off[..12]);
        // Everything else (feed margin, raster data, end byte) is unchanged.
        Assert.Equal(on[12..], off[12..]);
        Assert.Equal(0x1A, off[^1]);
    }

    [Fact]
    public void PrimarySettingsKeepCuttingAndBackupDefaultsToNoCut()
    {
        var primary = new StationSettings { DirectModel = "QL-1060N" };
        Assert.True(QlPack.For(QlRaster.QL1060N, primary).AutoCut);
        var backup = new BackupPrinterSettings { Enabled = true, Model = "QL-1060N" };
        Assert.False(backup.AutoCut);
        Assert.False(QlPack.For(QlRaster.QL1060N, backup.ToStationSettings(primary)).AutoCut);
        backup.AutoCut = true;
        Assert.True(QlPack.For(QlRaster.QL1060N, backup.ToStationSettings(primary)).AutoCut);
    }

    [Fact]
    public void SettingsWithoutBackupPrinterLoadAsDisabled()
    {
        var path = Path.Combine(Path.GetTempPath(), "ifw-test-" + Guid.NewGuid().ToString("N"), "settings.json");
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, """{ "station": "1", "print_mode": "direct", "printer": "Brother QL-800", "direct_target": "usb", "direct_model": "QL-800", "paper": "dk11209", "auto_print": true }""");
        var s = StationSettings.Load(path);
        Assert.Null(s.BackupPrinter);
        Assert.False(s.BackupPrinter?.Enabled ?? false);
        Assert.Equal("1", s.Station);
        Assert.Equal(PrintMode.Direct, s.PrintMode);

        File.WriteAllText(path, """{ "station": "2", "backup_printer": { "enabled": true, "printer_target": "tcp://192.168.8.51:9100", "model": "QL-1060N" } }""");
        var b = StationSettings.Load(path).BackupPrinter!;
        Assert.True(b.Enabled);
        Assert.False(b.AutoCut);
        Assert.Equal(PrintMode.Direct, b.PrintMode);
        Assert.Equal("QL-1060N", b.Model);
        Assert.Equal("dk11209", b.Paper);

        b.AutoCut = true; b.LeftMargin = 60; b.Mirror = false;
        var s2 = StationSettings.Load(path); s2.BackupPrinter = b; s2.Save(path);
        var json = File.ReadAllText(path);
        Assert.Contains("\"backup_printer\"", json);
        Assert.Contains("\"auto_cut\": true", json);
        Assert.DoesNotContain("raster_left_pins_override", json);
        var back = StationSettings.Load(path).BackupPrinter!;
        Assert.Equal(60, back.LeftMargin);
        Assert.False(back.Mirror);
        Assert.True(back.AutoCut);
    }
}

/// <summary>A tiny TCP "printer" that records the bytes it receives.</summary>
sealed class FakePrinter : IDisposable
{
    readonly TcpListener _l;
    public List<byte[]> Jobs { get; } = [];
    public int Port => ((IPEndPoint)_l.LocalEndpoint).Port;
    public FakePrinter()
    {
        _l = new TcpListener(IPAddress.Loopback, 0);
        _l.Start();
        _ = Task.Run(async () =>
        {
            try
            {
                while (true)
                {
                    using var c = await _l.AcceptTcpClientAsync();
                    using var ms = new MemoryStream();
                    await c.GetStream().CopyToAsync(ms);
                    lock (Jobs) Jobs.Add(ms.ToArray());
                }
            }
            catch { }
        });
    }
    public int Count { get { lock (Jobs) return Jobs.Count; } }
    public async Task WaitFor(int n)
    {
        for (int i = 0; i < 100 && Count < n; i++) await Task.Delay(50);
    }
    public void Dispose() => _l.Stop();
}

public class BackupDispatchTests : IDisposable
{
    readonly string _dir = Path.Combine(Path.GetTempPath(), "ifw-backup-" + Guid.NewGuid().ToString("N"));
    public void Dispose() { try { Directory.Delete(_dir, true); } catch { } }

    static int FreePort()
    {
        var l = new TcpListener(IPAddress.Loopback, 0); l.Start();
        int p = ((IPEndPoint)l.LocalEndpoint).Port; l.Stop(); return p;
    }

    WeighInService Make(string primaryTarget, BackupPrinterSettings? backup)
    {
        Directory.CreateDirectory(_dir);
        var s = new StationSettings { PrintMode = PrintMode.Direct, DirectModel = "QL-1060N", DirectTarget = primaryTarget, Paper = "dk11209", BackupPrinter = backup };
        s.Save(Path.Combine(_dir, "settings.json"));
        var svc = new WeighInService(new SupabaseClient(url: "http://127.0.0.1:9"), new LocalStore(_dir));
        svc.Data.Tournament = new Tournament { Name = "Sample Derby" };
        return svc;
    }

    static Catch SampleCatch() => new() { Id = Guid.NewGuid(), WeightLbs = 4.35m, TicketNo = 3, WeighedAt = DateTimeOffset.Now, Status = "active" };

    [Fact]
    public async Task WeighInPrintsToPrimaryAndBackupWhenEnabled()
    {
        using var primary = new FakePrinter();
        using var backup = new FakePrinter();
        var svc = Make($"tcp://127.0.0.1:{primary.Port}", new BackupPrinterSettings { Enabled = true, PrinterTarget = $"tcp://127.0.0.1:{backup.Port}", Model = "QL-800" });
        await svc.PrintAsync(SampleCatch(), withBackup: true);
        await primary.WaitFor(1); await backup.WaitFor(1);
        Assert.Equal(1, primary.Count);
        Assert.Equal(1, backup.Count);
        Assert.Null(svc.BackupWarning);
        // primary cuts, backup does not
        var pj = primary.Jobs[0]; var bj = backup.Jobs[0];
        Assert.True(Contains(pj, [0x1B, 0x69, 0x4D, 0x40]));
        Assert.True(Contains(bj, [0x1B, 0x69, 0x4D, 0x00]));
        Assert.True(Contains(bj, [0x1B, 0x69, 0x4B, 0x00]));
    }

    [Fact]
    public async Task BackupFailureDoesNotFailPrimaryAndReturnsWarning()
    {
        using var primary = new FakePrinter();
        var svc = Make($"tcp://127.0.0.1:{primary.Port}", new BackupPrinterSettings { Enabled = true, PrinterTarget = $"tcp://127.0.0.1:{FreePort()}" });
        var c = SampleCatch();
        await svc.PrintAsync(c, withBackup: true); // must not throw
        await primary.WaitFor(1);
        Assert.Equal(1, primary.Count);
        Assert.NotNull(svc.BackupWarning);
        Assert.Contains("Backup / audit printer failed", svc.BackupWarning);
        Assert.Equal(1, svc.TimesPrinted(c.Id));
    }

    [Fact]
    public async Task ReprintAndAnglerTicketOnlyHitPrimary()
    {
        using var primary = new FakePrinter();
        using var backup = new FakePrinter();
        var svc = Make($"tcp://127.0.0.1:{primary.Port}", new BackupPrinterSettings { Enabled = true, PrinterTarget = $"tcp://127.0.0.1:{backup.Port}" });
        await svc.PrintAsync(SampleCatch()); // reprint / manual print path
        await svc.PrintBadgeAsync(new Participant { DisplayName = "Jane Sample", ParticipantCode = "2026_00042" });
        await primary.WaitFor(2); await Task.Delay(300);
        Assert.Equal(2, primary.Count);
        Assert.Equal(0, backup.Count);
    }

    [Fact]
    public async Task DisabledBackupIsNotUsed()
    {
        using var primary = new FakePrinter();
        using var backup = new FakePrinter();
        var svc = Make($"tcp://127.0.0.1:{primary.Port}", new BackupPrinterSettings { Enabled = false, PrinterTarget = $"tcp://127.0.0.1:{backup.Port}" });
        await svc.PrintAsync(SampleCatch(), withBackup: true);
        await primary.WaitFor(1); await Task.Delay(300);
        Assert.Equal(1, primary.Count);
        Assert.Equal(0, backup.Count);
        Assert.Null(svc.BackupWarning);
    }

    static bool Contains(byte[] hay, byte[] needle) => hay.AsSpan().IndexOf(needle) >= 0;
}
