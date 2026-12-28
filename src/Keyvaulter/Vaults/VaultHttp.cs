using System.Text;
using System.Text.Json;

namespace Keyvaulter;

/// <summary>HTTP and JSON for vault clients. Failures become a SecretBackendException without any content in it.</summary>
/// <param name="product">The vault's name, for those messages.</param>
public sealed class VaultHttp(HttpClient http, string product)
{
    public async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
    {
        try
        {
            return await http.SendAsync(request, ct);
        }
        catch (HttpRequestException ex)
        {
            throw new SecretBackendException($"Network error contacting {product} ({ex.InnerException?.GetType().Name ?? ex.GetType().Name}).");
        }
        catch (TaskCanceledException) when (!ct.IsCancellationRequested)
        {
            throw new SecretBackendException($"Request to {product} timed out.");
        }
    }

    public async Task<JsonDocument> ParseAsync(HttpResponseMessage response, CancellationToken ct)
    {
        try
        {
            return await JsonDocument.ParseAsync(await response.Content.ReadAsStreamAsync(ct), cancellationToken: ct);
        }
        catch (JsonException)
        {
            throw new SecretBackendException($"{product} returned a response that is not valid JSON.");
        }
    }

    public static StringContent Json(object body) => new(JsonSerializer.Serialize(body), Encoding.UTF8, "application/json");
}
