<div align="center">

<img src="docs/assets/ms43-tuner.png" width="112" alt="MS43 Tuner icon: a gauge with an orange needle">

# MS43 Tuner

**Live logging, map editing, live tuning, bin compare and road performance tests for the Siemens MS43 ECU.**

A desktop app for Windows and Linux, a command-line tool and an Android app (phones and head units) for BMW's M54B22, M54B25 and M54B30 engines,<br>
on stock MS430069-family software or on MS43X001, the community firmware from the MS4X project.<br>
Live tuning needs MS43X001 with the live-tuning overlay, built on your own bin from [MS43X001_CUSTOM](https://github.com/raph559/MS43X001_CUSTOM).

[![CI](https://github.com/raph559/MS43_TUNER/actions/workflows/ci.yml/badge.svg)](https://github.com/raph559/MS43_TUNER/actions/workflows/ci.yml)
[![MS43 Source Available License](https://img.shields.io/badge/license-MS43%20Source%20Available-blue.svg)](LICENSE)
[![.NET 10](https://img.shields.io/badge/.NET-10-512BD4.svg)](https://dotnet.microsoft.com/)
[![Platform: Windows, Linux & Android](https://img.shields.io/badge/platform-Windows%20x64%20%7C%20Linux%20x64%20%7C%20Android%20ARM64-0078D6.svg)](#what-you-need)
[![Support on Ko-fi](https://img.shields.io/badge/Support%20on%20Ko--fi-343B45?logo=kofi&logoColor=FF5E5B)](https://ko-fi.com/raph559)

[What it does](#what-it-does) · [What you need](#what-you-need) · [Install](#install) · [First steps](#first-steps) · [Command line](#command-line-tool) · [Build and test](#build-and-test) · [Buy me a coffee](#buy-me-a-coffee)

</div>

<br>

<img src="docs/screenshots/tune-map.png" alt="The Tune tab: the RON98 part-load ignition map as a colour grid, with edit tools above it and a 3D surface preview on the right">

> [!WARNING]
> The desktop app never writes ECU flash. It saves edited bin files on your PC, and you flash them yourself with MS4X Flasher (a Windows program), which also corrects the checksum. Live tuning changes the ECU's RAM only, through the overlay, and a power cycle brings back the flashed values. Wheel power is an estimate, not a dyno figure. Use the Fun features and run performance tests only on a closed road or a track.

## Android app (phones and head units)

MS43 Tuner ships a standalone ARM64 Android APK (`MS43Tuner-<version>-android-arm64.apk`) alongside
the desktop builds, supporting Android 10 (API 29) or later with USB host mode. Layouts adapt for
both portrait phones and landscape head units, and the GPL-3.0 MS43X001 XDF is embedded inside the
APK so first launch works out of the box without copying definitions.

The [Android app](src/MS43Logger.Android/README.md) shares the desktop catalogue, file formats and
live tuning logic, and also includes experimental calibration writing and full-image recovery (which
can leave an ECU unable to start if interrupted). Phone USB adapters and background operation across
devices still benefit from broader hardware testing. The steps below are for the desktop app.

## What it does

The window has six tabs: Live, Tune, Live tuning, Fun, Compare and Performance. Live tuning needs the overlay; Fun edits the open bin without it, and the ECU live with it. There are Night and Day themes (or follow the system), and on Windows the animations follow its animation setting.

### Live

Watch the engine over DS2 on the K-line, and keep a CSV log of it.

<table>
  <tr>
    <td width="50%"><img src="docs/screenshots/live.png" alt="Live tab in the Night theme: rpm, load, ignition and gear readouts as tiles, pinned channels, and the channel list with sparklines"></td>
    <td width="50%"><img src="docs/screenshots/live-dials-day.png" alt="Live tab in the Day theme with the main readouts drawn as dials"></td>
  </tr>
  <tr>
    <td align="center"><sub>Night theme, tiles</sub></td>
    <td align="center"><sub>Day theme, dials</sub></td>
  </tr>
</table>

- Connects through a K+DCAN USB cable and polls the MS4X logging command, using the bundled definition for your engine or firmware.
- Shows the main values as large tiles or dials, a row of pinned channels, and every channel in a list with a sparkline of the last 10, 30 or 60 seconds. Filter the list by name or ID with Ctrl K.
- Reads the rev limit from the open bin and marks it on the rpm readout.
- Shows the instant fuel consumption in L/100 km and in L/h, with MS43X001.
- Writes a CSV log, on demand or as soon as you connect. The header shows the measured samples per second. The fuel trims carry their usual names beside the ECU's: `LAM1 (STFT bank 1)`.
- Warns in red while the coolant is cold and in amber until the oil is warm.

### Tune

Open a bin with its TunerPro XDF and edit it, as a grid (the picture at the top of this page) or as a surface.

<p align="center">
  <img src="docs/screenshots/surface.png" width="72%" alt="The ignition map as an editable 3D surface with rpm, load and angle scales"><br>
  <sub>The ignition map as a 3D surface</sub>
</p>

- Opens a 512 KiB bin with a TunerPro XDF, reads the firmware ID from the bin, and remembers which XDF goes with which firmware.
- Lists every XDF item in a rail by category, with search, recent items, pins and a "Changed only" filter.
- Edits maps in physical units or raw values: set, add, scale by a percentage, interpolate and smooth along X, Y or both, with undo and redo. The storable range and step of each item are shown next to the grid.
- Draws maps as a 3D surface you can turn, zoom and edit (Ctrl-drag a point to raise or lower it). Curves, single values, switches and flags each have their own view.
- Live cursor: while connected, the map shows the cell the engine is on and whether the ECU is using that map right now.
- Knock marks: on an ignition map, switch "Knock" on to see under each cell where knock started, where the ECU was still holding timing back, and where you drove without any. Off until you turn it on.
- A three-slot bin lists the items of slots 2 and 3 in categories of their own.
- Saves the bin, keeping a `.bak` copy of the file as it was before the first save and adding your changes to an edit log next to it, in TunerPro format. Both are on by default and can be turned off in Settings.

### Live tuning

Starting at `0.4`, MS43 Tuner, [MS43X001_CUSTOM](https://github.com/raph559/MS43X001_CUSTOM) and [MS43_EMULATOR](https://github.com/raph559/MS43_EMULATOR) share version numbers. The app detects **firmware 0.7** and **firmware 0.6.5** (203 entries each), **firmware 0.6.1** (202 entries) and **firmware 0.6** (198 entries), each with or without the `H4SW` map switch, **firmware 0.5** (three-slot map switch `H4SW`), **firmware 0.4**, **firmware 0.3** (`v11.0`), **firmware v10.5** and **firmware v10.4** on connection:

- **Firmware 0.7** gives each of the three slots its own pedal response (throttle opening and torque request), rev limits and cut type, fuel, pops & bangs, Auto-Blip and launch control, and keeps the slot in use after key-off. The app changes slot on the Live tuning and Fun tabs, and says why when the ECU keeps its own. Launch control can arm on the brake, and the wheel's `+/-` can move its rpm.
- **Firmware 0.6.5** uses fresh ASC1 vehicle speed to lower the Auto-Blip target during braking. Cars without ASC1 keep the wired speed input. The fixed boost duty curve `ip_bc_fixed_pwm__n` is now live and its twelve values follow the active slot. The MS43X001 logger also corrects the bank labels of the two additive fuel trims.
- **Firmware 0.6.1** adds the **four full-load VANOS curves** (202 catalogue entries): the intake and exhaust camshaft setpoints over engine speed, for RON98 and for E85 (`ip_cam_sp_ron98_in_fl__n`, `ip_cam_sp_ron98_ex_fl__n`, `ip_cam_sp_e85_in_fl__n`, `ip_cam_sp_e85_ex_fl__n`). The ECU follows them in place of the part-load maps once the load passes `id_maf_fl_ivvt__n` (about 327 mg/stk in the MS43X001 M54B25 release). The three map-switch slots share them.
- **Firmware 0.6** adds **15 new live-tunable tables** (198 catalogue entries, 28-byte lookup index) on top of the three-slot map switch, 1,264-byte RAM layout and 4-tier sparse VE zones: Drive/A/C idle speed & airflow compensation (`ip_dri_n_sp_is__tco`, `ip_isapwm_dri__tco`, `ip_dri_acin_n_sp_is__tco`, `ip_isapwm_acin__tco`, `ip_isapwm_dri_acin__tco`), ICV delete (`ip_pvs_isa_isapwm__isapwm`), torque management for 8HP/DCT/auto swaps (`ip_tqi_pvs__n__pvs`, `ip_pvs_tqi__n__tqi`, `ip_iga_tqr__n__maf`, `ip_iga_tqr_amt__n__maf`), and tip-in / fast wall-film transients (`ip_ti_pvs__pvs__n`, `ip_ti_pvs_cr_ae__n`, `ip_ti_pvs_cr_pur__n`, `ip_ti_cr_pos_fast_wf__n`, `ip_ti_cr_neg_fast_wf__n`). `ip_dri_n_sp_is__tco` and `ip_dri_acin_n_sp_is__tco` are fully integrated into the three-slot map switch. `ip_tqi_pvs__n__pvs` and `ip_pvs_tqi__n__tqi` set how the pedal becomes torque and throttle: the app and the ECU check where an edit goes, not its values, and a large change can trip the ECU's own torque monitoring. Start with small steps and the car stationary.
- **Firmware 0.5** adds a **three-slot map switch (`H4SW`)** on top of the 1,264-byte RAM layout and 4-tier sparse VE zones (steering-wheel cruise `+/-` by default, or stationary brake + throttle with `--map-switch pedal`). MS43 Tuner shows the active slot (1–3) and per-slot/shared map scope, reads each slot's flash baselines and limiter hysteresis, opens slot-bound `6D 0A` sessions, reloads automatically on slot changes (re-arming the live watch and isolating saved edits per slot), and routes Copy to Tune and Android permanent calibration writes to the active slot's calibration bank.
- **Firmware 0.4** expands live RAM to **1,264 bytes** (1,036-byte Pool A + 228-byte Pool B) and adds **multi-size sparse VE zones** (183 entries total). Editing up to 2, 4, 6 or 8 `4x4` squares in a VE automatically uses an `80`, `144`, `208` or `272`-byte zone (leaving untouched squares read from flash), fitting up to 5–8 zoned VEs at once, or 2 full 512-byte VE tables. Going beyond 8 squares promotes that VE to a full 512-byte copy and frees the zone; if free RAM is full, the app tells you what to free while keeping active maps intact. Live writes are regrouped into at most 64-byte chunks.
- `0.3` (`v11.0`) adds **VE1 through VE8** (151 entries, 512 bytes each in 896 bytes of RAM); `v10.5` moves the five Fun groups into calibration; `v10.4` keeps the original settings layout.


Change maps while the engine runs, with no reflash. This needs an MS43X001 bin with the live-tuning overlay (see [The live-tuning overlay](#the-live-tuning-overlay)); on any other bin the tab says so and does nothing.

- The overlay runs in MS43X001's free flash space. It copies the maps you pick into the ECU's RAM and has the firmware read them from there. The app sends your edits over DS2 on the K-line.
- Edit a live map like any map in Tune, then Send it, or Send all changed. Switch between the edited and the flashed values at once (A / B) to hear and log the difference.
- Revert all puts every map back to the flashed one; your edits stay in the app, unsent. Free RAM is shown, and a map that is switched off can be removed from RAM to make room.
- Copy to Tune puts the values the ECU confirmed into the open bin, to save and flash as usual. Until then, nothing you send survives a power cycle.
- The rev limiter (rpm, hysteresis, fuel or ignition cut) can be set live too.

### Fun

The extra features, one page each, every one off until you turn it on. With the overlay, a change goes to the ECU live; without it, it edits the open bin. With a three-slot bin, choose the slot first: with firmware 0.7 each has its own settings.

- **Launch control, no-lift shift and rolling anti-lag**: MS43X001's own features, with their speed, pedal and rpm conditions, ignition offset and AFR target per fuel. With firmware 0.7, launch control can arm on the brake, and the wheel can move its rpm.
- **Hardcut**: the rev limiter, as above.
- **Pops & bangs** on lift-off (overlay only): duration, ignition angle, throttle opening, AFR target, and the minimum engine speed, coolant temperature and vehicle speed.
- **Downshift blip** (overlay only): an automatic rev-match on braking downshifts, chosen per gear, with its opening, hold, spark angle and lead, a spark cap above the target engine speed, and limits on vehicle speed, engine speed and time. The gear ratios can be filled for an M54B22, M54B25 or M54B30.
- Pops and the blip can stay armed all the time, or follow a switch in the car: cruise control armed, ASC off or A/C on.

### Compare

Put a second bin next to yours and see every value that differs.

<p align="center">
  <img src="docs/screenshots/compare.png" width="72%" alt="Compare tab: the difference A minus B for the ignition map, cell by cell, with the items that differ listed on the left"><br>
  <sub>A − B for the ignition map, in units</sub>
</p>

- Opens a second bin (B) against the one you are tuning (A) and lists only the items that differ, with how many cells differ in each.
- Shows A − B in units, raw counts or percent, or either file on its own, with a colour scale for where A is higher or lower. Percent is relative to B.
- Compares two slots of one bin, or a slot of each, and lists the Fun settings with the rest.
- Copies cells, whole items or every item listed from B into A. The copy is an ordinary edit: undo it, or save A as usual.
- Lists the bytes that differ outside every XDF item, so nothing is hidden.

### Performance

Time pulls, roll-ons and standing starts from the same data stream.

<table>
  <tr>
    <td width="50%"><img src="docs/screenshots/performance-run.png" alt="A third-gear pull in progress at 5005 rpm after 9.9 seconds, against a saved morning run, with knock retard per cylinder and the live ignition, VANOS, AFR target and intake air"></td>
    <td width="50%"><img src="docs/screenshots/performance-compare.png" alt="Two saved pulls compared: the morning run peaks at 116 kW at the wheels and the afternoon run, with 15 °C warmer intake air, at 111 kW"></td>
  </tr>
  <tr>
    <td align="center"><sub>A pull in progress</sub></td>
    <td align="center"><sub>Two saved runs compared</sub></td>
  </tr>
</table>

<sub>Both runs are simulated: a stock M54B25 in 3rd, its rise worked out from BMW's torque figures, with the engine readings following a real car's map and log.</sub>

- Full-throttle pull in 2nd, 3rd or 4th over an rpm band: times across the band, estimated wheel power and torque, knock retard per cylinder, intake air temperature at the start and the end.
- Knock check in 4th gear, roll-ons from 60 to 100 and 80 to 120 km/h, and standing starts with 0 to 100, 0 to 200 and 100 to 200 km/h times.
- Setup items: speed calibration per gear (with an optional correction from a phone's GPS speed), car values for the power estimate (mass, tyres, gearbox), a pedal check and a link test.
- Red coolant and amber oil warm-up warnings before you floor it.
- Saves each run with a name and a description. Pick two saved runs to compare them with overlaid power, torque, ignition, knock, VANOS and AFR curves, the difference in each figure, and the conditions side by side. Both runs are recomputed with your current car values, so a change of tyres or mass does not show up as a gain.

## What you need

| For | You need |
|:---|:---|
| **PC** | Windows 10 or 11, or Linux with a desktop, x64 |
| **Cable** | A K+DCAN USB cable, or another K-line interface that holds 125000 baud reliably, set up as a serial port (`COM3`, `/dev/ttyUSB0`) |
| **Car** | A BMW with the Siemens MS43 ECU (M54B22, M54B25 or M54B30 engine) |
| **ECU software** | MS43X001, or stock MS430069-family software with the MS4X extended logging patch: logging uses the MS4X logging command (`0B B0`) |
| **Live tuning** | An MS43X001 bin with the live-tuning overlay, built on your own bin from [MS43X001_CUSTOM](https://github.com/raph559/MS43X001_CUSTOM) |
| **Flashing** | MS4X Flasher on Windows, to flash the bins you edit |
| **Building** | The .NET 10 SDK, only to build from source |

MS43 Tuner is developed in [MS43_EMULATOR](https://github.com/raph559/MS43_EMULATOR), which runs the real MS43X001 code, and on one car: an E46 M54B25 running a custom build of MS43X001 with the live-tuning overlay ([MS43X001_CUSTOM](https://github.com/raph559/MS43X001_CUSTOM)). The B22, B25 and B30 logging definitions for stock software come from MS4X; reports from other cars and engines are welcome.

## Install

Use MS43 Tuner 0.7 for firmware 0.7. Earlier versions of the app do not connect to it.

**Auto-send** starts off. First send or undo any pending edits on the selected map. Enable Auto-send on the Windows Live tuning page or under More on Android. After a 400 ms pause, the app sends the latest edit to that map in RAM. Changing maps, changing slots, leaving the page or losing the connection turns it off. A rejected automatic send needs manual review. The app never queues it for reconnection.
Older releases: `v0.6.5-rc.1` pairs with firmware `0.6.5`, `v0.6.1` with `0.6.1`, `v0.6.0` with `0.6`, `v0.5.0` pairs with firmware `0.5`, `v0.4.0` with `0.4`, `v0.3.0` with `v11.0`, and `v0.2.0` supports `v10.4` only.

Download packages from the [Releases](https://github.com/raph559/MS43_TUNER/releases) page:
- Windows (`win-x64`): `MS43Tuner-<version>-win-x64.zip` (desktop app) and `MS43Tuner-CLI-<version>-win-x64.zip` (command-line tool), self-contained single-file builds with `Siemens_MS43_MS43X001_512K_v1.0.0.xdf` included alongside the executables (not code-signed, so Windows SmartScreen may ask before first launch).
- Linux (`linux-x64`): `MS43Tuner-<version>-linux-x64.tar.gz` (desktop app) and `MS43Tuner-CLI-<version>-linux-x64.tar.gz` (command-line tool), self-contained too. See [Linux](#linux).
- Android (`ARM64`, Android 10+): `MS43Tuner-<version>-android-arm64.apk`, with the GPL-3.0 MS43X001 XDF embedded inside.

Or build it from source:

```powershell
git clone https://github.com/raph559/MS43_TUNER.git
cd MS43_TUNER
dotnet build MS43Logger.sln
dotnet run --project src/MS43Logger.AvaloniaApp
```

### Linux

```bash
tar -xzf MS43Tuner-<version>-linux-x64.tar.gz
./MS43Tuner-<version>-linux-x64/MS43Tuner
```

The app needs X11 (or XWayland), fontconfig, libICE and libSM, which desktop installs have.

Linux gives serial ports to a group. Put your account in it once, then sign out and in again:

```bash
sudo usermod -aG dialout $USER    # the group is uucp on Arch
```

The cable then shows as `/dev/ttyUSB0` or similar. Logs go to `MS43 Logs` in your Documents folder, or in your home folder without one.

## First steps

**Connect and log**

1. Plug in the cable and switch the ignition on.
2. On the Live tab, pick the port and the definition: `b22`, `b25` or `b30` for stock software on that engine, `ms43x` for MS43X001. Click Connect.
3. If the ECU refuses the faster baud rate while the engine runs, connect first, then start the engine.
4. Click Write CSV log, or turn on "Start writing the CSV log when connected" in Settings (the gear icon). Logs go to `Documents\MS43 Logs` unless you choose another folder in Settings.

**Open a bin and its XDF**

1. On the Tune tab, choose Open bin… and pick the 512 KiB file you flash with MS4X Flasher.
2. The first time, the app asks for the XDF. Later, the XDF you last used for that firmware opens with the bin.
3. Pick a map, curve or value in the rail, edit it, then Save. Flash the saved bin with MS4X Flasher.

**Compare two bins**

1. With a bin open, go to Compare, choose Open B… and pick the bin to compare with. The open bin is A, and its XDF is used for both files.
2. Pick an item from the list of differences. Switch between A − B, A and B, and between units, raw and percent.
3. Use Copy B into A to take values from B, or Edit in Tune to jump to the item.

**Run a pull**

1. Go to a closed road or a track, and let the engine warm up until the warnings clear.
2. In Performance, fill in Car (mass, tyres, gearbox) once, and run Speed calibration for the gears you will use.
3. Pick Full-throttle pull, the gear and the rpm band, then Arm pull. Floor it once every check is met: the run starts by itself. Lifting off, braking, pressing the clutch or changing gear ends it, marked incomplete.
4. Save the result with a name and a description. Under Results, tick two runs and click Compare.

## Command-line tool

The CLI logs without the desktop app, and reads or compares bins from a script. The published CLI is `MS43Logger.Cli.exe` (in the CLI zip of a release, or in `artifacts/publish/win-x64/cli` after a local build of the release files), and `MS43Logger.Cli` on Linux, where the port is a path such as `/dev/ttyUSB0`. From source, run `dotnet run --project src/MS43Logger.Cli --` followed by the same arguments.

```powershell
# List the channels of a bundled definition
MS43Logger.Cli.exe --variant ms43x --list-channels

# Log a few channels on COM3 to a CSV file (Ctrl+C stops)
MS43Logger.Cli.exe --port COM3 --variant ms43x --channel N --channel MAFIGA --channel TCO --csv logs\session.csv

# Stop after 500 samples, or after 60 seconds
MS43Logger.Cli.exe --port COM3 --variant b25 --count 500 --csv logs\b25-run.csv
MS43Logger.Cli.exe --port COM3 --variant b30 --duration 60 --no-console --csv logs\b30-run.csv

# Logging rate of an existing CSV log
MS43Logger.Cli.exe rate logs\session.csv

# Print a table, value or flag from a bin (--raw prints raw counts)
MS43Logger.Cli.exe show --bin CAR.bin --xdf Siemens_MS43_MS43X001_512K.xdf ip_iga_ron98_pl__n__maf

# List the items and bytes that differ between two bins
MS43Logger.Cli.exe diff A.bin B.bin --xdf Siemens_MS43_MS43X001_512K.xdf
```

`show` and `diff` warn when the XDF does not match a bin's firmware. When `show` does not find an item, it suggests up to five item names that contain what you typed.

<details>
<summary>All logging options</summary>

| Option | Meaning |
|---|---|
| `--port COMx` | Serial port of the K-line cable (`/dev/ttyUSB0` on Linux). Required unless you only list channels. |
| `--variant NAME` | Bundled definition: `b22`, `b25`, `b30` or `ms43x`. Default `b30`. |
| `--definition PATH` | Use your own ADX file instead of a bundled one. |
| `--channel NAME` | Pick channels by ID or title. Repeat for more. Default: all. |
| `--list-channels` | Print the matched channels and exit. |
| `--count N` | Stop after N samples. |
| `--duration SECONDS` | Stop after this many seconds. |
| `--interval-ms N` | Wait N ms between polls. |
| `--csv PATH` | Write every sample to a CSV file. |
| `--no-console` | Do not print the live line. |
| `--help` | Show the help text. |

</details>

## Build and test

```powershell
dotnet build MS43Logger.sln
dotnet test MS43Logger.sln
```

The tests use xUnit, and the UI tests run the app headless with Avalonia.Headless, so the full run takes several minutes. Some tests need real bins and the XDF, which are not in the repository. The core tests look for them in `testdata/local/` (git-ignored) or in the folder named by the `MS43_TESTDATA` environment variable, and are skipped when they are absent. The UI tests look in `testdata/local/` only, and without the files they return before checking anything, so they count as passed.

To build the release files locally:

```powershell
powershell -ExecutionPolicy Bypass -File scripts/Publish-Windows.ps1
```

This publishes the desktop app and the CLI as self-contained single-file win-x64 builds into `artifacts/publish/win-x64/desktop` and `artifacts/publish/win-x64/cli`.

```bash
scripts/publish-linux.sh v0.7.0
```

This publishes both for linux-x64 and packs them as `artifacts/*.tar.gz`, on Linux or in Git Bash on Windows. `scripts/check-linux.sh v0.7.0` then runs them from the archives, on Linux with `xvfb-run`.

<details>
<summary>Project layout</summary>

```text
src/MS43Logger.Core/                DS2 session, ADX decoding, XDF reader, bin editing and compare, performance maths
src/MS43Logger.AvaloniaApp/         the desktop app, MS43 Tuner (Windows and Linux)
src/MS43Logger.Cli/                 the command-line tool
src/MS43Logger.Mobile/              shared mobile logic and bundled MS43X001 XDF resource
src/MS43Logger.Android/             Android app for phones and head units (ARM64)
tests/MS43Logger.Core.Tests/        xUnit tests for the core
tests/MS43Logger.AvaloniaApp.Tests/ headless UI tests
tests/MS43Logger.Mobile.Tests/      xUnit tests for shared mobile logic
definitions/                        MS4X definitions (bundled ADX + GPL-3.0 MS43X001 XDF) and live cursor rules
docs/firmware/                      firmware evidence for the map-use rules
docs/screenshots/                   images for this README
scripts/                            release packaging and the live-inputs generator
```

Settings and saved performance results live in `%AppData%\MS43Tuner`, and in `~/.config/MS43Tuner` on Linux.

</details>

## Definitions and credits

The logging definitions in [`definitions/`](definitions) are by the MS4x Dev Team and are embedded in the app with credit:

| File | Variant |
|---|---|
| `Siemens_MS43_Extended_Log_v2.9_M54B22.adx` | `b22` |
| `Siemens_MS43_Extended_Log_v2.9_M54B25.adx` | `b25` |
| `Siemens_MS43_Extended_Log_v2.9_M54B30.adx` | `b30` |
| `Siemens_MS43_MS43X001_Logging.adx` | `ms43x` |

The MS43X001 logging definition is GPL-3.0, as MS4X publishes it in [MS43X-Custom-Firmware](https://github.com/ms4x-net/MS43X-Custom-Firmware). The three Extended Log files have no stated license. Check your redistribution rights with MS4X before sharing builds that include them. [NOTICE.md](NOTICE.md) lists the separate terms for the definitions and dependencies.

The MS43X001 map definition ([`definitions/Siemens_MS43_MS43X001_512K_v1.0.0.xdf`](definitions/Siemens_MS43_MS43X001_512K_v1.0.0.xdf) by the MS4x Dev Team: 1479 tables, 2293 constants, `BASEOFFSET` 0x70000, GPL-3.0 from [MS43X-Custom-Firmware](https://github.com/ms4x-net/MS43X-Custom-Firmware)) is bundled in this repository, included in the Windows and Linux releases and embedded in the Android APK. Stock MS430069 XDFs have no stated license and are not included. Tune and Compare read TunerPro XDF files and are tested with this one. The live cursor's rules ([`definitions/ms43x001_map_use.json`](definitions/ms43x001_map_use.json) and [`definitions/ms43x001_live_inputs.json`](definitions/ms43x001_live_inputs.json)) are written for MS43X001 only; the firmware notes behind them are in [`docs/firmware/map-use`](docs/firmware/map-use).

Bins are never committed. Keep your own bins and any stock XDFs out of issues and pull requests.

### The live-tuning overlay

The overlay has its own repository, [MS43X001_CUSTOM](https://github.com/raph559/MS43X001_CUSTOM), with its full history, under GPL-3.0 like MS43X001, which it modifies. Its build takes your own MS43X001 bin and adds only the overlay's code; no bin is published. MS43X001 itself is by the MS4X project and is built on Siemens's MS430069 software.

Keep your original bin, and flash the overlay bin only if you can flash back.

Sources for the logger:

- [MS4X Logger Definition Files](https://www.ms4x.net/index.php?title=Logger_Definition_Files)
- [MS4X TunerPro Data Logging](https://www.ms4x.net/index.php?title=TunerPro_Data_Logging)
- [MS4X Logger.S](https://www.ms4x.net/index.php?title=Logger.S)
- [handmade0octopus/ds2](https://github.com/handmade0octopus/ds2)

The app is built with [Avalonia](https://avaloniaui.net/) and tested with [xUnit](https://xunit.net/).

## Roadmap

- More performance tests: coast-down, part-throttle cell sweep, throttle response, idle quality, rev-limiter check, 0 to 400 m, braking, warm-up log, repeatability sets, and export.
- Log replay from CSV with time spent per map cell.

## Related projects

This project is one of three that work together:

- [MS43 Emulator](https://github.com/raph559/MS43_EMULATOR): runs an MS43 bin from power-on on your PC, with an engine and a car around it, to test a bin before you flash it.
- [MS43X001 Custom](https://github.com/raph559/MS43X001_CUSTOM): MS43X001 with the live-tuning overlay that MS43 Tuner talks to, plus pops & bangs and a downshift blip.

## Contributing

Bug reports, logs from other engines and pull requests are welcome. Read [CONTRIBUTING.md](CONTRIBUTING.md) before you open a pull request. Everyone taking part follows the [code of conduct](CODE_OF_CONDUCT.md). Report security problems privately, as [SECURITY.md](SECURITY.md) describes. Changes are listed in [CHANGELOG.md](CHANGELOG.md).

## Buy me a coffee

If MS43 Tuner helped you track down a problem in a log or dial in a map on your BMW,
you can [buy me a coffee on Ko-fi](https://ko-fi.com/raph559). ☕

I work on these tools in my spare time. Your support helps cover spare ECUs, cables and other test equipment.

## License

MS43 Tuner is free to use at home and in a workshop under the [MS43 Source Available License 1.0](LICENSE).
You can charge for diagnostics, tuning, support and your own calibrations. You need prior written permission
to sell the software, include it in a paid bundle or charge for access, including subscriptions.

You can keep private changes or share a fork for free. When sharing changes, mark the fork as unofficial,
keep the credits and notices, and give recipients the matching source under the same license.

Earlier GPL grants remain valid, including [v0.6.5-rc.1](https://github.com/raph559/MS43_TUNER/blob/v0.6.5-rc.1/LICENSE).
The [firmware overlay](https://github.com/raph559/MS43X001_CUSTOM) and the MS43X001 ADX and XDF retain their
GPL terms. See [NOTICE.md](NOTICE.md) for all third-party exclusions.

## Disclaimer

This project is not affiliated with BMW, Siemens, Continental or the MS4X project. Use it at your own risk. Changing an engine calibration can damage the engine, and can break emissions laws where you drive. Check what you flash, and keep a copy of your original bin.
