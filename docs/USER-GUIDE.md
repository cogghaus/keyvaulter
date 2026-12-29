# User guide

`kv` puts a secret into your vault without the value ever showing on screen, in a chat or in your shell
history. This guide gets you going; the [README](../README.md) has every detail.

## 1. Install

Follow [Install](../README.md#install), then check it:

```sh
kv --version
```

## 2. Tell kv about your vault

The config file is `~/.config/keyvaulter/config.json` on Linux and `%APPDATA%\keyvaulter\config.json` on
Windows. It holds no secrets; those go in the separate file that `credsPath` names. Each vault is one block:

- `name` gives you a flag, so `"name": "work"` is `--work`. `alias` adds a short one, such as `-w`.
- `default` marks the vault to use when you give no flag.
- `folders` and `environments` are the only places kv may touch. Everything else is refused.
- `type` is the kind of vault. The other keys depend on it.

Kinds of vault in this version:

<!-- generated:vault-types -->
- `hashicorp-vault`
- `infisical`
- `openbao`
<!-- /generated -->

### infisical

```json
{
  "vaults": [
    {
      "name": "infisical",
      "alias": "i",
      "default": true,
      "type": "infisical",
      "baseUrl": "https://infisical.example.com",
      "projectId": "00000000-0000-0000-0000-000000000000",
      "credsPath": "~/.config/keyvaulter/creds.env",
      "folders": ["folder-one", "folder-two"],
      "defaultFolder": "folder-one",
      "defaultEnvironment": "prod",
      "environments": ["prod", "dev"]
    }
  ]
}
```

In Infisical, create a machine identity with Universal Auth and give it access to the project. Put its
**Client ID** (not the identity ID, which looks the same) and a client secret in the credentials file:

```text
INFISICAL_CLIENT_ID=your-client-id
INFISICAL_CLIENT_SECRET=your-client-secret
```

On Linux, run `chmod 600` on that file. Then check that kv can log in; this prints names, never values:

```sh
kv list
```

### openbao

```json
{
  "vaults": [
    {
      "name": "bao",
      "alias": "b",
      "type": "openbao",
      "baseUrl": "https://bao.example.com:8200",
      "mount": "secret",
      "credsPath": "~/.config/keyvaulter/bao.env",
      "folders": ["apps", "infra"],
      "defaultFolder": "apps",
      "defaultEnvironment": "prod",
      "environments": ["prod", "dev"]
    }
  ]
}
```

`mount` is a KV **version 2** secrets engine; version 1 does not work. A secret is stored at
`mount/ENVIRONMENT/FOLDER/NAME`, for example `secret/prod/apps/MY_API_KEY`, in a field called `value`.

kv logs in with AppRole. Save this policy as `kv.hcl`, with your own mount and environments:

```hcl
path "secret/data/prod/*"      { capabilities = ["create", "read", "update"] }
path "secret/metadata/prod"    { capabilities = ["list"] }
path "secret/metadata/prod/*"  { capabilities = ["list", "read", "delete"] }
path "secret/data/dev/*"       { capabilities = ["create", "read", "update"] }
path "secret/metadata/dev"     { capabilities = ["list"] }
path "secret/metadata/dev/*"   { capabilities = ["list", "read", "delete"] }
```

Then create the login. These are `bao` commands; for HashiCorp Vault, write `vault` instead:

```sh
bao policy write kv kv.hcl
bao auth enable approle
bao write auth/approle/role/kv token_policies=kv token_ttl=10m
bao read auth/approle/role/kv/role-id
bao write -f auth/approle/role/kv/secret-id
```

The last two print the values for the credentials file:

```text
APPROLE_ROLE_ID=your-role-id
APPROLE_SECRET_ID=your-secret-id
```

Good to know:

- `kv rotate` keeps the old value as an earlier version, as OpenBao does for every write. `kv remove` deletes all
  versions, and any other fields in that secret.
- `kv rotate` and `kv copy` refuse a secret that has no field called `value`, since something else stored it.
- Namespaces, and AppRole at another path than `approle`, are not supported yet.

### hashicorp-vault

HashiCorp Vault has the same API, so everything under [openbao](#openbao) applies. Only `type` differs:

```json
{
  "vaults": [
    {
      "name": "vault",
      "type": "hashicorp-vault",
      "baseUrl": "https://vault.example.com:8200",
      "mount": "secret",
      "credsPath": "~/.config/keyvaulter/vault.env",
      "folders": ["apps", "infra"],
      "defaultFolder": "apps",
      "defaultEnvironment": "prod",
      "environments": ["prod", "dev"]
    }
  ]
}
```

### If your server has a private certificate

A server with a public certificate, such as one from Let's Encrypt, needs nothing here. Nor does one whose
certificate authority your computer already trusts.

Otherwise, get the authority's certificate from whoever runs the server. It is a text file that starts with
`-----BEGIN CERTIFICATE-----`, and it is not a secret. Save it next to your config and name it in that vault's
block, whatever its type:

```text
"caPath": "~/.config/keyvaulter/bao-ca.crt",
```

For this vault, kv then trusts only the authorities in that file. Other vaults and other programs are not affected.

## 3. Everyday use

```sh
kv add -n MY_API_KEY               # asks for the value twice, hidden
kv add -n MY_API_KEY --clip        # takes it from the clipboard, then clears the clipboard
kv add                             # no name yet: stored as PENDING_<date>_<time>
kv copy MY_API_KEY                 # on the clipboard for 30 seconds
kv rotate -n MY_API_KEY            # replaces the value
kv list -e dev                     # names in another environment
kv remove -n MY_API_KEY            # asks you to type the name again
```

To store a random value that nobody has to see:

```sh
openssl rand -base64 32 | kv add -n MY_API_KEY --stdin
```

## 4. When something goes wrong

| You see | What to do |
|---|---|
| `Config file not found` | Create the file from step 2, or set `KEYVAULTER_CONFIG` to where it is. |
| `Credentials file ... could not be read` | Check that `credsPath` is right and that you own the file. |
| `login failed: HTTP 401` | The client ID and secret do not belong together. Copy both again from the same Universal Auth page. |
| `AppRole login failed` | The role ID and secret ID do not belong together, or the secret ID has expired. |
| `HTTP 403` | The login works, but it has no access to that project, path or folder. |
| `certificate is not trusted` | Set [caPath](#if-your-server-has-a-private-certificate), or check that it names the right authority. |
| `certificate is for another host name` | Use the name that the certificate was made for in `baseUrl`. |
| `already exists` | Use `kv rotate` to change it. |
| A folder is missing from `kv list` | kv skips folders it cannot find, so check the spelling in `folders`. |
| `the clipboard is not available` | There is no desktop session, for example over SSH. Use the prompt or `--stdin`. |

## All commands and options

<!-- generated:help -->
```text
keyvaulter (alias kv): hand a secret to your secrets store without pasting it in chat.

Usage:
  keyvaulter add    [VAULT] [-n NAME] [-f FOLDER] [-e ENV] [-v VALUE | --clip | --stdin]
  keyvaulter rotate [VAULT]  -n NAME  [-f FOLDER] [-e ENV] [-v VALUE | --clip | --stdin]
  keyvaulter list   [VAULT] [-f FOLDER] [-e ENV]
  keyvaulter remove [VAULT]  -n NAME  [-f FOLDER] [-e ENV] [--confirm NAME]
  keyvaulter copy   [VAULT] NAME [-f FOLDER] [-e ENV] [--clear SECONDS]
  keyvaulter --version | --help

VAULT picks a vault from your config file, by its name (--infisical) or its alias (-i).
Without it the default vault is used, or the only one.

Value input (add, rotate); with none of these the value is prompted twice, hidden:
  -v VALUE          pass the value (it lands in your shell history; a warning is printed)
  --clip            read the clipboard, then clear it
  --stdin           read one line from redirected stdin

add without -n stores under PENDING_YYYYMMDD_HHMMSS and prints that name.
remove asks you to type the name again; --confirm NAME answers that for scripts.
copy puts the value on the clipboard (marked so clipboard history skips it) and clears it
after 30 seconds, or after --clear SECONDS (1 to 3600), only if nothing else was copied since.

Exit codes: 0 ok, 2 usage error, 3 refused, 4 backend error.
```
<!-- /generated -->
