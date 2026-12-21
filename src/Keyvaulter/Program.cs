namespace Keyvaulter;

public static class Program
{
    public static async Task<int> Main(string[] args)
    {
        using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(30) };

        var app = new App(
            new SystemConsoleIO(),
            () => ConfigLoader.Load(ConfigLoader.ResolvePath(Environment.GetEnvironmentVariable)),
            cfg => new InfisicalClient(
                http,
                cfg.Infisical,
                CredsFile.Load(Environment.ExpandEnvironmentVariables(cfg.Infisical.CredsPath))),
            () => DateTime.Now,
            VersionInfo.Current,
            OperatingSystem.IsWindows() ? new Win32SecretClipboard() : null,
            OperatingSystem.IsWindows() ? new ProcessClearScheduler() : null);

        return await app.RunAsync(args);
    }
}
