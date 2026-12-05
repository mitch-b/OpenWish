#!/usr/bin/env bash
# Regenerates OpenWish raster icons from the SVG sources in
# src/OpenWish.Web/wwwroot/icons/app. Uses local rsvg-convert and ImageMagick
# when available; otherwise runs them in a disposable Alpine container.
set -euo pipefail

repository_root="$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)"
wwwroot="$repository_root/src/OpenWish.Web/wwwroot"

if [[ "${1:-}" != "--inside" ]] && ! { command -v rsvg-convert && command -v magick && command -v python3; } >/dev/null 2>&1; then
  exec docker run --rm -e HOST_OWNER="$(id -u):$(id -g)" \
    -v "$repository_root:/repo" -w /repo alpine:3.20 \
    sh -c 'apk add -q --no-cache bash python3 rsvg-convert imagemagick >/dev/null && bash scripts/generate-icons.sh --inside'
fi

cd "$wwwroot"
mark=icons/app/openwish-app.svg
tile=icons/app/openwish-maskable.svg
work="$(mktemp -d)"
trap 'rm -rf "$work"' EXIT

render() { rsvg-convert --width "$2" --height "$2" --output "$3" "$1"; }

# Transparent "any" icons and favicons use the edge-to-edge gift mark.
render "$mark" 192 icons/app/openwish-192.png
render "$mark" 512 icons/app/openwish-512.png
render "$mark" 32 favicon.png

# Maskable and Apple touch icons need an opaque, full-bleed tile.
render "$tile" 512 icons/app/openwish-maskable-512.png
render "$tile" 180 "$work/apple.png"
magick "$work/apple.png" -background "#5b4dcc" -alpha remove -alpha off icons/app/apple-touch-icon.png

for size in 16 32 48 96 192; do
  render "$mark" "$size" "$work/favicon-$size.png"
done
# Pack PNG-compressed entries so the multi-size ICO stays small.
python3 - "$work" <<'PY'
import struct, sys
sizes = [16, 32, 48, 96, 192]
images = [open(f"{sys.argv[1]}/favicon-{size}.png", "rb").read() for size in sizes]
header = struct.pack("<HHH", 0, 1, len(images))
offset = len(header) + 16 * len(images)
entries = b""
for size, data in zip(sizes, images):
    entries += struct.pack("<BBBBHHII", size % 256, size % 256, 0, 0, 1, 32, len(data), offset)
    offset += len(data)
open("favicon.ico", "wb").write(header + entries + b"".join(images))
PY

cp "$mark" images/openwish-color.svg

if [[ -n "${HOST_OWNER:-}" ]]; then
  chown "$HOST_OWNER" favicon.ico favicon.png images/openwish-color.svg icons/app/*.png
fi
