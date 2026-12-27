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
    public Exception? ClipboardFail { get; set; }
    public string? ReadClipboard() => ClipboardFail != null ? throw ClipboardFail : Clipboard;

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

    /// <summary>Thrown by ReadAsync only (List still works), to exercise a failure of the read itself.</summary>
    public Exception? ReadFail { get; set; }
    public List<(string Name, string Folder, string Env)> Reads { get; } = new();

    public Task<string> ReadAsync(string name, string folder, string environment, CancellationToken ct = default)
    {
        if (Fail != null) throw Fail;
        Reads.Add((name, folder, environment));
        if (ReadFail != null) throw ReadFail;
        if (!Store.TryGetValue((environment, folder, name), out var value))
            throw new SecretBackendException($"Secret GET failed for {name}: HTTP 404");
        return Task.FromResult(value);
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

/// <summary>Fake of the secure clipboard with a sequence number that moves on every change, like Windows.</summary>
public sealed class FakeSecretClipboard : ISecretClipboard
{
    private uint _seq = 100;

    public string? Current { get; private set; }
    public List<string> Puts { get; } = new();
    public List<uint> ClearAttempts { get; } = new();
    public Exception? PutFail { get; set; }

    /// <summary>Ordered record of clipboard and delay events, to prove the clear happens after the wait.</summary>
    public List<string> Log { get; } = new();

    public uint Put(string value)
    {
        if (PutFail != null) throw PutFail;
        Puts.Add(value);
        Current = value;
        return ++_seq;
    }

    /// <summary>Someone else (the user) copies something after us.</summary>
    public uint CopyElsewhere(string value)
    {
        Current = value;
        return ++_seq;
    }

    public Exception? ClearFail { get; set; }

    public bool ClearIfUnchanged(uint sequence)
    {
        if (ClearFail != null) throw ClearFail;
        ClearAttempts.Add(sequence);
        Log.Add($"clear:{sequence}");
        if (sequence != _seq) return false;
        Current = null;
        _seq++;
        return true;
    }
}

public sealed class FakeScheduler : IClipboardClearScheduler
{
    public List<(uint Sequence, int Seconds)> Calls { get; } = new();
    public Exception? Fail { get; set; }

    public void Schedule(uint sequence, int seconds)
    {
        if (Fail != null) throw Fail;
        Calls.Add((sequence, seconds));
    }
}

public sealed class Harness
{
    public FakeIO IO { get; } = new();
    public FakeTarget Target { get; } = new();
    public FakeSecretClipboard SecretClip { get; } = new();
    public FakeScheduler Scheduler { get; } = new();
    public List<TimeSpan> Delays { get; } = new();
    public DateTime Now { get; set; } = new(2026, 12, 19, 14, 30, 5, DateTimeKind.Local);
    public Func<KeyvaulterConfig>? ConfigLoader { get; set; }
    public Func<VaultConfig, ISecretTarget>? TargetFactory { get; set; }
    public const string Version = "1.2.3";

    public static KeyvaulterConfig DefaultConfig() => KeyvaulterConfig.Single(new InfisicalConfig(
        "https://infisical.example.com",
        "00000000-0000-0000-0000-000000000000",
        "creds-placeholder.env",
        new[] { "alpha", "beta" },
        "alpha",
        "prod",
        new[] { "prod", "dev" }));

    public Task<int> Run(params string[] args)
    {
        var app = new App(IO, ConfigLoader ?? DefaultConfig, TargetFactory ?? (_ => Target), () => Now, Version,
            SecretClip, Scheduler,
            (t, _) =>
            {
                Delays.Add(t);
                SecretClip.Log.Add($"delay:{(int)t.TotalSeconds}");
                return Task.CompletedTask; // never really sleeps
            });
        return app.RunAsync(args);
    }
}
