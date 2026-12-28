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
- `infisical`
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
| `HTTP 403` | The login works, but it has no access to that project or folder. |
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
