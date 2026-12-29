using System.Net.Security;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;

namespace Keyvaulter;

/// <summary>The HTTPS connection to one vault: which certificates it trusts, and a clear message when it does not.</summary>
public static class VaultConnection
{
    public static HttpClient Open(VaultConfig vault, Func<string, string?> getEnv) => Client(vault, new SocketsHttpHandler(), getEnv);

    /// <param name="handler">Fresh; a test gives it an in-memory connection.</param>
    internal static HttpClient Client(VaultConfig vault, SocketsHttpHandler handler, Func<string, string?> getEnv)
    {
        if (vault.CaPath != null)
        {
            // Only these authorities count for this vault, not the system's. The host name is still checked.
            var policy = new X509ChainPolicy { TrustMode = X509ChainTrustMode.CustomRootTrust, RevocationMode = X509RevocationMode.NoCheck };
            policy.CustomTrustStore.AddRange(ReadCertificates(vault, getEnv));
            handler.SslOptions.CertificateChainPolicy = policy;
        }

        var explain = new Explain(handler);
        handler.SslOptions.RemoteCertificateValidationCallback = (_, _, chain, errors) =>
        {
            if (errors == SslPolicyErrors.None) return true;
            explain.Problem = $"vault {vault.Name}: {Describe(errors, chain, vault.CaPath != null)}";
            return false;
        };
        return new HttpClient(explain) { Timeout = TimeSpan.FromSeconds(30) };
    }

    private static X509Certificate2Collection ReadCertificates(VaultConfig vault, Func<string, string?> getEnv)
    {
        var path = ConfigLoader.ExpandPath(vault.CaPath!, getEnv);
        var certificates = new X509Certificate2Collection();
        try
        {
            certificates.ImportFromPemFile(path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            throw new ConfigException($"vault {vault.Name}: the caPath file at {path} could not be read.");
        }
        catch (CryptographicException)
        {
            certificates.Clear();
        }
        return certificates.Count > 0
            ? certificates
            : throw new ConfigException($"vault {vault.Name}: the caPath file at {path} holds no usable PEM certificate (\"BEGIN CERTIFICATE\").");
    }

    private static string Describe(SslPolicyErrors errors, X509Chain? chain, bool hasCaPath)
    {
        if (errors.HasFlag(SslPolicyErrors.RemoteCertificateChainErrors))
            return chain != null && chain.ChainStatus.Length > 0 && chain.ChainStatus.All(s => s.Status == X509ChainStatusFlags.NotTimeValid)
                ? "the server's certificate has expired, or is not valid yet."
                : hasCaPath
                    ? "the server's certificate is not trusted: it was not issued by an authority in the caPath file."
                    : "the server's certificate is not trusted. If the server has its own certificate authority, set caPath for this vault to that authority's certificate file.";
        return errors.HasFlag(SslPolicyErrors.RemoteCertificateNameMismatch)
            ? "the server's certificate is for another host name than the one in baseUrl."
            : "the server sent no certificate.";
    }

    /// <summary>Replaces the failure of a refused certificate with the reason.</summary>
    private sealed class Explain(HttpMessageHandler inner) : DelegatingHandler(inner)
    {
        public volatile string? Problem;

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Problem = null;
            try
            {
                return await base.SendAsync(request, ct);
            }
            catch (HttpRequestException) when (Problem != null)
            {
                throw new SecretBackendException(Problem);
            }
        }
    }
}
