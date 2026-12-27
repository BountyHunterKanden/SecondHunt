#!/bin/bash
# Packs a published Linux build into SecondHunt-<version>-x86_64.AppImage + .sha256. Publish-Linux.ps1 runs it (as root
# in WSL when building on Windows).
#   build-appimage.sh <published folder> <version> <icon.png, 256x256> <out folder> [kit folder]
# The kit folder holds what isn't in the repo:
#   libSDL3.so.0, SDL3-LICENSE.txt   SDL 3.4.14 built on Ubuntu 20.04 (cmake -DSDL_UNIX_CONSOLE_BUILD=ON), so it needs
#                                    no newer glibc than the game's other libraries
#   dl/icu-x/                        the NuGet package Microsoft.ICU.ICU4C.Runtime.linux-x64 72.1.0.3, unpacked
#   tool/appimagetool                github.com/AppImage/appimagetool, the "continuous" x86_64 build
#   runtime-20251108/                runtime-x86_64 from github.com/AppImage/type2-runtime's release 20251108, and that
#                                    tag's LICENSE plus its libraries' licences as AppImage-runtime-LICENSE.txt (else appimagetool downloads whatever
#                                    runtime is newest that day)
# and patchelf, binutils and python3 are installed.
set -euo pipefail
[ $# -ge 4 ] || { echo "usage: build-appimage.sh <published folder> <version> <icon.png> <out folder> [kit folder]" >&2; exit 2; }
APP="$1"; VER="$2"; ICON="$3"; OUT="$4"; KIT="${5:-/root/aibuild}"
ID=second-hunt
ICU=72.1.0.3
RUNTIME=20251108
RUNTIME_SHA=2fca8b443c92510f1483a883f60061ad09b46b978b2631c807cd873a47ec260d
MAXGLIBC=2.34   # the README's "needs" line: raise both together
IMAGE="SecondHunt-$VER-x86_64.AppImage"

N="$KIT/dl/icu-x/runtimes/linux-x64/native"
for f in "$APP/SecondHunt" "$APP/libglfw.so.3.3" "$APP/libminiaudio.so" "$APP/THIRD_PARTY_NOTICES.txt" "$APP/LICENSE.txt" "$ICON" \
    "$KIT/libSDL3.so.0" "$KIT/SDL3-LICENSE.txt" "$KIT/dl/icu-x/LICENSE" "$N/libicudata.so.$ICU" "$KIT/tool/appimagetool" \
    "$KIT/runtime-$RUNTIME/runtime-x86_64" "$KIT/runtime-$RUNTIME/AppImage-runtime-LICENSE.txt"; do
  [ -f "$f" ] || { echo "missing: $f" >&2; exit 1; }
done
echo "$RUNTIME_SHA  $KIT/runtime-$RUNTIME/runtime-x86_64" | sha256sum -c --quiet || { echo "not the runtime $RUNTIME release" >&2; exit 1; }
for t in patchelf objdump python3; do
  command -v $t >/dev/null || { echo "missing tool: $t (apt install patchelf binutils python3)" >&2; exit 1; }
done

WORK="$(mktemp -d)"
trap 'rm -rf "$WORK"' EXIT
DIR="$WORK/AppDir"
LIB="$DIR/usr/lib/$ID"
ICONS="$DIR/usr/share/icons/hicolor/256x256/apps"
mkdir -p "$LIB" "$DIR/usr/share/applications" "$ICONS"
cp -r "$APP/." "$LIB/"
# a Windows drive has no Unix modes: everything readable, only the game runnable
find "$DIR" -type d -exec chmod 755 {} +
find "$DIR" -type f -exec chmod 644 {} +
chmod 755 "$LIB/SecondHunt"

# pads: Sdl3Pads loads libSDL3.so.0 from the game's folder first
install -m 644 "$KIT/libSDL3.so.0" "$LIB/"
# ICU, loaded by .NET as app-local ICU; RUNPATH $ORIGIN so libicuuc and libicui18n find libicudata beside them
for f in libicudata libicuuc libicui18n; do
  install -m 644 "$N/$f.so.$ICU" "$LIB/"
  ln -s "$f.so.$ICU" "$LIB/$f.so.72"
done
patchelf --set-rpath '$ORIGIN' "$LIB/libicuuc.so.$ICU" "$LIB/libicui18n.so.$ICU"
python3 - "$LIB/SecondHunt.runtimeconfig.json" "$ICU" <<'PY'
import json, sys
path, icu = sys.argv[1:]
j = json.load(open(path))
j["runtimeOptions"].setdefault("configProperties", {})["System.Globalization.AppLocalIcu"] = icu
json.dump(j, open(path, "w"), indent=2)
PY
install -m 644 "$KIT/dl/icu-x/LICENSE" "$LIB/licenses/ICU-LICENSE.txt"
install -m 644 "$KIT/SDL3-LICENSE.txt" "$LIB/licenses/SDL3-LICENSE.txt"
install -m 644 "$KIT/runtime-$RUNTIME/AppImage-runtime-LICENSE.txt" "$LIB/licenses/"

cat > "$DIR/AppRun" <<'SH'
#!/bin/sh
HERE="$(dirname "$(readlink -f "$0")")"
exec "$HERE/usr/lib/second-hunt/SecondHunt" "$@"
SH
chmod 755 "$DIR/AppRun"
cat > "$DIR/usr/share/applications/$ID.desktop" <<EOF
[Desktop Entry]
Type=Application
Name=Second Hunt
Comment=Metroid Prime Hunters rebuilt as a native game (bring your own ROM)
Exec=SecondHunt
Icon=$ID
Terminal=false
Categories=Game;ActionGame;
X-AppImage-Version=$VER
EOF
cp "$DIR/usr/share/applications/$ID.desktop" "$DIR/"
install -m 644 "$ICON" "$ICONS/$ID.png"
install -m 644 "$ICON" "$DIR/$ID.png"
ln -s "$ID.png" "$DIR/.DirIcon"

# the oldest system it runs on is set by the newest glibc any of its files asks for
newest="$(find "$DIR" -type f \( -name '*.so*' -o -name SecondHunt \) -exec objdump -T {} + 2>/dev/null | grep -o 'GLIBC_[0-9.]*' | sort -Vu | tail -1)"
echo "needs $newest (limit GLIBC_$MAXGLIBC)"
[ "$(printf '%s\n' "$newest" "GLIBC_$MAXGLIBC" | sort -V | tail -1)" = "GLIBC_$MAXGLIBC" ] || { echo "newer glibc than the README says" >&2; exit 1; }

ARCH=x86_64 APPIMAGE_EXTRACT_AND_RUN=1 "$KIT/tool/appimagetool" --no-appstream --runtime-file "$KIT/runtime-$RUNTIME/runtime-x86_64" "$DIR" "$WORK/$IMAGE"
cp "$WORK/$IMAGE" "$OUT/$IMAGE"
(cd "$OUT" && sha256sum "$IMAGE" > "$IMAGE.sha256" && cat "$IMAGE.sha256")
