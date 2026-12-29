using IceFishWeighIn.Core;
using IceFishWeighIn.Core.Printing;

namespace IceFishWeighIn.Tests;

/// <summary>The Settings window's "Printer (this laptop)" card validates and merges through PrinterSettingsForm
/// (moved out of the old Settings window with identical rules and messages).</summary>
public class PrinterSettingsFormTests
{
    static StationSettings Station() => new()
    {
        Station = "B", AutoPrint = false, CheckForUpdates = false, Mode = "admin", ReporterName = "Pat",
        TournamentId = Guid.Parse("11111111-1111-1111-1111-111111111111"),
    };

    [Fact]
    public void RoundTripsDefaultsUnchanged()
    {
        var s = new StationSettings();
        var f = PrinterSettingsForm.From(s);
        Assert.Equal(PrintMode.Windows, f.Mode);
        Assert.Equal("usb", f.Target);
        Assert.Equal("QL-800", f.Model);
        Assert.Equal("56", f.LeftPins);
        Assert.True(f.Mirror);
        Assert.Equal("letter", f.Paper);
        Assert.Null(f.Apply(s, out var r));
        Assert.Equal(s.PrintMode, r.PrintMode); Assert.Equal(s.Printer, r.Printer); Assert.Equal(s.DirectTarget, r.DirectTarget);
        Assert.Equal(s.DirectModel, r.DirectModel); Assert.Equal(s.Paper, r.Paper); Assert.True(r.Ql1060nMirror);
        Assert.Equal(56, r.Ql1060nLeftPins); // an empty/default pins field stores the explicit default, as the old window did
    }

    [Fact]
    public void ApplyKeepsEveryNonPrinterField()
    {
        var s = Station();
        var f = PrinterSettingsForm.From(s) with { Mode = PrintMode.Direct, Printer = "Brother QL-500", Model = "QL-500", Paper = "dk11209" };
        Assert.Null(f.Apply(s, out var r));
        Assert.Equal("B", r.Station); Assert.False(r.AutoPrint); Assert.False(r.CheckForUpdates);
        Assert.Equal("admin", r.Mode); Assert.Equal("Pat", r.ReporterName); Assert.Equal(s.TournamentId, r.TournamentId);
        Assert.Equal(PrintMode.Direct, r.PrintMode); Assert.Equal("QL-500", r.DirectModel); Assert.Equal("dk11209", r.Paper);
        Assert.Equal("usb", r.DirectTarget);
        Assert.Equal(PrintMode.Windows, s.PrintMode); // the current settings object is not mutated
    }

    [Fact]
    public void ValidationMessagesMatchTheOldSettingsWindow()
    {
        var s = Station();
        var f = PrinterSettingsForm.From(s);
        Assert.Equal("Enter the Windows printer name.", (f with { Mode = PrintMode.Windows, Printer = " " }).Apply(s, out _));
        Assert.Equal("USB direct printing needs the Windows printer name.", (f with { Mode = PrintMode.Direct, Printer = "", Target = "usb" }).Apply(s, out _));
        Assert.Null((f with { Mode = PrintMode.Direct, Printer = "", Target = "192.168.1.51" }).Apply(s, out var r));
        Assert.Equal("tcp://192.168.1.51:9100", r.DirectTarget);
        Assert.Null((f with { Mode = PrintMode.Off, Printer = "" }).Apply(s, out _));
        Assert.StartsWith("Raster left margin must be 0–600", (f with { LeftPins = "601" }).Apply(s, out _));
        Assert.StartsWith("Raster left margin must be 0–600", (f with { LeftPins = "abc" }).Apply(s, out _));
        Assert.Null((f with { LeftPins = "544", Mirror = false }).Apply(s, out r));
        Assert.Equal(544, r.Ql1060nLeftPins); Assert.False(r.Ql1060nMirror);
    }

    [Fact]
    public void UnknownModelAndPaperFallBackLikeBefore()
    {
        var s = new StationSettings { DirectModel = "QL-9999", Paper = "weird" };
        var f = PrinterSettingsForm.From(s);
        Assert.Equal("QL-800", f.Model); Assert.Equal("letter", f.Paper);
        Assert.Equal("QL-500", PrinterSettingsForm.From(new StationSettings { DirectModel = "QL-550" }).Model);
        Assert.Equal("label", PrinterSettingsForm.From(new StationSettings { Paper = "LABEL" }).Paper);
    }

    [Fact]
    public void SettingsJsonWithoutPrinterKeysStillLoadsDefaults()
    {
        var path = Path.Combine(Path.GetTempPath(), "ifw-" + Guid.NewGuid() + ".json");
        File.WriteAllText(path, "{\"station\":\"A\",\"print_mode\":\"direct\",\"printer\":\"Brother QL-500\",\"direct_model\":\"QL-500\",\"paper\":\"dk11209\"}");
        try
        {
            var s = StationSettings.Load(path);
            var f = PrinterSettingsForm.From(s);
            Assert.Equal(PrintMode.Direct, f.Mode); Assert.Equal("QL-500", f.Model); Assert.Equal("dk11209", f.Paper);
            Assert.Equal("usb", f.Target); Assert.Equal("56", f.LeftPins); Assert.True(f.Mirror);
            Assert.Equal("A", s.Station); Assert.True(s.AutoPrint);
        }
        finally { File.Delete(path); }
    }
}
