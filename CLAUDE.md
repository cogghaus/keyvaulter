# keyvaulter

C# / .NET 10 console tool (xUnit tests) that stores a secret in a vault (Infisical, OpenBao, HashiCorp Vault) without the value ever
being printed. README.md is the user-facing spec; read it first.

## Hard rules

1. Bug fixes need a failing test first.
2. Never push without green.
3. The pre-push hook auto-bumps the patch version (the `VERSION` file) and amends the tip commit,
   then aborts that push on purpose: run the same `git push` again. Do not bump manually for
   pushes. Minor and major bumps need the maintainer's approval. (`docs/VERSIONING.md`)
4. No emdashes.
5. The secret value never appears in stdout, stderr, a prompt or an exception message, on any
   command path. `SecretLeakTests` and `VaultContractTests` enforce it; keep exception text to
   operation, name and HTTP status.
6. This repo is public. No homelab specifics anywhere in it or its history: no real URLs, hostnames,
   ids, folder or environment names, machine names, user names or profile paths. They live in the
   local config file (`%APPDATA%\keyvaulter\config.json`, on Linux `~/.config/keyvaulter/config.json`); only `config.example.json` (placeholders) is committed.
7. All console, clipboard and clock access goes through `IConsoleIO` / injected delegates, and the
   backend through `ISecretTarget`, so tests drive everything with fakes. No real network or
   credentials in tests.

## Commands

```sh
dotnet build
dotnet test tests/Keyvaulter.Tests/Keyvaulter.Tests.csproj
dotnet publish src/Keyvaulter -c Release -r win-x64 --self-contained false -p:PublishSingleFile=true -o <folder>
dotnet publish src/Keyvaulter -c Release -r linux-x64 --self-contained false -p:PublishSingleFile=true -o <folder>
xvfb-run -a scripts/smoke-linux-clipboard.sh <folder>/keyvaulter   # Linux clipboard, needs xvfb and xclip
scripts/smoke-openbao.sh <folder>/keyvaulter <bao or vault binary>   # real server, in memory, on localhost
scripts/test-apt.sh <folder>/keyvaulter   # apt install/upgrade/remove; root, only in a throwaway container
```

## Where things live

| Path | What |
|---|---|
| `src/Keyvaulter/` | Console app (assembly `keyvaulter`): `App` (commands, exit codes), `ArgParser`, `Rules`, `Config`, `SystemConsoleIO`, `Program` (wiring). Clipboard: `Win32*` and `ProcessClearScheduler` on Windows; `X11Clipboard`, `ClipboardHolder` (the helper) and `HolderSecretClipboard` (starts it) on Linux |
| `src/Keyvaulter/Vaults/` | What every vault shares (`ISecretTarget`, `VaultSettings`, `VaultSection`), `VaultTypes` (the table of kinds) and one folder per kind. New kind: `docs/ADDING-A-VAULT.md` |
| `docs/USER-GUIDE.md`, `docs/ADDING-A-VAULT.md`, `skills/keyvaulter/SKILL.md` | Guides and the LLM skill. Never edit a `generated:` block by hand: `DocsTests` writes them from the code, and checks the examples |
| `tests/Keyvaulter.Tests/` | xUnit tests and fakes (`TestSupport.cs`) |
| `VERSION` | Single source of the version; the csproj reads it, `--version` prints it |
| `config.example.json` | Placeholder config; the real one is outside the repo |
| `install.sh` | Linux install and update; depends on the release asset name `keyvaulter-linux-x64` |
| `.github/workflows/apt.yml` | Started by the release workflow: packages the released Linux binary and publishes it as a signed apt repository on GitHub Pages (`scripts/build-deb.sh`, `scripts/build-apt-repo.sh`, `docs/APT.md`) |
| `docs/VERSIONING.md` | How the bump hook works |
| `.github/workflows/release.yml` | Run by hand on main (it creates the tag), or push the tag `vX.Y.Z`: test, publish the Windows exe and the Linux binary with their SHA-256 as a GitHub release (README, "Release"). The Scoop manifest lives in the separate scoop-bucket repo |

## Known traps

- Exit codes: 0 ok, 2 usage or config, 3 refused, 4 backend (also any unexpected exception, with a
  generic message). Name and folder checks happen before any prompt.
- `RunAsync` decides from argv, before parsing, whether `--clip` or `-v` were given: the clipboard
  is cleared in a `finally` on every path, and the `-v` history warning is printed once up front.
- Vault flags come from the config (`VaultConfig`, `KeyvaulterConfig.Pick`), so the parser only collects
  something that looks like one and `App` checks it after loading the config. A new option's name or letter
  must join `VaultConfig.Reserved`.
- `add` duplicate check = `ISecretTarget.ListAllAsync` (whole environment, one recursive call,
  `SecretRef.Folder` is "" for the root); `rotate` and `remove` still look in the configured folders.
- TLS: `VaultConnection` makes one `HttpClient` per vault. With `caPath` only that file's authorities are trusted;
  the callback there only explains a refusal and must never accept a certificate.
- OpenBao/Vault: one secret per path (`ENV/FOLDER/NAME`, field `value`), KV version 2 only. Updates send every field
  back with `cas`; the policy in the user guide is what `scripts/smoke-openbao.sh` tests, so keep them together.
- `--stdin` needs `IConsoleIO.IsInputRedirected`; `baseUrl` must be https; creds values lose one
  pair of matching surrounding quotes.
- Linux clipboard: GNOME restores its own copy of the text when the owner exits, so clearing means giving the
  selection up explicitly (`X11Clipboard.Release`), never just ending the helper. GNOME offers no Wayland
  clipboard access to a program without a focused window, hence X11.
- `core.hooksPath` must stay `.githooks` (the template hook chains to the global gitleaks hook). Where
  that hook is missing it runs `gitleaks` itself, and blocks the push if gitleaks is not installed.
