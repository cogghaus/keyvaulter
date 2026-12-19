namespace Keyvaulter.Tests;

public class AddTests
{
    [Fact]
    public async Task Add_with_value_flag_creates_in_default_folder_and_environment()
    {
        var h = new Harness();
        var code = await h.Run("add", "-i", "-n", "MY_KEY", "-v", Dummy.Secret);

        Assert.Equal(0, code);
        var c = Assert.Single(h.Target.Creates);
        Assert.Equal(("MY_KEY", "alpha", "prod", Dummy.Secret), c);
    }

    [Fact]
    public async Task Add_reports_action_name_folder_environment_length_and_fingerprint()
    {
        var h = new Harness();
        await h.Run("add", "-i", "-n", "MY_KEY", "-v", Dummy.Secret);

        var o = h.IO.Out;
        Assert.Contains("created", o);
        Assert.Contains("MY_KEY", o);
        Assert.Contains("folder=alpha", o);
        Assert.Contains("environment=prod", o);
        Assert.Contains($"length={Dummy.Secret.Length}", o);
        Assert.Contains($"fingerprint={Dummy.Fp(Dummy.Secret)}", o);
    }

    [Fact]
    public async Task Add_honours_explicit_folder_and_environment()
    {
        var h = new Harness();
        var code = await h.Run("add", "-i", "-n", "MY_KEY", "-f", "beta", "-e", "dev", "-v", Dummy.Secret);

        Assert.Equal(0, code);
        Assert.Equal(("MY_KEY", "beta", "dev", Dummy.Secret), Assert.Single(h.Target.Creates));
    }

    [Fact]
    public async Task Add_from_stdin_trims_trailing_CRLF_only()
    {
        var h = new Harness();
        h.IO.Stdin.Enqueue(Dummy.Secret + "\r\n");
        var code = await h.Run("add", "-i", "-n", "MY_KEY", "--stdin");

        Assert.Equal(0, code);
        Assert.Equal(Dummy.Secret, Assert.Single(h.Target.Creates).Value);
    }

    [Fact]
    public async Task Add_from_stdin_with_no_input_is_refused()
    {
        var h = new Harness();
        var code = await h.Run("add", "-i", "-n", "MY_KEY", "--stdin");

        Assert.Equal(3, code);
        Assert.Empty(h.Target.Creates);
    }

    [Fact]
    public async Task Add_from_clipboard_stores_value_and_clears_clipboard()
    {
        var h = new Harness();
        h.IO.Clipboard = Dummy.Secret + "\r\n";
        var code = await h.Run("add", "-i", "-n", "MY_KEY", "--clip");

        Assert.Equal(0, code);
        Assert.Equal(Dummy.Secret, Assert.Single(h.Target.Creates).Value);
        Assert.True(h.IO.ClipboardCleared);
    }

    [Fact]
    public async Task Add_from_clipboard_clears_it_even_when_the_add_is_refused()
    {
        var h = new Harness();
        h.Target.Seed("prod", "alpha", "MY_KEY");
        h.IO.Clipboard = Dummy.Secret;
        var code = await h.Run("add", "-i", "-n", "MY_KEY", "--clip");

        Assert.Equal(3, code);
        Assert.True(h.IO.ClipboardCleared);
    }

    [Fact]
    public async Task Add_with_empty_clipboard_is_refused()
    {
        var h = new Harness();
        h.IO.Clipboard = null;
        var code = await h.Run("add", "-i", "-n", "MY_KEY", "--clip");

        Assert.Equal(3, code);
        Assert.Empty(h.Target.Creates);
    }

    [Fact]
    public async Task Add_with_no_value_option_prompts_hidden_twice()
    {
        var h = new Harness();
        h.IO.Hidden.Enqueue(Dummy.Secret);
        h.IO.Hidden.Enqueue(Dummy.Secret);
        var code = await h.Run("add", "-i", "-n", "MY_KEY");

        Assert.Equal(0, code);
        Assert.Equal(2, h.IO.HiddenPrompts.Count);
        Assert.Equal(Dummy.Secret, Assert.Single(h.Target.Creates).Value);
    }

    [Fact]
    public async Task Add_hidden_prompt_mismatch_is_refused_and_writes_nothing()
    {
        var h = new Harness();
        h.IO.Hidden.Enqueue(Dummy.Secret);
        h.IO.Hidden.Enqueue(Dummy.Other);
        var code = await h.Run("add", "-i", "-n", "MY_KEY");

        Assert.Equal(3, code);
        Assert.Empty(h.Target.Creates);
        Assert.DoesNotContain(Dummy.Secret, h.IO.All);
        Assert.DoesNotContain(Dummy.Other, h.IO.All);
    }

    [Fact]
    public async Task Add_hidden_prompt_with_no_input_is_refused()
    {
        var h = new Harness();
        var code = await h.Run("add", "-i", "-n", "MY_KEY");

        Assert.Equal(3, code);
        Assert.Empty(h.Target.Creates);
    }

    [Fact]
    public async Task Add_value_flag_warns_on_stderr_about_shell_history_without_echoing_the_value()
    {
        var h = new Harness();
        await h.Run("add", "-i", "-n", "MY_KEY", "-v", Dummy.Secret);

        Assert.Contains("shell history", h.IO.Err);
        Assert.DoesNotContain(Dummy.Secret, h.IO.Err);
    }

    [Fact]
    public async Task Add_without_value_flag_does_not_print_the_history_warning()
    {
        var h = new Harness();
        h.IO.Stdin.Enqueue(Dummy.Secret);
        await h.Run("add", "-i", "-n", "MY_KEY", "--stdin");

        Assert.DoesNotContain("shell history", h.IO.Err);
    }

    [Fact]
    public async Task Add_short_value_is_refused()
    {
        var h = new Harness();
        var code = await h.Run("add", "-i", "-n", "MY_KEY", "-v", "1234567");

        Assert.Equal(3, code);
        Assert.Empty(h.Target.Creates);
        Assert.DoesNotContain("1234567", h.IO.Out);
    }

    [Fact]
    public async Task Add_value_of_exactly_eight_chars_is_accepted()
    {
        var h = new Harness();
        var code = await h.Run("add", "-i", "-n", "MY_KEY", "-v", "12345678");

        Assert.Equal(0, code);
        Assert.Single(h.Target.Creates);
    }

    [Theory]
    [InlineData("my_key")]
    [InlineData("1ABC")]
    [InlineData("A-B")]
    [InlineData("A B")]
    public async Task Add_invalid_name_is_refused_before_any_prompt(string name)
    {
        var h = new Harness();
        h.IO.Hidden.Enqueue(Dummy.Secret);
        h.IO.Hidden.Enqueue(Dummy.Secret);
        var code = await h.Run("add", "-i", "-n", name);

        Assert.Equal(3, code);
        Assert.Empty(h.IO.HiddenPrompts);
        Assert.Empty(h.Target.Creates);
    }

    [Fact]
    public async Task Add_refuses_a_name_that_exists_in_the_same_folder()
    {
        var h = new Harness();
        h.Target.Seed("prod", "alpha", "MY_KEY");
        var code = await h.Run("add", "-i", "-n", "MY_KEY", "-v", Dummy.Secret);

        Assert.Equal(3, code);
        Assert.Equal(0, h.Target.WriteCount);
    }

    [Fact]
    public async Task Add_refuses_a_name_that_exists_in_another_folder_of_the_environment()
    {
        var h = new Harness();
        h.Target.Seed("prod", "beta", "MY_KEY");
        var code = await h.Run("add", "-i", "-n", "MY_KEY", "-f", "alpha", "-v", Dummy.Secret);

        Assert.Equal(3, code);
        Assert.Equal(0, h.Target.WriteCount);
        Assert.Contains("beta", h.IO.Err);
    }

    [Fact]
    public async Task Add_allows_a_name_that_only_exists_in_a_different_environment()
    {
        var h = new Harness();
        h.Target.Seed("dev", "alpha", "MY_KEY");
        var code = await h.Run("add", "-i", "-n", "MY_KEY", "-e", "prod", "-v", Dummy.Secret);

        Assert.Equal(0, code);
        Assert.Single(h.Target.Creates);
    }

    [Fact]
    public async Task Add_unknown_folder_is_refused()
    {
        var h = new Harness();
        var code = await h.Run("add", "-i", "-n", "MY_KEY", "-f", "not-allowed", "-v", Dummy.Secret);

        Assert.Equal(3, code);
        Assert.Empty(h.Target.Creates);
    }

    [Fact]
    public async Task Add_unknown_environment_is_refused()
    {
        var h = new Harness();
        var code = await h.Run("add", "-i", "-n", "MY_KEY", "-e", "not-an-env", "-v", Dummy.Secret);

        Assert.Equal(3, code);
        Assert.Empty(h.Target.Creates);
    }

    [Fact]
    public async Task Add_without_name_stores_under_a_PENDING_timestamp_in_the_default_folder_and_prints_it()
    {
        var h = new Harness { Now = new DateTime(2026, 12, 19, 14, 30, 5, DateTimeKind.Local) };
        var code = await h.Run("add", "-i", "-v", Dummy.Secret);

        Assert.Equal(0, code);
        var c = Assert.Single(h.Target.Creates);
        Assert.Equal("PENDING_20261219_143005", c.Name);
        Assert.Equal("alpha", c.Folder);
        Assert.Equal("prod", c.Env);
        Assert.Contains("PENDING_20261219_143005", h.IO.Out);
    }

    [Fact]
    public async Task Pending_name_uses_the_supplied_local_clock_with_zero_padding()
    {
        var h = new Harness { Now = new DateTime(2027, 1, 2, 3, 4, 5, DateTimeKind.Local) };
        await h.Run("add", "-i", "-v", Dummy.Secret);

        Assert.Equal("PENDING_20270102_030405", Assert.Single(h.Target.Creates).Name);
        Assert.Matches(@"^PENDING_\d{8}_\d{6}$", h.Target.Creates[0].Name);
    }

    [Fact]
    public async Task Pending_name_is_itself_a_valid_secret_name()
    {
        var h = new Harness();
        await h.Run("add", "-i", "-v", Dummy.Secret);

        Assert.True(NameRules.IsValid(Assert.Single(h.Target.Creates).Name));
    }

    [Fact]
    public async Task Backend_error_gives_exit_4_and_reports_the_failure()
    {
        var h = new Harness();
        h.Target.Fail = new SecretBackendException("Secret POST failed: HTTP 403");
        var code = await h.Run("add", "-i", "-n", "MY_KEY", "-v", Dummy.Secret);

        Assert.Equal(4, code);
        Assert.Contains("403", h.IO.Err);
    }
}
