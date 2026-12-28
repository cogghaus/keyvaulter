namespace Keyvaulter;

public sealed record InfisicalConfig(string BaseUrl, string ProjectId, string CredsPath) : VaultSettings
{
    public static InfisicalConfig Read(VaultSection s) => new(s.HttpsUrl("baseUrl"), s.Str("projectId"), s.Str("credsPath"));

    public override ISecretTarget Open(VaultServices services)
    {
        var creds = services.ReadCreds(CredsPath, "INFISICAL_CLIENT_ID", "INFISICAL_CLIENT_SECRET");
        return new InfisicalClient(services.Http, this, new(creds["INFISICAL_CLIENT_ID"], creds["INFISICAL_CLIENT_SECRET"]));
    }
}

public sealed record InfisicalCredentials(string ClientId, string ClientSecret);
