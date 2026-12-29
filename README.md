# keyvaulter

A small command-line tool for handing a secret to your secrets store without pasting it into a chat,
a ticket or a terminal log. You run it, type (or pipe) the value, and it stores the secret and prints
only the name, the length and a short fingerprint. The value is never printed, logged or put in an
error message.

It works with [Infisical](https://infisical.com), [OpenBao](https://openbao.org) and HashiCorp Vault, and you
can set up several vaults. Other kinds plug in behind one interface: [docs/ADDING-A-VAULT.md](docs/ADDING-A-VAULT.md) shows how to add yours.

New here? [docs/USER-GUIDE.md](docs/USER-GUIDE.md) gets you from install to your first secret. This page is
the full reference. [skills/keyvaulter](skills/keyvaulter/SKILL.md) teaches an AI assistant to have you use
`kv` instead of pasting secrets into the chat.

The binary is `keyvaulter`; the install also provides a `kv` shim.

## Install

Requires the .NET 10 runtime (the SDK includes it). Windows x64, or Linux x64 (made for Ubuntu with
GNOME on Wayland).

### Windows

With [Scoop](https://scoop.sh), which also adds the `kv` shortcut:

```powershell
scoop bucket add cogghaus https://github.com/cogghaus/scoop-bucket
scoop install cogghaus/keyvaulter
```

Update with `scoop update; scoop update keyvaulter` (the first refreshes the bucket). Your config stays
where it is. The bucket repo is private for now, so this needs access to it.

Without Scoop, download `keyvaulter.exe` from the
[latest release](https://github.com/cogghaus/keyvaulter/releases/latest), or build it with the .NET 10
SDK:

```powershell
dotnet publish src/Keyvaulter -c Release -r win-x64 --self-contained false -p:PublishSingleFile=true -o <folder>
```

Put that folder on your user `Path`. For the `kv` shortcut, add a `kv.cmd` next to the exe:

```bat
@"%~dp0keyvaulter.exe" %*
```

### Linux

On Ubuntu, with apt, so it updates along with everything else:

```sh
sudo install -d -m 755 /etc/apt/keyrings
sudo curl -fsSL -o /etc/apt/keyrings/keyvaulter.asc https://cogghaus.github.io/keyvaulter/keyvaulter.asc
sudo curl -fsSL -o /etc/apt/sources.list.d/keyvaulter.sources https://cogghaus.github.io/keyvaulter/keyvaulter.sources
sudo apt update
sudo apt install keyvaulter
```

This also installs the .NET runtime and the `kv` shortcut. If you used the script below before, delete its
copy from `~/.local/bin` (`keyvaulter` and `kv`), or it hides this one.

Without apt or root, use the install script (the .NET 10 runtime has to be there already):

```sh
curl -fsSL https://raw.githubusercontent.com/cogghaus/keyvaulter/main/install.sh | bash
```

Run it again to update. It downloads `keyvaulter-linux-x64` from the latest release, checks its SHA-256,
and puts `keyvaulter` and the `kv` shortcut in `~/.local/bin` (set `KEYVAULTER_BIN` for another folder). It
never touches your config. On Ubuntu `~/.local/bin` joins your `PATH` at the next sign-in after it is
created.

To build it instead:

```sh
dotnet publish src/Keyvaulter -c Release -r linux-x64 --self-contained false -p:PublishSingleFile=true -o <folder>
ln -s keyvaulter <folder>/kv
```

`--clip` and `copy` need a desktop session with X11 or Xwayland (GNOME on Wayland starts Xwayland by
itself) and `libxcb`, which the Ubuntu desktop includes. Without them, over SSH for example, those two
stop with a clear message and everything else works.

## Configure

keyvaulter reads `%APPDATA%\keyvaulter\config.json` on Windows and `~/.config/keyvaulter/config.json` on
Linux (`$XDG_CONFIG_HOME/keyvaulter/config.json` if that is set). Set the environment variable `KEYVAULTER_CONFIG`
to use a different file. The file holds your endpoint and ids, so it lives outside the repo and is
never committed. Start from `config.example.json`:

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
      "credsPath": "C:/path/to/infisical-creds.env",
      "folders": ["folder-one", "folder-two"],
      "defaultFolder": "folder-one",
      "defaultEnvironment": "prod",
      "environments": ["prod", "dev"]
    }
  ]
}
```

Each entry in `vaults` is one vault:

| Key | Meaning |
|---|---|
| `name` | Picks this vault on the command line: `"name": "work"` gives `--work`. Lowercase letters, digits and dashes, and not the name of an option. |
| `alias` | Optional short form, one lowercase letter or digit: `"alias": "w"` gives `-w`. Not `n`, `f`, `e`, `v` or `h`, which are options. |
| `default` | Optional. `true` on the vault to use when the command names none. With one vault it is not needed. |
| `type` | `infisical`, `openbao` or `hashicorp-vault`. The keys `baseUrl`, `projectId` and `credsPath` below are for `infisical`; the [user guide](docs/USER-GUIDE.md#openbao) has the ones for the other two. |
| `baseUrl` | Your Infisical server. Must be an `https://` URL; anything else is refused (exit 2), because the credentials are sent to it. |
| `projectId` | The Infisical project (workspace) id |
| `credsPath` | A `KEY=VALUE` file with `INFISICAL_CLIENT_ID` and `INFISICAL_CLIENT_SECRET` (a universal-auth machine identity). `%VAR%` is expanded, and on Linux a leading `~/`. On Linux, `chmod 600` this file. One pair of matching surrounding quotes around a value (`KEY="v"` or `KEY='v'`) is stripped. |
| `caPath` | Optional, for every type: a PEM file with the certificate authority of a server that has a private certificate. For this vault only the authorities in it are then trusted. Expanded like `credsPath`. |
| `folders` | The folders keyvaulter may touch. Anything else is refused. |
| `defaultFolder` | Used when `-f` is not given. Must be in `folders`. |
| `defaultEnvironment` | Used when `-e` is not given. Must be in `environments`. |
| `environments` | The environments keyvaulter may touch. |

A missing or malformed config prints a clear message and exits 2.

The older form, a single `"infisical": { ... }` object in place of `vaults`, still works. It counts as one
default vault with the name `infisical` and the alias `i`.

## Commands

Names are `UPPER_SNAKE_CASE` (`^[A-Z][A-Z0-9_]*$`). Values shorter than 8 characters are refused. A
trailing CR/LF on the value is trimmed; nothing else is.

```text
keyvaulter add    [VAULT] [-n NAME] [-f FOLDER] [-e ENV] [-v VALUE | --clip | --stdin]
keyvaulter rotate [VAULT]  -n NAME  [-f FOLDER] [-e ENV] [-v VALUE | --clip | --stdin]
keyvaulter list   [VAULT] [-f FOLDER] [-e ENV]
keyvaulter remove [VAULT]  -n NAME  [-f FOLDER] [-e ENV] [--confirm NAME]
keyvaulter copy   [VAULT] NAME [-f FOLDER] [-e ENV] [--clear SECONDS]
keyvaulter --version | --help
```

`VAULT` is a vault's flag from your config, such as `-i` or `--infisical`. Leave it out to use the default
vault. When several are configured, the output and the `remove` prompt say which one was used.

**add** creates a secret and refuses if the name already exists anywhere in that environment: the
duplicate check lists the whole environment in one recursive call, so it also catches a name at the
root, in a folder that is not in your config, or in a subfolder. Without `-n` it stores the value as `PENDING_YYYYMMDD_HHMMSS` (local time) in the default folder and
prints that name, so you can capture a value now and name it later.

```powershell
keyvaulter add -n MY_API_KEY
keyvaulter add -n MY_API_KEY -f folder-two -e dev
keyvaulter add                         # stored as PENDING_20261219_143005
```

**rotate** updates an existing secret and refuses if it is absent. It finds the folder itself; if you
pass `-f` and the secret lives elsewhere, it refuses.

```powershell
keyvaulter rotate -n MY_API_KEY
```

**list** prints names only, grouped by folder. It never prints values.

```powershell
keyvaulter list -e dev
```

```text
/folder-one
  MY_API_KEY
/folder-two
  OTHER_KEY
```

With more than one vault in the config, a first line says which one this is, such as `infisical (dev)`.

**remove** deletes a secret. You must type the name again at the prompt. For scripts, pass
`--confirm NAME` (it must match `-n` exactly).

```powershell
keyvaulter remove -n MY_API_KEY
keyvaulter remove -n MY_API_KEY --confirm MY_API_KEY
```

**copy** puts a secret on the clipboard and clears it again. The name needs no `-n`, though that works
too. Like rotate it finds the folder itself and refuses if the name
is absent or lives in several folders. `--clear SECONDS` (a whole number, 1 to 3600) changes the
default of 30 seconds.

```powershell
keyvaulter copy MY_API_KEY
keyvaulter copy MY_API_KEY -f folder-two -e dev --clear 45
```

It prints one line and never the value:

```text
Copied MY_API_KEY, clears in 30s
```

How the delayed clear works on Windows:

1. The value is set with the Win32 clipboard API (not `clip.exe`), together with the formats that
   tell Windows to keep it out of Win+V clipboard history and cloud clipboard sync
   (`ExcludeClipboardContentFromMonitorProcessing`, `CanIncludeInClipboardHistory` = 0,
   `CanUploadToCloudClipboard` = 0).
2. keyvaulter reads the clipboard sequence number right after setting it.
3. It starts a hidden, detached copy of itself (no window, no console, no inherited handles) with an
   internal subcommand. That helper's command line holds only the subcommand and two numbers: the
   sequence number and the delay. It reads no config, makes no network call, and never sees the
   secret. Nothing is written to disk.
4. After the delay the helper clears the clipboard only if the sequence number is still the one
   keyvaulter set, so something you copied since is left alone.

How it works on Linux, where the clipboard holds nothing itself and the program that copied has to stay
alive to answer each paste:

1. keyvaulter starts a detached copy of itself with an internal subcommand and nothing else on its command
   line, and hands it the value through a pipe. The value is never in an argument, an environment
   variable or a file.
2. That helper takes the clipboard through X11, which GNOME keeps in step with the Wayland clipboard. It
   also offers `x-kde-passwordManagerHint`, the mark password managers use to stay out of clipboard
   history. GNOME itself keeps no history; an extension that does has to honour the mark.
3. When something else is copied, the helper is told so, leaves the clipboard alone and ends.
4. Otherwise it clears the clipboard after the delay. It gives the clipboard up explicitly, because GNOME
   keeps a copy of the text and would restore it if the helper just exited. The X server ignores that
   request if anything was copied since.
5. If keyvaulter dies before it has given the helper a delay, or the helper is asked to stop (`SIGTERM`, as
   at sign-out), the helper clears the clipboard at once.

If the helper cannot be started, keyvaulter clears the clipboard at once and exits 4.

Limits, stated plainly:

- A clipboard tool that ignores those formats or that mark can still read the value while it is on the
  clipboard.
- A remote-desktop clipboard redirect may carry it to the other machine.
- The value sits briefly in this process's memory (and in the clipboard memory Windows owns) while
  it is handled.
- On Linux the helper holds the value in memory until the clear, and GNOME keeps its own copy until then.
  If the helper is killed outright (`kill -9`), GNOME keeps the value on the clipboard. If Xwayland
  crashes, the helper reconnects and clears at once; if it cannot reconnect, the value stays too.
- If a clipboard manager takes the value over, or you copy the same text yourself, it counts as something
  copied since and is left alone.
- If the machine sleeps during the delay, the clear runs late, after it wakes.
- The helper is killed if you sign out before it fires, so on Windows the clipboard is not cleared by it
  then.
- On Windows, if your terminal puts its commands in a job that kills them when the terminal closes and refuses
  breakaway, the helper could not outlive the terminal. keyvaulter detects that, clears the clipboard
  at once and exits 4 with "this terminal would end the clear helper".
- Run the published program; under the `dotnet` host the helper cannot be started and copy
  fails safe (see above).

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
| `--clip` | Reads the clipboard, then clears it. The clipboard is also cleared when the command is refused or fails, including usage and config errors. |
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

### Keeping `-v` lines out of bash history (optional)

Add this to your own `~/.bashrc`:

```sh
HISTIGNORE="${HISTIGNORE:+$HISTIGNORE:}*kv * -v *:*keyvaulter * -v *"
```

A command continued over several lines with `\` can still be saved.

## Exit codes

| Code | Meaning |
|---|---|
| 0 | Success |
| 2 | Usage error, or missing or malformed config |
| 3 | Refused: name exists, name absent, folder mismatch, bad name, short value, unknown folder or environment, hidden entries did not match, wrong confirmation, `--stdin` with no redirected input, `--clip` with no clipboard available |
| 4 | Backend error: HTTP failure, login failure, readback mismatch |

## Build and test

How the parts fit together: [docs/ARCHITECTURE.md](docs/ARCHITECTURE.md). Adding a kind of vault:
[docs/ADDING-A-VAULT.md](docs/ADDING-A-VAULT.md).

The marked blocks in the guides and the skill come from the code. `dotnet test` rewrites the ones that are out
of date and fails once so that you commit them; CI fails if you did not.

```sh
dotnet build
dotnet test tests/Keyvaulter.Tests/Keyvaulter.Tests.csproj
```

On Linux, `xvfb-run -a scripts/smoke-linux-clipboard.sh <published keyvaulter>` checks the clipboard code
against a real X server with a dummy value (needs `xvfb` and `xclip`). CI runs it.

The version comes from the `VERSION` file at the repo root and is printed by `--version`. See
`docs/VERSIONING.md` for how it is bumped.

## Release

Run the **release** workflow on `main`: on GitHub, Actions > release > Run workflow, or

```sh
gh workflow run release.yml -R cogghaus/keyvaulter --ref main
```

It releases the version in `VERSION` and creates the tag `vX.Y.Z` itself. Pushing that tag by hand works too:

```sh
git switch main && git pull
v="v$(cat VERSION)"; git tag "$v" && git push origin "$v"
```

`.github/workflows/release.yml` checks that the tag matches `VERSION` and is on `main`, runs the tests
on Windows and Linux, and publishes `keyvaulter.exe` and `keyvaulter-linux-x64`, each with its SHA-256. If that version is already released, bump `VERSION`
first. It then starts the **apt** workflow, which publishes the same version to the apt repository
(`docs/APT.md`). The Scoop bucket picks up a new release within a day, or at once with
`gh workflow run update -R cogghaus/scoop-bucket`.

## Security

See `SECURITY.md`. Never commit `config.json` or a credentials file.

## License

MIT, see `LICENSE`.
