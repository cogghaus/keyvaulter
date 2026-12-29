namespace Keyvaulter.Tests;

public class CopyTests
{
    private const string Fake = "fake-value-for-tests-1";

    private static Harness Seeded(string env = "prod", string folder = "beta")
    {
        var h = new Harness();
        h.Target.Seed(env, folder, "MY_KEY", Fake);
        return h;
    }

    // ---- ArgParser ----

    [Fact]
    public void Copy_parses_all_options()
    {
        var p = ArgParser.Parse(new[] { "copy", "-i", "MY_KEY", "-f", "alpha", "-e", "dev", "--clear", "45" });
        Assert.Null(p.Error);
        Assert.Equal("copy", p.Command);
        Assert.Equal("-i", p.VaultFlag);
        Assert.Equal("MY_KEY", p.Name);
        Assert.Equal("alpha", p.Folder);
        Assert.Equal("dev", p.Environment);
        Assert.Equal(45, p.ClearSeconds);
    }

    [Theory]
    [InlineData("-f", "alpha", "-e", "dev", "--clear", "45")]
    [InlineData("--clear", "45", "-e", "dev", "-f", "alpha")]
    [InlineData("-e", "dev", "--clear", "45", "-f", "alpha")]
    public void Copy_name_followed_by_options_in_any_order(string a, string b, string c, string d, string e, string f)
    {
        var p = ArgParser.Parse(new[] { "copy", "-i", "MY_KEY", a, b, c, d, e, f });
        Assert.Null(p.Error);
        Assert.Equal("MY_KEY", p.Name);
        Assert.Equal("alpha", p.Folder);
        Assert.Equal("dev", p.Environment);
        Assert.Equal(45, p.ClearSeconds);
    }

    [Fact]
    public void Copy_name_can_follow_a_long_vault_flag()
    {
        var p = ArgParser.Parse(new[] { "copy", "--infisical", "MY_KEY" });
        Assert.Null(p.Error);
        Assert.Equal("--infisical", p.VaultFlag);
        Assert.Equal("MY_KEY", p.Name);
    }

    [Fact]
    public void Other_commands_keep_i_as_a_plain_switch()
    {
        var p = ArgParser.Parse(new[] { "rotate", "-i", "-n", "MY_KEY", "-v", "abcdefgh" });
        Assert.Null(p.Error);
        Assert.Equal("MY_KEY", p.Name);
        Assert.Equal("-i", ArgParser.Parse(new[] { "list", "-i" }).VaultFlag);
    }

    [Theory]
    [InlineData("copy", "MY_KEY")]
    [InlineData("copy", "-n", "MY_KEY")]
    [InlineData("copy", "MY_KEY", "-i")]
    [InlineData("copy", "-i", "-n", "MY_KEY")]
    [InlineData("copy", "--clear", "45", "MY_KEY")]
    public void Copy_takes_the_name_anywhere_or_with_n(params string[] args)
    {
        var p = ArgParser.Parse(args);
        Assert.Null(p.Error);
        Assert.Equal("MY_KEY", p.Name);
    }

    [Fact]
    public void Copy_without_clear_leaves_ClearSeconds_null()
    {
        var p = ArgParser.Parse(new[] { "copy", "-i", "MY_KEY" });
        Assert.Null(p.Error);
        Assert.Null(p.ClearSeconds);
    }

    [Theory]
    [InlineData("1", 1)]
    [InlineData("3600", 3600)]
    public void Copy_clear_accepts_the_range_ends(string text, int expected)
    {
        var p = ArgParser.Parse(new[] { "copy", "-i", "MY_KEY", "--clear", text });
        Assert.Null(p.Error);
        Assert.Equal(expected, p.ClearSeconds);
    }

    public static IEnumerable<object[]> CopyUsageErrors() => new[]
    {
        new object[] { new[] { "copy", "-i" } },                                          // no name
        new object[] { new[] { "copy", "-i", "-f", "alpha" } },                           // no name
        new object[] { new[] { "copy", "-i", "--clear", "30" } },
        new object[] { new[] { "copy", "-i", "-e", "dev" } },
        new object[] { new[] { "copy", "-i", "A_KEY", "-i", "B_KEY" } },                  // a second -i must not silently win
        new object[] { new[] { "copy", "-i", "A_KEY", "--infisical", "B_KEY" } },
        new object[] { new[] { "copy", "--infisical", "A_KEY", "-i", "B_KEY" } },
        new object[] { new[] { "copy", "-i", "MY_KEY", "-n", "MY_KEY" } },                // the name twice
        new object[] { new[] { "copy", "-i", "MY_KEY", "extra" } },                       // stray positional
        new object[] { new[] { "copy", "-i", "MY_KEY", "--clear" } },               // missing value
        new object[] { new[] { "copy", "-i", "MY_KEY", "--clear", "0" } },
        new object[] { new[] { "copy", "-i", "MY_KEY", "--clear", "3601" } },
        new object[] { new[] { "copy", "-i", "MY_KEY", "--clear", "-5" } },
        new object[] { new[] { "copy", "-i", "MY_KEY", "--clear", "abc" } },
        new object[] { new[] { "copy", "-i", "MY_KEY", "--clear", "1.5" } },
        new object[] { new[] { "copy", "-i", "MY_KEY", "--clear", "" } },
        new object[] { new[] { "copy", "-i", "MY_KEY", "-v", "abcdefgh" } },        // no value options on copy
        new object[] { new[] { "copy", "-i", "MY_KEY", "--clip" } },
        new object[] { new[] { "copy", "-i", "MY_KEY", "--stdin" } },
        new object[] { new[] { "copy", "-i", "MY_KEY", "--confirm", "MY_KEY" } },
        new object[] { new[] { "add", "-i", "-n", "MY_KEY", "--clear", "30" } },          // --clear is only for copy
        new object[] { new[] { "list", "-i", "--clear", "30" } },
    };

    [Theory]
    [MemberData(nameof(CopyUsageErrors))]
    public void Copy_usage_errors_set_Error(string[] args)
    {
        var p = ArgParser.Parse(args);
        Assert.False(string.IsNullOrWhiteSpace(p.Error));
    }

    [Fact]
    public async Task Copy_bad_clear_value_exits_2_through_the_app()
    {
        var h = Seeded();
        var code = await h.Run("copy", "-i", "MY_KEY", "--clear", "3601");

        Assert.Equal(2, code);
        Assert.Empty(h.SecretClip.Puts);
        Assert.Empty(h.Scheduler.Calls);
    }

    // ---- App: the happy path ----

    [Fact]
    public async Task Copy_prints_exactly_one_line_with_the_default_30s()
    {
        var h = Seeded();
        var code = await h.Run("copy", "-i", "MY_KEY");

        Assert.Equal(0, code);
        Assert.Equal(new[] { "Copied MY_KEY, clears in 30s" }, h.IO.OutLines());
        Assert.Equal("", h.IO.Err);
    }

    [Fact]
    public async Task Copy_prints_the_real_clear_seconds()
    {
        var h = Seeded();
        var code = await h.Run("copy", "-i", "MY_KEY", "--clear", "45");

        Assert.Equal(0, code);
        Assert.Equal(new[] { "Copied MY_KEY, clears in 45s" }, h.IO.OutLines());
    }

    [Fact]
    public async Task Copy_puts_the_value_on_the_secure_clipboard_and_schedules_with_the_returned_sequence()
    {
        var h = Seeded();
        await h.Run("copy", "-i", "MY_KEY");

        Assert.Equal(new[] { Fake }, h.SecretClip.Puts);
        var call = Assert.Single(h.Scheduler.Calls);
        Assert.Equal((uint)101, call.Sequence); // the fake's first sequence number
        Assert.Equal(30, call.Seconds);
    }

    [Fact]
    public async Task Copy_schedules_the_overridden_seconds()
    {
        var h = Seeded();
        await h.Run("copy", "-i", "MY_KEY", "--clear", "45");

        var call = Assert.Single(h.Scheduler.Calls);
        Assert.Equal(45, call.Seconds);
    }

    [Fact]
    public async Task Copy_does_not_touch_the_plain_console_clipboard()
    {
        var h = Seeded();
        h.IO.Clipboard = "user-clipboard-text";
        await h.Run("copy", "-i", "MY_KEY");

        Assert.False(h.IO.ClipboardCleared);
        Assert.Equal("user-clipboard-text", h.IO.Clipboard);
    }

    [Fact]
    public async Task Copy_finds_the_folder_itself_and_reads_that_secret()
    {
        var h = Seeded("prod", "beta");
        await h.Run("copy", "-i", "MY_KEY");

        var r = Assert.Single(h.Target.Reads);
        Assert.Equal(("MY_KEY", "beta", "prod"), r);
    }

    [Fact]
    public async Task Copy_honours_the_folder_and_environment_flags()
    {
        var h = new Harness();
        h.Target.Seed("prod", "beta", "MY_KEY", "fake-wrong-value-prod-beta");
        h.Target.Seed("dev", "alpha", "MY_KEY", Fake);
        var code = await h.Run("copy", "-i", "MY_KEY", "-f", "alpha", "-e", "dev");

        Assert.Equal(0, code);
        Assert.Equal(new[] { Fake }, h.SecretClip.Puts);
    }

    // ---- App: refusals and failures put nothing on the clipboard ----

    private static void AssertNothingCopied(Harness h)
    {
        Assert.Empty(h.SecretClip.Puts);
        Assert.Empty(h.Scheduler.Calls);
        Assert.Null(h.SecretClip.Current);
    }

    [Fact]
    public async Task Copy_refuses_an_absent_secret_with_exit_3()
    {
        var h = new Harness();
        var code = await h.Run("copy", "-i", "MY_KEY");

        Assert.Equal(3, code);
        Assert.Contains("no secret with that name", h.IO.Err);
        Assert.Equal("", h.IO.Out);
        AssertNothingCopied(h);
    }

    [Fact]
    public async Task Copy_refuses_when_the_secret_only_exists_in_another_environment()
    {
        var h = Seeded("dev", "alpha");
        var code = await h.Run("copy", "-i", "MY_KEY", "-e", "prod");

        Assert.Equal(3, code);
        AssertNothingCopied(h);
    }

    [Fact]
    public async Task Copy_refuses_an_ambiguous_name_found_in_two_folders()
    {
        var h = Seeded("prod", "alpha");
        h.Target.Seed("prod", "beta", "MY_KEY", "fake-value-for-tests-2");
        var code = await h.Run("copy", "-i", "MY_KEY");

        Assert.Equal(3, code);
        AssertNothingCopied(h);
    }

    [Fact]
    public async Task Copy_refuses_an_invalid_name_and_an_unknown_folder_or_environment()
    {
        var h = Seeded();
        Assert.Equal(3, await h.Run("copy", "-i", "bad name"));
        Assert.Equal(3, await h.Run("copy", "-i", "MY_KEY", "-f", "nope"));
        Assert.Equal(3, await h.Run("copy", "-i", "MY_KEY", "-e", "nope"));
        AssertNothingCopied(h);
    }

    [Fact]
    public async Task Copy_backend_failure_on_the_read_gives_exit_4_and_copies_nothing()
    {
        var h = Seeded();
        h.Target.ReadFail = new SecretBackendException("Secret GET failed for MY_KEY: HTTP 500");
        var code = await h.Run("copy", "-i", "MY_KEY");

        Assert.Equal(4, code);
        Assert.Contains("HTTP 500", h.IO.Err);
        Assert.Equal("", h.IO.Out);
        AssertNothingCopied(h);
    }

    [Fact]
    public async Task Copy_backend_failure_on_the_lookup_gives_exit_4_and_copies_nothing()
    {
        var h = Seeded();
        h.Target.Fail = new SecretBackendException("HTTP 503");
        var code = await h.Run("copy", "-i", "MY_KEY");

        Assert.Equal(4, code);
        AssertNothingCopied(h);
    }

    [Fact]
    public async Task Copy_clipboard_failure_gives_exit_4_schedules_nothing_and_does_not_leak()
    {
        var h = Seeded();
        h.SecretClip.PutFail = new InvalidOperationException($"clipboard busy while holding {Fake}");
        var code = await h.Run("copy", "-i", "MY_KEY");

        Assert.Equal(4, code);
        Assert.Empty(h.Scheduler.Calls);
        Assert.Equal("", h.IO.Out);
        Assert.DoesNotContain(Fake, h.IO.All);
    }

    [Fact]
    public async Task Copy_when_the_helper_cannot_be_started_clears_the_clipboard_at_once_and_exits_4()
    {
        var h = Seeded();
        h.Scheduler.Fail = new InvalidOperationException($"CreateProcess failed near {Fake}");
        var code = await h.Run("copy", "-i", "MY_KEY");

        Assert.Equal(4, code);
        Assert.Contains("could not start the clipboard clear helper; clipboard cleared", h.IO.Err);
        Assert.Equal(new[] { (uint)101 }, h.SecretClip.ClearAttempts); // asked to clear its own sequence number
        Assert.Null(h.SecretClip.Current);
        Assert.Equal("", h.IO.Out); // no "Copied" line when it will not be cleared later
        Assert.DoesNotContain(Fake, h.IO.All);
    }

    [Fact]
    public async Task Copy_when_the_helper_cannot_be_started_and_the_clear_fails_says_to_clear_it_by_hand()
    {
        var h = Seeded();
        h.Scheduler.Fail = new InvalidOperationException("no");
        h.SecretClip.ClearFail = new InvalidOperationException($"clipboard busy {Fake}");
        var code = await h.Run("copy", "-i", "MY_KEY");

        Assert.Equal(4, code);
        Assert.Contains("could not start the clipboard clear helper", h.IO.Err);
        Assert.Contains("could NOT be cleared", h.IO.Err);
        Assert.Equal("", h.IO.Out);
        Assert.DoesNotContain(Fake, h.IO.All);
    }

    [Fact]
    public async Task Copy_set_failure_that_left_nothing_behind_says_the_clipboard_was_cleared()
    {
        var h = Seeded();
        h.SecretClip.PutFail = new ClipboardSetException(cleared: true);
        var code = await h.Run("copy", "-i", "MY_KEY");

        Assert.Equal(4, code);
        Assert.Contains("could not set the clipboard; clipboard cleared", h.IO.Err);
        Assert.DoesNotContain("nothing was copied", h.IO.Err);
        Assert.Empty(h.Scheduler.Calls);
        Assert.Equal("", h.IO.Out);
    }

    [Fact]
    public async Task Copy_set_failure_where_the_clean_up_failed_too_says_to_clear_it_by_hand()
    {
        var h = Seeded();
        h.SecretClip.PutFail = new ClipboardSetException(cleared: false);
        var code = await h.Run("copy", "-i", "MY_KEY");

        Assert.Equal(4, code);
        Assert.Contains("clipboard could NOT be cleared; clear it yourself", h.IO.Err);
        Assert.Empty(h.Scheduler.Calls);
    }

    [Fact]
    public async Task Copy_unknown_set_failure_does_not_claim_that_nothing_was_copied()
    {
        var h = Seeded();
        h.SecretClip.PutFail = new InvalidOperationException("odd");
        var code = await h.Run("copy", "-i", "MY_KEY");

        Assert.Equal(4, code);
        Assert.DoesNotContain("nothing was copied", h.IO.Err);
        Assert.Contains("clear it yourself", h.IO.Err);
    }

    [Fact]
    public async Task Copy_helper_failure_with_a_named_cause_prints_the_cause_and_clears_at_once()
    {
        var h = Seeded();
        h.Scheduler.Fail = new ClearHelperException("this terminal would end the clear helper");
        var code = await h.Run("copy", "-i", "MY_KEY");

        Assert.Equal(4, code);
        Assert.Contains("this terminal would end the clear helper", h.IO.Err);
        Assert.Contains("clipboard cleared", h.IO.Err);
        Assert.Equal(new[] { (uint)101 }, h.SecretClip.ClearAttempts);
        Assert.Null(h.SecretClip.Current);
        Assert.Equal("", h.IO.Out);
    }

    [Fact]
    public async Task Copy_backend_exception_that_carries_the_value_is_not_echoed()
    {
        var h = Seeded();
        h.Target.ReadFail = new SecretBackendException($"server said {Fake}");
        var code = await h.Run("copy", "-i", "MY_KEY");

        Assert.Equal(4, code);
        Assert.DoesNotContain(Fake, h.IO.All);
        AssertNothingCopied(h);
    }

    // ---- App: help ----

    [Fact]
    public async Task Help_lists_copy_but_not_the_internal_helper()
    {
        var h = new Harness();
        await h.Run("--help");

        Assert.Contains("keyvaulter copy   [VAULT] NAME [-f FOLDER] [-e ENV] [--clear SECONDS]", h.IO.Out);
        Assert.DoesNotContain("__clear-clipboard", h.IO.Out);
    }
}
