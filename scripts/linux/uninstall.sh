#!/usr/bin/env bash
# Removes the application. Projects, history and settings are kept.
set -euo pipefail
target=${1:-$HOME/.local/opt/testforge}
if [ ! -f "$target/testforge" ]; then
  echo "error: no TestForge installation at $target." >&2
  exit 1
fi
link=$HOME/.local/bin/testforge
if [ -L "$link" ] && [ "$(readlink "$link")" = "$target/testforge" ]; then rm "$link"; fi
rm -rf "$target"
echo "Removed $target. Data is kept in ${TESTFORGE_HOME:-$HOME/.local/share/TestForge}."
