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
- The config file and the credentials file: validated; errors name the file, never its contents.
- Infisical HTTP responses: parsed as JSON; error text never includes a response body.

## Trust boundaries

- Tool to Infisical: universal-auth login, then a bearer token. After every write the value is read
  back and compared. Only the configured folders and environments can be touched.
- Tool to terminal and logs: the value is never printed. Names, lengths and a 12-hex fingerprint are.

## Known limits

- `-v VALUE` puts the value in shell history and the process command line. The tool warns; the
  hidden prompt is the default for that reason.
- The fingerprint is a truncated SHA-256 of the value; it is meant for equality checks, not secrecy.
  Do not use it on low-entropy values.

## Secrets handling

- The repo holds no real config, credentials or ids. Gitleaks runs as a hard block in the pre-push
  hook. Never `--no-verify`.
- If a secret leaks: stop, rotate it, confirm the old value is dead, and record it.
