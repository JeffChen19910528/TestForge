#!/usr/bin/env bash
# Builds the self-contained Linux application and packs it as tar.gz, .deb and AppImage. Run on Linux.
# The .deb needs dpkg-deb; the AppImage needs appimagetool (set APPIMAGETOOL or put it on PATH).
# A format whose tool is missing is skipped and reported, never faked.
set -euo pipefail
root=$(cd "$(dirname "$0")/../.." && pwd)
rid=${1:-linux-x64}
version=$(sed -n 's:.*<Version>\(.*\)</Version>.*:\1:p' "$root/Directory.Build.props")
name="TestForge-$version-$rid"
out="$root/artifacts/publish/$rid"

(cd "$root/frontend" && npm ci --no-audit --no-fund && npm run build)
rm -rf "$out"
dotnet publish "$root/src/TestForge.Cli" -c Release -r "$rid" --self-contained -o "$out" -p:DebugType=none
cp -r "$root/frontend/dist" "$out/wwwroot"
# Playwright publishes its Node driver for every platform; ship only the one this package runs on.
find "$out/.playwright/node" -mindepth 1 -maxdepth 1 -type d ! -name "$rid" -exec rm -rf {} +
test -x "$out/.playwright/node/$rid/node" || chmod 755 "$out/.playwright/node/$rid/node"
cp "$root/scripts/linux/install.sh" "$root/scripts/linux/uninstall.sh" "$out/"
cp "$root/docs/guides/LINUX_INSTALLATION.md" "$root/README.md" "$root/README.zh-TW.md" "$root/SECURITY.md" "$out/"
chmod 755 "$out/testforge" "$out/install.sh" "$out/uninstall.sh"
find "$out" -name '*.sh' -path '*/.playwright/*' -exec chmod 755 {} +

mkdir -p "$root/artifacts/linux"
tar -C "$root/artifacts/publish" --owner=0 --group=0 --transform "s:^$rid:$name:" -czf "$root/artifacts/linux/$name.tar.gz" "$rid"

packaged=("$name.tar.gz")

if command -v dpkg-deb >/dev/null; then
  arch=$([ "$rid" = linux-arm64 ] && echo arm64 || echo amd64)
  deb=$(mktemp -d)
  mkdir -p "$deb/DEBIAN" "$deb/opt" "$deb/usr/bin" "$deb/usr/share/doc/testforge"
  cp -a "$out" "$deb/opt/testforge"
  rm "$deb/opt/testforge/install.sh" "$deb/opt/testforge/uninstall.sh"
  ln -s /opt/testforge/testforge "$deb/usr/bin/testforge"
  cp "$root/README.md" "$deb/usr/share/doc/testforge/"
  # Only program files belong to the package, so removing it never touches a user's data.
  cat > "$deb/DEBIAN/control" <<CONTROL
Package: testforge
Version: $version
Architecture: $arch
Maintainer: TestForge <noreply@testforge.invalid>
Installed-Size: $(du -sk "$deb/opt" | cut -f1)
Depends: libc6, libgcc-s1, libstdc++6, ca-certificates
Recommends: git
Section: devel
Priority: optional
Description: Offline-first local CI/CD and automated testing platform
CONTROL
  chmod -R u=rwX,go=rX "$deb"
  dpkg-deb --root-owner-group --build "$deb" "$root/artifacts/linux/$name.deb" >/dev/null
  rm -rf "$deb"
  packaged+=("$name.deb")
else
  echo "skipped .deb: dpkg-deb is not available"
fi

tool=${APPIMAGETOOL:-$(command -v appimagetool || true)}
if [ -n "$tool" ] && [ "$rid" = linux-x64 ]; then
  dir=$(mktemp -d)/TestForge.AppDir
  mkdir -p "$dir/usr"
  cp -a "$out" "$dir/usr/testforge"
  rm "$dir/usr/testforge/install.sh" "$dir/usr/testforge/uninstall.sh"
  cp "$root/scripts/linux/testforge.svg" "$dir/testforge.svg"
  cat > "$dir/testforge.desktop" <<DESKTOP
[Desktop Entry]
Type=Application
Name=TestForge
Exec=testforge
Icon=testforge
Categories=Development;
Terminal=true
DESKTOP
  cat > "$dir/AppRun" <<'APPRUN'
#!/bin/sh
here=$(dirname "$(readlink -f "$0")")
# Started without arguments (for example from a file manager) it opens the dashboard.
[ $# -eq 0 ] && set -- serve --open
exec "$here/usr/testforge/testforge" "$@"
APPRUN
  chmod 755 "$dir/AppRun"
  ARCH=x86_64 "$tool" --appimage-extract-and-run --no-appstream "$dir" "$root/artifacts/linux/$name.AppImage" >/tmp/appimagetool.log 2>&1 || { tail -20 /tmp/appimagetool.log; exit 1; }
  rm -rf "$(dirname "$dir")"
  packaged+=("$name.AppImage")
else
  echo "skipped AppImage: appimagetool is not available for $rid"
fi

(cd "$root/artifacts/linux" && for f in "${packaged[@]}"; do sha256sum "$f" | tee "$f.sha256"; done)
