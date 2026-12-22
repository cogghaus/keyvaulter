# keyvaulter

C# / .NET 10 console tool (xUnit tests) that stores a secret in Infisical without the value ever
being printed. README.md is the user-facing spec; read it first.

## Hard rules

1. Bug fixes need a failing test first.
2. Never push without green.
3. The pre-push hook auto-bumps the patch version (the `VERSION` file) and amends the tip commit,
   then aborts that push on purpose: run the same `git push` again. Do not bump manually for
   pushes. Minor and major bumps need the maintainer's approval. (`docs/VERSIONING.md`)
4. No emdashes.
5. The secret value never appears in stdout, stderr, a prompt or an exception message, on any
   command path. `SecretLeakTests` and `InfisicalClientTests` enforce it; keep exception text to
   operation, name and HTTP status.
6. This repo is public. No homelab specifics anywhere in it or its history: no real URLs, hostnames,
   ids, folder or environment names, machine names, user names or profile paths. They live in the
   local `%APPDATA%\keyvaulter\config.json`; only `config.example.json` (placeholders) is committed.
7. All console, clipboard and clock access goes through `IConsoleIO` / injected delegates, and the
   backend through `ISecretTarget`, so tests drive everything with fakes. No real network or
   credentials in tests.

## Commands

```sh
dotnet build
dotnet test tests/Keyvaulter.Tests/Keyvaulter.Tests.csproj
dotnet publish src/Keyvaulter -c Release -r win-x64 --self-contained false -p:PublishSingleFile=true -o <folder>
```

## Where things live

| Path | What |
|---|---|
| `src/Keyvaulter/` | Console app (assembly `keyvaulter`): `App` (commands, exit codes), `ArgParser`, `Rules`, `Config`, `InfisicalClient`, `SystemConsoleIO`, `Program` (wiring) |
| `tests/Keyvaulter.Tests/` | xUnit tests and fakes (`TestSupport.cs`) |
| `VERSION` | Single source of the version; the csproj reads it, `--version` prints it |
| `config.example.json` | Placeholder config; the real one is outside the repo |
| `docs/VERSIONING.md` | How the bump hook works |
| `.github/workflows/release.yml` | Tag `vX.Y.Z` on main: test, publish the exe and its SHA-256 as a GitHub release (README, "Release"). The Scoop manifest lives in the separate scoop-bucket repo |

## Known traps

- Exit codes: 0 ok, 2 usage or config, 3 refused, 4 backend (also any unexpected exception, with a
  generic message). Name and folder checks happen before any prompt.
- `RunAsync` decides from argv, before parsing, whether `--clip` or `-v` were given: the clipboard
  is cleared in a `finally` on every path, and the `-v` history warning is printed once up front.
- `add` duplicate check = `ISecretTarget.ListAllAsync` (whole environment, one recursive call,
  `SecretRef.Folder` is "" for the root); `rotate` and `remove` still look in the configured folders.
- `--stdin` needs `IConsoleIO.IsInputRedirected`; `baseUrl` must be https; creds values lose one
  pair of matching surrounding quotes.
- `core.hooksPath` must stay `.githooks` (the template hook chains to the global gitleaks hook).
