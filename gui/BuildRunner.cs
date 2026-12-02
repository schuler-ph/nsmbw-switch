using System.Diagnostics;
using System.Text.Json;

namespace NsmbwBuilder;

/// <summary>What the user picked.</summary>
public sealed record BuildRequest(
    string Game, string? NewerZip, string? IconNsmbw, string? IconNewer, string OutDir, string Image);

/// <summary>A step line of the image's progress JSON (docker/build-in-container.sh).</summary>
public sealed record StepEvent(string Step, int Index, int Total, string Status, int ElapsedS);

public sealed record NroResult(string Variant, string Path, long SizeBytes, string Sha256);

public sealed record BuildResult(bool Ok, string? SdDir, IReadOnlyList<NroResult> Nros, int ElapsedS, int ExitCode);

/// <summary>Pulls the image if needed and runs one build in it.</summary>
public sealed class BuildRunner
{
    public const string WorkVolume = "nsmbw-gui-work";
    private readonly DockerHost _docker;
    private Process? _process;
    private string? _container;

    public BuildRunner(DockerHost docker) => _docker = docker;

    public event Action<string>? Log;
    public event Action<StepEvent>? Step;

    public bool HasImage(string image) => _docker.RunDocker(["image", "inspect", image], 30000) is { Code: 0 };

    public async Task<bool> PullAsync(string image, CancellationToken ct)
    {
        Log?.Invoke($"docker pull {image}");
        return await RunAsync(["pull", image], ct) == 0;
    }

    public async Task<BuildResult> BuildAsync(BuildRequest r, CancellationToken ct)
    {
        Directory.CreateDirectory(r.OutDir);
        _container = $"nsmbw-build-{Guid.NewGuid():N}"[..24];
        var gameName = System.IO.Path.GetFileName(r.Game.TrimEnd('/', '\\'));
        var args = new List<string> { "run", "--rm", "--init", "--name", _container };
        if (DockerHost.UserArg() is { } user) args.AddRange(["--user", user]);
        if (DockerHost.IsArmMac) args.AddRange(["--platform", "linux/amd64"]);
        string gameArg;
        if (Directory.Exists(r.Game))
        {
            args.AddRange(["-v", $"{_docker.MountPath(r.Game)}:/game:ro"]);
            gameArg = "/game";
        }
        else
        {
            args.AddRange(["-v", $"{_docker.MountPath(r.Game)}:/game-dir/{gameName}:ro"]);
            gameArg = $"/game-dir/{gameName}";
        }
        var variant = "nsmbw";
        if (r.NewerZip != null)
        {
            var zipName = System.IO.Path.GetFileName(r.NewerZip.TrimEnd('/', '\\'));
            args.AddRange(["-v", $"{_docker.MountPath(r.NewerZip)}:/newer/{zipName}:ro", "-e", $"NEWER_ARG=/newer/{zipName}"]);
            variant = "all";
        }
        var iconDir = System.IO.Path.Combine(r.OutDir, ".nsmbw-icons");
        foreach (var (icon, name, env) in new[] { (r.IconNsmbw, "nsmbw", "ICON_NSMBW"), (r.NewerZip != null ? r.IconNewer : null, "newer", "ICON_NEWER") })
        {
            if (icon == null) continue;
            Directory.CreateDirectory(iconDir);
            File.Copy(icon, System.IO.Path.Combine(iconDir, name + ".jpg"), true);
            args.AddRange(["-e", $"{env}=/out/.nsmbw-icons/{name}.jpg"]);
        }
        args.AddRange([
            "-v", $"{_docker.MountPath(r.OutDir)}:/out",
            "-v", $"{WorkVolume}:/nsmbw/work",
            "-e", $"GAME_ARG={gameArg}",
            "-e", $"VARIANT={variant}",
            "-e", "PROGRESS_JSON=1",
            "-e", $"HOST_OUT={r.OutDir}",
            r.Image,
        ]);

        BuildResult? result = null;
        var code = await RunAsync(args, ct, line =>
        {
            var t = line.TrimEnd('\r');
            if (t.StartsWith('{'))
            {
                try
                {
                    using var doc = JsonDocument.Parse(t);
                    var root = doc.RootElement;
                    switch (root.GetProperty("event").GetString())
                    {
                        case "step":
                            Step?.Invoke(new StepEvent(root.GetProperty("step").GetString() ?? "",
                                root.GetProperty("index").GetInt32(), root.GetProperty("total").GetInt32(),
                                root.GetProperty("status").GetString() ?? "", root.GetProperty("elapsed_s").GetInt32()));
                            return;
                        case "result":
                            result = ParseResult(root);
                            return;
                    }
                }
                catch (JsonException)
                {
                }
            }
            Log?.Invoke(t);
        });
        return result ?? new BuildResult(false, null, [], 0, code);
    }

    public void Cancel()
    {
        if (_container != null) _docker.RunDocker(["stop", "-t", "5", _container], 30000);
        try { _process?.Kill(true); } catch { }
    }

    private static BuildResult ParseResult(JsonElement root)
    {
        var ok = root.GetProperty("status").GetString() == "ok";
        var nros = new List<NroResult>();
        if (root.TryGetProperty("nro", out var list))
        {
            foreach (var n in list.EnumerateArray())
            {
                nros.Add(new NroResult(n.GetProperty("variant").GetString() ?? "", System.IO.Path.GetFullPath(n.GetProperty("path").GetString() ?? "."),
                    n.GetProperty("size_bytes").GetInt64(), n.GetProperty("sha256").GetString() ?? ""));
            }
        }
        return new BuildResult(ok, root.TryGetProperty("sd_dir", out var sd) ? sd.GetString() : null, nros,
            root.TryGetProperty("elapsed_s", out var e) ? e.GetInt32() : 0,
            root.TryGetProperty("exit_code", out var c) ? c.GetInt32() : 0);
    }

    private async Task<int> RunAsync(IReadOnlyList<string> args, CancellationToken ct, Action<string>? onLine = null)
    {
        var done = new TaskCompletionSource<int>(TaskCreationOptions.RunContinuationsAsynchronously);
        _process = _docker.Start(args, onLine ?? (l => Log?.Invoke(l)));
        _process.Exited += (_, _) => done.TrySetResult(_process.ExitCode);
        if (_process.HasExited) done.TrySetResult(_process.ExitCode);
        await using var reg = ct.Register(Cancel);
        var code = await done.Task;
        _process.WaitForExit();  // the rest of the output
        return code;
    }
}
