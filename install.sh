#!/usr/bin/env bash
# Install or update keyvaulter (and its kv shortcut) on 64-bit Intel/AMD Linux. Run it again to update.
#   curl -fsSL https://raw.githubusercontent.com/cogghaus/keyvaulter/main/install.sh | bash
# It downloads the latest release, checks its SHA-256 and puts it in ~/.local/bin (or $KEYVAULTER_BIN).
# No root needed, and your config is never touched.
set -euo pipefail

# In a function, so a download of this script that was cut short runs nothing.
main() {
  local asset=keyvaulter-linux-x64
  local url=https://github.com/cogghaus/keyvaulter/releases/latest/download
  local bin="${KEYVAULTER_BIN:-$HOME/.local/bin}"

  if [ "$(uname -s)" != Linux ] || [ "$(uname -m)" != x86_64 ]; then
    fail "this installer is for x86_64 Linux only"
  fi
  command -v curl >/dev/null || fail "curl is needed (sudo apt install curl)"

  mkdir -p "$bin"
  # In the target folder, so the final move is atomic. Not local: the trap runs after main returns.
  tmp="$(mktemp -d "$bin/.keyvaulter-install.XXXXXX")"
  trap 'rm -rf "$tmp"' EXIT

  curl -fsSL -o "$tmp/$asset" "$url/$asset" || fail "could not download $asset from the latest release"
  curl -fsSL -o "$tmp/$asset.sha256" "$url/$asset.sha256" || fail "could not download the checksum"
  (cd "$tmp" && sha256sum --check --status "$asset.sha256") || fail "the checksum does not match; nothing was installed"

  chmod 755 "$tmp/$asset"
  mv -f "$tmp/$asset" "$bin/keyvaulter"

  if [ ! -e "$bin/kv" ] && [ ! -L "$bin/kv" ]; then
    ln -s keyvaulter "$bin/kv"
  elif [ "$(readlink "$bin/kv")" != keyvaulter ]; then
    echo "note: $bin/kv already exists and is not ours, so the kv shortcut was not added."
  fi

  local version
  if version="$("$bin/keyvaulter" --version 2>/dev/null)"; then
    echo "Installed keyvaulter $version in $bin"
  else
    echo "Installed keyvaulter in $bin, but it does not start yet. It needs the .NET 10 runtime:"
    echo "  sudo apt install dotnet-runtime-10.0"
  fi

  case ":$PATH:" in
    *":$bin:"*) ;;
    *) echo "note: $bin is not on your PATH. On Ubuntu, ~/.local/bin is added at your next sign-in." ;;
  esac
}

fail() {
  echo "keyvaulter install: $*" >&2
  exit 1
}

main
