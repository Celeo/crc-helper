# CRC Speaker Overlay

A small always-on-top window that shows which pilots have transmitted on your frequencies in the
last 30 seconds, newest at the top. It's a live, no-typing replacement for `.lasttx`.

```
┌──────────────────────────────┐
│ ● LIVE         LAST 22:39:52 │
├──────────────────────────────┤
│▌N72JW    135.450          TX │  ← transmitting now (green)
│ DAL1978  135.450          4s │
│ SWA3878  135.450         17s │  ← fades with age
└──────────────────────────────┘
```

![](./images/screenshot_1.png)
![](./images/screenshot_2.png)
![](./images/screenshot_3.png)

## How it works

CRC's voice library (`afv_native`) logs every transmission to
`%LOCALAPPDATA%\CRC\Logs\AFV.log`:

```
Fri Dec  4 22:39:46 2026: ATCRadioSimulation: StationRxBegin event: 135450000: N72JW
Fri Dec  4 22:39:47 2026: ATCRadioSimulation: StationRxEnd event: 135450000: N72JW
```

The overlay follows the end of that file (it never reads the multi-gigabyte history). CRC isn't
modified or injected into, and no launch flags are needed. See `../findings.md` for background.

## Usage

Run `CrcOverlay.exe`, before or after CRC.

- **Drag** anywhere to move it. The position is remembered.
- **Right-click** for options: show frequency, show controllers (callsigns with `_` are hidden by
  default), size, opacity, clear list, exit.
- It never takes keyboard focus from CRC and doesn't show in Alt+Tab or the taskbar. Exit it from
  the right-click menu.
- The header dot shows the source status: green `LIVE`, amber `NO AFV.LOG` (waiting for the
  file), or blue `REPLAY`.
- Settings are stored in `%LOCALAPPDATA%\CrcOverlay\settings.json`. You can also set
  `RetentionSeconds` and `LogPath` there.

Command line:

```
CrcOverlay.exe --log <path>                 follow a different file
CrcOverlay.exe --replay <path> [--speed N]  replay a saved log excerpt (testing, no CRC needed)
```

For example, `CrcOverlay.exe --replay tests\CrcOverlay.Core.Tests\Fixtures\afv-sample.log`
replays a real blocked transmission with 4 pilots at once.

## Building

Needs the .NET 10 SDK. It builds on Linux too; the WPF app only runs on Windows.

```sh
dotnet test                                          # core logic tests (any OS)
dotnet publish src/CrcOverlay -c Release -o publish  # → publish/CrcOverlay.exe (self-contained, single file)
```

## Layout

- `src/CrcOverlay.Core`: cross-platform logic: `AfvLogParser` (line parsing), `SpeakerTracker`
  (recent-speaker list, 30 s retention, controller filter, safety cap for missed `End` events),
  `LogTailer` (`tail -f` that handles a missing, truncated or replaced file), `LogReplayer`.
- `src/CrcOverlay`: the WPF window.
- `tests/CrcOverlay.Core.Tests`: xUnit tests, including a fixture taken from a real `AFV.log`.
