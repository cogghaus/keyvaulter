using System.Net;
using System.Text.Json;

namespace Keyvaulter;

/// <summary>
/// OpenBao and HashiCorp Vault: AppRole login, KV version 2. A secret is the path ENVIRONMENT/FOLDER/NAME in the
/// mount, with its value in the field "value". Other fields somebody added are kept on an update.
/// </summary>
/// <remarks>Exception messages carry only operation, name and HTTP status: never a value, credential or response body.</remarks>
public sealed class OpenBaoClient(HttpClient http, OpenBaoConfig config, OpenBaoCredentials credentials) : ISecretTarget
{
    private const string Field = "value";

    private readonly VaultHttp _http = new(http, config.Product);
    private readonly string _base = config.BaseUrl.TrimEnd('/') + "/v1/";
    private string? _token;

    /// <summary>One read of a secret: its fields (null when it is absent or its latest version is deleted), and that version.</summary>
    private sealed record Current(HttpStatusCode Status, Dictionary<string, JsonElement>? Fields, int Version)
    {
        public string? Value =>
            Fields != null && Fields.TryGetValue(Field, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;
    }

    public async Task<IReadOnlyList<SecretRef>> ListAsync(string environment, IReadOnlyList<string> folders, CancellationToken ct = default)
    {
        var refs = new List<SecretRef>();
        foreach (var folder in folders)
            refs.AddRange((await KeysAsync(environment, folder, ct)).Where(k => !k.EndsWith('/')).Select(k => new SecretRef(k, folder)));
        return refs;
    }

    public async Task<IReadOnlyList<SecretRef>> ListAllAsync(string environment, CancellationToken ct = default)
    {
        var refs = new List<SecretRef>();
        var pending = new Queue<string>(new[] { "" });
        while (pending.TryDequeue(out var folder))
            foreach (var key in await KeysAsync(environment, folder, ct))
            {
                if (key.EndsWith('/')) pending.Enqueue(folder.Length == 0 ? key[..^1] : $"{folder}/{key[..^1]}");
                else refs.Add(new SecretRef(key, folder));
            }
        return refs;
    }

    public async Task<WriteResult> CreateAsync(string name, string folder, string environment, string value, CancellationToken ct = default)
    {
        // cas 0: the server refuses if the secret exists, even if somebody created it a moment ago.
        await WriteAsync("create", name, folder, environment, new() { [Field] = value }, cas: 0, ct);
        return await VerifyAsync(name, folder, environment, value, ct);
    }

    public async Task<WriteResult> UpdateAsync(string name, string folder, string environment, string value, CancellationToken ct = default)
    {
        var now = await GetAsync(name, folder, environment, ct);
        if (now.Fields == null && now.Version == 0)
            throw new SecretBackendException($"Secret read before the update failed for {name}: HTTP {(int)now.Status}");
        if (now.Fields != null && now.Value == null)
            throw new SecretBackendException($"{name} has no text field named \"{Field}\", so kv did not store it and will not change it.");

        var fields = (now.Fields ?? new()).ToDictionary(f => f.Key, f => (object)f.Value);
        fields[Field] = value;
        await WriteAsync("update", name, folder, environment, fields, now.Version, ct);
        return await VerifyAsync(name, folder, environment, value, ct);
    }

    public async Task<string> ReadAsync(string name, string folder, string environment, CancellationToken ct = default)
    {
        var now = await GetAsync(name, folder, environment, ct);
        if (now.Fields == null) throw new SecretBackendException($"Secret read failed for {name}: HTTP {(int)now.Status}");
        return now.Value is { Length: > 0 } value ? value : throw new SecretBackendException($"{name} has no text field named \"{Field}\".");
    }

    /// <summary>Removes the secret with all its versions and fields.</summary>
    public async Task DeleteAsync(string name, string folder, string environment, CancellationToken ct = default)
    {
        // The server answers a delete of something absent with success, so look first.
        var url = Url("metadata", environment, folder, name);
        using (var found = await SendAsync(HttpMethod.Get, url, null, ct))
            if (!found.IsSuccessStatusCode) throw Failed("look-up before the delete", name, found.StatusCode);
        using var res = await SendAsync(HttpMethod.Delete, url, null, ct);
        if (!res.IsSuccessStatusCode) throw Failed("delete", name, res.StatusCode);
    }

    /// <summary>The names in one folder; a subfolder ends in a slash. Empty when the folder is absent.</summary>
    private async Task<List<string>> KeysAsync(string environment, string folder, CancellationToken ct)
    {
        using var res = await SendAsync(HttpMethod.Get, Url("metadata", environment, folder) + "?list=true", null, ct);
        if (res.StatusCode == HttpStatusCode.NotFound) return new();
        if (!res.IsSuccessStatusCode)
            throw new SecretBackendException($"Secret list failed for /{folder} ({environment}): HTTP {(int)res.StatusCode}{Hint(res.StatusCode)}");
        using var doc = await _http.ParseAsync(res, ct);
        return Prop(Prop(doc.RootElement, "data"), "keys") is { ValueKind: JsonValueKind.Array } keys
            ? keys.EnumerateArray().Where(k => k.ValueKind == JsonValueKind.String).Select(k => k.GetString()!).ToList()
            : new();
    }

    private async Task<Current> GetAsync(string name, string folder, string environment, CancellationToken ct)
    {
        using var res = await SendAsync(HttpMethod.Get, Url("data", environment, folder, name), null, ct);
        if (!res.IsSuccessStatusCode && res.StatusCode != HttpStatusCode.NotFound) throw Failed("read", name, res.StatusCode);

        // A secret whose latest version was deleted answers 404 too, but still says which version that was.
        using var doc = await _http.ParseAsync(res, ct);
        var data = Prop(doc.RootElement, "data");
        var version = Prop(Prop(data, "metadata"), "version") is { ValueKind: JsonValueKind.Number } v && v.TryGetInt32(out var n) ? n : 0;
        var fields = res.IsSuccessStatusCode && Prop(data, "data") is { ValueKind: JsonValueKind.Object } o
            ? o.EnumerateObject().ToDictionary(p => p.Name, p => p.Value.Clone())
            : null;
        return new Current(res.StatusCode, fields, version);
    }

    private async Task WriteAsync(string action, string name, string folder, string environment, Dictionary<string, object> fields, int cas, CancellationToken ct)
    {
        using var res = await SendAsync(HttpMethod.Post, Url("data", environment, folder, name), new { options = new { cas }, data = fields }, ct);
        if (!res.IsSuccessStatusCode) throw Failed(action, name, res.StatusCode);
    }

    private async Task<WriteResult> VerifyAsync(string name, string folder, string environment, string value, CancellationToken ct)
    {
        Current back;
        try { back = await GetAsync(name, folder, environment, ct); }
        catch (SecretBackendException ex)
        {
            throw new SecretBackendException($"Wrote {name} but readback FAILED: {ex.Message} Verify manually before trusting the write.");
        }
        if (back.Value != value)
            throw new SecretBackendException($"Readback mismatch for {name}: the stored value does not match what was sent. Verify manually.");
        return new WriteResult(name, folder, environment, value.Length, Fingerprint.Of(value));
    }

    private async Task<HttpResponseMessage> SendAsync(HttpMethod method, string url, object? body, CancellationToken ct)
    {
        using var req = new HttpRequestMessage(method, url);
        req.Headers.Add("X-Vault-Token", _token ??= await LoginAsync(ct));
        if (body != null) req.Content = VaultHttp.Json(body);
        return await _http.SendAsync(req, ct);
    }

    private async Task<string> LoginAsync(CancellationToken ct)
    {
        using var req = new HttpRequestMessage(HttpMethod.Post, _base + "auth/approle/login")
        {
            Content = VaultHttp.Json(new { role_id = credentials.RoleId, secret_id = credentials.SecretId }),
        };
        using var res = await _http.SendAsync(req, ct);
        if (!res.IsSuccessStatusCode)
            throw new SecretBackendException($"AppRole login failed: HTTP {(int)res.StatusCode}. Check the credentials file and the base URL.");
        using var doc = await _http.ParseAsync(res, ct);
        return Prop(Prop(doc.RootElement, "auth"), "client_token") is { ValueKind: JsonValueKind.String } t && t.GetString() is { Length: > 0 } token
            ? token
            : throw new SecretBackendException("AppRole login returned no token.");
    }

    /// <summary>BASE/v1/MOUNT/KIND/ENVIRONMENT/FOLDER/NAME, each part escaped on its own.</summary>
    private string Url(string kind, params string[] path) =>
        _base + string.Join('/', new[] { config.Mount, kind }.Concat(path)
            .SelectMany(p => p.Split('/', StringSplitOptions.RemoveEmptyEntries)).Select(Uri.EscapeDataString));

    private static JsonElement? Prop(JsonElement? o, string key) =>
        o is { ValueKind: JsonValueKind.Object } e && e.TryGetProperty(key, out var v) ? v : null;

    private static SecretBackendException Failed(string action, string name, HttpStatusCode code) =>
        new($"Secret {action} failed for {name}: HTTP {(int)code}{Hint(code)}");

    private static string Hint(HttpStatusCode code) => code switch
    {
        HttpStatusCode.Forbidden => " (the policy of this AppRole does not allow it)",
        HttpStatusCode.BadRequest => " (the secret may have changed at the same moment, or already exist)",
        _ => "",
    };
}
