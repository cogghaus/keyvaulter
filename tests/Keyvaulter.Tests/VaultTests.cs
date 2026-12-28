namespace Keyvaulter.Tests;

/// <summary>The vault blocks in the config, and picking one with a flag, or with none.</summary>
public class VaultConfigTests : IDisposable
{
    private readonly string _path = Path.GetTempFileName();
    public void Dispose() => File.Delete(_path);

    private const string Settings = """
        "baseUrl": "https://infisical.example.com", "projectId": "p", "credsPath": "c.env", "folders": ["alpha"],
        "defaultFolder": "alpha", "defaultEnvironment": "prod", "environments": ["prod"]
        """;

    private static string Block(string head) => "{" + head + ", " + Settings + "}";

    private KeyvaulterConfig Load(string json)
    {
        File.WriteAllText(_path, json);
        return ConfigLoader.Load(_path);
    }

    private KeyvaulterConfig LoadVaults(params string[] heads) =>
        Load("{\"vaults\": [" + string.Join(",", heads.Select(Block)) + "]}");

    private string Error(params string[] heads) => Assert.Throws<ConfigException>(() => LoadVaults(heads)).Message;

    [Fact]
    public void Reads_name_alias_default_and_settings()
    {
        var cfg = LoadVaults(
            """ "name": "work", "type": "infisical", "alias": "w" """,
            """ "name": "home-lab", "type": "infisical", "default": true """);

        Assert.Equal(new[] { "work", "home-lab" }, cfg.Vaults.Select(v => v.Name));
        Assert.Equal(new[] { "w", null }, cfg.Vaults.Select(v => v.Alias));
        Assert.Equal(new[] { false, true }, cfg.Vaults.Select(v => v.IsDefault));
        Assert.Equal("https://infisical.example.com", ((InfisicalConfig)cfg.Vaults[1].Settings).BaseUrl);
    }

    [Fact]
    public void The_old_single_infisical_block_still_works()
    {
        var v = Assert.Single(Load("{\"infisical\": {" + Settings + "}}").Vaults);
        Assert.Equal(("infisical", "i", true), (v.Name, v.Alias, v.IsDefault));
    }

    [Fact]
    public void Old_and_new_form_together_are_refused() =>
        Assert.Throws<ConfigException>(() => Load(
            "{\"infisical\": {" + Settings + "}, \"vaults\": [" + Block("\"name\": \"a\", \"type\": \"infisical\"") + "]}"));

    [Theory]
    [InlineData("{\"vaults\": []}")]
    [InlineData("{\"vaults\": {}}")]
    [InlineData("{\"vaults\": [1]}")]
    [InlineData("{}")]
    public void No_usable_vault_is_refused(string json) => Assert.Throws<ConfigException>(() => Load(json));

    [Theory]
    [InlineData(""" "type": "infisical" """)]                                       // no name
    [InlineData(""" "name": "Work", "type": "infisical" """)]
    [InlineData(""" "name": "has space", "type": "infisical" """)]
    [InlineData(""" "name": "clip", "type": "infisical" """)]                       // taken by an option
    [InlineData(""" "name": "help", "type": "infisical" """)]
    [InlineData(""" "name": "work", "type": "infisical", "alias": "n" """)]         // taken by an option
    [InlineData(""" "name": "work", "type": "infisical", "alias": "v" """)]
    [InlineData(""" "name": "work", "type": "infisical", "alias": "ww" """)]
    [InlineData(""" "name": "work", "type": "infisical", "alias": "" """)]
    [InlineData(""" "name": "work", "type": "infisical", "alias": 1 """)]
    [InlineData(""" "name": "work", "type": "infisical", "default": "yes" """)]
    [InlineData(""" "name": "work" """)]                                            // no type
    [InlineData(""" "name": "work", "type": "other" """)]
    public void A_bad_block_is_refused(string head) => Error(head);

    [Fact]
    public void Duplicates_are_refused()
    {
        Error(""" "name": "a1", "type": "infisical" """, """ "name": "a1", "type": "infisical" """);
        Error(""" "name": "a1", "type": "infisical", "alias": "x" """, """ "name": "b1", "type": "infisical", "alias": "x" """);
        Error(""" "name": "a1", "type": "infisical", "default": true """, """ "name": "b1", "type": "infisical", "default": true """);
    }

    [Fact]
    public void A_missing_setting_names_the_vault_it_is_in()
    {
        var ex = Assert.Throws<ConfigException>(() => Load("""{"vaults": [{"name": "work", "type": "infisical"}]}"""));
        Assert.Contains("work", ex.Message);
        Assert.Contains("baseUrl", ex.Message);
    }
}

public class VaultSelectionTests
{
    private readonly FakeTarget _work = new FakeTarget().Seed("prod", "alpha", "MY_KEY", "value-in-work");
    private readonly FakeTarget _home = new FakeTarget().Seed("prod", "alpha", "MY_KEY", "value-in-home");

    private Harness Two(bool withDefault = true)
    {
        var (scope, settings) = (Harness.DefaultConfig().Vaults[0].Scope, Harness.DefaultConfig().Vaults[0].Settings);
        var cfg = new KeyvaulterConfig(new[]
        {
            new VaultConfig("work", "w", false, scope, settings),
            new VaultConfig("home", null, withDefault, scope, settings),
        });
        return new Harness { ConfigLoader = () => cfg, TargetFactory = v => v.Name == "work" ? _work : _home };
    }

    [Theory]
    [InlineData("-w", "value-in-work")]
    [InlineData("--work", "value-in-work")]
    [InlineData("--home", "value-in-home")]
    public async Task A_flag_picks_the_vault(string flag, string expected)
    {
        var h = Two();
        Assert.Equal(0, await h.Run("copy", flag, "MY_KEY"));
        Assert.Equal(expected, Assert.Single(h.SecretClip.Puts));
    }

    [Fact]
    public async Task No_flag_uses_the_default_vault()
    {
        var h = Two();
        Assert.Equal(0, await h.Run("copy", "MY_KEY"));
        Assert.Equal("value-in-home", Assert.Single(h.SecretClip.Puts));
    }

    [Fact]
    public async Task No_flag_and_no_default_is_a_usage_error_that_lists_the_flags()
    {
        var h = Two(withDefault: false);
        Assert.Equal(2, await h.Run("copy", "MY_KEY"));
        Assert.Contains("-w / --work", h.IO.Err);
        Assert.Contains("--home", h.IO.Err);
        Assert.Empty(h.SecretClip.Puts);
    }

    [Fact]
    public async Task A_single_vault_needs_no_default_mark()
    {
        var (scope, settings) = (Harness.DefaultConfig().Vaults[0].Scope, Harness.DefaultConfig().Vaults[0].Settings);
        var h = new Harness { ConfigLoader = () => new(new[] { new VaultConfig("work", null, false, scope, settings) }), TargetFactory = _ => _work };
        Assert.Equal(0, await h.Run("list"));
        Assert.Contains("MY_KEY", h.IO.Out);
    }

    [Theory]
    [InlineData("-x")]
    [InlineData("--wat")]
    [InlineData("-i")]
    public async Task An_unknown_flag_touches_nothing_and_is_not_echoed(string flag)
    {
        var h = Two();
        Assert.Equal(2, await h.Run("remove", flag, "-n", "MY_KEY", "--confirm", "MY_KEY"));
        Assert.Equal(0, _work.WriteCount + _home.WriteCount);
        Assert.DoesNotContain(flag + " ", h.IO.Err);
        Assert.Contains("--work", h.IO.Err);
    }

    [Fact]
    public async Task With_several_vaults_the_output_and_the_remove_prompt_say_which()
    {
        var h = Two();
        h.IO.Stdin.Enqueue(Dummy.Secret);
        Assert.Equal(0, await h.Run("add", "-w", "-n", "NEW_KEY", "--stdin"));
        Assert.Contains("vault=work", h.IO.Out);

        h.IO.Lines.Enqueue("MY_KEY");
        Assert.Equal(0, await h.Run("remove", "-n", "MY_KEY"));
        Assert.Contains("home", Assert.Single(h.IO.LinePrompts));
        Assert.Contains("vault=home", h.IO.Out);
        Assert.Single(_home.Deletes);
        Assert.Empty(_work.Deletes);
    }

    [Theory]
    [InlineData("prod", "home (prod)")]
    [InlineData("prod", "work (prod)", "-w")]
    [InlineData("dev", "work (dev)", "-w", "-e", "dev")]
    public async Task With_several_vaults_list_starts_with_the_vault_and_environment(string env, string heading, params string[] args)
    {
        var h = Two();
        Assert.Equal(0, await h.Run(new[] { "list" }.Concat(args).ToArray()));
        Assert.Equal(heading, h.IO.OutLines()[0]);
        Assert.Equal(env == "prod", h.IO.OutLines().Contains("  MY_KEY")); // an empty environment still says where it looked
    }
}
