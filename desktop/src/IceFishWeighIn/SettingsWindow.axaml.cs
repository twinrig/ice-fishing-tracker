using Avalonia.Controls;
using IceFishWeighIn.Core;

namespace IceFishWeighIn;

/// <summary>Per-laptop operator settings: station name, auto-print and the update check. The printer
/// configuration (mode, printer, connection, model, label, Test print) lives in Setup → Printer (this laptop).</summary>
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
        AutoPrintBox.IsChecked = s.AutoPrint;
        UpdatesBox.IsChecked = s.CheckForUpdates;
        DataDirText.Text = $"Settings, the upload queue and the offline copy of the tournament are kept in {svc.Store.Dir}  •  App v{UpdateChecker.Current.ToString(3)}";

        CancelButton.Click += (_, _) => Close();
        SaveButton.Click += (_, _) =>
        {
            // Start from the current saved settings so the printer fields (edited in Setup) are never touched.
            var ns = _svc.Settings.Clone();
            ns.Station = (StationInput.Text ?? "").Trim();
            ns.AutoPrint = AutoPrintBox.IsChecked == true;
            ns.CheckForUpdates = UpdatesBox.IsChecked == true;
            _svc.SaveSettings(ns);
            Close();
        };
    }
}
