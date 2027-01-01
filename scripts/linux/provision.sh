#!/usr/bin/env bash
# Prepares a DISPOSABLE Ubuntu 24.04 system for Linux build and test. Run as root; do not run on a machine you care about.
set -euo pipefail
export DEBIAN_FRONTEND=noninteractive
NODE_VERSION=${NODE_VERSION:-22.20.0}
apt-get update -qq
apt-get install -y -qq --no-install-recommends ca-certificates curl xz-utils unzip git file procps sqlite3 \
  python3 python3-venv python3-pip dotnet-sdk-10.0 >/dev/null
if [ ! -x /usr/local/bin/node ]; then
  base="https://nodejs.org/dist/v$NODE_VERSION"; name="node-v$NODE_VERSION-linux-x64.tar.xz"
  curl -fsSLo "/tmp/$name" "$base/$name"
  curl -fsSL "$base/SHASUMS256.txt" | grep " $name\$" | (cd /tmp && sha256sum -c -)
  tar -xJf "/tmp/$name" -C /usr/local --strip-components=1
  rm "/tmp/$name"
fi
id tf >/dev/null 2>&1 || useradd -m -s /bin/bash tf
python3 -m venv /opt/tfpy && /opt/tfpy/bin/pip install -q pytest coverage
# Activate the test virtual environment for login shells.
echo 'PATH=/opt/tfpy/bin:$PATH' > /etc/profile.d/tfpy.sh
# Under WSL, keep Windows programs off PATH so that only Linux tools are exercised.
if grep -qi microsoft /proc/version; then printf '[interop]\nappendWindowsPath=false\n' > /etc/wsl.conf; echo "Restart the distribution for the PATH change to apply."; fi
# Browser system libraries.
npx --yes playwright@1.66.1 install-deps >/dev/null
echo "dotnet $(dotnet --version) / node $(node --version) / $(python --version) / sqlite $(sqlite3 --version | cut -d' ' -f1)"
