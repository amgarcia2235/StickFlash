# StickFlash: design spec (v0.2)

A Mac app that turns a USB stick into a BIOS flasher for a chosen server board.
Plug in a stick, pick the board and BIOS version, pick a mode, press **Write**.
The app writes the stick, checks it, and gives you a step-by-step card for the server.

Decisions so far:
- **Platform:** Mac only, native SwiftUI.
- **Stick mode:** both "auto-flash one board" and "multi-board menu", chosen for each stick.
- **Firmware source:** the local library first, plus vendor downloads.
- **Changed December 18, 2026:** StickFlash no longer compares BIOS files with vendor hashes, so the hash
  badges, the `sha256_source` rules and the blocked mismatch described below are gone. What was written
  to the stick is still read back and compared.
- **Users:** just you, but with instructions detailed enough for a less-experienced DC tech to follow.
  No installer, signing or notarization is needed for v1.

---

## 1. Goals and non-goals

**Goals**
- Flash any board in `Documents/Work/Firmware` in a few clicks, with no hand-copying files.
- Never flash the wrong board or a corrupted file: check the hash on the Mac, again on the stick,
  and check the board at boot.
- Give instructions you can follow cold at 3 a.m. in a cold aisle.
- Reuse what already works: the NY1 BIOS USB v2 boot menu and the X11SLL-F auto-flash ISO.

**Non-goals (v1)**
- BMC firmware flashing. v1 is BIOS only; BMC files are listed with a "use the BMC web UI" card.
- Windows or Linux builds.
- Building boot sectors from scratch. We start from a known-good template image instead.

---

## 2. The flow (4 screens)

```
[1 Stick]  ->  [2 Board + version]  ->  [3 Mode + options]  ->  [4 Write + card]
```

1. **Stick.** Lists external USB disks only (internal disks are never shown), with name, size and
   current contents. A big warning: "Everything on <name> (32 GB) will be erased."
2. **Board + version.** Search box ("x11ssl", "e3c242") and a list grouped by vendor. Each version
   shows its date, notes such as "beta" or "final", a hash status badge (✔ verified / ⚠ no hash /
   ✖ mismatch), and a "newer on vendor site" badge when the update check finds one.
   Multi-select is allowed only in Menu mode.
3. **Mode + options.**
   - **Auto-flash**, one board only: boots, checks the board, backs up, flashes, reports done.
   - **Menu**: NY1-style menu with every board you selected.
   - **Files only**: a plain FAT32 stick for boards that flash from inside BIOS setup
     (ASRock Rack Instant Flash).
   - Options: back up the current BIOS first (on by default), keep settings or wipe
     (the vendor's default flags), and ME region (off by default, red, needs Y twice).
4. **Write + card.** A progress bar (erase → write template → copy firmware → generate scripts →
   check hashes on the stick → eject). Then the **Instructions card** (see section 7), which can be
   printed or shown as a QR code that opens it on your phone.

---

## 3. Firmware library and catalog

The source of truth stays where it is now:

```
Documents/Work/Firmware/<Vendor>/<Board> (BIOS x.y[, BMC z])/
```

StickFlash adds one file to each board folder: **`stickflash.json`**. The app writes a first draft by
looking at the files in the folder, and you fix anything that's off in an editor sheet inside the app.

```json
{
  "vendor": "Supermicro",
  "board": "X11SSL-F",
  "aliases": ["X11SSL-F", "X11SSL-CF", "X11SSL-nF"],
  "smbios_match": ["X11SSL-F"],
  "bios": [
    {
      "version": "3.6",
      "date": "2025-04-25",
      "status": "release",
      "path": "BIOS_X11SSLF-089A_20250425_3.6_STD",
      "image": "X11SSLF9.425",
      "sha256": "…",
      "sha256_source": "Supermicro Firmware Reference",
      "boot": "legacy",
      "recipe": "supermicro-afudos",
      "vendor_url": "https://www.supermicro.com/…",
      "notes": "BIOS first, then BMC."
    }
  ],
  "bmc": [{ "version": "1.74.11", "path": "BMC_X11AST2500-4101MS_20221027_01.74.11_STDsp.bin",
            "method": "bmc-web" }],
  "boot_key": "F11",
  "setup_key": "DEL",
  "post_flash": ["AC power-cycle (pull both PSU cords 30 s)", "Enter setup, load optimized defaults", "Set date/time"]
}
```

- `smbios_match` is what the stick compares at boot (the board name from SMBIOS type 2).
- `sha256_source` records where the trusted hash came from: the vendor page, the Firmware Reference,
  or "self (first download)". Only the first two count as ✔ verified.
- Folder names on the stick are made automatically (8.3-safe for DOS: `\FW\X11SSL\V36`).

---

## 4. Recipes (how each board family actually flashes)

A **recipe** is a template that says which boot environment to use, which tool runs, and which
script gets generated. Recipes live in the app, so a new board only needs a catalog entry.

| Recipe | Boards (from your library) | Boot | What runs |
|---|---|---|---|
| `supermicro-afudos` | X9DRi-F, X9SCM-F, X9SRi-F, X10DRL-i, X10DRi(-T), X10SLD-F, X10SLL-F, X10SLM-F, X10SRL-F, X10SRi-F, X11SSL-F | FreeDOS (legacy/CSM) | Vendor `FLASH.BAT`, or `AFUDOS <img> /P /B /N /C` |
| `supermicro-uefi` | X11DPL-i, X11DPi-NT, H13SAE-MF | UEFI shell | Vendor `flash.nsh` (AFUEFI64) |
| `asrockrack-instant` | B650D4U, E3C242D4U2-2T, TRX40D8, X470D4U2, X570D4U(-2L2T), Z690D4ID | Files only, FAT32 | BIOS setup → Tool → **Instant Flash** picks up the file |
| `asrockrack-afuefi` | same, as a fallback | UEFI shell | `AFUEFI64 <img> /P /B /N /K /L` (check per board) |
| `gigabyte-uefi` | MZ33-AR1 rev 3.x, MC13-LE3 | UEFI shell | Vendor script from the zip (`flash.nsh` / `update.nsh`) |
| `msi-afuefi` | D3051GB2N-10G | UEFI shell | AFUEFI64 with the vendor's flags |
| `asrock-instant` | WRX90 WS EVO | Files only | BIOS setup → Instant Flash |

Rules for every recipe:
- **Prefer the vendor's own script** when the package has one. Generate a command only when it doesn't.
- **Back up first**: `AFU… /O backup.rom` saved to `\BACKUP\<board>-<date>.ROM` on the stick.
- Each recipe has an **"easiest path"** rank. The app suggests it but you can override:
  Instant Flash (no boot tricks) > UEFI script > DOS script.

---

## 5. Stick layouts

The app starts from a **template image** (taken from `NY1-BIOS-USB.img`, with its firmware folders
emptied). It holds:
- MBR with one FAT32 partition, bootable both ways:
  - legacy: FreeDOS kernel and boot sector, the NY1 menu, AFUDOS
  - UEFI: `\EFI\BOOT\BOOTX64.EFI` (UEFI shell), the NY1 UEFI menu, AFUEFI64
- `\TOOLS\` (shared flash tools) and `\STICKFLASH.JSON` (what's on the stick and the hashes)

| Mode | What the app adds |
|---|---|
| Menu | `\FW\…` and `\UEFI\…` folders, with a `LABEL.TXT` in each. The NY1 menu picks them up as it does now. |
| Auto-flash | One board folder, plus `AUTOEXEC.BAT` (legacy) **or** `startup.nsh` (UEFI) that runs `CHECK → BACKUP → FLASH → DONE` with no menu. It also writes `\RESULT.TXT`, so you can see what happened by plugging the stick back into the Mac. |
| Files only | Plain FAT32 (no template): the BIOS file at the root under the name the vendor expects, plus `README.TXT`. |

**Board check at boot:** auto-flash compares SMBIOS against `smbios_match` and stops with a big red
"WRONG BOARD: this is X10SRL-F, stick is for X11SSL-F" before touching anything.
The NY1 menu already reads the board, so we reuse that.

---

## 6. Writing the stick (Mac side)

- List disks with `diskutil list -plist external physical`, and never offer `disk0`/internal disks.
- Elevated steps (unmount, raw write) go through one admin prompt
  (`do shell script … with administrator privileges`), which is good enough for a personal tool.
  **Changed December 17, 2026:** the raw write now goes through `/usr/libexec/authopen -stdoutpipe`
  (macOS opens the disk after the password and passes the open file back), because macOS refused a root
  `dd` to a real USB stick without Full Disk Access. StickFlash writes through that file itself, with progress.
  A privileged helper is only needed if this ever goes to the team.
- Steps: `diskutil unmountDisk` → write the template to `/dev/rdiskN` → mount → copy firmware →
  generate scripts → **re-read every file and compare SHA256** → `diskutil eject`.
- If any hash doesn't match after writing, the card shows **FAILED, do not use** and the stick is
  not ejected as good.

---

## 7. Instructions card (detailed enough for someone new)

Generated for each stick from the catalog and recipe. Example for auto-flash on X11SSL-F:

```
STICKFLASH  ·  Supermicro X11SSL-F  ·  BIOS 3.6 (2025-04-25)  ·  AUTO-FLASH
Stick written 2026-12-16, all 7 files verified ✔

BEFORE YOU START
 [ ] Server is the X11SSL-F (check the sticker or the BMC "System" page)
 [ ] Approval from the sysadmin if this is a customer server
 [ ] Server on a UPS / stable power. Do NOT power off during the flash.

STEPS
 1. Plug the stick into a REAR USB port.
 2. Power on. Press F11 repeatedly until the boot menu appears.
 3. Pick the entry WITHOUT "UEFI" in front of it (legacy boot).
 4. The stick checks the board, saves a backup, then flashes. It takes ~3 min.
    You will see "FLASH OK". Do not touch anything until then.
 5. Pull BOTH power cords for 30 s (AC power-cycle), then plug back in.
 6. Press DEL to open setup → Save & Exit → "Restore Optimized Defaults" → Save.
 7. Check that the BIOS version on the setup main page says 3.6.

IF SOMETHING GOES WRONG
 - "WRONG BOARD": stop. Wrong stick or wrong server.
 - Flash error before 100 %: do NOT reboot. Run it again from the stick (step 2).
 - Server won't POST after the flash: see the recovery section for this board.
```

Recovery notes go in a `recovery` field for each board (for example, the Supermicro BIOS recovery
procedure, or using the BMC's own BIOS update page).

---

## 8. Vendor downloads and update checks

- Each version can have a `vendor_url`. **Check for updates** fetches the board's vendor page and shows
  newer versions it finds. It never auto-downloads.
- **Download** saves to the right library folder and unzips it into its own folder. The download is
  only ✔ verified if a vendor or reference hash matches. Otherwise it is "⚠ self-hashed".
- ASRock Rack blocks automated readers, so for them the app opens the page in the browser and you drop
  the downloaded zip onto the app, which files it correctly.
- Downloads go only to the vendor's own domains (supermicro.com, asrockrack.com, gigabyte.com,
  msi.com, asrock.com).

---

## 9. Safety rules (enforced, not just shown)

From the Supermicro Firmware Reference / NY1 README:
1. (Dropped December 18, 2026: vendor hash comparison.)
2. Board check at boot before any write.
3. Back up first (on by default).
4. BIOS first, then BMC, on X10 and older. The card says so.
5. Wipes and the ME region: red, and Y typed twice (same as NY1).
6. Beta BIOS (TRX40D8 1.19F, X470D4U2 4.19C): yellow badge and an extra confirm.
7. After a BMC flash: the card reminds you to set date, time and NTP.

---

## 10. Build plan

| Milestone | Scope | Done when |
|---|---|---|
| **M1: Library** | Scan `Firmware/`, draft `stickflash.json`, editor sheet, hash status | All 25 boards listed with correct recipe and boot mode |
| **M2: Files-only + Menu** | Template image, stick writer, NY1 folder layout, verify after write | A menu stick from the app boots the same as the current NY1 stick |
| **M3: Auto-flash** | Generated `AUTOEXEC.BAT` / `startup.nsh`, board check, backup, `RESULT.TXT` | X11SSL-F and E3C242D4U2-2T auto-flash end to end |
| **M4: Cards** | Instructions card, print, QR | Card printed for each of the 3 modes |
| **M5: Vendor** | Update check, download, drag-and-drop import | Supermicro and Gigabyte update checks work. ASRock Rack drop-in works |
| Later | ColdAisle: mount the stick image over BMC virtual media (no USB at all) | n/a |

## 11. Open questions

1. Which project folder? Suggest `~/Developer/StickFlash` next to ColdAisle and DriveGlance.
2. Keep the NY1 menu as is, or redo its look (same engine)?
3. MSI D3051 and Gigabyte MC13-LE3 aren't on the NY1 stick yet: confirm their flash flags from the
   vendor readmes when we write their catalog entries.
4. Is "AFUDOS `/P /B /N /C`" right for all Supermicro X9/X10, or only X11SSL? It came from the
   X11SLL-F work, so check each package's `FLASH.BAT`.
