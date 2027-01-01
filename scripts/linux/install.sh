#!/usr/bin/env bash
# Installs for the current user only; no root needed. Data in ~/.local/share/TestForge is never touched.
set -euo pipefail
here=$(cd "$(dirname "$0")" && pwd)
target=${1:-$HOME/.local/opt/testforge}
bin=$HOME/.local/bin
if [ -e "$target" ] && [ ! -f "$target/testforge" ]; then
  echo "error: $target exists and is not a TestForge installation." >&2
  exit 1
fi
mkdir -p "$(dirname "$target")" "$bin"
rm -rf "$target.new"
cp -a "$here" "$target.new"
rm -rf "$target"
mv "$target.new" "$target"
ln -sfn "$target/testforge" "$bin/testforge"
echo "Installed TestForge $("$target/testforge" --version) to $target"
case ":$PATH:" in *":$bin:"*) ;; *) echo "Add $bin to your PATH to use the 'testforge' command." ;; esac
