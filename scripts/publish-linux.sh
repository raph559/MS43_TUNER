#!/usr/bin/env bash
# Publishes the desktop app and the command line for Linux and packs each as a tar.gz in artifacts/.
# Usage: scripts/publish-linux.sh VERSION [RUNTIME], for example scripts/publish-linux.sh v0.7.0 linux-x64.
# Runs on Linux and in Git Bash on Windows: the archive sets the file modes itself.
set -euo pipefail

version=${1:?Usage: scripts/publish-linux.sh VERSION [RUNTIME]}
runtime=${2:-linux-x64}
cd "$(dirname "$0")/.."
publish=artifacts/publish/$runtime

pack() {
    local project=$1 program=$2 name=$3
    local folder=$publish/$name
    rm -rf "$folder"
    dotnet publish "$project" -c Release -r "$runtime" --self-contained true \
        -p:DebugType=none -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -p:EnableCompressionInSingleFile=true \
        -p:PublishDir="$PWD/$folder/"

    local file
    for file in "$program" LICENSE NOTICE.md LICENSES/GPL-3.0-only.txt Siemens_MS43_MS43X001_Logging.adx Siemens_MS43_MS43X001_512K_v1.0.0.xdf; do
        [ -f "$folder/$file" ] || { echo "Missing $file in $folder" >&2; exit 1; }
    done

    # The program is executable and the rest is not, whatever the file system it was published on.
    local archive=artifacts/$name.tar
    rm -f "$archive" "$archive.gz"
    tar --owner=0 --group=0 --numeric-owner --mode=755 -C "$publish" -cf "$archive" "$name/$program"
    tar --owner=0 --group=0 --numeric-owner --mode=u=rwX,go=rX --exclude="$name/$program" -C "$publish" -rf "$archive" "$name"
    gzip -9 "$archive"
    echo "$archive.gz"
}

pack src/MS43Logger.AvaloniaApp/MS43Logger.AvaloniaApp.csproj MS43Tuner "MS43Tuner-$version-$runtime"
pack src/MS43Logger.Cli/MS43Logger.Cli.csproj MS43Logger.Cli "MS43Tuner-CLI-$version-$runtime"
