# Ice Fish Fest – Weigh-in Station (Windows app)

A Windows desktop app for the **weigh-in laptops**. It talks to the same Supabase database as the tracker
website and prints tickets straight to the label printer — no browser, no print helper, no print dialog.
The **leaderboard, big screen, registration and admin/setup stay on the website** for now.

Version 0.1.0 (alpha). Source: `desktop/` in this repo. Built with .NET 8 + Avalonia.

## Install

1. Download `IceFishWeighIn-<version>-win-x64.zip` from the
   [Releases page](https://github.com/twinrig/ice-fishing-tracker/releases) (tag `weighin-app-v…`).
2. Unzip it anywhere (for example `C:\IceFish\`). There is one file, `IceFishWeighIn.exe`. Nothing else to
   install — .NET is built in.
3. Double-click `IceFishWeighIn.exe`. Windows SmartScreen may say "Windows protected your PC" because the
   app isn't code-signed: click **More info → Run anyway**.
4. Sign in with the **same staff email and password as the website** (a Normal or Admin account).
5. Pick the tournament at the top, then open **Settings** and set the station name and printer (below).

To update: close the app, replace `IceFishWeighIn.exe` with the new one. Settings and any weigh-ins
waiting to upload are kept (they live in `%LOCALAPPDATA%\IceFishWeighIn`, not next to the exe).
The app tells you when a newer `weighin-app` release is on GitHub.

## Weighing a fish

1. Type the angler's **badge number** (e.g. `42` — the year is added for you) or part of their **name**,
   press Enter. Pick from the list if several match.
2. Tap the **species** (one choice; it resets for every fish).
3. Type the **weight in pounds** (e.g. `2.35`) and press Enter or **Save & Print Ticket**.

The ticket shows ticket #, ticket code, angler, badge/division, species, weight and the time in Central
time. The right side shows a preview of the last ticket and the recent weigh-ins; select one and click
**Reprint selected** for another copy (it prints marked **REPRINT**). Edits and voids are still done on
the website's Weigh-in tab.

## Printer settings

Open **Settings** (top right). Everything is saved in `%LOCALAPPDATA%\IceFishWeighIn\settings.json`.

| Setting | What to put |
|---|---|
| Station name | Printed on tickets, e.g. `A` |
| Printing | **Direct** (Brother QL, fastest) · **Windows printer driver** (any printer, e.g. the MFC inkjet) · **Off** |
| Windows printer name | Exactly as in Windows **Settings → Bluetooth & devices → Printers & scanners** |
| Connection (Direct) | `usb` = send through the Windows queue named above · `tcp://IP:9100` = network QL-1060N |
| Model (Direct) | `QL-800` (also QL-810W/810Wc/820NWB) or `QL-1060N` |
| Paper (Windows driver) | `Letter` = ticket at actual size, top-left of a letter page · `Label` = 62×85 mm page |

Use **Test print** in Settings to check before the first fish.

**Alpha testing on the MFC-J5010DW inkjet:** Printing = Windows printer driver,
printer = `Brother MFC-J5010DW Printer`, Paper = Letter.

**QL-800 on USB (fastest):** install the Brother QL-800 driver, load **DK-22205 62 mm continuous** tape,
turn Editor Lite off. Printing = Direct, printer = `Brother QL-800` (the exact queue name),
Connection = `usb`, Model = `QL-800`.

**QL-1060N on USB:** same as above with the QL-1060N driver, printer = its queue name, Model = `QL-1060N`.

**QL-1060N on the network:** Printing = Direct, Connection = `tcp://192.168.1.115:9100` (its IP),
Model = `QL-1060N`. Reserve that IP on the router so it doesn't change. A second or "burst" station can point
at the same address; the printer handles one ticket at a time.

The roll size is fixed at 62 mm continuous (DK-22205), 62×85 mm tickets with an automatic cut.

## No Wi-Fi? (offline)

Every weigh-in is written to this laptop **before** it uploads, so nothing is lost if the Wi-Fi drops or
the app is closed. The top bar shows **Offline** and **N waiting to upload**; the app keeps retrying every
15 seconds and uploads in order when the connection is back (click the yellow chip to retry now).

**Ticket numbers** (`#17`) are assigned by the server when a weigh-in arrives, exactly like the website, so
two stations can never hand out the same number. A ticket printed while offline says **"Ticket # pending"**
plus its **ticket code** (8 characters, e.g. `23511B3A`). That code is permanent and unique — it's the
weigh-in's ID — and it's searchable on the website's ticket list. Once uploaded, the number appears in the
Recent list; reprint if the angler wants a copy with the number. The weigh time on the ticket is the
moment it was weighed, so late uploads don't change who weighed first.

If the server **rejects** a weigh-in (for example, the angler was deleted), it moves to **N failed** in the
top bar with the reason; you can try again or discard it.

You can start the app and keep weighing offline if you signed in on this laptop before (the angler list
and species are cached). Signing in the first time needs the internet.

## Never prints twice by itself

Each print is one attempt. If the printer can't be reached, the app says **Not printed** and offers a
button. If a ticket might have partly gone out, it asks you to check the printer first; any second copy
says **REPRINT**.

## Files and logs

`%LOCALAPPDATA%\IceFishWeighIn\`: `settings.json`, `queue.json` (waiting to upload), `failed.json`,
`cache-*.json` (offline copy of the tournament), `printed.json`, `session.bin` (sign-in, encrypted for
this Windows user), `app.log`.

## Security

The app ships only the public (publishable) Supabase key — the same one in the website's `config.js`.
Everything is enforced by the database's Row Level Security, so a staff account can do exactly what it can
do on the website. There is no secret or service-role key in the app. Admin mode (PIN) isn't needed for
weigh-ins and isn't in this app.

## Building from source

Needs the .NET 8 SDK. From `desktop/`:

```
./build.sh        # tests + publishes artifacts/IceFishWeighIn-<version>-win-x64.zip
dotnet test       # tests only (Linux/macOS/Windows)
```

The Brother raster code is a C# port of `print-helper/qlraster.go`; the tests include Brother's official
62 mm golden rows and a check that it produces byte-identical jobs to the Go helper.
