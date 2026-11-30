using System.ComponentModel;
using System.Runtime.InteropServices;

namespace IceFishWeighIn.Core.Printing;

/// <summary>Writes raw bytes to a Windows printer queue with datatype RAW, so the Brother driver passes
/// the raster job through untouched (no WinUSB/libusb driver swap needed). Windows only.</summary>
public static class RawSpooler
{
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    struct DOC_INFO_1 { public string pDocName; public string? pOutputFile; public string pDatatype; }

    [DllImport("winspool.drv", CharSet = CharSet.Unicode, SetLastError = true)]
    static extern bool OpenPrinterW(string pPrinterName, out IntPtr phPrinter, IntPtr pDefault);
    [DllImport("winspool.drv", SetLastError = true)]
    static extern bool ClosePrinter(IntPtr hPrinter);
    [DllImport("winspool.drv", CharSet = CharSet.Unicode, SetLastError = true)]
    static extern int StartDocPrinterW(IntPtr hPrinter, int level, ref DOC_INFO_1 di);
    [DllImport("winspool.drv", SetLastError = true)]
    static extern bool EndDocPrinter(IntPtr hPrinter);
    [DllImport("winspool.drv", SetLastError = true)]
    static extern bool StartPagePrinter(IntPtr hPrinter);
    [DllImport("winspool.drv", SetLastError = true)]
    static extern bool EndPagePrinter(IntPtr hPrinter);
    [DllImport("winspool.drv", SetLastError = true)]
    static extern bool WritePrinter(IntPtr hPrinter, byte[] pBytes, int dwCount, out int dwWritten);

    /// <summary>Throws PrintException; Sent=false means nothing reached the queue (safe to try again).</summary>
    public static void Write(string printerName, byte[] job, string docName = "Ice Fish Fest ticket")
    {
        if (!OperatingSystem.IsWindows()) throw new PrintException("RAW printing through a Windows queue only works on Windows.", sent: false);
        if (string.IsNullOrWhiteSpace(printerName)) throw new PrintException("Set the printer name (the Windows queue for the QL).", sent: false);
        if (!OpenPrinterW(printerName, out var h, IntPtr.Zero))
            throw new PrintException($"Printer \"{printerName}\" not found: {new Win32Exception(Marshal.GetLastWin32Error()).Message}", sent: false);
        try
        {
            var di = new DOC_INFO_1 { pDocName = docName, pDatatype = "RAW" };
            if (StartDocPrinterW(h, 1, ref di) == 0)
                throw new PrintException("StartDocPrinter: " + new Win32Exception(Marshal.GetLastWin32Error()).Message, sent: false);
            bool docOpen = true;
            try
            {
                if (!StartPagePrinter(h)) throw new PrintException("StartPagePrinter: " + new Win32Exception(Marshal.GetLastWin32Error()).Message, sent: false);
                if (!WritePrinter(h, job, job.Length, out int written))
                    throw new PrintException("WritePrinter: " + new Win32Exception(Marshal.GetLastWin32Error()).Message, sent: true);
                if (written != job.Length) throw new PrintException($"WritePrinter short write: {written} of {job.Length}", sent: true);
                EndPagePrinter(h);
                docOpen = false;
                if (!EndDocPrinter(h)) throw new PrintException("EndDocPrinter: " + new Win32Exception(Marshal.GetLastWin32Error()).Message, sent: true);
            }
            finally { if (docOpen) EndDocPrinter(h); }
        }
        finally { ClosePrinter(h); }
    }
}

public sealed class PrintException(string message, bool sent, Exception? inner = null) : Exception(message, inner)
{
    /// <summary>True when some or all of the job may already have reached the printer — do NOT retry automatically.</summary>
    public bool Sent { get; } = sent;
}
