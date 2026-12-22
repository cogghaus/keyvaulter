using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;

namespace Keyvaulter;

/// <summary>Infisical REST implementation of ISecretTarget (universal-auth login, v3 raw secrets).</summary>
/// <remarks>Exception messages carry only operation, name and HTTP status: never a value, credential or response body.</remarks>
public sealed class InfisicalClient : ISecretTarget
{
    private readonly HttpClient _http;
    private readonly InfisicalConfig _config;
    private readonly InfisicalCredentials _creds;
    private readonly string _base;
    private string? _token;
    private DateTime _tokenExpiry = DateTime.MinValue;

    public InfisicalClient(HttpClient http, InfisicalConfig config, InfisicalCredentials credentials)
    {
        _http = http;
        _config = config;
        _creds = credentials;
        _base = config.BaseUrl.TrimEnd('/');
    }

    public async Task<IReadOnlyList<SecretRef>> ListAsync(string environment, IReadOnlyList<string> folders, CancellationToken ct = default)
    {
        var refs = new List<SecretRef>();
        foreach (var folder in folders)
        {
            var url = $"{_base}/api/v3/secrets/raw?{Scope(environment, folder)}";
            using var res = await SendAsync(HttpMethod.Get, url, null, ct);
            if (res.StatusCode == HttpStatusCode.NotFound) continue; // folder absent in this environment
            if (!res.IsSuccessStatusCode)
                throw new SecretBackendException($"Secret list failed for /{folder} ({environment}): HTTP {(int)res.StatusCode}");

            using var doc = await ParseAsync(res, ct);
            if (doc.RootElement.TryGetProperty("secrets", out var arr) && arr.ValueKind == JsonValueKind.Array)
                foreach (var s in arr.EnumerateArray())
                    if (s.TryGetProperty("secretKey", out var k) && k.GetString() is { } key)
                        refs.Add(new SecretRef(key, folder));
        }
        return refs;
    }

    public async Task<IReadOnlyList<SecretRef>> ListAllAsync(string environment, CancellationToken ct = default)
    {
        var url = $"{_base}/api/v3/secrets/raw?{Scope(environment, "")}&recursive=true";
        using var res = await SendAsync(HttpMethod.Get, url, null, ct);
        if (res.StatusCode == HttpStatusCode.NotFound) return Array.Empty<SecretRef>();
        if (!res.IsSuccessStatusCode)
            throw new SecretBackendException($"Secret list failed for the whole environment ({environment}): HTTP {(int)res.StatusCode}");

        var refs = new List<SecretRef>();
        using var doc = await ParseAsync(res, ct);
        if (doc.RootElement.TryGetProperty("secrets", out var arr) && arr.ValueKind == JsonValueKind.Array)
            foreach (var s in arr.EnumerateArray())
                if (s.TryGetProperty("secretKey", out var k) && k.GetString() is { } key)
                {
                    var path = s.TryGetProperty("secretPath", out var sp) ? sp.GetString() ?? "/" : "/";
                    refs.Add(new SecretRef(key, path.Trim('/')));
                }
        return refs;
    }

    public Task<WriteResult> CreateAsync(string name, string folder, string environment, string value, CancellationToken ct = default) =>
        WriteAsync(HttpMethod.Post, name, folder, environment, value, ct);

    public Task<WriteResult> UpdateAsync(string name, string folder, string environment, string value, CancellationToken ct = default) =>
        WriteAsync(HttpMethod.Patch, name, folder, environment, value, ct);

    public async Task<string> ReadAsync(string name, string folder, string environment, CancellationToken ct = default)
    {
        using var res = await SendAsync(HttpMethod.Get, $"{SecretUrl(name)}?{Scope(environment, folder)}", null, ct);
        if (!res.IsSuccessStatusCode)
            throw new SecretBackendException($"Secret GET failed for {name}: HTTP {(int)res.StatusCode}");

        using var doc = await ParseAsync(res, ct);
        if (doc.RootElement.TryGetProperty("secret", out var s)
            && s.TryGetProperty("secretValue", out var v)
            && v.ValueKind == JsonValueKind.String
            && v.GetString() is { Length: > 0 } value)
            return value;
        throw new SecretBackendException($"Secret GET for {name} returned no value.");
    }

    public async Task DeleteAsync(string name, string folder, string environment, CancellationToken ct = default)
    {
        var body = new Dictionary<string, string>
        {
            ["workspaceId"] = _config.ProjectId,
            ["environment"] = environment,
            ["secretPath"] = "/" + folder,
        };
        using var res = await SendAsync(HttpMethod.Delete, SecretUrl(name), body, ct);
        if (!res.IsSuccessStatusCode)
            throw new SecretBackendException($"Secret DELETE failed for {name}: HTTP {(int)res.StatusCode}{Hint(res.StatusCode)}");
    }

    private async Task<WriteResult> WriteAsync(HttpMethod method, string name, string folder, string environment, string value, CancellationToken ct)
    {
        var body = new Dictionary<string, string>
        {
            ["workspaceId"] = _config.ProjectId,
            ["environment"] = environment,
            ["secretPath"] = "/" + folder,
            ["secretValue"] = value,
        };
        using (var res = await SendAsync(method, SecretUrl(name), body, ct))
        {
            if (!res.IsSuccessStatusCode)
                throw new SecretBackendException($"Secret {method.Method} failed for {name}: HTTP {(int)res.StatusCode}{Hint(res.StatusCode)}");
        }

        string? back;
        using (var check = await SendAsync(HttpMethod.Get, $"{SecretUrl(name)}?{Scope(environment, folder)}", null, ct))
        {
            if (!check.IsSuccessStatusCode)
                throw new SecretBackendException($"Wrote {name} but readback FAILED: HTTP {(int)check.StatusCode}. Verify manually before trusting the write.");
            using var doc = await ParseAsync(check, ct);
            back = doc.RootElement.TryGetProperty("secret", out var s) && s.TryGetProperty("secretValue", out var v)
                ? v.GetString()
                : null;
        }

        if (back != value)
            throw new SecretBackendException($"Readback mismatch for {name}: the stored value does not match what was sent. Verify manually.");

        return new WriteResult(name, folder, environment, value.Length, Fingerprint.Of(value));
    }

    private string SecretUrl(string name) => $"{_base}/api/v3/secrets/raw/{Uri.EscapeDataString(name)}";

    private string Scope(string environment, string folder) =>
        $"workspaceId={Uri.EscapeDataString(_config.ProjectId)}&environment={Uri.EscapeDataString(environment)}&secretPath={Uri.EscapeDataString("/" + folder)}";

    private static string Hint(HttpStatusCode code) =>
        code == HttpStatusCode.Forbidden ? " (the identity in the credentials file has no write permission for this path)" : "";

    private async Task<HttpResponseMessage> SendAsync(HttpMethod method, string url, object? body, CancellationToken ct)
    {
        var token = await GetTokenAsync(ct);
        using var req = new HttpRequestMessage(method, url);
        req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        if (body != null) req.Content = Json(body);
        return await GuardAsync(() => _http.SendAsync(req, ct), ct);
    }

    private async Task<string> GetTokenAsync(CancellationToken ct)
    {
        if (_token != null && DateTime.UtcNow < _tokenExpiry - TimeSpan.FromMinutes(1)) return _token;

        var body = new Dictionary<string, string> { ["clientId"] = _creds.ClientId, ["clientSecret"] = _creds.ClientSecret };
        using var req = new HttpRequestMessage(HttpMethod.Post, $"{_base}/api/v1/auth/universal-auth/login") { Content = Json(body) };
        using var res = await GuardAsync(() => _http.SendAsync(req, ct), ct);
        if (!res.IsSuccessStatusCode)
            throw new SecretBackendException($"Universal Auth login failed: HTTP {(int)res.StatusCode}. Check the credentials file and the base URL.");

        using var doc = await ParseAsync(res, ct);
        _token = doc.RootElement.TryGetProperty("accessToken", out var t) ? t.GetString() : null;
        if (string.IsNullOrEmpty(_token))
            throw new SecretBackendException("Universal Auth login returned no access token.");
        var secs = doc.RootElement.TryGetProperty("expiresIn", out var e) && e.TryGetInt32(out var n) ? n : 3600;
        _tokenExpiry = DateTime.UtcNow.AddSeconds(secs);
        return _token;
    }

    private static StringContent Json(object body) =>
        new(JsonSerializer.Serialize(body), Encoding.UTF8, "application/json");

    private static async Task<JsonDocument> ParseAsync(HttpResponseMessage res, CancellationToken ct)
    {
        try
        {
            return await JsonDocument.ParseAsync(await res.Content.ReadAsStreamAsync(ct), cancellationToken: ct);
        }
        catch (JsonException)
        {
            throw new SecretBackendException("Infisical returned a response that is not valid JSON.");
        }
    }

    private static async Task<HttpResponseMessage> GuardAsync(Func<Task<HttpResponseMessage>> send, CancellationToken ct)
    {
        try
        {
            return await send();
        }
        catch (HttpRequestException ex)
        {
            throw new SecretBackendException($"Network error contacting Infisical ({ex.InnerException?.GetType().Name ?? ex.GetType().Name}).");
        }
        catch (TaskCanceledException) when (!ct.IsCancellationRequested)
        {
            throw new SecretBackendException("Request to Infisical timed out.");
        }
    }
}
