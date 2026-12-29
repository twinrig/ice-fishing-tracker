namespace IceFishWeighIn.Core.Printing;

/// <summary>The printer fields of the Settings window's "Printer (this laptop)" card, as typed. <see cref="Apply"/>
/// validates them and merges them into a copy of the current settings, leaving every non-printer field
/// (station, auto-print, update check, tournament, mode, …) exactly as it was.</summary>
public sealed record PrinterSettingsForm(
    PrintMode Mode, string Printer, string Target, string Model,
    string LeftPins, bool Mirror, string Paper)
{
    /// <summary>The form values for the given settings (what the card shows when it opens).</summary>
    public static PrinterSettingsForm From(StationSettings s)
    {
        var paper = (s.Paper ?? "").ToLowerInvariant();
        return new(s.PrintMode, s.Printer, s.DirectTarget,
            QlRaster.ResolveModelOrNull(s.DirectModel)?.Name ?? "QL-800",
            (s.Ql1060nLeftPins ?? QlRaster.QL1060N.LeftPins).ToString(), s.Ql1060nMirror,
            paper is "label" or "dk11209" ? paper : "letter");
    }

    /// <summary>Returns the merged settings, or an error message (and <paramref name="result"/> = the unchanged clone).</summary>
    public string? Apply(StationSettings current, out StationSettings result)
    {
        var s = result = current.Clone();
        s.PrintMode = Mode;
        s.Printer = (Printer ?? "").Trim();
        s.DirectTarget = string.IsNullOrWhiteSpace(Target) ? "usb" : Target.Trim();
        s.DirectModel = string.IsNullOrEmpty(Model) ? "QL-800" : Model;
        s.Ql1060nMirror = Mirror;
        var pinsText = (LeftPins ?? "").Trim();
        if (pinsText.Length == 0) s.Ql1060nLeftPins = QlRaster.QL1060N.LeftPins;
        else if (!int.TryParse(pinsText, out var pins) || pins < 0 || pins + QlRaster.PrintableDots > QlRaster.QL1060N.RowPins)
            return $"Raster left margin must be 0–{QlRaster.QL1060N.RowPins - QlRaster.PrintableDots} (696 printable dots must fit on the 1296-pin head).";
        else s.Ql1060nLeftPins = pins;
        s.Paper = string.IsNullOrEmpty(Paper) ? "letter" : Paper;
        if (s.PrintMode == PrintMode.Direct)
        {
            try { var t = DirectTarget.Parse(s.DirectTarget); s.DirectTarget = t.ToString(); if (!t.IsTcp && s.Printer.Length == 0) return "USB direct printing needs the Windows printer name."; }
            catch (FormatException e) { return e.Message; }
        }
        if (s.PrintMode == PrintMode.Windows && s.Printer.Length == 0) return "Enter the Windows printer name.";
        return null;
    }
}
