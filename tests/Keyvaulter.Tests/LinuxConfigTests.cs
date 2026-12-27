namespace Keyvaulter.Tests;

public class LinuxConfigTests
{
    private static Func<string, string?> Env(params (string Key, string Value)[] vars) =>
        k => vars.Where(v => v.Key == k).Select(v => v.Value).FirstOrDefault();

    [Fact]
    public void ResolvePath_off_Windows_needs_no_APPDATA()
    {
        if (OperatingSystem.IsWindows()) return;
        Assert.Equal("/home/user/.config/keyvaulter/config.json", ConfigLoader.ResolvePath(Env(("HOME", "/home/user"))));
    }

    [Theory]
    [InlineData("/custom/conf", "/custom/conf/keyvaulter/config.json")]
    [InlineData("/custom/conf/", "/custom/conf/keyvaulter/config.json")]
    [InlineData("relative/conf", "/home/user/.config/keyvaulter/config.json")] // the XDG spec says to ignore it
    [InlineData("", "/home/user/.config/keyvaulter/config.json")]
    public void ResolvePath_on_Linux_honours_an_absolute_XDG_CONFIG_HOME(string xdg, string expected)
    {
        var path = ConfigLoader.ResolvePath(Env(("HOME", "/home/user"), ("XDG_CONFIG_HOME", xdg)), isWindows: false);
        Assert.Equal(expected, path);
    }

    [Fact]
    public void ResolvePath_on_Linux_prefers_the_override()
    {
        var path = ConfigLoader.ResolvePath(Env(("KEYVAULTER_CONFIG", "/x.json"), ("HOME", "/home/user")), isWindows: false);
        Assert.Equal("/x.json", path);
    }

    [Fact]
    public void ResolvePath_on_Linux_without_HOME_names_the_override()
    {
        var ex = Assert.Throws<ConfigException>(() => ConfigLoader.ResolvePath(_ => null, isWindows: false));
        Assert.Contains("KEYVAULTER_CONFIG", ex.Message);
    }

    [Fact]
    public void ResolvePath_on_Windows_ignores_HOME()
    {
        Assert.Throws<ConfigException>(() => ConfigLoader.ResolvePath(Env(("HOME", "/home/user")), isWindows: true));
    }

    [Theory]
    [InlineData("~/creds.env", false, "/home/user/creds.env")]
    [InlineData("/etc/~/creds.env", false, "/etc/~/creds.env")]
    [InlineData("~/creds.env", true, "~/creds.env")]
    public void ExpandPath_expands_a_leading_tilde_only_off_Windows(string path, bool windows, string expected)
    {
        Assert.Equal(expected, ConfigLoader.ExpandPath(path, Env(("HOME", "/home/user")), windows));
    }

    [Fact]
    public void ExpandPath_with_a_tilde_and_no_HOME_is_a_config_error()
    {
        Assert.Throws<ConfigException>(() => ConfigLoader.ExpandPath("~/creds.env", _ => null, isWindows: false));
    }
}
