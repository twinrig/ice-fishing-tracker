# Ice Fish Fest – Weigh-in Station (Windows app)

A Windows desktop app for the **weigh-in and registration laptops**. It talks to the same Supabase database
as the tracker website and prints tickets and badge cards straight to the label printer — no browser, no
print helper, no print dialog. It does everything the website's **Normal** and **Admin** modes do (weigh-in,
ticket edits/voids, participants and walk-ups, setup, import, exports, issues). The **leaderboard and big
screen stay on the website** (Setup has buttons that open / copy their links).

Version 0.2.15 (alpha). Source: `desktop/` in this repo. Built with .NET 8 + Avalonia.

## Install

1. Download `IceFishWeighIn-<version>-win-x64.zip` from the
   [Releases page](https://github.com/twinrig/ice-fishing-tracker/releases) (tag `weighin-app-v…`).
2. Unzip it anywhere (for example `C:\IceFish\`). There is one file, `IceFishWeighIn.exe`. Nothing else to
   install — .NET is built in.
3. Double-click `IceFishWeighIn.exe`. Windows SmartScreen may say "Windows protected your PC" because the
   app isn't code-signed: click **More info → Run anyway**.
4. Sign in with the **same staff email and password as the website** (a Normal or Admin account).
5. Pick the tournament at the top. Switch to **Admin mode** (PIN), then open **Settings** (top right, visible only in Admin mode) to set the station name and the printer (below).

To update: close the app, replace `IceFishWeighIn.exe` with the new one. Settings and any weigh-ins
waiting to upload are kept (they live in `%LOCALAPPDATA%\IceFishWeighIn`, not next to the exe).
The app tells you when a newer `weighin-app` release is on GitHub.

## Weighing a fish

1. Type the angler's **badge number** (e.g. `42` — the year is added for you) or part of their **name**,
   press Enter. Pick from the list if several match.
2. Tap the **species** (one choice; it resets for every fish).
3. Type the **weight in pounds** (e.g. `2.35`) and press Enter or **Save & Print Ticket**.

The ticket shows ticket #, ticket code, angler, badge/division, species, weight and the time in Central
time. The right side shows a preview of the last ticket and the ticket list (newest first).

**Tickets:** search like the website — `#12` (ticket number), `42` or `2026_42` (badge), the 8-character
ticket code, or any part of a name / species / station / note; tick **Show voided** to include voided ones.
Select a ticket and click **Reprint selected** for another copy (marked **REPRINT**), or double-click /
**Open / edit** to change the angler, species, weight or note, **Void** it (a reason is required) or
**Restore** it, and see its change history. The server keeps the ticket number, weigh time and station and
records every change, exactly like the website.

## Modes (same accounts and rules as the website)

* **Normal** accounts: Weigh-in and Participants tabs.
* **Admin** accounts get a **Normal / Admin mode** picker at the top. Admin mode asks for the **admin PIN**
  (checked by the database, same messages and 5-minute lockout as the website) and adds the **Setup** and
  **Issues** tabs. It locks after 10 minutes without keyboard/mouse use, when you switch back to Normal, or
  when you sign out. The unlock belongs to this app's sign-in, so unlocking here doesn't unlock a browser
  (and vice versa).

## Participants

* **Find by number** shows the angler's **angler ticket** (name, age group · hole count, Code 128 barcode,
  and the number small underneath; no QR code) with a **Print card** button. Every row in the list has **Edit** and **Print Card**.
* **+ Walk-up registration**: name, age or birth date (age is worked out as of the event date), email,
  phone, one/two hole ticket — the same checks as the website. Kids are placed in their youth division
  automatically. The app keeps ~25 badge numbers reserved on the laptop, so walk-ups get a number (and a
  card) even with no Wi-Fi; the registration uploads with everything else.
* Filter by name or number; type `!` to list anglers who still need an age. The counts line shows adults,
  one/two-hole tickets, missing ages and missing email/phone.

The angler ticket (badge card) is 62 × 29 mm landscape and prints through the same printer settings as tickets (Direct to a QL,
or a Windows printer with paper "label" or "dk11209" = 62 × 29 mm page, "letter" = top-left of the sheet). It
prints on DK-11209 die-cut labels and on DK-22205 continuous tape.

## Setup (Admin mode)

Same as the website's Setup tab: create / edit a tournament (name, year, event date, status, public
leaderboard on/off), species list, youth divisions (age ranges, with the same warnings), public leaderboard
and big-screen links, big-screen scroll speed / pause / header image, **participant CSV import** (preview
first; re-importing the same file never duplicates — ids are the same as the website's import), **exports**
(participants, weigh-ins and leaderboard CSV, same columns as the website) and the **danger zone** (delete a
tournament by typing its name).

## Report an issue / Issues

**⚑ Report an issue** (any staff account) sends a bug / feature / question with screen, mode, tournament,
app version and sync state attached, and shows "Your reports" with their status and admin notes. In Admin
mode the **Issues** tab lists every report (red badge = open ones) with status, priority and admin notes.

## Printer settings

Everything is saved on this laptop in `%LOCALAPPDATA%\IceFishWeighIn\settings.json` (not tournament data).

- **Settings → Printer (this laptop)** (Admin mode, so it needs the admin PIN): printing mode, Windows printer name, connection, model, QL-1060N advanced options, label / paper, *print a ticket automatically after each weigh-in*, **Test print** and **Print calibration pattern**. Click **Save printer settings**.
- **Settings** (top right, Admin mode only): also the station name, the update check and the backup / audit printer. The Settings window's **Save** button saves all of these; **Save printer settings** saves just the printer settings immediately.

| Setting | What to put |
|---|---|
| Station name (Settings) | Printed on tickets, e.g. `A` |
| Printing | **Direct** (Brother QL, fastest) · **Windows printer driver** (any printer, e.g. the MFC inkjet) · **Off** |
| Windows printer name | Exactly as in Windows **Settings → Bluetooth & devices → Printers & scanners** |
| Connection (Direct) | `usb` = send through the Windows queue named above · `tcp://IP:9100` = network QL-1060N |
| Model (Direct) | `QL-800` (also QL-810W/810Wc/820NWB), `QL-500` (also QL-550), or `QL-1060N` |
| Label / paper | `Letter` = ticket at actual size, top-left of a letter page (inkjet) · `Label` = 62 mm continuous **DK-22205**, 62×85 mm ticket · **DK-11209** = 62×29 mm die-cut address label. Direct (QL raster) uses Label or DK-11209; Letter is treated as DK-22205. The loaded roll must match, or the QL flashes red. |

Use **Test print** in Settings → Printer to check before the first fish (it prints with what is on screen, even before you save).

**Alpha testing on the MFC-J5010DW inkjet:** Printing = Windows printer driver,
printer = `Brother MFC-J5010DW Printer`, Paper = Letter.

**QL-800 on USB (fastest):** install the Brother QL-800 driver, load **DK-22205 62 mm continuous** tape,
turn Editor Lite off. Printing = Direct, printer = `Brother QL-800` (the exact queue name),
Connection = `usb`, Model = `QL-800`.

**QL-500 / QL-550 on USB:** same as the QL-800, with printer = the exact queue name (e.g. `Brother QL-500`)
and Model = `QL-500`. The 720-pin pack is the same 12+696+12 table, but the row is mirrored by default
(a v0.2.5 print that used the QL-800 model came out mirrored on this printer).

**QL-1060N on USB:** same as above with the QL-1060N driver, printer = its queue name, Model = `QL-1060N`.

**QL-1060N on the network:** Printing = Direct, Connection = `tcp://192.168.1.115:9100` (its IP),
Model = `QL-1060N`. Reserve that IP on the router so it doesn't change. A second or "burst" station can point
at the same address; the printer handles one ticket at a time.

**Default tickets** are 62×85 mm on **DK-22205 62 mm continuous** tape, with an automatic cut.

**DK-11209 (62×29 mm die-cut address labels):** set Label / paper to **DK-11209**. The app then sends
die-cut media (type 0x0B, width 62 mm, length 29 mm) and a compact **portrait** ticket meant to be
read with the 62 mm side vertical (29 mm wide × 62 mm tall): the Ice Fish Fest logo at the top
(thresholded for thermal), then the angler's name (large), species, weight, ticket #, and a short
weigh-in time (e.g. Dec 2, 8:42 PM), stacked, with the text horizontal. Station, badge, ticket code,
QR, and the "WEIGH TICKET – REPRINT" line are omitted so the type can stay large. The portrait
271×696 layout is rotated 90° counter-clockwise onto the 696×271 raster (feed is the short side).
That matches a v0.2.4 print photographed with the 62 mm side vertical and the old text reading
downward — same hold, now upright left to right. The calibration pattern and DK-22205 tickets are
unchanged. Switch back to **Label** before loading DK-22205 again. Angler tickets (badge cards) are 62 × 29 mm
landscape and print on DK-11209 as well as continuous tape.

A **Print calibration pattern** button in Settings → Printer (Direct mode only) sends a 696×271 test label
(1-dot border, top ruler every 50 dots, TOP-LEFT / BOTTOM-RIGHT, and a corner-to-corner diagonal)
so you can see which pins printed and whether the image is mirrored. Load the DK-11209 roll first.

**QL-1060N pin map (v0.2.4):** the official raster manual lists 544+696+56 for 62 mm tape (DK-22205 and
DK-11209). A v0.2.2 calibration print on this QL-1060N showed the media at the other end of the
1296-pin head (pins 56–751). A v0.2.3 print with left margin 56 and **Mirror horizontally** on filled
the label correctly with unmirrored text, so the 1060N head row is reversed. The app therefore packs
56+696+544, mirrored, by default — including DK-22205 continuous and tickets/badge cards. QL-800 stays
12+696+12; like QL-500, QL-800 uses the same pin table with the row mirrored (since v0.2.15, after a v0.2.14 QL-800 test print came out mirrored). Settings → Printer has two Advanced (QL-1060N) options — **Raster left margin (pins)**
(default 56) and **Mirror horizontally** (default on). Existing settings.json files that lack those
keys get the same defaults; an explicit saved value is kept.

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

Ticket edits / voids and walk-up registrations go through the same queue. Click the **waiting** or
**failed** chip to see every change, upload now, try rejected ones again or discard them. If the server
**rejects** a change (for example, the angler was deleted, or Admin mode had locked), it moves to **N failed
to upload** with the reason.

You can start the app and keep weighing offline if you signed in on this laptop before (the angler list
and species are cached). Signing in the first time needs the internet.

## Never prints twice by itself

Each print is one attempt. If the printer can't be reached, the app says **Not printed** and offers a
button. If a ticket might have partly gone out, it asks you to check the printer first; any second copy
says **REPRINT**.

## Files and logs

`%LOCALAPPDATA%\IceFishWeighIn\`: `settings.json`, `queue.json` (waiting to upload), `failed.json`,
`cache-*.json` (offline copy of the tournament), `codes-*.json` (badge numbers reserved for offline walk-ups),
`printed.json`, `session.bin` (sign-in, encrypted for
this Windows user), `app.log`.

## Security

The app ships only the public (publishable) Supabase key — the same one in the website's `config.js`.
Everything is enforced by the database's Row Level Security, so a staff account can do exactly what it can
do on the website. There is no secret or service-role key in the app. The admin PIN is checked by the
database (`verify_admin_pin`); the app never stores it.

## Building from source

Needs the .NET 8 SDK. From `desktop/`:

```
./build.sh        # tests + publishes artifacts/IceFishWeighIn-<version>-win-x64.zip
dotnet test       # tests only (Linux/macOS/Windows)
```

The Brother raster code is a C# port of `print-helper/qlraster.go`; the tests include Brother's official
62 mm golden rows and a check that it produces byte-identical jobs to the Go helper.
