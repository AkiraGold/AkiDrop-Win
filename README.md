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

Needs an Intel AX210 and a wired connection. Build the driver on Windows with
`engine\driver\regproxy\build.ps1` (MSVC and the WDK, or its NuGet package through
`NEKODROP_WDK_ROOT`), then put together a folder:

```
install.ps1, uninstall.ps1          from setup\
AkiDropWin.exe and the rest         dotnet publish -c Release of app\
engine\nekodrop-airdrop.exe, engine\nekodrop-service.exe
engine\driver\                     akidrop_regproxy.inf, .dll, .cat (from build\package)
engine\radio\nekodrop-radio.exe    + firmware\iwlwifi-ty-a0-gf-a0-68.ucode and .pnvm
engine\awdl\awdld.exe, wintun.dll
```

and run `install.ps1` as administrator. It signs the driver with a certificate made on
that PC and deletes the private key. No test signing, Secure Boot and Memory Integrity stay
on. Settings > Apps > AkiDrop > Uninstall removes everything and gives the card back to Intel's driver.

## Tests

- Engine: `cargo test -p nekodrop-airdrop -p nekodrop-transfer` (any system).
- Service: `cargo test -p nekodrop-service` (Windows, signed in locally: its pipe refuses network logins).
- App: a Debug build with the variables at the top of `app/LoopbackTest.cs`.
