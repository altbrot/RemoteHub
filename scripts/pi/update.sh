#!/usr/bin/env bash
# Installiert ein Update, das der Hub heruntergeladen oder angenommen und geprüft hat. Läuft als root, gestartet von
# remotehub-update.path, sobald der Hub /run/remotehub/update anlegt (der Dienst selbst darf das nicht).
#
# Läuft aus der installierten Version (/opt/remotehub/current/scripts), nicht aus dem Paket: Prüfen und Zurückrollen
# übernimmt Code, dem der Pi schon vertraut. Ablauf:
#   1. Paket in ein Verzeichnis von root kopieren (der Dienst darf /var/lib/remotehub/updates ändern, also nur die
#      Kopie prüfen und entpacken), Signatur des Manifests und Prüfsumme des Inhalts prüfen
#   2. Dienst stoppen, Datenbank sichern (die neue Version migriert sie womöglich)
#   3. install.sh der neuen Version ausführen; es stellt /opt/remotehub/current um und wartet, bis der Hub antwortet
#   4. Antwortet er nicht: Datenbank zurück, vorige Version wieder installieren
# Ergebnis in /var/lib/remotehub-update/result.json (zeigt die Oberfläche), Ausgaben: journalctl -u remotehub-update
set -euo pipefail

APP="${REMOTEHUB_APP:-/opt/remotehub}"
DATA="${REMOTEHUB_DATA:-/var/lib/remotehub}"
STATE="${REMOTEHUB_UPDATE_STATE:-/var/lib/remotehub-update}"
REQUEST="${REMOTEHUB_UPDATE_REQUEST:-/run/remotehub/update}"
PACKAGE="$DATA/updates/update.tar"
KEY="$(cd "$(dirname "$(readlink -f "$0")")" && pwd)/system/update-key.pem"
VERSION=""
WORK=""

# Zuerst, sonst startet die Path-Unit das Skript nach dem Ende gleich wieder
rm -f "$REQUEST"
mkdir -p "$STATE"
chmod 755 "$STATE"

# Zustand Version Meldung → result.json (gehört root, der Dienst kann es nur lesen)
result() {
  local message="${3//[\"\\]/}"
  message="${message//$'\n'/ }"
  printf '{"status":"%s","version":"%s","message":"%s","time":"%s"}\n' "$1" "$2" "$message" "$(date -Iseconds)" \
    > "$STATE/result.json.neu"
  mv -f "$STATE/result.json.neu" "$STATE/result.json"
}

cleanup() {
  if [ -n "$WORK" ]; then
    rm -rf "$WORK"
  fi
  rm -f "$PACKAGE"
}
trap cleanup EXIT

fail() {
  echo "Update abgebrochen: $*" >&2
  result failed "$VERSION" "$*"
  exit 1
}

# Feld aus manifest.json (von package.sh, ein Feld pro Zeile, signiert)
field() {
  { grep -o "\"$1\"[[:space:]]*:[[:space:]]*\"[^\"]*\"" "$WORK/manifest.json" || true; } | head -n 1 | sed 's/.*"\([^"]*\)"$/\1/'
}

echo "== Paket prüfen"
[ -f "$PACKAGE" ] && [ ! -L "$PACKAGE" ] || fail "Kein Paket in $PACKAGE"
WORK="$(mktemp -d "$APP/update.XXXXXX")"
tar -xf "$PACKAGE" -C "$WORK" --no-same-owner --no-same-permissions manifest.json manifest.json.sig remotehub.tar.gz \
  || fail "Das Paket ist unvollständig"
for file in manifest.json manifest.json.sig remotehub.tar.gz; do
  [ -f "$WORK/$file" ] && [ ! -L "$WORK/$file" ] || fail "Das Paket ist unvollständig ($file)"
done
openssl dgst -sha256 -verify "$KEY" -signature "$WORK/manifest.json.sig" "$WORK/manifest.json" >/dev/null \
  || fail "Die Signatur des Pakets ist ungültig"
[ "$(field format)" = remotehub-update ] || fail "Unbekanntes Paketformat"
candidate="$(field version)"
[[ "$candidate" =~ ^[0-9][0-9A-Za-z.+-]{0,63}$ ]] || fail "Ungültige Version im Paket"
VERSION="$candidate"
case "$(uname -m)" in
  armv7l) rid=linux-arm ;;
  aarch64) rid=linux-arm64 ;;
  x86_64) rid=linux-x64 ;;
  *) rid="" ;;
esac
[ -z "$rid" ] || [ "$(field rid)" = "$rid" ] || fail "Das Paket ist für $(field rid), der Pi braucht $rid"
[ "$(sha256sum "$WORK/remotehub.tar.gz" | cut -d' ' -f1)" = "$(field sha256)" ] || fail "Die Prüfsumme stimmt nicht"

mkdir "$WORK/app"
tar -xzf "$WORK/remotehub.tar.gz" -C "$WORK/app" --no-same-owner || fail "Das Paket lässt sich nicht entpacken"
[ "$(cat "$WORK/app/release.txt" 2>/dev/null)" = "$VERSION" ] || fail "release.txt passt nicht zur Version $VERSION"
[ -f "$WORK/app/RemoteHub.Server" ] && [ -f "$WORK/app/scripts/install.sh" ] \
  || fail "Das Paket ist unvollständig (RemoteHub.Server oder install.sh fehlt)"

PREV="$(readlink -f "$APP/current")"
PREV_VERSION="$(basename "$PREV")"
[ "$PREV_VERSION" != "$VERSION" ] || fail "Version $VERSION läuft schon"

echo "== Update von $PREV_VERSION auf $VERSION"
result installing "$VERSION" "Update von $PREV_VERSION auf $VERSION"
systemctl stop remotehub
rm -rf "$STATE/db"
mkdir -m 700 "$STATE/db"
for file in remotehub.db remotehub.db-wal remotehub.db-shm; do
  if [ -f "$DATA/$file" ]; then
    cp -a "$DATA/$file" "$STATE/db/"
  fi
done

if bash "$WORK/app/scripts/install.sh" --update "$WORK/app"; then
  result ok "$VERSION" "Update von $PREV_VERSION auf $VERSION installiert"
  echo "== Update auf $VERSION fertig"
  exit 0
fi

echo "== Die neue Version läuft nicht, zurück auf $PREV_VERSION" >&2
systemctl stop remotehub || true
for file in remotehub.db remotehub.db-wal remotehub.db-shm; do
  rm -f "$DATA/$file"
done
cp -a "$STATE/db/." "$DATA/"
ln -sfn "releases/$PREV_VERSION" "$APP/current.neu"
mv -T "$APP/current.neu" "$APP/current"
if [ -f "$PREV/scripts/install.sh" ]; then
  # Stellt auch Units und Regeln der vorigen Version wieder her und wartet, bis der Hub antwortet
  bash "$PREV/scripts/install.sh" --update "$PREV" || true
else
  systemctl daemon-reload
  systemctl start remotehub || true
fi
if [ -d "$APP/releases/$VERSION" ] && [ "$(readlink -f "$APP/releases/$VERSION")" != "$PREV" ]; then
  rm -rf "$APP/releases/$VERSION"
fi
result rolled-back "$VERSION" "Version $VERSION ist nicht gestartet, zurück auf $PREV_VERSION. Log: journalctl -u remotehub-update"
exit 1
