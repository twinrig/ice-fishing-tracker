using Avalonia.Controls;
using IceFishWeighIn.Core;
using IceFishWeighIn.Core.Printing;
using static IceFishWeighIn.Ui;

namespace IceFishWeighIn;

/// <summary>Setup tab card "Printer (this laptop)": print mode, Windows printer, direct connection, QL model,
/// QL-1060N raster options, label/paper, auto-print, Test print and Print calibration pattern. These are saved in this
/// laptop's settings.json (not tournament data) – same keys and defaults as the old Settings window.
/// Station name and the update check stay in the Settings window.</summary>
sealed class PrinterSetupCard : UserControl
{
    readonly WeighInService _svc;
    readonly Action _saved;

    readonly ComboBox _mode = Combo([new("Direct", "Direct – Brother QL-800 / QL-500 / QL-1060N (fastest)"),
        new("Windows", "Windows printer driver (e.g. MFC-J5010DW inkjet)"), new("Off", "Off – don't print")], "Windows");
    readonly AutoCompleteBox _printer = new() { FilterMode = AutoCompleteFilterMode.Contains, MinimumPrefixLength = 0 };
    readonly TextBox _target = Box(null, "usb  or  tcp://192.168.1.115:9100");
    readonly ComboBox _model = Combo([new("QL-800", "QL-800 (also QL-810W / 810Wc / 820NWB)"),
        new("QL-500", "QL-500 (also QL-550)"), new("QL-1060N", "QL-1060N")], "QL-800");
    readonly TextBox _pins = Box(null, "56");
    readonly CheckBox _mirror = new() { Content = "Mirror horizontally" };
    readonly ComboBox _paper = Combo([new("letter", "Letter – ticket at actual size, top-left of the page (inkjet)"),
        new("label", "Label – 62 mm continuous DK-22205, 62 × 85 mm ticket"),
        new("dk11209", "DK-11209 – 62 × 29 mm die-cut address label")], "letter");
    readonly StackPanel _directPanel, _advancedPanel, _paperPanel;
    readonly CheckBox _autoPrint = new() { Content = "Print a ticket automatically after each weigh-in" };
    readonly Button _test, _calibrate;
    readonly TextBlock _msg = Msg();

    public PrinterSetupCard(WeighInService svc, Action saved)
    {
        _svc = svc; _saved = saved;
        _advancedPanel = Col(6,
            Text("Advanced (QL-1060N raster)", 13, true),
            Hint("Raster left margin, in pins on the 1296-pin head (default 56). Mirror horizontally is on by default — this printer's 1296-pin head writes the 62 mm row reversed. The official manual lists margin 544, which printed only ~208 dots at one end of the label."),
            _pins, _mirror);
        _directPanel = Col(8,
            Hint("Connection: usb (through the Windows queue named above) or tcp://IP:9100 for a networked QL-1060N"),
            _target, Text("Model", 13, true), _model, _advancedPanel);
        _paperPanel = Col(8,
            Text("Label / paper", 13, true), _paper,
            Hint("Direct (QL raster) uses Label (DK-22205) or DK-11209. Letter is for the Windows inkjet path (Direct treats it as DK-22205). The loaded roll must match, or the QL flashes red."));
        _test = Btn("Test print", () => Test(calibration: false));
        _calibrate = Btn("Print calibration pattern", () => Test(calibration: true));

        var body = Col(8,
            Hint("Saved on this laptop only (not tournament data). Station name and the update check are in the header's Settings window."),
            Text("Printing", 13, true), _mode,
            Text("Windows printer name (exactly as in Settings → Printers & scanners)", 13, true), _printer,
            _directPanel, _paperPanel, _autoPrint,
            Row(Btn("Save printer settings", Save, "primary"), _test, _calibrate), _msg);
        Content = Card(body, "Printer (this laptop)");

        _mode.SelectionChanged += (_, _) => UpdateVisibility();
        _model.SelectionChanged += (_, _) => UpdateVisibility();
        Load();
    }

    /// <summary>Fill the controls from this laptop's saved settings.</summary>
    public void Load()
    {
        var f = PrinterSettingsForm.From(_svc.Settings);
        SelectTag(_mode, f.Mode.ToString());
        _printer.ItemsSource = DriverPrinter.InstalledPrinters();
        _printer.Text = f.Printer;
        _target.Text = f.Target;
        SelectTag(_model, f.Model);
        _pins.Text = f.LeftPins;
        _mirror.IsChecked = f.Mirror;
        SelectTag(_paper, f.Paper);
        _autoPrint.IsChecked = _svc.Settings.AutoPrint;
        _msg.Text = "";
        UpdateVisibility();
    }

    static void SelectTag(ComboBox c, string tag) =>
        c.SelectedItem = c.Items.OfType<ComboBoxItem>().FirstOrDefault(i => (string?)i.Tag == tag) ?? c.Items.OfType<ComboBoxItem>().First();

    void UpdateVisibility()
    {
        var mode = TagOf(_mode);
        _directPanel.IsVisible = mode == "Direct";
        _paperPanel.IsVisible = mode != "Off";
        _test.IsEnabled = mode != "Off";
        _calibrate.IsEnabled = mode == "Direct";
        _advancedPanel.IsVisible = mode == "Direct" && TagOf(_model) == "QL-1060N";
    }

    PrinterSettingsForm Form() => new(Enum.Parse<PrintMode>(TagOf(_mode) ?? "Windows"), _printer.Text ?? "", _target.Text ?? "",
        TagOf(_model) ?? "QL-800", _pins.Text ?? "", _mirror.IsChecked == true, TagOf(_paper) ?? "letter");

    async Task Save()
    {
        if (!_svc.AdminMode) { Say(_msg, "Admin only", false); return; }
        if (Form().Apply(_svc.Settings, out var ns) is { } err) { Say(_msg, err, false); return; }
        ns.AutoPrint = _autoPrint.IsChecked == true;
        _svc.SaveSettings(ns);
        Say(_msg, "Printer settings saved on this laptop.");
        _saved();
        await Task.CompletedTask;
    }

    async Task Test(bool calibration)
    {
        // Prints with what is on screen (even before Save), like the old Settings window.
        if (Form().Apply(_svc.Settings, out var ns) is { } err) { Say(_msg, err, false); return; }
        Say(_msg, "Printing…");
        try
        {
            var printer = new TicketPrinter(() => ns);
            if (calibration)
            {
                await printer.PrintCalibrationAsync();
                Say(_msg, "Sent. A calibration label should come out on the DK-11209 roll (border, TOP-LEFT / BOTTOM-RIGHT, ruler). Load that roll first or the printer may flash red.");
            }
            else
            {
                await printer.PrintAsync(TicketData.TestTicket(ns.Station));
                Say(_msg, "Sent. A TEST PRINT ticket should come out now.");
            }
        }
        catch (Exception e) { Say(_msg, e.Message, false); }
    }
}
