namespace Keyvaulter;

/// <summary>Result of parsing argv. Error is set (and the rest is meaningless) on a usage error.</summary>
public sealed record ParsedArgs
{
    public string? Command { get; init; }
    public bool Infisical { get; init; }
    public string? Name { get; init; }
    public string? Folder { get; init; }
    public string? Environment { get; init; }
    public string? Value { get; init; }
    public bool Clip { get; init; }
    public bool Stdin { get; init; }
    public string? Confirm { get; init; }
    public bool Help { get; init; }
    public bool Version { get; init; }
    public string? Error { get; init; }

    public bool HasValueFlag => Value != null;
}

public static class ArgParser
{
    private static readonly string[] Commands = { "add", "rotate", "list", "remove" };

    public static ParsedArgs Parse(string[] args)
    {
        if (args.Length == 0) return Fail("no command given");

        if (args[0] is "--version") return new ParsedArgs { Version = true };
        if (args[0] is "--help" or "-h") return new ParsedArgs { Help = true };

        var command = args[0];
        if (!Commands.Contains(command)) return Fail("unknown command");

        bool infisical = false, clip = false, stdin = false;
        string? name = null, folder = null, env = null, value = null, confirm = null;

        for (var i = 1; i < args.Length; i++)
        {
            var a = args[i];
            string? Next()
            {
                if (i + 1 >= args.Length) return null;
                return args[++i];
            }

            switch (a)
            {
                case "-i":
                case "--infisical": infisical = true; break;
                case "--clip": clip = true; break;
                case "--stdin": stdin = true; break;
                case "-n": if ((name = Next()) == null) return Fail("-n needs a name"); break;
                case "-f": if ((folder = Next()) == null) return Fail("-f needs a folder"); break;
                case "-e": if ((env = Next()) == null) return Fail("-e needs an environment"); break;
                case "-v": if ((value = Next()) == null) return Fail("-v needs a value"); break;
                case "--confirm": if ((confirm = Next()) == null) return Fail("--confirm needs the secret name"); break;
                default:
                    return Fail(a.StartsWith('-') ? "unknown option" : "unexpected argument");
            }
        }

        if (!infisical) return Fail("no target given; use -i / --infisical");

        var sources = (value != null ? 1 : 0) + (clip ? 1 : 0) + (stdin ? 1 : 0);
        if (sources > 1) return Fail("use only one of -v, --clip, --stdin");

        var takesValue = command is "add" or "rotate";
        if (!takesValue && sources > 0) return Fail($"{command} takes no value option");
        if (command != "remove" && confirm != null) return Fail("--confirm is only for remove");
        if (command == "list" && name != null) return Fail("list takes no -n");
        if (command is "rotate" or "remove" && name == null) return Fail($"{command} needs -n NAME");

        return new ParsedArgs
        {
            Command = command, Infisical = true, Name = name, Folder = folder, Environment = env,
            Value = value, Clip = clip, Stdin = stdin, Confirm = confirm,
        };
    }

    // Error text never echoes argv: a mistyped value could end up in it.
    private static ParsedArgs Fail(string error) => new() { Error = error };
}
