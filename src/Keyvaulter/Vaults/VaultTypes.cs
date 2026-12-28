namespace Keyvaulter;

/// <summary>The kinds of vault kv can talk to. To add one, see docs/ADDING-A-VAULT.md.</summary>
public static class VaultTypes
{
    /// <summary>The config's "type" value, and what reads that kind's own keys from the vault block.</summary>
    public static readonly IReadOnlyDictionary<string, Func<VaultSection, VaultSettings>> All =
        new Dictionary<string, Func<VaultSection, VaultSettings>>(StringComparer.Ordinal)
        {
            ["infisical"] = InfisicalConfig.Read,
            ["openbao"] = OpenBaoConfig.ReadOpenBao,
            ["hashicorp-vault"] = OpenBaoConfig.ReadHashiCorp,
        };
}

/// <summary>One kind of vault's own settings, checked when the config is loaded.</summary>
public abstract record VaultSettings
{
    /// <summary>Read the credentials and make the client. Throws ConfigException. No network call here.</summary>
    public abstract ISecretTarget Open(VaultServices services);
}

/// <summary>What a vault gets from kv: an HTTP client that trusts the right certificates, and its credentials file.</summary>
public sealed record VaultServices(HttpClient Http, Func<string, string?> GetEnv)
{
    /// <summary>The named values from a KEY=VALUE file. Throws ConfigException if one is missing or empty.</summary>
    public IReadOnlyDictionary<string, string> ReadCreds(string path, params string[] keys) =>
        CredsFile.Load(ConfigLoader.ExpandPath(path, GetEnv), keys);
}

/// <summary>Where kv may act in a vault. The same for every kind; kv checks it before calling the vault.</summary>
public sealed record VaultScope(
    IReadOnlyList<string> Folders,
    string DefaultFolder,
    string DefaultEnvironment,
    IReadOnlyList<string> Environments);
