#!/usr/bin/env bash
# Misst auf dem Pi Startzeit und Speicherbedarf des Servers (Phase 0).
# Aufruf: ~/remotehub/scripts/measure.sh [port]
# Zweimal laufen lassen: der erste Start ist "kalt" (Dateien noch nicht im Cache).

# Auch bei Aufruf mit "sh measure.sh" unter bash laufen (pipefail, read -t)
if [ -z "${BASH_VERSION:-}" ]; then
  exec bash "$0" "$@"
fi

set -euo pipefail
trap 'echo "Abbruch in Zeile $LINENO: $BASH_COMMAND" >&2' ERR
# Punkt als Dezimaltrenner, sonst rechnet awk mit den curl-Zeiten falsch
export LC_ALL=C

DIR="$(cd "$(dirname "$0")/.." && pwd)"
PORT="${1:-8080}"
BASE="http://127.0.0.1:$PORT"
LOG="$DIR/measure-$(date +%Y%m%d-%H%M%S).log"

command -v curl >/dev/null || { echo "curl fehlt: sudo apt install curl" >&2; exit 1; }

rss_mb() { awk '/VmRSS/ { printf "%.1f", $2 / 1024 }' "/proc/$1/status"; }
now_ms() { echo $(( $(date +%s%N) / 1000000 )); }

if curl -fs "$BASE/api/health" >/dev/null 2>&1; then
  echo "Auf Port $PORT läuft schon ein Server, vermutlich von einem früheren Lauf." >&2
  echo "Beenden mit: pkill -f RemoteHub.Server" >&2
  exit 1
fi

echo "== System vor dem Start"
free -m
echo

start=$(now_ms)
"$DIR/server/RemoteHub.Server" --urls "http://0.0.0.0:$PORT" >"$LOG" 2>&1 &
pid=$!
trap 'kill "$pid" 2>/dev/null || true' EXIT

until curl -fs "$BASE/api/health" >/dev/null 2>&1; do
  if ! kill -0 "$pid" 2>/dev/null; then
    echo "Server ist abgestürzt. Letzte Zeilen aus $LOG:" >&2
    tail -n 20 "$LOG" >&2
    exit 1
  fi
  sleep 0.1
done
echo "== Server"
echo "Erste Antwort nach:      $(( $(now_ms) - start )) ms"
echo "RSS direkt danach:       $(rss_mb "$pid") MB"

curl -fsS "$BASE/" >/dev/null || echo "Warnung: Startseite liefert einen Fehler" >&2
sleep 30
echo "RSS nach 30 s Leerlauf:  $(rss_mb "$pid") MB"

# Ein curl-Prozess für alle Anfragen: misst den Server, nicht den Start von curl
requests=()
for _ in $(seq 1 200); do requests+=("$BASE/api/diag" -o /dev/null); done
t0=$(now_ms)
times=$(curl -s -w '%{http_code} %{time_total}\n' "${requests[@]}")
echo "200 × /api/diag:         $(( $(now_ms) - t0 )) ms gesamt, $(echo "$times" | awk '
  $1 != 200 { failed++ }
  { sum += $2; if ($2 > max) max = $2 }
  END { printf "Ø %.1f ms, max %.1f ms, %d fehlgeschlagen", sum / NR * 1000, max * 1000, failed }')"
echo "RSS danach:              $(rss_mb "$pid") MB"

echo
echo "== Oberfläche"
echo "Jetzt am Handy öffnen: http://$(hostname -I 2>/dev/null | awk '{ print $1 }'):$PORT"
if [ -r /dev/tty ] && { : < /dev/tty; } 2>/dev/null; then
  echo "Die Diagnoseseite zeigt die Ladezeit. Enter beendet die Messung."
  # Vorher getippte Eingaben verwerfen, sonst endet die Schleife sofort
  while read -r -t 0.1 _ < /dev/tty; do :; done
  until read -r -t 5 _ < /dev/tty; do
    echo "RSS: $(rss_mb "$pid") MB"
  done
else
  echo "Kein Terminal (z. B. ssh ohne -t): messe 2 Minuten weiter."
  for _ in $(seq 1 24); do
    sleep 5
    echo "RSS: $(rss_mb "$pid") MB"
  done
fi

echo "== System am Ende"
free -m
echo "Server-Log: $LOG"
