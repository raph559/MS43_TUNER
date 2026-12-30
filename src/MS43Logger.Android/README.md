# MS43 Tuner for Android

This preview targets ARM64 devices with Android 10 (API 29) or later, USB host mode and a landscape
screen. It started on a head unit. The controls use standard Android APIs and the header scrolls on
narrow screens. Phone fit, USB permissions, system file pickers and background operation still need
testing on physical devices. This is a standalone Android application.

## First launch

1. Place an original copy of `Siemens_MS43_MS43X001_512K_v1.0.0.xdf` from MS4X on your device.
   The XDF is excluded from this repository and the APK.
2. Tap **Choose MS43X001 XDF** and select that file. The application checks its contents before
   parsing and saves a copy in private app storage. Renaming the file is fine. Editing it changes its hash.
3. Connect a compatible K+DCAN cable in USB host mode, using an OTG adapter if necessary.
   Accept Android's USB permission prompt. The [device filter](Resources/xml/device_filter.xml)
   lists the matching USB IDs. Check the detected connection and settings before starting a log.
4. Review dashboard ranges, warning limits, gear ratios and performance settings for your vehicle.
   Initial values are examples. Permission to draw over other apps is optional.

Expected XDF SHA-256 is `d4311e9dff6258887370880db8ffebc517fb0f24614d32cd940ab35ed12e302e`.

## What you can do

- **Live** shows configurable dials, a list, warnings and CSV logging.
- **Fun** and **Live tuning** use the detected overlay. Changes stay local until you send them.
  The V11 catalogue adds VE1 through VE8. Each table needs 512 bytes. Switch one off and free
  it before sending another. RAM edits expire when the ECU powers down.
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
Set `MS43_XDF` to an absolute path to the reference file to enable the map tests. The optional
`tests/MS43Logger.FakeEcu` test program also reads this variable. Only the emulator build includes
its TCP transport. The ARM64 build uses USB.

## Release packaging

The existing Windows release workflow can also attach an ARM64 APK. It stays off unless the
repository variable `RELEASE_ANDROID` is set to `true`. Before enabling it, test the candidate
on hardware, increment `ApplicationVersion` for updates, check `ApplicationDisplayVersion` and
configure `ANDROID_KEYSTORE_BASE64`, `ANDROID_KEY_ALIAS`, `ANDROID_STORE_PASSWORD` and
`ANDROID_KEY_PASSWORD` as Actions secrets. Use a persistent release key. Android updates require
the same signing identity. The workflow signs the unsigned APK and verifies it before creating the release.
Locally generated debug-signed APKs are for testing only.
