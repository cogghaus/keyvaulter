using System.Text.Json;
using System.Text.RegularExpressions;

namespace Keyvaulter;

/// <summary>One vault block of the config: how it is picked on the command line, and its settings.</summary>
/// <param name="CaPath">Certificates of the authorities to trust for this vault, or null for the system's.</param>
public sealed partial record VaultConfig(string Name, string? Alias, bool IsDefault, VaultScope Scope, VaultSettings Settings, string? CaPath = null)
{
    [GeneratedRegex("^[a-z][a-z0-9-]*\\z")]
    private static partial Regex NamePattern();
    [GeneratedRegex("^[a-z0-9]\\z")]
    private static partial Regex AliasPattern();

    // Taken by options, on some command or other.
    private static readonly string[] Reserved = { "clip", "stdin", "confirm", "clear", "help", "version", "n", "f", "e", "v", "h" };

    public static bool IsValidName(string s) => NamePattern().IsMatch(s) && !Reserved.Contains(s);
    public static bool IsValidAlias(string s) => AliasPattern().IsMatch(s) && !Reserved.Contains(s);

    /// <summary>Whether an argument could pick a vault: -x or --some-name, and not an option's own spelling.</summary>
    public static bool LooksLikeFlag(string arg) =>
        arg.StartsWith("--", StringComparison.Ordinal) ? IsValidName(arg[2..]) : arg.StartsWith('-') && IsValidAlias(arg[1..]);

    public string Flags => Alias == null ? $"--{Name}" : $"-{Alias} / --{Name}";
    public bool Matches(string flag) => flag == $"--{Name}" || (Alias != null && flag == $"-{Alias}");
}

public sealed record KeyvaulterConfig(IReadOnlyList<VaultConfig> Vaults)
{
    /// <summary>The old config form: one "infisical" object, picked with -i / --infisical or with nothing.</summary>
    public static KeyvaulterConfig Single(VaultScope scope, InfisicalConfig infisical, string? caPath = null) =>
        new(new[] { new VaultConfig("infisical", "i", true, scope, infisical, caPath) });

    /// <summary>The vault for a flag, or the default one. Throws ConfigException, which never repeats the flag.</summary>
    public VaultConfig Pick(string? flag)
    {
        var known = string.Join(", ", Vaults.Select(v => v.Flags));
        if (flag != null)
            return Vaults.FirstOrDefault(v => v.Matches(flag))
                ?? throw new ConfigException($"unknown option, and no vault in the config uses it (vaults: {known}).");
        if (Vaults.Count == 1) return Vaults[0];
        return Vaults.FirstOrDefault(v => v.IsDefault)
            ?? throw new ConfigException($"no vault in the config is the default, so pass one: {known}.");
    }
}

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

    /// <summary>Expand credsPath or caPath: %VAR% everywhere, and a leading ~/ off Windows.</summary>
    public static string ExpandPath(string path, Func<string, string?> getEnv, bool? isWindows = null)
    {
        if (!(isWindows ?? OperatingSystem.IsWindows()) && path.StartsWith("~/", StringComparison.Ordinal))
        {
            var home = getEnv("HOME");
            if (string.IsNullOrWhiteSpace(home))
                throw new ConfigException("HOME is not set, so ~ in credsPath or caPath cannot be expanded.");
            path = home.TrimEnd('/') + path[1..];
        }
        return Environment.ExpandEnvironmentVariables(path);
    }

    /// <summary>Read and validate a config file. Throws ConfigException.</summary>
    /// <param name="types">The supported kinds of vault; <see cref="VaultTypes.All"/> unless a test passes its own.</param>
    public static KeyvaulterConfig Load(string path, IReadOnlyDictionary<string, Func<VaultSection, VaultSettings>>? types = null)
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
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object) throw new ConfigException($"Config file at {path} is not a JSON object.");
            var hasOld = root.TryGetProperty("infisical", out var old);
            if (!root.TryGetProperty("vaults", out var vaults))
            {
                if (!hasOld || old.ValueKind != JsonValueKind.Object)
                    throw new ConfigException("Config is missing the \"vaults\" list.");
                var section = new VaultSection(old, "infisical");
                return KeyvaulterConfig.Single(section.Scope(), InfisicalConfig.Read(section), section.OptionalStr("caPath"));
            }
            if (hasOld) throw new ConfigException("Config has both \"vaults\" and the older \"infisical\"; keep only \"vaults\".");
            if (vaults.ValueKind != JsonValueKind.Array || vaults.GetArrayLength() == 0)
                throw new ConfigException("Config key vaults must be a list with at least one vault.");
            return new KeyvaulterConfig(Vaults(vaults, types ?? VaultTypes.All));
        }
    }

    private static List<VaultConfig> Vaults(JsonElement array, IReadOnlyDictionary<string, Func<VaultSection, VaultSettings>> types)
    {
        var list = new List<VaultConfig>();
        foreach (var v in array.EnumerateArray())
        {
            var at = $"vaults[{list.Count}]";
            if (v.ValueKind != JsonValueKind.Object) throw new ConfigException($"{at} is not an object.");

            var name = new VaultSection(v, at).Str("name");
            if (!VaultConfig.IsValidName(name))
                throw new ConfigException($"{at}.name must be lowercase letters, digits and dashes, and not the name of an option such as clip.");
            var section = new VaultSection(v, $"vault {name}");

            string? alias = null;
            if (v.TryGetProperty("alias", out var a))
            {
                alias = a.ValueKind == JsonValueKind.String ? a.GetString()! : "";
                if (!VaultConfig.IsValidAlias(alias))
                    throw section.Error("alias must be one lowercase letter or digit, and not n, f, e, v or h.");
            }

            var isDefault = false;
            if (v.TryGetProperty("default", out var d))
            {
                if (d.ValueKind is not (JsonValueKind.True or JsonValueKind.False)) throw section.Error("default must be true or false.");
                isDefault = d.GetBoolean();
            }

            if (!types.TryGetValue(section.Str("type"), out var read))
                throw section.Error($"type is not a kind of vault this version supports (supported: {string.Join(", ", types.Keys)}).");
            if (list.Any(o => o.Name == name)) throw section.Error("the name is used twice.");
            if (alias != null && list.Any(o => o.Alias == alias)) throw section.Error("the alias is used twice.");
            if (isDefault && list.Any(o => o.IsDefault)) throw section.Error("only one vault can be the default.");

            var settings = read(section);
            list.Add(new VaultConfig(name, alias, isDefault, section.Scope(), settings, section.OptionalStr("caPath")));
        }
        return list;
    }
}

public static partial class CredsFile
{
    [GeneratedRegex(@"^\s*([A-Za-z_][A-Za-z0-9_]*)\s*=\s*(.*)$")]
    private static partial Regex Line();

    /// <summary>The named values from KEY=VALUE text. Throws ConfigException if one is missing or empty.</summary>
    public static IReadOnlyDictionary<string, string> Parse(string text, params string[] keys)
    {
        var map = new Dictionary<string, string>();
        foreach (var raw in text.Split('\n'))
        {
            var m = Line().Match(raw.TrimEnd('\r'));
            if (m.Success) map[m.Groups[1].Value] = Unquote(m.Groups[2].Value.Trim());
        }
        if (keys.Any(k => string.IsNullOrEmpty(map.GetValueOrDefault(k))))
            throw new ConfigException($"Credentials file must contain {string.Join(" and ", keys)}.");
        return keys.ToDictionary(k => k, k => map[k]);
    }

    /// <summary>Strip ONE pair of matching surrounding quotes (KEY="v" or KEY='v').</summary>
    private static string Unquote(string v) =>
        v.Length >= 2 && (v[0] == '"' || v[0] == '\'') && v[^1] == v[0] ? v[1..^1] : v;

    public static IReadOnlyDictionary<string, string> Load(string path, params string[] keys)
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
        return Parse(text, keys);
    }
}
