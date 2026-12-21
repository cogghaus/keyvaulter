# Security

## Reporting

Use GitHub private vulnerability reporting (Security tab, "Report a vulnerability"). Do not open a
public issue for a vulnerability.

## Assets

- Secret values the user hands to the tool: their loss or exposure is the whole risk.
- The Infisical machine-identity credentials (client id and secret) read from `credsPath`.
- The local config file (endpoint and project id; not secret, but not for the repo).

## Actors

| Actor | Trust | Notes |
|---|---|---|
| The person running the tool | Full | Types or pipes the value |
| Local processes of the same user | Partial | Can read shell history, the clipboard and process arguments |
| Infisical server | Conditional | Reached over HTTPS with a bearer token |
| Dependency and build pipeline | Conditional | Pinned by major version, Dependabot weekly |

## Entry points

- Command-line arguments: parsed strictly; usage errors never echo argv.
- Value input: hidden prompt, clipboard (cleared after reading), stdin, or `-v`.
  The only output path for a stored value is `copy`, and that goes to the clipboard, never the console.
- `copy`: reads one secret from Infisical and puts it on the clipboard through the Win32 API, with the
  formats that exclude it from clipboard history and cloud sync. It prints only the name and the delay.
- The hidden `__clear-clipboard` helper subcommand: takes two numbers (clipboard sequence number and
  delay), reads no config and no secret, prints nothing, and clears the clipboard only if the
  sequence number still matches.
- The config file and the credentials file: validated; errors name the file, never its contents.
- Infisical HTTP responses: parsed as JSON; error text never includes a response body.

## Trust boundaries

- Tool to Infisical: universal-auth login, then a bearer token. After every write the value is read
  back and compared. Only the configured folders and environments can be touched.
- Tool to terminal and logs: the value is never printed. Names, lengths and a 12-hex fingerprint are.

## Known limits

- `-v VALUE` puts the value in shell history and the process command line. The tool warns; the
  hidden prompt is the default for that reason.
- `copy` leaves the value on the clipboard until the delay ends (default 30 seconds). Clipboard tools
  that ignore the exclusion formats can read it meanwhile, and a remote-desktop clipboard redirect
  may carry it. The value is briefly in process memory. If the machine sleeps the clear runs late,
  and the helper is killed if the user signs out. The helper's command line carries numbers only.
- `copy` reads the clipboard sequence number after it closes the clipboard, because that is the only
  reading that includes every change we made. If another program writes to the clipboard in the instant
  between our close and that read, the helper could later clear that program's content instead.
- The fingerprint is a truncated SHA-256 of the value; it is meant for equality checks, not secrecy.
  Do not use it on low-entropy values.

## Secrets handling

- The repo holds no real config, credentials or ids. Gitleaks runs as a hard block in the pre-push
  hook. Never `--no-verify`.
- If a secret leaks: stop, rotate it, confirm the old value is dead, and record it.
