#!/usr/bin/env bash
# Build the Ubuntu package from a published linux-x64 binary.
#   scripts/build-deb.sh <keyvaulter binary> <version> <output folder>
set -euo pipefail

binary=$1 version=$2 out=$3
[[ $version =~ ^[0-9]+\.[0-9]+\.[0-9]+$ ]] || { echo "not a version: $version" >&2; exit 2; }
here="$(cd "$(dirname "$0")/.." && pwd)"
root="$(mktemp -d)"
trap 'rm -rf "$root"' EXIT
chmod 755 "$root"

install -D -m 755 "$binary" "$root/usr/bin/keyvaulter"
ln -s keyvaulter "$root/usr/bin/kv"
install -D -m 644 "$here/LICENSE" "$root/usr/share/doc/keyvaulter/copyright"
install -d -m 755 "$root/DEBIAN"
cat > "$root/DEBIAN/control" <<EOF
Package: keyvaulter
Version: $version
Architecture: amd64
Maintainer: cogghaus <noreply@github.com>
Installed-Size: $(du -k -s --apparent-size "$root/usr" | cut -f1)
Depends: dotnet-runtime-10.0, libxcb1, ca-certificates
Section: utils
Priority: optional
Homepage: https://github.com/cogghaus/keyvaulter
Description: store a secret in your vault without printing it
 A command-line tool (keyvaulter, or kv for short) that takes a secret from a
 hidden prompt, a pipe or the clipboard and stores it. It prints only the name,
 the length and a short fingerprint.
EOF

mkdir -p "$out"
dpkg-deb --root-owner-group --build "$root" "$out/keyvaulter_${version}_amd64.deb"
