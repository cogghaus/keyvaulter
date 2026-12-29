# Adding a kind of vault

This guide is for anyone who wants kv to support another secrets store. You add one folder, one line in a
table and one test class. No command, prompt or clipboard code changes.

Before a large piece of work, open an issue to say which vault you are adding.

## Kinds in this version

<!-- generated:vault-types -->
- `hashicorp-vault`
- `infisical`
- `openbao`
<!-- /generated -->

`src/Keyvaulter/Vaults/Infisical/` and `src/Keyvaulter/Vaults/OpenBao/` are the examples to copy. The second shows
a vault without environments of its own.

## 1. Decide how your vault maps to kv

kv thinks in **environment**, **folder** and **NAME**. Your vault may not. Write the mapping down first,
because it is the hard part and it cannot change later without breaking people's configs.

- **No folders or environments?** Use a path or name prefix, such as `prod/folder/NAME`. Never let two
  different places map to the same one.
- **Names with limits?** kv names are `UPPER_SNAKE_CASE`. If your vault forbids underscores, translate in both
  directions without losing anything, so that `list` shows the name the user typed.
- **Old versions kept?** `DeleteAsync` must make the secret unreadable. Say in the user guide whether the
  vault can still bring it back.

## 2. Read your settings

Create `src/Keyvaulter/Vaults/<Kind>/<Kind>Config.cs`: a record that derives from `VaultSettings`, with a
`Read` method that takes your own keys from the vault block, and `Open`, which loads the credentials and
makes the client. kv has already read the shared keys (`name`, `alias`, `default`, `folders`, `environments`
and their defaults, `caPath`).

`VaultSection` reads a key and reports a missing one by vault and key. Send credentials only to a URL that
came through `HttpsUrl`. It offers:

<!-- generated:section-helpers -->
- `Error(problem)`
- `HttpsUrl(key)`
- `List(key)`
- `OptionalStr(key)`
- `Str(key)`
<!-- /generated -->

Secrets belong in the file that `credsPath` names, never in `config.json`. `VaultServices.ReadCreds` reads it.

## 3. Write the client

Create `src/Keyvaulter/Vaults/<Kind>/<Kind>Client.cs` and implement this:

<!-- generated:interface -->
```csharp
public interface ISecretTarget
{
    /// <summary>Names only, for the given folders of one environment. Absent folders are skipped.</summary>
    Task<IReadOnlyList<SecretRef>> ListAsync(string environment, IReadOnlyList<string> folders, CancellationToken ct = default);

    /// <summary>
    /// Names only, for the WHOLE environment in one call (recursive from the root path), whether or not
    /// the folder is configured. SecretRef.Folder is the path without a leading slash: "" for the root,
    /// "alpha" for /alpha, "alpha/sub" for a subfolder.
    /// </summary>
    Task<IReadOnlyList<SecretRef>> ListAllAsync(string environment, CancellationToken ct = default);

    /// <summary>Create, read back, verify. Throws SecretBackendException on any failure.</summary>
    Task<WriteResult> CreateAsync(string name, string folder, string environment, string value, CancellationToken ct = default);

    /// <summary>Update, read back, verify. Throws SecretBackendException on any failure.</summary>
    Task<WriteResult> UpdateAsync(string name, string folder, string environment, string value, CancellationToken ct = default);

    /// <summary>
    /// Read one secret's value. Throws SecretBackendException on any failure; the message carries
    /// operation, name and HTTP status only, never the value.
    /// </summary>
    Task<string> ReadAsync(string name, string folder, string environment, CancellationToken ct = default);

    Task DeleteAsync(string name, string folder, string environment, CancellationToken ct = default);
}
```
<!-- /generated -->

Rules that a review will hold you to:

- **Never leak.** No value, credential or response body in an exception, not even as an inner exception.
- **Verify every write.** Read the secret back and compare it before you report success.
- **Use `VaultServices.Http`, wrapped in `VaultHttp`.** It has the timeout, turns network and JSON errors into safe
  messages, and tests can replace it. It also applies `caPath`.
- **Avoid new packages.** A plain HTTP client is easier to review than a vendor SDK in a tool that handles
  secrets. If you need one, explain why in the pull request.

## 4. Add it to the table

One line in `src/Keyvaulter/Vaults/VaultTypes.cs`. The key is what users write as `type`:

```csharp
["yourvault"] = YourVaultConfig.Read,
```

## 5. Pass the shared tests

Create `tests/Keyvaulter.Tests/Vaults/<Kind>ContractTests.cs`, derived from `VaultContractTests`, with an
in-memory fake of your vault's API. `InfisicalContractTests.cs` does it in about 50 lines. You then get these
checks for free:

<!-- generated:contract -->
- A created secret can be listed and read
- A deleted secret is gone and its neighbours stay
- A failure never repeats a value or a credential
- A write that was stored wrong is noticed
- An empty vault lists nothing
- An update replaces the value
- Awkward values survive the round trip
- List covers only the asked folders and skips absent ones
- ListAll covers the whole environment and no other
- Reading or removing a missing secret fails
<!-- /generated -->

Tests use no real network and no real credentials. Also run your client against a real server by hand, and
say in the pull request which version you used and what you tried. If the server can run as a throwaway, add a
script like `scripts/smoke-openbao.sh`.

## 6. Document it

Add a `### yourvault` section with a complete example config to [USER-GUIDE.md](USER-GUIDE.md), then run:

```sh
dotnet test tests/Keyvaulter.Tests/Keyvaulter.Tests.csproj
```

The first run rewrites the generated blocks in the guides and fails so that you notice; commit them and run it
again. It also fails if your kind has no section, if the example config does not load, or if an example command
is not valid.
