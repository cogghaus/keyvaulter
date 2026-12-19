namespace Keyvaulter.Tests;

public class RotateTests
{
    [Fact]
    public async Task Rotate_finds_the_folder_automatically_and_updates()
    {
        var h = new Harness();
        h.Target.Seed("prod", "beta", "MY_KEY");
        var code = await h.Run("rotate", "-i", "-n", "MY_KEY", "-v", Dummy.Secret);

        Assert.Equal(0, code);
        var u = Assert.Single(h.Target.Updates);
        Assert.Equal(("MY_KEY", "beta", "prod", Dummy.Secret), u);
        Assert.Empty(h.Target.Creates);
    }

    [Fact]
    public async Task Rotate_reports_updated_with_folder_environment_length_and_fingerprint()
    {
        var h = new Harness();
        h.Target.Seed("prod", "beta", "MY_KEY");
        await h.Run("rotate", "-i", "-n", "MY_KEY", "-v", Dummy.Secret);

        var o = h.IO.Out;
        Assert.Contains("updated", o);
        Assert.Contains("MY_KEY", o);
        Assert.Contains("folder=beta", o);
        Assert.Contains("environment=prod", o);
        Assert.Contains($"length={Dummy.Secret.Length}", o);
        Assert.Contains($"fingerprint={Dummy.Fp(Dummy.Secret)}", o);
    }

    [Fact]
    public async Task Rotate_refuses_an_absent_secret()
    {
        var h = new Harness();
        var code = await h.Run("rotate", "-i", "-n", "MY_KEY", "-v", Dummy.Secret);

        Assert.Equal(3, code);
        Assert.Equal(0, h.Target.WriteCount);
    }

    [Fact]
    public async Task Rotate_refuses_when_the_secret_only_exists_in_another_environment()
    {
        var h = new Harness();
        h.Target.Seed("dev", "alpha", "MY_KEY");
        var code = await h.Run("rotate", "-i", "-n", "MY_KEY", "-e", "prod", "-v", Dummy.Secret);

        Assert.Equal(3, code);
        Assert.Equal(0, h.Target.WriteCount);
    }

    [Fact]
    public async Task Rotate_with_matching_folder_updates()
    {
        var h = new Harness();
        h.Target.Seed("prod", "beta", "MY_KEY");
        var code = await h.Run("rotate", "-i", "-n", "MY_KEY", "-f", "beta", "-v", Dummy.Secret);

        Assert.Equal(0, code);
        Assert.Single(h.Target.Updates);
    }

    [Fact]
    public async Task Rotate_refuses_when_folder_given_but_the_secret_lives_elsewhere()
    {
        var h = new Harness();
        h.Target.Seed("prod", "beta", "MY_KEY");
        var code = await h.Run("rotate", "-i", "-n", "MY_KEY", "-f", "alpha", "-v", Dummy.Secret);

        Assert.Equal(3, code);
        Assert.Equal(0, h.Target.WriteCount);
        Assert.Contains("beta", h.IO.Err);
    }

    [Fact]
    public async Task Rotate_refuses_an_ambiguous_name_found_in_two_folders_when_no_folder_given()
    {
        var h = new Harness();
        h.Target.Seed("prod", "alpha", "MY_KEY");
        h.Target.Seed("prod", "beta", "MY_KEY");
        var code = await h.Run("rotate", "-i", "-n", "MY_KEY", "-v", Dummy.Secret);

        Assert.Equal(3, code);
        Assert.Equal(0, h.Target.WriteCount);
    }

    [Fact]
    public async Task Rotate_invalid_name_is_refused_before_any_prompt()
    {
        var h = new Harness();
        var code = await h.Run("rotate", "-i", "-n", "bad name");

        Assert.Equal(3, code);
        Assert.Empty(h.IO.HiddenPrompts);
    }

    [Fact]
    public async Task Rotate_short_value_is_refused()
    {
        var h = new Harness();
        h.Target.Seed("prod", "alpha", "MY_KEY");
        var code = await h.Run("rotate", "-i", "-n", "MY_KEY", "-v", "short");

        Assert.Equal(3, code);
        Assert.Empty(h.Target.Updates);
    }

    [Fact]
    public async Task Rotate_prompts_hidden_twice_and_refuses_mismatch()
    {
        var h = new Harness();
        h.Target.Seed("prod", "alpha", "MY_KEY");
        h.IO.Hidden.Enqueue(Dummy.Secret);
        h.IO.Hidden.Enqueue(Dummy.Other);
        var code = await h.Run("rotate", "-i", "-n", "MY_KEY");

        Assert.Equal(3, code);
        Assert.Equal(2, h.IO.HiddenPrompts.Count);
        Assert.Empty(h.Target.Updates);
    }

    [Fact]
    public async Task Rotate_value_flag_warns_about_shell_history()
    {
        var h = new Harness();
        h.Target.Seed("prod", "alpha", "MY_KEY");
        await h.Run("rotate", "-i", "-n", "MY_KEY", "-v", Dummy.Secret);

        Assert.Contains("shell history", h.IO.Err);
    }

    [Fact]
    public async Task Rotate_backend_error_gives_exit_4()
    {
        var h = new Harness();
        h.Target.Fail = new SecretBackendException("HTTP 500");
        var code = await h.Run("rotate", "-i", "-n", "MY_KEY", "-v", Dummy.Secret);

        Assert.Equal(4, code);
    }
}
