# StickFlash round table: as good as Rufus, without losing the point

December 17, 2026. Reviewed: the Mac app and core (Swift), the Windows port (C#), and a live test with
the attached stick: SanDisk 3.2Gen1, 61.5 GB, holding a Debian 13.5 DVD that Rufus wrote (ISO mode:
`[boot]` folder, `syslinux.cfg`, `ldlinux.sys`). Nothing was written to the stick.

**The main idea stays:** StickFlash isn't a general image writer. It turns a checked firmware library into
a stick that a tech can use at 3 a.m., with the right tool, flags, backup and steps for that board.
Rufus can't do any of that. Where Rufus wins is the plumbing: fast, visible, sturdy writes, disk
handling, and tools around the stick. So the plan is to copy the plumbing and keep the product.

## What was tested

| Test | Result |
|---|---|
| `swift build`, `swift test` | Clean build, 22/22 tests pass |
| `stickflash-cli disks` | Lists only `disk12` (SanDisk, USB). Internal disk, simulator runtimes and Xcode images skipped ✔ |
| `stickflash-cli scan` | 26 boards. Every board is still `[draft]` with no vendor hash |
| `stickflash-cli plan --mode auto X11SSL-F` | 6 files, 17 MB, correct AUTOEXEC.BAT and MENU.TXT; 3 warnings |
| Read-only check of the Debian stick against its own `md5sum.txt` | 6,897 files, 0 bad, 3.99 GB in 39 s (~100 MB/s) |
| Boot template (`template.img`) | 2 GiB, MBR, one FAT32 partition of 2.15 GB; 850 of 2,048 MiB hold data |
| Real write to the stick | First try (root `dd`): blocked by macOS. Second try (`authopen`): passed, 12 files verified, no Full Disk Access needed |

## The panel

### 1. Storage engineer: the write path

- **Verify can pass when the stick is bad (fix first).** `StickWriter` writes the files, runs `sync`,
  then reads them back through the same mount. macOS answers those reads from its cache, so the check
  shows that the Mac has the bytes, not that the stick does. Unmount and remount before verifying
  (or read with `F_NOCACHE`). That makes the "every file verified" promise true, and it's something Rufus
  doesn't do at all.
- **The 2 GiB raw write is slow and shows no progress.** Every stick gets all 2 GiB written with `dd`,
  shown as a spinner (`fraction: nil`). Only about 850 MiB of the template holds data, and most of that
  is likely leftovers from the files deleted from the NY1 image. That's tens of seconds on USB 3, and
  several minutes with no feedback on a USB 2 stick. Options, best first:
  1. Write the image with your own loop through `/usr/libexec/authopen` (macOS hands back an
     authorized file descriptor, as Raspberry Pi Imager and Etcher do). You get real progress, a
     cancel button and no AppleScript `do shell script`.
  2. Rebuild the template with zeroed free space and skip zero blocks when writing.
  3. Later: build the FAT32 file system from scratch (boot sector, FAT, files), so nothing is written
     that isn't needed.
- **59 GB of the stick is left unused.** The partition is always 2.15 GB. Rufus uses the whole stick.
  Grow the partition after writing (or build it at full size), up to the 32 GB FAT32 limit that
  firmware tools are happiest with. Then BACKUP has room for many ROMs and the stick doesn't look
  "broken" when someone plugs it into a PC.

### 2. Safety reviewer: the wrong-disk and wrong-board risks

- **Check the disk again just before erasing.** `Disks.info` runs before every source file is hashed,
  and `checkWritable` checks that old copy. If the stick is swapped while files are hashed, `diskN` can
  point to another device. Read the disk again right before `dd` and require the same media name, size
  and bus. The Windows port already does this; the Mac doesn't.
- **The confirm dialog should name what is about to be lost.** Today it says
  `Erase "SanDisk 3.2Gen1" (61.5 GB)?`. Add the volume names and how much is used:
  `…holds "DEBIAN 13_5", 4.3 GB used`. Rufus shows the label, and it's what stops you erasing the wrong
  stick.
- **A board-check bypass gets onto the stick.** The README says AFU never runs with `/X`. That holds for
  StickFlash's own menu entries, but the whole vendor package is copied. On the Gigabyte MZ33-AR1,
  `f_GtoT.nsh` and `SPI_UPD/flash_GtoT.nsh` run `AfuEfix64 … /x`. The scanner should look for `/X` in
  every script, warn about it on the board page, and keep those scripts off auto-flash sticks (or
  rename them `*.NO`).
- **Generic AFU with Gigabyte-only flags.** MZ33-AR1's `f.nsh` calls `SPI_UPD\AfuEfix64.efi` with
  `/RLC:EJ /SSB:{NONBOOT16M}`. The folder has no AFU, so the plan copies in the template's generic AMI
  build. Whether that build accepts those flags isn't known. Get Gigabyte's own AFU out of
  `MZ33-AR1_R26_F19.zip` when scanning, and refuse to substitute when the script uses vendor-only flags.
- **No vendor hashes at all.** All 26 boards are drafts with "No hash". The hash gate is the best safety
  feature in the app, but until hashes are filled in it only ever shows a warning. Add a "Paste vendor
  SHA256" field on the board page and a filter for boards with no hash.

### 3. DC tech: using the stick at the server

- **Close the loop when the stick comes back (Rufus can't).** The stick records `RESULT.TXT`,
  `DONE.TXT` and `BACKUP\*.ROM`. Add **Check Stick**: plug a StickFlash stick in, and the app re-verifies
  it against `STICKFLASH.JSON`, shows the result log, and files each backup ROM in the board's library
  folder with its date. Then you have a backup of every BIOS you replaced, and the stick can be reused.
- **Re-arm without a Mac.** Today a second auto-flash run means deleting `DONE.TXT` by hand. Add a menu
  entry that does it, and put the instructions on the Review card.
- **Instructions card (M4) and QR.** That's still the biggest gap between the design and the app.

### 4. Rufus power user: features worth copying

| Rufus feature | Do it? | How it fits StickFlash |
|---|---|---|
| Real progress, speed and time left | **Yes** | authopen write loop (above) |
| Bad-block check | **Yes, as a quick check** | "Test stick": write and read a pattern at 64 spread-out offsets. Catches fake-capacity and dying sticks in seconds, which matters for a drawer of cheap DC sticks |
| Volume label, current contents in the picker | **Yes** | see the safety section |
| Hash any file (MD5/SHA1/SHA256/SHA512) | **Yes** | Drop a file onto the app and compare with the vendor's value. Feeds the hash gate |
| Log window and saved log | **Yes** | Write events are already structured. Save them to `~/Library/Logs/StickFlash` and to `\STICKFLASH.LOG` on the stick |
| Write an ISO or raw image | **Maybe, kept small** | An "Other image" target, so the same tool writes a Debian or SystemRescue stick, with verify that Rufus lacks. Use the same checked write path, and keep the firmware flow first |
| Save a stick as an image | **Yes, promote it** | "Write to .img" instead of a USB disk. That's the ColdAisle idea: mount it over BMC virtual media, no stick at all |
| Secure Boot | **Document it** | The UEFI shell isn't signed, so Secure Boot must be off. The card says so already; add a check in `STARTUP.NSH` that prints a clear message |
| Persistent partitions, Windows To Go, Windows 11 bypass | No | Outside the main idea |

### 5. Release engineer: Mac and Windows

- On a Mac there is no Rufus. The fair rivals are Etcher and Raspberry Pi Imager, which do verify. With
  a real verify, progress and Check Stick, StickFlash beats them at firmware sticks.
- The Windows build has never run on Windows. Rufus's home turf is Windows, so the same bench test is
  needed there: VHD first, then a stick, then boot a bench server.
- Nothing has booted on real hardware yet (README "Not yet tried"). That outranks every new feature.

## Done (December 17, 2026)

Items 1–3 below are fixed on both the Mac and Windows: verify after remount (Windows: dismount),
the disk read again before erasing with its volumes in the erase prompt, and the `/X` check. 30 Mac and 27
Windows tests pass, and the whole Windows solution builds. A full write to a disk image passed (12 files
verified). Still open from item 3: taking Gigabyte's own AFU out of the vendor zip.

**Real stick, first try:** macOS blocked the raw write even after the password (`Operation not permitted`),
because the app that asks needs Full Disk Access. Item 5's `authopen` writer is now in and fixed it:
the real write passed with Full Disk Access not active, with live progress (template in 55 s, password
included). Still open from item 5: a cancel button and skipping unused parts of the template.

**December 18, 2026, item 4, first half:** `stickflash-cli boottest` boots sticks in an emulated server. It found
that legacy backups never worked (wrong AFUDOS argument order, also on the NY1 stick), that the menu hid its notes,
that UEFI auto-flash scrolled its title away, and that the menu never recognized boards with spaces in their name. All fixed on Mac and Windows. Still to do: the same on real servers.

## Plan, in order

| # | Change | Size | Why first |
|---|---|---|---|
| 1 | Remount (or `F_NOCACHE`) before verify | S | Makes the main promise true |
| 2 | Check the disk again right before erasing; volume names in the confirm dialog | S | Wrong-disk safety |
| 3 | `/X` scan, keep `/X` scripts off auto sticks; get vendor AFU from the zip | S–M | Wrong-board safety |
| 4 | Bench boot test: one legacy, one UEFI, one Gigabyte board | — | Nothing has booted yet |
| 5 | authopen write loop with progress and cancel; zero-skip template | M | Speed and feedback (the Rufus feel) |
| 6 | Check Stick: re-verify, read RESULT.TXT, file BACKUP ROMs | M | Beats Rufus outright |
| 7 | Quick stick test (fake capacity / bad blocks); write log | S–M | Rufus parity |
| 8 | Full-size partition (≤ 32 GB) | S | Rufus parity |
| 9 | Write to .img for BMC virtual media | M | Beats Rufus; ColdAisle |
| 10 | Vendor hash entry, Instructions card + QR (M4) | M | Finishes the design |
| 11 | Other image (ISO) writer with verify | M | Optional, only if it stays secondary |

## Live stick test still to run

Writing a real stick erases the Debian 13.5 stick and asks for your Mac password. The suggested run:
`stickflash-cli write --device disk12 X11SSL-F` (auto-flash, 17 MB). Then check the remount verify,
time the 2 GiB write, and boot it on a bench X11SSL-F. Rewriting the Debian stick afterwards is a
plain image write (the Debian ISO, or StickFlash's ISO writer if #11 is built).
