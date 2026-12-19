using System.Security.Cryptography;
using System.Text;

namespace Keyvaulter.Tests;

/// <summary>A distinctive dummy secret so leak checks cannot false-pass on common substrings.</summary>
public static class Dummy
{
    public const string Secret = "Zq9-dummy-S3cret-7f3a9c"; // gitleaks:allow (dummy test value)
    public const string Other = "Wm4-other-Dummy-81b2d6";

    public static string Fp(string value) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(value))).ToLowerInvariant()[..12];
}

public sealed class FakeIO : IConsoleIO
{
    private readonly StringBuilder _out = new();
    private readonly StringBuilder _err = new();

    public Queue<string?> Hidden { get; } = new();
    public Queue<string?> Lines { get; } = new();
    public Queue<string?> Stdin { get; } = new();
    public string? Clipboard { get; set; }
    public bool ClipboardCleared { get; private set; }
    public List<string> HiddenPrompts { get; } = new();
    public List<string> LinePrompts { get; } = new();

    public string Out => _out.ToString();
    public string Err => _err.ToString();
    public string All => Out + "\n" + Err + "\n" + string.Join("\n", HiddenPrompts) + "\n" + string.Join("\n", LinePrompts);

    public void WriteOut(string line) => _out.AppendLine(line);
    public void WriteErr(string line) => _err.AppendLine(line);

    public string? ReadHidden(string prompt)
    {
        HiddenPrompts.Add(prompt);
        return Hidden.Count > 0 ? Hidden.Dequeue() : null;
    }

    public string? ReadLine(string prompt)
    {
        LinePrompts.Add(prompt);
        return Lines.Count > 0 ? Lines.Dequeue() : null;
    }

    public bool IsInputRedirected { get; set; } = true;
    public string? ReadStdinLine() => Stdin.Count > 0 ? Stdin.Dequeue() : null;
    public string? ReadClipboard() => Clipboard;

    public void ClearClipboard()
    {
        ClipboardCleared = true;
        Clipboard = null;
    }

    public string[] OutLines() =>
        Out.Split('\n').Select(l => l.TrimEnd('\r')).Where(l => l.Length > 0).ToArray();
}

public sealed class FakeTarget : ISecretTarget
{
    public Dictionary<(string Env, string Folder, string Name), string> Store { get; } = new();
    public List<(string Name, string Folder, string Env, string Value)> Creates { get; } = new();
    public List<(string Name, string Folder, string Env, string Value)> Updates { get; } = new();
    public List<(string Name, string Folder, string Env)> Deletes { get; } = new();
    public Exception? Fail { get; set; }

    public FakeTarget Seed(string env, string folder, string name, string value = "seeded-old-value")
    {
        Store[(env, folder, name)] = value;
        return this;
    }

    public Task<IReadOnlyList<SecretRef>> ListAsync(string environment, IReadOnlyList<string> folders, CancellationToken ct = default)
    {
        if (Fail != null) throw Fail;
        var refs = new List<SecretRef>();
        foreach (var f in folders)
            foreach (var k in Store.Keys.Where(k => k.Env == environment && k.Folder == f).OrderBy(k => k.Name, StringComparer.Ordinal))
                refs.Add(new SecretRef(k.Name, k.Folder));
        return Task.FromResult<IReadOnlyList<SecretRef>>(refs);
    }

    public int ListAllCalls { get; private set; }

    public Task<IReadOnlyList<SecretRef>> ListAllAsync(string environment, CancellationToken ct = default)
    {
        if (Fail != null) throw Fail;
        ListAllCalls++;
        IReadOnlyList<SecretRef> refs = Store.Keys.Where(k => k.Env == environment)
            .OrderBy(k => k.Folder, StringComparer.Ordinal).ThenBy(k => k.Name, StringComparer.Ordinal)
            .Select(k => new SecretRef(k.Name, k.Folder)).ToList();
        return Task.FromResult(refs);
    }

    public Task<WriteResult> CreateAsync(string name, string folder, string environment, string value, CancellationToken ct = default)
    {
        if (Fail != null) throw Fail;
        Creates.Add((name, folder, environment, value));
        Store[(environment, folder, name)] = value;
        return Task.FromResult(new WriteResult(name, folder, environment, value.Length, Dummy.Fp(value)));
    }

    public Task<WriteResult> UpdateAsync(string name, string folder, string environment, string value, CancellationToken ct = default)
    {
        if (Fail != null) throw Fail;
        Updates.Add((name, folder, environment, value));
        Store[(environment, folder, name)] = value;
        return Task.FromResult(new WriteResult(name, folder, environment, value.Length, Dummy.Fp(value)));
    }

    public Task DeleteAsync(string name, string folder, string environment, CancellationToken ct = default)
    {
        if (Fail != null) throw Fail;
        Deletes.Add((name, folder, environment));
        Store.Remove((environment, folder, name));
        return Task.CompletedTask;
    }

    public int WriteCount => Creates.Count + Updates.Count + Deletes.Count;
}

public sealed class Harness
{
    public FakeIO IO { get; } = new();
    public FakeTarget Target { get; } = new();
    public DateTime Now { get; set; } = new(2026, 12, 19, 14, 30, 5, DateTimeKind.Local);
    public Func<KeyvaulterConfig>? ConfigLoader { get; set; }
    public Func<KeyvaulterConfig, ISecretTarget>? TargetFactory { get; set; }
    public const string Version = "1.2.3";

    public static KeyvaulterConfig DefaultConfig() => new(new InfisicalConfig(
        "https://infisical.example.com",
        "00000000-0000-0000-0000-000000000000",
        "creds-placeholder.env",
        new[] { "alpha", "beta" },
        "alpha",
        "prod",
        new[] { "prod", "dev" }));

    public Task<int> Run(params string[] args)
    {
        var app = new App(IO, ConfigLoader ?? DefaultConfig, TargetFactory ?? (_ => Target), () => Now, Version);
        return app.RunAsync(args);
    }
}
