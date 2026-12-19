namespace Keyvaulter.Tests;

public class RulesTests
{
    [Theory]
    [InlineData("A")]
    [InlineData("MY_KEY")]
    [InlineData("API_KEY_2")]
    [InlineData("A1")]
    public void Valid_names(string name) => Assert.True(NameRules.IsValid(name));

    [Theory]
    [InlineData("")]
    [InlineData("my_key")]
    [InlineData("My_Key")]
    [InlineData("1ABC")]
    [InlineData("_ABC")]
    [InlineData("A-B")]
    [InlineData("A B")]
    [InlineData("A.B")]
    [InlineData("ABC\n")]
    public void Invalid_names(string name) => Assert.False(NameRules.IsValid(name));

    [Fact]
    public void Value_of_seven_chars_is_refused_and_eight_is_accepted()
    {
        Assert.NotNull(ValueRules.Validate("1234567"));
        Assert.Null(ValueRules.Validate("12345678"));
        Assert.NotNull(ValueRules.Validate(""));
    }

    [Fact]
    public void Validation_reason_never_contains_the_value()
    {
        var reason = ValueRules.Validate("short1");
        Assert.NotNull(reason);
        Assert.DoesNotContain("short1", reason);
    }

    [Theory]
    [InlineData("abcdefgh\r\n", "abcdefgh")]
    [InlineData("abcdefgh\n", "abcdefgh")]
    [InlineData("abcdefgh\r", "abcdefgh")]
    [InlineData("abcdefgh", "abcdefgh")]
    [InlineData("  abc def gh  ", "  abc def gh  ")]   // only CR/LF are trimmed, never spaces
    [InlineData("abc\ndefgh", "abc\ndefgh")]           // interior newline untouched
    public void Normalize_trims_only_trailing_CR_LF(string raw, string expected) =>
        Assert.Equal(expected, ValueRules.Normalize(raw));

    [Fact]
    public void Fingerprint_is_first_12_hex_of_sha256()
    {
        // sha256("abc") = ba7816bf8f01cfea414140de5dae2223b00361a396177a9cb410ff61f20015ad
        Assert.Equal("ba7816bf8f01", Fingerprint.Of("abc"));
    }

    [Fact]
    public void Fingerprint_matches_independent_computation_and_is_lowercase_hex()
    {
        var fp = Fingerprint.Of(Dummy.Secret);
        Assert.Equal(Dummy.Fp(Dummy.Secret), fp);
        Assert.Matches("^[0-9a-f]{12}$", fp);
    }
}
