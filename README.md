# StickFlash

A Mac app that builds BIOS flash USB sticks from your firmware library (Supermicro, ASRock Rack,
ASRock, Gigabyte, MSI). The full design is in [STICKFLASH-DESIGN.md](STICKFLASH-DESIGN.md).

## Run

Double-click **~/Applications/StickFlash.app**. To rebuild it after changing code:

```bash
Scripts/make-app.sh
```

For development:

```bash
swift run StickFlash                      # the app, from source
swift run stickflash-cli scan             # read-only report of the whole library
swift test
```

## Using it

The window is a workbench: your boards lie on the mat, and the big USB stick at the bottom is the one you're making.

- **Boards:** every board in `~/Documents/Work/Firmware/<Vendor>/<Board> (BIOS x[, BMC y])/`, drawn from the real
  layout in the maker's own photo. Click a board or drag it to the stick. Or type part of its name and press Return. "Can't use" boards open the reason instead. A yellow mark means read something first.
- **Details** (the "i" on a board, or click it on the stick): BIOS version (pick an older one if the folder has
  several), the command that runs, BMC, warnings, and the steps at the server. Edit Details is ⌘E and saves to
  `stickflash.json`, the only file StickFlash writes there.
- **The stick:** the metal plug shows the drive that will be erased, and the switch picks how it flashes. **Test in
  Emulator** (⌘T) needs no USB stick; **Erase and Write** (⌘↩) makes it. A second board switches it to a Menu stick.

| Stick type | What's on it | Best for |
|---|---|---|
| Menu | Many boards. Boot, pick the board from the NY1 menu, back up, flash. | A toolkit stick for the DC |
| Single board | One board, its tools and vendor scripts, plus the BIOS at the root for Instant Flash | When you know the server |
| Auto-flash | One board. Boots, says what it flashes (UEFI sticks also show the board the server reports), waits for one key, backs up, flashes, writes RESULT.TXT. Runs once (DONE.TXT guard), and says so if it was started before. Keeps up to 9 backups. | Handing a stick to a tech |
| iKVM ISO | One board, as a file of 40 MB or more to mount as virtual media in the BMC. Shows what it flashes, asks twice, then flashes. **Saves no backup.** | A server nobody is standing at |

Every stick boots (FreeDOS + UEFI shell from the NY1 template) and carries AFUDOS, AFUEFI and the
vendor scripts. Every file is read back and compared before the stick ejects; when it finishes,
the app shows the at-the-server steps with a Copy button.

The first stick asks you to build the boot template from `NY1-BIOS-USB.img` (one click). Your Mac
password is asked when writing to a real stick.

## Every flash is a full wipe

Since December 18, 2026 every flash also rewrites NVRAM and the other BIOS areas, so saved BIOS settings are erased. Backup
comes first in the menu, and the menu asks twice before a wipe.

| Boards | What runs |
|---|---|
| ASRock, ASRock Rack | `AfuEfix64 <rom> /P /B /N /K` (the lighter `/P /B /N` entry is gone) |
| MSI | `/P /B /N /K /L` |
| MC13-LE3 | Can't be flashed from a stick: its script uses `/FAB`, which only Gigabyte's own AfuEfix64 knows, and the download doesn't include that tool. The menu offers the backup only. Use the BMC web UI (`RBU/image.RBU`), or put Gigabyte's tool in `SPI_UPD`. |
| Supermicro, Gigabyte | The vendor's own script, unchanged. They already program NVRAM and the non-critical blocks; most Supermicro ones also rewrite the Intel ME. Supermicro's `/R` keeps the server's identity data (SMBIOS). |
| H13SAE-MF | Not started by the stick: its script needs the BMC username and password, so the menu shows what to type. Auto-flash refuses it. |

StickFlash doesn't add the Intel ME (`/ME`) where the maker's script doesn't. ASRock's Instant Flash (F6) picks its own options.

## What the maker asks for

StickFlash reads the maker's own files in the BIOS folder and shows what they ask for in the app, the menu ("Read first"),
on the auto-flash and ISO screens, and in README.TXT.

| Board | What it adds |
|---|---|
| X9DRi-F | First: BMC firmware 2.0 or newer, and jumpers JPME1/JPME2 on pins 2-3. After: clear the CMOS and put the jumpers back. |
| X9SCM-F, X9SRi-F, X10SLD-F, X10SLL-F, X10SLM-F | After: clear the CMOS while the power cords are out. |
| X9SCM-F | The menu says which script is for which current BIOS (AMI_1: R1.1a or lower, AMI_2: R2.00 or higher). |
| H13SAE-MF | Run `saa_activate_RHI.nsh` first. After: 3 to 5 minutes of dark screen while the BMC flashes, then `saa_deactivate_RHI.nsh`. |
| MZ33-AR1 | `f.nsh` is for EPYC 9005 only. |

It also calls out a BMC file for another chip than the maker's readme lists (the one in the X11SSL-F 3.6 folder).

## Format

**Format…** on the plugged-in drive (or **Stick > Format Drive…**) erases it and sets it up with the main choices Rufus has:

| Choice | Options |
|---|---|
| Starts | nothing (just files), FreeDOS, a UEFI shell, or an ISO / disk image you pick |
| Partition table | MBR or GPT (FreeDOS: MBR only) |
| File system | FAT32 at any size, or exFAT for a stick that only holds files (the Windows app also has NTFS) |
| Name | up to 11 capitals, digits, spaces, - and _ |

- FreeDOS and the UEFI shell come from the boot template. FreeDOS needs legacy boot, the shell needs UEFI with Secure Boot off.
- An image with its own partition table is written as it is. A CD-only ISO, like Windows setup, is copied to a FAT32 stick and
  starts in UEFI mode only. An ISO with a file over 4 GB (many Windows ISOs) is refused: StickFlash doesn't split it. Use Rufus for those.
- What was written is read back and compared, except exFAT and NTFS, which macOS or Windows makes.

## iKVM ISO

Pick **iKVM ISO** on the switch, then **Save ISO…**. In the BMC's remote console, mount the file as a virtual CD and boot from it.

- The disc is read-only. It saves no BIOS backup and no RESULT.TXT, and it starts by itself because the stick's menu has to write files.
- Supermicro's scripts rename their tools while they run and write a start-up file to continue after a restart. The ISO has
  a copy without those steps; the flash commands are unchanged. If the server restarts before flashing, boot the ISO again and repeat.
- No ISO for X9SCM-F (two vendor scripts) or MC13-LE3 (see above). H13SAE-MF's ISO shows what to
  type, because its script needs the BMC login. BMC updates stay off the ISO: updating the BMC would cut it off.
- Legacy boards see the disc as a hard disk (El Torito hard-disk emulation). Its boot sector is `Scripts/isoboot.s`.
- Keep the iKVM window open until it says FINISHED.

## Boot test

Try a stick in an emulated server before you walk it to a real one: press **Test in Emulator** in the app, or run:

```bash
swift run stickflash-cli boottest --mode auto X11SSL-F   # or --mode menu / single, one or more boards
```

It writes the stick to a temporary disk image (never a real disk), boots it in QEMU as that board, and goes
through the screens, the backup and every flash entry. The emulator has no BIOS chip the AMI tool knows, so both
tools stop there, and an auto-flash stick must stop without flashing when the backup fails. It then starts the same stick
again with a pretend backup, so the flash step runs too. A pass means the stick boots in the emulator, the menu or
auto-flash script works, every note is shown, and both tools accept their options. It doesn't prove that a real
server boots the stick, or that the backup and flash work on real hardware. Needs QEMU (`brew install qemu`).

## BMC firmware

A board's BMC update goes on Menu and Single-board sticks, as its own "Flash BMC" menu entry, only
when one folder holds all of: the BMC image, the vendor's script that takes the image (`%1`), and
the tool that script calls, and the board's stick boots the mode that tool needs (UEFI for `.efi`,
DOS for `.exe` with 8.3 names). It runs the vendor's own script, exactly as the vendor documents
it. Auto-flash sticks never carry BMC. Anything less stays a BMC web UI update, and the board page
says why. Today: X11DPi-NT 1.74.26 is on the stick; X10SLD-F (no script for AdUpdate) and
X11SSL-F (image only) are web UI.

## Safety

- Only external, writable USB disks are listed. Internal disks, the boot disk, read-only media
  (locked SD/USB), disks over 512 GB and disks too small are refused, both in the list and again
  in the writer.
- A missing BIOS image blocks writing. BIOS files are not compared with vendor hashes (dropped December 18, 2026).
- Auto-flash never starts without a new backup of the server it's in.
- Auto-flash refuses boards it can't run safely without a human (for example X9SCM-F, which ships
  two vendor scripts).
- The stick you confirm is the one erased: the erase prompt names its volumes and how much is on them, and
  the disk is read again right before erasing. If it's no longer the same device (name, size, USB port),
  nothing is written.
- Every file is read back from the stick itself: the stick is unmounted and mounted again before the
  check, so it can't pass on what macOS still holds in memory. STICKFLASH.JSON is checked too.
- AFU is never run with `/X`, so it refuses a ROM made for another board. Vendor scripts that pass `/X`
  (MZ33-AR1's `f_GtoT.nsh`) are flagged on the board page, left off auto-flash sticks, and noted in the
  menu on other sticks. A board whose own flash script uses `/X` is blocked.
- Settings → Testing → "Show disk images as stick targets" lets you try the whole flow on a disk
  image you attached yourself. System disk images are never listed.

## Status

- M1 library, M2 stick writer, M3 auto-flash are done. The app was redesigned from the ground up on December 18, 2026.
- Tested on disk images: menu (2 boards, 13 files verified, in the app), menu with 4 boards,
  single board, auto-flash legacy (X11SSL-F) and UEFI (E3C242D4U2-2T). 62 unit tests pass.
- December 17, 2026: the remount-then-verify flow ran end to end on a disk image (auto-flash X11SSL-F,
  12 files verified).
- December 17, 2026, first real stick (SanDisk 3.2Gen1, 61.5 GB): with `dd` behind an admin password,
  macOS refused the raw write (`Operation not permitted`). StickFlash now opens the disk through macOS's
  `authopen` (the standard password dialog; the open disk is handed back to StickFlash), as Raspberry Pi
  Imager and Etcher do. That worked **without Full Disk Access**: auto-flash X11SSL-F, boot template written
  in 55 s (password included) with live progress, 12 files verified after a remount, ejected. After unplugging and
  plugging it back in: 6/6 firmware files match STICKFLASH.JSON, the boot files are there, and the macOS
  file system check passes. Not yet booted on a server.
- December 18, 2026, boot test: found and fixed six problems that were on every stick they apply to.
  Legacy (DOS) backups never worked: AFUDOS wants `<file> /O`, and `/O<file>` only opens its help screen, so
  legacy auto-flash always stopped before flashing. **The original NY1 stick has the same wrong command.**
  The menu's notes (reboot steps, `/X` warnings) were never shown except on ASRock boards: they are now under
  "Read first", the first entry. UEFI auto-flash sticks now say what they flash right above the prompt.
  The menu never recognized boards with spaces in their name (WRX90 WS EVO). H13SAE-MF never flashed: its script only
  printed its usage text, and auto-flash would have said "finished". MC13-LE3 had the same fault for a different reason (see above).
  With the fixes in: 52 runs (26 BIOS packages, menu and auto-flash), 49 pass and none fail. StickFlash refuses the
  other three on purpose: X11SSL-F 3.7 (both types, its file doesn't match the recorded hash) and X9SCM-F auto-flash.
  After the change to full wipes: 50 runs (25 packages, without the blocked X11SSL-F 3.7), 48 pass and none fail; auto-flash
  for H13SAE-MF and X9SCM-F is refused on purpose.
- December 18, 2026, ISO boot test, mounted as a USB CD drive and run up to the flash tool: 26 packages, 23 pass. MC13-LE3 showed the
  `/FAB` problem and is now refused; X11SSL-F 3.7 (hash) and X9SCM-F are refused on purpose. Not yet mounted in a real BMC.
- December 18, 2026, evening, with vendor hash checks gone, the makers' own steps added and the boot test now starting every
  flash: 26 packages in three modes. Menu 26 pass; auto-flash 23 pass, 3 refused on purpose (H13SAE-MF, X9SCM-F, MC13-LE3);
  ISO 24 pass, 2 refused on purpose (X9SCM-F, MC13-LE3). None fail. Also tried in the emulator: Supermicro's restart in the
  middle of a flash (X10DRL-i and X11DPL-i, from a menu stick, an auto-flash stick and an ISO) and a server with 12 other drives.
  Sticks and ISOs made before this need to be made again to get the fixes.
- **Not yet tried on real hardware:** booting a stick, saving a backup, flashing, generic AfuEfix64 on the Gigabyte boards. (Writing a real USB stick now works: see above.) Try one board of each kind on a bench server first.

```bash
swift run stickflash-cli format --device disk4 --boot freedos   # see the Format section; erases disk4
swift run stickflash-cli iso --out ~/Desktop X11SSL-F X570D4U   # one iKVM ISO per board
swift run stickflash-cli disks
swift run stickflash-cli plan --mode auto X11SSL-F       # dry run, writes nothing
swift run stickflash-cli write --device diskN X11SSL-F   # ERASES diskN
```
