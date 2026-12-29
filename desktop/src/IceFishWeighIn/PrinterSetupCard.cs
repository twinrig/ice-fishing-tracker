using Avalonia.Controls;
using IceFishWeighIn.Core;
using IceFishWeighIn.Core.Printing;
using static IceFishWeighIn.Ui;

namespace IceFishWeighIn;

/// <summary>Settings window card "Printer (this laptop)": print mode, Windows printer, direct connection, QL model,
/// QL-1060N raster options, label/paper, auto-print, Test print and Print calibration pattern. These are saved in this
/// laptop's settings.json (not tournament data) – same keys and defaults as the old Settings window.
/// Station name and the update check are in the same window.</summary>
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

    // Backup / audit printer (settings.json "backup_printer").
    readonly CheckBox _bEnabled = new() { Content = "Enabled – print a second copy of each weigh-in ticket on the backup printer" };
    readonly ComboBox _bMode = Combo([new("Direct", "Direct – Brother QL-800 / QL-500 / QL-1060N"),
        new("Windows", "Windows printer driver")], "Direct");
    readonly AutoCompleteBox _bPrinter = new() { FilterMode = AutoCompleteFilterMode.Contains, MinimumPrefixLength = 0 };
    readonly TextBox _bTarget = Box(null, "usb  or  tcp://192.168.1.116:9100");
    readonly ComboBox _bModel = Combo([new("QL-800", "QL-800 (also QL-810W / 810Wc / 820NWB)"),
        new("QL-500", "QL-500 (also QL-550)"), new("QL-1060N", "QL-1060N")], "QL-800");
    readonly ComboBox _bPaper = Combo([new("dk11209", "DK-11209 – 62 × 29 mm die-cut address label"),
        new("label", "Label – 62 mm continuous DK-22205, 62 × 85 mm ticket"),
        new("letter", "Letter – ticket at actual size, top-left of the page (inkjet)")], "dk11209");
    readonly TextBox _bPins = Box(null, "blank = default");
    readonly CheckBox _bMirror = new() { IsThreeState = true, Content = "Mirror horizontally (blank = printer default)" };
    readonly CheckBox _bAutoCut = new() { Content = "Auto-cut after each ticket (unchecked = copies stay on one strip)" };
    readonly StackPanel _bFields, _bDirect, _bAdvanced;
    readonly Button _bTest;
    readonly TextBlock _bMsg = Msg();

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

        _bAdvanced = Col(6, Text("Left margin (pins, Direct raster)", 13, true), _bPins, _bMirror);
        _bDirect = Col(8, Hint("Connection: usb (through the Windows queue named above) or tcp://IP:9100"), _bTarget,
            Text("Model", 13, true), _bModel, _bAdvanced);
        _bTest = Btn("Test backup printer", TestBackup);
        _bFields = Col(8,
            Text("Printing", 13, true), _bMode,
            Text("Windows printer name (exactly as in Settings → Printers & scanners)", 13, true), _bPrinter,
            _bDirect,
            Text("Label / paper", 13, true), _bPaper,
            _bAutoCut,
            Row(_bTest), _bMsg);
        var backup = new Border
        {
            BorderBrush = Avalonia.Media.Brushes.LightGray, BorderThickness = new Avalonia.Thickness(1),
            CornerRadius = new Avalonia.CornerRadius(6), Padding = new Avalonia.Thickness(12), Margin = new Avalonia.Thickness(0, 6, 0, 0),
            Child = Col(8,
                Text("Backup / audit printer", 15, true),
                Hint("Optional. When enabled, each new weigh-in also prints a copy on this printer, using its own settings. Reprints and angler tickets go to the primary printer only. If the backup printer fails, the weigh-in still saves and a warning shows on the weigh-in screen."),
                _bEnabled, _bFields),
        };

        var body = Col(8,
            Hint("Saved on this laptop only (not tournament data)."),
            Text("Printing", 13, true), _mode,
            Text("Windows printer name (exactly as in Settings → Printers & scanners)", 13, true), _printer,
            _directPanel, _paperPanel, _autoPrint,
            Row(Btn("Save printer settings", Save, "primary"), _test, _calibrate), _msg,
            backup);
        Content = Card(body, "Printer (this laptop)");

        _mode.SelectionChanged += (_, _) => UpdateVisibility();
        _model.SelectionChanged += (_, _) => UpdateVisibility();
        _bMode.SelectionChanged += (_, _) => UpdateVisibility();
        _bModel.SelectionChanged += (_, _) => UpdateVisibility();
        _bEnabled.IsCheckedChanged += (_, _) => UpdateVisibility();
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
        LoadBackup(_svc.Settings.BackupPrinter ?? new BackupPrinterSettings());
        _bMsg.Text = "";
        UpdateVisibility();
        _initial = Snapshot();
    }

    string? _initial;

    string Snapshot() => System.Text.Json.JsonSerializer.Serialize(new object?[]
    {
        TagOf(_mode), _printer.Text ?? "", _target.Text ?? "", TagOf(_model), _pins.Text ?? "", _mirror.IsChecked, TagOf(_paper), _autoPrint.IsChecked,
        _bEnabled.IsChecked, TagOf(_bMode), _bPrinter.Text ?? "", _bTarget.Text ?? "", TagOf(_bModel), TagOf(_bPaper),
        _bPins.Text ?? "", _bMirror.IsChecked, _bAutoCut.IsChecked,
    });

    /// <summary>True when the printer controls differ from what was loaded or last saved.</summary>
    public bool HasChanges => _initial != Snapshot();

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
        var bm = TagOf(_bMode);
        // fields stay editable while disabled so the backup printer can be configured and test-printed first
        _bDirect.IsVisible = bm == "Direct";
        _bAdvanced.IsVisible = bm == "Direct";
    }

    void LoadBackup(BackupPrinterSettings b)
    {
        _bEnabled.IsChecked = b.Enabled;
        SelectTag(_bMode, b.PrintMode == PrintMode.Windows ? "Windows" : "Direct");
        _bPrinter.ItemsSource = DriverPrinter.InstalledPrinters();
        _bPrinter.Text = b.WindowsPrinterName;
        _bTarget.Text = b.PrinterTarget;
        SelectTag(_bModel, QlRaster.ResolveModelOrNull(b.Model)?.Name ?? "QL-800");
        var paper = (b.Paper ?? "").ToLowerInvariant();
        SelectTag(_bPaper, paper is "label" or "letter" ? paper : "dk11209");
        _bPins.Text = b.LeftMargin?.ToString() ?? "";
        _bMirror.IsChecked = b.Mirror;
        _bAutoCut.IsChecked = b.AutoCut;
    }

    /// <summary>Reads the backup section; returns an error message or null.</summary>
    string? ReadBackup(out BackupPrinterSettings b)
    {
        b = new BackupPrinterSettings
        {
            Enabled = _bEnabled.IsChecked == true,
            PrintMode = TagOf(_bMode) == "Windows" ? PrintMode.Windows : PrintMode.Direct,
            PrinterTarget = string.IsNullOrWhiteSpace(_bTarget.Text) ? "usb" : _bTarget.Text!.Trim(),
            WindowsPrinterName = (_bPrinter.Text ?? "").Trim(),
            Model = TagOf(_bModel) ?? "QL-800",
            Paper = TagOf(_bPaper) ?? "dk11209",
            Mirror = _bMirror.IsChecked,
            AutoCut = _bAutoCut.IsChecked == true,
        };
        var pins = (_bPins.Text ?? "").Trim();
        if (pins.Length > 0)
        {
            var model = QlRaster.ResolveModelOrNull(b.Model) ?? QlRaster.QL800;
            if (!int.TryParse(pins, out var n) || n < 0 || n + QlRaster.PrintableDots > model.RowPins)
                return $"Backup printer left margin must be 0–{model.RowPins - QlRaster.PrintableDots} pins for {model.Name} (or blank for the default).";
            b.LeftMargin = n;
        }
        if (!b.Enabled) return null;
        if (b.PrintMode == PrintMode.Direct)
        {
            try { var t = DirectTarget.Parse(b.PrinterTarget); b.PrinterTarget = t.ToString(); if (!t.IsTcp && b.WindowsPrinterName.Length == 0) return "Backup printer: USB direct printing needs the Windows printer name."; }
            catch (FormatException e) { return "Backup printer: " + e.Message; }
        }
        if (b.PrintMode == PrintMode.Windows && b.WindowsPrinterName.Length == 0) return "Backup printer: enter the Windows printer name.";
        return null;
    }

    async Task TestBackup()
    {
        if (!_svc.AdminMode) { Say(_bMsg, "Admin only", false); return; }
        // Sends a sample weigh ticket with what is on screen for the backup printer (including its auto-cut setting).
        if (ReadBackup(out var b) is { } err) { Say(_bMsg, err, false); return; }
        var bs = b.ToStationSettings(_svc.Settings);
        if (bs.PrintMode == PrintMode.Off) { Say(_bMsg, "Printing is off.", false); return; }
        Say(_bMsg, "Printing…");
        try
        {
            await new TicketPrinter(() => bs).PrintAsync(TicketData.TestTicket(_svc.Settings.Station));
            Say(_bMsg, b.AutoCut ? "Sent to the backup printer. A TEST PRINT ticket should come out now."
                                 : "Sent to the backup printer (no cut). A TEST PRINT ticket should come out now.");
        }
        catch (Exception e) { Say(_bMsg, "Backup printer: " + e.Message, false); }
    }

    PrinterSettingsForm Form() => new(Enum.Parse<PrintMode>(TagOf(_mode) ?? "Windows"), _printer.Text ?? "", _target.Text ?? "",
        TagOf(_model) ?? "QL-800", _pins.Text ?? "", _mirror.IsChecked == true, TagOf(_paper) ?? "letter");

    /// <summary>Validates the printer controls and merges them into a copy of the current settings.</summary>
    public bool TryCollect(out StationSettings ns)
    {
        ns = _svc.Settings.Clone();
        if (!_svc.AdminMode) { Say(_msg, "Admin only", false); return false; }
        if (Form().Apply(_svc.Settings, out ns) is { } err) { Say(_msg, err, false); return false; }
        ns.AutoPrint = _autoPrint.IsChecked == true;
        if (ReadBackup(out var b) is { } berr) { Say(_msg, berr, false); return false; }
        ns.BackupPrinter = b.Enabled || _svc.Settings.BackupPrinter != null || b.WindowsPrinterName.Length > 0 ? b : null;
        return true;
    }

    async Task Save()
    {
        if (!TryCollect(out var ns)) return;
        _initial = Snapshot();
        _svc.SaveSettings(ns);
        Say(_msg, "Printer settings saved on this laptop.");
        _saved();
        await Task.CompletedTask;
    }

    async Task Test(bool calibration)
    {
        if (!_svc.AdminMode) { Say(_msg, "Admin only", false); return; }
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
