#!/usr/bin/env bash
# Run kv against a real OpenBao or HashiCorp Vault server: a throwaway one, in memory, on this machine only.
#   scripts/smoke-openbao.sh <keyvaulter binary> <bao or vault binary>
set -euo pipefail

kv=$(realpath "$1") server=$(realpath "$2")
type=openbao; [ "$(basename "$server")" != vault ] || type=hashicorp-vault
tmp=$(mktemp -d); pid=
trap '[ -z "$pid" ] || kill "$pid" 2> /dev/null || true; rm -rf "$tmp"' EXIT
port=${PORT:-18200}
export HOME="$tmp" VAULT_ADDR="https://127.0.0.1:$port" VAULT_CACERT="$tmp/vault-ca.pem" VAULT_TOKEN=smoke-root
export BAO_ADDR="$VAULT_ADDR" BAO_CACERT="$VAULT_CACERT" BAO_TOKEN="$VAULT_TOKEN"

"$server" server -dev -dev-tls -dev-tls-cert-dir="$tmp" -dev-root-token-id="$VAULT_TOKEN" \
  -dev-listen-address="127.0.0.1:$port" > "$tmp/server.log" 2>&1 &
pid=$!
for _ in $(seq 50); do "$server" status > /dev/null 2>&1 && break; sleep 0.2; done
"$server" status > /dev/null || { tail -20 "$tmp/server.log"; exit 1; }

# The policy from docs/USER-GUIDE.md, so that what the guide tells people to use is what is tested.
# shellcheck disable=SC2016 # the backticks are Markdown
sed -n '/^```hcl$/,/^```$/p' "$(dirname "$0")/../docs/USER-GUIDE.md" | sed '/^```/d' > "$tmp/kv.hcl"
[ -s "$tmp/kv.hcl" ]
"$server" policy write kv "$tmp/kv.hcl" > /dev/null
"$server" auth enable approle > /dev/null
"$server" write auth/approle/role/kv token_policies=kv token_ttl=10m > /dev/null
{
  echo "APPROLE_ROLE_ID=$("$server" read -field=role_id auth/approle/role/kv/role-id)"
  echo "APPROLE_SECRET_ID=$("$server" write -f -field=secret_id auth/approle/role/kv/secret-id)"
} > "$tmp/creds.env"
cat > "$tmp/config.json" <<J
{"vaults": [{"name": "test", "type": "$type", "baseUrl": "$VAULT_ADDR", "mount": "secret", "credsPath": "$tmp/creds.env", "caPath": "$VAULT_CACERT",
  "folders": ["apps", "apps/web"], "defaultFolder": "apps", "defaultEnvironment": "prod", "environments": ["prod", "dev", "other"]}]}
J
export KEYVAULTER_CONFIG="$tmp/config.json"

fail() { echo "FAILED: $1"; cat "$tmp/out"; exit 1; }
# run WANTED_EXIT DESCRIPTION ARGS... ; the value, if any, is on stdin
run() {
  local want=$1 what=$2 got=0; shift 2
  "$kv" "$@" > "$tmp/out" 2>&1 || got=$?
  [ "$got" = "$want" ] || fail "$what: exit $got, wanted $want"
  ! grep -qE 'first-Value|second-Value' "$tmp/out" || fail "$what: the value was printed"
  echo "ok: $what"
}
has() { grep -qF -- "$1" "$tmp/out" || fail "no \"$1\" in the output"; }
stored() { [ "$("$server" kv get -field=value "secret/$1")" = "$2" ] || fail "secret/$1 holds something else"; }
one='first-Value "\ %20&+/#?' two='second-Value'

run 0 "list an empty vault" list < /dev/null
run 0 "add" add -n MY_KEY --stdin <<< "$one";                      has "created MY_KEY folder=apps environment=prod"; stored prod/apps/MY_KEY "$one"
run 3 "add refuses a duplicate" add -n MY_KEY -f apps/web --stdin <<< "$two"
run 0 "add in a subfolder" add -n WEB_KEY -f apps/web --stdin <<< "$one"; stored prod/apps/web/WEB_KEY "$one"
run 0 "add in another environment" add -n MY_KEY -e dev --stdin <<< "$one"
"$server" kv patch secret/prod/apps/MY_KEY owner=someone > /dev/null
run 0 "rotate" rotate -n MY_KEY --stdin <<< "$two";                has "updated MY_KEY"; stored prod/apps/MY_KEY "$two"
[ "$("$server" kv get -field=owner secret/prod/apps/MY_KEY)" = someone ] || fail "rotate dropped another field"
stored dev/apps/MY_KEY "$one"
run 0 "list" list < /dev/null;                                     has "  MY_KEY"; has "/apps/web"; has "  WEB_KEY"
"$server" kv delete secret/prod/apps/MY_KEY > /dev/null
run 0 "rotate brings back a soft-deleted secret" rotate -n MY_KEY --stdin <<< "$one"; stored prod/apps/MY_KEY "$one"
run 0 "remove" remove -n MY_KEY --confirm MY_KEY < /dev/null
! "$server" kv metadata get secret/prod/apps/MY_KEY > /dev/null 2>&1 || fail "remove left old versions behind"
run 3 "remove refuses a missing secret" remove -n MY_KEY --confirm MY_KEY < /dev/null
run 4 "an environment the policy does not cover" add -n MY_KEY -e other --stdin <<< "$one"; has "HTTP 403"
sed 's/"caPath": "[^"]*",//' "$tmp/config.json" > "$tmp/no-ca.json"
KEYVAULTER_CONFIG="$tmp/no-ca.json" run 4 "a certificate that is not trusted" list < /dev/null; has "set caPath"
sed -i 's/^APPROLE_SECRET_ID=.*/APPROLE_SECRET_ID=wrong/' "$tmp/creds.env"
run 4 "a wrong login" list < /dev/null;                            has "AppRole login failed: HTTP 4"
echo "All checks passed on $("$server" version | head -1)"
