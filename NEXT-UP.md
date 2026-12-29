# Next up

## Before 1.0

- [ ] A few weeks of normal use without a surprise in the commands, the config format or the exit codes, since 1.0
      promises to keep them.
- [ ] Try `copy` and `--clip` by hand on Windows. Since the Linux work they have only had automated tests.
- [ ] Windows: a terminal with nested jobs can end the clear helper early
      ([#2](https://github.com/cogghaus/keyvaulter/issues/2)). Fix it, or keep it as a documented limit.

## Later, if somebody needs it

- [ ] OpenBao and HashiCorp Vault: namespaces, and AppRole at another path than `approle`.
- [ ] More kinds of vault, such as Azure Key Vault or AWS Secrets Manager (`docs/ADDING-A-VAULT.md`).
- [ ] A native build (Native AOT), so that kv does not need the .NET runtime.
- [ ] A Linux ARM build.
- [ ] macOS: `copy` and `--clip` need their own clipboard code.
- [ ] Try the LLM skill (`skills/keyvaulter`) with a few assistants.

## Blocked / waiting on

- Nothing.

_Last updated: 2026-12-29_
