using System.Text.Json;

namespace IceFishWeighIn.Core;

public enum PrintMode { Direct, Windows, Off }

/// <summary>Station settings, saved as settings.json in the data folder (%LOCALAPPDATA%\IceFishWeighIn).</summary>
public sealed class StationSettings
{
    public string Station { get; set; } = "";
    /// <summary>Direct = Brother QL raster (QL-800 / QL-500 / QL-1060N). Windows = normal printer driver (e.g. MFC-J5010DW). Off = no printing.</summary>
    public PrintMode PrintMode { get; set; } = PrintMode.Windows;
    /// <summary>Exact Windows printer name (Settings → Printers &amp; scanners). Used by Windows mode and by Direct mode with target "usb".</summary>
    public string Printer { get; set; } = "Brother MFC-J5010DW Printer";
    /// <summary>Direct mode: "usb" (RAW through the Windows queue named in Printer) or "tcp://IP:9100".</summary>
    public string DirectTarget { get; set; } = "usb";
    /// <summary>Direct mode: QL-800, QL-500, or QL-1060N.</summary>
    public string DirectModel { get; set; } = "QL-800";
    /// <summary>QL-1060N Direct only: pin index where the 696-dot image starts on the 1296-pin head.
    /// Null (or a missing settings.json key) uses 56. The official manual lists 544.</summary>
    public int? Ql1060nLeftPins { get; set; }
    /// <summary>QL-1060N Direct only: pack the 696 printable dots right-to-left in the margin window.
    /// Defaults to true (a v0.2.3 calibration with margin 56 and this on filled the label correctly).
    /// A missing settings.json key also means on; an explicit false is kept.</summary>
    public bool Ql1060nMirror { get; set; } = true;
    /// <summary>"letter" = ticket at actual size, top-left of a letter page (Windows inkjet);
    /// "label" = 62 mm continuous DK-22205 (62×85 mm ticket); "dk11209" = 62×29 mm die-cut address label.
    /// Direct raster mode uses this too: "dk11209" vs everything else (DK-22205, the default).</summary>
    public string Paper { get; set; } = "letter";
    public bool AutoPrint { get; set; } = true;
    public Guid? TournamentId { get; set; }
    public bool CheckForUpdates { get; set; } = true;
    /// <summary>Last mode on this laptop ("admin" or "normal"). Admin only comes back if the server says the PIN unlock is still valid.</summary>
    public string Mode { get; set; } = "normal";
    /// <summary>When the server said the admin unlock ends (used offline only, like the web).</summary>
    public DateTimeOffset? AdminUntil { get; set; }
    /// <summary>Optional second printer that gets a copy of each weigh-in ticket (audit copy). Null when the
    /// settings.json has no "backup_printer" key, which means disabled.</summary>
    public BackupPrinterSettings? BackupPrinter { get; set; }

    /// <summary>Runtime only (not saved): Direct raster cut at the end of the job. The primary printer always cuts.</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public bool AutoCut { get; set; } = true;
    /// <summary>Runtime only (not saved): raster left margin override for any model (backup printer "left_margin").</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public int? RasterLeftPinsOverride { get; set; }
    /// <summary>Runtime only (not saved): raster mirror override for any model (backup printer "mirror").</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public bool? RasterMirrorOverride { get; set; }

    /// <summary>Name used on issue reports.</summary>
    public string? ReporterName { get; set; }

    public static StationSettings Load(string path)
    {
        try
        {
            if (File.Exists(path))
                return JsonSerializer.Deserialize<StationSettings>(File.ReadAllText(path), SettingsJson) ?? new();
        }
        catch { /* corrupt file → defaults; the bad file is kept as .bad */ try { File.Copy(path, path + ".bad", true); } catch { } }
        return new();
    }

    public void Save(string path) => DataFiles.WriteAtomic(path, JsonSerializer.Serialize(this, SettingsJson));

    static readonly JsonSerializerOptions SettingsJson = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower,
        Converters = { new System.Text.Json.Serialization.JsonStringEnumConverter(JsonNamingPolicy.SnakeCaseLower) },
    };

    public StationSettings Clone() => JsonSerializer.Deserialize<StationSettings>(JsonSerializer.Serialize(this, SettingsJson), SettingsJson)!;
}

public static class DataFiles
{
    /// <summary>%LOCALAPPDATA%\IceFishWeighIn (override with IFW_DATA_DIR for testing).</summary>
    public static string Dir
    {
        get
        {
            var d = Environment.GetEnvironmentVariable("IFW_DATA_DIR");
            if (string.IsNullOrWhiteSpace(d))
                d = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "IceFishWeighIn");
            Directory.CreateDirectory(d);
            return d;
        }
    }
    public static string SettingsPath => Path.Combine(Dir, "settings.json");

    static readonly object WriteLock = new();
    public static void WriteAtomic(string path, string text)
    {
        lock (WriteLock)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            var tmp = path + ".tmp";
            File.WriteAllText(tmp, text);
            File.Move(tmp, path, true);
        }
    }
}

/// <summary>The optional "backup_printer" object in settings.json: a second printer that prints a copy of each
/// weigh-in ticket (for audit). Reprints and angler tickets go to the primary printer only.</summary>
public sealed class BackupPrinterSettings
{
    public bool Enabled { get; set; } = false;
    /// <summary>Direct or Windows (Off is treated as disabled for printing).</summary>
    public PrintMode PrintMode { get; set; } = PrintMode.Direct;
    /// <summary>Direct: "usb" or "tcp://IP:9100".</summary>
    public string PrinterTarget { get; set; } = "usb";
    /// <summary>Windows printer name; used by Windows mode and by Direct with target "usb".</summary>
    public string WindowsPrinterName { get; set; } = "";
    public string Model { get; set; } = "QL-800";
    /// <summary>"dk11209", "label" (DK-22205 continuous) or "letter".</summary>
    public string Paper { get; set; } = "dk11209";
    /// <summary>Direct raster left margin in pins. Null = model default (QL-1060N: the primary's 56 default).</summary>
    public int? LeftMargin { get; set; }
    /// <summary>Null = model default.</summary>
    public bool? Mirror { get; set; }
    /// <summary>Cut after each ticket. Default false so audit copies stay on one strip.</summary>
    public bool AutoCut { get; set; } = false;

    /// <summary>The backup as printer settings for <see cref="Printing.TicketPrinter"/>.</summary>
    public StationSettings ToStationSettings(StationSettings primary)
    {
        var s = primary.Clone();
        s.BackupPrinter = null;
        s.PrintMode = PrintMode == PrintMode.Off ? PrintMode.Off : PrintMode;
        s.DirectTarget = string.IsNullOrWhiteSpace(PrinterTarget) ? "usb" : PrinterTarget.Trim();
        s.Printer = (WindowsPrinterName ?? "").Trim();
        s.DirectModel = string.IsNullOrWhiteSpace(Model) ? "QL-800" : Model;
        s.Paper = string.IsNullOrWhiteSpace(Paper) ? "dk11209" : Paper;
        s.AutoCut = AutoCut;
        s.RasterLeftPinsOverride = LeftMargin;
        s.RasterMirrorOverride = Mirror;
        if (LeftMargin is int lm && Printing.QlRaster.ResolveModelOrNull(s.DirectModel)?.Name == "QL-1060N") s.Ql1060nLeftPins = lm;
        if (Mirror is bool m) s.Ql1060nMirror = m;
        return s;
    }
}
