#!/usr/bin/env bash
# Unpacks the archives publish-linux.sh made, runs the command line and starts the desktop app on a virtual screen.
# Usage: scripts/check-linux.sh VERSION [RUNTIME]. Needs Linux and xvfb-run.
set -euo pipefail

version=${1:?Usage: scripts/check-linux.sh VERSION [RUNTIME]}
runtime=${2:-linux-x64}
cd "$(dirname "$0")/.."
work=$(mktemp -d)
trap 'rm -rf "$work"' EXIT
mkdir "$work/home"
tar -xzf "artifacts/MS43Tuner-$version-$runtime.tar.gz" -C "$work"
tar -xzf "artifacts/MS43Tuner-CLI-$version-$runtime.tar.gz" -C "$work"

"$work/MS43Tuner-CLI-$version-$runtime/MS43Logger.Cli" --variant ms43x --list-channels > "$work/channels.txt"
grep '^AFTARGET ' "$work/channels.txt" > /dev/null
echo "The command line runs."

# The app stays open until it is stopped, so any other end is a failed start.
status=0
HOME="$work/home" timeout -k 5 12 xvfb-run -a "$work/MS43Tuner-$version-$runtime/MS43Tuner" || status=$?
[ "$status" -eq 124 ] || { echo "The desktop app ended with $status instead of staying open." >&2; exit 1; }
echo "The desktop app starts and stays open."
