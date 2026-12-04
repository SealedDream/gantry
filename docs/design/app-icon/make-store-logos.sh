#!/bin/sh
# Regenerate the MSIX / Microsoft Store logos in apps/windows/msix/Images from the same masters as the .ico files
# (make-windows-icons.sh). Tiles carry the full glyph with padding; the 16 and 24 px app-list icons use the
# pixel-aligned glyphs. altform-unplated (dark taskbar/Start) takes the -dark master, altform-lightunplated the light one.
set -eu
here=$(cd "$(dirname "$0")" && pwd)
out="$here/../../../apps/windows/msix/Images"
mkdir -p "$out"
r() { swift "$here/render-centred.swift" "$here/$1" "$2" "$3" "$4" "$out/$5"; }
for s in 100 125 150 200 400; do
  px() { echo $(( ($1 * s + 50) / 100 )); }
  e=$(px 44);  r bastion-win.svg "$e" "$e" "$e" "Square44x44Logo.scale-$s.png"
  t=$(px 150); r bastion-win.svg "$t" "$t" "$(( t * 2 / 3 ))" "Square150x150Logo.scale-$s.png"
  w=$(px 310); h=$(px 150); r bastion-win.svg "$w" "$h" "$(( h * 2 / 3 ))" "Wide310x150Logo.scale-$s.png"
  l=$(px 50);  r bastion-win.svg "$l" "$l" "$l" "StoreLogo.scale-$s.png"
done
for t in 16 24 32 48 256; do
  case $t in 16) m=bastion-win-16 ;; 24) m=bastion-win-24 ;; *) m=bastion-win ;; esac
  r "$m.svg" "$t" "$t" "$t" "Square44x44Logo.targetsize-$t.png"
  r "$m-dark.svg" "$t" "$t" "$t" "Square44x44Logo.targetsize-${t}_altform-unplated.png"
  r "$m.svg" "$t" "$t" "$t" "Square44x44Logo.targetsize-${t}_altform-lightunplated.png"
done
echo "wrote $(ls "$out" | wc -l | tr -d ' ') logos to $out"
