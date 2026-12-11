# Ice Fish Fest print helper

A small program that runs **only on the weigh-in PC**. When a ticket should print, the website sends it here, and this program prints it quietly — no Chrome print preview, no flash.

It never accepts connections from the internet. It only listens on this computer (`127.0.0.1`).

## What you need

- The weigh-in Windows PC
- For **alpha testing:** a **Brother MFC-J5010DW** inkjet, loaded with letter (or A4) paper
- For **tournament day (production):** a **Brother QL-800** (USB) with **62 mm DK-22205** continuous tape, or a **Brother QL-1060N** on the network with the same 62 mm tape
- [SumatraPDF](https://www.sumatrapdfreader.org/download-free-pdf-viewer) (free). Required for the default Windows/inkjet path, and used as a fallback if direct QL printing fails. Not required when `mode = direct` is working.
- The helper zip from the GitHub Release (see the tracker README, or the Releases page of the `ice-fishing-tracker` repo)

You can keep your existing Chrome shortcut, including `--kiosk-printing`. That flag is now only a **fallback** if this helper is not running.

## Install (alpha testing on the MFC-J5010DW)

1. **Install SumatraPDF** from the link above. Accept the defaults.
2. **Check the printer name** in Windows: **Settings → Bluetooth & devices → Printers & scanners**. Click your inkjet and copy the name **exactly**. It is often `Brother MFC-J5010DW Printer`, but yours might be slightly different (for example without the word `Printer`).
3. **Unzip** the download (for example to your Desktop). Do not run the `.exe` from inside the zip window — extract the whole folder first.
4. Open the unzipped `config.txt` in Notepad. The default is already set for alpha testing:

   ```
   printer = Brother MFC-J5010DW Printer
   paper = letter
   ```

   If the name in Printers & scanners is different, paste that name after `printer =` and save.
5. Right-click `install-startup.ps1` → **Run with PowerShell**. If Windows asks for permission or says scripts are blocked, open a PowerShell window in that folder and run:

   ```
   powershell -ExecutionPolicy Bypass -File install-startup.ps1
   ```

   This copies the helper into your user folder (`%LOCALAPPDATA%\IceFishPrint`), starts it, and sets it to start when you sign in to Windows.
6. Open a browser to [http://127.0.0.1:17777/status](http://127.0.0.1:17777/status). You should see `"ok": true` and `"printer_found": true`. If `printer_found` is false, the name in `config.txt` does not match Windows — fix it and run the installer again (or use `start.bat`).
7. Sign in to the tracker on the weigh-in PC: [https://twinrig.github.io/ice-fishing-tracker/?tab=weighin](https://twinrig.github.io/ice-fishing-tracker/?tab=weighin). The Weigh-in screen should say **Printer: MFC-J5010DW ready** (or the short name of your printer).
8. In Admin mode, open **Setup → Printer (this laptop)** and click **Test print**. A page should come out of the inkjet with a small **TEST PRINT** ticket at the **top-left**, at **actual size** (about 62 mm / 2½ inches wide, 85 mm tall). It must not be stretched to fill the page and must not be sideways. If it is huge or centered and scaled, see Troubleshooting.
9. Weigh a test fish (or reprint a ticket). It should print the same way, with no Chrome print box.

To start the helper by hand instead of the installer, double-click `start.bat` and leave that window open.

## Switching to the QL-800 for production

1. Install the Brother QL-800 driver, turn **Editor Lite off**, load **DK-22205 62 mm** continuous tape, and set the paper size to 62 mm as in the main tracker README.
2. Edit `config.txt` (the one next to the running helper, usually `%LOCALAPPDATA%\IceFishPrint\config.txt`):

   ```
   printer = Brother QL-800
   paper = label
   ```

   Copy the exact name from Printers & scanners — it might be `Brother QL-800` or similar.
3. Restart the helper: run `install-startup.ps1` again, or close the helper and use `start.bat`.
4. Test print. You should get a 62×85 mm label, not a letter page.

For near-instant printing on a QL, use **direct mode** below (recommended). The Sumatra `paper = label` path above stays available as the default and as a fallback.

## Direct mode for Brother QL printers (near-instant)

From helper **v1.1.0**, you can send Brother QL raster commands straight to the printer instead of going through SumatraPDF. Tickets then print in about a second. Roll and label size are **hard-coded** to **62 mm continuous (DK-22205)** and a **62×85 mm** ticket; there is no size setting yet. Leave `mode = windows` (the default) for the MFC-J5010DW and any other inkjet.

The website draws the same ticket on a canvas at **300 dpi** and POSTs a PNG. The helper converts that to 1-bit, builds the raster job, and either:

- writes **RAW** bytes to the named Windows printer queue (OpenPrinter / StartDocPrinter, datatype RAW) — this is the practical path for a **QL-800 on USB**, because Brother’s Windows driver already owns the device, or
- opens a **raw TCP** connection to port **9100** (or writes RAW to a Windows queue) for a **QL-1060N** on the network.

`/status` reports `mode` and `direct_target`. The Weigh-in screen should say **Printer: QL-800 (direct) ready** (or QL-1060N). If a direct POST fails and SumatraPDF is installed, the site retries once with `?engine=windows` (the Sumatra path).

### QL-800 over USB

Keep the official Brother driver installed. Edit `%LOCALAPPDATA%\IceFishPrint\config.txt`:

```
printer = Brother QL-800
paper = label
mode = direct
direct_target = usb
direct_model = QL-800
```

Use the exact name from Printers & scanners. Restart the helper, then Test print. If `direct_model` is omitted, the helper infers **QL-800** from a printer name that contains QL-800, QL-810, or QL-820.

### QL-1060N over the network (TCP port 9100)

The QL-1060N is a wide-format (4 inch / 1296-pin) printer. The helper places 62 mm tape on the correct pins (left margin 544 dots, 696 printable, 56-dot right margin). Find the printer’s IP, then:

```
printer = Brother QL-1060N
paper = label
mode = direct
direct_target = tcp://192.168.1.40:9100
direct_model = QL-1060N
```

Replace `192.168.1.40` with the real address. Port **9100** is the default if you omit it (`tcp://192.168.1.40`). You can also set `direct_target = usb` and use the Windows **Brother QL-1060N** queue if that printer is already installed on the PC.

**How to find the QL-1060N IP**

1. On the printer: open the network / TCP/IP menu (or print a network configuration / self-test page) and read the IPv4 address.
2. On Windows: open **Brother Status Monitor** (or the printer’s properties → Ports) if the QL-1060N is already installed.
3. On your router: look up the DHCP client list for a Brother / QL-1060N device.
4. From the weigh-in PC, you can ping the address once you have it. Visit `http://127.0.0.1:17777/status` after restarting the helper — `printer_found` is true when port 9100 accepts a TCP connection, and `direct_target` should show `tcp://…:9100`.

### Credits and raster implementation

Command sequences and model pin layouts follow Brother’s Software Developer’s Manual for the QL series (invalidate, initialize, raster mode, print information, auto-cut, cut-at-end, 300 dpi, black-only). The QL-800 and QL-1060N 62 mm pin offsets were cross-checked against the [brother_ql](https://github.com/pklaus/brother_ql) project (Python, GPL-3) by Philipp Klaus and contributors. This helper’s raster builder is an **independent Go implementation**; it does not include brother_ql source. Thanks to that project for documenting model differences (including the QL-1060N’s extra right-side offset on 62 mm tape).

## How it works (short version)

- The helper waits on `http://127.0.0.1:17777`.
- The weigh-in page checks that address. If the helper is up in the default **windows** mode, it builds a 62×85 mm PDF of the ticket and sends it here. In **direct** mode it sends a 300 dpi PNG of the same ticket instead, and the helper builds a Brother QL raster job.
- **Letter paper (`paper = letter`, default for the MFC-J5010DW):** the helper sends the **62×85 mm ticket page** to SumatraPDF with `-print-settings "noscale,monochrome,disable-auto-rotation,paper=Letter"`. That prints at **100% size** at the **top-left** of a Letter sheet (the `center` option is omitted on purpose). The PDF stays ticket-sized so Sumatra's "print as image" bitmap covers only the ticket, not a blank Letter page.
- **Label stock (`paper = label`, QL-800 via Sumatra):** the 62×85 mm PDF is sent as-is, with `noscale,monochrome`.
- **Direct QL mode (`mode = direct`, v1.1.0):** PNG → 1-bit at 300 dpi → Brother raster, then RAW to the Windows queue (`direct_target = usb`) or raw TCP port 9100. Two-color is off on the QL-800. The label is cut at the end. `paper` is ignored in this mode (62 mm continuous / 62×85 mm is hard-coded).
- From **v1.0.2**, `/print` places the ticket on the page if needed, **queues** the job, and returns immediately (`202`), so a slow printer cannot stall the website.
- If the helper is not running, the site falls back to the browser’s print (and `--kiosk-printing` if you still have that on the Chrome shortcut). Once a ticket has been sent to the helper, the site will not also call the browser print dialog; it shows **Print with browser** only if you need it.

## Troubleshooting

**The Weigh-in screen says “Using browser print.”**  
The helper is not running. Run `start.bat` or `install-startup.ps1`. Visit [http://127.0.0.1:17777/status](http://127.0.0.1:17777/status). Check `print-helper.log` in the same folder as the `.exe`.

**`printer_found` is false.**  
In windows mode, the `printer =` line must match Printers & scanners exactly. Copy and paste the name. Then restart the helper. In direct TCP mode, `printer_found` means port 9100 accepted a connection — check the IP, that the printer is on, and that nothing on the network is blocking 9100.

**Windows SmartScreen or “unknown app.”**  
This is a small program we built; it is not in the Microsoft Store. Choose **More info → Run anyway**. It only listens on this PC.

**“Scripts are disabled.”**  
Use `powershell -ExecutionPolicy Bypass -File install-startup.ps1` as in step 5.

**SumatraPDF not found** (Weigh-in shows “Print helper running — install SumatraPDF” or “SumatraPDF not found”).

The official installer often puts Sumatra in your user folder, not Program Files:

`C:\Users\YourName\AppData\Local\SumatraPDF\SumatraPDF.exe`

Helper **v1.0.1 and later** looks there automatically (`%LOCALAPPDATA%\SumatraPDF\SumatraPDF.exe`), plus Program Files, a `SumatraPDF.exe` or portable `SumatraPDF-3.x-64.exe` next to the helper, the Windows registry, and PATH.

1. In your browser, open [http://127.0.0.1:17777/status](http://127.0.0.1:17777/status). Look at `sumatra` (the path it found), `sumatra_found`, and `sumatra_tried` (every location it checked).
2. If `sumatra_found` is false, set the path yourself in **the config the helper is actually using**. If you ran `install-startup.ps1`, that file is:

   `%LOCALAPPDATA%\IceFishPrint\config.txt`

   which is `C:\Users\YourName\AppData\Local\IceFishPrint\config.txt`. Add a line (use your real path):

   `sumatra = C:\Users\YourName\AppData\Local\SumatraPDF\SumatraPDF.exe`

   **v1.0.0 already honors this `sumatra =` line.** You do not have to upgrade just to set the path, but you do have to restart the helper after saving the file.
3. Restart the helper without signing out:
   - Open **Task Manager** → **Details** (or Processes) → end `ice-fish-print.exe`.
   - In File Explorer, open `%LOCALAPPDATA%\IceFishPrint` and double-click `ice-fish-print.exe`.

   Or in PowerShell:

   `Stop-Process -Name ice-fish-print -ErrorAction SilentlyContinue; Start-Process "$env:LOCALAPPDATA\IceFishPrint\ice-fish-print.exe" -WorkingDirectory "$env:LOCALAPPDATA\IceFishPrint" -WindowStyle Minimized`

   Then refresh the Weigh-in screen (or visit `/status` again). You can also re-run `install-startup.ps1` from a new unzip; it stops the old helper, keeps your existing `config.txt`, and starts the new exe.

**A ticket takes a minute or two, or the Windows queue shows a ~33 MB job.**  
SumatraPDF always prints a page as a bitmap at the printer's DPI. Helper versions before 1.0.3 first pasted the ticket onto a full US Letter PDF, so the spool was a whole Letter sheet in color (about 33.6 MB at 300 DPI CMYK — 8.5×11 in × 300 × 300 × 4 bytes). v1.0.3 prints the 62×85 mm ticket page in **monochrome** on Letter paper instead, which should be about 90 KB (1-bit) to 1 MB (if the driver still rasters a full Letter page in black and white). Upgrade the helper. If a driver then centers or shifts the ticket, you can temporarily set `paper = letter-page` in `config.txt` (the old full-page layout; it will be slow again) and let us know.

**Two copies of every ticket (helper job plus a Chrome job).**  
The site should use only the helper when it is ready, and must not also call the browser print dialog. Upgrade the website (refresh Weigh-in) and the helper to **v1.0.2** or later. If the helper ever shows an error after a ticket was sent, use **Print with browser** only when nothing came out of the printer — do not press it after a successful helper job.

**The ticket is blown up to fill the letter page, or rotated.**  
`paper` must be `letter` for the inkjet, and Sumatra must print with `noscale` (the helper sets this; do not print the PDF yourself with “fit to page”). Make sure you are not accidentally using the browser fallback (the status line on the Weigh-in screen should say the printer is ready).

**Nothing comes out.**  
The printer is on, has paper, and is not “paused” in Printers & scanners. Print a Windows test page from there first. Then try **Test print** in the tracker.

**I want to turn the helper off for a moment.**  
In Setup → Printer (this laptop) (Admin mode), untick **Local print helper**, or close the helper window. The site will use browser print again.

**Uninstall.**  
Run `uninstall-startup.ps1`. To also delete files:  
`powershell -ExecutionPolicy Bypass -File uninstall-startup.ps1 -RemoveFiles`

## Building from source (developers)

From this folder, on Linux or macOS:

```
GOOS=windows GOARCH=amd64 go test ./...
GOOS=windows GOARCH=amd64 go build -ldflags="-s -w" -o dist/ice-fish-print.exe .
```

The Windows `.exe` is shipped as a GitHub Release zip; it is not stored in the git repo.
