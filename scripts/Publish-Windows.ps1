param(
    [string]$Runtime = "win-x64",
    [string]$Configuration = "Release"
)

$ErrorActionPreference = "Stop"

$repoRoot = Split-Path -Parent $PSScriptRoot
$desktopOut = Join-Path $repoRoot "artifacts\publish\$Runtime\desktop"
$cliOut = Join-Path $repoRoot "artifacts\publish\$Runtime\cli"

$xdf = Join-Path $repoRoot "definitions\Siemens_MS43_MS43X001_512K_v1.0.0.xdf"
if (-not (Test-Path $xdf)) { throw "Missing bundled definition: $xdf" }

if (Test-Path $desktopOut) { Remove-Item -LiteralPath $desktopOut -Recurse -Force }
if (Test-Path $cliOut) { Remove-Item -LiteralPath $cliOut -Recurse -Force }

Write-Host "Publishing Avalonia desktop app to $desktopOut"
dotnet publish (Join-Path $repoRoot "src\MS43Logger.AvaloniaApp\MS43Logger.AvaloniaApp.csproj") `
    -c $Configuration `
    -r $Runtime `
    --self-contained true `
    /p:DebugType=none `
    /p:PublishSingleFile=true `
    /p:IncludeNativeLibrariesForSelfExtract=true `
    /p:EnableCompressionInSingleFile=true `
    /p:PublishDir="$desktopOut\"

Write-Host "Publishing CLI to $cliOut"
dotnet publish (Join-Path $repoRoot "src\MS43Logger.Cli\MS43Logger.Cli.csproj") `
    -c $Configuration `
    -r $Runtime `
    --self-contained true `
    /p:DebugType=none `
    /p:PublishSingleFile=true `
    /p:PublishDir="$cliOut\"

foreach ($dir in $desktopOut, $cliOut) {
    Remove-Item (Join-Path $dir "*.pdb") -Force -ErrorAction SilentlyContinue
    foreach ($file in 'LICENSE', 'NOTICE.md', 'LICENSES\GPL-3.0-only.txt', 'Siemens_MS43_MS43X001_Logging.adx', (Split-Path -Leaf $xdf)) {
        if (-not (Test-Path -LiteralPath (Join-Path $dir $file) -PathType Leaf)) { throw "Missing $file in $dir" }
    }
}

Write-Host ""
Write-Host "Desktop app:"
Write-Host "  $desktopOut"
Write-Host "CLI:"
Write-Host "  $cliOut"
