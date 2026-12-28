namespace Keyvaulter.Tests;

public static class RepoPaths
{
    public static string Root()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir != null && !File.Exists(Path.Combine(dir.FullName, "keyvaulter.sln")))
            dir = dir.Parent;
        return dir?.FullName ?? throw new InvalidOperationException("repo root (keyvaulter.sln) not found above the test output folder");
    }
}

public class ConfigTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "keyvaulter-tests-" + Guid.NewGuid().ToString("N"));

    public ConfigTests() => Directory.CreateDirectory(_dir);
    public void Dispose() { try { Directory.Delete(_dir, true); } catch { } }

    private string Write(string name, string text)
    {
        var p = Path.Combine(_dir, name);
        File.WriteAllText(p, text);
        return p;
    }

    private const string Good = """
        {
          "infisical": {
            "baseUrl": "https://infisical.example.com/",
            "projectId": "11111111-2222-3333-4444-555555555555",
            "credsPath": "creds-placeholder.env",
            "folders": ["alpha", "beta"],
            "defaultFolder": "beta",
            "defaultEnvironment": "dev",
            "environments": ["prod", "dev"]
          }
        }
        """;

    [Fact]
    public void ResolvePath_prefers_the_KEYVAULTER_CONFIG_override()
    {
        var path = ConfigLoader.ResolvePath(k => k == "KEYVAULTER_CONFIG" ? "override-config.json" : "ignored");
        Assert.Equal("override-config.json", path);
    }

    [Fact]
    public void ResolvePath_defaults_to_APPDATA_keyvaulter_config_json()
    {
        var path = ConfigLoader.ResolvePath(k => k == "APPDATA" ? Path.Combine(_dir, "roaming") : null, isWindows: true);
        Assert.Equal(Path.Combine(_dir, "roaming", "keyvaulter", "config.json"), path);
    }

    [Fact]
    public void Load_parses_every_key()
    {
        var vault = ConfigLoader.Load(Write("good.json", Good)).Vaults[0];
        var (cfg, scope) = ((InfisicalConfig)vault.Settings, vault.Scope);

        Assert.Equal("https://infisical.example.com/", cfg.BaseUrl);
        Assert.Equal("11111111-2222-3333-4444-555555555555", cfg.ProjectId);
        Assert.Equal("creds-placeholder.env", cfg.CredsPath);
        Assert.Equal(new[] { "alpha", "beta" }, scope.Folders);
        Assert.Equal("beta", scope.DefaultFolder);
        Assert.Equal("dev", scope.DefaultEnvironment);
        Assert.Equal(new[] { "prod", "dev" }, scope.Environments);
    }

    [Fact]
    public void Load_of_a_missing_file_throws_ConfigException_naming_the_variable_override()
    {
        var ex = Assert.Throws<ConfigException>(() => ConfigLoader.Load(Path.Combine(_dir, "nope.json")));
        Assert.Contains("KEYVAULTER_CONFIG", ex.Message);
    }

    [Fact]
    public void Load_of_malformed_json_throws_ConfigException()
    {
        Assert.Throws<ConfigException>(() => ConfigLoader.Load(Write("bad.json", "{ not json")));
    }

    [Theory]
    [InlineData("baseUrl")]
    [InlineData("projectId")]
    [InlineData("credsPath")]
    [InlineData("folders")]
    [InlineData("defaultFolder")]
    [InlineData("defaultEnvironment")]
    [InlineData("environments")]
    public void Load_throws_when_a_required_key_is_missing(string key)
    {
        var root = System.Text.Json.Nodes.JsonNode.Parse(Good)!;
        root["infisical"]!.AsObject().Remove(key);
        Assert.Throws<ConfigException>(() => ConfigLoader.Load(Write("missing.json", root.ToJsonString())));
    }

    [Fact]
    public void Load_throws_when_defaultFolder_is_not_in_the_folders_list()
    {
        var text = Good.Replace("\"defaultFolder\": \"beta\"", "\"defaultFolder\": \"gamma\"");
        Assert.Throws<ConfigException>(() => ConfigLoader.Load(Write("df.json", text)));
    }

    [Fact]
    public void Load_throws_when_defaultEnvironment_is_not_in_the_environments_list()
    {
        var text = Good.Replace("\"defaultEnvironment\": \"dev\"", "\"defaultEnvironment\": \"staging\"");
        Assert.Throws<ConfigException>(() => ConfigLoader.Load(Write("de.json", text)));
    }

    [Fact]
    public void The_committed_example_config_loads_and_holds_only_placeholders()
    {
        var vault = ConfigLoader.Load(Path.Combine(RepoPaths.Root(), "config.example.json")).Vaults[0];
        var (cfg, scope) = ((InfisicalConfig)vault.Settings, vault.Scope);

        Assert.Equal("00000000-0000-0000-0000-000000000000", cfg.ProjectId);
        Assert.Contains("example.com", cfg.BaseUrl);
        Assert.EndsWith("example.com", new Uri(cfg.BaseUrl).Host);
        Assert.Contains(scope.DefaultFolder, scope.Folders);
        Assert.Contains(scope.DefaultEnvironment, scope.Environments);
    }
}

public class CredsFileTests
{
    [Fact]
    public void Parse_reads_client_id_and_secret()
    {
        var c = CredsFile.Parse("INFISICAL_CLIENT_ID=id-dummy-1\nINFISICAL_CLIENT_SECRET=secret-dummy-2\n", "INFISICAL_CLIENT_ID", "INFISICAL_CLIENT_SECRET");
        Assert.Equal("id-dummy-1", c["INFISICAL_CLIENT_ID"]);
        Assert.Equal("secret-dummy-2", c["INFISICAL_CLIENT_SECRET"]);
    }

    [Fact]
    public void Parse_tolerates_CRLF_spaces_comments_and_extra_keys()
    {
        var text = "# comment\r\n  INFISICAL_CLIENT_ID = id-dummy-1 \r\nOTHER=x\r\nINFISICAL_CLIENT_SECRET=secret-dummy-2\r\n";
        var c = CredsFile.Parse(text, "INFISICAL_CLIENT_ID", "INFISICAL_CLIENT_SECRET");
        Assert.Equal("id-dummy-1", c["INFISICAL_CLIENT_ID"]);
        Assert.Equal("secret-dummy-2", c["INFISICAL_CLIENT_SECRET"]);
    }

    [Theory]
    [InlineData("INFISICAL_CLIENT_ID=only-id-dummy\n")]
    [InlineData("INFISICAL_CLIENT_SECRET=only-secret-dummy\n")]
    [InlineData("")]
    public void Parse_throws_ConfigException_without_leaking_values_when_a_key_is_missing(string text)
    {
        var ex = Assert.Throws<ConfigException>(() => CredsFile.Parse(text, "INFISICAL_CLIENT_ID", "INFISICAL_CLIENT_SECRET"));
        Assert.DoesNotContain("only-id-dummy", ex.Message);
        Assert.DoesNotContain("only-secret-dummy", ex.Message);
    }

    [Fact]
    public void Load_of_a_missing_file_throws_ConfigException()
    {
        Assert.Throws<ConfigException>(() => CredsFile.Load(Path.Combine(Path.GetTempPath(), "keyvaulter-no-such-creds-" + Guid.NewGuid().ToString("N")), "INFISICAL_CLIENT_ID", "INFISICAL_CLIENT_SECRET"));
    }
}

public class VersionTests
{
    [Fact]
    public void VersionInfo_matches_the_VERSION_file()
    {
        var expected = File.ReadAllText(Path.Combine(RepoPaths.Root(), "VERSION")).Trim();
        Assert.Matches(@"^\d+\.\d+\.\d+", expected);
        Assert.Equal(expected, VersionInfo.Current);
    }

    [Fact]
    public void The_csproj_reads_the_VERSION_file_instead_of_hardcoding_a_version()
    {
        var csproj = File.ReadAllText(Path.Combine(RepoPaths.Root(), "src", "Keyvaulter", "Keyvaulter.csproj"));
        Assert.Contains("VERSION", csproj);
        Assert.Contains("ReadAllText", csproj);
    }
}
