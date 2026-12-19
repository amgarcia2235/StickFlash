# Handoff, December 19, 2026

## Windows window rebuilt (December 19)
- The user found the Windows look poor, so its window now matches the Mac workbench: boards drawn from the
  same measured layouts (`Windows/src/StickFlash.Core/BoardLayout.cs`, generated from `BoardLayout.swift`),
  the stick dock with plug, mode switch, notes and Erase and Write / Save ISO, the details sheet, and the
  writing, ready, formatted and failed screens. The old sidebar window and Make Stick wizard are removed.
  The Format, Settings and catalog windows use the same dark colors.
- Done in a cloud session from the GitHub repo (amgarcia2235/StickFlash). It compiles on Linux with no errors or
  warnings; 77 Windows core tests pass (27 new: layouts and the steps parser). Wine crashed in that
  container, so **no one has seen the new window yet**. Test build: `StickFlash-Windows-workbench.zip`
  (self-contained, no .NET install needed), sent in chat.
- Next exact step: run it on the Windows PC and fix whatever looks or works wrong, from screenshots.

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
