using System.Net;
using System.Text.Json;

namespace Keyvaulter.Tests;

/// <summary>InfisicalClient.ReadAsync against a scripted HTTP handler. No network.</summary>
public class InfisicalReadTests
{
    private const string Fake = "fake-value-for-tests-1";

    private sealed record Seen(HttpMethod Method, Uri Uri, string? AuthScheme, string? AuthParameter, string? Body);

    private sealed class ScriptedHandler : HttpMessageHandler
    {
        public List<Seen> Requests { get; } = new();
        public HttpStatusCode SecretStatus { get; set; } = HttpStatusCode.OK;
        public string SecretBody { get; set; } = JsonSerializer.Serialize(new { secret = new { secretKey = "MY_KEY", secretValue = Fake } });

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var body = request.Content == null ? null : await request.Content.ReadAsStringAsync(cancellationToken);
            Requests.Add(new Seen(request.Method, request.RequestUri!, request.Headers.Authorization?.Scheme,
                request.Headers.Authorization?.Parameter, body));

            if (request.RequestUri!.AbsolutePath.EndsWith("/auth/universal-auth/login", StringComparison.Ordinal))
                return Json(HttpStatusCode.OK, JsonSerializer.Serialize(new { accessToken = "fake-access-token", expiresIn = 3600 }));
            return Json(SecretStatus, SecretBody);
        }

        private static HttpResponseMessage Json(HttpStatusCode code, string body) =>
            new(code) { Content = new StringContent(body, Encoding.UTF8, "application/json") };
    }

    private static (InfisicalClient Client, ScriptedHandler Handler) Make()
    {
        var handler = new ScriptedHandler();
        var client = new InfisicalClient(new HttpClient(handler), (InfisicalConfig)Harness.DefaultConfig().Vaults[0].Settings,
            new InfisicalCredentials("fake-client-id", "fake-client-secret"));
        return (client, handler);
    }

    [Fact]
    public async Task Read_returns_the_secret_value()
    {
        var (c, _) = Make();
        var value = await c.ReadAsync("MY_KEY", "alpha", "prod");
        Assert.Equal(Fake, value);
    }

    [Fact]
    public async Task Read_is_a_GET_on_the_v3_raw_secret_with_scope_in_the_query_and_the_bearer_token()
    {
        var (c, h) = Make();
        await c.ReadAsync("MY_KEY", "alpha", "prod");

        var req = Assert.Single(h.Requests, r => r.Uri.AbsolutePath.StartsWith("/api/v3/", StringComparison.Ordinal));
        Assert.Equal(HttpMethod.Get, req.Method);
        Assert.Equal("/api/v3/secrets/raw/MY_KEY", req.Uri.AbsolutePath);
        Assert.Contains("workspaceId=00000000-0000-0000-0000-000000000000", req.Uri.Query);
        Assert.Contains("environment=prod", req.Uri.Query);
        Assert.Contains("secretPath=%2Falpha", req.Uri.Query);
        Assert.Equal("Bearer", req.AuthScheme);
        Assert.Equal("fake-access-token", req.AuthParameter);
        Assert.Null(req.Body); // a GET: nothing in the body
    }

    [Fact]
    public async Task Read_logs_in_first_with_universal_auth()
    {
        var (c, h) = Make();
        await c.ReadAsync("MY_KEY", "alpha", "prod");

        Assert.Equal("/api/v1/auth/universal-auth/login", h.Requests[0].Uri.AbsolutePath);
        Assert.Equal(HttpMethod.Post, h.Requests[0].Method);
    }

    [Fact]
    public async Task Read_escapes_the_name_in_the_path()
    {
        var (c, h) = Make();
        await c.ReadAsync("A/B C", "alpha", "prod");

        var req = h.Requests.Last();
        Assert.Contains("/api/v3/secrets/raw/A%2FB%20C", req.Uri.AbsoluteUri);
    }

    [Theory]
    [InlineData(HttpStatusCode.Forbidden, 403)]
    [InlineData(HttpStatusCode.NotFound, 404)]
    [InlineData(HttpStatusCode.InternalServerError, 500)]
    public async Task Read_error_status_throws_with_operation_name_and_status_but_no_value(HttpStatusCode status, int code)
    {
        var (c, h) = Make();
        h.SecretStatus = status;
        // A hostile or buggy server that echoes the value in an error body must not reach the message.
        h.SecretBody = JsonSerializer.Serialize(new { message = $"nope {Fake}", secret = new { secretValue = Fake } });

        var ex = await Assert.ThrowsAsync<SecretBackendException>(() => c.ReadAsync("MY_KEY", "alpha", "prod"));

        Assert.Contains("MY_KEY", ex.Message);
        Assert.Contains($"HTTP {code}", ex.Message);
        Assert.DoesNotContain(Fake, ex.Message);
        Assert.DoesNotContain("fake-access-token", ex.Message);
    }

    [Fact]
    public async Task Read_response_without_a_secret_value_throws_without_leaking()
    {
        var (c, h) = Make();
        h.SecretBody = JsonSerializer.Serialize(new { secret = new { secretKey = "MY_KEY" }, note = Fake });

        var ex = await Assert.ThrowsAsync<SecretBackendException>(() => c.ReadAsync("MY_KEY", "alpha", "prod"));

        Assert.Contains("MY_KEY", ex.Message);
        Assert.DoesNotContain(Fake, ex.Message);
    }

    [Fact]
    public async Task Read_response_that_is_not_json_throws_without_leaking()
    {
        var (c, h) = Make();
        h.SecretBody = $"<html>{Fake}</html>";

        var ex = await Assert.ThrowsAsync<SecretBackendException>(() => c.ReadAsync("MY_KEY", "alpha", "prod"));

        Assert.DoesNotContain(Fake, ex.Message);
    }
}
