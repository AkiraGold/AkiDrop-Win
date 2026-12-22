# AkiDrop Win

AirDrop for Windows 11, in the tray.

| | |
|---|---|
| Radio on the AX210 | works: takes the card, syncs with Apple devices nearby |
| Mac mini (Bridge) → PC | found and accepted; the upload stalls (the mini hops channels) |
| iPhone / Mac ↔ PC | not tried yet |
| Windows notifications (ask, progress, received) | work; clicks open keyed `akidrop:` links (Accept click not yet retried by hand) |
| Incoming sound (Settings; files in `%LOCALAPPDATA%\AkiDrop\Sounds`), once per transfer, never for sending | built, heard by the user |
| Share window entry | registered, not tried by hand yet |

![The popup: an incoming file, transfers, settings](docs/screenshots/popup.png)

- `app/`: the tray app (WinUI 3, C#).
- `engine/`: the AirDrop engine, radio service and driver, from
  [nekodrop](https://github.com/zheznanohana/nekodrop) 3.6.0, cut down. Its licences are in that folder.
  The first commit is the untouched import, so `git diff e1375f3 -- engine` shows every change.

## What differs from nekodrop

- Only the Intel AX210 is taken. It is refused when it carries the PC's only connection.
- The service never joins Wi-Fi networks, reads no Wi-Fi passwords, loads no add-on radios
  and downloads nothing. It takes eight commands and nothing else.
- The card belongs to Windows unless the app is running and switched on, and goes back if the app crashes.
- The app gives the card back while a Riot game is open (Vanguard may refuse the driver).

## Install

Needs an Intel AX210 and a wired connection. On Windows, with the .NET SDK, the Windows SDK
and the WDK (or its NuGet package through `NEKODROP_WDK_ROOT`):

1. Put the parts that are built or downloaded elsewhere (engine programs, radio, awdld,
   wintun, firmware) in `dist\parts`. The list is at the top of `setup\build.ps1`.
2. `setup\build.ps1` builds the driver, the package and the app into `dist\AkiDrop`.
3. Run `dist\AkiDrop\install.ps1` as administrator.

It signs the driver with a certificate made on that PC and deletes the private key. No test
signing, Secure Boot and Memory Integrity stay on. Settings > Apps > AkiDrop > Uninstall
removes everything and gives the card back to Intel's driver.

## Tests

- Engine: `cargo test -p nekodrop-airdrop -p nekodrop-transfer` (any system).
- Service: `cargo test -p nekodrop-service` (Windows, signed in locally: its pipe refuses network logins).
- App: a Debug build with the variables at the top of `app/LoopbackTest.cs`.
