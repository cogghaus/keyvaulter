# Architecture

`kv` is one C# program on .NET 10. It runs for a single command, talks to the vault over HTTPS and
exits. Yellow marks where the secret value travels. The diagram shows Infisical; the other kinds of vault take its
place.

![How a secret value moves from the terminal through the kv process to Infisical, and on copy through a helper process to the clipboard](architecture.svg)

## Clipboard

The diagram shows the Linux path. It is the part that differs by system:

- **Linux (X11):** a copied value exists only while its owner runs, so a helper process gets the value on
  stdin, answers pastes and clears the clipboard when the time is up.
- **Windows:** the clipboard stores the value itself. The helper gets only a sequence number and a delay,
  never the value, and clears the clipboard only if nothing else was copied since.

## Vault flags

No vault flag is written into the parser. `ArgParser` keeps a flag that could name a vault (`-i`, `--work`)
as typed; `App` loads the config and `KeyvaulterConfig.Pick` finds the vault with that name or alias. Without
a flag it takes the default vault, or the only one. A flag that matches no vault is refused before any prompt.

## Seams

| Interface | What it covers |
|---|---|
| `ISecretTarget`, `VaultSettings` | The vault: its client, and its own config keys. `VaultTypes` lists the kinds ([ADDING-A-VAULT.md](ADDING-A-VAULT.md)) |
| `IConsoleIO` | Terminal input and output, and reading the clipboard |
| `ISecretClipboard`, `IClipboardClearScheduler` | Putting a value on the clipboard, and clearing it later |

Tests replace all of them with fakes, so they need no network and can check that no value is ever printed.
