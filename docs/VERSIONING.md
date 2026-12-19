# Versioning

Every project shows its version in the UI and bumps the PATCH version on every push to `main`.

## Bump rules

| Bump | Who | When |
|---|---|---|
| Patch (x.y.N) | Automatic, `scripts/bump-version.mjs --amend` from `.githooks/pre-push` | Any push to `main` with new commits |
| Minor (x.N.0) | Manual, **propose it with a rationale; the maintainer approves** | New user-visible capability |
| Major (N.0.0) | Manual, **always ask first** | Breaking change |

Do not bump by hand for a normal push. For a minor or major bump, edit the version in the same
commit as the change; the script sees that HEAD's version already differs from the remote and does
not add a patch bump on top.

## How the bump works

- Source of truth, first match wins: root `package.json` `"version"`; for non-Node repos a root
  `VERSION` file; else a root `version.json` `"version"` (chronoglyph: MSBuild reads it in
  `Directory.Build.props`).
- Extra files: list them in the root `package.json` (or `version.json`):
  ```json
  { "version": "0.0.1", "versionFiles": ["console/package.json", "packages/web/package.json"] }
  ```
  They are **set** to the new root version (never bumped independently, so they cannot drift).
  Entries ending in `.json` get their `version` field set; anything else is overwritten with the
  version and a newline.
- Anything those rules cannot express (Android `build.gradle` `versionName` plus a monotonic
  `versionCode`, a generated `BuildVersion.cs`) goes in an optional repo-local
  `scripts/bump-version.local.mjs`, so `bump-version.mjs` itself stays identical in every repo:
  ```js
  export const files = ['android/app/build.gradle'];        // every path apply() may write
  export function apply({ root, version, previous }) { /* write them for `version` */ }
  ```
  Its files are staged into the amend like `versionFiles` and do not trip the dirty-tree guard.
  A missing or malformed `files` export is an error (exit 2).
- `npm run bump` style manual use: `node scripts/bump-version.mjs` bumps the working tree only.
- Hook use: `node scripts/bump-version.mjs --amend` stages the owned files and runs
  `git commit --amend --no-edit` (never `--no-verify`).

### Double-bump rule

Compare the version committed at `HEAD` with the version committed at the base ref (`@{upstream}`,
else `origin/main`, i.e. what the remote already has):

- Different: an unpushed commit already carries a bump (ours from an earlier attempt, or a manual
  minor/major). **Do nothing.**
- Equal: **bump once.**
- No base ref (first push of a new repo), or `HEAD` is the base commit: **do nothing.**

There is no marker in commit messages and no state file, so a push retried after a failed gitleaks
scan, or after you added a fix commit, never bumps twice.

### Why the hook aborts the first push

Git decides which commit SHA a push will send **before** it runs `pre-push`. Amending inside the hook
changes your local branch but the push still sends the old, unbumped commit, leaving local and remote
diverged (verified on git 2.55). So the hook amends, **aborts with a message**, and you run the same
`git push` again; the second run sees HEAD already bumped and pushes it. Expect exactly one
"push aborted on purpose" per batch of new work.

## Getting the version into the UI

### Vite (React and friends), the house standard

```ts
// vite.config.ts
import { readFileSync } from 'node:fs';
const pkg = JSON.parse(readFileSync(new URL('./package.json', import.meta.url), 'utf8'));
export default defineConfig({
  define: { __APP_VERSION__: JSON.stringify(pkg.version) },
});
```

```ts
// src/vite-env.d.ts
declare const __APP_VERSION__: string;
```

Render it somewhere always visible (footer, settings, about): `v{__APP_VERSION__}`.

### Next.js

```js
// next.config.mjs
import pkg from './package.json' with { type: 'json' };
export default { env: { NEXT_PUBLIC_APP_VERSION: pkg.version } };
```

Read `process.env.NEXT_PUBLIC_APP_VERSION` in components.

### Go

```go
// main.go
var version = "dev" // overridden at build time
```

```sh
go build -ldflags "-X main.version=$(cat VERSION)" ./cmd/server
```

In the Dockerfile pass it as a build arg (`ARG VERSION`), and expose it at `/healthz` or `/version`
and in the UI if there is one.

### Other

Read the `VERSION` file at runtime or generate a constant at build time (`lib/version.ts`,
`BuildVersion.cs`). Whatever the mechanism, the number the user sees must come from the same
file the bump script edits.

## Container images

The image carries the **commit** (label `org.opencontainers.image.revision`), not the version; the
version is inside the app. See `docs/DEPLOYMENT.md` for proving which commit is running.
