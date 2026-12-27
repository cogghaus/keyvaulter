namespace Keyvaulter;

public static class Program
{
    public static async Task<int> Main(string[] args)
    {
        // The Linux clipboard holder: the process that owns the clipboard while a copied secret is on it.
        if (OperatingSystem.IsLinux() && args.Length > 0 && args[0] == ClipboardHolder.Command)
            return ClipboardHolder.RunProcess(args);

        var linuxClipboard = OperatingSystem.IsLinux() ? new HolderSecretClipboard(HolderProcess.Start) : null;

        using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(30) };

        var app = new App(
            new SystemConsoleIO(),
            () => ConfigLoader.Load(ConfigLoader.ResolvePath(Environment.GetEnvironmentVariable)),
            vault => new InfisicalClient(
                http,
                vault.Infisical,
                CredsFile.Load(ConfigLoader.ExpandPath(vault.Infisical.CredsPath, Environment.GetEnvironmentVariable))),
            () => DateTime.Now,
            VersionInfo.Current,
            OperatingSystem.IsWindows() ? new Win32SecretClipboard() : linuxClipboard,
            OperatingSystem.IsWindows() ? new ProcessClearScheduler() : linuxClipboard);

        return await app.RunAsync(args);
    }
}
