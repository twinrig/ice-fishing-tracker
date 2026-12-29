using Avalonia.Controls;
using Avalonia.Threading;
using IceFishWeighIn.Core;

namespace IceFishWeighIn;

/// <summary>Per-laptop settings (Admin mode only): station name, the update check and all printing settings
/// (primary and backup / audit printers, label, auto-print, Test print and calibration).</summary>
public partial class SettingsWindow : Window
{
    readonly WeighInService _svc;
    bool _closed;

    public SettingsWindow() : this(new WeighInService()) { } // designer

    public SettingsWindow(WeighInService svc) : this(svc, () => { }) { }

    public SettingsWindow(WeighInService svc, Action printerSaved)
    {
        _svc = svc;
        InitializeComponent();
        var s = svc.Settings;
        StationInput.Text = s.Station;
        UpdatesBox.IsChecked = s.CheckForUpdates;
        DataDirText.Text = $"Settings, the upload queue and the offline copy of the tournament are kept in {svc.Store.Dir}  •  App v{UpdateChecker.Current.ToString(3)}";

        var printer = new PrinterSetupCard(svc, printerSaved);
        PrinterHost.Content = printer;

        CancelButton.Click += (_, _) => Close();
        SaveButton.Click += (_, _) =>
        {
            if (!EnforceAdmin()) return;
            // Start from the current saved settings, keeping printer settings saved earlier in this window.
            var ns = _svc.Settings.Clone();
            if (printer.HasChanges)
            {
                if (!printer.TryCollect(out ns)) { ErrorText.Text = "Printer settings have an error – see the Printer (this laptop) section."; return; }
            }
            ns.Station = (StationInput.Text ?? "").Trim();
            ns.CheckForUpdates = UpdatesBox.IsChecked == true;
            _svc.SaveSettings(ns);
            Close();
        };

        _svc.Changed += OnChanged;
        Opened += (_, _) =>
        {
            var screen = Screens.ScreenFromVisual(this) ?? Screens.Primary;
            if (screen != null)
            {
                var area = screen.WorkingArea;
                var scale = screen.Scaling > 0 ? screen.Scaling : 1;
                Height = Math.Max(MinHeight, Math.Min(Height, area.Height / scale - 60));
                Width = Math.Max(MinWidth, Math.Min(Width, area.Width / scale - 40));
            }
            EnforceAdmin();
        };
        Closed += (_, _) => { _closed = true; _svc.Changed -= OnChanged; };
        EnforceAdmin();
    }

    void OnChanged() => Dispatcher.UIThread.Post(() => EnforceAdmin());

    /// <summary>Settings is available only while Admin mode lasts.</summary>
    public bool EnforceAdmin()
    {
        if (_closed) return false;
        if (_svc.AdminMode && !_svc.NeedsSignIn && _svc.Profile != null)
        {
            SettingsRoot.IsVisible = true;
            return true;
        }
        SettingsRoot.IsVisible = false;
        if (IsVisible) Close();
        return false;
    }
}
