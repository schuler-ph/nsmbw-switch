using System.Diagnostics;
using System.Reflection;
using System.Text;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using Avalonia.Threading;

namespace NsmbwBuilder;

public partial class MainWindow : Window
{
    private static readonly string[] GameExtensions = [".iso", ".wbfs", ".rvz", ".wia", ".ciso", ".gcz"];
    private const int MaxLogChars = 200_000;

    private DockerHost? _docker;
    private string? _game, _newer, _iconNsmbw, _iconNewer;
    private CancellationTokenSource? _cts;
    private readonly StringBuilder _log = new();
    private bool _logDirty;

    public MainWindow()
    {
        InitializeComponent();
        var version = Assembly.GetExecutingAssembly().GetName().Version;
        ImageBox.Text = $"ghcr.io/schuler-ph/nsmbw-switch-build:v{version?.Major}.{version?.Minor}.{version?.Build}";
        OutBox.Text = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), "NSMBW Switch");
        GameDrop.AddHandler(DragDrop.DropEvent, OnDropGame);
        NewerDrop.AddHandler(DragDrop.DropEvent, OnDropNewer);
        AddHandler(DragDrop.DragOverEvent, (_, e) => e.DragEffects = DragDropEffects.Copy);
        DispatcherTimer.Run(() => { FlushLog(); return true; }, TimeSpan.FromMilliseconds(250));
        _ = CheckDockerAsync();
    }

    // ------------------------------------------------------------------ Docker

    private async Task CheckDockerAsync()
    {
        DockerText.Text = "Looking for Docker…";
        DockerRetry.IsEnabled = false;
        _docker = await Task.Run(DockerHost.Detect);
        DockerRetry.IsEnabled = true;
        DockerText.Text = _docker is null
            ? "Docker not found or not running. " + DockerHost.Hint()
            : $"✔ {_docker.Describe()}" + (DockerHost.IsArmMac ? " (Apple Silicon: the build runs emulated and takes longer)" : "");
        UpdateBuildButton();
    }

    private void OnCheckDocker(object? s, RoutedEventArgs e) => _ = CheckDockerAsync();

    // ------------------------------------------------------------------ inputs

    private void SetGame(string path)
    {
        var isFolder = Directory.Exists(path);
        if (!isFolder && !GameExtensions.Contains(Path.GetExtension(path).ToLowerInvariant()))
        {
            AppendLog($"Not a disc image: {path}");
            return;
        }
        _game = path;
        GameText.Text = path;
        GameText.Opacity = 1;
        UpdateBuildButton();
    }

    private void SetNewer(string? path)
    {
        if (path != null && !Directory.Exists(path) && !path.EndsWith(".zip", StringComparison.OrdinalIgnoreCase))
        {
            AppendLog($"Not Newer's zip: {path}");
            return;
        }
        _newer = path;
        NewerText.Text = path ?? "Drop Newer_W_1.30.zip from newerteam.com to also build Newer Super Mario Bros. Wii";
        NewerText.Opacity = path == null ? 0.8 : 1;
    }

    private static string? FirstPath(DragEventArgs e) =>
        e.Data.GetFiles()?.Select(f => f.TryGetLocalPath()).FirstOrDefault(p => p != null);

    private void OnDropGame(object? s, DragEventArgs e)
    {
        if (FirstPath(e) is { } p) SetGame(p);
    }

    private void OnDropNewer(object? s, DragEventArgs e)
    {
        if (FirstPath(e) is { } p) SetNewer(p);
    }

    private async Task<string?> PickFile(string title, params string[] patterns)
    {
        var files = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = title,
            AllowMultiple = false,
            FileTypeFilter = [new FilePickerFileType(title) { Patterns = patterns }, FilePickerFileTypes.All],
        });
        return files.FirstOrDefault()?.TryGetLocalPath();
    }

    private async Task<string?> PickFolder(string title)
    {
        var folders = await StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions { Title = title });
        return folders.FirstOrDefault()?.TryGetLocalPath();
    }

    private async void OnPickGame(object? s, RoutedEventArgs e)
    {
        if (await PickFile("Disc image", GameExtensions.Select(x => "*" + x).ToArray()) is { } p) SetGame(p);
    }

    private async void OnPickGameFolder(object? s, RoutedEventArgs e)
    {
        if (await PickFolder("Extracted game (files/ and sys/)") is { } p) SetGame(p);
    }

    private async void OnPickNewer(object? s, RoutedEventArgs e)
    {
        if (await PickFile("Newer zip", "*.zip") is { } p) SetNewer(p);
    }

    private void OnClearNewer(object? s, RoutedEventArgs e) => SetNewer(null);

    private async void OnPickIconNsmbw(object? s, RoutedEventArgs e)
    {
        _iconNsmbw = await PickFile("Icon", "*.jpg", "*.jpeg");
        IconNsmbwButton.Content = _iconNsmbw == null ? "nsmbw.nro icon…" : "nsmbw: " + Path.GetFileName(_iconNsmbw);
    }

    private async void OnPickIconNewer(object? s, RoutedEventArgs e)
    {
        _iconNewer = await PickFile("Icon", "*.jpg", "*.jpeg");
        IconNewerButton.Content = _iconNewer == null ? "newer.nro icon…" : "newer: " + Path.GetFileName(_iconNewer);
    }

    private async void OnPickOut(object? s, RoutedEventArgs e)
    {
        if (await PickFolder("Output folder") is { } p) OutBox.Text = p;
    }

    private void UpdateBuildButton() =>
        BuildButton.IsEnabled = _docker != null && _game != null && _cts == null;

    // ------------------------------------------------------------------ build

    private async void OnBuild(object? s, RoutedEventArgs e)
    {
        if (_docker == null || _game == null) return;
        var outDir = (OutBox.Text ?? "").Trim();
        if (outDir.Length == 0)
        {
            AppendLog("Choose an output folder.");
            return;
        }
        var image = (ImageBox.Text ?? "").Trim();
        _cts = new CancellationTokenSource();
        UpdateBuildButton();
        CancelButton.IsEnabled = true;
        OpenOut.IsVisible = false;
        Progress.IsIndeterminate = true;
        StepText.Text = "Preparing…";
        var runner = new BuildRunner(_docker);
        runner.Log += AppendLog;
        runner.Step += st => Dispatcher.UIThread.Post(() => ShowStep(st));
        try
        {
            if (!await Task.Run(() => runner.HasImage(image)))
            {
                StepText.Text = "Downloading the build image (once, several GB)…";
                if (!await runner.PullAsync(image, _cts.Token))
                {
                    StepText.Text = "Could not download the build image; see the log.";
                    return;
                }
            }
            var req = new BuildRequest(_game, _newer, _iconNsmbw, _iconNewer, outDir, image);
            AppendLog($"Building {(_newer != null ? "nsmbw.nro and newer.nro" : "nsmbw.nro")} into {outDir}");
            var result = await Task.Run(() => runner.BuildAsync(req, _cts.Token));
            Progress.IsIndeterminate = false;
            if (result.Ok)
            {
                Progress.Value = 1;
                var mins = result.ElapsedS / 60;
                StepText.Text = $"Done in {mins} min. Copy the folder switch/ from the output folder to the root of your SD card.";
                foreach (var n in result.Nros)
                    AppendLog($"{n.Variant}: {n.Path} ({n.SizeBytes / 1048576} MiB, SHA-256 {n.Sha256[..16]}…)");
                OpenOut.IsVisible = true;
            }
            else
            {
                StepText.Text = _cts.IsCancellationRequested ? "Cancelled." : $"The build failed (exit code {result.ExitCode}); see the log.";
            }
        }
        catch (Exception ex)
        {
            StepText.Text = "Error: " + ex.Message;
        }
        finally
        {
            Progress.IsIndeterminate = false;
            CancelButton.IsEnabled = false;
            _cts = null;
            UpdateBuildButton();
        }
    }

    private void ShowStep(StepEvent st)
    {
        Progress.IsIndeterminate = false;
        var done = st.Status == "done" ? st.Index : st.Index - 1;
        Progress.Value = st.Total > 0 ? (double)done / st.Total : 0;
        StepText.Text = st.Status switch
        {
            "start" => $"Step {st.Index} of {st.Total}: {st.Step}…",
            "done" => $"Step {st.Index} of {st.Total}: {st.Step} done ({st.ElapsedS} s)",
            _ => $"Step {st.Index} of {st.Total}: {st.Step} failed",
        };
    }

    private void OnCancel(object? s, RoutedEventArgs e)
    {
        CancelButton.IsEnabled = false;
        StepText.Text = "Cancelling…";
        _cts?.Cancel();
    }

    private void OnOpenOut(object? s, RoutedEventArgs e)
    {
        var dir = OutBox.Text ?? "";
        try
        {
            if (OperatingSystem.IsWindows()) Process.Start("explorer.exe", dir);
            else if (OperatingSystem.IsMacOS()) Process.Start("open", dir);
            else Process.Start("xdg-open", dir);
        }
        catch (Exception ex)
        {
            AppendLog("Could not open the folder: " + ex.Message);
        }
    }

    // ------------------------------------------------------------------ log

    private void AppendLog(string line)
    {
        lock (_log)
        {
            _log.Append(line).Append('\n');
            if (_log.Length > MaxLogChars) _log.Remove(0, _log.Length - MaxLogChars);
            _logDirty = true;
        }
    }

    private void FlushLog()
    {
        string text;
        lock (_log)
        {
            if (!_logDirty) return;
            _logDirty = false;
            text = _log.ToString();
        }
        LogBox.Text = text;
        LogBox.CaretIndex = text.Length;
    }
}
