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

The same workbench as the Mac app: every board is drawn from its real layout on an anti-static mat,
and the USB stick sits at the bottom. Type part of a board's name, then press Enter (or click the board, or
drag it onto the stick) to put it on the stick. The stick's switch picks Menu, Single board, Auto-flash or
iKVM ISO; its plug shows the drive that's plugged in, with Format… for erasing it. The "i" (or "!") in a
board's corner opens its details.

## Keyboard

Ctrl+F find a board · Enter put the first match on the stick · Esc clear the search or close details ·
Ctrl+D put the open board on the stick or take it off · Ctrl+Enter erase and write (or save the ISO) ·
Ctrl+O choose library · Ctrl+R rescan · Ctrl+E edit the open board's details · Ctrl+, settings.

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
- December 19, 2026: the window was rebuilt to match the Mac app's workbench (board drawings from the same
  measured layouts, the stick dock, the details sheet and the finished screens). The old sidebar window and the
  separate Make Stick window are gone. It compiles with no errors or warnings (on Linux, with the Windows
  targeting pack) and the core tests pass; the window itself has not been seen on a Windows PC yet.
- Not ported: the Mac app's emulator test, BMC updates on the stick, and the Mac-only `--export-iconset` build helper (the Windows icon is drawn at runtime).
