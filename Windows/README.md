# StickFlash for Windows

The Windows version of StickFlash: same library, same three stick types, same stick layout and scripts,
same safety checks as the Mac app (see [../README.md](../README.md) and [../STICKFLASH-DESIGN.md](../STICKFLASH-DESIGN.md)).
C#/.NET 10 with a WPF window. `stickflash.json` files are read and written in the Mac app's format, so a
library shared between a Mac and a PC (OneDrive, a NAS) works on both.

## Build

On Windows 10 or 11 with the [.NET 10 SDK](https://dotnet.microsoft.com/download):

```powershell
powershell -ExecutionPolicy Bypass -File build.ps1 -Test
```

That runs the unit tests, then puts a self-contained `StickFlash.exe` and `stickflash-cli.exe` in `dist\`.
Copy `StickFlash.exe` anywhere and double-click it; the PC needs no .NET install.

For development:

```powershell
dotnet run --project src\StickFlash.App                 # the app
dotnet run --project src\StickFlash.Cli -- scan         # read-only report of the whole library
dotnet test tests\StickFlash.Core.Tests                 # also runs on a Mac: dotnet test
```

## Where things are

| | Mac | Windows |
|---|---|---|
| Firmware library | `~/Documents/Work/Firmware` | `Documents\Work\Firmware` |
| NY1 image | `~/Documents/Work/NY1/NY1-BIOS-USB-v2/NY1-BIOS-USB.img` | `Documents\Work\NY1\NY1-BIOS-USB-v2\NY1-BIOS-USB.img` |
| Boot template | `~/Library/Application Support/StickFlash/template.img` | `%LOCALAPPDATA%\StickFlash\template.img` |
| Settings | UserDefaults | `%APPDATA%\StickFlash\settings.json` |
| Admin prompt | Mac password (osascript) | UAC, only for the raw template write |

The template is the same file on both systems: you can copy the Mac's `template.img` into
`%LOCALAPPDATA%\StickFlash` instead of building it again.

## The window

One plain window in the style of Rufus, with standard Windows controls:

- **Drive Properties.** *Device* is the USB stick (internal disks are never listed). *Boot selection* is what
  START makes: a firmware stick (menu, single board or auto-flash), an iKVM ISO file, FreeDOS, a UEFI shell,
  a disk or ISO image (SELECT), or a non-bootable stick. For firmware sticks and ISOs, tick the boards in the
  list; a board with more than one BIOS has a version drop-down. *Partition scheme* and *Target system* follow
  from the choice.
- **Format Options.** Volume label and file system, for FreeDOS, the UEFI shell, images and non-bootable sticks.
  Firmware sticks always come from the boot template (MBR, FAT32).
- **Status.** READY when START can run, or what's missing. The link next to the buttons lists the plan's notes,
  or what stops the stick in red. Under the bar: choose the firmware folder, about the board (how it flashes and
  the steps at the server), edit its stickflash.json, and settings.
- START asks before erasing, as Rufus does. When it's done, a window shows the steps at the server, ready to copy.
  The first START sets up the boot template from the NY1 image.

## Keyboard

F5 or Ctrl+R rescan · Ctrl+O choose the firmware folder · Ctrl+F search boards · Ctrl+I about the board ·
Ctrl+E edit its stickflash.json · Ctrl+, settings. Double-click a board for its details.

## How the Windows parts work

| Step | Mac | Windows |
|---|---|---|
| List sticks | `diskutil list -plist external physical` | WMI `MSFT_Disk` (bus type USB/SD/MMC; boot and system disks refused) |
| Drive letters | `diskutil info` | `IOCTL_VOLUME_GET_VOLUME_DISK_EXTENTS` per volume |
| Unmount | `diskutil unmountDisk force` | lock + dismount every volume on the stick |
| Write template | `dd` to `/dev/rdiskN` | raw write to `\\.\PhysicalDriveN`, then the disk's partition table is re-read |
| Admin rights | one password prompt | StickFlash starts a copy of itself through UAC for that step only. It re-checks the disk (same size, still external, not the system disk) before writing |
| Build template | `hdiutil attach` the copy | edits the copy's FAT32 partition directly ([DiscUtils](https://github.com/LTRData/DiscUtils)) |
| Eject | `diskutil eject` | flush, lock, dismount, eject the volume |

Testing without a stick: create and attach a VHD in Disk Management (Action → Create VHD, then
initialize it), then turn on Settings → Testing → "Show disk images as stick targets".

## Status

- Written from the Mac app's code; the core logic and unit tests are ported one for one.
- Checked on a Mac (December 2026): the whole solution compiles with no errors or warnings, and the
  50 core tests pass (re-checked December 18, 2026, with all the Mac app's fixes to sticks, the makers' own steps, and no vendor hash checks). Compared with the Mac on 26 BIOS packages and all three stick types, 76 of
  78 plans are the same; the other two are X11DPi-NT, because BMC updates on the stick aren't ported yet. The template built from
  the NY1 image has the same 37 files, byte for byte, and passes `fsck`.
- **Not yet run on Windows**: the window, disk listing, UAC prompt and raw write are untested. Before using it on a real stick: run `build.ps1 -Test`, try the
  whole flow on an attached VHD, then on a stick, and boot that stick on a bench server, as for the Mac app.
- Format and the iKVM ISO were added December 18, 2026. Format has the Mac app's choices (see `../README.md`) plus NTFS. The start of a
  stick comes out byte for byte the same as the Mac app's (a test checks it). ISOs made by this code for 24 packages were booted in
  the Mac's emulator up to the flash tool; X9SCM-F and MC13-LE3 are refused on purpose. Saving an ISO needs no administrator rights.
  The windows, writing to a real stick, exFAT, NTFS and copying a CD-only ISO have not been tried on a Windows PC yet.
- December 19, 2026: the window became a single Rufus-style form (Format is part of it now). The old sidebar
  window, the Make Stick and Format windows, and a short-lived copy of the Mac workbench are gone. It compiles
  with no errors or warnings (on Linux, with the Windows targeting pack) and the core tests pass; the window
  itself has not been seen on a Windows PC yet.
- Not ported: the Mac app's emulator test, BMC updates on the stick, and the Mac-only `--export-iconset` build helper (the Windows icon is drawn at runtime).
