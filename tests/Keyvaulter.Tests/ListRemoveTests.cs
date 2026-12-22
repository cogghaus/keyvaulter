namespace Keyvaulter.Tests;

public class ListTests
{
    [Fact]
    public async Task List_prints_names_only_grouped_by_folder()
    {
        var h = new Harness();
        h.Target.Seed("prod", "alpha", "B_KEY", Dummy.Secret);
        h.Target.Seed("prod", "alpha", "A_KEY", Dummy.Secret);
        h.Target.Seed("prod", "beta", "C_KEY", Dummy.Other);
        var code = await h.Run("list", "-i");

        Assert.Equal(0, code);
        Assert.Equal(new[] { "/alpha", "  A_KEY", "  B_KEY", "/beta", "  C_KEY" }, h.IO.OutLines());
        Assert.DoesNotContain(Dummy.Secret, h.IO.All);
        Assert.DoesNotContain(Dummy.Other, h.IO.All);
    }

    [Fact]
    public async Task List_with_folder_shows_only_that_folder()
    {
        var h = new Harness();
        h.Target.Seed("prod", "alpha", "A_KEY");
        h.Target.Seed("prod", "beta", "C_KEY");
        var code = await h.Run("list", "-i", "-f", "beta");

        Assert.Equal(0, code);
        Assert.Equal(new[] { "/beta", "  C_KEY" }, h.IO.OutLines());
    }

    [Fact]
    public async Task List_with_environment_shows_that_environment()
    {
        var h = new Harness();
        h.Target.Seed("prod", "alpha", "PROD_KEY");
        h.Target.Seed("dev", "alpha", "DEV_KEY");
        var code = await h.Run("list", "-i", "-e", "dev");

        Assert.Equal(0, code);
        Assert.Equal(new[] { "/alpha", "  DEV_KEY" }, h.IO.OutLines());
    }

    [Fact]
    public async Task List_unknown_folder_is_refused()
    {
        var h = new Harness();
        var code = await h.Run("list", "-i", "-f", "not-allowed");

        Assert.Equal(3, code);
    }

    [Fact]
    public async Task List_backend_error_gives_exit_4()
    {
        var h = new Harness();
        h.Target.Fail = new SecretBackendException("HTTP 500");
        var code = await h.Run("list", "-i");

        Assert.Equal(4, code);
    }
}

public class RemoveTests
{
    [Fact]
    public async Task Remove_with_matching_confirm_flag_deletes()
    {
        var h = new Harness();
        h.Target.Seed("prod", "alpha", "MY_KEY");
        var code = await h.Run("remove", "-i", "-n", "MY_KEY", "--confirm", "MY_KEY");

        Assert.Equal(0, code);
        Assert.Equal(("MY_KEY", "alpha", "prod"), Assert.Single(h.Target.Deletes));
        Assert.Contains("deleted", h.IO.Out);
        Assert.Contains("MY_KEY", h.IO.Out);
    }

    [Fact]
    public async Task Remove_finds_the_folder_automatically()
    {
        var h = new Harness();
        h.Target.Seed("prod", "beta", "MY_KEY");
        var code = await h.Run("remove", "-i", "-n", "MY_KEY", "--confirm", "MY_KEY");

        Assert.Equal(0, code);
        Assert.Equal(("MY_KEY", "beta", "prod"), Assert.Single(h.Target.Deletes));
    }

    [Theory]
    [InlineData("WRONG_NAME")]
    [InlineData("my_key")]
    [InlineData("MY_KEY ")]
    [InlineData("MY_KE")]
    public async Task Remove_with_a_confirm_flag_that_is_not_an_exact_match_is_refused(string confirm)
    {
        var h = new Harness();
        h.Target.Seed("prod", "alpha", "MY_KEY");
        var code = await h.Run("remove", "-i", "-n", "MY_KEY", "--confirm", confirm);

        Assert.Equal(3, code);
        Assert.Empty(h.Target.Deletes);
    }

    [Fact]
    public async Task Remove_without_confirm_flag_asks_at_the_prompt_and_accepts_the_exact_name()
    {
        var h = new Harness();
        h.Target.Seed("prod", "alpha", "MY_KEY");
        h.IO.Lines.Enqueue("MY_KEY");
        var code = await h.Run("remove", "-i", "-n", "MY_KEY");

        Assert.Equal(0, code);
        Assert.Single(h.IO.LinePrompts);
        Assert.Single(h.Target.Deletes);
    }

    [Theory]
    [InlineData("my_key")]
    [InlineData("WRONG")]
    [InlineData("")]
    public async Task Remove_prompt_with_a_wrong_answer_is_refused(string answer)
    {
        var h = new Harness();
        h.Target.Seed("prod", "alpha", "MY_KEY");
        h.IO.Lines.Enqueue(answer);
        var code = await h.Run("remove", "-i", "-n", "MY_KEY");

        Assert.Equal(3, code);
        Assert.Empty(h.Target.Deletes);
    }

    [Fact]
    public async Task Remove_prompt_with_no_input_available_is_refused()
    {
        var h = new Harness();
        h.Target.Seed("prod", "alpha", "MY_KEY");
        var code = await h.Run("remove", "-i", "-n", "MY_KEY");

        Assert.Equal(3, code);
        Assert.Empty(h.Target.Deletes);
    }

    [Fact]
    public async Task Remove_refuses_an_absent_secret()
    {
        var h = new Harness();
        var code = await h.Run("remove", "-i", "-n", "MY_KEY", "--confirm", "MY_KEY");

        Assert.Equal(3, code);
        Assert.Empty(h.Target.Deletes);
    }

    [Fact]
    public async Task Remove_refuses_when_folder_given_but_the_secret_lives_elsewhere()
    {
        var h = new Harness();
        h.Target.Seed("prod", "beta", "MY_KEY");
        var code = await h.Run("remove", "-i", "-n", "MY_KEY", "-f", "alpha", "--confirm", "MY_KEY");

        Assert.Equal(3, code);
        Assert.Empty(h.Target.Deletes);
    }

    [Fact]
    public async Task Remove_backend_error_gives_exit_4()
    {
        var h = new Harness();
        h.Target.Seed("prod", "alpha", "MY_KEY");
        // Listing succeeds, the delete fails.
        var failing = new DeleteFailsTarget(h.Target);
        var app = new App(h.IO, Harness.DefaultConfig, _ => failing, () => h.Now, Harness.Version);
        var code = await app.RunAsync(new[] { "remove", "-i", "-n", "MY_KEY", "--confirm", "MY_KEY" });

        Assert.Equal(4, code);
    }

    private sealed class DeleteFailsTarget(ISecretTarget inner) : ISecretTarget
    {
        public Task<IReadOnlyList<SecretRef>> ListAsync(string e, IReadOnlyList<string> f, CancellationToken ct = default) => inner.ListAsync(e, f, ct);
        public Task<IReadOnlyList<SecretRef>> ListAllAsync(string e, CancellationToken ct = default) => inner.ListAllAsync(e, ct);
        public Task<WriteResult> CreateAsync(string n, string f, string e, string v, CancellationToken ct = default) => inner.CreateAsync(n, f, e, v, ct);
        public Task<WriteResult> UpdateAsync(string n, string f, string e, string v, CancellationToken ct = default) => inner.UpdateAsync(n, f, e, v, ct);
        public Task<string> ReadAsync(string n, string f, string e, CancellationToken ct = default) => inner.ReadAsync(n, f, e, ct);
        public Task DeleteAsync(string n, string f, string e, CancellationToken ct = default) => throw new SecretBackendException("HTTP 500");
    }
}
