<div align="center">

<img src="assets/icon-preview.png" width="120" alt="TabMerger">

# TabMerger

**Make Windows 11 File Explorer behave like a browser.**

Folders opened from outside no longer spawn new windows — they land as a new tab in the window you already have. Close everything, reopen Explorer, and the tab set comes back.

[![Platform](https://img.shields.io/badge/Windows-11-0078D4)](https://www.microsoft.com/windows)
[![Runtime](https://img.shields.io/badge/.NET%20Framework-4.x-512BD4)](https://dotnet.microsoft.com/)
[![License](https://img.shields.io/badge/license-MIT-2F6FEB)](LICENSE)
[![Release](https://img.shields.io/badge/release-v0.2.0-2F6FEB)](../../releases/latest)

[中文](README.md) · **English**

</div>

---

## Screenshots

Four folders, each opened from outside, all merged into one window:

<p align="center"><img src="docs/images/02-tabbar-en.png" width="720" alt="tab bar"></p>

Text, images and Markdown previewed in the preview pane — no Space key, no popups:

<p align="center"><img src="docs/images/01-tabs.png" width="720" alt="preview pane"></p>

## Why

Windows 11 finally gave Explorer tabs, but it only solved half the problem:

- "Show in folder" from a browser, `explorer.exe <path>` from a shell, or any app that opens a directory — **still spawns a brand new window**, so tabs are pointless;
- Accidentally close the window and **the whole tab set is gone**, and you have to dig your way back folder by folder.

TabMerger is a small always-on tray app (one exe, no installer, **no injection into explorer.exe**) that fixes both.

## Features

| Feature | Detail |
|---|---|
| **Merge external opens into tabs** | Listens for shell window creation, merges the new window's target path into an existing window as a new tab, then closes the redundant window |
| **Silent navigation** | Jumps with Shell COM `Navigate2` — no address bar typing animation |
| **Edge-style session restore** | Continuously records tab paths per window; close everything and reopen Explorer, the tabs are restored in one window |
| **Zero-touch fast path** | If there is only one window and no saved session, it does not interfere at all |
| **Fallbacks** | If COM navigation fails it falls back to keyboard + address bar input; if that fails too, it rolls back |
| **Explorer crash recovery** | Listens for the `TaskbarCreated` broadcast and re-registers the shell hook, so it keeps working after explorer.exe restarts |
| **Optional preview handler** | Images and Markdown render straight in the preview pane, and can override the broken WPS handler that hijacks it |

## Quick start

**No build needed:** grab `TabMerger-v0.2.0.zip` from [Releases](../../releases/latest), unzip and double-click `TabMerger.exe`.

**Build it yourself:** no .NET SDK required — the Windows-bundled `csc.exe` is enough.

```powershell
git clone https://github.com/aluzcn/explorer-tab-merger.git
cd explorer-tab-merger

# 1) main program -> bin\TabMerger.exe
powershell -NoProfile -ExecutionPolicy Bypass -File .\build\build.ps1

# 2) optional preview handler -> bin\TabMergerPreview.dll (must sit next to the exe)
powershell -NoProfile -ExecutionPolicy Bypass -File .\build\build-preview.ps1
```

Double-click `bin\TabMerger.exe`; a tray icon appears and it is live.

> The icon is drawn by `.\build\make-icon.ps1`, no external assets needed.

## Tray menu

| Item | What it does |
|---|---|
| Start with Windows | Creates a shortcut in the Startup folder; unchecking deletes it. Follows the exe's current location |
| Open log | Opens `merger.log` in Notepad |
| Forget session | Clears the saved snapshot so the next Explorer window is clean |
| Preview enhancement | Registers the preview handler in HKCU only; unchecking removes everything |
| Exit | Stops listening (this run), behavior returns to stock |

## Command line switches

```
TabMerger.exe /autostart-on            enable autostart
TabMerger.exe /autostart-off           disable autostart
TabMerger.exe /autostart-status        write current state to merger.log
TabMerger.exe /preview-on|off|status   preview wiring
TabMerger.exe /refresh-f5              posts F5 to every open window
```

## Preview pane enhancement

Everything is registered under `HKCU\Software\Classes` — no admin rights, and unchecking the menu item cleans it up.

- **Images**: register nothing by default and let the built-in handler do the work. `TabMergerPreview.dll` is only used when the broken WPS handler (`{d7ac9243-…}`, a 32-bit `pdfwspv.dll` that makes the pane show "this file may be harmful") still occupies the slot.
- **Markdown**: `.md` / `.markdown` / `.mdown` are wired to the system TXT preview handler, so the raw text renders in the pane.
- Once WPS's own "image preview" switch is turned off, WPS deletes its HKLM keys and the built-in handler works again — TabMerger then steps aside automatically (`WpsStoleIt()`).

```
CLSID\{8F3C2A17-64D5-4B9E-9C21-5E0A7B3D6F42}      fallback only, when WPS stole it
  AppID = {6d2b5079-2f0b-48dd-ab7f-97cec514d30b}   system prevhost.exe
  AutomaticallyPreviewUntrustedFiles = 1
  InprocServer32 -> mscoree.dll + Assembly/Class/CodeBase/RuntimeVersion
<hijacked extension or ProgID>\ShellEx\{8895b1c6-…} = the CLSID above
.md\ShellEx\{8895b1c6-…} = {1531d583-…}  (system TXT preview handler)
```

WPS writes to `HKLM\Software\Classes` (needs admin); HKCU wins in the merged view, so the override holds. On every start, if the toggle is still checked, TabMerger re-checks and re-applies (`PreviewFix.SyncIfEnabled()`).

## How it works

- **Hooking**: `RegisterShellHookWindow` + `RegisterWindowMessage("SHELLHOOK")`, handling only `HSHELL_WINDOWCREATED` (`wParam = 1`). No injection, no window subclassing.
- **Message host**: `NativeWindow` + `ApplicationContext`. An early version used a hidden `Form` as the host and the message loop quietly exited because the form was never shown — the app died silently.
- **Reading the new window's path**: `Shell.Application.Windows()` with `Count` / `Item(i)` to read `HWND` + `LocationURL`. `ShellWindows` refuses `QueryInterface` to `IEnumVARIANT`, so index access is required.
- **Detecting the new tab**: compare the tab count of the same `HWND` before and after `Ctrl+T`.
- **Typing the path**: `SendInput` with `KEYEVENTF_UNICODE`, character by character. The `INPUT` struct must be declared as a union (40 bytes on x64) or `SendInput` fails outright. **Do not use the clipboard** — when another app holds it, WinForms retries for seconds and the merge fails.
- **Detecting a user-initiated `Ctrl+N`**: `GetAsyncKeyState` on Ctrl and N. Do not test "is Explorer foreground" — that kills legitimate external opens.

## Pitfalls worth knowing

### 1. "This folder is empty"

The only correct fix is a **keyboard F5** (posting `WM_KEYDOWN VK_F5` to the window works, no foreground needed).

Never use Shell's `ShellItem.Refresh`: in testing it turned a perfectly good list into a blank one, and it does not recover on its own. Session restore posts F5 after each tab navigation for this reason.

### 2. WPS hijacks image preview

WPS does not just add a preview handler for the extension — it also changes the default ProgID of `.jpg` to `WPS.PIC.jpg` and writes a preview mapping at the **ProgID level**, which takes precedence over the extension level. Overriding only `.jpg` therefore does nothing. **Both levels must be covered.**

### 3. Session restore must not hijack targeted windows

Only "blank new windows" (Home / This PC) are restored. A window opened at a specific path (e.g. from a browser) must not be rewritten into the previous tab set.

Dead paths (deleted folders, offline NAS) are skipped, otherwise restore hangs on them.

## Known limitations

- **Focus stealing**: merging brings the target window to the foreground.
- **Brief flicker**: Windows creates the window first; it can only be hidden right after creation.
- **Special locations** (This PC, Network, Search, `shell:` namespaces) keep native behavior.
- **Elevated apps** opening a folder may not be caught.
- **Windows feature updates** can change tab-related COM/UI behavior; re-test after big updates.
- Multiple windows are currently flattened into tabs of one window (planned improvement).

## Log

`merger.log` lives next to the exe and is truncated past 2 MB. A healthy merge looks like this:

```
+ queued 0x1F0252
--- process 0x1F0252
hidden immediately
url = file:///C:/Users/<you>/Downloads
merge [C:\Users\<you>\Downloads] into 0x40874
activate = True
tabs before = 5
new tab found, navigate2 silently
silent navigate result = True
closed hidden duplicate window
```

`only window, fast pass` means there was a single window and TabMerger deliberately stayed out of the way — that is normal.

## Disclaimer

This project uses a shell window hook, posts keystrokes to windows, and optionally writes HKCU registry keys. The code is fully open and reviewable, but **use at your own risk**: behavior may differ across Windows builds and with third-party shell replacements. Try it in a non-critical environment first; the tray "Exit" item returns everything to native behavior immediately.

The only persistence is a Startup-folder shortcut, which you can delete from `shell:startup`.

## License

[MIT](LICENSE)
