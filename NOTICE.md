# MS43 Tuner

Copyright (c) 2026 raph559 and contributors, including IvanFogel.

The [MS43 Source Available License 1.0](LICENSE) covers the project's own code, tests, scripts,
documentation, artwork and original data. It permits professional use and free redistribution
subject to its terms. Contact [raph559](https://github.com/raph559) for written permission to
sell copies, distribute paid bundles or charge for access.

Earlier grants remain valid. The code released under GPL-3.0-only up to and including
[v0.6.5-rc.1](https://github.com/raph559/MS43_TUNER/tree/v0.6.5-rc.1) remains available under
[that license](LICENSES/GPL-3.0-only.txt). Those grants do not extend to later changes offered
only under the new license.

## Third-party parts

### MS4x Dev Team definitions

The definitions below retain their own terms. The restrictions on selling MS43 Tuner do not
apply to these files. Windows packages provide the editable MS43X001 ADX and XDF alongside
the executables. The APK includes them under `assets/definitions/`. The [GPLv3 text](LICENSES/GPL-3.0-only.txt)
accompanies both formats.

| File | What it is | License |
|---|---|---|
| `definitions/Siemens_MS43_MS43X001_512K_v1.0.0.xdf` | MS43X001 calibration map definition, v1.0.0 (`SHA-256` `d4311e9dff6258887370880db8ffebc517fb0f24614d32cd940ab35ed12e302e`) | GPL-3.0, as published in the MS4X project's [MS43X-Custom-Firmware](https://github.com/ms4x-net/MS43X-Custom-Firmware) repository (`MS43X001/definitions/`) |
| `definitions/Siemens_MS43_MS43X001_Logging.adx` | MS43X001 logging definition, v1.0.0 | GPL-3.0, as published in the MS4X project's [MS43X-Custom-Firmware](https://github.com/ms4x-net/MS43X-Custom-Firmware) repository (`MS43X001/definitions/`, the same content apart from line endings) |
| `definitions/Siemens_MS43_Extended_Log_v2.9_M54B22.adx` | Extended Log v2.9, M54B22 | no stated license |
| `definitions/Siemens_MS43_Extended_Log_v2.9_M54B25.adx` | Extended Log v2.9, M54B25 | no stated license |
| `definitions/Siemens_MS43_Extended_Log_v2.9_M54B30.adx` | Extended Log v2.9, M54B30 | no stated license |

The three Extended Log files come from the [MS4X wiki](https://www.ms4x.net/index.php?title=Logger_Definition_Files).
They are embedded in the application. Neither the project license nor the GPL grants rights
to these files. Confirm permission with the MS4x Dev Team before redistributing them or a build
containing them. The maintainer will remove them at MS4X's request.

### The live-tuning overlay

The overlay is not in this repository: its source is in [MS43X001_CUSTOM](https://github.com/raph559/MS43X001_CUSTOM). It is a modification of **MS43X001**, the MS4X project's custom firmware (GPL-3.0, [MS43X-Custom-Firmware](https://github.com/ms4x-net/MS43X-Custom-Firmware)), and is licensed under GPL-3.0 like it. Its build patches your own MS43X001 bin; no bin is included. MS43X001 is itself built on Siemens's MS430069 software, which is not part of this repository.

### Not included

- **Stock MS430069 map definitions (XDF)** have no stated license and are not in this repository. Get them from the MS4X project and open them in the app. `.gitignore` keeps `*.xdf` files (other than the GPL-3.0 `definitions/Siemens_MS43_MS43X001_512K_v1.0.0.xdf`) out of the repository.
- **Bins** (ECU flash images) are never committed, neither stock nor tuned, nor any bin with the overlay. `.gitignore` keeps `*.bin` and `*.bak` files out of the repository.
- **The emulator** used to test the overlay is a separate project: [MS43_EMULATOR](https://github.com/raph559/MS43_EMULATOR).

### NuGet packages

The app, the CLI and the tests use these packages, restored from nuget.org. Each package's license is the one given in its nuspec in the restored package.

**In the app and the CLI**

| Package | Version | License | Used by |
|---|---|---|---|
| System.IO.Ports | 10.0.0 | MIT | Core (serial port to the K-line cable), so the app and the CLI |
| runtime.native.System.IO.Ports and its per-platform runtime packages | 10.0.0 | MIT | dependency of System.IO.Ports |
| Avalonia | 11.3.12 | MIT | app |
| Avalonia.Desktop | 11.3.12 | MIT | app |
| Avalonia.Themes.Fluent | 11.3.12 | MIT | app |
| Avalonia.Fonts.Inter | 11.3.12 | MIT (the package); it embeds the **Inter** typeface, licensed under the SIL Open Font License 1.1 | app (fallback font) |
| Avalonia.Skia, Avalonia.Win32, Avalonia.X11, Avalonia.FreeDesktop, Avalonia.Native, Avalonia.Remote.Protocol | 11.3.12 | MIT | dependencies of Avalonia.Desktop and Avalonia |
| Avalonia.BuildServices | 11.3.2 | MIT | build-time dependency of Avalonia |
| Avalonia.Angle.Windows.Natives | 2.1.25547.20250602 | BSD 3-clause license of the ANGLE Project Authors (the LICENSE file in the package) | dependency of Avalonia.Win32 |
| SkiaSharp and SkiaSharp.NativeAssets.* | 2.88.9 | MIT | dependency of Avalonia.Skia |
| HarfBuzzSharp and HarfBuzzSharp.NativeAssets.* | 8.3.1.1 | MIT | dependency of Avalonia.Skia |
| MicroCom.Runtime | 0.11.0 | MIT | dependency of Avalonia |
| Tmds.DBus.Protocol | 0.21.3 | MIT | dependency of Avalonia.FreeDesktop |

The SkiaSharp and HarfBuzzSharp native packages contain Skia, HarfBuzz and other native libraries, each under its own license; the list and the texts are in the `THIRD-PARTY-NOTICES.txt` file inside each of those packages.

**Debug builds only**

| Package | Version | License | Notes |
|---|---|---|---|
| Avalonia.Diagnostics | 11.3.12 | MIT | Left out of Release builds by the app's project file. It brings Avalonia.Controls.ColorPicker and Avalonia.Themes.Simple (11.3.12, MIT). |

**Tests only (never shipped)**

| Package | Version | License |
|---|---|---|
| xunit, xunit.core, xunit.assert, xunit.extensibility.core, xunit.extensibility.execution | 2.5.3 | Apache-2.0 |
| xunit.runner.visualstudio | 2.5.3 | Apache-2.0 |
| xunit.analyzers | 1.4.0 | Apache-2.0 |
| xunit.abstractions | 2.0.3 | the xUnit.net license (linked from the nuspec) |
| Avalonia.Headless, Avalonia.Headless.XUnit | 11.3.12 | MIT |
| Microsoft.NET.Test.Sdk, Microsoft.CodeCoverage, Microsoft.TestPlatform.ObjectModel, Microsoft.TestPlatform.TestHost | 17.8.0 | MIT |
| coverlet.collector | 6.0.0 | MIT |
| Newtonsoft.Json | 13.0.1 | MIT |
| NuGet.Frameworks | 6.5.0 | Apache-2.0 |
| NETStandard.Library 1.6.1, Microsoft.NETCore.Platforms 1.1.0 | | Microsoft .NET Library license terms (the `dotnet_library_license.txt` file in each package) |

To see the full list for a project after a restore:

```powershell
dotnet list MS43Logger.sln package --include-transitive
```

### .NET runtime

The release builds made by `scripts/Publish-Windows.ps1` are self-contained, so they include the .NET 10 runtime, which is MIT licensed by the .NET Foundation and Contributors.

### Fonts read from Windows

The app asks for Segoe UI, Bahnschrift and Cascadia Mono, which come with Windows. They are read from the user's system and are not part of this repository or of the release builds.

## Trademarks

BMW, Siemens, TunerPro and MS4X are trademarks or names of their respective owners, as are the other product names in this repository. They are used only to say what the software works with. This project is not affiliated with or endorsed by any of them.
