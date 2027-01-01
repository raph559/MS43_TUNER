# MS43 Tuner for Android

This app targets ARM64 phones and head units running Android 10 (API 29) or later with USB host
mode. It started on landscape head units and adapts to narrow portrait phone screens (stacked rows
and touch-friendly controls across Live, Tuning, Fun, Performance and Settings). Phone USB
permissions and background logging across different devices still benefit from wider testing. This
is a standalone Android application.

## First launch

1. The GPL-3.0 MS43X001 definition (`Siemens_MS43_MS43X001_512K_v1.0.0.xdf`, SHA-256
   `d4311e9dff6258887370880db8ffebc517fb0f24614d32cd940ab35ed12e302e`) is bundled inside the APK
   and extracted to private app storage automatically on first launch. You can still load another
   XDF later with **Choose XDF**.
2. Connect a compatible K+DCAN cable in USB host mode, using an OTG adapter on a phone if needed.
   Accept Android's USB permission prompt. The [device filter](Resources/xml/device_filter.xml)
   lists the matching USB IDs. Check the detected connection and settings before starting a log.
3. Review dashboard ranges, warning limits, gear ratios and performance settings for your vehicle.
   Initial values are examples. Permission to draw over other apps is optional.

## What you can do

- **Live** shows configurable dials, a list, warnings and CSV logging, with the instant fuel
  consumption in L/100 km and L/h.
- **Fun** and **Live tuning** detect **firmware 0.7** and stay compatible with `0.6.5`, `0.6.1`, `0.6`, `0.5`,
  `0.4`, `0.3 (v11.0)`, `v10.5` and `v10.4`. With the three-slot map switch of firmware `0.5` and later, the
  app follows the active slot; with firmware `0.7` it also changes it. From firmware `0.4` on, the 1,264-byte RAM pool and multi-size sparse
  VE zones (80, 144, 208 or 272 bytes for up to 2, 4, 6 or 8 edited 4x4 squares) allow up to 5–8
  zoned VE tables live at once, promoting to a full 512-byte copy only when more than 8 squares
  change. RAM edits expire when the ECU powers down.
- **Auto-send** starts off. On a map with no pending edits, choose **More** and enable auto-send.
  Further edits to the selected map go to RAM after a 400 ms pause. Tap **Auto-send on** to stop it.
  Choosing another map, changing slots or leaving the page also stops it.
- **Knock marks** start off. On an ignition map, choose **More** to mark the cells where knock started and
  where the ECU was still holding timing back, from the whole drive since the app started.
- **Performance** saves runs and **Faults** shows diagnostic codes.
- **Settings** includes the cable state, file locations, optional overlay and Ko-fi link.
  Under **About**, choose **View licenses…** to read the app license, third-party notices
  and GPL terms for the MS43X001 definitions offline.

Calibration writing and full-image recovery are experimental operations, separate from sending a
live edit. An interrupted or incompatible write can leave the ECU unable to start. Keep a verified
original backup and an independent recovery method. The simulator tests do not validate a physical
device, cable, power supply or vehicle. Avoid operating the screen while driving.

## Build and tests

From the repository root with .NET 10, JDK 17 and Android SDK 36 installed, run

```sh
dotnet workload install android
dotnet build src/MS43Logger.Android/MS43Logger.Android.csproj -c Release
dotnet test tests/MS43Logger.Mobile.Tests -c Release
```

The solution includes the platform-independent logic and its tests. The Android project builds separately.
Because `definitions/Siemens_MS43_MS43X001_512K_v1.0.0.xdf` is in the repository, the mobile map tests
run automatically and the Android build embeds it. Set `MS43_XDF` to override the XDF path, for
example when testing with `tests/MS43Logger.FakeEcu`. Only the emulator build includes its TCP transport;
the ARM64 build uses USB.

## Release packaging

The release workflow can also attach an ARM64 APK. It stays off unless the
repository variable `RELEASE_ANDROID` is set to `true`. Before enabling it, test the candidate
on hardware, increment `ApplicationVersion` for updates, check `ApplicationDisplayVersion` and
configure `ANDROID_KEYSTORE_BASE64`, `ANDROID_KEY_ALIAS`, `ANDROID_STORE_PASSWORD` and
`ANDROID_KEY_PASSWORD` as Actions secrets. Use a persistent release key. Android updates require
the same signing identity. The workflow signs the unsigned APK and verifies it before creating the release.
Locally generated debug-signed APKs are for testing only.
