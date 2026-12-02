using Avalonia;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;

namespace NsmbwBuilder;

/// <summary>
/// The install page copies the build by itself: onto an SD card in this computer, or over USB to the
/// Switch when DBI's MTP responder runs (Windows). Copying by hand stays as the fallback below it.
/// </summary>
public partial class MainWindow
{
    private List<Copier.SdCard> _cards = [];
    private Copier.Mtp? _mtp;
    private bool _looking, _copying, _copied;
    private CancellationTokenSource? _copyCts;
    private string? _copyMessage;
    private IBrush? _copyMessageColor;
    private string? _demoCard;

    private void StartCopyWatch()
    {
        // Look for cards and the Switch every few seconds while the install page is open.
        DispatcherTimer.Run(() =>
        {
            // Once the build is on the card the search stops: unplugging afterwards is expected, not a new wait.
            if (_page == PInstall && !_copying && !_copied && !_looking && _demoCard == null) _ = LookForTargetsAsync();
            return true;
        }, TimeSpan.FromSeconds(3));
    }

    private async Task LookForTargetsAsync()
    {
        _looking = true;
        var mtp = _mtp;
        var (cards, found) = await Task.Run(() =>
        {
            var c = Copier.SdCard.Find();
            var m = mtp != null && mtp.StillThere() ? mtp : Copier.Mtp.Find();
            return (c, m);
        });
        if (mtp != null && found != mtp) mtp.Dispose();
        _mtp = found;
        _looking = false;
        var changed = cards.Select(c => c.Root).SequenceEqual(_cards.Select(c => c.Root)) == false;
        _cards = cards;
        if (changed || (found == null) != (mtp == null)) ShowCopy();
    }

    private void ShowCopy()
    {
        if (CopyTargets == null) return;
        CopyTitle.Text = L.T("copy_title");
        CopyHint.Text = L.T(OperatingSystem.IsWindows() ? "copy_hint_win" : "copy_hint");
        CopyTargets.Children.Clear();
        CopyTargets.IsVisible = !_copied;
        List<string> names = _demoCard != null ? [_demoCard] : _cards.Select(c => c.Name).ToList();
        for (var i = 0; i < names.Count; i++)
        {
            var card = i < _cards.Count ? _cards[i] : null;
            var b = new Button { Classes = { "primary" }, Content = L.T("copy_to_sd", names[i]).ToUpperInvariant(), IsEnabled = !_copying };
            b.Click += (_, _) => { if (card != null) _ = CopyAsync(card); };
            CopyTargets.Children.Add(b);
        }
        if (_mtp != null)
        {
            var b = new Button { Classes = { "primary" }, Content = L.T("copy_to_switch", _mtp.Name).ToUpperInvariant(), IsEnabled = !_copying };
            b.Click += (_, _) => { if (_mtp != null) _ = CopyAsync(_mtp); };
            CopyTargets.Children.Add(b);
        }
        var none = CopyTargets.Children.Count == 0;
        CopyWaiting.IsVisible = none && !_copying && !_copied;
        CopyWaitingText.Text = L.T("copy_waiting");
        CopyCancel.IsVisible = _copying;
        CopyCancel.Content = L.T("copy_stop").ToUpperInvariant();
        CopyStatus.IsVisible = _copyMessage != null;
        CopyStatus.Text = _copyMessage ?? "";
        CopyStatus.Foreground = _copyMessageColor ?? Res("Text");
        ManualBox.Header = L.T("copy_manual");
        ThenLabel.Text = L.T("copy_then");
        AgainButton.IsEnabled = !_copying;
    }

    private async Task CopyAsync(Copier.ITarget target)
    {
        if (_copying) return;
        var plan = Copier.Plan(OutBox.Text ?? "");
        if (plan.Count == 0)
        {
            SetCopyMessage(L.T("copy_nothing", Path.Combine(OutBox.Text ?? "", "switch")), "Red");
            return;
        }
        _copying = true;
        _copyCts = new CancellationTokenSource();
        CopyProgress.IsVisible = true;
        CopyProgress.Value = 0;
        SetCopyMessage(L.T("copy_preparing"), "Muted");
        var ct = _copyCts.Token;
        var start = DateTime.Now;
        try
        {
            var result = await Task.Run(() => Copier.Run(plan, target, p => Dispatcher.UIThread.Post(() =>
            {
                CopyProgress.Value = p.TotalBytes > 0 ? (double)p.Bytes / p.TotalBytes : (double)p.Done / Math.Max(1, p.Total);
                _copyMessage = L.T("copy_running", p.Done, p.Total, Copier.Gb(p.Bytes), Copier.Gb(p.TotalBytes));
                CopyStatus.Text = _copyMessage;
            }), ct), ct);
            CopyProgress.Value = 1;
            AppendLog($"copy to {target.Name}: {result.Copied} copied, {result.Skipped} unchanged, {Copier.Gb(result.Bytes)} GB in {(DateTime.Now - start).TotalSeconds:0} s");
            _copied = true;
            // Let go of the Switch, so DBI can be closed.
            _mtp?.Dispose();
            _mtp = null;
            SetCopyMessage(L.T("copy_done", target.Name, result.Copied, result.Skipped), "Green");
        }
        catch (OperationCanceledException)
        {
            SetCopyMessage(L.T("copy_stopped"), "Amber");
        }
        catch (Exception ex)
        {
            AppendLog($"copy to {target.Name} failed: {ex}");
            SetCopyMessage(L.T("copy_failed", ex.Message), "Red");
            // The Switch may have gone away; look again.
            if (target == _mtp) { _mtp.Dispose(); _mtp = null; }
        }
        finally
        {
            _copying = false;
            _copyCts = null;
            ShowCopy();
        }
    }

    private void SetCopyMessage(string text, string color)
    {
        _copyMessage = text;
        _copyMessageColor = Res(color);
        ShowCopy();
    }

    private void OnCopyCancel(object? s, RoutedEventArgs e) => _copyCts?.Cancel();
}
