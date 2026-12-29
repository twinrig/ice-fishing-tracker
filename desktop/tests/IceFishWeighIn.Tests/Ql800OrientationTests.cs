using IceFishWeighIn.Core;
using IceFishWeighIn.Core.Printing;

namespace IceFishWeighIn.Tests;

public class Ql800OrientationTests
{
    static StationSettings Saved(string model)
    {
        var dir = Path.Combine(Path.GetTempPath(), "ifw-ql800-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            var path = Path.Combine(dir, "settings.json");
            File.WriteAllText(path, $$"""
                {
                  "print_mode": "direct",
                  "printer": "Brother {{model}}",
                  "direct_target": "usb",
                  "direct_model": "{{model}}",
                  "ql1060n_left_pins": 56,
                  "ql1060n_mirror": true,
                  "paper": "dk11209"
                }
                """);
            return StationSettings.Load(path);
        }
        finally { Directory.Delete(dir, true); }
    }

    static byte[] Job(string kind, QlModel model, QlMedia media, QlPack pack) => kind switch
    {
        "ticket" => TicketPrinter.BuildJob(model, TicketData.TestTicket("A"), media, pack),
        "calibration" => TicketPrinter.BuildCalibrationJob(model, pack),
        "angler" => TicketPrinter.BuildAnglerTicketJob(model, new BadgeData { Name = "Jane Sample", Code = "2027_00042" }, media, pack),
        "raffle" => TicketPrinter.BuildRaffleTicketJob(model, new RaffleTicketData { Name = "Jane Sample", Code = "2027_00042", PurchasedAt = new DateTimeOffset(2026, 12, 28, 20, 0, 0, TimeSpan.FromHours(-6)) }, media, pack),
        _ => throw new ArgumentException(kind),
    };

    public static IEnumerable<object[]> Cases()
    {
        foreach (var model in new[] { "QL-800", "QL-500" })
        foreach (var kind in new[] { "ticket", "calibration", "angler", "raffle" })
        foreach (var paper in new[] { "dk11209", "label" })
            yield return [model, kind, paper];
    }

    [Theory]
    [MemberData(nameof(Cases))]
    public void SavedSettingsReverseEveryRasterRowOnQl800AndQl500(string modelName, string kind, string paper)
    {
        var s = Saved(modelName);
        s.Paper = paper;
        var model = QlRaster.ResolveModel(s.DirectModel);
        var media = QlMedia.FromPaper(paper);
        var actual = Job(kind, model, media, QlPack.For(model, s));
        var original = Job(kind, model, media, new QlPack(LeftPins: 12, Mirror: false));

        Assert.Equal(original.Length, actual.Length);
        int start = original.AsSpan().IndexOf(new byte[] { 0x67, 0x00, 90 });
        Assert.True(start > 0);
        Assert.Equal(original[..start], actual[..start]);
        int rows = 0;
        bool differs = false;
        for (int p = start; p < original.Length - 1; p += 93)
        {
            Assert.Equal(new byte[] { 0x67, 0x00, 90 }, actual[p..(p + 3)]);
            for (int pin = 0; pin < 720; pin++)
            {
                bool expected = false;
                if (pin >= 12 && pin < 708)
                {
                    int source = 12 + 695 - (pin - 12);
                    expected = (original[p + 3 + source / 8] & (0x80 >> (source % 8))) != 0;
                }
                bool got = (actual[p + 3 + pin / 8] & (0x80 >> (pin % 8))) != 0;
                Assert.Equal(expected, got);
                differs |= got != ((original[p + 3 + pin / 8] & (0x80 >> (pin % 8))) != 0);
            }
            rows++;
        }
        Assert.True(rows > 0);
        Assert.True(differs);
    }

    [Theory]
    [InlineData("QL-800", null, true)]
    [InlineData("QL-500", null, true)]
    [InlineData("QL-800", false, false)]
    [InlineData("QL-800", true, true)]
    [InlineData("QL-500", false, false)]
    public void BackupPrinterUsesModelDefaultUnlessOverridden(string modelName, bool? mirror, bool expected)
    {
        var primary = Saved("QL-800");
        var backup = new BackupPrinterSettings { Enabled = true, Model = modelName, Mirror = mirror, AutoCut = false };
        var s = backup.ToStationSettings(primary);
        var model = QlRaster.ResolveModel(s.DirectModel);
        var pack = QlPack.For(model, s);
        Assert.Equal(expected, pack.ResolveMirror(model));
        Assert.False(pack.AutoCut);

        var row = new bool[696];
        row[0] = true;
        var line = QlRaster.PackRow(model, row, pack);
        int pin = expected ? 707 : 12;
        Assert.Equal(0x80 >> (pin % 8), line[pin / 8]);
        Assert.Equal(1, line.Count(b => b != 0));
    }
}
