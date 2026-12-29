#!/usr/bin/env bash
# Installiert oder aktualisiert RemoteHub als systemd-Dienst. Läuft auf dem Pi.
# Aufruf: sudo ~/remotehub/scripts/install.sh            (Build, den scripts/deploy.sh nach ~/remotehub/server kopiert)
#         install.sh --update <verzeichnis>                (von update.sh als root: Update aus der Oberfläche,
#                                                           auch zum Zurückrollen auf die vorige Version)
#
# Ablage:  /opt/remotehub/releases/<version>   installierte Versionen (die letzten drei bleiben), mit scripts/
#          /opt/remotehub/current              Verweis auf die aktive Version
#          /var/lib/remotehub                  Datenbank und Sicherungen
#          /var/lib/remotehub-update           Ergebnis des letzten Updates, Datenbank von davor (nur root schreibt)
set -euo pipefail
trap 'echo "Abbruch in Zeile $LINENO: $BASH_COMMAND" >&2' ERR

if [ "$(id -u)" -ne 0 ]; then
  echo "Bitte mit sudo aufrufen: sudo $0" >&2
  exit 1
fi
command -v curl >/dev/null || { echo "curl fehlt: sudo apt install curl" >&2; exit 1; }

MODE=install
SRC=""
if [ "${1:-}" = "--update" ]; then
  MODE=update
  SRC="${2:?--update braucht das Verzeichnis der Version}"
fi
SCRIPTS="$(cd "$(dirname "$0")" && pwd)"
SYSTEM="$SCRIPTS/system"
if [ -z "$SRC" ]; then
  # ~/remotehub/{scripts,server} von deploy.sh, sonst liegt das Skript in der Version selbst (<version>/scripts)
  if [ -f "$SCRIPTS/../server/RemoteHub.Server" ]; then
    SRC="$SCRIPTS/../server"
  else
    SRC="$SCRIPTS/.."
  fi
fi
SRC="$(cd "$SRC" && pwd)"
APP=/opt/remotehub
SERVICE_USER=remotehub
KEEP=3

if [ ! -f "$SRC/RemoteHub.Server" ]; then
  echo "Kein Build in $SRC. Zuerst am Entwicklungsrechner scripts/publish.sh und scripts/deploy.sh ausführen." >&2
  exit 1
fi
VERSION="$(cat "$SRC/release.txt" 2>/dev/null || date +%Y%m%d-%H%M%S)"
RELEASE="$APP/releases/$VERSION"

echo "== Benutzer $SERVICE_USER"
if ! id "$SERVICE_USER" >/dev/null 2>&1; then
  useradd --system --user-group --home-dir /var/lib/remotehub --no-create-home \
    --shell /usr/sbin/nologin "$SERVICE_USER"
fi
# input: Fernbedienungen (evdev), bluetooth: Pairing über BlueZ (falls installiert)
for group in input bluetooth; do
  if getent group "$group" >/dev/null; then
    usermod -aG "$group" "$SERVICE_USER"
  fi
done
# Der Admin-Benutzer bleibt in der Gruppe remotehub, damit er IR weiter ohne sudo testen kann (ab der nächsten Anmeldung)
if [ -n "${SUDO_USER:-}" ] && [ "$SUDO_USER" != root ]; then
  usermod -aG "$SERVICE_USER" "$SUDO_USER"
fi

echo "== Version $VERSION"
mkdir -p "$APP/releases"
if [ "$SRC" = "$(readlink -f "$RELEASE" 2>/dev/null || true)" ]; then
  # Zurückrollen: Die Version liegt schon in releases
  systemctl stop remotehub 2>/dev/null || true
else
  rm -rf "$RELEASE.neu"
  cp -a "$SRC" "$RELEASE.neu"
  chown -R root:root "$RELEASE.neu"
  chmod -R go-w "$RELEASE.neu"
  if [ -d "$RELEASE.neu/scripts" ]; then
    chmod 755 "$RELEASE.neu/scripts/"*.sh
  fi

  systemctl stop remotehub 2>/dev/null || true
  rm -rf "$RELEASE"
  mv "$RELEASE.neu" "$RELEASE"
fi
# Verweis atomar umstellen
ln -sfn "releases/$VERSION" "$APP/current.neu"
mv -T "$APP/current.neu" "$APP/current"

echo "== Bluetooth"
# Die Bluetooth-Tastatur ist ein klassisches HID-Gerät (BR/EDR): klassisches Bluetooth an (ControllerMode dual,
# frühere Versionen hatten le gesetzt), Geräteklasse Tastatur (sonst listet Android TV sie nicht als Zubehör) und
# BlueZ-Plugin „input“ aus, weil es die HID-Kanäle PSM 17/19 belegt. Das Plugin „hog“ (BLE-Fernbedienungen) bleibt.
install -m 644 "$SYSTEM/remotehub-dbus.conf" /etc/dbus-1/system.d/remotehub.conf
MAINCONF=/etc/bluetooth/main.conf
if [ -f "$MAINCONF" ]; then
  bt_changed=0
  # Setzt „Schlüssel = Wert“ in [General]; ersetzt eine vorhandene, auch auskommentierte Zeile
  set_bt_option() {
    if ! grep -qE "^$1 *= *$2 *\$" "$MAINCONF"; then
      [ -f "$MAINCONF.vor-remotehub" ] || cp -a "$MAINCONF" "$MAINCONF.vor-remotehub"
      if grep -qE "^#? *$1 *=" "$MAINCONF"; then
        sed -i -E "0,/^#? *$1 *=.*/s//$1 = $2/" "$MAINCONF"
      else
        sed -i "/^\[General\]/a $1 = $2" "$MAINCONF"
      fi
      bt_changed=1
    fi
  }
  set_bt_option ControllerMode dual
  set_bt_option Class 0x000540
  # Ein Gerät, das die Kopplung vergessen hat, darf erneut koppeln; der Hub erlaubt es nur im Kopplungsmodus (Agent)
  set_bt_option JustWorksRepairing confirm

  BLUETOOTHD=$(systemctl show -p ExecStart bluetooth 2>/dev/null | sed -n 's/.*path=\([^ ;]*\).*/\1/p' | head -n 1)
  if [ -z "$BLUETOOTHD" ]; then
    for candidate in /usr/libexec/bluetooth/bluetoothd /usr/lib/bluetooth/bluetoothd; do
      if [ -x "$candidate" ]; then
        BLUETOOTHD=$candidate
        break
      fi
    done
  fi
  DROPIN=/etc/systemd/system/bluetooth.service.d/remotehub.conf
  if [ -n "$BLUETOOTHD" ]; then
    dropin_content="# RemoteHub: Plugin input aus, die Bluetooth-Tastatur braucht PSM 17/19 (scripts/pi/install.sh)
[Service]
ExecStart=
ExecStart=$BLUETOOTHD --noplugin=input"
    if [ "$(cat "$DROPIN" 2>/dev/null)" != "$dropin_content" ]; then
      mkdir -p "$(dirname "$DROPIN")"
      printf '%s\n' "$dropin_content" > "$DROPIN"
      systemctl daemon-reload
      bt_changed=1
    fi
  else
    echo "Hinweis: bluetoothd nicht gefunden, Plugin input nicht abgeschaltet" >&2
  fi

  if [ "$bt_changed" -eq 1 ]; then
    systemctl restart bluetooth 2>/dev/null || true
    echo "Bluetooth für die Tastatur eingerichtet (klassisches Bluetooth, Klasse Tastatur, Plugin input aus)."
    echo "Sicherung der alten Einstellungen: $MAINCONF.vor-remotehub"
  fi
else
  echo "Hinweis: BlueZ fehlt (sudo apt install bluez), ohne geht die Bluetooth-Tastatur nicht"
fi

echo "== systemd und udev"
install -m 644 "$SYSTEM/remotehub.service" /etc/systemd/system/remotehub.service
# Neustart des Pi über den Taster: Der Hub legt /run/remotehub/reboot an, die Path-Unit startet neu
install -m 644 "$SYSTEM/remotehub-reboot.path" /etc/systemd/system/remotehub-reboot.path
install -m 644 "$SYSTEM/remotehub-reboot.service" /etc/systemd/system/remotehub-reboot.service
# Update aus der Oberfläche: Der Hub legt /run/remotehub/update an, update.sh installiert als root
install -m 644 "$SYSTEM/remotehub-update.path" /etc/systemd/system/remotehub-update.path
install -m 644 "$SYSTEM/remotehub-update.service" /etc/systemd/system/remotehub-update.service
install -d -m 755 /var/lib/remotehub-update
install -m 644 "$SYSTEM/90-remotehub.rules" /etc/udev/rules.d/90-remotehub.rules
# Frühere Versionen hießen 70-…; dort setzte sich 80-debian-compat.rules (Gruppe video) durch
rm -f /etc/udev/rules.d/70-remotehub.rules
udevadm control --reload
udevadm trigger --subsystem-match=lirc
udevadm trigger --subsystem-match=rc
udevadm trigger --subsystem-match=hidraw
udevadm trigger --subsystem-match=gpio
systemctl daemon-reload
systemctl enable --quiet --now remotehub-reboot.path
systemctl enable --quiet --now remotehub-update.path
command -v openssl >/dev/null || echo "Hinweis: openssl fehlt (sudo apt install openssl), ohne gehen keine Updates aus der Oberfläche" >&2
systemctl enable --quiet remotehub
systemctl start remotehub

echo "== Warten auf den Dienst"
healthy=0
# Nach einem Update migriert die neue Version womöglich die Datenbank, das dauert länger
wait_seconds=60
if [ "$MODE" = update ]; then
  wait_seconds=120
fi
for _ in $(seq 1 "$wait_seconds"); do
  if curl -fs http://127.0.0.1/api/health >/dev/null 2>&1; then
    healthy=1
    break
  fi
  sleep 1
done
if [ "$healthy" -ne 1 ]; then
  echo "Der Dienst antwortet nicht. Letzte Log-Zeilen:" >&2
  journalctl -u remotehub -n 30 --no-pager >&2
  exit 1
fi

# Ältere Versionen entfernen, die aktive nie
current="$(readlink -f "$APP/current")"
ls -1dt "$APP"/releases/*/ | tail -n +$((KEEP + 1)) | while read -r old; do
  old="$(readlink -f "$old")"
  if [ "$old" != "$current" ]; then
    rm -rf "$old"
    echo "Alte Version entfernt: $old"
  fi
done

echo
echo "RemoteHub $VERSION läuft: http://$(hostname)/"
echo "Status: systemctl status remotehub    Log: journalctl -u remotehub -f"
