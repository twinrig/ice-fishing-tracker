using Avalonia.Controls;
using IceFishWeighIn.Core;
using IceFishWeighIn.Core.Printing;

namespace IceFishWeighIn;

public partial class SettingsWindow : Window
{
    readonly WeighInService _svc;

    public SettingsWindow() : this(new WeighInService()) { } // designer

    public SettingsWindow(WeighInService svc)
    {
        _svc = svc;
        InitializeComponent();
        var s = svc.Settings;
        StationInput.Text = s.Station;
        Select(ModeBox, s.PrintMode.ToString());
        PrinterInput.ItemsSource = DriverPrinter.InstalledPrinters();
        PrinterInput.Text = s.Printer;
        TargetInput.Text = s.DirectTarget;
        Select(ModelBox, QlRaster.ResolveModelOrNull(s.DirectModel)?.Name ?? "QL-800");
        LeftPinsInput.Text = (s.Ql1060nLeftPins ?? QlRaster.QL1060N.LeftPins).ToString();
        MirrorBox.IsChecked = s.Ql1060nMirror;
        var paper = (s.Paper ?? "").ToLowerInvariant();
        Select(PaperBox, paper is "label" or "dk11209" ? paper : "letter");
        AutoPrintBox.IsChecked = s.AutoPrint;
        UpdatesBox.IsChecked = s.CheckForUpdates;
        DataDirText.Text = $"Settings, the upload queue and the offline copy of the tournament are kept in {svc.Store.Dir}  •  App v{UpdateChecker.Current.ToString(3)}";
        ModeBox.SelectionChanged += (_, _) => UpdateVisibility();
        ModelBox.SelectionChanged += (_, _) => UpdateVisibility();
        UpdateVisibility();

        CancelButton.Click += (_, _) => Close();
        SaveButton.Click += (_, _) =>
        {
            if (Read(out var ns) is { } err) { TestText.Text = err; return; }
            _svc.SaveSettings(ns);
            Close();
        };
        TestButton.Click += async (_, _) =>
        {
            if (Read(out var ns) is { } err) { TestText.Text = err; return; }
            TestText.Text = "Printing…";
            try
            {
                await new TicketPrinter(() => ns).PrintAsync(TicketData.TestTicket(ns.Station));
                TestText.Text = "Sent. A TEST PRINT ticket should come out now.";
            }
            catch (Exception e) { TestText.Text = e.Message; }
        };
        CalibrateButton.Click += async (_, _) =>
        {
            if (Read(out var ns) is { } err) { TestText.Text = err; return; }
            TestText.Text = "Printing…";
            try
            {
                await new TicketPrinter(() => ns).PrintCalibrationAsync();
                TestText.Text = "Sent. A calibration label should come out on the DK-11209 roll (border, TOP-LEFT / BOTTOM-RIGHT, ruler). Load that roll first or the printer may flash red.";
            }
            catch (Exception e) { TestText.Text = e.Message; }
        };
    }

    void UpdateVisibility()
    {
        var mode = TagOf(ModeBox);
        DirectPanel.IsVisible = mode == "Direct";
        PaperPanel.IsVisible = mode != "Off";
        TestButton.IsEnabled = mode != "Off";
        CalibrateButton.IsEnabled = mode == "Direct";
        Advanced1060Panel.IsVisible = mode == "Direct" && TagOf(ModelBox) == "QL-1060N";
    }

    string? Read(out StationSettings s)
    {
        s = _svc.Settings.Clone();
        s.Station = (StationInput.Text ?? "").Trim();
        s.PrintMode = Enum.Parse<PrintMode>(TagOf(ModeBox) ?? "Windows");
        s.Printer = (PrinterInput.Text ?? "").Trim();
        s.DirectTarget = string.IsNullOrWhiteSpace(TargetInput.Text) ? "usb" : TargetInput.Text.Trim();
        s.DirectModel = TagOf(ModelBox) ?? "QL-800";
        s.Ql1060nMirror = MirrorBox.IsChecked == true;
        var pinsText = (LeftPinsInput.Text ?? "").Trim();
        if (pinsText.Length == 0) s.Ql1060nLeftPins = QlRaster.QL1060N.LeftPins;
        else if (!int.TryParse(pinsText, out var pins) || pins < 0 || pins + QlRaster.PrintableDots > QlRaster.QL1060N.RowPins)
            return $"Raster left margin must be 0–{QlRaster.QL1060N.RowPins - QlRaster.PrintableDots} (696 printable dots must fit on the 1296-pin head).";
        else s.Ql1060nLeftPins = pins;
        s.Paper = TagOf(PaperBox) ?? "letter";
        s.AutoPrint = AutoPrintBox.IsChecked == true;
        s.CheckForUpdates = UpdatesBox.IsChecked == true;
        if (s.PrintMode == PrintMode.Direct)
        {
            try { var t = DirectTarget.Parse(s.DirectTarget); s.DirectTarget = t.ToString(); if (!t.IsTcp && s.Printer.Length == 0) return "USB direct printing needs the Windows printer name."; }
            catch (FormatException e) { return e.Message; }
        }
        if (s.PrintMode == PrintMode.Windows && s.Printer.Length == 0) return "Enter the Windows printer name.";
        return null;
    }

    static string? TagOf(ComboBox b) => (b.SelectedItem as ComboBoxItem)?.Tag as string;
    static void Select(ComboBox b, string tag) =>
        b.SelectedItem = b.Items.OfType<ComboBoxItem>().FirstOrDefault(i => (string?)i.Tag == tag) ?? b.Items.OfType<ComboBoxItem>().First();
}
