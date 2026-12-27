#!/bin/sh
# Crea il pacchetto per Arch e derivate fuori dalla cartella sincronizzata; poi: sudo pacman -U <file>
set -e
cd "$(dirname "$0")"
out="${SNAPEIGHT_BUILD:-$HOME/.cache/snapeight-build}/package"
mkdir -p "$out"
BUILDDIR="$out/build" PKGDEST="$out" SRCDEST="$out" makepkg -f -C "$@"
ls -1t "$out"/snapeight-*.pkg.tar.* | head -1
