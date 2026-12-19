using System.Net;
using System.Text;
using System.Text.Json.Nodes;
using System.Web;

namespace Keyvaulter.Tests;

public sealed record Seen(string Method, Uri Uri, string? Auth, string? Body)
{
    public string Query(string key) => HttpUtility.ParseQueryString(Uri.Query)[key] ?? "";
    public JsonNode Json() => JsonNode.Parse(Body ?? "null")!;
}

public sealed class FakeHandler : HttpMessageHandler
{
    public List<Seen> Requests { get; } = new();
    public Func<Seen, HttpResponseMessage> Respond { get; set; } = _ => new HttpResponseMessage(HttpStatusCode.NotFound);

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
    {
        var body = request.Content is null ? null : await request.Content.ReadAsStringAsync(ct);
        var seen = new Seen(request.Method.Method, request.RequestUri!, request.Headers.Authorization?.ToString(), body);
        Requests.Add(seen);
        return Respond(seen);
    }

    public static HttpResponseMessage Json(HttpStatusCode code, string json) =>
        new(code) { Content = new StringContent(json, Encoding.UTF8, "application/json") };
}

public class InfisicalClientTests
{
    private const string ClientId = "client-id-dummy-1";
    private const string ClientSecret = "client-secret-dummy-2";
    private const string Token = "tok-dummy-123";
    private const string Project = "00000000-0000-0000-0000-000000000000";

    private static InfisicalConfig Cfg(string baseUrl = "https://infisical.example.com") => new(
        baseUrl, Project, "creds-placeholder.env",
        new[] { "alpha", "beta" }, "alpha", "prod", new[] { "prod", "dev" });

    private static (InfisicalClient Client, FakeHandler Handler) Make(Func<Seen, HttpResponseMessage> respond, string baseUrl = "https://infisical.example.com")
    {
        var handler = new FakeHandler();
        handler.Respond = seen => seen.Uri.AbsolutePath == "/api/v1/auth/universal-auth/login"
            ? FakeHandler.Json(HttpStatusCode.OK, $$"""{"accessToken":"{{Token}}","expiresIn":3600}""")
            : respond(seen);
        var client = new InfisicalClient(new HttpClient(handler), Cfg(baseUrl), new InfisicalCredentials(ClientId, ClientSecret));
        return (client, handler);
    }

    private static HttpResponseMessage WriteOkThenReadback(Seen s, string name, string readbackValue) =>
        s.Method == "GET"
            ? FakeHandler.Json(HttpStatusCode.OK, $$$"""{"secret":{"secretKey":"{{{name}}}","secretValue":"{{{readbackValue}}}"}}""")
            : FakeHandler.Json(HttpStatusCode.OK, "{}");

    [Fact]
    public async Task Login_posts_client_credentials_to_the_universal_auth_endpoint()
    {
        var (client, handler) = Make(s => FakeHandler.Json(HttpStatusCode.OK, """{"secrets":[]}"""));
        await client.ListAsync("prod", new[] { "alpha" });

        var login = handler.Requests.First();
        Assert.Equal("POST", login.Method);
        Assert.Equal("https://infisical.example.com/api/v1/auth/universal-auth/login", login.Uri.ToString());
        Assert.Equal(ClientId, (string?)login.Json()["clientId"]);
        Assert.Equal(ClientSecret, (string?)login.Json()["clientSecret"]);
    }

    [Fact]
    public async Task Login_happens_once_and_the_bearer_token_is_sent_on_later_calls()
    {
        var (client, handler) = Make(s => FakeHandler.Json(HttpStatusCode.OK, """{"secrets":[]}"""));
        await client.ListAsync("prod", new[] { "alpha", "beta" });
        await client.ListAsync("dev", new[] { "alpha" });

        Assert.Single(handler.Requests, r => r.Uri.AbsolutePath == "/api/v1/auth/universal-auth/login");
        foreach (var r in handler.Requests.Where(r => r.Uri.AbsolutePath != "/api/v1/auth/universal-auth/login"))
            Assert.Equal($"Bearer {Token}", r.Auth);
    }

    [Fact]
    public async Task Base_url_with_a_trailing_slash_gives_the_same_urls()
    {
        var (client, handler) = Make(s => FakeHandler.Json(HttpStatusCode.OK, """{"secrets":[]}"""), "https://infisical.example.com/");
        await client.ListAsync("prod", new[] { "alpha" });

        Assert.All(handler.Requests, r => Assert.DoesNotContain("//api", r.Uri.AbsoluteUri));
    }

    [Fact]
    public async Task List_calls_the_v3_raw_endpoint_per_folder_and_returns_names_without_values()
    {
        var (client, handler) = Make(s => s.Query("secretPath") == "/alpha"
            ? FakeHandler.Json(HttpStatusCode.OK, $$"""{"secrets":[{"secretKey":"A_KEY","secretValue":"{{Dummy.Secret}}"},{"secretKey":"B_KEY","secretValue":"{{Dummy.Other}}"}]}""")
            : FakeHandler.Json(HttpStatusCode.OK, """{"secrets":[{"secretKey":"C_KEY","secretValue":"x"}]}"""));

        var refs = await client.ListAsync("prod", new[] { "alpha", "beta" });

        Assert.Equal(new[] { new SecretRef("A_KEY", "alpha"), new SecretRef("B_KEY", "alpha"), new SecretRef("C_KEY", "beta") }, refs);
        var lists = handler.Requests.Where(r => r.Method == "GET").ToList();
        Assert.Equal(2, lists.Count);
        Assert.All(lists, r => Assert.Equal("/api/v3/secrets/raw", r.Uri.AbsolutePath));
        Assert.Equal(new[] { "/alpha", "/beta" }, lists.Select(r => r.Query("secretPath")));
        Assert.All(lists, r => Assert.Equal(Project, r.Query("workspaceId")));
        Assert.All(lists, r => Assert.Equal("prod", r.Query("environment")));
    }

    [Fact]
    public async Task List_skips_a_folder_that_returns_404_for_the_environment()
    {
        var (client, _) = Make(s => s.Query("secretPath") == "/alpha"
            ? new HttpResponseMessage(HttpStatusCode.NotFound)
            : FakeHandler.Json(HttpStatusCode.OK, """{"secrets":[{"secretKey":"C_KEY","secretValue":"x"}]}"""));

        var refs = await client.ListAsync("dev", new[] { "alpha", "beta" });

        Assert.Equal(new[] { new SecretRef("C_KEY", "beta") }, refs);
    }

    [Theory]
    [InlineData(HttpStatusCode.Forbidden)]
    [InlineData(HttpStatusCode.InternalServerError)]
    public async Task List_failure_other_than_404_throws_SecretBackendException_with_the_status(HttpStatusCode status)
    {
        var (client, _) = Make(s => new HttpResponseMessage(status));
        var ex = await Assert.ThrowsAsync<SecretBackendException>(() => client.ListAsync("prod", new[] { "alpha" }));
        Assert.Contains(((int)status).ToString(), ex.Message);
    }

    [Fact]
    public async Task Login_failure_throws_SecretBackendException_without_leaking_credentials()
    {
        var handler = new FakeHandler { Respond = _ => new HttpResponseMessage(HttpStatusCode.Unauthorized) };
        var client = new InfisicalClient(new HttpClient(handler), Cfg(), new InfisicalCredentials(ClientId, ClientSecret));

        var ex = await Assert.ThrowsAsync<SecretBackendException>(() => client.ListAsync("prod", new[] { "alpha" }));
        Assert.Contains("401", ex.Message);
        Assert.DoesNotContain(ClientSecret, ex.Message);
        Assert.DoesNotContain(ClientId, ex.Message);
    }

    [Fact]
    public async Task Create_posts_to_the_secret_url_with_the_expected_body_then_reads_back()
    {
        var (client, handler) = Make(s => WriteOkThenReadback(s, "MY_KEY", Dummy.Secret));
        var result = await client.CreateAsync("MY_KEY", "alpha", "prod", Dummy.Secret);

        var write = handler.Requests.Single(r => r.Method == "POST" && r.Uri.AbsolutePath != "/api/v1/auth/universal-auth/login");
        Assert.Equal("/api/v3/secrets/raw/MY_KEY", write.Uri.AbsolutePath);
        Assert.Equal(Project, (string?)write.Json()["workspaceId"]);
        Assert.Equal("prod", (string?)write.Json()["environment"]);
        Assert.Equal("/alpha", (string?)write.Json()["secretPath"]);
        Assert.Equal(Dummy.Secret, (string?)write.Json()["secretValue"]);

        var read = handler.Requests.Last();
        Assert.Equal("GET", read.Method);
        Assert.Equal("/api/v3/secrets/raw/MY_KEY", read.Uri.AbsolutePath);
        Assert.Equal(Project, read.Query("workspaceId"));
        Assert.Equal("prod", read.Query("environment"));
        Assert.Equal("/alpha", read.Query("secretPath"));

        Assert.Equal(new WriteResult("MY_KEY", "alpha", "prod", Dummy.Secret.Length, Dummy.Fp(Dummy.Secret)), result);
    }

    [Fact]
    public async Task Update_uses_PATCH_then_reads_back()
    {
        var (client, handler) = Make(s => WriteOkThenReadback(s, "MY_KEY", Dummy.Secret));
        var result = await client.UpdateAsync("MY_KEY", "beta", "dev", Dummy.Secret);

        var write = handler.Requests.Single(r => r.Method == "PATCH");
        Assert.Equal("/api/v3/secrets/raw/MY_KEY", write.Uri.AbsolutePath);
        Assert.Equal("/beta", (string?)write.Json()["secretPath"]);
        Assert.Equal("dev", (string?)write.Json()["environment"]);
        Assert.Equal(Dummy.Secret, (string?)write.Json()["secretValue"]);
        Assert.Equal("GET", handler.Requests.Last().Method);
        Assert.Equal(Dummy.Fp(Dummy.Secret), result.Fingerprint);
    }

    [Fact]
    public async Task Delete_sends_DELETE_with_scope_in_the_body_and_no_value()
    {
        var (client, handler) = Make(s => FakeHandler.Json(HttpStatusCode.OK, "{}"));
        await client.DeleteAsync("MY_KEY", "alpha", "prod");

        var del = handler.Requests.Single(r => r.Method == "DELETE");
        Assert.Equal("/api/v3/secrets/raw/MY_KEY", del.Uri.AbsolutePath);
        Assert.Equal(Project, (string?)del.Json()["workspaceId"]);
        Assert.Equal("prod", (string?)del.Json()["environment"]);
        Assert.Equal("/alpha", (string?)del.Json()["secretPath"]);
        Assert.Null(del.Json()["secretValue"]);
    }

    [Fact]
    public async Task Delete_failure_throws_SecretBackendException()
    {
        var (client, _) = Make(s => new HttpResponseMessage(HttpStatusCode.Forbidden));
        var ex = await Assert.ThrowsAsync<SecretBackendException>(() => client.DeleteAsync("MY_KEY", "alpha", "prod"));
        Assert.Contains("403", ex.Message);
    }

    [Fact]
    public async Task Write_403_throws_SecretBackendException_that_mentions_403_and_never_the_value_or_response_body()
    {
        var (client, _) = Make(s => FakeHandler.Json(HttpStatusCode.Forbidden, $$"""{"message":"denied for {{Dummy.Secret}}"}"""));

        var ex = await Assert.ThrowsAsync<SecretBackendException>(() => client.CreateAsync("MY_KEY", "alpha", "prod", Dummy.Secret));
        Assert.Contains("403", ex.Message);
        Assert.DoesNotContain(Dummy.Secret, ex.ToString());
        Assert.DoesNotContain(ClientSecret, ex.ToString());
    }

    [Fact]
    public async Task Readback_value_mismatch_throws_and_leaks_neither_value()
    {
        var (client, _) = Make(s => WriteOkThenReadback(s, "MY_KEY", Dummy.Other));

        var ex = await Assert.ThrowsAsync<SecretBackendException>(() => client.CreateAsync("MY_KEY", "alpha", "prod", Dummy.Secret));
        Assert.Contains("mismatch", ex.Message, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain(Dummy.Secret, ex.ToString());
        Assert.DoesNotContain(Dummy.Other, ex.ToString());
    }

    [Fact]
    public async Task Readback_http_failure_throws_SecretBackendException()
    {
        var (client, _) = Make(s => s.Method == "GET"
            ? new HttpResponseMessage(HttpStatusCode.NotFound)
            : FakeHandler.Json(HttpStatusCode.OK, "{}"));

        var ex = await Assert.ThrowsAsync<SecretBackendException>(() => client.UpdateAsync("MY_KEY", "alpha", "prod", Dummy.Secret));
        Assert.Contains("readback", ex.Message, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain(Dummy.Secret, ex.ToString());
    }

    [Fact]
    public async Task Secret_name_is_url_encoded_in_the_path()
    {
        var (client, handler) = Make(s => FakeHandler.Json(HttpStatusCode.OK, "{}"));
        // The client does not validate names (the App does), so use one that really needs encoding.
        await client.DeleteAsync("A B/C?D", "alpha", "prod");

        Assert.EndsWith("/api/v3/secrets/raw/A%20B%2FC%3FD", handler.Requests.Single(r => r.Method == "DELETE").Uri.AbsoluteUri);
    }
}
