# AkiDrop Win

AirDrop for Windows 11, in the tray. Status: the app and the engine work together
over loopback. The radio has not been run on a real card yet, and there is no setup.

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

## Tests

- Engine: `cargo test -p nekodrop-airdrop -p nekodrop-transfer` (any system).
- Service: `cargo test -p nekodrop-service` (Windows, signed in locally: its pipe refuses network logins).
- App: a Debug build with the variables at the top of `app/LoopbackTest.cs`.
