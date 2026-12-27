using System.Text.Json;
using System.Text.RegularExpressions;

namespace Keyvaulter;

public sealed record InfisicalConfig(
    string BaseUrl,
    string ProjectId,
    string CredsPath,
    IReadOnlyList<string> Folders,
    string DefaultFolder,
    string DefaultEnvironment,
    IReadOnlyList<string> Environments);

public sealed record KeyvaulterConfig(InfisicalConfig Infisical);

public sealed record InfisicalCredentials(string ClientId, string ClientSecret);

/// <summary>Config or credentials file missing or malformed. The message never contains a credential value.</summary>
public sealed class ConfigException : Exception
{
    public ConfigException(string message) : base(message) { }
}

public static class ConfigLoader
{
    public const string OverrideVariable = "KEYVAULTER_CONFIG";

    /// <summary>
    /// KEYVAULTER_CONFIG if set, else %APPDATA%\keyvaulter\config.json on Windows and
    /// $XDG_CONFIG_HOME/keyvaulter/config.json (default ~/.config) elsewhere.
    /// </summary>
    public static string ResolvePath(Func<string, string?> getEnv, bool? isWindows = null)
    {
        var over = getEnv(OverrideVariable);
        if (!string.IsNullOrWhiteSpace(over)) return over;

        if (!(isWindows ?? OperatingSystem.IsWindows()))
        {
            // The XDG spec says to ignore a relative XDG_CONFIG_HOME.
            var xdg = getEnv("XDG_CONFIG_HOME");
            if (xdg != null && xdg.StartsWith('/')) return xdg.TrimEnd('/') + "/keyvaulter/config.json";

            var home = getEnv("HOME");
            if (string.IsNullOrWhiteSpace(home))
                throw new ConfigException($"HOME is not set; set {OverrideVariable} to the config file path.");
            return home.TrimEnd('/') + "/.config/keyvaulter/config.json";
        }

        var appData = getEnv("APPDATA");
        if (string.IsNullOrWhiteSpace(appData))
            throw new ConfigException($"APPDATA is not set; set {OverrideVariable} to the config file path.");
        return Path.Combine(appData, "keyvaulter", "config.json");
    }

    /// <summary>Expand credsPath: %VAR% everywhere, and a leading ~/ off Windows.</summary>
    public static string ExpandPath(string path, Func<string, string?> getEnv, bool? isWindows = null)
    {
        if (!(isWindows ?? OperatingSystem.IsWindows()) && path.StartsWith("~/", StringComparison.Ordinal))
        {
            var home = getEnv("HOME");
            if (string.IsNullOrWhiteSpace(home))
                throw new ConfigException("HOME is not set, so ~ in infisical.credsPath cannot be expanded.");
            path = home.TrimEnd('/') + path[1..];
        }
        return Environment.ExpandEnvironmentVariables(path);
    }

    /// <summary>Read and validate a config file. Throws ConfigException.</summary>
    public static KeyvaulterConfig Load(string path)
    {
        string text;
        try
        {
            text = File.ReadAllText(path);
        }
        catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException)
        {
            throw new ConfigException(
                $"Config file not found at {path}. Copy config.example.json there and edit it, or set {OverrideVariable}.");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            throw new ConfigException($"Config file at {path} could not be read.");
        }

        JsonDocument doc;
        try
        {
            doc = JsonDocument.Parse(text);
        }
        catch (JsonException)
        {
            throw new ConfigException($"Config file at {path} is not valid JSON.");
        }

        using (doc)
        {
            if (doc.RootElement.ValueKind != JsonValueKind.Object ||
                !doc.RootElement.TryGetProperty("infisical", out var inf) ||
                inf.ValueKind != JsonValueKind.Object)
                throw new ConfigException("Config is missing the \"infisical\" object.");

            var cfg = new InfisicalConfig(
                Str(inf, "baseUrl"),
                Str(inf, "projectId"),
                Str(inf, "credsPath"),
                List(inf, "folders"),
                Str(inf, "defaultFolder"),
                Str(inf, "defaultEnvironment"),
                List(inf, "environments"));

            if (!Uri.TryCreate(cfg.BaseUrl, UriKind.Absolute, out var url) ||
                url.Scheme != Uri.UriSchemeHttps || string.IsNullOrEmpty(url.Host))
                throw new ConfigException("infisical.baseUrl must be an https:// URL (credentials are sent to it).");
            if (!cfg.Folders.Contains(cfg.DefaultFolder))
                throw new ConfigException("infisical.defaultFolder must be one of infisical.folders.");
            if (!cfg.Environments.Contains(cfg.DefaultEnvironment))
                throw new ConfigException("infisical.defaultEnvironment must be one of infisical.environments.");
            return new KeyvaulterConfig(cfg);
        }
    }

    private static string Str(JsonElement o, string key)
    {
        if (o.TryGetProperty(key, out var v) && v.ValueKind == JsonValueKind.String &&
            !string.IsNullOrWhiteSpace(v.GetString()))
            return v.GetString()!;
        throw new ConfigException($"Config key infisical.{key} is missing or not a non-empty string.");
    }

    private static IReadOnlyList<string> List(JsonElement o, string key)
    {
        if (o.TryGetProperty(key, out var v) && v.ValueKind == JsonValueKind.Array)
        {
            var items = v.EnumerateArray().ToList();
            if (items.Count > 0 && items.All(e => e.ValueKind == JsonValueKind.String && !string.IsNullOrWhiteSpace(e.GetString())))
                return items.Select(e => e.GetString()!).ToList();
        }
        throw new ConfigException($"Config key infisical.{key} is missing or not a non-empty list of strings.");
    }
}

public static partial class CredsFile
{
    [GeneratedRegex(@"^\s*([A-Za-z_][A-Za-z0-9_]*)\s*=\s*(.*)$")]
    private static partial Regex Line();

    /// <summary>Parse KEY=VALUE text with INFISICAL_CLIENT_ID and INFISICAL_CLIENT_SECRET. Throws ConfigException.</summary>
    public static InfisicalCredentials Parse(string text)
    {
        var map = new Dictionary<string, string>();
        foreach (var raw in text.Split('\n'))
        {
            var m = Line().Match(raw.TrimEnd('\r'));
            if (m.Success) map[m.Groups[1].Value] = Unquote(m.Groups[2].Value.Trim());
        }
        map.TryGetValue("INFISICAL_CLIENT_ID", out var id);
        map.TryGetValue("INFISICAL_CLIENT_SECRET", out var secret);
        if (string.IsNullOrEmpty(id) || string.IsNullOrEmpty(secret))
            throw new ConfigException("Credentials file must contain INFISICAL_CLIENT_ID and INFISICAL_CLIENT_SECRET.");
        return new InfisicalCredentials(id, secret);
    }

    /// <summary>Strip ONE pair of matching surrounding quotes (KEY="v" or KEY='v').</summary>
    private static string Unquote(string v) =>
        v.Length >= 2 && (v[0] == '"' || v[0] == '\'') && v[^1] == v[0] ? v[1..^1] : v;

    public static InfisicalCredentials Load(string path)
    {
        string text;
        try
        {
            text = File.ReadAllText(path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            throw new ConfigException($"Credentials file at {path} could not be read.");
        }
        return Parse(text);
    }
}
