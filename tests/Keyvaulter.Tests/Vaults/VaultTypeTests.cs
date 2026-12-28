namespace Keyvaulter.Tests;

/// <summary>A kind of vault that is not Infisical plugs in with one entry in the table of types.</summary>
public class VaultTypeTests : IDisposable
{
    private readonly string _path = Path.GetTempFileName();
    public void Dispose() => File.Delete(_path);

    private sealed record ShelfSettings(string Shelf, ISecretTarget Target) : VaultSettings
    {
        public override ISecretTarget Open(VaultServices services) => Target;
    }

    private readonly FakeTarget _target = new FakeTarget().Seed("prod", "alpha", "MY_KEY", Dummy.Secret);

    private KeyvaulterConfig Load(string type, string extra = "")
    {
        File.WriteAllText(_path, "{\"vaults\": [{\"name\": \"mine\", \"type\": \"" + type + "\", " + extra + """
            "folders": ["alpha"], "defaultFolder": "alpha", "defaultEnvironment": "prod", "environments": ["prod"]}]}
            """);
        return ConfigLoader.Load(_path, new Dictionary<string, Func<VaultSection, VaultSettings>>
        {
            ["shelf"] = s => new ShelfSettings(s.Str("shelf"), _target),
        });
    }

    [Fact]
    public async Task Its_own_keys_are_read_and_the_commands_work_unchanged()
    {
        var cfg = Load("shelf", "\"shelf\": \"top\", ");
        Assert.Equal("top", ((ShelfSettings)cfg.Vaults[0].Settings).Shelf);

        var h = new Harness { ConfigLoader = () => cfg, TargetFactory = v => v.Settings.Open(new VaultServices(new HttpClient(), _ => null)) };
        Assert.Equal(0, await h.Run("copy", "--mine", "MY_KEY"));
        Assert.Equal(Dummy.Secret, Assert.Single(h.SecretClip.Puts));
    }

    [Fact]
    public void A_missing_key_of_its_own_names_the_vault() =>
        Assert.Contains("vault mine: shelf", Assert.Throws<ConfigException>(() => Load("shelf")).Message);

    [Fact]
    public void An_unknown_type_lists_the_supported_ones() =>
        Assert.Contains("shelf", Assert.Throws<ConfigException>(() => Load("nope")).Message);
}
