using System.IO.Pipelines;
using System.Net.Security;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;

namespace Keyvaulter.Tests;

/// <summary>Real TLS, over a connection in memory: which certificates are trusted, and what a refusal says.</summary>
public class VaultConnectionTests : IDisposable
{
    private const string Host = "bao.example.com";
    private static readonly DateTimeOffset Now = DateTimeOffset.UtcNow;

    private readonly string _pem = Path.GetTempFileName();
    private readonly X509Certificate2 _ca = Authority("CN=Test authority");
    public void Dispose() => File.Delete(_pem);

    [Fact]
    public async Task A_server_with_its_own_authority_works_with_caPath()
    {
        Write(_ca);
        Assert.Equal("hello", await Get(Server(_ca), _pem));
    }

    [Fact]
    public async Task Without_caPath_the_error_names_the_setting()
    {
        var message = await Refused(Server(_ca), null);
        Assert.Contains("vault bao", message);
        Assert.Contains("not trusted", message);
        Assert.Contains("set caPath", message);
    }

    [Fact]
    public async Task Another_authority_in_caPath_is_refused()
    {
        Write(Authority("CN=Test authority")); // the same name, another key
        Assert.Contains("caPath file", await Refused(Server(_ca), _pem));
    }

    [Fact]
    public async Task Another_host_name_is_refused_even_with_caPath()
    {
        Write(_ca);
        Assert.Contains("another host name", await Refused(Server(_ca, "other.example.com"), _pem));
    }

    [Fact]
    public async Task An_expired_certificate_is_refused_even_with_caPath()
    {
        Write(_ca);
        Assert.Contains("expired", await Refused(Server(_ca, until: Now.AddDays(-1)), _pem));
    }

    [Theory]
    [InlineData("")]
    [InlineData("not a certificate")]
    [InlineData("-----BEGIN CERTIFICATE-----\nAAAA\n-----END CERTIFICATE-----\n")]
    public void A_file_without_a_certificate_is_a_config_error(string text)
    {
        File.WriteAllText(_pem, text);
        Assert.Contains("no usable PEM certificate", Assert.Throws<ConfigException>(() => VaultConnection.Open(Vault(_pem), _ => null)).Message);
    }

    [Fact]
    public void A_missing_file_is_a_config_error() =>
        Assert.Contains("could not be read", Assert.Throws<ConfigException>(() => VaultConnection.Open(Vault(_pem + ".missing"), _ => null)).Message);

    [Theory]
    [InlineData("\"caPath\": \"ca.crt\",", "ca.crt")]
    [InlineData("", null)]
    public void The_config_may_set_caPath_in_both_forms(string key, string? expected)
    {
        Assert.Equal(expected, LoadBoth(key).Select(c => c.Vaults[0].CaPath).Distinct().Single());
    }

    [Theory]
    [InlineData("\"caPath\": \"\",")]
    [InlineData("\"caPath\": true,")]
    public void A_caPath_that_is_not_text_is_refused(string key) =>
        Assert.Contains("caPath", Assert.Throws<ConfigException>(() => LoadBoth(key).ToList()).Message);

    private IEnumerable<KeyvaulterConfig> LoadBoth(string key)
    {
        var rest = key + """
            "baseUrl": "https://infisical.example.com", "projectId": "p", "credsPath": "c.env", "folders": ["alpha"],
            "defaultFolder": "alpha", "defaultEnvironment": "prod", "environments": ["prod"]}
            """;
        foreach (var json in new[] { "{\"infisical\": {" + rest + "}", "{\"vaults\": [{\"name\": \"a\", \"type\": \"infisical\", " + rest + "]}" })
        {
            File.WriteAllText(_pem, json);
            yield return ConfigLoader.Load(_pem);
        }
    }

    private void Write(X509Certificate2 certificate) => File.WriteAllText(_pem, certificate.ExportCertificatePem());

    private static VaultConfig Vault(string? caPath) => Harness.DefaultConfig().Vaults[0] with { Name = "bao", CaPath = caPath };

    private static async Task<string> Refused(X509Certificate2 server, string? caPath) =>
        (await Assert.ThrowsAsync<SecretBackendException>(() => Get(server, caPath))).Message;

    private static async Task<string> Get(X509Certificate2 server, string? caPath)
    {
        var handler = new SocketsHttpHandler { UseProxy = false };
        handler.ConnectCallback = (_, _) =>
        {
            Pipe up = new(), down = new();
            _ = Serve(new Duplex(up.Reader.AsStream(), down.Writer.AsStream()), server);
            return ValueTask.FromResult<Stream>(new Duplex(down.Reader.AsStream(), up.Writer.AsStream()));
        };
        using var http = VaultConnection.Client(Vault(caPath), handler, _ => null);
        using var response = await new VaultHttp(http, "OpenBao").SendAsync(new HttpRequestMessage(HttpMethod.Get, $"https://{Host}/"), default);
        return await response.Content.ReadAsStringAsync();
    }

    private static async Task Serve(Stream connection, X509Certificate2 certificate)
    {
        try
        {
            await using var tls = new SslStream(connection);
            await tls.AuthenticateAsServerAsync(certificate);
            await tls.ReadAtLeastAsync(new byte[4096], 1);
            await tls.WriteAsync(Encoding.ASCII.GetBytes("HTTP/1.1 200 OK\r\nContent-Length: 5\r\nConnection: close\r\n\r\nhello"));
        }
        catch (Exception ex) when (ex is IOException or System.Security.Authentication.AuthenticationException)
        {
            // The client refused the certificate and hung up.
        }
    }

    private static X509Certificate2 Authority(string name)
    {
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var request = new CertificateRequest(name, key, HashAlgorithmName.SHA256);
        request.CertificateExtensions.Add(new X509BasicConstraintsExtension(true, false, 0, true));
        return request.CreateSelfSigned(Now.AddDays(-9), Now.AddDays(9));
    }

    private static X509Certificate2 Server(X509Certificate2 authority, string host = Host, DateTimeOffset? until = null)
    {
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var request = new CertificateRequest("CN=" + host, key, HashAlgorithmName.SHA256);
        var names = new SubjectAlternativeNameBuilder();
        names.AddDnsName(host);
        request.CertificateExtensions.Add(names.Build());
        using var certificate = request.Create(authority, Now.AddDays(-5), until ?? Now.AddDays(5), new byte[] { 1, 2, 3 });
        using var withKey = certificate.CopyWithPrivateKey(key);
        return X509CertificateLoader.LoadPkcs12(withKey.Export(X509ContentType.Pfx), null); // Windows needs the key in this form
    }

    /// <summary>One end of the connection.</summary>
    private sealed class Duplex(Stream input, Stream output) : Stream
    {
        public override bool CanRead => true;
        public override bool CanWrite => true;
        public override bool CanSeek => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
        public override void Flush() => output.Flush();
        public override Task FlushAsync(CancellationToken ct) => output.FlushAsync(ct);
        public override int Read(byte[] buffer, int offset, int count) => input.Read(buffer, offset, count);
        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken ct = default) => input.ReadAsync(buffer, ct);
        public override void Write(byte[] buffer, int offset, int count) => output.Write(buffer, offset, count);
        public override ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken ct = default) => output.WriteAsync(buffer, ct);
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();

        protected override void Dispose(bool disposing)
        {
            if (disposing) { input.Dispose(); output.Dispose(); }
            base.Dispose(disposing);
        }
    }
}
