using Avalonia;

namespace NsmbwBuilder;

internal static class Program
{
    [STAThread]
    public static int Main(string[] args)
    {
        // Without a window: NsmbwSwitchBuilder --check prints what it finds (Docker, image) and exits.
        if (args.Contains("--check"))
        {
            var host = DockerHost.Detect();
            Console.WriteLine(host is null ? "Docker: not found" : $"Docker: {host.Describe()}");
            return host is null ? 1 : 0;
        }
        BuildAvaloniaApp().StartWithClassicDesktopLifetime(args);
        return 0;
    }

    public static AppBuilder BuildAvaloniaApp() =>
        AppBuilder.Configure<App>().UsePlatformDetect().WithInterFont().LogToTrace();
}
