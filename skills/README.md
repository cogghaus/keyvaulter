# Skill for AI assistants

[`keyvaulter/SKILL.md`](keyvaulter/SKILL.md) tells an assistant to have you store secrets with `kv` instead of
pasting them into the chat. It is plain Markdown and works with any assistant that takes instructions.

**Claude Code**, for all your projects:

```sh
mkdir -p ~/.claude/skills/keyvaulter
curl -fsSL -o ~/.claude/skills/keyvaulter/SKILL.md https://raw.githubusercontent.com/cogghaus/keyvaulter/main/skills/keyvaulter/SKILL.md
```

Run the `curl` line again to update it.

**Other assistants:** put the text below the `---` header in whatever file or setting holds your standing
instructions, such as `AGENTS.md`.

A skill is guidance, not a lock: it makes an assistant far less likely to ask for a secret, but it cannot stop you
from pasting one.
