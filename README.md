# Ice Fishing Tournament Tracker

Live site: https://twinrig.github.io/ice-fishing-tracker/

A static web app (GitHub Pages) backed by Supabase (Postgres + Auth + Realtime).
Several gate laptops, weigh stations, an admin laptop and a big-screen TV share the same live data.

| File | What it is |
| --- | --- |
| `index.html` | Page layout |
| `app.js` | All app logic (auth, offline queue, realtime, leaderboards, badges, CSV) |
| `config.js` | Supabase URL + **publishable** key (safe to be public) |
| `supabase/migrations/` | Database schema, security rules and functions |

## How it works

**Who can do what** (enforced in the database with Row Level Security, not just hidden buttons):

| Role | Can do |
| --- | --- |
| `admin` | **Admin mode** (needs the PIN): everything – Setup (tournaments, species, divisions, big screen, imports, exports), the Issues tab, deleting – plus everything Normal can do |
| `normal` | **Normal mode**: Participants (walk-ups, find people, print badge cards), Weigh-in (record, find / edit / void / restore tickets), Leaderboard, Big Screen, and Report an issue (own reports only). No Setup, no Issues management |
| public (not signed in) | Leaderboard only: names, placements, species and weight (lbs) of each counted fish. No emails, phones, ages or ticket types. |

A signed-in account with no role in `staff_roles` can see nothing. There are only two modes (Nov 2026 – the old gate /
weigh / screen roles were merged into `normal`). Admin accounts can use both modes: workers use an admin-signed-in
laptop in **Normal** mode, and switching to **Admin** asks for the PIN. A `normal` account only has Normal mode (no
mode picker).

**Live updates.** Staff stations get changes instantly through Supabase Realtime.
The public leaderboard and the big screen don't use Realtime (the free plan allows 200 live connections).
Instead they call one small function, `get_leaderboard`, every 45 s (public) or 15 s (TV). If nothing changed
since the last call, the reply is about 30 bytes, so several hundred phones watching all day stays well inside the
free plan's 5 GB/month of data transfer.

**Offline.** Gate and weigh writes are saved on the laptop first (a queue in the browser's storage) and sent
when the connection is back. The bar under the title shows Online/Offline and how many changes are waiting.
Every record gets its ID on the laptop, so a retry can never create a duplicate. Each gate laptop reserves
25 badge numbers ahead of time, so walk-up badges still print with a real `yyyy_#####` number while offline.
The participant list is cached so weigh stations can still look people up offline.

Things to know:
- A laptop must have been online and signed in at least once (that day) to have the participant list cached.
- If a change is rejected by the server (for example, no permission), it shows as "failed" in the sync
  queue, where you can retry or discard it.
- Reserved but unused badge numbers leave gaps in the numbering. That's harmless.

**Public leaderboard link (no sign-in needed):** `https://twinrig.github.io/ice-fishing-tracker/?t=<tournament id>&view=leaderboard`.
It opens a leaderboard-only page (tournament name, last-updated time, and a button for each board: **Overall**,
each youth division, and each species) styled like the big screen, with no staff tabs, mode picker, tournament
picker or sign-in button – even on a signed-in staff laptop. The selected button is kept in the link
(`…&view=leaderboard#board=overall` or `#board=walleye`) so people can share it. The page refreshes every 45 s.
Older links (`?t=<id>` on its own, `#board=youth`, or `#board=species`) still work: the last two open the first
youth division or the first species board.

**Big screen URL (no sign-in needed):** `https://twinrig.github.io/ice-fishing-tracker/?t=<tournament id>&screen=1`.

**Staff** use the plain address `https://twinrig.github.io/ice-fishing-tracker/`. The full app keeps the current
tournament and screen in the address (`?t=…&tab=…`), so reloads stay put. Switching mode (Admin / Normal) jumps to that mode's main screen; the tournament picker at the top applies to every screen and is remembered.
The admin Setup tab shows the exact links for the selected tournament.

## One-time setup (admin)

1. **Turn off public sign-ups.** Supabase dashboard → Authentication → Sign In / Providers →
   turn off "Allow new users to sign up". Staff accounts are created by the admin only.
2. **Create each staff user.** Authentication → Users → Add user → Create new user. Enter their email and a
   password, and tick "Auto Confirm User". (Shared station accounts like `gate1@yourclub.org` work fine too.)
3. **Give them a role.** Open the SQL Editor and run (change the email, role and name):

```sql
-- roles: 'admin' or 'normal'
insert into public.staff_roles (user_id, role, display_name)
select id, 'admin', 'Chris'
from auth.users
where email = 'you@example.com'
on conflict (user_id, role) do nothing;

-- a worker / station account (Normal mode only)
insert into public.staff_roles (user_id, role, display_name)
select id, 'normal', 'Gate laptop 1'
from auth.users
where email = 'volunteer@example.com'
on conflict (user_id, role) do nothing;

-- see everyone's roles
select u.email, s.role, s.display_name
from public.staff_roles s join auth.users u on u.id = s.user_id
order by u.email;

-- remove a role
delete from public.staff_roles
where role = 'weigh'
  and user_id = (select id from auth.users where email = 'volunteer@example.com');
```

Once you're an admin you can also add roles from the Table Editor (`staff_roles`) or via the API.
To remove someone completely, delete their user in Authentication → Users (their roles go with it).

4. **Set the admin PIN** (see "Admin PIN" below) – without it nobody can switch into Admin mode.
5. **Sign in on the site** with "Staff sign in", switch the mode picker to **Admin** (enter the PIN), go to **Setup**,
   create the tournament (name, year, event date, species, youth divisions) and set the big-screen scrolling.
   New tournaments start with the organizer's youth divisions **Teenage 13 to 17** (13–17) and **Kids 12 & Under**
   (max 12). There is no senior division.

## Leaderboards (organizer rules, Nov 2026)

- **Every weigh-in counts** – an angler can weigh as many fish as they like, including several of the same species.
- **One fish per angler per board.** Each board uses the angler's best fish for that board:
  - **Overall** – everybody, ranked by their **single biggest fish of any species**.
  - **Youth Divisions** – a section each for **Teenage 13 to 17** and **Kids 12 & Under**, ranked by each kid's single
    biggest fish. Kids are on Overall **and** their youth division (an 11-year-old with a 3 lb bass can be 4th Overall
    and 1st in Kids 12 & Under).
  - **Species** – a section per species, ranked by each angler's biggest fish **of that species**.
  - Example: Bob weighs crappie 2, bass 3, bass 3.5, walleye 4 → Overall shows his 4.00 lb walleye; Bass shows his
    3.50 lb bass; Crappie shows his 2.00 lb crappie.
- Overall and Youth Divisions show aligned columns **Angler | Species | Time | Weight** (the counted fish). Species
  boards show **Angler | Time | Weight** only (the section is the species). No division text. Same on the big screen.
  **Time** is the original weigh-in time in Central Time (e.g. 1:42 PM); editing a ticket does not change it.
- **Tie-breaker: the first fish weighed in wins.** Equal weights are ranked by earliest `weighed_at` (then ticket
  number). Ranks are unique – ties no longer share a place. Voided tickets don't count.
- The **Leaderboard** page (public and staff) uses the same navy styling as the Big Screen, edge-to-edge with
  **no ice-blue page frame** and **no auto-scroll**. A row of buttons switches between **Overall**, each youth
  division and each species (the active button is highlighted; the selection is kept in `#board=…`). Each board
  lists **everyone**, not just the top N. Buttons wrap on a phone.
- The **Big Screen** shows the **top 10 Overall, top 5 in each youth division and top 3 in each species** on one page
  that scrolls: it pauses at the top, scrolls down, pauses at the bottom, then fades back to the top. Admins set
  **Scroll speed** (pixels per second; slow ≈ 20, normal ≈ 40, fast ≈ 80) and **Pause** (seconds) in
  Setup → **Big screen & header**. The TV picks up changes within about 15 s. If everything fits on the screen it
  doesn't scroll.
- The boards are fixed (the old configurable boards and the Total weight / Biggest fish "Metric" are gone; the
  `leaderboard_configs` table is no longer used).

## Header graphic

The text title "Ice Fishing Tracker" is replaced by a header graphic when one is available:
- Put the image in the repo as **`assets/header.jpg`** (or `assets/header.png`; used by every tournament), or
- set **Header image URL** in Setup → Big screen & header for one tournament (`https://…` or `assets/…`).
If neither loads, the text title is shown. Suggested size: **2400 × 300 px** (8:1, wide banner), PNG or JPG,
under ~500 KB, with the important content away from the left/right edges. It's shown full-width at the top of the
staff app and the public leaderboard, and above the big-screen leaderboard (up to 18% of the screen height).

## Admin PIN

Only a few admin accounts sign in. An admin signs a laptop in, then workers use it in **Normal** mode
(registration, weigh-in, leaderboard, big screen). Switching that laptop into **Admin** mode asks for the admin PIN.

**Set or change the PIN:** Supabase dashboard → **Table Editor**
(https://supabase.com/dashboard/project/cqnqqjaoeqsdakrdijzr/editor) → schema `public` → table **`app_settings`** →
the single row (id 1) → double-click the **`admin_pin`** cell → type a PIN of 4–32 characters → Enter / **Save**.
It takes effect immediately on every laptop. Clear the cell (NULL) to block Admin mode everywhere.

- **No PIN set = Admin mode is refused** (the safer default). The app says "No admin PIN is set yet".
- The PIN is checked by the database (`verify_admin_pin`); browsers can never read the `app_settings` table.
- **5 wrong tries → locked for 5 minutes** (per admin account).
- A correct PIN unlocks Admin for that sign-in on that laptop only. The database itself refuses admin-only changes
  (Setup, tournament/board edits, deleting a tournament) unless that sign-in is unlocked, so hiding the
  menu isn't the only protection. Admin accounts can always do Normal-mode work without the PIN.
- **Locks again** when you pick another mode, sign out, after **10 minutes without activity**, or 30 minutes after the
  last activity check (it's kept alive while you're using it).
- **Offline:** the PIN can't be checked without internet, so Admin mode can't be entered offline. A laptop that was
  already unlocked stays in Admin until the unlock time runs out; Normal mode keeps working offline as before.
- On the local VM copy, set the PIN the same way in its Studio (http://192.168.1.127:54323 → Table Editor → `app_settings`).

## Tournament day checklist

- **Free plan pauses after 7 days of no activity.** Open the site or dashboard a few days before the event,
  and un-pause it in the dashboard if needed. (Or upgrade to Pro for that month.)
- Sign in on every station while you have a good connection so the participant list and badge numbers are cached.
- Set the tournament's status to **Active** so it's the default on the public page.
- Angler tickets (badge cards) are 62 × 29 mm and print through the browser print dialog; pick the Brother QL with 62 × 29 mm labels (DK-11209). Weigh tickets
  print automatically on Submit (see [Weigh tickets and auto-print](#weigh-tickets-and-auto-print-brother-ql-800)).

## Ages and youth divisions

- **Overall is automatic – everybody is in it.** It's not an age division, so don't add an "Overall" row in Setup
  (the app and the database refuse it). Youth divisions are only for kids.
- Each participant has an **age** (whole years) – required on the walk-up form – and an optional **birth date**.
  When a birth date is stored, the age is calculated as of the tournament's **event date** (today if no event date
  is set) and recalculated automatically if the event date changes.
- In **Setup**, each youth division has a **Min** and **Max** age. Leave Min blank for "and under" (Max 12 =
  "12 & Under"). If two youth divisions overlap, there's a warning and the first one listed wins.
- **Divisions are always automatic** from age / birth date. There's no division choice on sign-up. The database
  assigns it on every add, import and age edit, and re-assigns everyone when the ranges change.
- Adults (older than the oldest youth division) show as **"Overall"** – that's normal.
- A participant with **no age** is flagged in red on the Participants tab ("need an age" link filters to them).
  They're on Overall but can't be placed in a youth division until an age is added.

## Sign-up (walk-up form)

Required: **full name**, **age** (or birth date), **email**, **phone**, and **One hole ticket / Two hole ticket**.
The form won't save until they're filled in (email and phone are checked for a sensible format). The ticket type is
stored on the participant (`hole_tickets` = 1 or 2), shown in the participant list and on the badge card, and
included in the participants export. The Participants tab counts one-hole / two-hole tickets and flags anyone
(e.g. imported) missing an email or phone.

## CSV formats

- **Participants (Setup → Import → Preview → Import):** `name`, `email`, `phone`, `age` and/or birth date, optional
  `hole_tickets` (`1`/`2`, `one`/`two`, `1 hole`/`2 holes`; also read from `holes` or `ticket`).
  - Rows missing an email or phone (or with one that doesn't look right) are flagged in the preview; they still import,
    and the Participants tab flags them so the gate can fill them in.
  - A division / group column is **ignored** – divisions are always worked out from age.
  - Participant numbers are **always assigned automatically**. An `id`/`code`/`participant_id` column in the file is
    ignored, and the preview says so.
  - Birth date headers (any case): `birthdate`, `birth_date`, `dob`, `date_of_birth`, `birthday`.
  - Date formats: `2014-03-09`, `2014/3/9`, `3/9/2014`, `03/09/2014`, `3/9/14` (US month/day order).
    Two-digit years use the most recent century that isn't after the event date (`1/1/30` = 1930, `3/9/14` = 2014).
  - If both an age and a birth date are given, the **age column wins**; the birth date is only used when the age is
    blank. The preview flags any disagreement, and in that case the birth date is not saved (the database would
    otherwise recalculate the age from it). A date that can't be read is flagged and ignored.
  - Nothing is saved until you click **Import** under the preview.
  Re-importing the same file skips rows already imported.
- **Exports (Setup):** participants (including `age`, `birth_date`, `youth_division`, `hole_tickets`, `email`, `phone`),
  weigh-ins, leaderboard (`board, section, rank, name, species, lbs, weighed_at`).

Weights are a single decimal-pounds value (`catches.weight_lbs`, 2 decimals, must be > 0 and ≤ 500).
There is no angler check-in step, no fish length and no staff initials. Each weigh-in automatically records the
signed-in staff account (`recorded_by`) and the station name set on that laptop.

## Finding and editing weigh tickets

Weigh-in tab → **Find / edit tickets** (Normal and Admin). The list shows the newest tickets first; search by
angler name, angler number (`2027_00012` or just `12`), ticket number (`#42` or `42`), or the code printed on the
ticket (e.g. `CD0E7848`). Tap a ticket to change the angler, species, weight or add a note, reprint it, or **Void**
it (a reason is required; voided tickets are struck through, drop off every leaderboard, and can be **Restored**).
Edits work offline like weigh-ins and sync later; leaderboards update on their own.

- **Every weigh-in counts** – there's no "already has a walleye" prompt and no held tickets. Boards pick each
  angler's best fish automatically, so weighing a bigger fish of the same species simply moves them up.
- Ticket numbers (#1, #2, …) are per tournament and assigned by the server when the weigh-in syncs (a ticket weighed
  offline shows `#…` until then; its printed code always works for searching).
- Any staff account (Normal or Admin) can edit any ticket in the tournament. The database enforces this.
- Every edit, void and restore is logged with who (email) and when, showing old → new values (the ticket's
  "Change history"). The weigh-in CSV export includes ticket number, code, note and last-changed time.

## Windows weigh-in app (alpha, optional)

Weigh-in and registration laptops can run the **Windows weigh-in app** instead of the website. It uses the same
Supabase database, staff sign-in, admin PIN and rules, saves changes on the laptop when the Wi-Fi drops, and prints
tickets and badge cards straight to a Brother QL-800 / QL-1060N (or any Windows printer) without the print helper.
Since v0.2.0 it covers everything in the website's Normal and Admin modes (weigh-in, ticket edits/voids,
participants and walk-ups, setup, CSV import/exports, issues); the leaderboard and big screen stay on the website. Download the zip from the Releases page (tag `weighin-app-v…`);
setup is in [desktop/README.md](desktop/README.md). v0.2.14 adds raffle ticket pricing (1 for $20, 3 for $40, 10 for $100) to the raffle purchase dialog in both apps, with bundle quick buttons and the live dollar total, and shows raffle tickets sold and dollars collected in the Participants summary and the Admin Raffle tab (needs the raffle_pricing migration). v0.2.13 adds **Raffle tickets**: a Raffle button on each participant (web and desktop) records a purchase and prints one 62 x 29 mm raffle ticket per ticket bought (raffle icon, angler name, Code 128 barcode, timestamp) followed by an updated angler ticket showing the raffle total; the Leaderboard gets a Raffle Winners tab (also shown on the Big Screen), and admins enter winners in a new Raffle tab (needs the raffle_tickets migration). v0.2.12 removes the separate Adult leaderboard category (keeping Overall, youth divisions, and species), wires Leaderboard prizes across Overall, youth divisions, and species with tournament defaults (Setup, Leaderboard, Big Screen, CSV export; needs the `leaderboard_prizes_no_adult` migration), and adds day-of participant editing (including optional notes) directly from the Weigh-in screen as well as Participants for Normal staff in both apps. v0.2.11 prints the angler's full badge code (e.g. 2026_00042) on the weigh ticket instead of the weigh ticket #, and adds an optional **Backup / audit printer** in desktop **Setup → Printer (this laptop)** that prints a second copy of each new weigh-in ticket (Auto-cut off by default; a backup failure only shows a warning). Setup in both apps also gets **Prizes by age group** (Adult and each youth division: a prize count and editable prizes), shown in a Prize column on the age-group Leaderboard and Big Screen (needs the `age_group_prizes` migration). v0.2.10 prints the full badge code (e.g. 2027_00042) instead of #42 under the barcode on the angler ticket, with the underscore drawn as a solid black bar. v0.2.9 makes the angler ticket (badge card) a 62 × 29 mm landscape label in both apps: name, age group · hole count, Code 128 barcode and the full badge code (e.g. 2027_00042) small underneath, with no QR code; it prints on DK-11209. v0.2.8 fixes saving a future event date (e.g. 2027-01-01) in the desktop Setup screen, and the participant CSV import in both apps now reads the registration-system export ("Ticket: First Name", "Ticket: Last Name", "Ticket: Age", "Order: Phone Number", "Item"; rows whose name starts with "Test" are skipped). v0.2.7 moves the printer settings (including auto-print, Test print and the calibration pattern) from the Settings window to **Setup → Printer (this laptop)** (Admin mode). v0.2.6 adds a **QL-500** Direct model (same 12+696+12 pack as the QL-800, row mirrored). v0.2.5 redesigns the DK-11209 ticket as a portrait label (logo, name, species, weight, ticket #, short time) read with the 62 mm side vertical. v0.2.4 packs the QL-1060N 62 mm window at pins 56–751 with the row mirrored (confirmed on DK-11209; also used for DK-22205); Settings defaults are **Raster left margin** 56 and **Mirror horizontally** on. v0.2.2 added a **Print calibration pattern** button (Direct mode) for DK-11209, after a v0.2.1 test print on a QL-1060N came out clipped. v0.2.1 added **DK-11209** (62×29 mm die-cut) as a paper choice.

## Weigh tickets and auto-print (print helper, MFC-J5010DW, QL-800, QL-500, or QL-1060N)

On the Weigh-in screen, **Species** is a two-column grid of large buttons (not a drop-down). Exactly one species
must be picked before submit; the pick clears after each fish so the next one is chosen fresh. The same buttons
are on the ticket edit form.

When the worker enters the weight and hits **Submit & Print Ticket** (or Enter), the weigh-in is saved and the
ticket prints right away, both online and offline (it's queued and syncs later). There's no preview window; the cursor goes
back to the participant-number box for the next angler.

On the Windows weigh-in PC, install the **local print helper** so tickets print silently (no Chrome print-preview flash).
It is a small program that runs only on that PC (`127.0.0.1`). Full install, test and troubleshooting steps:
[print-helper/README.md](print-helper/README.md). Download the Windows zip from the repo's **Releases** page.

- **Alpha testing** uses a **Brother MFC-J5010DW** inkjet on **letter paper**. The helper prints the 62×85 mm ticket
  at the **top-left** of the page at **actual size**, in black and white, with no scaling or rotation. Check the exact printer name in
  Windows **Printers & scanners** (it is often `Brother MFC-J5010DW Printer`) and put that name in the helper's
  `config.txt`.
- **Tournament day** uses a **Brother QL-800** (USB) or **QL-1060N** (network) with **62 mm DK-22205** tape. For near-instant printing, helper **v1.1.0** supports `mode = direct`: the site sends a 300 dpi PNG and the helper writes Brother raster commands (RAW to the Windows queue for USB, or raw TCP port 9100 for the QL-1060N). The Sumatra path (`printer = Brother QL-800` and `paper = label`) remains the default and the fallback. Setup examples and how to find the QL-1060N’s IP are in [print-helper/README.md](print-helper/README.md).
- If the helper is not running, the site **falls back** to the browser print dialog. You can leave
  `--kiosk-printing` on the Chrome shortcut for that fallback.
- The Weigh-in screen shows **Printer: … ready** or **Using browser print**. The printer settings — **Ticket format**,
  the **Local print helper** checkbox, **Auto-print tickets** and **Test print** — are in **Setup → Printer (this laptop)** (Admin mode, so they
  need the admin PIN once per laptop; saved in that browser only).

- **Ticket format** (drop-down in Setup → Printer (this laptop), saved on that laptop only) chooses the label size. The default
  is **DK-22205 62×85 mm continuous** (unchanged). Pick **DK-11209 62×29 mm die-cut** on a laptop that prints to a
  QL-500 (or another QL) loaded with DK-11209 labels.
- **Auto-print tickets** (checkbox in Setup → Printer (this laptop)) is **on** by default and saved per laptop. Turn it
  off on a laptop with no printer.
- **🖨 Reprint last ticket** reprints the last ticket from this laptop. Any older ticket: **Find / edit tickets**
  → open it → **Reprint**. Reprints are marked "REPRINT".
- **The default (DK-22205) ticket shows:** the Ice Fish Fest logo (black and white), the tournament name, "WEIGH TICKET",
  the ticket # and 8-character ticket code, the angler's name (large) and badge number (plus youth division if any),
  the species, the weight (largest), the date and time, the station, and who weighed it (the staff display name).
  Offline the ticket # isn't known yet, so it prints the ticket code (search it later in Find / edit tickets).
  Voided tickets reprint with "VOIDED – does not count".
- **Size (default):** 62mm wide x 85mm (2mm margins), black only. It's made for the Brother QL-800 with **62mm continuous
  tape (DK-22205)**. A 62x100 die-cut label (DK-11202) also fits. On a letter printer it prints small in the
  top-left corner, which works as a fallback.
- **The DK-11209 ticket** matches the Windows app (v0.2.5+): held taller than wide (29 mm wide × 62 mm tall), logo at
  the top, angler name large, species, weight, ticket # and a short time like "Dec 2, 8:42 PM". No QR, ticket code,
  station line, or "WEIGH TICKET – REPRINT". Voided tickets show a **VOIDED** banner under the logo. The browser page
  is the driver's landscape 62×29 mm (`@page { size: 62mm 29mm; margin: 0 }`) with the portrait layout rotated 90°
  counter-clockwise so the printed label reads upright when the 62 mm side is vertical. Black only, no headers or
  footers. If the local print helper is in direct raster mode, this format is sent as a 62×29 mm PDF through the
  Windows driver (Sumatra) instead of the 62×85 mm PNG.

### One-time setup on the weigh-in laptop (Windows)

1. **Install the Brother QL-800 driver** from Brother's support site (support.brother.com → QL-800 → Downloads →
   "Full Driver & Software Package"). Plug the printer in by USB, power it on, and load the DK-22205 62mm roll.
   Make sure the **Editor Lite** light is **off** (press the button until it goes out), or Windows won't see it as a printer.
2. **Set the paper:** Windows Settings → Bluetooth & devices → Printers & scanners → **Brother QL-800** → Printing
   preferences → Paper size **62mm** (continuous / "62mm x 100mm" for die-cut), Orientation Portrait → OK.
   (Printer properties → Advanced → Printing Defaults has the same setting; set it there too.)
3. **Make it the default printer:** same page → **Set as default**, and turn off "Let Windows manage my default printer".
4. **Set up Chrome's print dialog once:** open the tracker, record a test fish (or use Reprint), and in the print dialog
   pick **Brother QL-800**, **More settings → Margins: None**, untick **Headers and footers**, Scale **Default**,
   then Print. Chrome remembers these for the site.
5. **Preferred silent printing:** install the [local print helper](print-helper/README.md) (SumatraPDF + the
   Windows zip from Releases, then `install-startup.ps1`). The Weigh-in screen should say the printer is ready;
   use **Test print** (Setup → Printer). You do **not** need `--kiosk-printing` while the helper is running.
6. **Fallback silent printing (no helper):** browsers always show the print dialog unless they're started with
   `--kiosk-printing`. You can keep this shortcut even after installing the helper; it is only used if the helper
   is not running. Make a desktop shortcut for the weigh station:
   - Right-click the desktop → New → Shortcut → Target (Chrome):
     `"C:\Program Files\Google\Chrome\Application\chrome.exe" --kiosk-printing --user-data-dir="C:\IceFishWeigh" https://twinrig.github.io/ice-fishing-tracker/?tab=weighin`
   - Edge works the same way:
     `"C:\Program Files (x86)\Microsoft\Edge\Application\msedge.exe" --kiosk-printing --user-data-dir="C:\IceFishWeigh" https://twinrig.github.io/ice-fishing-tracker/?tab=weighin`
   - **Close every Chrome (or Edge) window first.** The flag only takes effect when the browser starts; that's why the
     separate `--user-data-dir` profile is used. Sign in to the tracker once in that window.
   - With `--kiosk-printing` Chrome prints straight to the **default printer** with the last-used settings
     (step 4), so set those first. If tickets come out tiny or blank, open the dialog once without the flag and
     re-check Margins None / paper 62mm.
   - Optional: add `--kiosk` too for a full-screen station (exit with Alt+F4).
7. Test: click **Test print** (Setup → Printer), then weigh a test fish. A ticket should print with no dialog, and the cursor should go back to the number box.

On a Mac or Linux laptop the flag is the same, e.g.
`open -na "Google Chrome" --args --kiosk-printing --user-data-dir=$HOME/IceFishWeigh https://twinrig.github.io/ice-fishing-tracker/?tab=weighin`.

### Brother QL-500 + DK-11209 (browser print through the Windows driver)

Use this when the laptop has the **Brother QL-500** Windows driver and is loaded with **DK-11209** (62×29 mm die-cut)
labels. Brave and Chrome (Chromium) work the same way.

1. In Windows **Printers & scanners** → **Brother QL-500** → Printing preferences, set the paper size to
   **2-3/7" × 1-1/7"** (62 × 29 mm). Set the same size under Printer properties → Advanced → Printing Defaults.
2. Open the live site, sign in, switch to **Admin** mode (PIN) and go to the **Setup** tab → **Printer (this laptop)**.
3. Set **Ticket format** to **DK-11209 62×29 mm die-cut** (saved on this laptop only). Leave other laptops on
   **DK-22205 62×85 mm continuous** if they still print 62×85 mm tape.
4. To print from the browser to the Windows driver, uncheck **Local print helper** (or leave it off if the helper is
   not running). Click **Test print**; then switch back to Normal mode for the Weigh-in tab.
5. In the browser print dialog: printer **Brother QL-500**, paper **2-3/7" × 1-1/7"** (62 × 29 mm), **Margins: None**,
   **Scale: 100%**, and turn **Headers and footers** off. Print. Chromium remembers these for the site.
6. After printing, hold the label with the 62 mm side vertical; the logo should be at the top and the text upright.

`--kiosk-printing` (the Chrome / Edge / Brave shortcut in step 6 above) can skip the print dialog and send the job
straight to the **default printer** using those last-used settings. Set the dialog once without the flag first. This
is not turned on by the website itself; add the flag to the browser shortcut if you want silent printing without the
helper.

## Colors / theme

Site colors are sampled from the logos and are CSS variables at the top of `index.html`: `--brand-blue` #034da2
(primary), `--brand-red-logo` #ec1d25 (logo red, decorative) and `--brand-red` #d0121b (same red one shade darker so white
text passes WCAG AA – badges, alerts, danger), `--brand-cyan` #00ade0 (waves), `--brand-ice` #91c9de / `--brand-ice-light`
#eaf5fa (backgrounds), `--tv-bg` #021d40 / `--tv-bg-2` #03306b (dark navy big screen).
Tailwind's blue / red / sky color scales are mapped to them, so changing a variable re-themes buttons, tabs, headings
and the big screen. Rank #1 gets a red badge. Icons: `assets/favicon-32.png`, `assets/icon-192.png`,
`assets/apple-touch-icon.png` (180×180); footer logo: `assets/logo-catfish-bay.jpg` (hidden if missing).

## Reporting issues (instead of GitHub Issues)

Anyone signed in with a staff account (Admin or Normal) sees **⚑ Report an issue** at the top
of the staff app. It opens a form with **Title**, **Type** (Bug / Feature idea / Question), **Priority**
(Low / Normal / High), **Description** and **Your name** (pre-filled with the account email; remembered on that
device). These are attached automatically (shown under "Attached automatically"): the current screen and mode,
the tournament, the page address, the app version (`appVersion` in `config.js`), the browser, the window size,
online/offline and how many changes are waiting to sync. The same form lists **Your reports** with their status and
any admin notes, so the reporter can follow up. Reports need an internet connection.

- **Admins** (in Admin mode, after the PIN) get an **Issues** tab: newest first, filter by status (default
  Open + In progress), counts of open / in progress / done / won't fix, and an open-count badge on the tab. Change
  **Status** (Open, In progress, Done, Won't fix), **Priority** and **Admin notes** (visible to the reporter) and
  click Save.
- **Who can see what** (enforced in the database): staff can add reports and see only their own; admins in Admin mode
  see and edit all; signed-in accounts without a staff role and the public site can't read or post anything.
  The reporter, email and attached details can't be changed from the app. Limit: 10 reports per hour and 30 per day
  per account (spam guard).
- **Supabase dashboard:** the `issues` table can also be viewed, sorted, filtered and edited directly in the Table
  Editor: https://supabase.com/dashboard/project/cqnqqjaoeqsdakrdijzr/editor (pick `issues`). Anyone with dashboard
  access (e.g. Jim) can triage there without signing in to the app; rows can also be added there.
- **Giving someone (e.g. a collaborator) the button:** create their login in Supabase → Authentication → Users →
  Add user (email + password; they can change it later), then add a row in `staff_roles` with their `user_id` and a
  role. `normal` gives the working screens + reporting; use `admin` only if they should also triage in the
  app (they'll need the admin PIN for the Issues tab).

## Deleting a tournament

Setup → **Danger zone – Delete tournament** (admins only, bottom of the page). The pop-up shows what will be deleted
(participants, weigh-ins, species) and the Delete button stays disabled until you type the tournament
name exactly (capital letters matter; spaces at the ends are ignored). The database re-checks the admin role and the
name and deletes everything in one transaction (`delete_tournament`). This can't be undone, so export the CSVs first.
Afterwards this laptop switches to another tournament and forgets the deleted one (cache, reserved numbers, unsynced
changes). Other staff laptops switch away automatically; public links for it show "not available".

## Sample file

`samples/test-anglers.csv` – 40 fake anglers (columns `name, age, birth_date, email, phone, hole_tickets`) mixing age
only, birth date only (mixed formats), both, and neither; kids in both youth divisions plus adults (Overall only);
hole tickets written as `1`, `2`, `one`, `two`, `1 hole`, `2 holes` (and two left blank); two rows missing an email
and one missing a phone so the preview shows those warnings.
Import it into a separate **test tournament**, not a real one.

## Backups

The free plan has no downloadable automatic backups, so take your own after each tournament day.
Get the connection string from the dashboard → **Connect** → "Session pooler" (works on IPv4 networks).
It looks like `postgresql://postgres.cqnqqjaoeqsdakrdijzr:[YOUR-DB-PASSWORD]@aws-…pooler.supabase.com:5432/postgres`.
Use a `pg_dump` that is version 17 or newer (the project runs Postgres 17).

```bash
export DB_URL='postgresql://postgres.cqnqqjaoeqsdakrdijzr:[YOUR-DB-PASSWORD]@aws-…pooler.supabase.com:5432/postgres'

# Everything the app owns, in one compressed file (restore with pg_restore)
pg_dump "$DB_URL" --schema=public --schema=private --no-owner --no-privileges -Fc \
  -f "ice-fishing-$(date +%F).dump"

# Or with the Supabase CLI (plain SQL files)
supabase db dump --db-url "$DB_URL" -f schema.sql
supabase db dump --db-url "$DB_URL" --data-only -f data.sql
```

The CSV exports in the Setup tab are a good human-readable backup too.

Note: the tables reference Supabase's `auth.users` and use `auth.uid()`, so a restore into a plain PostgreSQL
server (for example a local VM) needs those pieces stubbed or a local Supabase stack (`supabase start`).

## Security notes

- Only the publishable key is in the browser. Never put the `service_role`/secret key in this repo.
- The repo is public; anyone can read the code, but data access is controlled by the database rules above.
- Privileged database functions live in a `private` schema that the API doesn't expose.
