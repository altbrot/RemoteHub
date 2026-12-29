#!/usr/bin/env bash
# Baut Server und Probe-Werkzeug self-contained für den NanoPi (linux-arm).
# Aufruf: scripts/publish.sh            (Ziel über RID=... änderbar, z. B. RID=linux-x64)
#         VERSION=0.2.0 scripts/publish.sh   (Release, so in der Pipeline; sonst Version aus Directory.Build.props + Commit)
set -euo pipefail
cd "$(dirname "$0")/.."

RID="${RID:-linux-arm}"
OUT="artifacts/$RID"
rm -rf "$OUT"

# Versionskennung für die Ablage auf dem Pi (/opt/remotehub/releases/<version>)
if [ -n "${VERSION:-}" ]; then
  RELEASE="$VERSION"
  VERSION_ARGS=(-p:Version="$VERSION")
else
  BASE="$(sed -n 's:.*<Version>\(.*\)</Version>.*:\1:p' Directory.Build.props)"
  REV="$(git rev-parse --short HEAD 2>/dev/null || echo ohne-git)"
  git diff --quiet HEAD 2>/dev/null || REV="$REV-geaendert"
  RELEASE="$BASE-$REV"
  # Auch im Programm als Vorabversion (0.2.0-85affa5), damit der Hub das Release 0.2.0 als neuer erkennt
  VERSION_ARGS=(-p:Version="$RELEASE")
fi

# ReadyToRun ist im Server-Projekt gesetzt
dotnet publish src/RemoteHub.Server -c Release -r "$RID" --self-contained -o "$OUT/server" "${VERSION_ARGS[@]}"

dotnet publish tools/RemoteHub.Probe -c Release -r "$RID" --self-contained \
  -p:PublishSingleFile=true -p:PublishTrimmed=true -p:PublishReadyToRun=true -o "$OUT/probe" "${VERSION_ARGS[@]}"

# Installation und Update gehören zur Version: update.sh läuft aus /opt/remotehub/current/scripts
mkdir -p "$OUT/server/scripts"
cp -r scripts/pi/install.sh scripts/pi/update.sh scripts/pi/system "$OUT/server/scripts/"
chmod 755 "$OUT/server/scripts/"*.sh
echo "$RELEASE" > "$OUT/server/release.txt"

du -sh "$OUT"/*
echo "Version: $RELEASE"
