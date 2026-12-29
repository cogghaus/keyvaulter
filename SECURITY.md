# Security

## Reporting

Use GitHub private vulnerability reporting (Security tab, "Report a vulnerability"). Do not open a
public issue for a vulnerability.

## Assets

- Secret values the user hands to the tool: their loss or exposure is the whole risk.
- The vault credentials (Infisical client id and secret, or AppRole role id and secret id) read from `credsPath`.
- The local config file (endpoint and project id; not secret, but not for the repo).

## Actors

| Actor | Trust | Notes |
|---|---|---|
| The person running the tool | Full | Types or pipes the value |
| Local processes of the same user | Partial | Can read shell history, the clipboard and process arguments |
| Vault server (Infisical, OpenBao, HashiCorp Vault) | Conditional | Reached over HTTPS with a token |
| Dependency and build pipeline | Conditional | Pinned by major version, Dependabot weekly |

## Entry points

- Command-line arguments: parsed strictly; usage errors never echo argv.
- Value input: hidden prompt, clipboard (cleared after reading), stdin, or `-v`.
  The only output path for a stored value is `copy`, and that goes to the clipboard, never the console.
- `copy`: reads one secret from the vault and puts it on the clipboard. On Windows it uses the Win32 API,
  with the formats that exclude it from clipboard history and cloud sync; on Linux it uses X11, with the
  `x-kde-passwordManagerHint` mark that history tools are expected to honour. It prints only the name and the delay.
- The hidden `__clear-clipboard` helper subcommand (Windows): takes two numbers (clipboard sequence number and
  delay), reads no config and no secret, prints nothing, and clears the clipboard only if the
  sequence number still matches.
- The hidden `__hold-clipboard` helper subcommand (Linux): takes the value and then the delay on stdin, from
  the pipe of the command that started it, and nothing on its command line. It reads no config, prints
  only fixed status words to that pipe, and owns the clipboard until the delay ends, something else is
  copied, it is asked to stop, or the command goes away before giving a delay.
- `install.sh` (Linux): downloads the latest release over HTTPS and checks its SHA-256. The checksum comes
  from the same release, so it catches a damaged download, not a compromised release.
- The apt repository is signed, and apt refuses anything that is not. Adding it means trusting that key, and
  this repository's `main` branch and releases, to install software as root. The key is used only here
  (`docs/APT.md`).
- The config file and the credentials file: validated; errors name the file, never its contents.
- Vault HTTP responses: parsed as JSON; error text never includes a response body.

## Trust boundaries

- Tool to vault: universal-auth (Infisical) or AppRole (OpenBao, HashiCorp Vault) login, then a token. After every write the value is read
  back and compared. The server's certificate and host name are always checked, against the system's authorities
  or, with `caPath`, only against the ones in that file. There is no way to turn the check off. Only the configured folders and environments can be touched.
- Tool to terminal and logs: the value is never printed. Errors do not repeat what was typed, in case it was a value
  in the wrong place. Names, lengths and a 12-hex fingerprint are.

## Known limits

- `-v VALUE` puts the value in shell history and the process command line. The tool warns; the
  hidden prompt is the default for that reason.
- A value typed as the name for `add` is stored and printed as that name if it is well formed (capital letters,
  digits and underscores). kv cannot tell the two apart.
- `copy` leaves the value on the clipboard until the delay ends (default 30 seconds). Clipboard tools
  that ignore the exclusion formats or the mark can read it meanwhile, and a remote-desktop clipboard redirect
  may carry it. The value is briefly in process memory. If the machine sleeps the clear runs late,
  and the helper is killed if the user signs out (on Linux it clears first, if it is asked to stop). The
  Windows helper's command line carries numbers only; the Linux helper's carries nothing.
- On Linux the helper holds the value in memory until the clear, and GNOME Shell keeps a copy too. If the
  helper is killed with `SIGKILL`, or Xwayland crashes and the helper cannot reconnect, that copy stays on the clipboard. Any program that can reach the X
  display can read the clipboard meanwhile.
- On Windows, `copy` reads the clipboard sequence number after it closes the clipboard, because that is the only
  reading that includes every change we made. If another program writes to the clipboard in the instant
  between our close and that read, the helper could later clear that program's content instead.
- The fingerprint is a truncated SHA-256 of the value; it is meant for equality checks, not secrecy.
  Do not use it on low-entropy values.

## Secrets handling

- The repo holds no real config, credentials or ids. Gitleaks runs as a hard block in the pre-push
  hook. Never `--no-verify`.
- If a secret leaks: stop, rotate it, confirm the old value is dead, and record it.
