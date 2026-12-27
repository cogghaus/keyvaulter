#!/usr/bin/env bash
# Build a signed apt repository, ready to serve as static files, holding the given package.
#   scripts/build-apt-repo.sh <package.deb> <repository URL> <output folder>
# Signs with the only secret key in GNUPGHOME. Needs apt-utils and gpg.
set -euo pipefail

deb=$1 url=${2%/} out=$3
[ ! -e "$out" ] || { echo "$out already exists" >&2; exit 2; }
mapfile -t keys < <(gpg --batch --with-colons --list-secret-keys | awk -F: '$1=="sec"{s=1} $1=="fpr"&&s{print $10; s=0}')
[ "${#keys[@]}" -eq 1 ] || { echo "expected one signing key, found ${#keys[@]}" >&2; exit 2; }
key=${keys[0]}

mkdir -p "$out/pool" "$out/dists/stable/main/binary-amd64"
cp "$deb" "$out/pool/"
cd "$out"
apt-ftparchive packages pool > dists/stable/main/binary-amd64/Packages
gzip -9nk dists/stable/main/binary-amd64/Packages
# Written outside the folder first: apt-ftparchive would list a half-written Release file in itself.
release="$(apt-ftparchive \
  -o APT::FTPArchive::Release::Origin=keyvaulter \
  -o APT::FTPArchive::Release::Label=keyvaulter \
  -o APT::FTPArchive::Release::Suite=stable \
  -o APT::FTPArchive::Release::Codename=stable \
  -o APT::FTPArchive::Release::Architectures=amd64 \
  -o APT::FTPArchive::Release::Components=main \
  release dists/stable)"
printf '%s\n' "$release" > dists/stable/Release
gpg --batch --yes --local-user "$key" --clearsign -o dists/stable/InRelease dists/stable/Release
gpg --batch --yes --local-user "$key" --armor --detach-sign -o dists/stable/Release.gpg dists/stable/Release

gpg --batch --armor --export "$key" > keyvaulter.asc
cat > keyvaulter.sources <<EOF
Types: deb
URIs: $url/
Suites: stable
Components: main
Architectures: amd64
Signed-By: /etc/apt/keyrings/keyvaulter.asc
EOF
