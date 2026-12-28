using System.Net;

namespace Keyvaulter.Tests;

/// <summary>
/// What kv expects from every kind of vault. For a new one, derive a class from this and give it a fake server
/// that behaves like the real API (see InfisicalContractTests). No real network and no real credentials.
/// </summary>
public abstract class VaultContractTests
{
    /// <summary>Put this in the credentials, so the tests can check that it never shows up in a message.</summary>
    protected const string Credential = "Cr3d-dummy-51e0b7";

    /// <summary>When set, the server answers every request but the login with this response, whatever was asked.</summary>
    protected Func<HttpResponseMessage>? Broken { get; private set; }

    /// <summary>When set, the server stores something other than what it was sent.</summary>
    protected bool CorruptsWrites { get; private set; }

    /// <summary>A client on a fake server that starts empty and knows the environments prod and dev.</summary>
    protected abstract ISecretTarget Open();

    /// <summary>Store a secret straight on the fake server.</summary>
    protected abstract void Seed(string environment, string folder, string name, string value);

    private static readonly string[] Alpha = { "alpha" };

    [Fact]
    public async Task A_created_secret_can_be_listed_and_read()
    {
        var target = Open();
        var result = await target.CreateAsync("MY_KEY", "alpha", "prod", Dummy.Secret);

        Assert.Equal(new WriteResult("MY_KEY", "alpha", "prod", Dummy.Secret.Length, Fingerprint.Of(Dummy.Secret)), result);
        Assert.Equal(new SecretRef("MY_KEY", "alpha"), Assert.Single(await target.ListAsync("prod", Alpha)));
        Assert.Equal(Dummy.Secret, await target.ReadAsync("MY_KEY", "alpha", "prod"));
    }

    [Fact]
    public async Task An_update_replaces_the_value()
    {
        var target = Open();
        Seed("prod", "alpha", "MY_KEY", Dummy.Other);
        var result = await target.UpdateAsync("MY_KEY", "alpha", "prod", Dummy.Secret);

        Assert.Equal(Fingerprint.Of(Dummy.Secret), result.Fingerprint);
        Assert.Equal(Dummy.Secret, await target.ReadAsync("MY_KEY", "alpha", "prod"));
    }

    [Theory]
    [InlineData("quote\"back\\slash")]
    [InlineData("per%20cent&amp=x+y/z#h?")]
    [InlineData("gr\u00fc\u00dfe-\u65e5\u672c-\U0001F511")]
    public async Task Awkward_values_survive_the_round_trip(string value)
    {
        var target = Open();
        await target.CreateAsync("MY_KEY", "alpha", "prod", value);
        Assert.Equal(value, await target.ReadAsync("MY_KEY", "alpha", "prod"));
    }

    [Fact]
    public async Task A_deleted_secret_is_gone_and_its_neighbours_stay()
    {
        var target = Open();
        Seed("prod", "alpha", "MY_KEY", Dummy.Secret);
        Seed("prod", "alpha", "OTHER", Dummy.Other);
        Seed("prod", "beta", "MY_KEY", Dummy.Other);
        Seed("dev", "alpha", "MY_KEY", Dummy.Other);
        await target.DeleteAsync("MY_KEY", "alpha", "prod");

        Assert.Equal(new[] { new SecretRef("OTHER", "alpha"), new SecretRef("MY_KEY", "beta") }, await target.ListAsync("prod", new[] { "alpha", "beta" }));
        Assert.Equal(Dummy.Other, await target.ReadAsync("MY_KEY", "alpha", "dev"));
    }

    [Fact]
    public async Task List_covers_only_the_asked_folders_and_skips_absent_ones()
    {
        var target = Open();
        Seed("prod", "alpha", "A_KEY", Dummy.Secret);
        Seed("prod", "alpha/sub", "SUB_KEY", Dummy.Secret);
        Seed("prod", "beta", "B_KEY", Dummy.Secret);
        Seed("dev", "alpha", "DEV_KEY", Dummy.Secret);

        Assert.Equal(new[] { new SecretRef("A_KEY", "alpha") }, await target.ListAsync("prod", new[] { "alpha", "no-such-folder" }));
        Assert.Equal(new[] { new SecretRef("SUB_KEY", "alpha/sub") }, await target.ListAsync("prod", new[] { "alpha/sub" }));
    }

    [Fact]
    public async Task ListAll_covers_the_whole_environment_and_no_other()
    {
        var target = Open();
        Seed("prod", "", "ROOT_KEY", Dummy.Secret);
        Seed("prod", "alpha", "A_KEY", Dummy.Secret);
        Seed("prod", "alpha/sub", "SUB_KEY", Dummy.Secret);
        Seed("dev", "alpha", "DEV_KEY", Dummy.Secret);

        var all = (await target.ListAllAsync("prod")).OrderBy(r => r.Folder, StringComparer.Ordinal);
        Assert.Equal(new[] { new SecretRef("ROOT_KEY", ""), new SecretRef("A_KEY", "alpha"), new SecretRef("SUB_KEY", "alpha/sub") }, all);
    }

    [Fact]
    public async Task An_empty_vault_lists_nothing()
    {
        Assert.Empty(await Open().ListAsync("prod", Alpha));
        Assert.Empty(await Open().ListAllAsync("prod"));
    }

    [Fact]
    public async Task Reading_or_removing_a_missing_secret_fails()
    {
        var target = Open();
        await Assert.ThrowsAsync<SecretBackendException>(() => target.ReadAsync("MISSING", "alpha", "prod"));
        await Assert.ThrowsAsync<SecretBackendException>(() => target.DeleteAsync("MISSING", "alpha", "prod"));
    }

    [Fact]
    public async Task A_write_that_was_stored_wrong_is_noticed()
    {
        var target = Open();
        CorruptsWrites = true;
        var ex = await Assert.ThrowsAsync<SecretBackendException>(() => target.CreateAsync("MY_KEY", "alpha", "prod", Dummy.Secret));
        NoLeak(ex);
        NoLeak(await Assert.ThrowsAsync<SecretBackendException>(() => target.UpdateAsync("MY_KEY", "alpha", "prod", Dummy.Secret)));
    }

    /// <summary>The server's answer repeats the value and the credential, as a careless proxy might.</summary>
    [Theory]
    [InlineData(HttpStatusCode.BadRequest)]
    [InlineData(HttpStatusCode.Forbidden)]
    [InlineData(HttpStatusCode.InternalServerError)]
    [InlineData(HttpStatusCode.OK)] // and is not JSON
    public async Task A_failure_never_repeats_a_value_or_a_credential(HttpStatusCode status)
    {
        var target = Open();
        Seed("prod", "alpha", "MY_KEY", Dummy.Secret);
        Func<Task>[] calls =
        {
            () => target.ListAsync("prod", Alpha),
            () => target.ListAllAsync("prod"),
            () => target.CreateAsync("NEW_KEY", "alpha", "prod", Dummy.Secret),
            () => target.UpdateAsync("MY_KEY", "alpha", "prod", Dummy.Secret),
            () => target.ReadAsync("MY_KEY", "alpha", "prod"),
        };
        foreach (var call in calls)
        {
            Broken = () => new HttpResponseMessage(status) { Content = new StringContent($"<p>{Dummy.Secret} {Credential}</p>") };
            var ex = await Assert.ThrowsAsync<SecretBackendException>(call);
            NoLeak(ex);
            if (status != HttpStatusCode.OK) Assert.Contains($"HTTP {(int)status}", ex.Message);
        }
    }

    private static void NoLeak(Exception ex)
    {
        Assert.DoesNotContain(Dummy.Secret, ex.ToString());
        Assert.DoesNotContain(Credential, ex.ToString());
    }
}
