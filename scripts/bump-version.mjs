#!/usr/bin/env node
// bump-version.mjs - bump the PATCH version of a repo. Node >= 18, no dependencies.
//
// Usage:
//   node scripts/bump-version.mjs            bump the working tree files only (manual use, `npm run bump`)
//   node scripts/bump-version.mjs --amend    pre-push mode: bump, stage, amend the tip commit (see below)
//   --base <ref>                             ref that represents "what the remote already has"
//                                            (default: @{upstream}, then origin/main)
//
// Version source (first match wins):
//   1. root package.json "version"
//   2. root VERSION file (non-Node repos: Go, C#, Godot, ...)
//   3. root version.json "version" (e.g. read by MSBuild in Directory.Build.props)
//
// Secondary files: an optional "versionFiles" array in the root package.json or version.json (a VERSION
// file cannot carry one). Each entry is a path relative to the repo root.
// A *.json entry gets its "version" field set; anything else (e.g. console/VERSION) is overwritten with
// the version plus a newline. Secondary files are SET to the new root version, never bumped
// independently, so they cannot drift.
//
// Repo-local extension: an optional scripts/bump-version.local.mjs for files the rules above cannot
// express (Android build.gradle versionName/versionCode, a generated BuildVersion.cs). It must export
//   files: string[]                          every repo-relative path apply() may write
//   apply({ root, version, previous })       write them for the new version
// The files are staged into the --amend like versionFiles and do not trip the dirty-tree guard. This
// script stays identical across repos; only the extension is per repo.
//
// Exit codes:
//   0   nothing to do (or plain bump succeeded, or --amend decided to skip)
//   10  --amend bumped and amended the tip commit. The hook turns this into "abort the push, run it again".
//   2   usage or data error (no version source, bad semver, missing versionFiles entry)
//   3   --amend refused: tracked changes outside the files this script owns
//
// DOUBLE-BUMP RULE (--amend only), deliberately simple and stateless:
//   Compare the version committed at HEAD with the version committed at the base ref (what the remote
//   already has). If they DIFFER, an unpushed commit already carries a bump (ours from an earlier
//   attempt, or a manual minor/major bump) so do nothing. If they are EQUAL, bump once.
//   If the base ref cannot be resolved (first push of a new repo) or HEAD IS the base commit
//   (nothing new to push), do nothing: the initial version is the first release.
//   No marker in commit messages, no state files; the remote's own version is the reference, so
//   re-running after a blocked or aborted push is always safe, and a manual minor bump is respected.
//
// WHY THE HOOK ABORTS AFTER AN AMEND: git decides which commit SHA a push sends BEFORE it runs
// pre-push. Amending inside the hook therefore does NOT ship the amended commit: the remote gets the
// old, unbumped commit and local main diverges. (Verified empirically 2026-10-05.) So the hook
// amends, aborts with a clear message, and the second `git push` finds HEAD already bumped and
// pushes it. Never uses --no-verify.

import { execFileSync } from 'node:child_process';
import { existsSync, readFileSync, rmSync, writeFileSync } from 'node:fs';
import { join, posix, resolve } from 'node:path';
import { pathToFileURL } from 'node:url';

const SEMVER = /^(\d+)\.(\d+)\.(\d+)$/;

function fail(code, msg) {
  console.error(`bump-version: ${msg}`);
  process.exit(code);
}

function git(args, opts = {}) {
  const out = execFileSync('git', args, {
    cwd: opts.cwd,
    encoding: 'utf8',
    stdio: ['ignore', 'pipe', opts.quiet ? 'ignore' : 'pipe'],
  });
  // raw: porcelain output has a meaningful leading space (" M file"); trimming eats the status column
  return opts.raw ? out : out.trim();
}

function tryGit(args, cwd) {
  try {
    return git(args, { cwd, quiet: true });
  } catch {
    return null;
  }
}

function parseArgs(argv) {
  const out = { amend: false, base: null };
  for (let i = 0; i < argv.length; i++) {
    const a = argv[i];
    if (a === '--amend') out.amend = true;
    else if (a === '--base') out.base = argv[++i];
    else fail(2, `unknown argument: ${a}`);
  }
  return out;
}

// --- file helpers -----------------------------------------------------------------------

function detectIndent(text) {
  const m = text.match(/^([ \t]+)\S/m);
  return m ? m[1] : '  ';
}

function readJson(path) {
  const text = readFileSync(path, 'utf8');
  return { text, data: JSON.parse(text) };
}

function writeJsonVersion(path, version) {
  const { text, data } = readJson(path);
  data.version = version;
  const eol = text.includes('\r\n') ? '\r\n' : '\n';
  let out = JSON.stringify(data, null, detectIndent(text));
  if (eol === '\r\n') out = out.replace(/\n/g, '\r\n');
  writeFileSync(path, out + eol);
}

function writeVersionFile(path, version) {
  writeFileSync(path, version + '\n');
}

function parseVersionText(text, label) {
  const v = String(text).trim();
  if (!SEMVER.test(v)) fail(2, `${label}: "${v}" is not plain MAJOR.MINOR.PATCH`);
  return v;
}

// Locate the version source in a given root. Returns { kind: 'package'|'version'|'json', file, version, versionFiles }.
function readSource(root) {
  const pkg = join(root, 'package.json');
  if (existsSync(pkg)) {
    const { data } = readJson(pkg);
    if (typeof data.version === 'string') {
      const files = Array.isArray(data.versionFiles) ? data.versionFiles : [];
      return {
        kind: 'package',
        file: 'package.json',
        version: parseVersionText(data.version, 'package.json version'),
        versionFiles: files,
      };
    }
  }
  const vf = join(root, 'VERSION');
  if (existsSync(vf)) {
    return {
      kind: 'version',
      file: 'VERSION',
      version: parseVersionText(readFileSync(vf, 'utf8'), 'VERSION'),
      versionFiles: [],
    };
  }
  const vj = join(root, 'version.json');
  if (existsSync(vj)) {
    const { data } = readJson(vj);
    if (typeof data.version === 'string') {
      return {
        kind: 'json',
        file: 'version.json',
        version: parseVersionText(data.version, 'version.json version'),
        versionFiles: Array.isArray(data.versionFiles) ? data.versionFiles : [],
      };
    }
  }
  fail(2, 'no version source: need a root package.json or version.json with "version", or a root VERSION file');
}

// Version as COMMITTED at a git ref ('HEAD', 'origin/main'). null if it cannot be determined.
function versionAtRef(root, ref, source) {
  const show = (p) => tryGit(['show', `${ref}:${p}`], root);
  const content = show(source.file);
  if (content === null) return null;
  try {
    if (source.kind === 'package' || source.kind === 'json') {
      const v = JSON.parse(content).version;
      return typeof v === 'string' ? v : null;
    }
    return content.trim();
  } catch {
    return null;
  }
}

function bumpPatch(v) {
  const [, maj, min, pat] = v.match(SEMVER);
  return `${maj}.${min}.${Number(pat) + 1}`;
}

// Repo-relative, forward slashes, no "./"; null if absolute or outside the repo.
function normRel(f) {
  const s = f.trim().replace(/\\/g, '/');
  if (s.startsWith('/') || /^[A-Za-z]:/.test(s)) return null;
  const n = posix.normalize(s);
  return n === '.' || n === '..' || n.startsWith('../') ? null : n;
}

// The optional repo-local extension, or null. Exits 2 if it does not load or honour the contract.
async function loadLocal(root) {
  const p = join(root, 'scripts', 'bump-version.local.mjs');
  if (!existsSync(p)) return null;
  let mod;
  try {
    mod = await import(pathToFileURL(p).href);
  } catch (e) {
    fail(2, `scripts/bump-version.local.mjs failed to load: ${e.message}`);
  }
  if (!Array.isArray(mod.files) || !mod.files.every((f) => typeof f === 'string') || typeof mod.apply !== 'function') {
    fail(2, 'scripts/bump-version.local.mjs must export files (string[]) and apply({ root, version, previous })');
  }
  const files = mod.files.map(normRel);
  const bad = mod.files.filter((f, i) => files[i] === null);
  if (bad.length) fail(2, `scripts/bump-version.local.mjs: files must be repo-relative paths inside the repo: ${bad.join(', ')}`);
  return { files, apply: mod.apply };
}

// Contents of each path now (null = absent), and a function that puts them back.
function snapshot(root, rels) {
  const saved = rels.map((rel) => {
    const p = resolve(root, rel);
    return [p, existsSync(p) ? readFileSync(p) : null];
  });
  return () => {
    for (const [p, data] of saved) {
      if (data === null) rmSync(p, { force: true });
      else writeFileSync(p, data);
    }
  };
}

// Writes the new version everywhere and returns { owned, restore }. On any failure it puts every owned
// file back as it was and exits 2, so a retry starts from the same version and cannot double-bump.
async function applyVersion(root, source, local, version) {
  for (const rel of source.versionFiles) {
    if (!existsSync(resolve(root, rel))) fail(2, `versionFiles entry not found: ${rel}`);
  }
  const owned = [source.file, ...source.versionFiles.map((f) => f.replace(/\\/g, '/')), ...(local ? local.files : [])];
  const restore = snapshot(root, owned);
  try {
    if (source.kind === 'version') writeVersionFile(join(root, 'VERSION'), version);
    else writeJsonVersion(join(root, source.file), version);
    for (const rel of source.versionFiles) {
      const p = resolve(root, rel);
      if (rel.toLowerCase().endsWith('.json')) writeJsonVersion(p, version);
      else writeVersionFile(p, version);
    }
    if (local) await local.apply({ root, version, previous: source.version });
  } catch (e) {
    restore();
    fail(2, `could not write the new version, files restored: ${e.message}`);
  }
  return { owned, restore };
}

// --- main -------------------------------------------------------------------------------

const args = parseArgs(process.argv.slice(2));
const toplevel = tryGit(['rev-parse', '--show-toplevel'], process.cwd());
const root = toplevel ? resolve(toplevel) : process.cwd();
const source = readSource(root);

if (!args.amend) {
  const next = bumpPatch(source.version);
  await applyVersion(root, source, await loadLocal(root), next);
  console.log(`bump-version: ${source.version} -> ${next}`);
  process.exit(0);
}

// ---- --amend mode ----
if (!toplevel) fail(2, '--amend needs a git repository');
if (tryGit(['rev-parse', '--verify', 'HEAD'], root) === null) fail(2, '--amend needs at least one commit');

const baseRef = [args.base, '@{upstream}', 'origin/main'].filter(Boolean).find(
  (r) => tryGit(['rev-parse', '--verify', '--quiet', `${r}^{commit}`], root) !== null,
);
if (!baseRef) {
  console.log('bump-version: no base ref (first push); not bumping');
  process.exit(0);
}
const headSha = git(['rev-parse', 'HEAD'], { cwd: root });
const baseSha = git(['rev-parse', `${baseRef}^{commit}`], { cwd: root });
if (headSha === baseSha) {
  console.log(`bump-version: HEAD equals ${baseRef}; nothing to push, not bumping`);
  process.exit(0);
}
const headVersion = versionAtRef(root, 'HEAD', source);
const baseVersion = versionAtRef(root, baseRef, source);
if (headVersion !== null && baseVersion !== null && headVersion !== baseVersion) {
  console.log(`bump-version: HEAD (${headVersion}) already differs from ${baseRef} (${baseVersion}); not bumping again`);
  process.exit(0);
}

// Loaded only now, so a broken extension cannot fail a push that has nothing to bump.
const local = await loadLocal(root);

// Dirty-tree guard: `git commit --amend` would sweep any staged change into the tip commit, and an
// unstaged change to a file we do not own is a sign the user is mid-edit. Untracked files are ignored.
const ownedSet = new Set([
  'package.json',
  source.file,
  ...source.versionFiles.map((f) => f.replace(/\\/g, '/')),
  ...(local ? local.files : []),
]);
const dirty = git(['status', '--porcelain', '--untracked-files=no'], { cwd: root, raw: true })
  .split('\n')
  .filter(Boolean)
  .map((l) => l.slice(3).replace(/^"|"$/g, ''))
  .filter((p) => !ownedSet.has(p));
if (dirty.length) {
  fail(3, `refusing to amend: tracked changes in files this script does not own:\n  ${dirty.join('\n  ')}\nCommit or stash them, then push again.`);
}

const next = bumpPatch(source.version);
const { owned, restore } = await applyVersion(root, source, local, next);
try {
  git(['add', '--', ...owned], { cwd: root });
} catch (e) {
  restore();
  tryGit(['reset', '-q', '--', ...owned], root);
  fail(2, `could not stage ${owned.join(', ')} (gitignored or missing?); files restored, nothing amended:\n${e.message}`);
}
git(['commit', '--amend', '--no-edit'], { cwd: root });
console.log(`bump-version: ${source.version} -> ${next}, tip commit amended`);
process.exit(10);
