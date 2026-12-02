using System.Reflection;
using Avalonia;

namespace NsmbwBuilder;

internal static class Program
{
    [STAThread]
    public static int Main(string[] args)
    {
        // Without a window (also for tests and scripts):
        //   --check                      what Docker the GUI finds; exit code 0 if any
        //   --lang CODE                  start the window in this language (en, de, es, fr, it, pt-BR, ru, ja, ko, zh)
        //   --build GAME [--newer ZIP] [--icon-nsmbw PIC] [--icon-newer PIC] [--out DIR] [--image NAME] [--log FILE]
        //                                one build as the window runs it, progress on stdout or in FILE
        // --check-strings: every language has every text (exit code 1 lists the missing ones).
        if (args.Contains("--check-strings"))
        {
            var missing = L.MissingKeys().ToList();
            missing.ForEach(Console.WriteLine);
            Console.WriteLine($"{L.Languages.Length} languages, {missing.Count} missing texts");
            return missing.Count == 0 ? 0 : 1;
        }
        // --inspect PATH: what the wizard reads from a disc image or Newer zip (for support questions).
        if (Opt(args, "--inspect") is { } inspect)
        {
            var g = GameInfo.Read(inspect);
            Console.WriteLine($"game: id={g.GameId ?? "-"} rev={g.Revision?.ToString() ?? "-"} supported={g.Supported} error={g.Error ?? "-"}");
            Console.WriteLine($"newer 1.30 zip: {NewerZip.IsNewer130(inspect)}");
            return 0;
        }
        // --copy-sd OUT ROOT / --copy-mtp OUT [--mtp-test FOLDER]: put a build on a card as the install page does.
        if (Opt(args, "--copy-sd") is { } sdOut && Opt(args, "--to") is { } sdRoot)
        {
            return CopyHeadless(sdOut, new Copier.SdCard(sdRoot, sdRoot));
        }
        if (Opt(args, "--copy-mtp") is { } mtpOut)
        {
            using var mtp = Copier.Mtp.Find(Opt(args, "--mtp-test"));
            if (mtp == null)
            {
                Console.WriteLine($"no Switch over MTP (DBI: Run MTP responder) {Copier.Mtp.LastError}");
                return 2;
            }
            return CopyHeadless(mtpOut, mtp);
        }
        if (args.Contains("--check"))
        {
            var host = DockerHost.Detect();
            Console.WriteLine(host is null ? "Docker: not found" : $"Docker: {host.Describe()}");
            return host is null ? 1 : 0;
        }
        var build = Array.IndexOf(args, "--build");
        if (build >= 0 && build + 1 < args.Length)
        {
            return Headless(args[build + 1], args);
        }
        ScreenshotPath = Opt(args, "--screenshot");
        // --demo N (with --screenshot): page N (0-5) filled with example data, for checking the design.
        DemoPage = int.TryParse(Opt(args, "--demo"), out var demo) ? demo : null;
        L.Init();
        if (Opt(args, "--lang") is { } lang) L.Use(lang);
        BuildAvaloniaApp().StartWithClassicDesktopLifetime(args);
        return 0;
    }

    public static string? ScreenshotPath { get; private set; }
    public static int? DemoPage { get; private set; }

    public static string Version
    {
        get
        {
            var v = Assembly.GetExecutingAssembly().GetName().Version;
            return $"{v?.Major}.{v?.Minor}.{v?.Build}";
        }
    }

    public static string DefaultImage()
    {
        var v = Assembly.GetExecutingAssembly().GetName().Version;
        return $"ghcr.io/schuler-ph/nsmbw-switch-build:v{v?.Major}.{v?.Minor}.{v?.Build}";
    }

    public static string DefaultOut() =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), "NSMBW Switch");

    private static string? Opt(string[] args, string name)
    {
        var i = Array.IndexOf(args, name);
        return i >= 0 && i + 1 < args.Length ? args[i + 1] : null;
    }

    private static int Headless(string game, string[] args)
    {
        var logFile = Opt(args, "--log");
        using var log = logFile != null ? new StreamWriter(logFile) { AutoFlush = true } : null;
        void Say(string line)
        {
            if (log != null) log.WriteLine(line); else Console.WriteLine(line);
        }
        var host = DockerHost.Detect();
        if (host == null)
        {
            Say("Docker not found. " + DockerHost.Hint());
            return 2;
        }
        Say(host.Describe());
        var image = Opt(args, "--image") ?? DefaultImage();
        var runner = new BuildRunner(host);
        runner.Log += Say;
        runner.Step += s => Say($"[step {s.Index}/{s.Total}] {s.Step}: {s.Status} {s.ElapsedS} s");
        if (!runner.HasImage(image) && !runner.PullAsync(image, CancellationToken.None).GetAwaiter().GetResult())
        {
            Say("Could not get the image " + image);
            return 3;
        }
        string? Icon(string option, string name) =>
            Opt(args, option) is { } src ? IconTool.MakeIcon(Path.GetFullPath(src), name) : null;
        var req = new BuildRequest(Path.GetFullPath(game), Opt(args, "--newer") is { } z ? Path.GetFullPath(z) : null,
            Icon("--icon-nsmbw", "nsmbw"), Icon("--icon-newer", "newer"), Path.GetFullPath(Opt(args, "--out") ?? DefaultOut()), image);
        var result = runner.BuildAsync(req, CancellationToken.None).GetAwaiter().GetResult();
        foreach (var n in result.Nros) Say($"result {n.Variant} {n.Path} {n.SizeBytes} {n.Sha256}");
        Say(result.Ok ? $"OK in {result.ElapsedS} s" : $"FAILED (exit {result.ExitCode})");
        return result.Ok ? 0 : 1;
    }

    private static int CopyHeadless(string outDir, Copier.ITarget target)
    {
        var plan = Copier.Plan(Path.GetFullPath(outDir));
        Console.WriteLine($"{target.Name}: {plan.Count} files, free {(target.FreeBytes is { } f ? Copier.Gb(f) + " GB" : "?")}");
        var t0 = DateTime.Now;
        var last = DateTime.MinValue;
        try
        {
            var r = Copier.Run(plan, target, p =>
            {
                if ((DateTime.Now - last).TotalSeconds < 5 && p.Done < p.Total) return;
                last = DateTime.Now;
                Console.WriteLine($"  {p.Done}/{p.Total} files, {Copier.Gb(p.Bytes)}/{Copier.Gb(p.TotalBytes)} GB  {p.Current}");
            }, CancellationToken.None);
            Console.WriteLine($"OK: {r.Copied} copied, {r.Skipped} unchanged, {Copier.Gb(r.Bytes)} GB in {(DateTime.Now - t0).TotalSeconds:0} s");
            return 0;
        }
        catch (Exception e)
        {
            Console.WriteLine("FAILED: " + e.Message);
            return 1;
        }
    }

    public static AppBuilder BuildAvaloniaApp() =>
        AppBuilder.Configure<App>().UsePlatformDetect().WithInterFont().LogToTrace();
}
