namespace Keyvaulter;

/// <summary>OpenBao or HashiCorp Vault: the same API, so one client. Product is the name for messages.</summary>
public sealed record OpenBaoConfig(string Product, string BaseUrl, string Mount, string CredsPath) : VaultSettings
{
    public static OpenBaoConfig ReadOpenBao(VaultSection s) => Read(s, "OpenBao");
    public static OpenBaoConfig ReadHashiCorp(VaultSection s) => Read(s, "Vault");

    private static OpenBaoConfig Read(VaultSection s, string product)
    {
        // The environment is the first part of the path. With a slash in it, "prod/eu" would also be folder eu of prod.
        if (s.List("environments").Any(e => e.Contains('/'))) throw s.Error("environments must not contain a slash.");
        return new(product, s.HttpsUrl("baseUrl"), s.Str("mount"), s.Str("credsPath"));
    }

    public override ISecretTarget Open(VaultServices services)
    {
        var creds = services.ReadCreds(CredsPath, "APPROLE_ROLE_ID", "APPROLE_SECRET_ID");
        return new OpenBaoClient(services.Http, this, new(creds["APPROLE_ROLE_ID"], creds["APPROLE_SECRET_ID"]));
    }
}

public sealed record OpenBaoCredentials(string RoleId, string SecretId);
