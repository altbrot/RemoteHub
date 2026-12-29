#!/usr/bin/env bash
# Packt den Build von scripts/publish.sh als signiertes Update-Paket (Oberfläche des Hubs: System → Update).
# Aufruf: scripts/package.sh                 (nach VERSION=0.2.0 scripts/publish.sh)
# Schlüssel: UPDATE_SIGNING_KEY (Inhalt als PEM, so in der Pipeline) oder UPDATE_SIGNING_KEY_FILE (Pfad),
#            sonst ~/.remotehub/update-signing-key.pem. Er muss zu scripts/pi/system/update-key.pem passen.
#
# Aufbau (tar, in dieser Reihenfolge):
#   manifest.json       Format, Version, Plattform, SHA-256 und Größe von remotehub.tar.gz
#   manifest.json.sig   ECDSA P-256 / SHA-256 über manifest.json (openssl dgst -sign, DER)
#   remotehub.tar.gz    Inhalt von /opt/remotehub/releases/<version>
set -euo pipefail
cd "$(dirname "$0")/.."

RID="${RID:-linux-arm}"
SRC="artifacts/$RID/server"
OUT="artifacts/release"
[ -f "$SRC/RemoteHub.Server" ] && [ -f "$SRC/scripts/update.sh" ] \
  || { echo "Kein Build in $SRC, zuerst scripts/publish.sh ausführen." >&2; exit 1; }
VERSION="$(cat "$SRC/release.txt")"
[[ "$VERSION" =~ ^[0-9][0-9A-Za-z.+-]{0,63}$ ]] || { echo "Ungültige Version in release.txt: $VERSION" >&2; exit 1; }

WORK="$(mktemp -d)"
trap 'rm -rf "$WORK"' EXIT
KEY="$WORK/key.pem"
(
  umask 077
  if [ -n "${UPDATE_SIGNING_KEY:-}" ]; then
    printf '%s\n' "$UPDATE_SIGNING_KEY" > "$KEY"
  else
    cp "${UPDATE_SIGNING_KEY_FILE:-$HOME/.remotehub/update-signing-key.pem}" "$KEY"
  fi
)
# Ein fremder Schlüssel ergäbe Pakete, die jeder Hub ablehnt
openssl pkey -in "$KEY" -pubout | cmp -s - scripts/pi/system/update-key.pem \
  || { echo "Der Schlüssel passt nicht zu scripts/pi/system/update-key.pem" >&2; exit 1; }

tar --owner=0 --group=0 --numeric-owner -C "$SRC" -cf - . | gzip -9 > "$WORK/remotehub.tar.gz"
SIZE="$(stat -c %s "$WORK/remotehub.tar.gz")"
SHA="$(sha256sum "$WORK/remotehub.tar.gz" | cut -d' ' -f1)"
# Ein Feld pro Zeile: update.sh liest es ohne JSON-Werkzeug
cat > "$WORK/manifest.json" <<EOF
{
  "format": "remotehub-update",
  "version": "$VERSION",
  "rid": "$RID",
  "sha256": "$SHA",
  "size": $SIZE,
  "created": "$(date -u +%Y-%m-%dT%H:%M:%SZ)"
}
EOF
openssl dgst -sha256 -sign "$KEY" -out "$WORK/manifest.json.sig" "$WORK/manifest.json"

mkdir -p "$OUT"
FILE="$OUT/remotehub-$VERSION-$RID.tar"
tar --owner=0 --group=0 --numeric-owner -C "$WORK" -cf "$FILE" manifest.json manifest.json.sig remotehub.tar.gz
echo "Paket: $FILE ($(du -h "$FILE" | cut -f1))"
