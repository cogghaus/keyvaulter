namespace Keyvaulter.Tests;

public class AppTests
{
    public static IEnumerable<object[]> UsageErrors() => ArgParserTests.UsageErrors();

    [Theory]
    [MemberData(nameof(UsageErrors))]
    public async Task Usage_errors_exit_2_with_a_message_on_stderr_and_no_writes(string[] args)
    {
        var h = new Harness();
        var code = await h.Run(args);

        Assert.Equal(2, code);
        Assert.False(string.IsNullOrWhiteSpace(h.IO.Err));
        Assert.Equal(0, h.Target.WriteCount);
    }

    [Fact]
    public async Task Version_prints_the_version_and_exits_0_without_needing_config()
    {
        var h = new Harness { ConfigLoader = () => throw new ConfigException("no config") };
        var code = await h.Run("--version");

        Assert.Equal(0, code);
        Assert.Contains(Harness.Version, h.IO.Out);
    }

    [Fact]
    public async Task Help_lists_every_command_and_exits_0_without_needing_config()
    {
        var h = new Harness { ConfigLoader = () => throw new ConfigException("no config") };
        var code = await h.Run("--help");

        Assert.Equal(0, code);
        foreach (var word in new[] { "add", "rotate", "list", "remove", "--infisical", "--clip", "--stdin", "--confirm" })
            Assert.Contains(word, h.IO.Out);
    }

    [Theory]
    [InlineData("add", "-i", "-n", "MY_KEY", "-v", "abcdefgh1")]
    [InlineData("rotate", "-i", "-n", "MY_KEY", "-v", "abcdefgh1")]
    [InlineData("list", "-i")]
    [InlineData("remove", "-i", "-n", "MY_KEY", "--confirm", "MY_KEY")]
    public async Task Missing_config_exits_2_with_a_clear_message_and_touches_nothing(params string[] args)
    {
        var h = new Harness { ConfigLoader = () => throw new ConfigException("Config file not found at the expected path") };
        var code = await h.Run(args);

        Assert.Equal(2, code);
        Assert.Contains("Config file not found", h.IO.Err);
        Assert.Equal(0, h.Target.WriteCount);
    }
}
