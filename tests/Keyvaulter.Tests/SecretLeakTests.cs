namespace Keyvaulter.Tests;

/// <summary>The value must never appear in stdout, stderr, prompts or exception text on any command path.</summary>
public class SecretLeakTests
{
    private static void AssertNoLeak(Harness h)
    {
        Assert.DoesNotContain(Dummy.Secret, h.IO.Out);
        Assert.DoesNotContain(Dummy.Secret, h.IO.Err);
        Assert.DoesNotContain(Dummy.Secret, h.IO.All);
    }

    [Fact]
    public async Task Add_with_value_flag_does_not_echo_the_value()
    {
        var h = new Harness();
        await h.Run("add", "-i", "-n", "MY_KEY", "-v", Dummy.Secret);
        AssertNoLeak(h);
    }

    [Fact]
    public async Task Add_from_stdin_does_not_echo_the_value()
    {
        var h = new Harness();
        h.IO.Stdin.Enqueue(Dummy.Secret);
        await h.Run("add", "-i", "-n", "MY_KEY", "--stdin");
        AssertNoLeak(h);
    }

    [Fact]
    public async Task Add_from_clipboard_does_not_echo_the_value()
    {
        var h = new Harness();
        h.IO.Clipboard = Dummy.Secret;
        await h.Run("add", "-i", "-n", "MY_KEY", "--clip");
        AssertNoLeak(h);
    }

    [Fact]
    public async Task Add_from_hidden_prompt_does_not_echo_the_value()
    {
        var h = new Harness();
        h.IO.Hidden.Enqueue(Dummy.Secret);
        h.IO.Hidden.Enqueue(Dummy.Secret);
        await h.Run("add", "-i", "-n", "MY_KEY");
        AssertNoLeak(h);
    }

    [Fact]
    public async Task Pending_add_does_not_echo_the_value()
    {
        var h = new Harness();
        await h.Run("add", "-i", "-v", Dummy.Secret);
        AssertNoLeak(h);
    }

    [Fact]
    public async Task Add_refused_because_the_name_exists_does_not_echo_the_value()
    {
        var h = new Harness();
        h.Target.Seed("prod", "alpha", "MY_KEY");
        await h.Run("add", "-i", "-n", "MY_KEY", "-v", Dummy.Secret);
        AssertNoLeak(h);
    }

    [Fact]
    public async Task Add_refused_for_invalid_name_does_not_echo_the_value()
    {
        var h = new Harness();
        await h.Run("add", "-i", "-n", "bad name", "-v", Dummy.Secret);
        AssertNoLeak(h);
    }

    [Fact]
    public async Task Add_refused_for_unknown_folder_does_not_echo_the_value()
    {
        var h = new Harness();
        await h.Run("add", "-i", "-n", "MY_KEY", "-f", "nope", "-v", Dummy.Secret);
        AssertNoLeak(h);
    }

    [Fact]
    public async Task Rotate_does_not_echo_the_value()
    {
        var h = new Harness();
        h.Target.Seed("prod", "alpha", "MY_KEY");
        await h.Run("rotate", "-i", "-n", "MY_KEY", "-v", Dummy.Secret);
        AssertNoLeak(h);
    }

    [Fact]
    public async Task Rotate_refused_does_not_echo_the_value()
    {
        var h = new Harness();
        await h.Run("rotate", "-i", "-n", "MY_KEY", "-v", Dummy.Secret);
        AssertNoLeak(h);
    }

    [Fact]
    public async Task Usage_error_with_a_value_present_does_not_echo_the_value()
    {
        var h = new Harness();
        await h.Run("add", "-i", "-v", Dummy.Secret, "--clip");
        AssertNoLeak(h);
    }

    [Fact]
    public async Task List_does_not_print_values()
    {
        var h = new Harness();
        h.Target.Seed("prod", "alpha", "MY_KEY", Dummy.Secret);
        await h.Run("list", "-i");
        AssertNoLeak(h);
    }

    [Fact]
    public async Task Remove_does_not_print_values()
    {
        var h = new Harness();
        h.Target.Seed("prod", "alpha", "MY_KEY", Dummy.Secret);
        await h.Run("remove", "-i", "-n", "MY_KEY", "--confirm", "MY_KEY");
        AssertNoLeak(h);
    }

    [Fact]
    public async Task A_backend_exception_that_carries_the_value_is_not_echoed()
    {
        var h = new Harness();
        h.Target.Fail = new InvalidOperationException($"boom while storing {Dummy.Secret}");
        var code = await h.Run("add", "-i", "-n", "MY_KEY", "-v", Dummy.Secret);

        Assert.Equal(4, code);
        AssertNoLeak(h);
    }

    [Fact]
    public async Task A_SecretBackendException_that_carries_the_value_is_not_echoed()
    {
        var h = new Harness();
        h.Target.Fail = new SecretBackendException($"server said {Dummy.Secret}");
        var code = await h.Run("rotate", "-i", "-n", "MY_KEY", "-v", Dummy.Secret);

        Assert.Equal(4, code);
        AssertNoLeak(h);
    }

    [Fact]
    public async Task Copy_does_not_echo_the_value()
    {
        var h = new Harness();
        h.Target.Seed("prod", "alpha", "MY_KEY", Dummy.Secret);
        var code = await h.Run("copy", "-i", "MY_KEY");

        Assert.Equal(0, code);
        Assert.Equal(new[] { Dummy.Secret }, h.SecretClip.Puts); // it really did read it, so the check is not vacuous
        AssertNoLeak(h);
    }

    [Fact]
    public async Task Copy_refused_does_not_echo_the_value()
    {
        var h = new Harness();
        h.Target.Seed("prod", "alpha", "OTHER_KEY", Dummy.Secret);
        var code = await h.Run("copy", "-i", "MY_KEY");

        Assert.Equal(3, code);
        AssertNoLeak(h);
    }

    [Fact]
    public async Task Copy_with_a_forbidden_value_flag_does_not_echo_the_value()
    {
        var h = new Harness();
        h.Target.Seed("prod", "alpha", "MY_KEY", Dummy.Secret);
        var code = await h.Run("copy", "-i", "MY_KEY", "-v", Dummy.Secret);

        Assert.Equal(2, code);
        AssertNoLeak(h);
    }

    [Fact]
    public async Task A_copy_backend_exception_that_carries_the_value_is_not_echoed()
    {
        var h = new Harness();
        h.Target.Seed("prod", "alpha", "MY_KEY", Dummy.Secret);
        h.Target.ReadFail = new SecretBackendException($"server said {Dummy.Secret}");
        var code = await h.Run("copy", "-i", "MY_KEY");

        Assert.Equal(4, code);
        AssertNoLeak(h);
    }

    [Fact]
    public async Task A_copy_unexpected_exception_that_carries_the_value_is_not_echoed()
    {
        var h = new Harness();
        h.Target.Seed("prod", "alpha", "MY_KEY", Dummy.Secret);
        h.Target.ReadFail = new InvalidOperationException($"boom {Dummy.Secret}");
        var code = await h.Run("copy", "-i", "MY_KEY");

        Assert.Equal(4, code);
        AssertNoLeak(h);
    }

    /// <summary>A value that is also a well-formed name, as some access keys are.</summary>
    private const string NameLike = "ABCD1234EFGH5678";

    public static TheoryData<string[]> MistypedValues()
    {
        var data = new TheoryData<string[]>();
        foreach (var value in new[] { Dummy.Secret, NameLike })
        {
            foreach (var command in new[] { "add", "rotate", "list", "remove", "copy" })
            {
                var start = command == "list" ? new[] { command } : new[] { command, "-n", "MY_KEY" };
                data.Add(start.Concat(new[] { "-f", value }).ToArray());
                data.Add(start.Concat(new[] { "-e", value }).ToArray());
                data.Add(start.Concat(new[] { "--" + value }).ToArray());
                data.Add(start.Concat(new[] { "--clear", value }).ToArray());
                data.Add(start.Concat(new[] { "--confirm", value }).ToArray());
                data.Add(new[] { command, value, "-n", "MY_KEY" });
            }
            foreach (var command in new[] { "rotate", "remove", "copy" }) data.Add(new[] { command, "-n", value });
            data.Add(new[] { "copy", value });
            data.Add(new[] { value });
        }
        return data;
    }

    [Theory]
    [MemberData(nameof(MistypedValues))]
    public async Task A_value_typed_in_the_wrong_place_is_not_echoed(string[] args)
    {
        var h = new Harness();
        h.Target.Seed("prod", "alpha", "MY_KEY", Dummy.Other);
        h.IO.Stdin.Enqueue(Dummy.Other);
        Assert.NotEqual(0, await h.Run(args));

        AssertNoLeak(h);
        Assert.DoesNotContain(NameLike, h.IO.All);
        Assert.NotEqual("", h.IO.Err); // it does say that something was wrong
    }

    [Fact]
    public async Task A_refused_folder_or_environment_lists_the_ones_that_work()
    {
        var h = new Harness();
        Assert.Equal(3, await h.Run("list", "-f", "nope"));
        Assert.Contains("alpha, beta", h.IO.Err);
        Assert.Equal(3, await h.Run("list", "-e", "nope"));
        Assert.Contains("prod, dev", h.IO.Err);
    }

    [Fact]
    public void Validation_messages_do_not_contain_the_value()
    {
        var reason = ValueRules.Validate(Dummy.Secret[..7]);
        Assert.NotNull(reason);
        Assert.DoesNotContain(Dummy.Secret[..7], reason);
    }
}
