#!/usr/bin/env bash
# Baut U-Boot für den NanoPi NEO Air mit eMMC-Unterstützung.
#
# Hintergrund: Die nanopi_neo_air_defconfig setzt CONFIG_MMC_SUNXI_SLOT_EXTRA nicht. Ohne diesen
# Eintrag initialisiert U-Boot nur die SD-Karte (MMC0) und kann nicht vom eMMC (MMC2) starten.
# Andere H3-Boards mit eMMC (NanoPi M1 Plus, Orange Pi Plus) setzen ihn auf 2.
# Sonst entspricht der Build dem von Armbian: U-Boot v2026.07, Armbian hat für dieses Board keine Patches.
#
# Voraussetzungen (WSL/Ubuntu):
#   sudo apt install gcc-arm-linux-gnueabihf bison flex swig libgnutls28-dev uuid-dev python3-pyelftools
#
# Aufruf: scripts/build-uboot.sh        Ergebnis: artifacts/u-boot/u-boot-sunxi-with-spl.bin
set -euo pipefail
cd "$(dirname "$0")/.."

missing=()
for tool in arm-linux-gnueabihf-gcc bison flex swig; do
  command -v "$tool" >/dev/null || missing+=("$tool")
done
if [ ${#missing[@]} -gt 0 ]; then
  echo "Es fehlen: ${missing[*]}" >&2
  echo "Installieren: sudo apt install gcc-arm-linux-gnueabihf bison flex swig libgnutls28-dev uuid-dev python3-pyelftools" >&2
  exit 1
fi

VERSION="${UBOOT_VERSION:-v2026.07}"
# Im Linux-Dateisystem bauen: die Quellen enthalten Symlinks, und /mnt/c ist langsam
SRC="${XDG_CACHE_HOME:-$HOME/.cache}/remotehub/u-boot-$VERSION"
OUT="artifacts/u-boot"
MAKE=(make -C "$SRC" CROSS_COMPILE=arm-linux-gnueabihf-)

if [ ! -d "$SRC/.git" ]; then
  git clone --depth 1 --branch "$VERSION" https://github.com/u-boot/u-boot.git "$SRC"
fi

"${MAKE[@]}" nanopi_neo_air_defconfig
echo "CONFIG_MMC_SUNXI_SLOT_EXTRA=2" >> "$SRC/.config"
"${MAKE[@]}" olddefconfig
grep -q '^CONFIG_MMC_SUNXI_SLOT_EXTRA=2$' "$SRC/.config" || { echo "SLOT_EXTRA nicht übernommen" >&2; exit 1; }

"${MAKE[@]}" -j"$(nproc)"

mkdir -p "$OUT"
cp "$SRC/u-boot-sunxi-with-spl.bin" "$OUT/"
ls -la "$OUT/u-boot-sunxi-with-spl.bin"
