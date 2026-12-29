#!/usr/bin/env bash
# Kopiert den Build nach ~/remotehub auf dem Pi und installiert ihn auf Wunsch als Dienst.
# Aufruf: scripts/deploy.sh <ssh-ziel> [--install]      z. B. scripts/deploy.sh benutzer@nanopi --install
set -euo pipefail
cd "$(dirname "$0")/.."

TARGET="${1:?Aufruf: scripts/deploy.sh <ssh-ziel> [--install]}"
INSTALL="${2:-}"
RID="${RID:-linux-arm}"
SRC="artifacts/$RID"
[ -d "$SRC/server" ] || { echo "Kein Build gefunden, zuerst scripts/publish.sh ausführen." >&2; exit 1; }

# Ohne rsync, damit es auf einem frischen Armbian-Minimal funktioniert
ssh "$TARGET" 'mkdir -p ~/remotehub && rm -rf ~/remotehub/server ~/remotehub/probe ~/remotehub/scripts ~/remotehub/hardware'
tar -czf - -C "$SRC" server probe -C "$PWD/scripts" pi -C "$PWD" hardware \
  | ssh "$TARGET" 'tar -C ~/remotehub -xzf - && mv ~/remotehub/pi ~/remotehub/scripts && chmod +x ~/remotehub/scripts/*.sh'

if [ "$INSTALL" = "--install" ]; then
  # -t: sudo fragt nach dem Passwort
  ssh -t "$TARGET" 'sudo ~/remotehub/scripts/install.sh'
else
  echo "Kopiert. Als Dienst installieren: ssh -t $TARGET sudo ~/remotehub/scripts/install.sh"
fi
