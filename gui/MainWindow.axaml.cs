using System.Diagnostics;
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
    private bool _dockerChecking = true;
    private string? _game, _newer, _iconNsmbw, _iconNewer;
    private CancellationTokenSource? _cts;
    private readonly StringBuilder _log = new();
    private bool _logDirty;
    // The status line under the progress bar, as a function so that it follows a language change.
    private Func<string> _status = () => " ";

    public MainWindow()
    {
        InitializeComponent();
        ImageBox.Text = Program.DefaultImage();
        OutBox.Text = Program.DefaultOut();
        GameDrop.AddHandler(DragDrop.DropEvent, OnDropGame);
        NewerDrop.AddHandler(DragDrop.DropEvent, OnDropNewer);
        AddHandler(DragDrop.DragOverEvent, (_, e) => e.DragEffects = DragDropEffects.Copy);

        LanguageBox.ItemsSource = L.Languages.Select(l => l.Name).ToArray();
        LanguageBox.SelectedIndex = Array.FindIndex(L.Languages, l => l.Code == L.Current);
        LanguageBox.SelectionChanged += (_, _) =>
        {
            var i = LanguageBox.SelectedIndex;
            if (i >= 0 && L.Languages[i].Code != L.Current) L.Set(L.Languages[i].Code);
        };
        L.Changed += ApplyTexts;
        ApplyTexts();

        DispatcherTimer.Run(() => { FlushLog(); return true; }, TimeSpan.FromMilliseconds(250));
        _ = CheckDockerAsync();
    }

    // ------------------------------------------------------------------ texts

    private void ApplyTexts()
    {
        ToolTip.SetTip(LanguageBox, L.T("language"));
        IntroText.Text = L.T("intro");
        DockerRetry.Content = L.T("check_again");
        DiscLabel.Text = L.T("disc_label");
        GameFileButton.Content = L.T("file_btn");
        GameFolderButton.Content = L.T("folder_btn");
        NewerLabel.Text = L.T("newer_label");
        NewerFileButton.Content = L.T("file_btn");
        IconsLabel.Text = L.T("icons_label");
        IconHint.Text = L.T("icon_hint");
        OutLabel.Text = L.T("out_label");
        OutButton.Content = L.T("folder_btn");
        AdvancedBox.Header = L.T("advanced");
        ImageLabel.Text = L.T("image_label");
        BuildButton.Content = L.T("build");
        CancelButton.Content = L.T("cancel");
        OpenOut.Content = L.T("open_out");
        ShowGame();
        ShowNewer();
        ShowIcons();
        ShowDocker();
        StepText.Text = _status();
    }

    private void SetStatus(Func<string> status)
    {
        _status = status;
        StepText.Text = status();
    }

    private void ShowGame()
    {
        GameText.Text = _game ?? L.T("disc_drop");
        GameText.Opacity = _game == null ? 0.8 : 1;
    }

    private void ShowNewer()
    {
        NewerText.Text = _newer ?? L.T("newer_drop");
        NewerText.Opacity = _newer == null ? 0.8 : 1;
    }

    private void ShowIcons()
    {
        IconNsmbwButton.Content = _iconNsmbw == null ? L.T("icon_nsmbw") : "nsmbw: " + Path.GetFileName(_iconNsmbw);
        IconNewerButton.Content = _iconNewer == null ? L.T("icon_newer") : "newer: " + Path.GetFileName(_iconNewer);
    }

    private void ShowDocker()
    {
        if (_dockerChecking)
        {
            DockerText.Text = L.T("docker_looking");
            return;
        }
        if (_docker is null)
        {
            var hint = OperatingSystem.IsWindows() ? "hint_windows" : OperatingSystem.IsMacOS() ? "hint_mac" : "hint_linux";
            DockerText.Text = L.T("docker_missing") + " " + L.T(hint);
            return;
        }
        DockerText.Text = L.T(_docker.Mode == DockerHost.Kind.Wsl ? "docker_found_wsl" : "docker_found", _docker.Version)
                          + (DockerHost.IsArmMac ? L.T("docker_arm") : "");
    }

    // ------------------------------------------------------------------ Docker

    private async Task CheckDockerAsync()
    {
        _dockerChecking = true;
        ShowDocker();
        DockerRetry.IsEnabled = false;
        _docker = await Task.Run(DockerHost.Detect);
        _dockerChecking = false;
        DockerRetry.IsEnabled = true;
        ShowDocker();
        UpdateBuildButton();
    }

    private void OnCheckDocker(object? s, RoutedEventArgs e) => _ = CheckDockerAsync();

    // ------------------------------------------------------------------ inputs

    private void SetGame(string path)
    {
        var isFolder = Directory.Exists(path);
        if (!isFolder && !GameExtensions.Contains(Path.GetExtension(path).ToLowerInvariant()))
        {
            AppendLog(L.T("not_disc", path));
            return;
        }
        _game = path;
        ShowGame();
        UpdateBuildButton();
    }

    private void SetNewer(string? path)
    {
        if (path != null && !Directory.Exists(path) && !path.EndsWith(".zip", StringComparison.OrdinalIgnoreCase))
        {
            AppendLog(L.T("not_zip", path));
            return;
        }
        _newer = path;
        ShowNewer();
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
        if (await PickFile(L.T("disc_label"), GameExtensions.Select(x => "*" + x).ToArray()) is { } p) SetGame(p);
    }

    private async void OnPickGameFolder(object? s, RoutedEventArgs e)
    {
        if (await PickFolder(L.T("pick_game_folder")) is { } p) SetGame(p);
    }

    private async void OnPickNewer(object? s, RoutedEventArgs e)
    {
        if (await PickFile("Newer_W_1.30.zip", "*.zip") is { } p) SetNewer(p);
    }

    private void OnClearNewer(object? s, RoutedEventArgs e) => SetNewer(null);

    private async void OnPickIconNsmbw(object? s, RoutedEventArgs e)
    {
        _iconNsmbw = await PickFile(L.T("icon_hint"), "*.jpg", "*.jpeg");
        ShowIcons();
    }

    private async void OnPickIconNewer(object? s, RoutedEventArgs e)
    {
        _iconNewer = await PickFile(L.T("icon_hint"), "*.jpg", "*.jpeg");
        ShowIcons();
    }

    private async void OnPickOut(object? s, RoutedEventArgs e)
    {
        if (await PickFolder(L.T("out_label")) is { } p) OutBox.Text = p;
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
            AppendLog(L.T("choose_out"));
            return;
        }
        var image = (ImageBox.Text ?? "").Trim();
        _cts = new CancellationTokenSource();
        UpdateBuildButton();
        CancelButton.IsEnabled = true;
        OpenOut.IsVisible = false;
        Progress.IsIndeterminate = true;
        SetStatus(() => L.T("preparing"));
        var runner = new BuildRunner(_docker);
        runner.Log += AppendLog;
        runner.Step += st => Dispatcher.UIThread.Post(() => ShowStep(st));
        try
        {
            if (!await Task.Run(() => runner.HasImage(image)))
            {
                SetStatus(() => L.T("downloading"));
                if (!await runner.PullAsync(image, _cts.Token))
                {
                    SetStatus(() => L.T("download_failed"));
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
                SetStatus(() => L.T("done", mins));
                foreach (var n in result.Nros)
                    AppendLog($"{n.Variant}: {n.Path} ({n.SizeBytes / 1048576} MiB, SHA-256 {n.Sha256[..16]}…)");
                OpenOut.IsVisible = true;
            }
            else if (_cts.IsCancellationRequested)
            {
                SetStatus(() => L.T("cancelled"));
            }
            else
            {
                var code = result.ExitCode;
                SetStatus(() => L.T("failed", code));
            }
        }
        catch (Exception ex)
        {
            SetStatus(() => L.T("error", ex.Message));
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
        SetStatus(() => st.Status switch
        {
            "start" => L.T("step_start", st.Index, st.Total, L.Step(st.Step)),
            "done" => L.T("step_done", st.Index, st.Total, L.Step(st.Step), st.ElapsedS),
            _ => L.T("step_failed", st.Index, st.Total, L.Step(st.Step)),
        });
    }

    private void OnCancel(object? s, RoutedEventArgs e)
    {
        CancelButton.IsEnabled = false;
        SetStatus(() => L.T("cancelling"));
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
            AppendLog(L.T("open_failed", ex.Message));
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
