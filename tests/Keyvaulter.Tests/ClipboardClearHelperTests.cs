namespace Keyvaulter.Tests;

public class ClipboardClearHelperTests
{
    private const string Fake = "fake-value-for-tests-1";

    // ---- the argument builder ----

    [Fact]
    public void BuildArgs_is_the_subcommand_and_two_numbers()
    {
        Assert.Equal(new[] { "__clear-clipboard", "--seq", "42", "--after", "30" }, ClipboardClearHelper.BuildArgs(42, 30));
    }

    [Theory]
    [InlineData(0u, 1)]
    [InlineData(4294967295u, 3600)]
    public void BuildArgs_carries_only_the_subcommand_flags_and_digits(uint seq, int seconds)
    {
        var args = ClipboardClearHelper.BuildArgs(seq, seconds);

        Assert.Equal(5, args.Length);
        Assert.Equal(ClipboardClearHelper.Command, args[0]);
        Assert.Equal("--seq", args[1]);
        Assert.Equal("--after", args[3]);
        Assert.Matches("^[0-9]+$", args[2]);
        Assert.Matches("^[0-9]+$", args[4]);
        Assert.Equal(seq.ToString(), args[2]);
        Assert.Equal(seconds.ToString(), args[4]);
    }

    [Fact]
    public async Task The_args_the_scheduler_would_use_round_trip_through_the_helper()
    {
        var h = new Harness();
        var seq = h.SecretClip.Put(Fake);
        var code = await h.Run(ClipboardClearHelper.BuildArgs(seq, 7));

        Assert.Equal(0, code);
        Assert.Null(h.SecretClip.Current);
        Assert.Equal(new[] { TimeSpan.FromSeconds(7) }, h.Delays);
    }

    // ---- the helper, driven through the app ----

    [Fact]
    public async Task Helper_waits_then_clears_when_the_sequence_still_matches()
    {
        var h = new Harness();
        var seq = h.SecretClip.Put(Fake);
        var code = await h.Run("__clear-clipboard", "--seq", seq.ToString(), "--after", "30");

        Assert.Equal(0, code);
        Assert.Null(h.SecretClip.Current);
        Assert.Equal(new[] { TimeSpan.FromSeconds(30) }, h.Delays);
        Assert.Equal(new[] { "delay:30", $"clear:{seq}" }, h.SecretClip.Log); // waited first, cleared after
    }

    [Fact]
    public async Task Helper_leaves_the_clipboard_alone_when_something_else_was_copied_since()
    {
        var h = new Harness();
        var seq = h.SecretClip.Put(Fake);
        h.SecretClip.CopyElsewhere("something the user copied later");
        var code = await h.Run("__clear-clipboard", "--seq", seq.ToString(), "--after", "30");

        Assert.Equal(0, code);
        Assert.Equal("something the user copied later", h.SecretClip.Current);
        Assert.Equal(new[] { seq }, h.SecretClip.ClearAttempts); // it did ask, and was told no
    }

    [Fact]
    public async Task Helper_prints_nothing_and_reads_no_config()
    {
        var h = new Harness { ConfigLoader = () => throw new ConfigException("must not be read") };
        var seq = h.SecretClip.Put(Fake);
        var code = await h.Run("__clear-clipboard", "--seq", seq.ToString(), "--after", "30");

        Assert.Equal(0, code);
        Assert.Null(h.SecretClip.Current);
        Assert.Equal("", h.IO.Out);
        Assert.Equal("", h.IO.Err);
    }

    [Fact]
    public async Task Helper_prints_nothing_when_it_declines_to_clear()
    {
        var h = new Harness();
        var seq = h.SecretClip.Put(Fake);
        h.SecretClip.CopyElsewhere("other");
        await h.Run("__clear-clipboard", "--seq", seq.ToString(), "--after", "30");

        Assert.Equal("", h.IO.Out);
        Assert.Equal("", h.IO.Err);
    }

    public static IEnumerable<object[]> BadHelperArgs() => new[]
    {
        new object[] { new[] { "__clear-clipboard" } },
        new object[] { new[] { "__clear-clipboard", "--seq", "101" } },
        new object[] { new[] { "__clear-clipboard", "--after", "30" } },
        new object[] { new[] { "__clear-clipboard", "--seq", "abc", "--after", "30" } },
        new object[] { new[] { "__clear-clipboard", "--seq", "101", "--after", "abc" } },
        new object[] { new[] { "__clear-clipboard", "--seq", "-1", "--after", "30" } },
        new object[] { new[] { "__clear-clipboard", "--seq", "101", "--after", "0" } },
        new object[] { new[] { "__clear-clipboard", "--seq", "101", "--after", "30", "extra" } },
        new object[] { new[] { "__clear-clipboard", "--seq", "101", "--after", "30", "-v", Fake } },
    };

    [Theory]
    [MemberData(nameof(BadHelperArgs))]
    public async Task Helper_with_bad_arguments_exits_2_and_neither_waits_nor_clears(string[] args)
    {
        var h = new Harness();
        h.SecretClip.Put(Fake);
        var code = await h.Run(args);

        Assert.Equal(2, code);
        Assert.Empty(h.Delays);
        Assert.Empty(h.SecretClip.ClearAttempts);
        Assert.Equal(Fake, h.SecretClip.Current);
        Assert.Equal("", h.IO.Out);
        Assert.DoesNotContain(Fake, h.IO.All);
    }
}
