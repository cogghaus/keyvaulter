#!/usr/bin/env bash
# Install, upgrade and remove keyvaulter through apt, from a repository signed with a throwaway key.
#   scripts/test-apt.sh <keyvaulter binary>
# It changes the packages and apt sources of the machine it runs on, so use a throwaway container:
#   docker run --rm -e THROWAWAY=1 -v "$PWD:/src:ro" -w /src ubuntu:26.04 scripts/test-apt.sh out/keyvaulter
set -euo pipefail

if [ "${THROWAWAY:-}" != 1 ] || [ "$(id -u)" != 0 ]; then
  echo "run this as root in a throwaway container, with THROWAWAY=1" >&2; exit 2
fi
binary="$(realpath "$1")"
cd "$(dirname "$0")/.."
say() { printf '\n== %s\n' "$*"; }
die() { echo "FAILED: $*" >&2; exit 1; }
installed() { dpkg-query -W -f '${Version}' keyvaulter; }

export DEBIAN_FRONTEND=noninteractive
apt-get update -qq
apt-get install -y -qq --no-install-recommends apt-utils gpg gpg-agent > /dev/null

work="$(mktemp -d)"; chmod 755 "$work"
new_key() {
  export GNUPGHOME="$work/$1"; mkdir -m 700 "$GNUPGHOME"
  gpg --batch --quiet --passphrase '' --quick-generate-key "$1" ed25519 sign never
}
publish() { # version
  if [ -e "$work/site" ]; then mv "$work/site" "$(mktemp -d "$work/old.XXXX")"; fi
  scripts/build-deb.sh "$binary" "$1" "$work/debs" > /dev/null
  scripts/build-apt-repo.sh "$work/debs/keyvaulter_$1_amd64.deb" "file:$work/site" "$work/site"
}
only_ours=(-o Dir::Etc::sourcelist=/dev/null -o Dir::Etc::sourceparts=/etc/apt/sources.list.d
           -o APT::Get::List-Cleanup=0 -o APT::Update::Error-Mode=any)

say "install"
new_key first
publish 0.0.1
install -d -m 755 /etc/apt/keyrings
install -m 644 "$work/site/keyvaulter.asc" /etc/apt/keyrings/
install -m 644 "$work/site/keyvaulter.sources" /etc/apt/sources.list.d/
apt-get update -qq "${only_ours[@]}"
apt-get install -y -qq keyvaulter > /dev/null
[ "$(installed)" = 0.0.1 ] || die "0.0.1 is not installed"
[ "$(command -v kv)" = /usr/bin/kv ] || die "kv is not in /usr/bin"
kv --version

say "upgrade"
publish 0.0.2
apt-get update -qq "${only_ours[@]}"
apt-get upgrade -y -qq > /dev/null
[ "$(installed)" = 0.0.2 ] || die "apt upgrade did not bring 0.0.2"

say "a repository signed with another key is refused"
new_key second
publish 0.0.3
if apt-get update -qq "${only_ours[@]}"; then die "apt accepted another key"; fi
apt-get upgrade -y -qq > /dev/null || true
[ "$(installed)" = 0.0.2 ] || die "a package from an untrusted repository was installed"

say "a changed package is refused"
export GNUPGHOME="$work/first"
publish 0.0.4
apt-get update -qq "${only_ours[@]}"
printf x >> "$work/site/pool/keyvaulter_0.0.4_amd64.deb"
if apt-get install -y -qq keyvaulter > /dev/null; then die "apt installed a changed package"; fi
[ "$(installed)" = 0.0.2 ] || die "a changed package was installed"

say "remove"
apt-get remove -y -qq keyvaulter > /dev/null
for f in /usr/bin/kv /usr/bin/keyvaulter; do
  if [ -e "$f" ] || [ -L "$f" ]; then die "$f was left behind"; fi
done

say "all passed"
