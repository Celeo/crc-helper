# CRC Helper: Findings

## Goal

During busy VATSIM events, when controlling **ERAM** (the en-route/Center display) in CRC
(Consolidated Radar Client), it's hard to tell which aircraft belongs to the pilot who is
talking. Dozens of tracks with multi-line yellow data blocks blur together. The workarounds
today are slow:

- the `.lasttx` chat command in CRC, which lists stations that transmitted on my frequency
  in the last 60 seconds, newest first
- searching vatsim-radar.com
- listen.vatsim.net, which shows who is speaking but would need a browser extension or OCR

**Goal:** when a pilot transmits, either
1. **augment CRC** so it highlights that pilot's aircraft on the scope, or
2. **run a separate companion program** that shows the speaker's callsign (ideally with an
   arrow pointing to the aircraft on screen).

CRC runs on Windows (main platform) and macOS (Intel and Apple silicon). There is also an
unofficial Arch Linux AUR package that runs it under Wine. I reboot into Windows 11 to
control.

## Files in this directory

| File | What it is |
|---|---|
| `CRC-Setup-2.18.3.exe` | Windows installer (Nullsoft/NSIS). Extract it with `7z x`. The app is in `Application/`. |
| `crc-osx-arm64-stable-Setup.pkg`, `crc-osx-x64-stable-Setup.pkg` | macOS installers (xar archives). Not inspected yet. |
| `aur-package/` | AUR PKGBUILD (`vatsim-crc`). It downloads the Windows installer, extracts it with 7z, and runs it under Wine/wine-mono. The latest version info is at `https://crc.virtualnas.net/LatestVersion.json`. |
| `decompiled/` | ILSpy output for `CRC.dll` (about 1,080 `.cs` files). |

## What CRC is built with

- **C# on .NET 8, using WPF** (Windows' desktop UI framework). The installer bundles the .NET
  runtime (`coreclr.dll`, `hostfxr.dll`, `CRC.runtimeconfig.json`,
  `mscordaccore_amd64_amd64_8.0.x.dll`).
- **`CRC.exe` is only a native launcher** (the .NET "apphost"). ILSpy reports
  *"PE file does not contain any managed metadata"* for it. **The real code is in `CRC.dll`.**
- **`CRC.pdb` (debug symbols) ships with the app**, and the code is **not obfuscated**. The
  decompiled output keeps the original class, method and property names.
- `CRC_ProcessedByFody.cs` shows Fody is used (probably PropertyChanged weaving).
- Notable dependencies:
  - `afv_native.dll`: Audio for VATSIM. A native C++ library, open source from VATSIM, that
    handles radio voice and reports transmit events.
  - `Microsoft.AspNetCore.SignalR.*` and `MessagePack.dll`: the connection to the vNAS
    servers, where flight and track data comes from.
  - `Microsoft.Web.WebView2.*`, `AdonisUI`, `DiscordRPC`, `Newtonsoft.Json`, `Serilog`
    (for logging).
- The code's top-level namespaces are `Vatsim.Nas.Crc.*`, `Vatsim.Nas.Common`,
  `Vatsim.Nas.Render.Engine` and `Vatsim.Nas.Data.Facilities`.

### Decompiling

```sh
7z x CRC-Setup-2.18.3.exe -o<dir>   # the app is in <dir>/Application/
ilspycmd -p -o decompiled <dir>/Application/CRC.dll
```

## Who is transmitting (solved)

`decompiled/Vatsim.Nas.Crc.Voice/`:

- `AfvNative.cs`: P/Invoke bindings to `afv_native` (`ATCClient_*` exports). Transmit events
  arrive through `EventCallback(ClientEventType type, nint data1, nint data2)`.
- `ClientEventType.cs` includes `FrequencyRxBegin/End` and `StationRxBegin/End`.
- `VoiceManager.cs` (around lines 470-560) handles the events:
  - `StationRxBegin`: `data1` is the frequency (int, in Hz, e.g. `132450000`) and `data2` is
    the callsign (ANSI string). It calls `HandleStationTransmitStarted` and then
    `Log.Debug("StationRxBegin: {Frequency} {Callsign}", ...)`.
  - `StationRxEnd`: the same pattern, with `HandleStationTransmitEnded`.
  - The history is kept in
    `public Dictionary<int, List<StationTransmitRecord>> StationTransmitHistory`, with one
    list per frequency. Each `StationTransmitRecord` has `Callsign`, `StartTime`, `EndTime`
    and `IsTransmitting`. Finished entries are trimmed. **This is what `.lasttx` reads.**
- `Vatsim.Nas.Crc.Events/LastTxRequested.cs` is the event the `.lasttx` output uses.
  `DotCommandProcessor.cs` handles the command.
- CRC has an internal `EventBus` with `Publish`/`Subscribe`. It's another possible hook
  point if we ever run code inside CRC.

### Getting transmit events without modifying CRC: `AFV.log` (VERIFIED, always on)

**`afv_native` writes its own log, always on, with no flag needed.** CRC passes the path in
through `AfvNative.Create(..., logFilePath)`. It's checked against a real session on
2026-12-04.

- Path: `%LOCALAPPDATA%\CRC\Logs\AFV.log`
  (for example `C:\Users\matt\AppData\Local\CRC\Logs\AFV.log`)
- **Never rotated:** about 3.2 GB of logs going back to Nov 2025 (CRC 2.8.3). A watcher must
  seek to the end and follow the file (`tail -f` style), never read it all.
- Line format: `<ctime-style local timestamp, 1 s resolution>: <component>: <message>`
  ```
  Fri Dec  4 22:39:46 2026: ATCRadioSimulation: StationRxBegin event: 135450000: N72JW
  Fri Dec  4 22:39:47 2026: ATCRadioSimulation: StationRxEnd event: 135450000: N72JW
  Fri Dec  4 22:39:47 2026: ATCRadioSimulation: StationRxBegin event: 135450000: SEA_16_CTR
  Fri Oct 30 20:02:37 2026: ATCRadioSimulation: FrequencyRxBegin event: 128325000
  ```
  - Regex: `StationRx(Begin|End) event: (\d+): (\S+)$`. The frequency is in Hz.
  - Notes on the timestamps: the day of the month is padded with a space (`Dec  4`), there's no
    time zone, and the resolution is one second. Use the time the line arrives instead.
  - **Several stations can be in `Begin` at once** (blocked or overlapping transmissions; seen
    with 4 on 128.325 during an event). The UI should show all of them, not only the last one.
  - Controller callsigns appear too (for example `SEA_16_CTR`, including my own position's
    transmissions as other ATC hear them). Filter or style `_CTR`/`_APP`/`_TWR`/etc.
    differently.
  - A session starts with `FLAT: IMPL CRC <version> ...` and ends with
    `EventTransferManager: Shutdown completed`. These are useful for resetting state.
  - Most other lines are `MiniAudioAudioDevice:` noise.
- On Linux, with the Windows partition mounted read-only:
  `/mnt/Users/matt/AppData/Local/CRC/Logs/AFV.log`. It's useful as test data: a year of real
  events to replay.

### Alternative: CRC's own debug log (not needed)

The Serilog log in the same folder is `Log<yyyyMMdd>.txt` (for example `Log20261204.txt`). It
gets `StationRxBegin` lines only when CRC is launched with `--debug` (double dash; `-debug`
didn't work). `AFV.log` makes this unnecessary. Original notes:

`Vatsim.Nas.Crc/App.xaml.cs`:

- Line 74: `SetupLogging(e.Args.Contains("--debug", ...))`
- Lines 193-200: Serilog writes to `PathProvider.LogsFolderPath/Log.txt`, which is
  `<install path>/Logs/Log.txt` (`Vatsim.Nas.Crc.Io/PathProvider.cs:75`). The file rolls over
  daily, keeps 7 files, and is not buffered. **Debug-level lines are written only when CRC is
  launched with `--debug`.**
- Line format:
  `{Timestamp:yyyy-MM-dd HH:mm:ss.fff zzz} [{Level:u3}] {Message:lj}`
- So with `--debug`, the log should contain lines like
  `... [DBG] StationRxBegin: 132450000 AAL123` and `... [DBG] StationRxEnd: 132450000 AAL123`.
- The install path defaults to `%LOCALAPPDATA%\CRC` (`App.xaml.cs:56`).


Other launch arguments found: `--profile=...` and `--voiceServerUrl=...`.

## Where the aircraft is on screen (open question)

The ERAM display code is under `Vatsim.Nas.Crc.Ui.Displays.Eram.*`:

- `Eram.Tracks`: `Track`, `TrackRepository`, `TrackManager` (and their interfaces)
- `Eram.DataBlocks`: `Fdb` (full data block), `Cdb`, `PairedLdb`, `UnpairedLdb`,
  `BaseDataBlock`, `DataBlockRepository`, `TrackSymbol`, `RdbOffset`
- `Eram.Views.Vatsim/ViewLocationHighlight.cs` may be an existing highlight mechanism worth
  studying.
- The other displays (STARS, ASDE-X, Tower Cab, SAAB SAID) have parallel namespaces.

Not investigated yet: how a track's latitude/longitude becomes a screen pixel (projection,
zoom, pan).

## Approaches

1. **Log-watching overlay** (recommended first step). Follow the end of `AFV.log` for
   `StationRxBegin`/`StationRxEnd` (no launch flags needed), and show the current speaker's
   callsign in large text, with the last few speakers below, in an always-on-top window.
   Nothing is injected, so it survives most CRC updates and is the least likely to break
   VATSIM/vNAS rules.
2. **In-process Harmony patch.** Inject into CRC and hook `HandleStationTransmitStarted` (or
   the `EventBus`) to highlight the matching ERAM track or data block. Best user experience,
   but fragile across updates. **Check vNAS/VATSIM rules on client modification first.**
3. **External overlay with an arrow.** Get each aircraft's position from the VATSIM data feed
   and project it onto CRC's window. This requires recreating ERAM's projection and reading
   CRC's zoom and pan, so it's fragile.

## Tools

- `file` / Detect It Easy: identify what a binary is built with
- `7z`: extract the NSIS installer
- ILSpy / `ilspycmd` (on Linux), or dnSpyEx (on Windows; can also debug the running app):
  decompile .NET code
- Ghidra: native code, if ever needed (the `afv_native` source is public)
- Harmony: .NET method patching, for approach 2
