# keyvaulter

A small command-line tool for handing a secret to your secrets store without pasting it into a chat,
a ticket or a terminal log. You run it, type (or pipe) the value, and it stores the secret and prints
only the name, the length and a short fingerprint. The value is never printed, logged or put in an
error message.

Today the only target is [Infisical](https://infisical.com) (`-i` / `--infisical`). The backend sits
behind an interface (`ISecretTarget`), so other targets can be added later.

The binary is `keyvaulter`; the install also provides a `kv` shim.

## Install

Requires the .NET 10 runtime to run, and the .NET 10 SDK to build.

```powershell
dotnet publish src/Keyvaulter -c Release -r win-x64 --self-contained false -p:PublishSingleFile=true -o "$env:LOCALAPPDATA\Programs\keyvaulter"
```

Put that folder on your user `Path`. For the `kv` shortcut, add a `kv.cmd` next to the exe:

```bat
@"%~dp0keyvaulter.exe" %*
```

Windows only for now: `--clip` uses the Win32 clipboard API. Everything else is portable.

## Configure

keyvaulter reads `%APPDATA%\keyvaulter\config.json`. Set the environment variable `KEYVAULTER_CONFIG`
to use a different file. The file holds your endpoint and ids, so it lives outside the repo and is
never committed. Start from `config.example.json`:

```json
{
  "infisical": {
    "baseUrl": "https://infisical.example.com",
    "projectId": "00000000-0000-0000-0000-000000000000",
    "credsPath": "C:/path/to/infisical-creds.env",
    "folders": ["folder-one", "folder-two"],
    "defaultFolder": "folder-one",
    "defaultEnvironment": "prod",
    "environments": ["prod", "dev"]
  }
}
```

| Key | Meaning |
|---|---|
| `baseUrl` | Your Infisical server. Must be an `https://` URL; anything else is refused (exit 2), because the credentials are sent to it. |
| `projectId` | The Infisical project (workspace) id |
| `credsPath` | A `KEY=VALUE` file with `INFISICAL_CLIENT_ID` and `INFISICAL_CLIENT_SECRET` (a universal-auth machine identity). `%VAR%` is expanded. One pair of matching surrounding quotes around a value (`KEY="v"` or `KEY='v'`) is stripped. |
| `folders` | The folders keyvaulter may touch. Anything else is refused. |
| `defaultFolder` | Used when `-f` is not given. Must be in `folders`. |
| `defaultEnvironment` | Used when `-e` is not given. Must be in `environments`. |
| `environments` | The environments keyvaulter may touch. |

A missing or malformed config prints a clear message and exits 2.

## Commands

Names are `UPPER_SNAKE_CASE` (`^[A-Z][A-Z0-9_]*$`). Values shorter than 8 characters are refused. A
trailing CR/LF on the value is trimmed; nothing else is.

```text
keyvaulter add    -i [-n NAME] [-f FOLDER] [-e ENV] [-v VALUE | --clip | --stdin]
keyvaulter rotate -i  -n NAME  [-f FOLDER] [-e ENV] [-v VALUE | --clip | --stdin]
keyvaulter list   -i [-f FOLDER] [-e ENV]
keyvaulter remove -i  -n NAME  [-f FOLDER] [-e ENV] [--confirm NAME]
keyvaulter --version | --help
```

**add** creates a secret and refuses if the name already exists anywhere in that environment: the
duplicate check lists the whole environment in one recursive call, so it also catches a name at the
root, in a folder that is not in your config, or in a subfolder. Without `-n` it stores the value as `PENDING_YYYYMMDD_HHMMSS` (local time) in the default folder and
prints that name, so you can capture a value now and name it later.

```powershell
keyvaulter add -i -n MY_API_KEY
keyvaulter add -i -n MY_API_KEY -f folder-two -e dev
keyvaulter add -i                      # stored as PENDING_20261219_143005
```

**rotate** updates an existing secret and refuses if it is absent. It finds the folder itself; if you
pass `-f` and the secret lives elsewhere, it refuses.

```powershell
keyvaulter rotate -i -n MY_API_KEY
```

**list** prints names only, grouped by folder. It never prints values.

```powershell
keyvaulter list -i -e dev
```

```text
/folder-one
  MY_API_KEY
/folder-two
  OTHER_KEY
```

**remove** deletes a secret. You must type the name again at the prompt. For scripts, pass
`--confirm NAME` (it must match `-n` exactly).

```powershell
keyvaulter remove -i -n MY_API_KEY
keyvaulter remove -i -n MY_API_KEY --confirm MY_API_KEY
```

Every write prints one line and nothing secret:

```text
created MY_API_KEY folder=folder-one environment=prod length=32 fingerprint=1a2b3c4d5e6f
```

The fingerprint is the first 12 hex characters of the value's SHA-256. After each write keyvaulter
reads the secret back and compares it with what it sent; a mismatch is an error.

## Giving it the value

| Option | What happens |
|---|---|
| none (default) | A hidden prompt (nothing is echoed), asked twice; the two must match. |
| `--clip` | Reads the Windows clipboard, then clears it. The clipboard is also cleared when the command is refused or fails, including usage and config errors. |
| `--stdin` | Reads one line from redirected stdin. For scripts and tests. Refused (exit 3, "--stdin needs redirected input") when stdin is a terminal. |
| `-v VALUE` | Works, but see the warning below. |

**Why the hidden prompt is the default.** A value typed after a flag lands in your shell history, in
process listings, and in anything that records your terminal. A hidden prompt keeps it out of all
three. Whenever `-v` is given, keyvaulter prints a warning on stderr that the value is now in your
shell history file, even if the command is then refused or fails.

### Keeping `-v` lines out of PowerShell history (optional)

Add this to your own PowerShell profile (keyvaulter never edits it for you). It drops any
`keyvaulter` or `kv` line that uses `-v` from the PSReadLine history file and adds the `kv` alias:

```powershell
Set-Alias kv keyvaulter
Set-PSReadLineOption -AddToHistoryHandler {
    param([string]$line)
    if ($line -match '^\s*(keyvaulter|kv)(\.exe|\.cmd)?\s' -and $line -match '\s-v(\s|$)') {
        return [Microsoft.PowerShell.AddToHistoryOption]::SkipAdding
    }
    return [Microsoft.PowerShell.AddToHistoryOption]::MemoryAndFile
}
```

## Exit codes

| Code | Meaning |
|---|---|
| 0 | Success |
| 2 | Usage error, or missing or malformed config |
| 3 | Refused: name exists, name absent, folder mismatch, bad name, short value, unknown folder or environment, hidden entries did not match, wrong confirmation, `--stdin` with no redirected input |
| 4 | Backend error: HTTP failure, login failure, readback mismatch |

## Build and test

```sh
dotnet build
dotnet test tests/Keyvaulter.Tests/Keyvaulter.Tests.csproj
```

The version comes from the `VERSION` file at the repo root and is printed by `--version`. See
`docs/VERSIONING.md` for how it is bumped.

## Security

See `SECURITY.md`. Never commit `config.json` or a credentials file.

## License

MIT, see `LICENSE`.
