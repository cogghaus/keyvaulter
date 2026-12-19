using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;

namespace Keyvaulter;

public static partial class NameRules
{
    [GeneratedRegex("^[A-Z][A-Z0-9_]*$")]
    private static partial Regex Pattern();

    /// <summary>UPPER_SNAKE_CASE: ^[A-Z][A-Z0-9_]*$ (a trailing newline does not slip through).</summary>
    public static bool IsValid(string name) => name.Length > 0 && !name.Contains('\n') && Pattern().IsMatch(name);
}

public static class ValueRules
{
    public const int MinLength = 8;

    /// <summary>Trim a trailing CR/LF from the value, nothing else.</summary>
    public static string Normalize(string raw) => raw.TrimEnd('\r', '\n');

    /// <summary>Null when the value is acceptable, else a reason that never contains the value.</summary>
    public static string? Validate(string value) =>
        value.Length < MinLength ? $"value is shorter than {MinLength} characters" : null;
}

public static class Fingerprint
{
    /// <summary>First 12 hex characters of the sha256 of the UTF-8 value.</summary>
    public static string Of(string value) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(value))).ToLowerInvariant()[..12];
}

public static class VersionInfo
{
    /// <summary>The version baked in at build time from the VERSION file.</summary>
    public static string Current { get; } = Read();

    private static string Read()
    {
        var v = typeof(VersionInfo).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion
                ?? typeof(VersionInfo).Assembly.GetName().Version?.ToString() ?? "unknown";
        var plus = v.IndexOf('+');
        return plus >= 0 ? v[..plus] : v;
    }
}
