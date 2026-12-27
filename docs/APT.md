# The apt repository

`.github/workflows/apt.yml` publishes a release as a signed apt repository on GitHub Pages. The release
workflow starts it after every release. It takes `keyvaulter-linux-x64` from that release, builds the
`.deb` (`scripts/build-deb.sh`), signs a repository holding just that version
(`scripts/build-apt-repo.sh`) and replaces the site with it. To publish again, run the workflow by hand on
`main`; its `tag` input picks an older release.

If it fails, the GitHub release is not affected, and apt users simply stay on the version they have.

## The signing key

Everyone who installed from this repository trusts the key to install software as root. It lives in two
places only:

- the secrets store, as `KEYVAULTER_APT_SIGNING_KEY`: the master copy, put there with keyvaulter
- GitHub, as `APT_SIGNING_KEY` in the `github-pages` environment, which only `main` may use. GitHub's
  runners cannot be assumed to reach a private secrets store, so they need their own copy.

It is stored as one line of base64, because `--stdin` reads one line.

## Set up once

1. In the repository on GitHub, Settings > Pages > Source: **GitHub Actions**.
2. Settings > Environments > `github-pages` (create it if it is not there). Under deployment branches,
   allow only `main`.
3. Make the key and store it. It is never shown, and the only file is in a temporary folder:

   ```sh
   export GNUPGHOME="$(mktemp -d)"
   gpg --batch --passphrase '' --quick-generate-key 'keyvaulter apt repository' ed25519 sign never
   gpg --batch --export-secret-keys | base64 -w0 | kv add -i -n KEYVAULTER_APT_SIGNING_KEY --stdin
   ```

   When kv says `created`, delete the temporary folder:

   ```sh
   gpgconf --kill all; rm -r "$GNUPGHOME"; unset GNUPGHOME
   ```

4. Copy it to GitHub: open Settings > Environments > `github-pages` > Add environment secret, name it
   `APT_SIGNING_KEY`, run the line below and paste it as the value.

   ```sh
   kv copy -i KEYVAULTER_APT_SIGNING_KEY --clear 120
   ```

5. Run the **apt** workflow on `main` (Actions > apt > Run workflow).

## Replace the key

If the key may have leaked, do step 3 with `kv rotate` in place of `kv add`, then steps 4 and 5. Every
machine then has to fetch the new `keyvaulter.asc` (README, "Linux"); until it does, `apt update` reports
a signature error for this repository and installs nothing from it.
