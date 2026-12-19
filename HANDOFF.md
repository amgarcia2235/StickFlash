# Handoff, December 19, 2026

## Windows window: Rufus style (December 19)
- The user disliked the old Windows look, then the workbench copy ("looks ass"), and asked for Rufus style.
  The Windows app is now one Rufus-like form (`Windows/src/StickFlash.App/MainWindow.cs`): Device, Boot selection
  (firmware menu / single / auto-flash, iKVM ISO, FreeDOS, UEFI shell, image, non bootable), a board checklist with
  versions, partition scheme, target system, label, file system, status bar, START/CLOSE. Board details and the
  finished steps open in `Dialogs.cs`. The Format window is folded in. Light standard Windows controls.
- Built on Linux with no errors or warnings; 77 Windows core tests pass. Wine crashes in the cloud container,
  so **no one has seen the window yet**. Test build: `StickFlash-Windows-rufus.zip` (self-contained), sent in chat.
- Next exact step: the user runs it on the Windows PC; fix from screenshots.

# Earlier handoff, December 18, 2026

The Mac work is finished; nothing is scheduled. Only the Windows PC results and a real server boot are open.
Not a git repo. All files are in a finished state; nothing is half-written.

## Done
- Format (blank / FreeDOS / UEFI shell / ISO or disk image; MBR or GPT; FAT32 or exFAT, NTFS on Windows only; name) in both apps and CLIs.
- iKVM ISO in the Windows app. READMEs updated. `Windows/dist` and `Windows/StickFlash-Windows-x64.zip` rebuilt.
- Small Windows test build sent to the user in chat. They test it on their Windows PC; no results yet.
- Tests: 62 Mac and 50 Windows pass. Every format choice was tried on disk images with the Mac CLI.
- `Scripts/make-app.sh` signs with the Apple Development certificate, so macOS should stop asking about Documents after each rebuild.
  The user answered the pop-up for this signature, and the boards loaded.

## Checked after the rebuild
- `Scripts/make-app.sh` ran after quitting the idle app. No source had changed. The signature is valid, with the same Apple Development certificate.
- The app was reopened and left running. macOS's privacy log shows Documents access allowed from the saved answer, with no prompt.
- 62 Mac tests pass. No project code was changed.
- The Format panel was rendered to images from a scratch copy, in light and dark: nothing cut off or overlapping.
  The app always uses dark mode (`ContentView.swift`), and the panel is easy to read there.

- Live app: the boards are listed, and the Format panel opens from Stick > Format Drive…. FreeDOS, UEFI shell and GPT were picked in it and behaved correctly.
- Test stick (61865984000 bytes) formatted from the panel as UEFI shell, GPT, FAT32. The app reported that its read-back matched.
  `diskutil verifyVolume` and `verifyDisk` pass, and EFI/BOOT/BOOTX64.EFI is there as an x86-64 EFI program.
  The stick is now "UEFI SHELL"; its FreeDOS files are gone.

## Left
1. Windows test build: waiting for the user's results from their Windows PC.
2. Not tested: starting a server from the UEFI shell stick, and using the other Format choices from the panel on a real stick (the Mac CLI did them on disk images).

Next exact step: none on the Mac. Fix whatever the Windows test turns up.
