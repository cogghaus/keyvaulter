---
name: keyvaulter
description: Use when a task needs a password, API key, token or other secret to be created, stored, changed, looked up or removed, or when the user is about to paste one into the chat. Has the user hand it to their vault with the kv (keyvaulter) command line, so the value never enters the conversation.
---

# Handling secrets with kv

`kv` stores a secret in the user's vault and prints only its name, length and a fingerprint. Your job is to
give the user the right command. You never need the value.

## Rules

1. **Never ask for a secret in the chat**, and never offer to store one that the user would paste to you.
2. **Give the command and let the user run it** whenever kv will ask for a value. They type it at the hidden
   prompt in their own terminal, not in one that you control or can read.
3. **Never put a value in a command.** Do not use `-v`: it lands in the shell history.
4. **Never try to see a value.** Do not read the clipboard after `kv copy`, open the credentials file, or print
   a variable that holds a secret.
5. **Ask before `rotate` or `remove`.** Both change something that may be in use. Never pass `--confirm` for the
   user unless they asked for that removal.

If a secret was pasted into the chat anyway, say that it should be treated as exposed. The user should replace
it where it was issued, then store the new one with `kv rotate`. Do not repeat it.

## What to give the user

| They want to | Command |
|---|---|
| Store a secret they have | `kv add -n NAME` |
| Store one they just copied | `kv add -n NAME --clip` |
| Use a secret somewhere | `kv copy NAME`, then paste within 30 seconds |
| Replace a value | `kv rotate -n NAME` |
| See which secrets exist | `kv list` |
| Remove one | `kv remove -n NAME` |

Names are `UPPER_SNAKE_CASE`. Add `-e ENV` or `-f FOLDER` only when the user names one. Add a vault flag only
when they have several vaults and name one.

If you can run commands, you may run `kv list` and `kv --version` yourself, since they show no values. You may
also store a new random value without seeing it, if the user asked for one:

```sh
openssl rand -base64 32 | kv add -n NAME --stdin
```

In code and config, refer to a secret by its name, and read it from the environment or the vault at run time.

## Example

User: "I need to add my Stripe key to the project."

You: "Run this in your own terminal and paste the key at the hidden prompt. Don't send it here."

```sh
kv add -n STRIPE_API_KEY
```

"Tell me when it says `created`. I'll use the name `STRIPE_API_KEY` in the code."

## If it fails

kv's messages never hold a value, so the user can paste them to you. Exit codes are in the help below. If kv is
missing or not set up, point them to
https://github.com/cogghaus/keyvaulter/blob/main/docs/USER-GUIDE.md.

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
