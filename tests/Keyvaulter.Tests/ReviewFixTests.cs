using System.Net;

namespace Keyvaulter.Tests;

/// <summary>Tests pinning the review fixes (clipboard on every path, -v warning on every path,
/// whole-environment duplicate check, --stdin needs redirected input, https only, quoted creds).</summary>
public class ClipboardClearedOnEveryPathTests
{
    public static IEnumerable<object[]> UsageErrorsWithClip() => new[]
    {
        new object[] { new[] { "add", "-i", "--clip", "--bogus" } },     // unknown option
        new object[] { new[] { "add", "-i", "--clip", "--stdin" } },     // two value sources
        new object[] { new[] { "list", "-i", "--clip" } },               // clip on a command that takes none
        new object[] { new[] { "rotate", "-i", "--clip" } },             // rotate without -n
    };

    [Theory]
    [MemberData(nameof(UsageErrorsWithClip))]
    public async Task Clip_clears_the_clipboard_on_a_usage_error(string[] args)
    {
        var h = new Harness();
        h.IO.Clipboard = Dummy.Secret;
        var code = await h.Run(args);

        Assert.Equal(2, code);
        Assert.True(h.IO.ClipboardCleared);
    }

    [Fact]
    public async Task Clip_clears_the_clipboard_when_the_config_is_missing()
    {
        var h = new Harness { ConfigLoader = () => throw new ConfigException("no config") };
        h.IO.Clipboard = Dummy.Secret;
        var code = await h.Run("add", "-i", "-n", "MY_KEY", "--clip");

        Assert.Equal(2, code);
        Assert.True(h.IO.ClipboardCleared);
    }

    [Fact]
    public async Task Clip_clears_the_clipboard_when_loading_the_config_throws_something_else()
    {
        var h = new Harness { ConfigLoader = () => throw new InvalidOperationException("boom") };
        h.IO.Clipboard = Dummy.Secret;
        var ex = await Record.ExceptionAsync(() => h.Run("add", "-i", "-n", "MY_KEY", "--clip"));

        Assert.Null(ex);
        Assert.True(h.IO.ClipboardCleared);
    }

    [Fact]
    public async Task Clip_clears_the_clipboard_when_creating_the_target_throws()
    {
        var h = new Harness { TargetFactory = _ => throw new InvalidOperationException("boom") };
        h.IO.Clipboard = Dummy.Secret;
        var ex = await Record.ExceptionAsync(() => h.Run("add", "-i", "-n", "MY_KEY", "--clip"));

        Assert.Null(ex);
        Assert.True(h.IO.ClipboardCleared);
    }

    [Fact]
    public async Task An_unexpected_error_from_config_or_target_creation_exits_4_without_echoing_its_text()
    {
        var h = new Harness { TargetFactory = _ => throw new InvalidOperationException($"boom {Dummy.Secret}") };
        var code = -1;
        var ex = await Record.ExceptionAsync(async () => code = await h.Run("add", "-i", "-n", "MY_KEY", "-v", Dummy.Secret));

        Assert.Null(ex);
        Assert.Equal(4, code);
        Assert.DoesNotContain(Dummy.Secret, h.IO.Out);
        Assert.DoesNotContain("boom", h.IO.Err);
    }
}

public class HistoryWarningOnEveryPathTests
{
    public static IEnumerable<object[]> PathsWithValueFlag() => new[]
    {
        new object[] { new[] { "add", "-i", "-n", "bad_name", "-v", Dummy.Secret } },               // bad name
        new object[] { new[] { "add", "-i", "-n", "EXISTS_KEY", "-v", Dummy.Secret } },             // exists
        new object[] { new[] { "rotate", "-i", "-n", "ABSENT_KEY", "-v", Dummy.Secret } },          // absent
        new object[] { new[] { "add", "-i", "-n", "NEW_KEY", "-f", "nope", "-v", Dummy.Secret } },  // unknown folder
        new object[] { new[] { "add", "-i", "-n", "NEW_KEY", "-e", "nope", "-v", Dummy.Secret } },  // unknown environment
        new object[] { new[] { "add", "-i", "-v", Dummy.Secret, "--clip" } },                       // usage: two sources
        new object[] { new[] { "list", "-i", "-v", Dummy.Secret } },                                // usage: -v on list
        new object[] { new[] { "add", "-i", "-n", "NEW_KEY", "-v", Dummy.Secret, "--bogus" } },     // usage: unknown option
        new object[] { new[] { "add", "-i", "-n", "NEW_KEY", "-v", "short" } },                     // short value
    };

    [Theory]
    [MemberData(nameof(PathsWithValueFlag))]
    public async Task Value_flag_always_warns_about_shell_history_and_never_echoes_the_value(string[] args)
    {
        var h = new Harness();
        h.Target.Seed("prod", "alpha", "EXISTS_KEY");
        await h.Run(args);

        Assert.Contains("shell history", h.IO.Err);
        Assert.DoesNotContain(Dummy.Secret, h.IO.All);
    }

    [Fact]
    public async Task Value_flag_warns_even_when_the_config_is_missing()
    {
        var h = new Harness { ConfigLoader = () => throw new ConfigException("no config") };
        await h.Run("add", "-i", "-n", "MY_KEY", "-v", Dummy.Secret);

        Assert.Contains("shell history", h.IO.Err);
        Assert.DoesNotContain(Dummy.Secret, h.IO.All);
    }

    [Fact]
    public async Task Warning_is_printed_once_per_run()
    {
        var h = new Harness();
        await h.Run("add", "-i", "-n", "MY_KEY", "-v", Dummy.Secret);

        var count = h.IO.Err.Split("shell history").Length - 1;
        Assert.Equal(1, count);
    }
}

public class WholeEnvironmentDuplicateCheckTests
{
    [Theory]
    [InlineData("")]            // the root path
    [InlineData("unconfigured")] // a folder that is not in the config
    [InlineData("alpha/sub")]    // a subfolder of a configured folder
    public async Task Add_refuses_a_name_that_lives_outside_the_configured_folders(string where)
    {
        var h = new Harness();
        h.Target.Seed("prod", where, "MY_KEY");
        var code = await h.Run("add", "-i", "-n", "MY_KEY", "-v", Dummy.Secret);

        Assert.Equal(3, code);
        Assert.Empty(h.Target.Creates);
    }

    [Fact]
    public async Task Add_of_a_pending_name_also_checks_the_whole_environment()
    {
        var h = new Harness { Now = new DateTime(2026, 12, 19, 14, 30, 5, DateTimeKind.Local) };
        h.Target.Seed("prod", "", "PENDING_20261219_143005");
        var code = await h.Run("add", "-i", "-v", Dummy.Secret);

        Assert.Equal(3, code);
        Assert.Empty(h.Target.Creates);
    }

    [Fact]
    public async Task Add_checks_for_duplicates_with_one_whole_environment_listing()
    {
        var h = new Harness();
        await h.Run("add", "-i", "-n", "MY_KEY", "-v", Dummy.Secret);

        Assert.Equal(1, h.Target.ListAllCalls);
    }

    [Fact]
    public async Task Add_still_allows_a_name_that_only_exists_in_another_environment()
    {
        var h = new Harness();
        h.Target.Seed("dev", "", "MY_KEY");
        var code = await h.Run("add", "-i", "-n", "MY_KEY", "-e", "prod", "-v", Dummy.Secret);

        Assert.Equal(0, code);
        Assert.Single(h.Target.Creates);
    }

    [Fact]
    public async Task Add_backend_failure_while_listing_the_environment_exits_4()
    {
        var h = new Harness();
        h.Target.Fail = new SecretBackendException("HTTP 500");
        var code = await h.Run("add", "-i", "-n", "MY_KEY", "-v", Dummy.Secret);

        Assert.Equal(4, code);
        Assert.Empty(h.Target.Creates);
    }
}

public class InfisicalListAllTests
{
    private const string Token = "tok-dummy-123";
    private const string Project = "00000000-0000-0000-0000-000000000000";

    private static (InfisicalClient Client, FakeHandler Handler) Make(Func<Seen, HttpResponseMessage> respond)
    {
        var handler = new FakeHandler();
        handler.Respond = seen => seen.Uri.AbsolutePath == "/api/v1/auth/universal-auth/login"
            ? FakeHandler.Json(HttpStatusCode.OK, $$"""{"accessToken":"{{Token}}","expiresIn":3600}""")
            : respond(seen);
        var cfg = new InfisicalConfig("https://infisical.example.com", Project, "creds-placeholder.env");
        return (new InfisicalClient(new HttpClient(handler), cfg, new InfisicalCredentials("id-dummy", "secret-dummy")), handler);
    }

    private const string Listing = """
        {"secrets":[
          {"secretKey":"A_KEY","secretValue":"v1","secretPath":"/alpha"},
          {"secretKey":"B_KEY","secretValue":"v2","secretPath":"/"},
          {"secretKey":"C_KEY","secretValue":"v3","secretPath":"/alpha/sub"},
          {"secretKey":"D_KEY","secretValue":"v4","secretPath":"/unconfigured"}
        ]}
        """;

    [Fact]
    public async Task ListAll_makes_one_recursive_request_from_the_root_path()
    {
        var (client, handler) = Make(_ => FakeHandler.Json(HttpStatusCode.OK, Listing));
        await client.ListAllAsync("prod");

        var list = Assert.Single(handler.Requests, r => r.Method == "GET");
        Assert.Equal("/api/v3/secrets/raw", list.Uri.AbsolutePath);
        Assert.Equal("/", list.Query("secretPath"));
        Assert.Equal("true", list.Query("recursive"));
        Assert.Equal("prod", list.Query("environment"));
        Assert.Equal(Project, list.Query("workspaceId"));
        Assert.Equal($"Bearer {Token}", list.Auth);
    }

    [Fact]
    public async Task ListAll_maps_each_secret_path_to_a_folder_without_the_leading_slash()
    {
        var (client, _) = Make(_ => FakeHandler.Json(HttpStatusCode.OK, Listing));
        var refs = await client.ListAllAsync("prod");

        Assert.Equal(
            new[] { new SecretRef("A_KEY", "alpha"), new SecretRef("B_KEY", ""), new SecretRef("C_KEY", "alpha/sub"), new SecretRef("D_KEY", "unconfigured") },
            refs);
    }

    [Fact]
    public async Task ListAll_returns_nothing_for_an_environment_that_does_not_exist_404()
    {
        var (client, _) = Make(_ => new HttpResponseMessage(HttpStatusCode.NotFound));
        var refs = await client.ListAllAsync("staging");

        Assert.Empty(refs);
    }

    [Fact]
    public async Task ListAll_failure_throws_SecretBackendException_with_the_status()
    {
        var (client, _) = Make(_ => new HttpResponseMessage(HttpStatusCode.Forbidden));
        var ex = await Assert.ThrowsAsync<SecretBackendException>(() => client.ListAllAsync("prod"));

        Assert.Contains("403", ex.Message);
    }

}

public class StdinNeedsRedirectedInputTests
{
    [Fact]
    public async Task Stdin_on_an_interactive_terminal_is_refused_and_reads_nothing()
    {
        var h = new Harness();
        h.IO.IsInputRedirected = false;
        h.IO.Stdin.Enqueue(Dummy.Secret);
        var code = await h.Run("add", "-i", "-n", "MY_KEY", "--stdin");

        Assert.Equal(3, code);
        Assert.Contains("--stdin needs redirected input", h.IO.Err);
        Assert.Empty(h.Target.Creates);
    }

    [Fact]
    public async Task Stdin_refusal_applies_to_rotate_too()
    {
        var h = new Harness();
        h.Target.Seed("prod", "alpha", "MY_KEY");
        h.IO.IsInputRedirected = false;
        h.IO.Stdin.Enqueue(Dummy.Secret);
        var code = await h.Run("rotate", "-i", "-n", "MY_KEY", "--stdin");

        Assert.Equal(3, code);
        Assert.Contains("--stdin needs redirected input", h.IO.Err);
        Assert.Empty(h.Target.Updates);
    }

    [Fact]
    public async Task Stdin_with_redirected_input_still_works()
    {
        var h = new Harness();
        h.IO.IsInputRedirected = true;
        h.IO.Stdin.Enqueue(Dummy.Secret);
        var code = await h.Run("add", "-i", "-n", "MY_KEY", "--stdin");

        Assert.Equal(0, code);
        Assert.DoesNotContain("--stdin needs redirected input", h.IO.Err);
    }
}

public class BaseUrlMustBeHttpsTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "keyvaulter-tests-" + Guid.NewGuid().ToString("N"));

    public BaseUrlMustBeHttpsTests() => Directory.CreateDirectory(_dir);
    public void Dispose() { try { Directory.Delete(_dir, true); } catch { } }

    private string ConfigWith(string baseUrl)
    {
        var p = Path.Combine(_dir, Guid.NewGuid().ToString("N") + ".json");
        File.WriteAllText(p, $$$"""
            {"infisical":{"baseUrl":"{{{baseUrl}}}","projectId":"00000000-0000-0000-0000-000000000000",
             "credsPath":"c.env","folders":["alpha"],"defaultFolder":"alpha",
             "defaultEnvironment":"prod","environments":["prod"]}}
            """);
        return p;
    }

    [Theory]
    [InlineData("http://infisical.example.com")]
    [InlineData("ftp://infisical.example.com")]
    [InlineData("infisical.example.com")]
    [InlineData("//infisical.example.com")]
    [InlineData("https://")]
    public void Non_https_or_malformed_base_url_is_refused(string baseUrl)
    {
        var ex = Assert.Throws<ConfigException>(() => ConfigLoader.Load(ConfigWith(baseUrl)));
        Assert.Contains("https", ex.Message);
    }

    [Theory]
    [InlineData("https://infisical.example.com")]
    [InlineData("https://infisical.example.com/")]
    [InlineData("HTTPS://infisical.example.com")]
    public void Https_base_url_is_accepted(string baseUrl)
    {
        var cfg = ConfigLoader.Load(ConfigWith(baseUrl));
        Assert.Equal(baseUrl, ((InfisicalConfig)cfg.Vaults[0].Settings).BaseUrl);
    }

    [Fact]
    public async Task A_non_https_base_url_makes_the_app_exit_2()
    {
        var h = new Harness { ConfigLoader = () => ConfigLoader.Load(ConfigWith("http://infisical.example.com")) };
        var code = await h.Run("list", "-i");

        Assert.Equal(2, code);
        Assert.Contains("https", h.IO.Err);
    }
}

public class CredsFileQuoteTests
{
    [Theory]
    [InlineData("INFISICAL_CLIENT_ID=\"id-dummy\"\nINFISICAL_CLIENT_SECRET=\"secret-dummy\"\n")]
    [InlineData("INFISICAL_CLIENT_ID='id-dummy'\nINFISICAL_CLIENT_SECRET='secret-dummy'\n")]
    [InlineData("INFISICAL_CLIENT_ID = \"id-dummy\" \r\nINFISICAL_CLIENT_SECRET = 'secret-dummy' \r\n")]
    public void One_pair_of_matching_surrounding_quotes_is_stripped(string text)
    {
        var c = CredsFile.Parse(text, "INFISICAL_CLIENT_ID", "INFISICAL_CLIENT_SECRET");
        Assert.Equal("id-dummy", c["INFISICAL_CLIENT_ID"]);
        Assert.Equal("secret-dummy", c["INFISICAL_CLIENT_SECRET"]);
    }

    [Theory]
    [InlineData("\"id-dummy'", "\"id-dummy'")]        // mismatched quotes are left alone
    [InlineData("\"id-dummy", "\"id-dummy")]          // an unbalanced quote is left alone
    [InlineData("\"\"id-dummy\"\"", "\"id-dummy\"")]  // only ONE pair is stripped
    [InlineData("id-\"du\"mmy", "id-\"du\"mmy")]      // interior quotes are left alone
    public void Other_quote_shapes_are_kept_as_written(string raw, string expected)
    {
        var c = CredsFile.Parse($"INFISICAL_CLIENT_ID={raw}\nINFISICAL_CLIENT_SECRET=secret-dummy\n", "INFISICAL_CLIENT_ID", "INFISICAL_CLIENT_SECRET");
        Assert.Equal(expected, c["INFISICAL_CLIENT_ID"]);
    }

    [Fact]
    public void A_value_that_is_only_a_pair_of_quotes_counts_as_missing()
    {
        Assert.Throws<ConfigException>(() => CredsFile.Parse("INFISICAL_CLIENT_ID=\"\"\nINFISICAL_CLIENT_SECRET=secret-dummy\n", "INFISICAL_CLIENT_ID", "INFISICAL_CLIENT_SECRET"));
    }
}
