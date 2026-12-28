using System.Text.Json;

namespace Keyvaulter;

/// <summary>One vault block of the config file. Every error names the vault and the key, never the value.</summary>
public sealed class VaultSection(JsonElement block, string where)
{
    /// <summary>A required non-empty string.</summary>
    public string Str(string key)
    {
        if (block.TryGetProperty(key, out var v) && v.ValueKind == JsonValueKind.String &&
            !string.IsNullOrWhiteSpace(v.GetString()))
            return v.GetString()!;
        throw Error($"{key} is missing or not a non-empty string.");
    }

    /// <summary>An optional string: null when the key is absent.</summary>
    public string? OptionalStr(string key) => block.TryGetProperty(key, out _) ? Str(key) : null;

    /// <summary>A required https:// URL.</summary>
    public string HttpsUrl(string key)
    {
        var s = Str(key);
        if (!Uri.TryCreate(s, UriKind.Absolute, out var url) || url.Scheme != Uri.UriSchemeHttps || string.IsNullOrEmpty(url.Host))
            throw Error($"{key} must be an https:// URL (credentials are sent to it).");
        return s;
    }

    /// <summary>A required non-empty list of non-empty strings.</summary>
    public IReadOnlyList<string> List(string key)
    {
        if (block.TryGetProperty(key, out var v) && v.ValueKind == JsonValueKind.Array)
        {
            var items = v.EnumerateArray().ToList();
            if (items.Count > 0 && items.All(e => e.ValueKind == JsonValueKind.String && !string.IsNullOrWhiteSpace(e.GetString())))
                return items.Select(e => e.GetString()!).ToList();
        }
        throw Error($"{key} is missing or not a non-empty list of strings.");
    }

    public ConfigException Error(string problem) => new($"{where}: {problem}");

    internal VaultScope Scope()
    {
        var scope = new VaultScope(List("folders"), Str("defaultFolder"), Str("defaultEnvironment"), List("environments"));
        if (!scope.Folders.Contains(scope.DefaultFolder)) throw Error("defaultFolder must be one of folders.");
        if (!scope.Environments.Contains(scope.DefaultEnvironment)) throw Error("defaultEnvironment must be one of environments.");
        return scope;
    }
}
