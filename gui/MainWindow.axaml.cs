using System.Diagnostics;
using System.Text;
using System.Text.RegularExpressions;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform.Storage;
using Avalonia.Threading;

namespace NsmbwBuilder;

public partial class MainWindow : Window
{
    private static readonly string[] GameExtensions = [".iso", ".wbfs", ".rvz", ".wia"];
    private static readonly string[] PageKeys = ["st_system", "st_game", "st_nsmbw", "st_newer", "st_summary", "st_build", "st_install"];
    // Page numbers.
    private const int PSystem = 0, PGame = 1, PNsmbw = 2, PNewer = 3, PSummary = 4, PBuild = 5, PInstall = 6;
    private const int MaxLogChars = 300_000;

    // Rough durations of the image's steps in seconds (a first build with 8 jobs), for progress and time left.
    private static readonly Dictionary<string, double> StepWeight = new()
    {
        ["download image"] = 300, ["check game"] = 2, ["unpack game"] = 35, ["newer game"] = 10, ["switch deps"] = 20,
        ["translate"] = 35, ["switch build"] = 700, ["copy to output"] = 5,
    };

    private int _page;
    private int _maxPage;
    private DockerHost? _docker;
    private DockerHost.State? _dockerState;
    private string? _game;
    private GameInfo? _gameInfo;
    private bool _newerOn;
    private bool? _newerChosen;  // the answer on the Newer page, null until asked
    private int _newerStep;      // 0 ask, 1 zip, 2 icon
    private string? _newer;
    private bool _newerOk;
    private string? _iconNsmbw, _iconNewer;
    private CancellationTokenSource? _cts;
    private bool _building, _built;
    private BuildResult? _result;

    private readonly StringBuilder _log = new();
    private bool _logDirty;

    private sealed class StepRow
    {
        public required string Name;
        public required Border Pill;
        public required TextBlock PillText;
        public required TextBlock Time;
        public required TextBlock Title;
        public string Status = "waiting";
        public DateTime? Started;
        public double Seconds;
        public double Fraction;
    }

    private readonly List<StepRow> _steps = [];
    private StepRow? _current;
    private DateTime _buildStart;

    public MainWindow()
    {
        InitializeComponent();
        ImageBox.Text = Program.DefaultImage();
        OutBox.Text = Program.DefaultOut();
        OutBox.TextChanged += (_, _) => UpdateSummary();
        GameDrop.AddHandler(DragDrop.DropEvent, (_, e) => { if (FirstPath(e) is { } p) SetGame(p); });
        NewerDrop.AddHandler(DragDrop.DropEvent, (_, e) => { if (FirstPath(e) is { } p) SetNewer(p); });
        AddHandler(DragDrop.DragOverEvent, (_, e) => e.DragEffects = DragDropEffects.Copy);

        for (var i = 0; i < PageKeys.Length; i++)
        {
            var index = i;
            var tab = new Button { Classes = { "tab" } };
            tab.Click += (_, _) => Go(index);
            Tabs.Children.Add(tab);
        }

        LanguageBox.ItemsSource = L.Languages.Select(l => l.Name).ToArray();
        LanguageBox.SelectedIndex = Array.FindIndex(L.Languages, l => l.Code == L.Current);
        LanguageBox.SelectionChanged += (_, _) =>
        {
            var i = LanguageBox.SelectedIndex;
            if (i >= 0 && L.Languages[i].Code != L.Current) L.Set(L.Languages[i].Code);
        };
        L.Changed += ApplyTexts;

        ShowIcon(NsmbwIcon, null);
        ShowIcon(NewerIcon, null);
        ApplyTexts();
        ShowPage();

        DispatcherTimer.Run(() => { FlushLog(); return true; }, TimeSpan.FromMilliseconds(250));
        DispatcherTimer.Run(() => { Tick(); return true; }, TimeSpan.FromSeconds(1));
        // Docker that is installed but not running yet: look again every few seconds.
        DispatcherTimer.Run(() =>
        {
            if (_dockerState is DockerHost.State.Stopped or DockerHost.State.Missing && !_checkingDocker) _ = CheckDockerAsync();
            return true;
        }, TimeSpan.FromSeconds(6));
        _ = CheckDockerAsync();
        ShowSystem();
        StartCopyWatch();
    }

    /// <summary>For screenshots of every page (--demo): a filled-in state without Docker or files.</summary>
    public void Demo(int page)
    {
        var newerStep = page is >= 30 and <= 32 ? page - 30 : -1;  // 30, 31, 32: the Newer page at its first, second, third step
        var copying = page == 61;  // 61: the install page while copying
        if (copying) page = PInstall;
        if (newerStep >= 0) page = PNewer;
        _dockerState = DockerHost.State.Ready;
        _demoDocker = "29.1.3 (WSL)";
        _game = @"C:\Games\New Super Mario Bros. Wii (USA) (Rev 1).iso";
        _gameInfo = new GameInfo("SMNE01", 1, null);
        _newerOn = true;
        _newerChosen = true;
        _newerStep = newerStep >= 0 ? newerStep : 2;
        _newer = @"C:\Users\me\Downloads\Newer_W_1.30.zip";
        _newerOk = true;
        if (newerStep == 0) { _newerChosen = null; _newerOn = false; }
        _maxPage = PInstall;
        if (page >= PBuild)
        {
            CreateStepRows(true, false);
            _buildStart = DateTime.Now.AddMinutes(-21);
            for (var i = 0; i < _steps.Count; i++)
            {
                var r = _steps[i];
                r.Status = i < 6 ? "done" : i == 6 ? "running" : "waiting";
                r.Seconds = i < 6 ? StepWeight[BaseStep(r.Name)] * 0.9 : 0;
                if (i == 6) { r.Started = DateTime.Now.AddSeconds(-412); r.Fraction = 0.43; _current = r; }
            }
            _building = page == PBuild;
            _built = page == PInstall;
            if (page == PInstall)
            {
                _demoCard = "SWITCH SD (E:)";
                if (copying)
                {
                    _copying = true;
                    _copyMessage = L.T("copy_running", 1210, 3390, "0.4", "1.4");
                    CopyProgress.IsVisible = true;
                    CopyProgress.Value = 0.3;
                }
                _steps.ForEach(r => r.Status = "done");
                _result = new BuildResult(true, null, [], 2135, 0);
            }
            AppendLog("[372/872] Building CXX object CMakeFiles/mkw_base_shared.dir/...");
        }
        ApplyTexts();
        Go(page, force: true);
        UpdateSteps();
    }

    private string? _demoDocker;
    private bool _starting;
    private bool _checkingDocker;

    // ------------------------------------------------------------------ pages

    private void Go(int page, bool force = false)
    {
        if (!force && (page > _maxPage || _building || (page == PBuild && !_building && !_built))) return;
        _page = page;
        ShowPage();
    }

    private void ShowPage()
    {
        var pages = new[] { Page1, Page2, Page3, PageNewer, Page4, Page5, Page6 };
        for (var i = 0; i < pages.Length; i++) pages[i].IsVisible = i == _page;
        for (var i = 0; i < Tabs.Children.Count; i++)
        {
            var tab = (Button)Tabs.Children[i];
            tab.Classes.Set("current", i == _page);
            tab.Classes.Set("done", i < _page);
            tab.IsEnabled = !_building && (i <= _maxPage) && !(i == PBuild && !_built && !_building);
        }
        if (_page == PSummary) UpdateSummary();
        if (_page == PNewer) ShowNewer();
        UpdateNav();
    }

    private bool PageDone(int page) => page switch
    {
        0 => _dockerState == DockerHost.State.Ready,
        1 => _game != null && _gameInfo != null
             && (_gameInfo.Supported || (_gameInfo.GameId == null && _gameInfo.Error is not ("not_disc" or "folder"))),
        PNsmbw => true,
        PNewer => _newerStep switch { 0 => _newerChosen != null, 1 => _newerOk, _ => true },
        PSummary => !string.IsNullOrWhiteSpace(OutBox.Text),
        _ => true,
    };

    private void UpdateNav()
    {
        var failed = _page == PBuild && !_building && !_built;
        BackButton.IsVisible = _page is > PSystem and <= PSummary || failed;
        BackButton.Content = L.T("nav_back");
        NextButton.IsVisible = _page != PInstall;
        NextButton.Content = _page switch
        {
            PSummary => L.T("nav_build"),
            PBuild when _building => L.T("cancel").ToUpperInvariant(),
            _ => L.T("nav_next"),
        };
        NextButton.Classes.Set("primary", !(_page == PBuild && _building));
        NextButton.IsEnabled = _page == PBuild ? _building || _built : PageDone(_page);
        FooterText.Text = _page switch
        {
            0 when _dockerState != DockerHost.State.Ready => L.T("need_docker"),
            1 when !PageDone(1) => L.T("need_game"),
            PNewer when _newerStep == 0 && !PageDone(PNewer) => L.T("need_choice"),
            PNewer when !PageDone(PNewer) => L.T("need_zip"),
            _ => $"v{Program.Version} · " + (_docker != null || _demoDocker != null ? DockerLine() : ""),
        };
    }

    private void OnBack(object? s, RoutedEventArgs e)
    {
        if (_page == PNewer && _newerStep > 0)
        {
            _newerStep--;
            ShowNewer();
            UpdateNav();
            return;
        }
        if (_page == PSummary)
        {
            _newerStep = _newerOn ? 2 : 0;
        }
        if (_page == PBuild)
        {
            Go(PSummary);
            return;
        }
        Go(Math.Max(0, _page - 1));
    }

    private void OnNext(object? s, RoutedEventArgs e)
    {
        if (_page == PBuild)
        {
            if (_building) { _cts?.Cancel(); NextButton.IsEnabled = false; }
            else if (_built) { _page = PInstall; ShowPage(); }
            return;
        }
        if (!PageDone(_page)) return;
        if (_page == PSummary)
        {
            _ = BuildAsync();
            return;
        }
        if (_page == PNewer && _newerOn && _newerStep < 2)
        {
            _newerStep++;
            ShowNewer();
            UpdateNav();
            return;
        }
        _maxPage = Math.Max(_maxPage, _page + 1);
        Go(_page + 1);
    }

    // ------------------------------------------------------------------ texts

    private void ApplyTexts()
    {
        ToolTip.SetTip(LanguageBox, L.T("language"));
        HeaderSub.Text = L.T("header_sub").ToUpperInvariant();
        for (var i = 0; i < Tabs.Children.Count; i++)
            ((Button)Tabs.Children[i]).Content = $"{i + 1:00}  {L.T(PageKeys[i]).ToUpperInvariant()}";
        foreach (var (label, i) in new[] { (P1Label, 0), (P2Label, 1), (P3Label, 2), (PNLabel, 3), (P4Label, 4), (P5Label, 5), (P6Label, 6) })
            label.Text = $"{i + 1:00} / {L.T(PageKeys[i]).ToUpperInvariant()}";

        P1Title.Text = L.T("p1_title");
        P1Sub.Text = L.T("p1_sub");
        DockerRetry.Content = L.T("check_again").ToUpperInvariant();
        DiskTitle.Text = L.T("disk_title");
        MemTitle.Text = L.T("mem_title");

        P2Title.Text = L.T("p2_title");
        P2Sub.Text = L.T("p2_sub");
        GameDropText.Text = L.T("drop_game");
        GameFileButton.Content = L.T("file_btn").ToUpperInvariant();
        GameFolderButton.Content = L.T("folder_btn").ToUpperInvariant();
        FieldId.Text = L.T("field_id").ToUpperInvariant();
        FieldRev.Text = L.T("field_rev").ToUpperInvariant();
        FieldRegion.Text = L.T("field_region").ToUpperInvariant();

        P3Title.Text = L.T("p3n_title");
        P3Sub.Text = L.T("p3n_sub");
        NsmbwDesc.Text = L.T("nsmbw_desc");
        NsmbwPillText.Text = L.T("pill_included");
        PNTitle.Text = L.T("pn_title");
        NewerYesTitle.Text = L.T("pn_yes");
        NewerYesSub.Text = L.T("pn_yes_sub");
        NewerNoTitle.Text = L.T("pn_no");
        NewerNoSub.Text = L.T("pn_no_sub");
        NewerDropText.Text = L.T("newer_drop");
        NewerFileButton.Content = L.T("file_btn").ToUpperInvariant();
        NewerSiteButton.Content = L.T("btn_newerteam").ToUpperInvariant();
        NewerIconSub.Text = L.T("pn_icon_sub");
        foreach (var b in new[] { NsmbwIconButton, NewerIconButton }) b.Content = L.T("btn_icon").ToUpperInvariant();
        foreach (var b in new[] { NsmbwIconReset, NewerIconReset }) b.Content = L.T("btn_icon_reset").ToUpperInvariant();
        IconNote.Text = L.T("icon_any");

        P4Title.Text = L.T("p4_title");
        P4Sub.Text = L.T("p4_sub");
        SumOutLabel.Text = L.T("out_label").ToUpperInvariant();
        OutButton.Content = L.T("folder_btn").ToUpperInvariant();
        SumTreeLabel.Text = L.T("sd_tree").ToUpperInvariant();
        SumTimeLabel.Text = L.T("sum_time").ToUpperInvariant();
        SumDiskLabel.Text = L.T("sum_disk").ToUpperInvariant();
        PreviewLabel.Text = L.T("preview_title").ToUpperInvariant();
        PreviewNote.Text = L.T("preview_note");
        AdvancedBox.Header = L.T("advanced");
        ImageLabel.Text = L.T("image_label").ToUpperInvariant();

        P5Title.Text = L.T(_built ? "p5_done" : "p5_title");
        LogBox.Header = L.T("show_log");

        P6Title.Text = L.T("p6_title");
        P6Sub.Text = L.T("p6_sub");
        OpenOut.Content = L.T("open_out").ToUpperInvariant();
        AgainButton.Content = L.T("again").ToUpperInvariant();

        ShowSystem();
        ShowGame();
        ShowNewer();
        UpdateSummary();
        UpdateSteps();
        ShowInstall();
        UpdateNav();
    }

    private static void SetPill(Border pill, TextBlock text, string key, IBrush color)
    {
        text.Text = L.T(key);
        text.Foreground = color;
        pill.BorderBrush = color;
    }

    private IBrush Res(string key) => (IBrush)Application.Current!.FindResource(key)!;

    // ------------------------------------------------------------------ 1 system

    private string DockerLine() => _demoDocker != null ? $"Docker {_demoDocker}"
        : _docker == null ? "" : _docker.Mode == DockerHost.Kind.Wsl ? $"Docker {_docker.Version} (WSL)" : $"Docker {_docker.Version}";

    private async Task CheckDockerAsync()
    {
        if (_demoDocker != null) return;
        _checkingDocker = true;
        if (_dockerState == null) ShowSystem();
        var (host, state) = await Task.Run(DockerHost.Probe);
        _checkingDocker = false;
        _docker = host;
        _dockerState = state;
        ShowSystem();
        UpdateNav();
        if (state == DockerHost.State.Ready && _page == 0) ShowPage();
    }

    private void OnCheckDocker(object? s, RoutedEventArgs e) => _ = CheckDockerAsync();

    private void OnDockerAction(object? s, RoutedEventArgs e)
    {
        if (_dockerState == DockerHost.State.Stopped && DockerHost.StartDesktop())
        {
            DockerText.Text = L.T("docker_starting");
            return;
        }
        Open(DockerHost.DownloadUrl());
    }

    private void ShowSystem()
    {
        switch (_dockerState)
        {
            case null:
                SetPill(DockerPill, DockerPillText, "pill_checking", Res("Muted"));
                DockerText.Text = L.T("docker_looking");
                DockerAction.IsVisible = false;
                break;
            case DockerHost.State.Ready:
                SetPill(DockerPill, DockerPillText, "pill_ready", Res("Green"));
                DockerText.Text = L.T("docker_ready", DockerLine()) + (DockerHost.IsArmMac ? L.T("docker_arm") : "");
                DockerAction.IsVisible = false;
                break;
            case DockerHost.State.Stopped:
                SetPill(DockerPill, DockerPillText, "pill_stopped", Res("Amber"));
                DockerText.Text = L.T(DockerHost.DesktopApp() != null ? "docker_stopped" : "docker_stopped_linux");
                DockerAction.IsVisible = DockerHost.DesktopApp() != null;
                DockerAction.Content = L.T("btn_start_docker").ToUpperInvariant();
                break;
            default:
                SetPill(DockerPill, DockerPillText, "pill_missing", Res("Red"));
                var hint = OperatingSystem.IsWindows() ? "hint_windows" : OperatingSystem.IsMacOS() ? "hint_mac" : "hint_linux";
                DockerText.Text = L.T("docker_missing") + " " + L.T(hint);
                DockerAction.IsVisible = true;
                DockerAction.Content = L.T("btn_get_docker").ToUpperInvariant();
                break;
        }
        DockerAction.Classes.Set("primary", DockerAction.IsVisible);

        var free = FreeGb(OutBox.Text);
        DiskText.Text = free is { } gb ? L.T("disk_text", gb, DriveName(OutBox.Text)) : L.T("disk_unknown");
        SetPill(DiskPill, DiskPillText, free is null or >= 25 ? "pill_ok" : "pill_low", free is null or >= 25 ? Res("Green") : Res("Amber"));
        var mem = GC.GetGCMemoryInfo().TotalAvailableMemoryBytes / (1024.0 * 1024 * 1024);
        MemText.Text = L.T("mem_text", Math.Round(mem));
        SetPill(MemPill, MemPillText, mem >= 7.5 ? "pill_ok" : "pill_low", mem >= 7.5 ? Res("Green") : Res("Amber"));
    }

    private static long? FreeGb(string? dir)
    {
        try
        {
            var root = Path.GetPathRoot(Path.GetFullPath(string.IsNullOrWhiteSpace(dir) ? Program.DefaultOut() : dir));
            return root == null ? null : new DriveInfo(root).AvailableFreeSpace / (1024L * 1024 * 1024);
        }
        catch (Exception)
        {
            return null;
        }
    }

    private static string DriveName(string? dir)
    {
        try
        {
            return Path.GetPathRoot(Path.GetFullPath(string.IsNullOrWhiteSpace(dir) ? Program.DefaultOut() : dir)) ?? "";
        }
        catch (Exception)
        {
            return "";
        }
    }

    // ------------------------------------------------------------------ 2 game

    private static string? FirstPath(DragEventArgs e) =>
        e.Data.GetFiles()?.Select(f => f.TryGetLocalPath()).FirstOrDefault(p => p != null);

    private void SetGame(string path)
    {
        if (!Directory.Exists(path) && !GameExtensions.Contains(Path.GetExtension(path).ToLowerInvariant()))
        {
            _game = path;
            _gameInfo = new GameInfo(null, null, "not_disc");
        }
        else
        {
            _game = path;
            _gameInfo = GameInfo.Read(path);
        }
        ShowGame();
        UpdateNav();
    }

    private void ShowGame()
    {
        GameResult.IsVisible = _game != null;
        GameDrop.IsVisible = _game == null;
        if (_game == null || _gameInfo == null) return;
        GamePath.Text = _game;
        GameId.Text = _gameInfo.GameId ?? "—";
        GameRev.Text = _gameInfo.Revision?.ToString() ?? "—";
        GameRegion.Text = _gameInfo.GameId != null ? _gameInfo.Region : "—";
        if (_gameInfo.Supported)
        {
            GameName.Text = "New Super Mario Bros. Wii";
            SetPill(GamePill, GamePillText, "pill_supported", Res("Green"));
        }
        else if (_gameInfo.GameId != null)
        {
            GameName.Text = _gameInfo.GameId.StartsWith("SMN")
                ? L.T("game_wrong", _gameInfo.GameId, _gameInfo.Revision ?? 0)
                : L.T("game_other", _gameInfo.GameId);
            SetPill(GamePill, GamePillText, "pill_unsupported", Res("Red"));
        }
        else
        {
            GameName.Text = L.T(_gameInfo.Error switch { "not_disc" => "game_not_disc", "folder" => "game_folder_bad", _ => "game_unknown" });
            var soft = _gameInfo.Error is not ("not_disc" or "folder");
            SetPill(GamePill, GamePillText, soft ? "pill_unchecked" : "pill_unsupported", soft ? Res("Amber") : Res("Red"));
        }
    }

    private void OnRemoveGame(object? s, RoutedEventArgs e)
    {
        _game = null;
        _gameInfo = null;
        ShowGame();
        UpdateNav();
    }

    private async void OnPickGame(object? s, RoutedEventArgs e)
    {
        if (await PickFile(L.T("disc_label"), GameExtensions.Select(x => "*" + x).ToArray()) is { } p) SetGame(p);
    }

    private async void OnPickGameFolder(object? s, RoutedEventArgs e)
    {
        if (await PickFolder(L.T("pick_game_folder")) is { } p) SetGame(p);
    }

    // ------------------------------------------------------------------ 3 programs

    private void OnNewerYes(object? s, RoutedEventArgs e)
    {
        _newerChosen = true;
        _newerOn = true;
        _newerStep = 1;
        ShowNewer();
        UpdateSummary();
        UpdateNav();
    }

    private void OnNewerNo(object? s, RoutedEventArgs e)
    {
        _newerChosen = false;
        _newerOn = false;
        _newerStep = 0;
        ShowNewer();
        UpdateSummary();
        _maxPage = Math.Max(_maxPage, PSummary);
        Go(PSummary);
    }

    private void OnNewerSite(object? s, RoutedEventArgs e) => Open("https://newerteam.com/wii/");

    private void OnRemoveNewer(object? s, RoutedEventArgs e)
    {
        _newer = null;
        _newerOk = false;
        ShowNewer();
        UpdateNav();
    }

    private void SetNewer(string path)
    {
        _newer = path;
        _newerOk = NewerZip.IsNewer130(path);
        ShowNewer();
        UpdateNav();
    }

    private void ShowNewer()
    {
        if (PNLabel == null) return;
        PNSub.Text = L.T(_newerStep switch { 0 => "pn_sub", 1 => "pn_zip_sub", _ => "pn_icon_hint" });
        PNLabel.Text = $"04 / {L.T("st_newer").ToUpperInvariant()}" + (_newerOn || _newerStep > 0 ? $" · {L.T("substep", _newerStep + 1, 3)}" : "");
        NewerAsk.IsVisible = _newerStep == 0;
        NewerYes.Classes.Set("choice", true);
        NewerNo.Classes.Set("choice", true);
        NewerYes.Classes.Set("chosen", _newerChosen == true);
        NewerNo.Classes.Set("chosen", _newerChosen == false);
        NewerZipStep.IsVisible = _newerStep == 1;
        NewerDrop.IsVisible = _newer == null;
        NewerResult.IsVisible = _newer != null;
        if (_newer != null)
        {
            NewerResultName.Text = _newerOk ? "Newer Super Mario Bros. Wii 1.30" : L.T("newer_zip_bad");
            NewerPath.Text = _newer;
            SetPill(NewerPill, NewerPillText, _newerOk ? "pill_ready" : "pill_wrong_zip", _newerOk ? Res("Green") : Res("Red"));
        }
        NewerIconStep.IsVisible = _newerStep == 2;
    }

    private async void OnPickNewer(object? s, RoutedEventArgs e)
    {
        if (await PickFile("Newer_W_1.30.zip", "*.zip") is { } p) SetNewer(p);
    }

    private async void OnPickIconNsmbw(object? s, RoutedEventArgs e) => _iconNsmbw = await PickIcon("nsmbw") ?? _iconNsmbw;
    private async void OnPickIconNewer(object? s, RoutedEventArgs e) => _iconNewer = await PickIcon("newer") ?? _iconNewer;

    private void OnResetIconNsmbw(object? s, RoutedEventArgs e) { _iconNsmbw = null; ShowIcon(NsmbwIcon, null); }
    private void OnResetIconNewer(object? s, RoutedEventArgs e) { _iconNewer = null; ShowIcon(NewerIcon, null); }

    private async Task<string?> PickIcon(string which)
    {
        var src = await PickFile(L.T("btn_icon"), "*.jpg", "*.jpeg", "*.png", "*.webp", "*.bmp");
        if (src == null) return null;
        var made = IconTool.MakeIcon(src, which);
        if (made == null) { AppendLog(L.T("icon_bad", src)); return null; }
        ShowIcon(which == "nsmbw" ? NsmbwIcon : NewerIcon, made);
        return made;
    }

    private static void ShowIcon(Image image, string? path)
    {
        image.Source = path != null ? new Bitmap(path) : null;
        if (image.Parent?.Parent is Border b) b.Background = new SolidColorBrush(Color.Parse(path == null ? "#C9D2DC" : "#16181B"));
    }

    // ------------------------------------------------------------------ 4 summary

    private async void OnPickOut(object? s, RoutedEventArgs e)
    {
        if (await PickFolder(L.T("out_label")) is { } p) OutBox.Text = p;
    }

    private void UpdateSummary()
    {
        if (SdTree == null) return;
        var sb = new StringBuilder();
        sb.AppendLine("switch/");
        sb.AppendLine("├─ nsmbw/");
        sb.AppendLine("│  ├─ nsmbw.nro            ~110 MB");
        sb.AppendLine("│  ├─ game/                ~340 MB");
        if (_newerOn) sb.AppendLine("│  ├─ game-newer/          ~910 MB");
        sb.AppendLine("│  └─ wii_bootstrap/ …");
        if (_newerOn)
        {
            sb.AppendLine("└─ newer/");
            sb.Append("   └─ newer.nro            ~120 MB");
        }
        SdTree.Text = sb.ToString().TrimEnd();
        SumTime.Text = L.T("sum_time_text", _newerOn ? 25 : 14);
        SumTimeAgain.Text = L.T("sum_time_again");
        SumDisk.Text = L.T("sum_disk_text", _newerOn ? "1.5" : "0.5", 20);

        PreviewTiles.Children.Clear();
        PreviewTiles.Children.Add(Tile(_iconNsmbw, "NSMBW for N…"));
        if (_newerOn) PreviewTiles.Children.Add(Tile(_iconNewer, "Newer SMBW…"));
        UpdateNav();
    }

    private static Control Tile(string? icon, string title)
    {
        var img = new Border
        {
            Width = 110, Height = 110,
            Background = new SolidColorBrush(Color.Parse("#C9D2DC")),
            Child = icon != null
                ? new Image { Source = new Bitmap(icon), Stretch = Stretch.UniformToFill }
                : new TextBlock { Text = "?", FontSize = 40, FontWeight = FontWeight.Bold, Foreground = new SolidColorBrush(Color.Parse("#4A5260")),
                    HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center },
        };
        return new Border
        {
            Background = Brushes.White, Padding = new Thickness(5),
            Child = new StackPanel
            {
                Spacing = 4,
                Children =
                {
                    new TextBlock { Text = title, Foreground = new SolidColorBrush(Color.Parse("#2B2B2B")), FontSize = 12 },
                    img,
                },
            },
        };
    }

    // ------------------------------------------------------------------ 5 build

    private static string BaseStep(string name)
    {
        foreach (var k in new[] { "translate", "switch build" }) if (name.StartsWith(k)) return k;
        return name;
    }

    private void CreateStepRows(bool newer, bool download)
    {
        _steps.Clear();
        StepRows.Children.Clear();
        var names = new List<string>();
        if (download) names.Add("download image");
        names.AddRange(["check game", "unpack game"]);
        if (newer) names.Add("newer game");
        names.Add("switch deps");
        names.AddRange(["translate nsmbw", "switch build nsmbw"]);
        if (newer) names.AddRange(["translate newer", "switch build newer"]);
        names.Add("copy to output");
        var colors = new[] { "Blue", "Red", "Amber", "Green", "Purple" };
        for (var i = 0; i < names.Count; i++)
        {
            var pillText = new TextBlock();
            var pill = new Border { Classes = { "pill" }, Child = pillText };
            var time = new TextBlock { Classes = { "mono" }, Foreground = Res("Muted"), MinWidth = 70, TextAlignment = TextAlignment.Right,
                VerticalAlignment = VerticalAlignment.Center };
            var title = new TextBlock { FontSize = 14, VerticalAlignment = VerticalAlignment.Center };
            var badge = new Border { Classes = { "badge" }, Background = Res(colors[i % colors.Length]), Margin = new Thickness(0, 0, 14, 0),
                VerticalAlignment = VerticalAlignment.Center, Child = new TextBlock { Text = $"{i + 1:00}" } };
            var row = new Border
            {
                Classes = { "cell" }, Padding = new Thickness(14, 10), Margin = new Thickness(0, 0, 0, -1),
                Child = new DockPanel
                {
                    Children = { badge, time, pill, title },
                },
            };
            DockPanel.SetDock(badge, Dock.Left);
            DockPanel.SetDock(time, Dock.Right);
            DockPanel.SetDock(pill, Dock.Right);
            pill.Margin = new Thickness(12, 0, 12, 0);
            StepRows.Children.Add(row);
            _steps.Add(new StepRow { Name = names[i], Pill = pill, PillText = pillText, Time = time, Title = title });
        }
    }

    private async Task BuildAsync()
    {
        // One build at a time: the button can be pressed again while the image is looked up.
        if (_docker == null || _game == null || _building || _starting) return;
        _starting = true;
        NextButton.IsEnabled = false;
        var outDir = OutBox.Text!.Trim();
        foreach (var f in new[] { _game, _newerOn ? _newer : null, _iconNsmbw, _newerOn ? _iconNewer : null })
        {
            if (f != null && !File.Exists(f) && !Directory.Exists(f))
            {
                AppendLog(L.T("missing_file", f));
                FooterText.Text = L.T("missing_file", f).ToUpperInvariant();
                _starting = false;
                UpdateNav();
                return;
            }
        }
        var image = (ImageBox.Text ?? "").Trim();
        var runner = new BuildRunner(_docker);
        var hasImage = await Task.Run(() => runner.HasImage(image));
        CreateStepRows(_newerOn, !hasImage);
        _building = true;
        _starting = false;
        _built = false;
        _result = null;
        _buildStart = DateTime.Now;
        _cts = new CancellationTokenSource();
        _maxPage = PBuild;
        _page = PBuild;
        ApplyTexts();
        ShowPage();

        runner.Log += line =>
        {
            AppendLog(line);
            var m = Regex.Match(line, @"^\[(\d+)/(\d+)\]");
            if (m.Success && _current != null)
            {
                var f = double.Parse(m.Groups[1].Value) / double.Parse(m.Groups[2].Value);
                Dispatcher.UIThread.Post(() => { if (_current != null) _current.Fraction = f; });
            }
        };
        runner.Step += st => Dispatcher.UIThread.Post(() => OnStep(st));
        try
        {
            if (!hasImage)
            {
                Start("download image");
                if (!await runner.PullAsync(image, _cts.Token))
                {
                    Fail();
                    return;
                }
                Finish("download image");
            }
            var req = new BuildRequest(_game, _newerOn ? _newer : null, _iconNsmbw, _newerOn ? _iconNewer : null, outDir, image);
            _result = await Task.Run(() => runner.BuildAsync(req, _cts.Token));
            if (_result.Ok)
            {
                _steps.ForEach(r => { if (r.Status != "done") r.Status = "done"; });
                _built = true;
            }
            else
            {
                Fail();
            }
        }
        catch (Exception ex)
        {
            AppendLog(L.T("error", ex.Message));
            Fail();
        }
        finally
        {
            _building = false;
            _current = null;
            _cts = null;
            _maxPage = _built ? PInstall : PSummary;
            ApplyTexts();
            ShowPage();
            if (_built) { _page = PInstall; ShowPage(); }
        }
    }

    private void OnStep(StepEvent st)
    {
        if (st.Status == "start") Start(st.Step);
        else if (st.Status == "done") Finish(st.Step);
        else Fail();
    }

    private void Start(string name)
    {
        var row = _steps.FirstOrDefault(r => r.Name == name);
        if (row == null) return;
        row.Status = "running";
        row.Started = DateTime.Now;
        row.Fraction = 0;
        _current = row;
        UpdateSteps();
    }

    private void Finish(string name)
    {
        var row = _steps.FirstOrDefault(r => r.Name == name);
        if (row == null) return;
        row.Status = "done";
        row.Seconds = row.Started is { } t ? (DateTime.Now - t).TotalSeconds : 0;
        row.Fraction = 1;
        if (_current == row) _current = null;
        UpdateSteps();
    }

    private void Fail()
    {
        if (_current != null) _current.Status = "failed";
        else if (_steps.FirstOrDefault(r => r.Status == "running") is { } r) r.Status = "failed";
        UpdateSteps();
    }

    private void Tick()
    {
        if (_building) UpdateSteps();
    }

    private void UpdateSteps()
    {
        if (_steps.Count == 0) return;
        double total = 0, done = 0;
        foreach (var r in _steps)
        {
            var w = StepWeight[BaseStep(r.Name)];
            total += w;
            if (r.Status == "done") done += w;
            else if (r.Status == "running") done += w * Math.Min(r.Fraction, 0.98);

            r.Title.Text = StepTitle(r.Name);
            r.Title.Foreground = r.Status == "waiting" ? Res("Muted") : Res("Text");
            switch (r.Status)
            {
                case "done":
                    SetPill(r.Pill, r.PillText, "pill_done", Res("Green"));
                    r.Time.Text = Clock(r.Seconds);
                    break;
                case "running":
                    SetPill(r.Pill, r.PillText, "pill_running", Res("Purple"));
                    if (r.Fraction > 0) r.PillText.Text += $" · {r.Fraction * 100:0}%";
                    r.Time.Text = r.Started is { } t ? Clock((DateTime.Now - t).TotalSeconds) : "";
                    break;
                case "failed":
                    SetPill(r.Pill, r.PillText, "pill_failed", Res("Red"));
                    r.Time.Text = "";
                    break;
                default:
                    SetPill(r.Pill, r.PillText, "pill_waiting", Res("Faint"));
                    r.Time.Text = "";
                    break;
            }
        }
        var frac = total > 0 ? done / total : 0;
        if (_built) frac = 1;
        Progress.Value = frac;
        var elapsed = (_built && _result != null ? TimeSpan.FromSeconds(_result.ElapsedS) : DateTime.Now - _buildStart).TotalSeconds;
        BuildClock.Text = Clock(elapsed);
        var left = (total - done) / 60.0;
        BuildOverall.Text = _built ? L.T("build_done_line", Clock(elapsed))
            : _building ? L.T("build_overall", Math.Round(frac * 100), Math.Max(1, Math.Round(left)))
            : _steps.Any(r => r.Status == "failed") ? L.T("build_failed_line") : "";
        BuildNow.Text = _built ? L.T("p5_done")
            : _current != null ? StepTitle(_current.Name)
            : _steps.Any(r => r.Status == "failed") ? L.T("p5_failed") : L.T("preparing");
        P5Title.Text = L.T(_built ? "p5_done" : _steps.Any(r => r.Status == "failed") ? "p5_failed" : "p5_title");
        UpdateNav();
    }

    private static string StepTitle(string name)
    {
        var t = name == "download image" ? L.T("s_download image") : L.Step(name);
        return t.Length > 0 ? char.ToUpper(t[0]) + t[1..] : t;
    }

    private static string Clock(double seconds)
    {
        var t = TimeSpan.FromSeconds(Math.Max(0, seconds));
        return t.TotalHours >= 1 ? t.ToString(@"h\:mm\:ss") : t.ToString(@"m\:ss");
    }

    // ------------------------------------------------------------------ 6 install

    private void ShowInstall()
    {
        if (InstallSteps == null) return;
        var program = _newerOn ? "NSMBW / Newer SMBW" : "NSMBW";
        // By hand: what the animation shows, then the warning (deleting the folder first loses the saves).
        Steps(ManualSteps, [L.T("inst1"), L.T("inst2")], ["Blue", "Red"]);
        ManualSteps.Children.Add(new Border
        {
            Classes = { "cell" }, BorderBrush = Res("Amber"), Margin = new Thickness(0, 12, 0, 0),
            Child = new StackPanel
            {
                Spacing = 6,
                Children =
                {
                    new TextBlock { Text = "⚠ " + L.T("inst_keep_title"), Classes = { "label" }, Foreground = Res("Amber") },
                    new TextBlock { Text = L.T("inst_keep"), TextWrapping = TextWrapping.Wrap, FontSize = 14 },
                },
            },
        });
        Steps(InstallSteps, [L.T("inst3", program), L.T("inst4")], ["Green", "Purple"]);
        ShowCopy();
    }

    private void Steps(StackPanel panel, string[] texts, string[] colors)
    {
        panel.Children.Clear();
        for (var i = 0; i < texts.Length; i++)
        {
            var badge = new Border { Classes = { "badge" }, Background = Res(colors[i]), Margin = new Thickness(0, 0, 14, 0),
                VerticalAlignment = VerticalAlignment.Top, Child = new TextBlock { Text = $"{i + 1:00}" } };
            DockPanel.SetDock(badge, Dock.Left);
            panel.Children.Add(new Border
            {
                Classes = { "cell" }, Margin = new Thickness(0, 0, 0, -1),
                Child = new DockPanel { Children = { badge, new TextBlock { Text = texts[i], TextWrapping = TextWrapping.Wrap, FontSize = 14 } } },
            });
        }
    }

    private void OnOpenOut(object? s, RoutedEventArgs e) => Open(OutBox.Text ?? "");

    private void OnAgain(object? s, RoutedEventArgs e)
    {
        _built = false;
        _copied = false;  // a new build goes onto the card again
        _copyMessage = null;
        CopyProgress.IsVisible = false;
        _steps.Clear();
        StepRows.Children.Clear();
        _maxPage = PSummary;
        Go(PGame);
    }

    // ------------------------------------------------------------------ helpers

    private void Open(string target)
    {
        try
        {
            if (OperatingSystem.IsWindows()) Process.Start(new ProcessStartInfo(target) { UseShellExecute = true });
            else if (OperatingSystem.IsMacOS()) Process.Start("open", target);
            else Process.Start("xdg-open", target);
        }
        catch (Exception ex)
        {
            AppendLog(L.T("open_failed", ex.Message));
        }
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
        LogText.Text = text;
        LogText.CaretIndex = text.Length;
    }
}
