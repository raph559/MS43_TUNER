# Changelog

All notable changes to MS43 Tuner are recorded in this file. The format is based on [Keep a Changelog](https://keepachangelog.com/en/1.1.0/).

0.1.0 is the first release. Its entries are grouped by area of the app instead of by kind of change; from the next release on they are grouped by kind of change.

## [Unreleased]

## [0.7.0-rc.1] - 2027-01-02

Release candidate 1 of version 0.7.0, for firmware 0.7.

### Added

- **Firmware 0.7**: each slot of a three-slot bin has its own pedal response, rev limits and cut type for a manual and an automatic gearbox, fuel, pops & bangs, downshift blip and launch control. The app reads, edits, copies and writes all of them in the slot in use. Firmware 0.6.5 and earlier work as before.
- **Change slot from the app**: Slot 1, 2 and 3 on Live tuning and Fun, on the desktop and on Android, with the engine stopped or running. When the ECU keeps its slot, the app says why: the pedal, an rpm at that slot's limit, a launch feature, a rev cut, another fuel or live edits. This needs firmware 0.7.
- **Fun edits the slot you choose** of an open three-slot bin, without a car. The hardcut shows the limits of a manual or of an automatic gearbox.
- **Launch control** can arm on the brake instead of the clutch, and the steering wheel's + and − can move its rpm by the step you set (firmware 0.7).
- **Compare two slots** of one bin, or a slot of each bin. The list names every difference, the Fun settings included, and copies one item or all of them into the slot you chose as one undo step. This is also how to bring a slot's settings over from an older bin.
- **Downshift blip ratios by engine**: one choice fills the gear ratios for an M54B22, M54B25 or M54B30 with the five-speed gearbox, or takes the car's own from the speed calibration.
- **Instant fuel consumption** with the MS43X001 logging definition: `FUELCONS` in L/100 km and `FUELFLOW` in L/h, pinned on the desktop, in the Fuel group on Android and logged in the CSV. They come from the measured air, the ECU's mixture target and the fuel trims, on petrol and on E85, and read 0 during the overrun cut.
- **Knock on the ignition maps**, off until you switch "Knock" on: a mark under each cell says where knock started, where the ECU was still holding timing back and where you drove without any, from the whole drive. The selected cell is given in words, with the degrees and the cylinder.
- **Linux**: the desktop app and the command-line tool are released for x64 as `tar.gz`. See [Linux](README.md#linux) for the serial port's group.

### Changed

- The CSV header names the fuel trims: `LAM1 (STFT bank 1)`, `TIADFAC1 (LTFT bank 1)` and so on. A spreadsheet that looks for `LAM1` alone needs the new name. Searching the channels for STFT or LTFT finds them too.
- The two fuel consumption columns follow the ECU's channels in the CSV, and a value a sample does not hold is an empty cell.
- A three-slot bin opened with the plain MS43X001 XDF lists the items of slots 2 and 3 in the Tune rail, in categories of their own.
- Bumped Android APK version to `0.7.0` (`versionCode 29`).
- MS43 Tuner now uses the [MS43 Source Available License 1.0](LICENSE). Professional use and free sharing remain allowed. Paid distribution and paid access require prior written permission. Earlier GPL grants, including v0.6.5-rc.1, remain valid.

### Fixed

- A live session no longer fails to open when one request is lost while the engine runs: the app asks once more.
- The header no longer says Saved when only a Fun setting of the open bin changed.
- When the ECU holds the calibration of another firmware, Live tuning and Fun say so and ask for the complete bin, instead of an unsupported layout.
- Android: a calibration backup made under another firmware is no longer written back, because the three-slot firmware in the ECU would not find slots 2 and 3 in it. The app says so before it writes anything.
- Android: after a complete write, the app no longer asks to finish an older calibration write.

## [0.6.5-rc.1] - 2026-12-30

### Added

- Firmware 0.6.5 support with 203 catalogue entries. The fixed boost duty curve `ip_bc_fixed_pwm__n` is now editable live in the active slot.
- Optional auto-send on Windows and Android. Enable it on a map with no pending edits. After 400 ms without another edit, Tuner sends the latest values for that map to RAM. Changing slots or disconnecting cancels pending edits in the queue.

### Fixed

- The MS43X001 logger now assigns the two additive fuel trims to the correct banks in normal and Watch frames.
- The [matching firmware](https://github.com/raph559/MS43X001_CUSTOM/releases/tag/v0.6.5-rc.1) updates the Auto-Blip target under braking from fresh ASC1 vehicle speed, corrects the air counter during fuel cut and restores ambient pressure updates.

## [0.6.1] - 2026-12-28

### Added

- **Firmware 0.6.1 (202 catalogue entries)**: the four full-load VANOS curves can be tuned live, with the exact cell in use shown like on the other VANOS maps: `ip_cam_sp_ron98_in_fl__n` (198), `ip_cam_sp_ron98_ex_fl__n` (199), `ip_cam_sp_e85_in_fl__n` (200) and `ip_cam_sp_e85_ex_fl__n` (201). The three map-switch slots share them. They need firmware `0.6.1` in the ECU; firmware `0.6`, `0.5`, `0.4`, `0.3`, `v10.5` and `v10.4` keep working as before.

### Changed

- Android phones: the note about unsent changes on other maps steps aside while cells are edited in the Tuning tab, so the map stays in view.
- Bumped Android APK version to `0.6.1` (`versionCode 27`).

### Removed

- The note under Link in the Live tuning tab that said the overlay had not been validated on a real ECU.

### Fixed

- Android: tapping a cell or typing a value in the Tuning tab, or turning the phone there, could close the app. It happened when the map was left less than 56 dp high: a phone held sideways with a message above the map, or a small phone with the keyboard open. The arrow that points to the engine's position is now left out when there is no room for it.
- Android 14 and later: the background service is no longer started when the cable is already gone, which makes Android close the app. A plain notification shows the link until the cable is back.

## [0.6.0] - 2026-12-24

### Added

- **Firmware 0.6 (198 catalogue entries, 28-byte lookup index)**: adds 15 live-tunable tables on top of firmware `0.5` (preserving full three-slot `H4SW` map-switch support as well as single-slot builds):
  - Idle / load compensation: `ip_dri_n_sp_is__tco` (183, `H4SW`-switched), `ip_isapwm_dri__tco` (184), `ip_dri_acin_n_sp_is__tco` (185, `H4SW`-switched), `ip_isapwm_acin__tco` (186), `ip_isapwm_dri_acin__tco` (187).
  - ICV delete: `ip_pvs_isa_isapwm__isapwm` (188).
  - Torque management (8HP / DCT / automatic conversions): `ip_tqi_pvs__n__pvs` (189), `ip_pvs_tqi__n__tqi` (190), `ip_iga_tqr__n__maf` (191), `ip_iga_tqr_amt__n__maf` (192).
  - Tip-in & fast wall-film transients: `ip_ti_pvs__pvs__n` (193), `ip_ti_pvs_cr_ae__n` (194), `ip_ti_pvs_cr_pur__n` (195), `ip_ti_cr_pos_fast_wf__n` (196), `ip_ti_cr_neg_fast_wf__n` (197).
- Per-slot `H4SW` baseline loading, live edit isolation, Copy to Tune and Android calibration writes now also cover `ip_dri_n_sp_is__tco` (183) and `ip_dri_acin_n_sp_is__tco` (185) on firmware `0.6` (10 switched live tables total, while keeping full backwards compatibility with firmware `0.5`, `0.4`, `0.3`, `v10.5` and `v10.4`).

### Changed

- Read DS2 replies in blocks on serial ports to reduce delays during logging and live map detection. Each read stays within the current frame.
- Bumped Android APK version to `0.6.0` (`versionCode 26`).

## [0.5.0] - 2026-12-16

### Added

- **Firmware 0.5 three-slot map switch (`H4SW`)**: detects [MS43X001_CUSTOM v0.5.0](https://github.com/raph559/MS43X001_CUSTOM/blob/main/docs/map-switch.md) (`firmware 0.5`, HRT Performance R1.2 MIT integration contributed by [@IvanFogel](https://github.com/IvanFogel)), reads per-slot flash baselines and limiter hysteresis, sends slot-bound `6D 0A` session opens, reloads automatically when the car switches slots (re-arming the live cursor watch and isolating per-slot saved edits), routes Desktop Copy-to-Tune and Android permanent calibration writes to the active slot's calibration bank, and exposes the bench-only `6D 0D` slot selector when mode `0x82` is detected.

## [0.4.0] - 2026-12-16

MS43 Tuner, the custom firmware and the emulator now share `0.4` release numbering (firmware `0.4` corresponds to overlay `11.1`, and firmware `0.3` to `v11.0`).

### Added

- **Firmware 0.4 sparse VE zones and expanded RAM (`1,264` B)**: detects the 183-entry catalogue (1,036-byte Pool A + 228-byte Pool B) and automatically uses 4 sparse zone tiers (`80 / 144 / 208 / 272` B for up to `2 / 4 / 6 / 8` edited `4x4` squares) before promoting to a full `512`-byte copy above 8 squares, allowing up to 5–8 zoned VE tables live at once.
- **Android devices support and first prebuilt APK (`0.4.0`, `versionCode 24`)**: adapts Live, Tuning, Fun, Performance, Settings and setup flows for portrait/narrow phone screens alongside landscape head units, and ships a prebuilt ARM64 APK in releases.
- **Bundled MS43X001 XDF**: includes the GPL-3.0 `Siemens_MS43_MS43X001_512K_v1.0.0.xdf` definition in the repository, Windows desktop/CLI archives and Android APK (embedded automatically on first launch).

### Changed

- Unified live firmware version labels across the app and CLI: `firmware 0.4`, `firmware 0.3 (v11.0)`, `firmware v10.5` and `firmware v10.4`.
- Live table `6D 02` writes are chunked into contiguous runs of at most 64 bytes (`MostWrite`), preventing `125 kbaud` ISR drops during full-map sends and cutting whole-map transfer count.

### Fixed

- Refused `Loaded` zones left behind by an interrupted send instead of trusting stale bytes on reconnect.
- Switched an active VE zone off/on immediately after `Send` without requiring an intervening `Status` poll, and preserved existing live tables safely when a tier promotion (`Overlap`) does not fit in free RAM.

## [0.3.0] - 2026-12-13

V11 live tuning remains experimental.

### Added

- V10.5 calibration settings and V11 live tuning with all eight 16-bit VE tables. The VE group follows
  the connected catalogue and the app identifies the loaded VE table when RAM is full.
- An [Android preview](src/MS43Logger.Android/README.md) with a configurable dashboard, logging, live
  editing, fault codes, performance tests, calibration writes and recovery. The XDF is supplied locally. This preview is available as source only.
- Settings now includes an optional [Ko-fi link](https://ko-fi.com/raph559) to support MS43 Tuner.

### Changed

- The Windows desktop executable is now named `MS43Tuner.exe`.
- Removed unused code for overlays V3 through V9. Live tuning supports V10.4, V10.5 and V11.

## [0.2.0] - 2026-11-09

### Changed

- The app works with live-tuning overlay V10.4 only. V10.4 is V10.3 with three firmware fixes: the pops spark angle is limited to +30.0 °BTDC (it took up to +72), a stalled engine is never blipped, and a pops window can no longer be cut short as it opens.
- Typing "-" on a map that can go below zero starts a negative number ("-" then Enter still steps down one); "-5" used to set +5.
- With a map shown in raw, a typed value or an Add is in raw counts.
- Copy from B is refused when B is other firmware.
- Pasting reads thousands groups ("1,234.5", "1 234,5") and leaves "n/a" cells as they are.
- The performance torque is labelled as crank torque, from wheel power.

### Fixed

- Saving a bin flushes it to disk before it replaces the old file, and a failed `.bak` copy is tried again on the next save.
- The Fun tab no longer reports a send that never went out, and the Live tuning page no longer stops refreshing when the flashed limiter is unknown.
- A live patch whose reply was lost is checked before it is sent again.
- An unreadable settings file is kept beside the new one, and the Tune tab says so.
- The CLI keeps logging through a single poll timeout.

### Removed

- Support for older live-tuning overlays (V2 to V10.3). An ECU or a bin with another version is named and refused, and nothing is sent to it. Flash the V10.4 bin to tune live.

## [0.1.0] - 2026-11-08

The first release: logging, the Tune and Compare tabs, live tuning and the Fun tab for MS43X001 with the live-tuning overlay ([MS43X001_CUSTOM](https://github.com/raph559/MS43X001_CUSTOM), up to V10.3), and road performance tests.

### Logging

- Live data from the MS43 over DS2 on the K-line: the app switches the ECU from 9600 baud 8E1 into the logger session at 125000 baud and polls the custom `0B B0` logging command.
- Bundled ADX logging definitions by the MS4x Dev Team: Extended Log v2.9 for the M54B22, M54B25 and M54B30, and the MS43X001 logging definition (see [NOTICE.md](NOTICE.md)). Channels, math expressions, linked values, lookup flags, status bits and bitmask channels are decoded.
- Live screen: readouts as tiles or dials, pinned tiles, and a two-column channel list with a trend line for each channel, a filter and pins.
- CSV logs from the app (optionally started on connect) and from the CLI (`--csv`), with the logging rate shown in the header, at the end of a CLI run, and by the CLI's `rate PATH.csv` command.
- CLI logging with channel selection, sample count or duration limits, and a custom ADX (`--definition`).
- Connection states with banners; "Show details" opens the full connection log to copy into a report.
- Each sample carries the time of the request that answered it.
- After a key-off or a reset the app reconnects on its own, every second, and carries on in the same CSV log; Disconnect stops it. Timeouts before any sample still stop as before.
- With the Live tuning page, each CSV row says which version of each live map was in use.

### Tune

- Reads a 512 KiB bin through a TunerPro XDF: firmware identification with a warning when the XDF describes other firmware, and raw and physical values from the XDF's scaling. The CLI prints any item with `show --bin PATH --xdf PATH NAME [--raw]`.
- The rail lists every XDF item by category, with search on every word (title, description, category, units and address), pins, hover cards, and sort by name, address, kind or size. It resizes from 200 to 480 px and collapses to a strip (Ctrl B).
- Map grid on a heat ramp, and editors for curves, values, switches and flags, with a value slider.
- Edit tools: set, add, scale %, step, paste, and interpolate and smooth along X, Y or both, as in TunerPro. Clamp and XDF range warnings and axis order checks. + and - step the shown value, also on inverted maps such as the AFR target.
- Undo and redo on every screen (Ctrl Z, Ctrl Y and Ctrl Shift Z), covering edits, values and pins.
- 3D surface: turn it by dragging, zoom towards the pointer, move with Shift-drag, reset with Home, open it large with Enlarge. It stays centred as it turns, with breakpoint and height scales. Edit from the plot by click, Shift-click, + and -, or Ctrl-drag with a preview, with undo and redo in the large view.
- Save and Save as write through a temporary file, keep one `.bak` of the file as it was before the first save in a session, and append a TunerPro-style edit log. Both can be turned off in Settings.
- Live cursor: while logging, the shown map, curve or axis marks where the engine is, found the way the ECU searches its axes, with the surrounding cells weighted, a fading trail and the interpolated value. Gear-indexed tables read the gear from the top bits of the rpm word. Tables whose inputs the logger does not carry say why.
- Map use: next to the live readout, whether the ECU is using the map on screen: "In use", "Not in use", a blend such as "RON98 72 % · RON91 28 %", "Possibly in use" or "Selection unknown". It covers VE 1 to 8, ignition part load, idle and optimum, the full-load AFR target, the VANOS maps (part load told from full load) and the catalyst-heating maps. The rules are data in `definitions/ms43x001_map_use.json`, with their evidence in `docs/firmware/map-use/`.
- Compare with B inside Tune: A, B or A − B on the map, read as units, raw counts or %, and Copy from B. The remembered B opens with A.
- Map windows, as in TunerPro: a map, curve or axis opens in a window of its own from a double-click in the rail, the row's menu or Open in window, any number at once. Each has the edit tools, the grid, the key line and the live cursor on every tab; all edit the bin through its one undo history, Ctrl S saves, and they close with the bin.

### Live tuning

- A Live tuning tab for an ECU running the live-tuning overlay bin (proven in the emulator, not yet on a real ECU): the RON98 ignition, idle ignition, RON98 λ target and both part-load cam targets, edited with the Tune tab's tools and the live cursor.
- The app finds the overlay with the read-only DS2 command 06 before it sends anything; without it the page is read-only and says why. The base of every edit is the ECU's own flashed maps.
- Edits stay in the app until Send, which uploads only the changed cells and switches the map on. A/B for all maps and per map, Free, and an always-visible Revert all, which leaves the edits in the app.
- A status every second keeps the overlay alive. After a key cycle or a stall, whatever had been sent is sent again and the live maps go back on once the engine runs. A λ cell leaner than flashed is refused before anything is sent.
- Edits are kept between sessions. Copy to Tune puts them into the Tune tab's bin, to save and flash as usual (no checksum is touched; MS4X Flasher corrects them), and warns when that bin is not the overlay bin.
- A Performance run made with maps live records them, and says when they changed during the run.
- The header compacts below 1536 px of window to make room for the fifth tab.

### Compare

- Compares the open bin (A) with a second bin (B) through A's XDF: every map, curve, value, switch and flag that differs, with the changed cells, the largest change and any axis that differs, plus the bytes that differ outside every XDF item, by flash area.
- Compare tab: a kind filter, items grouped by category, the A − B grid on a diverging scale and the A and B grids, A − B as units, raw counts or % of B, "Copy B into A" through the undo history, "Edit in Tune", and a "Differs from B" filter on the Tune rail.
- The list resizes and collapses like the Tune rail and has hover cards. A and B can be swapped after a confirmation.
- A − B reads how far the bin tuned (A) is from the one compared with (B): coral where A is higher, % relative to B. A value, switch or flag row reads "was, now", from B to A ("3520 → 4512"), and a switch's choices show as wrapping text.
- The CLI lists the same differences with `diff A.bin B.bin --xdf PATH`.

### Performance

- A Performance tab next to Live, Tune and Compare, fed by the live DS2 samples with no extra requests.
- Tests: full-throttle pull in 2nd, 3rd or 4th up to the bin's rev limit, knock check, roll-ons 60 to 100 and 80 to 120 km/h, standing starts 0 to 100, 0 to 200 and 100 to 200 km/h, speed calibration with an optional GPS correction, car values, pedal step and link test.
- Each run has a ready check, a live view (rpm, progress, knock per cylinder, rpm against time over a baseline) and a result: interpolated band times, wheel power and torque estimates, knock, conditions, flags and the tune it ran on.
- Results are saved with a name, a description and the raw samples, then listed, renamed, deleted and compared: overlaid power, torque, ignition, knock, VANOS and AFR traces, A − B with the newer run as A, condition mismatches and the tables that differ, with both runs recomputed from the current car values.
- Warm-up warnings on Live and Performance: a red coolant banner and an amber oil banner while the temperature is below 80 °C. Each clears after 10 s at 80 °C or more and comes back below 75 °C. A cold engine keeps a run from starting.
- Car values: the tyre size is picked from width (135 to 355 mm), profile (25 to 85) and rim (13 to 22 in), and a size saved in another form still selects its parts.
- Removed: the old performance dashboard window, replaced by the tab.

### Look and feel

- Night and Day themes on one design system ([docs/design-system.md](docs/design-system.md)): colour tokens, shared control styles, an ink focus ring and a stroke icon set, with moon and sun buttons and a cross-fade between themes.
- A header with a file menu that is also the window's title bar: drag to move, double-click to maximize, and Minimize, Maximize and Close buttons that stay usable over dialogs. A status bar and in-window dialogs.
- Settings: theme, readouts, trend length, log folder, CSV on connect, map values, cursor trail, reopening the last bin, the `.bak` and the edit log. Changes apply at once and are saved.
- Animations only while Windows' animation effects are on: hover fades, the tab underline, screens, dialogs, popups, banners, switches, the rail, the map selection gliding between cells, and segmented controls whose raised pill slides to the new choice. Live values never animate.
- Filled, soft-edged buttons, pickers and tool groups, slim scroll bars, and an app icon (the header's dial) for the exe, the window and the taskbar.

### Fixes

- 16-bit channels of the `ms43x` definition are read low byte first, as the definition flags them. Before this fix rpm, loads, MAF and the active VE word decoded byte-swapped in Live, CSV logs and the CLI; CSV logs recorded with `ms43x` before it hold swapped 16-bit values. The stock Extended v2.9 definitions decode as before.
- Cars on MS43X001 are logged with that firmware's own definition, the `ms43x` variant, which fixes the wrong ADX file being used.
- The gear readout no longer reads one gear high above about 4100 rpm.
- Clicking a rail category header or a Compare row no longer crashes the app.
- The selection and focus rings are no longer cut on the first row and column of a map.
- A press on the value slider no longer writes a value, a locked edit log no longer reads as a failed save, and a disconnect is no longer reported as a logging failure.
- Trimmed names have tooltips, the arrow keys keep the active cell in view, and the search icon sits inside its field.
- A fix to the theme switch.
- The Definition and Port pickers in the header open again: only the header's background drags the window.
- Clicking a row in the Tune rail or the Compare list no longer moves the list: the clicked row stays where it was while Recent grows or the list is rebuilt.

[Unreleased]: https://github.com/raph559/MS43_TUNER/compare/v0.7.0-rc.1...HEAD
[0.7.0-rc.1]: https://github.com/raph559/MS43_TUNER/compare/v0.6.5-rc.1...v0.7.0-rc.1
[0.6.5-rc.1]: https://github.com/raph559/MS43_TUNER/compare/v0.6.1...v0.6.5-rc.1
[0.6.1]: https://github.com/raph559/MS43_TUNER/compare/v0.6.0...v0.6.1
[0.6.0]: https://github.com/raph559/MS43_TUNER/compare/v0.5.0...v0.6.0
[0.5.0]: https://github.com/raph559/MS43_TUNER/compare/v0.4.0...v0.5.0
[0.4.0]: https://github.com/raph559/MS43_TUNER/compare/v0.3.0...v0.4.0
[0.3.0]: https://github.com/raph559/MS43_TUNER/compare/v0.2.0...v0.3.0
[0.2.0]: https://github.com/raph559/MS43_TUNER/compare/v0.1.0...v0.2.0
[0.1.0]: https://github.com/raph559/MS43_TUNER/releases/tag/v0.1.0
