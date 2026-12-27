// Tests for bump-version.mjs and the pre-push hook. Run: node --test scripts/bump-version.test.mjs
// Every test builds throwaway git repos under os.tmpdir() (honours TEMP/TMPDIR) and removes them.
// Git is isolated from the machine config (no global hooksPath, no autocrlf surprises).

import { test, before, after } from 'node:test';
import assert from 'node:assert/strict';
import { spawnSync } from 'node:child_process';
import { mkdtempSync, mkdirSync, readFileSync, writeFileSync, rmSync, copyFileSync, existsSync, chmodSync, symlinkSync } from 'node:fs';
import { tmpdir } from 'node:os';
import { join, dirname } from 'node:path';
import { fileURLToPath } from 'node:url';

const HERE = dirname(fileURLToPath(import.meta.url));
const SCRIPT = join(HERE, 'bump-version.mjs');
const TEMPLATE_HOOK = join(HERE, '..', '.githooks', 'pre-push');

let sandbox;
let emptyGlobalConfig;

before(() => {
  sandbox = mkdtempSync(join(tmpdir(), 'bump-test-'));
  emptyGlobalConfig = join(sandbox, 'gitconfig');
  writeFileSync(emptyGlobalConfig, '');
});
after(() => rmSync(sandbox, { recursive: true, force: true }));

const gitEnv = () => ({
  ...process.env,
  GIT_CONFIG_GLOBAL: emptyGlobalConfig,
  GIT_CONFIG_NOSYSTEM: '1',
});

function run(cmd, args, cwd, env = {}) {
  return spawnSync(cmd, args, { cwd, encoding: 'utf8', env: { ...gitEnv(), ...env } });
}
function git(cwd, ...args) {
  const r = run('git', args, cwd);
  assert.equal(r.status, 0, `git ${args.join(' ')} failed: ${r.stderr}`);
  return r.stdout.trim();
}
function bump(cwd, ...args) {
  return run(process.execPath, [SCRIPT, ...args], cwd);
}

let counter = 0;
function newRepo(files) {
  const dir = join(sandbox, `repo${counter++}`);
  mkdirSync(dir, { recursive: true });
  git(dir, 'init', '-q', '-b', 'main');
  for (const k of ['user.name', 'user.email']) git(dir, 'config', k, 'test');
  git(dir, 'config', 'core.autocrlf', 'false');
  for (const [rel, content] of Object.entries(files)) {
    mkdirSync(dirname(join(dir, rel)), { recursive: true });
    writeFileSync(join(dir, rel), content);
  }
  git(dir, 'add', '-A');
  git(dir, 'commit', '-q', '-m', 'initial');
  return dir;
}
// A repo with a bare "remote" that already has the initial commit, tracking origin/main.
function newRepoWithRemote(files) {
  const dir = newRepo(files);
  const bare = join(sandbox, `remote${counter++}.git`);
  git(sandbox, 'init', '-q', '--bare', bare);
  git(dir, 'remote', 'add', 'origin', bare);
  git(dir, 'push', '-q', '-u', 'origin', 'main');
  return { dir, bare };
}
const pkg = (v, extra = {}) => JSON.stringify({ name: 'x', version: v, ...extra }, null, 2) + '\n';
const read = (dir, rel) => readFileSync(join(dir, rel), 'utf8');
const pkgVersion = (dir, rel = 'package.json') => JSON.parse(read(dir, rel)).version;
function commitChange(dir, name = 'change.txt', content = String(Math.random())) {
  writeFileSync(join(dir, name), content);
  git(dir, 'add', '-A');
  git(dir, 'commit', '-q', '-m', `edit ${name}`);
}

test('patch bump of root package.json (no git needed beyond the repo), formatting kept', () => {
  const dir = newRepo({ 'package.json': pkg('1.2.3') });
  const r = bump(dir);
  assert.equal(r.status, 0, r.stderr);
  assert.equal(pkgVersion(dir), '1.2.4');
  assert.equal(read(dir, 'package.json'), pkg('1.2.4'));
});

test('versionFiles: secondary package.json and VERSION files are SET to the new root version', () => {
  const dir = newRepo({
    'package.json': pkg('0.4.9', { versionFiles: ['console/package.json', 'apps/web/VERSION'] }),
    'console/package.json': pkg('0.0.1'),
    'apps/web/VERSION': '3.3.3\n',
  });
  const r = bump(dir);
  assert.equal(r.status, 0, r.stderr);
  assert.equal(pkgVersion(dir), '0.4.10');
  assert.equal(pkgVersion(dir, 'console/package.json'), '0.4.10');
  assert.equal(read(dir, 'apps/web/VERSION'), '0.4.10\n');
});

test('versionFiles entry that does not exist is an error and changes nothing', () => {
  const dir = newRepo({ 'package.json': pkg('1.0.0', { versionFiles: ['nope/package.json'] }) });
  const r = bump(dir);
  assert.equal(r.status, 2);
  assert.match(r.stderr, /not found/);
});

test('VERSION-file fallback when there is no package.json', () => {
  const dir = newRepo({ VERSION: '2.0.9\n' });
  const r = bump(dir);
  assert.equal(r.status, 0, r.stderr);
  assert.equal(read(dir, 'VERSION'), '2.0.10\n');
});

test('version.json fallback (no package.json, no VERSION): its "version" field is bumped', () => {
  const dir = newRepo({ 'version.json': '{ "version": "0.4.0" }\n' });
  const r = bump(dir);
  assert.equal(r.status, 0, r.stderr);
  assert.equal(JSON.parse(read(dir, 'version.json')).version, '0.4.1');
});

test('version.json source works with --amend and the double-bump rule', () => {
  const { dir } = newRepoWithRemote({ 'version.json': '{ "version": "0.4.0" }\n' });
  commitChange(dir);
  assert.equal(bump(dir, '--amend').status, 10);
  assert.equal(JSON.parse(git(dir, 'show', 'HEAD:version.json')).version, '0.4.1');
  assert.equal(bump(dir, '--amend').status, 0);
  assert.equal(JSON.parse(read(dir, 'version.json')).version, '0.4.1');
});

// A repo-local extension for files the generic rules cannot express (Android build.gradle,
// generated source files). It declares the files it writes and gets the new version.
const LOCAL_EXT = `import { readFileSync, writeFileSync } from 'node:fs';
import { join } from 'node:path';
export const files = ['android/build.gradle'];
export function apply({ root, version, previous }) {
  const p = join(root, 'android/build.gradle');
  const g = readFileSync(p, 'utf8');
  const code = Number(g.match(/versionCode (\\d+)/)[1]) + 1;
  writeFileSync(p, g.replace(/versionCode \\d+/, 'versionCode ' + code)
    .replace(/versionName "[^"]*"/, 'versionName "' + version + '"')
    .replace(/prev "[^"]*"/, 'prev "' + previous + '"'));
}
`;
const gradle = (name, code) => `versionCode ${code}\nversionName "${name}"\nprev "none"\n`;

test('local extension: scripts/bump-version.local.mjs gets the new and previous version', () => {
  const dir = newRepo({
    'package.json': pkg('0.1.73'),
    'scripts/bump-version.local.mjs': LOCAL_EXT,
    'android/build.gradle': gradle('0.1.73', 75),
  });
  copyFileSync(SCRIPT, join(dir, 'scripts', 'bump-version.mjs'));
  const r = run(process.execPath, [join(dir, 'scripts', 'bump-version.mjs')], dir);
  assert.equal(r.status, 0, r.stderr);
  assert.equal(read(dir, 'android/build.gradle'), 'versionCode 76\nversionName "0.1.74"\nprev "0.1.73"\n');
});

test('local extension with --amend: its files are staged into the amend and do not trip the dirty guard', () => {
  const { dir } = newRepoWithRemote({
    'package.json': pkg('0.1.73'),
    'scripts/bump-version.local.mjs': LOCAL_EXT,
    'android/build.gradle': gradle('0.1.73', 75),
  });
  copyFileSync(SCRIPT, join(dir, 'scripts', 'bump-version.mjs'));
  git(dir, 'add', '-A');
  git(dir, 'commit', '-q', '-m', 'add script');
  git(dir, 'push', '-q', 'origin', 'main');
  commitChange(dir);
  // a leftover edit to an extension-owned file must not block the amend
  writeFileSync(join(dir, 'android/build.gradle'), gradle('0.1.73', 75) + '// local note\n');
  const r = run(process.execPath, [join(dir, 'scripts', 'bump-version.mjs'), '--amend'], dir);
  assert.equal(r.status, 10, r.stdout + r.stderr);
  assert.match(git(dir, 'show', 'HEAD:android/build.gradle'), /versionCode 76\nversionName "0\.1\.74"/);
  assert.equal(git(dir, 'status', '--porcelain', '--untracked-files=no'), '');
});

test('local extension without a files list is an error', () => {
  const dir = newRepo({
    'package.json': pkg('1.0.0'),
    'scripts/bump-version.local.mjs': "export function apply() {}\n",
  });
  copyFileSync(SCRIPT, join(dir, 'scripts', 'bump-version.mjs'));
  const r = run(process.execPath, [join(dir, 'scripts', 'bump-version.mjs')], dir);
  assert.equal(r.status, 2);
  assert.match(r.stderr, /files/);
});

const throwingExt = "export const files = ['gen.txt'];\nexport function apply() { throw new Error('boom'); }\n";

test('local extension: apply() throwing or a broken module is exit 2 and the version files are restored', () => {
  for (const ext of [throwingExt, 'export const files = [;\n']) {
    const dir = newRepo({ 'package.json': pkg('1.0.0'), 'scripts/bump-version.local.mjs': ext, 'gen.txt': 'x\n' });
    const r = bump(dir);
    assert.equal(r.status, 2, r.stdout + r.stderr);
    assert.equal(read(dir, 'package.json'), pkg('1.0.0'));
  }
});

test('local extension: a files entry outside the repo is exit 2', () => {
  for (const bad of ['../outside.txt', '/abs/file.txt', 'C:/abs/file.txt']) {
    const ext = `export const files = [${JSON.stringify(bad)}];\nexport function apply() {}\n`;
    const dir = newRepo({ 'package.json': pkg('1.0.0'), 'scripts/bump-version.local.mjs': ext });
    const r = bump(dir);
    assert.equal(r.status, 2, `${bad}: ${r.stdout}${r.stderr}`);
  }
});

test('local extension: ./ prefixes and backslashes still count as owned for the dirty guard', () => {
  const ext = LOCAL_EXT.replace("['android/build.gradle']", "['.\\\\android\\\\build.gradle']");
  const { dir } = newRepoWithRemote({
    'package.json': pkg('0.1.73'),
    'scripts/bump-version.local.mjs': ext,
    'android/build.gradle': gradle('0.1.73', 75),
  });
  commitChange(dir);
  writeFileSync(join(dir, 'android/build.gradle'), gradle('0.1.73', 75) + '// local note\n');
  const r = bump(dir, '--amend');
  assert.equal(r.status, 10, r.stdout + r.stderr);
});

test('--amend: an extension file that cannot be staged is exit 2, nothing amended, retry does not double-bump', () => {
  const ext = "import { writeFileSync } from 'node:fs';\nimport { join } from 'node:path';\n" +
    "export const files = ['gen/ignored.txt'];\n" +
    "export function apply({ root, version }) { writeFileSync(join(root, 'gen/ignored.txt'), version); }\n";
  const { dir } = newRepoWithRemote({
    'package.json': pkg('1.0.0'),
    '.gitignore': 'gen/\n',
    'gen/.keep': '',
    'scripts/bump-version.local.mjs': ext,
  });
  commitChange(dir);
  const head = git(dir, 'rev-parse', 'HEAD');
  const r = bump(dir, '--amend');
  assert.equal(r.status, 2, r.stdout + r.stderr);
  assert.equal(git(dir, 'rev-parse', 'HEAD'), head);
  assert.equal(read(dir, 'package.json'), pkg('1.0.0'));
  assert.equal(git(dir, 'status', '--porcelain', '--untracked-files=no'), '');
});

test('a broken extension does not fail an --amend that has nothing to bump', () => {
  const { dir } = newRepoWithRemote({ 'package.json': pkg('1.0.0'), 'scripts/bump-version.local.mjs': 'export const files = [;\n' });
  const r = bump(dir, '--amend'); // HEAD == base
  assert.equal(r.status, 0, r.stdout + r.stderr);
});

test('no version source is a clean error', () => {
  const dir = newRepo({ 'README.md': 'hi\n' });
  assert.equal(bump(dir).status, 2);
});

test('--amend amends the tip commit: same commit count, same message, new SHA, bumped content', () => {
  const { dir } = newRepoWithRemote({ 'package.json': pkg('1.0.0', { versionFiles: ['console/package.json'] }), 'console/package.json': pkg('1.0.0') });
  commitChange(dir);
  const before = git(dir, 'rev-parse', 'HEAD');
  const count = git(dir, 'rev-list', '--count', 'HEAD');
  const r = bump(dir, '--amend');
  assert.equal(r.status, 10, r.stdout + r.stderr);
  assert.notEqual(git(dir, 'rev-parse', 'HEAD'), before);
  assert.equal(git(dir, 'rev-list', '--count', 'HEAD'), count);
  assert.equal(git(dir, 'log', '-1', '--format=%s'), 'edit change.txt');
  assert.equal(JSON.parse(git(dir, 'show', 'HEAD:package.json')).version, '1.0.1');
  assert.equal(JSON.parse(git(dir, 'show', 'HEAD:console/package.json')).version, '1.0.1');
  assert.equal(git(dir, 'status', '--porcelain', '--untracked-files=no'), '');
});

test('no double bump: re-running, or adding another commit before the push lands, does not bump again', () => {
  const { dir } = newRepoWithRemote({ 'package.json': pkg('1.0.0') });
  commitChange(dir);
  assert.equal(bump(dir, '--amend').status, 10);
  const afterFirst = git(dir, 'rev-parse', 'HEAD');
  // same push retried (e.g. gitleaks blocked it the first time)
  const again = bump(dir, '--amend');
  assert.equal(again.status, 0, again.stderr);
  assert.equal(git(dir, 'rev-parse', 'HEAD'), afterFirst);
  // user fixes something with a NEW commit and pushes again: still the same unpushed bump
  commitChange(dir, 'fix.txt');
  assert.equal(bump(dir, '--amend').status, 0);
  assert.equal(pkgVersion(dir), '1.0.1');
});

test('after the bumped commit reaches the remote, the next push bumps again', () => {
  const { dir } = newRepoWithRemote({ 'package.json': pkg('1.0.0') });
  commitChange(dir);
  assert.equal(bump(dir, '--amend').status, 10);
  git(dir, 'push', '-q', 'origin', 'main');
  commitChange(dir, 'next.txt');
  assert.equal(bump(dir, '--amend').status, 10);
  assert.equal(pkgVersion(dir), '1.0.2');
});

test('a manual minor bump in an unpushed commit is respected (no extra patch bump)', () => {
  const { dir } = newRepoWithRemote({ 'package.json': pkg('1.0.4') });
  writeFileSync(join(dir, 'package.json'), pkg('1.1.0'));
  git(dir, 'commit', '-q', '-am', 'minor');
  assert.equal(bump(dir, '--amend').status, 0);
  assert.equal(pkgVersion(dir), '1.1.0');
});

test('first push (no upstream/origin ref) and HEAD == base do not bump', () => {
  const dir = newRepo({ 'package.json': pkg('0.0.1') });
  assert.equal(bump(dir, '--amend').status, 0);
  assert.equal(pkgVersion(dir), '0.0.1');
  const { dir: d2 } = newRepoWithRemote({ 'package.json': pkg('0.0.1') });
  assert.equal(bump(d2, '--amend').status, 0);
  assert.equal(pkgVersion(d2), '0.0.1');
});

test('--amend refuses tracked changes in files it does not own, and leaves everything untouched', () => {
  const { dir } = newRepoWithRemote({ 'package.json': pkg('1.0.0'), 'src.txt': 'a\n' });
  commitChange(dir);
  writeFileSync(join(dir, 'src.txt'), 'dirty\n'); // unstaged, not ours
  const head = git(dir, 'rev-parse', 'HEAD');
  const r = bump(dir, '--amend');
  assert.equal(r.status, 3);
  assert.match(r.stderr, /src\.txt/);
  assert.equal(git(dir, 'rev-parse', 'HEAD'), head);
  assert.equal(pkgVersion(dir), '1.0.0');
  // staged change to a foreign file is refused too (amend would swallow it)
  git(dir, 'add', 'src.txt');
  assert.equal(bump(dir, '--amend').status, 3);
});

test('untracked files do not block --amend', () => {
  const { dir } = newRepoWithRemote({ 'package.json': pkg('1.0.0') });
  commitChange(dir);
  writeFileSync(join(dir, 'scratch.tmp'), 'x');
  assert.equal(bump(dir, '--amend').status, 10);
  assert.equal(existsSync(join(dir, 'scratch.tmp')), true);
});

test('template pre-push hook: amends then ABORTS the push; the retry pushes the bumped commit', (t) => {
  if (run('sh', ['-c', 'exit 0'], sandbox).status !== 0) return t.skip('sh not available');
  const { dir, bare } = newRepoWithRemote({ 'package.json': pkg('1.0.0') });
  mkdirSync(join(dir, 'scripts'));
  mkdirSync(join(dir, '.githooks'));
  copyFileSync(SCRIPT, join(dir, 'scripts', 'bump-version.mjs'));
  copyFileSync(TEMPLATE_HOOK, join(dir, '.githooks', 'pre-push'));
  try { chmodSync(join(dir, '.githooks', 'pre-push'), 0o755); } catch { /* windows */ }
  git(dir, 'add', '-A');
  git(dir, 'commit', '-q', '-m', 'add tooling');
  git(dir, 'push', '-q', 'origin', 'main'); // baseline (hook not active yet)
  git(dir, 'config', 'core.hooksPath', '.githooks');
  commitChange(dir);
  const remoteBefore = git(bare, 'rev-parse', 'main');

  const env = hookEnv(fakeGitleaks(0).bin);
  const first = run('git', ['push', 'origin', 'main'], dir, env);
  assert.notEqual(first.status, 0, 'first push must be aborted after the amend');
  assert.equal(git(bare, 'rev-parse', 'main'), remoteBefore, 'remote must be unchanged');
  assert.equal(pkgVersion(dir), '1.0.1');

  const second = run('git', ['push', 'origin', 'main'], dir, env);
  assert.equal(second.status, 0, second.stdout + second.stderr);
  assert.equal(git(bare, 'rev-parse', 'main'), git(dir, 'rev-parse', 'HEAD'));
  assert.equal(JSON.parse(git(bare, 'show', 'main:package.json')).version, '1.0.1');
});

// --- pre-push hook: the secret scan ---------------------------------------------------------
// HOME is an empty folder, so the machine's own shared hook is never found, and PATH holds only
// git, node, the basic tools and (when given) a stand-in gitleaks.
const NO_SH = process.platform === 'win32' && 'needs symlinks and a POSIX PATH';

function hookEnv(...extraPath) {
  const tools = join(sandbox, 'tools');
  if (!existsSync(tools)) {
    mkdirSync(tools);
    for (const t of ['git', 'sh', 'cat', 'awk', 'grep']) {
      const found = run('sh', ['-c', `command -v ${t}`], sandbox).stdout.trim();
      symlinkSync(found, join(tools, t));
    }
    symlinkSync(process.execPath, join(tools, 'node'));
    mkdirSync(join(sandbox, 'home'));
  }
  return { PATH: [...extraPath, tools].join(':'), HOME: join(sandbox, 'home') };
}
function fakeGitleaks(exitCode) {
  const bin = join(sandbox, `gitleaks${counter++}`);
  const log = join(bin, 'calls');
  mkdirSync(bin);
  writeFileSync(join(bin, 'gitleaks'), `#!/bin/sh\nprintf '%s\\n' "$*" >> '${log}'\nexit ${exitCode}\n`);
  chmodSync(join(bin, 'gitleaks'), 0o755);
  return { bin, calls: () => (existsSync(log) ? readFileSync(log, 'utf8').trim().split('\n') : []) };
}
function repoWithHook() {
  const { dir, bare } = newRepoWithRemote({ 'a.txt': 'a' });
  mkdirSync(join(dir, '.githooks'));
  copyFileSync(TEMPLATE_HOOK, join(dir, '.githooks', 'pre-push'));
  chmodSync(join(dir, '.githooks', 'pre-push'), 0o755);
  git(dir, 'config', 'core.hooksPath', '.githooks');
  git(dir, 'checkout', '-q', '-b', 'topic');
  git(dir, 'add', '-A');
  git(dir, 'commit', '-q', '-m', 'hook');
  return { dir, bare };
}
const pushed = (bare, ref) => run('git', ['rev-parse', '-q', '--verify', ref], bare).status === 0;

test('hook is executable in git, or Linux skips it', () => {
  assert.match(run('git', ['ls-files', '-s', '.githooks/pre-push'], join(HERE, '..')).stdout, /^100755 /);
});

test('hook: no shared hook and no gitleaks blocks the push and says why', { skip: NO_SH }, () => {
  const { dir, bare } = repoWithHook();
  const r = run('git', ['push', 'origin', 'topic'], dir, hookEnv());
  assert.notEqual(r.status, 0, 'an unscanned push must not go out');
  assert.match(r.stderr, /gitleaks/);
  assert.equal(pushed(bare, 'topic'), false);
});

test('hook: no shared hook, gitleaks scans exactly the new commits', { skip: NO_SH }, () => {
  const { dir, bare } = repoWithHook();
  const g = fakeGitleaks(0);
  const r = run('git', ['push', 'origin', 'topic'], dir, hookEnv(g.bin));
  assert.equal(r.status, 0, r.stderr);
  assert.equal(pushed(bare, 'topic'), true);
  assert.equal(g.calls().length, 1);
  assert.match(g.calls()[0], new RegExp(`--redact.*${git(dir, 'rev-parse', 'HEAD')} --not --remotes=origin`));
});

test('hook: a finding on any pushed ref blocks the push', { skip: NO_SH }, () => {
  const { dir, bare } = repoWithHook();
  git(dir, 'tag', 'v9.9.9');
  const r = run('git', ['push', 'origin', 'topic', 'v9.9.9'], dir, hookEnv(fakeGitleaks(1).bin));
  assert.notEqual(r.status, 0);
  assert.equal(pushed(bare, 'topic'), false);
  assert.equal(pushed(bare, 'v9.9.9'), false);
});

test('hook: deleting a remote branch needs no scan', { skip: NO_SH }, () => {
  const { dir, bare } = repoWithHook();
  const g = fakeGitleaks(0);
  assert.equal(run('git', ['push', 'origin', 'topic'], dir, hookEnv(g.bin)).status, 0);
  const r = run('git', ['push', 'origin', ':topic'], dir, hookEnv(g.bin));
  assert.equal(r.status, 0, r.stderr);
  assert.equal(pushed(bare, 'topic'), false);
  assert.equal(g.calls().length, 1);
});

test('hook: the shared hook still wins, and its refusal blocks the push', { skip: NO_SH }, () => {
  const { dir, bare } = repoWithHook();
  const g = fakeGitleaks(0);
  const env = hookEnv(g.bin);
  const home = join(sandbox, `home${counter++}`);
  mkdirSync(join(home, 'dev', '_git-hooks'), { recursive: true });
  writeFileSync(join(home, 'dev', '_git-hooks', 'pre-push'), 'cat >&2\nexit 1\n');
  const r = run('git', ['push', 'origin', 'topic'], dir, { ...env, HOME: home });
  assert.notEqual(r.status, 0);
  assert.match(r.stderr, /refs\/heads\/topic/, 'the shared hook gets the ref lines');
  assert.equal(pushed(bare, 'topic'), false);
  assert.deepEqual(g.calls(), []);
});
