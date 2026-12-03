using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;

namespace NsmbwBuilder;

/// <summary>
/// The Docker the GUI talks to: the docker command (Docker Desktop, Docker Engine on Linux) or, on
/// Windows without it, Docker Engine inside WSL2 through wsl.exe. Host paths become paths that
/// Docker can mount (inside WSL: /mnt/c/...).
/// </summary>
public sealed class DockerHost
{
    public enum Kind { Native, Wsl }

    public Kind Mode { get; }
    public string Version { get; }

    private DockerHost(Kind mode, string version)
    {
        Mode = mode;
        Version = version;
    }

    public string Describe() => Mode == Kind.Wsl ? $"Docker {Version} in WSL" : $"Docker {Version}";

    public static DockerHost? Detect()
    {
        var native = Run(Cli, ["version", "--format", "{{.Server.Version}}"], 15000);
        if (native is { Code: 0 } && native.Value.Out.Trim().Length > 0)
        {
            return new DockerHost(Kind.Native, native.Value.Out.Trim());
        }
        if (OperatingSystem.IsWindows())
        {
            var wsl = Run("wsl.exe", ["-e", "docker", "version", "--format", "{{.Server.Version}}"], 30000);
            if (wsl is { Code: 0 } && wsl.Value.Out.Trim().Length > 0)
            {
                return new DockerHost(Kind.Wsl, wsl.Value.Out.Trim());
            }
        }
        return null;
    }

    /// <summary>
    /// The docker command. Docker Desktop puts it on PATH, but a program started before the install
    /// (or from a shell that kept the old PATH) does not see it yet, so use Desktop's own copy then.
    /// </summary>
    private static readonly string Cli = FindCli();

    private static string FindCli()
    {
        if (!OperatingSystem.IsWindows()) return "docker";
        var onPath = (Environment.GetEnvironmentVariable("PATH") ?? "").Split(Path.PathSeparator)
            .Any(d => d.Length > 0 && File.Exists(Path.Combine(d.Trim('"'), "docker.exe")));
        if (onPath || DesktopApp() is not { } app) return "docker";
        var exe = Path.Combine(Path.GetDirectoryName(app)!, "resources", "bin", "docker.exe");
        return File.Exists(exe) ? exe : "docker";
    }

    public enum State { Ready, Stopped, Missing }

    /// <summary>Docker ready to build, installed but not running, or not there at all.</summary>
    public static (DockerHost? Host, State State) Probe()
    {
        if (Detect() is { } host) return (host, State.Ready);
        var cli = Run(Cli, ["--version"], 10000) is { Code: 0 };
        return (null, cli || DesktopApp() != null ? State.Stopped : State.Missing);
    }

    /// <summary>Docker Desktop's program, if it is installed (Windows, macOS).</summary>
    public static string? DesktopApp()
    {
        if (OperatingSystem.IsWindows())
        {
            // All-users install under Program Files, per-user install (the installer's default) under LocalAppData.
            string[] places =
            [
                Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "Docker", "Docker", "Docker Desktop.exe"),
                Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Programs", "DockerDesktop", "Docker Desktop.exe"),
            ];
            return places.FirstOrDefault(File.Exists);
        }
        if (OperatingSystem.IsMacOS())
        {
            return Directory.Exists("/Applications/Docker.app") ? "/Applications/Docker.app" : null;
        }
        return null;
    }

    /// <summary>Starts Docker Desktop; false where there is none to start (Linux: the service).</summary>
    public static bool StartDesktop()
    {
        try
        {
            if (DesktopApp() is not { } app) return false;
            if (OperatingSystem.IsMacOS()) Process.Start("open", ["-a", "Docker"]);
            else Process.Start(new ProcessStartInfo(app) { UseShellExecute = true });
            return true;
        }
        catch (Exception)
        {
            return false;
        }
    }

    /// <summary>Where to get Docker for this system.</summary>
    public static string DownloadUrl() =>
        OperatingSystem.IsWindows() ? "https://docs.docker.com/desktop/setup/install/windows-install/"
        : OperatingSystem.IsMacOS() ? "https://docs.docker.com/desktop/setup/install/mac-install/"
        : "https://docs.docker.com/engine/install/";

    /// <summary>Why Docker could not be found, as a hint for the user.</summary>
    public static string Hint()
    {
        if (OperatingSystem.IsWindows())
            return "Install Docker Desktop (docker.com) and start it, or Docker Engine in WSL2.";
        if (OperatingSystem.IsMacOS())
            return "Install Docker Desktop (docker.com) and start it.";
        return "Install Docker Engine (docs.docker.com/engine/install) and allow your user to use it (group docker).";
    }

    /// <summary>A host path as Docker sees it in a bind mount.</summary>
    public string MountPath(string hostPath)
    {
        var full = Path.GetFullPath(hostPath);
        // A file inside WSL as Windows sees it: \\wsl.localhost\<distro>\path or \\wsl$\<distro>\path.
        foreach (var prefix in new[] { @"\\wsl.localhost\", @"\\wsl$\" })
        {
            if (Mode == Kind.Wsl && full.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
            {
                var rest = full[prefix.Length..];
                var slash = rest.IndexOf('\\');
                return slash < 0 ? "/" : rest[slash..].Replace('\\', '/');
            }
        }
        if (Mode == Kind.Wsl && full.Length >= 2 && full[1] == ':')
        {
            var drive = char.ToLowerInvariant(full[0]);
            return $"/mnt/{drive}{full[2..].Replace('\\', '/')}";
        }
        return full;
    }

    /// <summary>Starts docker with these arguments; output lines go to the callbacks.</summary>
    public Process Start(IReadOnlyList<string> args, Action<string> onLine)
    {
        var psi = Mode == Kind.Wsl ? Info("wsl.exe", ["-e", "docker", .. args]) : Info(Cli, args);
        var p = new Process { StartInfo = psi, EnableRaisingEvents = true };
        p.OutputDataReceived += (_, e) => { if (e.Data != null) onLine(e.Data); };
        p.ErrorDataReceived += (_, e) => { if (e.Data != null) onLine(e.Data); };
        p.Start();
        p.BeginOutputReadLine();
        p.BeginErrorReadLine();
        return p;
    }

    public (int Code, string Out)? RunDocker(IReadOnlyList<string> args, int timeoutMs) =>
        Mode == Kind.Wsl ? Run("wsl.exe", ["-e", "docker", .. args], timeoutMs) : Run(Cli, args, timeoutMs);

    /// <summary>Linux only: run as the calling user, so the output folder belongs to them.</summary>
    public static string? UserArg()
    {
        if (!OperatingSystem.IsLinux()) return null;
        var u = Run("id", ["-u"], 5000);
        var g = Run("id", ["-g"], 5000);
        return u is { Code: 0 } && g is { Code: 0 } ? $"{u.Value.Out.Trim()}:{g.Value.Out.Trim()}" : null;
    }

    private static ProcessStartInfo Info(string file, IEnumerable<string> args)
    {
        var psi = new ProcessStartInfo(file)
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8,
        };
        foreach (var a in args) psi.ArgumentList.Add(a);
        return psi;
    }

    private static (int Code, string Out)? Run(string file, IEnumerable<string> args, int timeoutMs)
    {
        try
        {
            using var p = Process.Start(Info(file, args));
            if (p == null) return null;
            var output = p.StandardOutput.ReadToEndAsync();
            p.StandardError.ReadToEndAsync();
            if (!p.WaitForExit(timeoutMs))
            {
                try { p.Kill(true); } catch { }
                return null;
            }
            return (p.ExitCode, output.Result);
        }
        catch (Exception)
        {
            return null;
        }
    }

    public static bool IsArmMac => OperatingSystem.IsMacOS() && RuntimeInformation.OSArchitecture == Architecture.Arm64;
}
