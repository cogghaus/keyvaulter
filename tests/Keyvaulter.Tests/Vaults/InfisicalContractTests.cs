using System.Net;
using System.Text.Json;

namespace Keyvaulter.Tests;

public class InfisicalContractTests : VaultContractTests
{
    private readonly Dictionary<(string Env, string Folder, string Name), string> _store = new();

    protected override ISecretTarget Open() => new InfisicalClient(
        new HttpClient(new FakeHandler { Respond = Answer }),
        new InfisicalConfig("https://infisical.example.com", "project-dummy", "creds-placeholder.env"),
        new InfisicalCredentials("id-dummy", Credential));

    protected override void Seed(string environment, string folder, string name, string value) =>
        _store[(environment, folder, name)] = value;

    private HttpResponseMessage Answer(Seen s)
    {
        if (s.Uri.AbsolutePath == "/api/v1/auth/universal-auth/login") return Ok(new { accessToken = "token-dummy", expiresIn = 3600 });
        if (Broken != null) return Broken();

        const string root = "/api/v3/secrets/raw";
        string Arg(string key) => s.Method == "GET" ? s.Query(key) : (string)s.Json()[key]!;
        var (env, folder) = (Arg("environment"), Arg("secretPath").Trim('/'));

        if (s.Uri.AbsolutePath == root)
        {
            var all = s.Query("recursive") == "true";
            var found = _store.Keys.Where(k => k.Env == env && (all || k.Folder == folder)).ToList();
            return found.Count == 0 && !all
                ? new HttpResponseMessage(HttpStatusCode.NotFound)
                : Ok(new { secrets = found.Select(k => new { secretKey = k.Name, secretPath = "/" + k.Folder }) });
        }

        var key = (env, folder, Uri.UnescapeDataString(s.Uri.AbsolutePath[(root.Length + 1)..]));
        if (s.Method == "POST" ? _store.ContainsKey(key) : !_store.ContainsKey(key))
            return new HttpResponseMessage(s.Method == "POST" ? HttpStatusCode.BadRequest : HttpStatusCode.NotFound);
        if (s.Method is "POST" or "PATCH") _store[key] = CorruptsWrites ? "something else" : Arg("secretValue");
        if (s.Method == "DELETE") { _store.Remove(key); return Ok(new { }); }
        return Ok(new { secret = new { secretKey = key.Item3, secretValue = _store[key] } });
    }

    private static HttpResponseMessage Ok(object body) => FakeHandler.Json(HttpStatusCode.OK, JsonSerializer.Serialize(body));
}
