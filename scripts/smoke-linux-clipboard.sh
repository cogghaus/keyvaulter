#!/usr/bin/env bash
# Check the real Linux clipboard code against an X server, with a dummy value and no backend.
#   xvfb-run -a scripts/smoke-linux-clipboard.sh <published keyvaulter>     (needs xvfb and xclip)
# It overwrites the clipboard of the display it runs on. A bare X server has no GNOME, so GNOME's own copy of the
# clipboard is not covered here.
set -euo pipefail

kv="$(realpath "${1:?usage: smoke-linux-clipboard.sh <published keyvaulter>}")"
value='smoke-dummy-value-1'
encoded="$(printf %s "$value" | base64)"

clip() { timeout 5 xclip -selection clipboard -o "$@" 2>/dev/null || true; }
expect() { # what, wanted, got
  if [ "$2" != "$3" ]; then echo "FAIL: $1: wanted '$2', got '$3'"; exit 1; fi
  echo "ok: $1"
}
hold() { # the line after the value; the holder runs as a coprocess
  coproc HOLDER { exec "$kv" __hold-clipboard; }
  # shellcheck disable=SC2153 # set by coproc
  pid=$HOLDER_PID
  printf '%s\n' "$encoded" >&"${HOLDER[1]}"
  read -r -t 10 reply <&"${HOLDER[0]}"
  expect 'the holder has the clipboard' set "$reply"
  printf '%s\n' "$1" >&"${HOLDER[1]}"
  read -r -t 10 reply <&"${HOLDER[0]}"
}

hold 'after 2'
expect 'the delay is confirmed' armed "$reply"
expect 'the text can be pasted' "$value" "$(clip)"
expect 'history tools are told to skip it' secret "$(clip -t x-kde-passwordManagerHint)"
wait "$pid"
expect 'cleared after the delay' '' "$(clip)"

hold 'after 2'
printf 'copied later' | xclip -selection clipboard -i
wait "$pid"
sleep 2
expect 'something copied since is left alone' 'copied later' "$(clip)"

# A value that is refused before the clipboard is taken must not disturb what is on it.
refused="$(head -c 200001 /dev/zero | base64 -w0 | "$kv" __hold-clipboard || true)"
expect 'a value that is too large is refused' failed-clean "$refused"
expect 'and the clipboard is left alone' 'copied later' "$(clip)"

# A usage error with --clip still clears the clipboard, whoever owns it.
"$kv" add --clip 2>/dev/null || true
expect '--clip clears the clipboard' '' "$(clip)"

hold 'clear'
expect 'clear is confirmed' cleared "$reply"
wait "$pid"
expect 'cleared on request' '' "$(clip)"

hold 'after 60'
kill -TERM "$pid"
wait "$pid"
expect 'cleared when asked to stop' '' "$(clip)"
