<p align="center">
  <picture>
    <source media="(prefers-color-scheme: dark)" srcset="assets/logo-dark.svg">
    <img src="assets/logo.svg" alt="StorageBuddy" width="420">
  </picture>
</p>

A small, portable disk space analyzer, uninstaller and cleanup tool for Windows 10 and 11.

It's a single .exe of about 220 KB. There's nothing to install: it runs on the .NET Framework 4.8 that already comes with Windows, so you can put it on a USB stick and run it on any PC.

## Download

Grab `StorageBuddy-<version>-win-portable.exe` from the [Releases](../../releases) page and run it. The same file works on 64-bit (Intel and AMD), 32-bit and ARM versions of Windows.

## Build it yourself

Run `build.cmd`. It uses the C# compiler that ships with Windows, so you don't need Visual Studio, an SDK or any downloads. The result goes to `dist\StorageBuddy-<version>-win-portable.exe`.

## What it does

**Overview**
All your drives with used and free space. Analyze one drive or all of them at once.

**Analyzer**
Scans a drive, all drives or any folder (a full C: drive takes a few seconds).
- Folder tree and a contents list sorted by size, with a bar for each entry's share of the folder.
- Treemap, the 1,000 largest files, and a breakdown by file type.
- Every entry has its normal Windows icon, so you can tell folders, programs, PDFs, images and so on apart at a glance.
- Files sitting directly in a folder are grouped into one row. Double-click it, or tick "List individual files", to see each file.
- Double-click a file to open it. Right-click gives you Open, Open with, Show in Explorer and Copy path.
- **Quick look:** select a file or folder and press Space to preview it, like Quick Look on macOS. Arrow keys move through the list while the preview follows; Space or Esc closes it. PDFs, Office files and anything else Explorer's preview pane can show open with the same Windows previewers, images and text/code files in a built-in viewer, folders show what's largest inside, and other files show their thumbnail.
- Del moves the selection to the Recycle Bin, Shift+Del deletes it permanently. Both ask first. Windows folders, drive roots and your main user folders can't be deleted.
- On a drive root it also shows how much space the scan couldn't see (system files, restricted folders, restore points).

**Installed apps**
Desktop and Microsoft Store programs, sorted by the actual size of their install folder (the installer's own estimate is shown too). From here you can uninstall, force-remove, delete broken entries, open a program's registry key or search for it online.

**Space hogs**
Checks the usual suspects: hiberfil.sys, the page file, Windows.old, WinSxS, the Installer cache, the driver store, restore points, the Recycle Bin, Downloads, WSL and Docker disks, developer caches and Steam/Epic/Xbox games. Each one comes with a short tip on how to shrink it. This tab never changes anything.

**Cleanup**
Finds and, when you ask, clears temp folders, Windows Update and Delivery Optimization caches, error reports, crash dumps, browser caches (Chrome, Edge, Brave, Vivaldi, Opera, Firefox), app caches (Discord, Slack, Teams, VS Code, Spotify, Steam), shader caches, the thumbnail cache, the Recycle Bin and developer caches (npm, yarn, pnpm, pip, NuGet, Go, Cargo).

## Uninstalling

**Uninstall** (button, right-click or Del) runs the program's own uninstaller. MSI installs go through `msiexec /x` and Store apps through `Remove-AppxPackage`. StorageBuddy waits for the uninstaller to really finish, including launchers and helper processes it hands off to. Then it looks for leftovers:
- folders in Program Files, ProgramData and AppData
- Start menu and desktop shortcuts
- registry keys, startup entries, App Paths, services and MSI registration

You get a list with checkboxes. Nothing is removed until you click "Remove selected" and confirm.

**Force removal** (Shift+Del) is for programs whose uninstaller is missing or broken. You can still run the uninstaller first if you want, and you review everything the same way.

How it stays safe:
- Registry items are exported to a `.reg` file before they're deleted. If the backup fails, the item is skipped. Double-click a backup to restore it.
- Files and folders go to the Recycle Bin by default.
- Drive roots, Windows, Program Files, your user folders and the AppData roots can never be selected.
- A folder that also holds another installed program (like the Steam folder with your games) starts unticked and is flagged.
- A leftover that matches the name of another installed program (for example the same game installed through two launchers) starts unticked with a warning.
- Programs running from a folder that's about to be removed are only closed if you agree.
- When running as administrator, files that are in use get removed at the next restart.

## Dark mode

The button in the top right switches between dark and light. On first start it follows your Windows app theme.

## Good to know

- **Administrator rights** aren't required, but without them some system folders can't be read and the Windows system caches can't be cleaned. There's a "Restart as administrator" button for that.
- **Sizes** are file sizes. OneDrive files that are online-only count as 0. WinSxS looks bigger than it really is because of hard links.
- **Cleanup** only empties known cache and temp folders and never deletes the folders themselves. Cookies, logins, history, passwords and settings are left alone. Junctions and symlinks are never followed, files in use are skipped, and temp files changed in the last 24 hours are kept by default. Thumbnails, shader caches, the Recycle Bin and developer caches are off by default.
- **What it writes to your PC:** only your light/dark choice (`HKCU\Software\StorageBuddy`) and the registry backups made before uninstall cleanups (`%LOCALAPPDATA%\StorageBuddy\Registry backups`).

See [CHANGELOG.md](CHANGELOG.md) for the version history.
