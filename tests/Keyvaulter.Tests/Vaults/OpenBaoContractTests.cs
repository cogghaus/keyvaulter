using System.Net;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Keyvaulter.Tests;

public class OpenBaoContractTests : VaultContractTests
{
    private readonly FakeOpenBao _server = new();

    protected override ISecretTarget Open() => _server.Open(Credential, () => Broken?.Invoke(), () => CorruptsWrites);

    protected override void Seed(string environment, string folder, string name, string value) =>
        _server.Put($"{environment}/{folder}/{name}", new JsonObject { ["value"] = value });
}

/// <summary>What is particular to this kind: versions, extra fields and the config.</summary>
public class OpenBaoClientTests : IDisposable
{
    private readonly FakeOpenBao _server = new();
    private readonly string _path = Path.GetTempFileName();
    public void Dispose() => File.Delete(_path);

    [Fact]
    public async Task An_update_keeps_other_fields()
    {
        _server.Put("prod/alpha/MY_KEY", new JsonObject { ["value"] = Dummy.Other, ["owner"] = "someone", ["n"] = 5 });
        await _server.Open().UpdateAsync("MY_KEY", "alpha", "prod", Dummy.Secret);
        Assert.Equal("{\"value\":\"" + Dummy.Secret + "\",\"owner\":\"someone\",\"n\":5}", _server.Latest("prod/alpha/MY_KEY"));
    }

    [Fact]
    public async Task A_secret_that_kv_did_not_store_is_left_alone()
    {
        _server.Put("prod/alpha/MY_KEY", new JsonObject { ["password"] = Dummy.Other });
        var target = _server.Open();
        var ex = await Assert.ThrowsAsync<SecretBackendException>(() => target.UpdateAsync("MY_KEY", "alpha", "prod", Dummy.Secret));
        Assert.Contains("value", ex.Message);
        await Assert.ThrowsAsync<SecretBackendException>(() => target.ReadAsync("MY_KEY", "alpha", "prod"));
        Assert.Equal("{\"password\":\"" + Dummy.Other + "\"}", _server.Latest("prod/alpha/MY_KEY"));
    }

    [Fact]
    public async Task Create_never_overwrites()
    {
        _server.Put("prod/alpha/MY_KEY", new JsonObject { ["value"] = Dummy.Other });
        await Assert.ThrowsAsync<SecretBackendException>(() => _server.Open().CreateAsync("MY_KEY", "alpha", "prod", Dummy.Secret));
        Assert.Contains(Dummy.Other, _server.Latest("prod/alpha/MY_KEY"));
    }

    [Fact]
    public async Task A_soft_deleted_secret_can_be_updated_again()
    {
        _server.Put("prod/alpha/MY_KEY", new JsonObject { ["value"] = Dummy.Other });
        _server.Put("prod/alpha/MY_KEY", null);
        var target = _server.Open();
        await Assert.ThrowsAsync<SecretBackendException>(() => target.ReadAsync("MY_KEY", "alpha", "prod"));
        await target.UpdateAsync("MY_KEY", "alpha", "prod", Dummy.Secret);
        Assert.Equal(Dummy.Secret, await target.ReadAsync("MY_KEY", "alpha", "prod"));
    }

    [Fact]
    public async Task An_update_of_a_missing_secret_creates_nothing()
    {
        await Assert.ThrowsAsync<SecretBackendException>(() => _server.Open().UpdateAsync("MISSING", "alpha", "prod", Dummy.Secret));
        Assert.Empty(await _server.Open().ListAllAsync("prod"));
    }

    [Theory]
    [InlineData("openbao", "OpenBao")]
    [InlineData("hashicorp-vault", "Vault")]
    public void Both_types_load(string type, string product)
    {
        var s = Assert.IsType<OpenBaoConfig>(Load(type, "prod").Vaults[0].Settings);
        Assert.Equal((product, "https://bao.example.com:8200", "secret"), (s.Product, s.BaseUrl, s.Mount));
    }

    [Fact]
    public void An_environment_with_a_slash_is_refused() =>
        Assert.Contains("environments", Assert.Throws<ConfigException>(() => Load("openbao", "prod/eu")).Message);

    private KeyvaulterConfig Load(string type, string env)
    {
        File.WriteAllText(_path, "{\"vaults\": [{\"name\": \"b\", \"type\": \"" + type + """
            ", "baseUrl": "https://bao.example.com:8200", "mount": "secret", "credsPath": "c.env",
            "folders": ["alpha"], "defaultFolder": "alpha", "defaultEnvironment": "ENV", "environments": ["ENV"]}]}
            """.Replace("ENV", env));
        return ConfigLoader.Load(_path);
    }
}

/// <summary>KV version 2 in memory. A null version is a soft-deleted one.</summary>
internal sealed class FakeOpenBao
{
    private const string Mount = "/v1/team/kv/";
    private readonly Dictionary<string, List<JsonObject?>> _store = new();

    public void Put(string path, JsonObject? fields)
    {
        var key = Clean(path);
        if (!_store.TryGetValue(key, out var versions)) _store[key] = versions = new();
        versions.Add(fields);
    }

    public string Latest(string path) => _store[path][^1]!.ToJsonString();

    public ISecretTarget Open(string secretId = "secret-id-dummy", Func<HttpResponseMessage?>? broken = null, Func<bool>? corrupt = null) => new OpenBaoClient(
        new HttpClient(new FakeHandler { Respond = s => Answer(s, broken, corrupt) }),
        new OpenBaoConfig("OpenBao", "https://bao.example.com:8200/", "team/kv", "creds-placeholder.env"),
        new OpenBaoCredentials("role-id-dummy", secretId));

    private static string Clean(string path) => string.Join('/', path.Split('/', StringSplitOptions.RemoveEmptyEntries));

    private HttpResponseMessage Answer(Seen s, Func<HttpResponseMessage?>? broken, Func<bool>? corrupt)
    {
        var path = s.Uri.AbsolutePath;
        if (path == "/v1/auth/approle/login") return Json(HttpStatusCode.OK, new { auth = new { client_token = "token-dummy", lease_duration = 1200 } });
        if (broken?.Invoke() is { } b) return b;

        Assert.StartsWith(Mount, path);
        var parts = Uri.UnescapeDataString(path[Mount.Length..]).Split('/', 2);
        var (kind, key) = (parts[0], parts[1]);
        var missing = Json(HttpStatusCode.NotFound, new { errors = Array.Empty<string>() });

        if (s.Query("list") == "true")
        {
            var keys = _store.Keys.Where(k => k.StartsWith(key + "/", StringComparison.Ordinal)).Select(k => k[(key.Length + 1)..])
                .Select(k => k.Contains('/') ? k[..(k.IndexOf('/') + 1)] : k).Distinct().ToList();
            return keys.Count == 0 ? missing : Json(HttpStatusCode.OK, new { data = new { keys } });
        }

        var versions = _store.GetValueOrDefault(key);
        switch (kind, s.Method)
        {
            case ("metadata", "GET"): return versions == null ? missing : Json(HttpStatusCode.OK, new { data = new { current_version = versions.Count } });
            case ("metadata", "DELETE"): _store.Remove(key); return new HttpResponseMessage(HttpStatusCode.NoContent);
            case ("data", "GET"):
                return versions == null ? missing : Json(versions[^1] == null ? HttpStatusCode.NotFound : HttpStatusCode.OK,
                    new { data = new { data = versions[^1], metadata = new { version = versions.Count } } });
            case ("data", "POST"):
                if ((int)s.Json()["options"]!["cas"]! != (versions?.Count ?? 0)) return Json(HttpStatusCode.BadRequest, new { errors = new[] { "check-and-set" } });
                var fields = s.Json()["data"]!.DeepClone().AsObject();
                if (corrupt?.Invoke() == true) fields["value"] = "something else";
                Put(key, fields);
                return Json(HttpStatusCode.OK, new { data = new { version = _store[key].Count } });
            default: return new HttpResponseMessage(HttpStatusCode.MethodNotAllowed);
        }
    }

    private static HttpResponseMessage Json(HttpStatusCode code, object body) => FakeHandler.Json(code, JsonSerializer.Serialize(body));
}
