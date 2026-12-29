namespace Keyvaulter;

/// <summary>Exit codes: 0 ok, 2 usage, 3 refused, 4 backend error.</summary>
public sealed class App
{
    public const int Ok = 0;
    public const int Usage = 2;
    public const int Refused = 3;
    public const int BackendError = 4;

    internal const string HelpText = """
        keyvaulter (alias kv): hand a secret to your secrets store without pasting it in chat.

        Usage:
          keyvaulter add    [VAULT] [-n NAME] [-f FOLDER] [-e ENV] [-v VALUE | --clip | --stdin]
          keyvaulter rotate [VAULT]  -n NAME  [-f FOLDER] [-e ENV] [-v VALUE | --clip | --stdin]
          keyvaulter list   [VAULT] [-f FOLDER] [-e ENV]
          keyvaulter remove [VAULT]  -n NAME  [-f FOLDER] [-e ENV] [--confirm NAME]
          keyvaulter copy   [VAULT] NAME [-f FOLDER] [-e ENV] [--clear SECONDS]
          keyvaulter --version | --help

        VAULT picks a vault from your config file, by its name (--infisical) or its alias (-i).
        Without it the default vault is used, or the only one.

        Value input (add, rotate); with none of these the value is prompted twice, hidden:
          -v VALUE          pass the value (it lands in your shell history; a warning is printed)
          --clip            read the clipboard, then clear it
          --stdin           read one line from redirected stdin

        add without -n stores under PENDING_YYYYMMDD_HHMMSS and prints that name.
        remove asks you to type the name again; --confirm NAME answers that for scripts.
        copy puts the value on the clipboard (marked so clipboard history skips it) and clears it
        after 30 seconds, or after --clear SECONDS (1 to 3600), only if nothing else was copied since.

        Exit codes: 0 ok, 2 usage error, 3 refused, 4 backend error.
        """;

    private readonly IConsoleIO _io;
    private readonly Func<KeyvaulterConfig> _loadConfig;
    private readonly Func<VaultConfig, ISecretTarget> _createTarget;
    private readonly Func<DateTime> _now;
    private readonly string _version;
    private readonly ISecretClipboard? _secretClipboard;
    private readonly IClipboardClearScheduler? _scheduler;
    private readonly Func<TimeSpan, CancellationToken, Task> _delay;

    public App(
        IConsoleIO io,
        Func<KeyvaulterConfig> loadConfig,
        Func<VaultConfig, ISecretTarget> createTarget,
        Func<DateTime> localNow,
        string version,
        ISecretClipboard? secretClipboard = null,
        IClipboardClearScheduler? scheduler = null,
        Func<TimeSpan, CancellationToken, Task>? delay = null)
    {
        _secretClipboard = secretClipboard;
        _scheduler = scheduler;
        _delay = delay ?? Task.Delay;
        _io = io;
        _loadConfig = loadConfig;
        _createTarget = createTarget;
        _now = localNow;
        _version = version;
    }

    /// <summary>Secrets seen during one run; scrubbed from every message we print.</summary>
    private readonly List<string> _known = new();

    /// <summary>Says which vault a line is about; empty when the config has only one.</summary>
    private string _vaultTag = "";

    /// <summary>The heading of a list; null when the config has only one vault.</summary>
    private string? _vaultName;

    public async Task<int> RunAsync(string[] args, CancellationToken ct = default)
    {
        // The hidden helper that clears the clipboard later: numbers only, no config, no output.
        if (args.Length > 0 && args[0] == ClipboardClearHelper.Command)
            return _secretClipboard == null
                ? BackendError
                : await ClipboardClearHelper.RunAsync(args, _secretClipboard, _delay, ct);

        // Decided from argv, before parsing, so it holds on every path (usage errors included).
        var clip = args.Contains("--clip");
        try
        {
            WarnIfValueFlag(args);
            return await RunCoreAsync(args, ct);
        }
        finally
        {
            if (clip) _io.ClearClipboard(); // idempotent
        }
    }

    /// <summary>-v puts the value in shell history no matter what happens next, so warn up front, once.</summary>
    private void WarnIfValueFlag(string[] args)
    {
        if (args.Length == 0 || args[0] is "--version" or "--help" or "-h") return;
        var i = Array.IndexOf(args, "-v");
        if (i < 0) return;
        if (i + 1 < args.Length) _known.Add(args[i + 1]);
        _io.WriteErr("warning: -v puts the value in your shell history file. Prefer the hidden prompt, --clip or --stdin.");
    }

    private async Task<int> RunCoreAsync(string[] args, CancellationToken ct)
    {
        var p = ArgParser.Parse(args);
        if (p.Error != null)
        {
            _io.WriteErr($"keyvaulter: {p.Error}. Try --help.");
            return Usage;
        }
        if (p.Value != null) _known.Add(p.Value);
        if (p.Version) { _io.WriteOut(_version); return Ok; }
        if (p.Help) { _io.WriteOut(HelpText); return Ok; }

        VaultScope cfg;
        ISecretTarget target;
        try
        {
            var config = _loadConfig();
            var vault = config.Pick(p.VaultFlag);
            if (config.Vaults.Count > 1) (_vaultTag, _vaultName) = ($" vault={vault.Name}", vault.Name);
            cfg = vault.Scope;
            target = _createTarget(vault);
        }
        catch (ConfigException ex)
        {
            _io.WriteErr($"keyvaulter: {ex.Message}");
            return Usage;
        }
        catch (Exception ex)
        {
            // Never print ex.Message: it could carry the value.
            _io.WriteErr($"keyvaulter: backend error: unexpected {ex.GetType().Name}");
            return BackendError;
        }

        try
        {
            return p.Command switch
            {
                "add" => await AddAsync(p, cfg, target, ct),
                "rotate" => await RotateAsync(p, cfg, target, ct),
                "list" => await ListAsync(p, cfg, target, ct),
                "remove" => await RemoveAsync(p, cfg, target, ct),
                "copy" => await CopyAsync(p, cfg, target, ct),
                _ => Usage,
            };
        }
        catch (RefusedException ex)
        {
            _io.WriteErr($"keyvaulter: refused: {ex.Message}");
            return Refused;
        }
        catch (SecretBackendException ex)
        {
            _io.WriteErr($"keyvaulter: backend error: {Scrub(ex.Message)}");
            return BackendError;
        }
        catch (OperationCanceledException)
        {
            _io.WriteErr("keyvaulter: cancelled");
            return BackendError;
        }
        catch (Exception ex)
        {
            // Never print ex.Message: it could carry the value.
            _io.WriteErr($"keyvaulter: backend error: unexpected {ex.GetType().Name}");
            return BackendError;
        }
    }

    // ---- commands ----

    private async Task<int> AddAsync(ParsedArgs p, VaultScope cfg, ISecretTarget target, CancellationToken ct)
    {
        var name = p.Name ?? "PENDING_" + _now().ToString("yyyyMMdd_HHmmss");
        CheckName(name);
        var (folder, env) = Scope(p, cfg);

        // Whole environment (root, unconfigured folders and subfolders included), in one call.
        var existing = (await target.ListAllAsync(env, ct)).Where(r => r.Name == name).ToList();
        if (existing.Count > 0)
            throw new RefusedException($"{name} already exists in /{existing[0].Folder} ({env}); use rotate to change it.");

        var value = GetValue(p);
        var result = await target.CreateAsync(name, folder, env, value, ct);
        _io.WriteOut(Line("created", result) + _vaultTag);
        return Ok;
    }

    private async Task<int> RotateAsync(ParsedArgs p, VaultScope cfg, ISecretTarget target, CancellationToken ct)
    {
        var name = p.Name!;
        CheckName(name);
        var (_, env) = Scope(p, cfg);
        var folder = await Locate(target, cfg, env, name, p.Folder, ct);

        var value = GetValue(p);
        var result = await target.UpdateAsync(name, folder, env, value, ct);
        _io.WriteOut(Line("updated", result) + _vaultTag);
        return Ok;
    }

    private async Task<int> ListAsync(ParsedArgs p, VaultScope cfg, ISecretTarget target, CancellationToken ct)
    {
        var (_, env) = Scope(p, cfg);
        IReadOnlyList<string> folders = p.Folder != null ? new[] { p.Folder } : cfg.Folders;
        var refs = await target.ListAsync(env, folders, ct);

        if (_vaultName != null) _io.WriteOut($"{_vaultName} ({env})");
        foreach (var f in folders)
        {
            var names = refs.Where(r => r.Folder == f).Select(r => r.Name).OrderBy(n => n, StringComparer.Ordinal).ToList();
            if (names.Count == 0) continue;
            _io.WriteOut("/" + f);
            foreach (var n in names) _io.WriteOut("  " + n);
        }
        return Ok;
    }

    private async Task<int> RemoveAsync(ParsedArgs p, VaultScope cfg, ISecretTarget target, CancellationToken ct)
    {
        var name = p.Name!;
        CheckName(name);
        var (_, env) = Scope(p, cfg);
        var folder = await Locate(target, cfg, env, name, p.Folder, ct);

        var typed = p.Confirm ?? _io.ReadLine($"Type {name} to confirm removal from /{folder} ({env}){_vaultTag}: ");
        if (!string.Equals(typed, name, StringComparison.Ordinal))
            throw new RefusedException("confirmation did not match the secret name; nothing was removed.");

        await target.DeleteAsync(name, folder, env, ct);
        _io.WriteOut($"deleted {name} folder={folder} environment={env}{_vaultTag}");
        return Ok;
    }

    private async Task<int> CopyAsync(ParsedArgs p, VaultScope cfg, ISecretTarget target, CancellationToken ct)
    {
        var name = p.Name!;
        CheckName(name);
        var (_, env) = Scope(p, cfg);
        var folder = await Locate(target, cfg, env, name, p.Folder, ct);
        var seconds = p.ClearSeconds ?? DefaultClearSeconds;

        var clipboard = _secretClipboard ?? throw new InvalidOperationException("no secure clipboard wired");
        var scheduler = _scheduler ?? throw new InvalidOperationException("no clear scheduler wired");

        string value;
        try
        {
            value = await target.ReadAsync(name, folder, env, ct);
        }
        catch (SecretBackendException ex)
        {
            // The value is not known yet, so it cannot be scrubbed from the message: keep only the HTTP status.
            var status = System.Text.RegularExpressions.Regex.Match(ex.Message, @"HTTP \d{3}");
            throw new SecretBackendException($"could not read {name}" + (status.Success ? $": {status.Value}" : ""));
        }
        _known.Add(value);

        uint sequence;
        try
        {
            sequence = clipboard.Put(value);
        }
        catch (ClipboardUnavailableException ex)
        {
            throw new SecretBackendException($"the clipboard is not available: {ex.Cause}; nothing was copied");
        }
        catch (ClipboardSetException ex)
        {
            throw new SecretBackendException(ex.Cleared
                ? "could not set the clipboard; clipboard cleared"
                : "could not set the clipboard and the clipboard could NOT be cleared; clear it yourself");
        }
        catch (Exception ex)
        {
            // Never print ex.Message: it could carry the value. The clipboard state is unknown.
            throw new SecretBackendException($"could not set the clipboard ({ex.GetType().Name}); if it holds anything, clear it yourself");
        }

        try
        {
            scheduler.Schedule(sequence, seconds);
        }
        catch (Exception ex)
        {
            // Nothing will clear it later, so clear it now. Only our own fixed cause phrase is printed, never exception text.
            var cause = ex is ClearHelperException c ? $": {c.Cause}" : "";
            var cleared = true;
            try { clipboard.ClearIfUnchanged(sequence); }
            catch { cleared = false; }
            throw new SecretBackendException(cleared
                ? $"could not start the clipboard clear helper{cause}; clipboard cleared"
                : $"could not start the clipboard clear helper{cause} and the clipboard could NOT be cleared; clear it yourself");
        }

        _io.WriteOut($"Copied {name}, clears in {seconds}s{_vaultTag}");
        return Ok;
    }

    // ---- helpers ----

    private const int DefaultClearSeconds = 30;

    private sealed class RefusedException(string message) : Exception(message);

    private static void CheckName(string name)
    {
        if (!NameRules.IsValid(name))
            throw new RefusedException("name must be UPPER_SNAKE_CASE (A-Z, 0-9, underscore, starting with a letter).");
    }

    // What was typed is never repeated: it could be a value in the wrong place.
    private static (string Folder, string Env) Scope(ParsedArgs p, VaultScope cfg)
    {
        var folder = p.Folder ?? cfg.DefaultFolder;
        var env = p.Environment ?? cfg.DefaultEnvironment;
        if (p.Folder != null && !cfg.Folders.Contains(folder))
            throw new RefusedException($"the folder after -f is not in the configured folder list ({string.Join(", ", cfg.Folders)}).");
        if (!cfg.Environments.Contains(env))
            throw new RefusedException($"the environment after -e is not in the configured environment list ({string.Join(", ", cfg.Environments)}).");
        return (folder, env);
    }

    private static async Task<List<SecretRef>> Find(ISecretTarget target, string env, VaultScope cfg, string name, CancellationToken ct)
    {
        var all = await target.ListAsync(env, cfg.Folders, ct);
        return all.Where(r => r.Name == name).ToList();
    }

    /// <summary>Find the one folder holding NAME in env, honouring an explicit -f.</summary>
    private static async Task<string> Locate(ISecretTarget target, VaultScope cfg, string env, string name, string? wantFolder, CancellationToken ct)
    {
        var found = await Find(target, env, cfg, name, ct);
        if (found.Count == 0)
            throw new RefusedException($"no secret with that name exists in the configured folders ({env}).");
        if (wantFolder != null)
        {
            if (found.All(r => r.Folder != wantFolder))
                throw new RefusedException($"{name} lives in /{found[0].Folder}, not /{wantFolder}.");
            return wantFolder;
        }
        if (found.Count > 1)
            throw new RefusedException($"{name} exists in several folders ({string.Join(", ", found.Select(r => "/" + r.Folder))}); pass -f.");
        return found[0].Folder;
    }

    private string GetValue(ParsedArgs p)
    {
        string? raw;
        if (p.HasValueFlag)
        {
            raw = p.Value; // the history warning was already printed up front
        }
        else if (p.Stdin)
        {
            if (!_io.IsInputRedirected)
                throw new RefusedException("--stdin needs redirected input (pipe a value in or redirect a file); use the hidden prompt instead.");
            raw = _io.ReadStdinLine();
            if (raw == null) throw new RefusedException("no value on stdin.");
        }
        else if (p.Clip)
        {
            try { raw = _io.ReadClipboard(); }
            catch (ClipboardUnavailableException ex) { throw new RefusedException($"the clipboard is not available: {ex.Cause}."); }
            _io.ClearClipboard();
            if (string.IsNullOrEmpty(raw)) throw new RefusedException("the clipboard is empty or holds no text.");
        }
        else
        {
            var first = _io.ReadHidden("Value (hidden): ");
            var second = first == null ? null : _io.ReadHidden("Repeat value (hidden): ");
            if (first == null || second == null)
                throw new RefusedException("no hidden input available (not an interactive terminal); use --stdin or --clip.");
            if (!string.Equals(first, second, StringComparison.Ordinal))
                throw new RefusedException("the two entries do not match; nothing was written.");
            raw = first;
        }

        var value = ValueRules.Normalize(raw!);
        _known.Add(raw!);
        _known.Add(value);
        var problem = ValueRules.Validate(value);
        if (problem != null) throw new RefusedException(problem + ".");
        return value;
    }

    private static string Line(string action, WriteResult r) =>
        $"{action} {r.Name} folder={r.Folder} environment={r.Environment} length={r.Length} fingerprint={r.Fingerprint}";

    private string Scrub(string message)
    {
        foreach (var v in _known.Where(v => v.Length > 0))
            message = message.Replace(v, "[redacted]", StringComparison.Ordinal);
        return message;
    }
}
