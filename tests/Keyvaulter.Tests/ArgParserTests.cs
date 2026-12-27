namespace Keyvaulter.Tests;

public class ArgParserTests
{
    [Fact]
    public void Add_parses_all_options()
    {
        var p = ArgParser.Parse(new[] { "add", "-i", "-n", "MY_KEY", "-f", "alpha", "-e", "dev", "-v", "abcdefgh" });
        Assert.Null(p.Error);
        Assert.Equal("add", p.Command);
        Assert.Equal("-i", p.VaultFlag);
        Assert.Equal("MY_KEY", p.Name);
        Assert.Equal("alpha", p.Folder);
        Assert.Equal("dev", p.Environment);
        Assert.Equal("abcdefgh", p.Value);
        Assert.False(p.Clip);
        Assert.False(p.Stdin);
    }

    [Fact]
    public void A_long_vault_flag_is_accepted()
    {
        var p = ArgParser.Parse(new[] { "list", "--infisical" });
        Assert.Null(p.Error);
        Assert.Equal("--infisical", p.VaultFlag);
        Assert.Equal("list", p.Command);
    }

    [Fact]
    public void Clip_and_stdin_flags_parse()
    {
        Assert.True(ArgParser.Parse(new[] { "add", "-i", "--clip" }).Clip);
        Assert.True(ArgParser.Parse(new[] { "add", "-i", "--stdin" }).Stdin);
    }

    [Fact]
    public void Remove_confirm_parses()
    {
        var p = ArgParser.Parse(new[] { "remove", "-i", "-n", "MY_KEY", "--confirm", "MY_KEY" });
        Assert.Null(p.Error);
        Assert.Equal("MY_KEY", p.Confirm);
    }

    [Fact]
    public void Version_and_help_flags_parse()
    {
        Assert.True(ArgParser.Parse(new[] { "--version" }).Version);
        Assert.True(ArgParser.Parse(new[] { "--help" }).Help);
    }

    public static IEnumerable<object[]> UsageErrors() => new[]
    {
        new object[] { new string[0] },
        new object[] { new[] { "bogus" } },
        new object[] { new[] { "add", "-i", "-w" } },                                  // two vault flags
        new object[] { new[] { "add", "-i", "-n" } },                                  // option missing its argument
        new object[] { new[] { "add", "-i", "-v" } },
        new object[] { new[] { "add", "-i", "--clip", "--stdin" } },                   // two value sources
        new object[] { new[] { "add", "-i", "-v", "abcdefgh", "--clip" } },
        new object[] { new[] { "add", "-i", "-v", "abcdefgh", "--stdin" } },
        new object[] { new[] { "add", "-WAT" } },                                      // neither an option nor a vault flag
        new object[] { new[] { "add", "-i", "-n", "A_B", "extra" } },                  // stray positional
        new object[] { new[] { "add", "-i", "--confirm", "A_B" } },                    // confirm only for remove
        new object[] { new[] { "rotate", "-i" } },                                     // rotate needs -n
        new object[] { new[] { "remove", "-i" } },                                     // remove needs -n
        new object[] { new[] { "remove", "-i", "-n", "A_B", "--confirm" } },
        new object[] { new[] { "remove", "-i", "-n", "A_B", "-v", "abcdefgh" } },      // no value options on remove
        new object[] { new[] { "list", "-i", "-v", "abcdefgh" } },                     // no value options on list
        new object[] { new[] { "list", "-i", "--clip" } },
        new object[] { new[] { "list", "-i", "-n", "A_B" } },                          // list takes no name
    };

    [Theory]
    [MemberData(nameof(UsageErrors))]
    public void Usage_errors_set_Error(string[] args)
    {
        var p = ArgParser.Parse(args);
        Assert.False(string.IsNullOrWhiteSpace(p.Error));
    }
}
