using System.Diagnostics;
using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Threading;

namespace NsmbwBuilder;

/// <summary>
/// A drawn, looping scene for the install page: the switch folder is dragged from the output folder to the
/// top level of the SD card, merged with the one already there, and the result shows what is new and what
/// stays (the saves). Drawn instead of a GIF so it is sharp and its labels follow the language.
/// Time runs from 0 to Loop seconds; set Time directly to render single frames (--anim-frames).
/// </summary>
public sealed class InstallAnimation : Control
{
    public const double Loop = 10.0;
    public const double W = 880, H = 300;

    private readonly Stopwatch _clock = Stopwatch.StartNew();
    private DispatcherTimer? _timer;

    /// <summary>When set, the scene shows this moment instead of running with the clock.</summary>
    public double? Time { get; set; }

    public InstallAnimation()
    {
        Width = W;
        Height = H;
        HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Left;
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        _timer = new DispatcherTimer(TimeSpan.FromMilliseconds(33), DispatcherPriority.Render, (_, _) => InvalidateVisual());
        _timer.Start();
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        _timer?.Stop();
        base.OnDetachedFromVisualTree(e);
    }

    // ------------------------------------------------------------------ drawing helpers

    private static readonly IBrush Bg = Brush("#111214"), Cell = Brush("#16181B"), Line = Brush("#2A2D32"),
        Text = Brush("#ECECEE"), Muted = Brush("#8C9098"), Faint = Brush("#5C6068"), Green = Brush("#3DD68C"),
        Amber = Brush("#F5A524"), Blue = Brush("#4C8DF6"), Purple = Brush("#8E6CEF"), Folder = Brush("#E8B84A"),
        FolderDark = Brush("#C9962E"), White = Brush("#F2F2F3");

    private static readonly Typeface Sans = new(new FontFamily("fonts:Inter#Inter, $Default"));
    private static readonly Typeface SansBold = new(new FontFamily("fonts:Inter#Inter, $Default"), FontStyle.Normal, FontWeight.Bold);
    private static readonly Typeface Mono = new(new FontFamily("Cascadia Mono, Consolas, Menlo, DejaVu Sans Mono, monospace"));

    private static IBrush Brush(string hex) => new SolidColorBrush(Color.Parse(hex));

    private static IBrush Alpha(IBrush b, double a) =>
        b is ISolidColorBrush s ? new SolidColorBrush(s.Color, Math.Clamp(a, 0, 1)) : b;

    private static double Ease(double t) => t < 0 ? 0 : t > 1 ? 1 : t * t * (3 - 2 * t);

    private static double Phase(double t, double from, double to) => Ease((t - from) / (to - from));

    private static void Label(DrawingContext dc, string s, double x, double y, double size, IBrush brush, Typeface? face = null)
    {
        var ft = new FormattedText(s, CultureInfo.CurrentUICulture, FlowDirection.LeftToRight, face ?? Sans, size, brush);
        dc.DrawText(ft, new Point(x, y));
    }

    private static void Wrapped(DrawingContext dc, string s, double x, double y, double size, IBrush brush, double width)
    {
        var ft = new FormattedText(s, CultureInfo.CurrentUICulture, FlowDirection.LeftToRight, Sans, size, brush) { MaxTextWidth = width };
        dc.DrawText(ft, new Point(x, y));
    }

    // Windows merges folders by itself and asks about files with the same name; Finder and Linux file
    // managers ask Merge or Replace, and Replace would delete the saves.
    private static readonly bool Windows = OperatingSystem.IsWindows();
    private static string MergeLabel => L.T(Windows ? "anim_merge_win" : "anim_merge_mac");

    private static double TextWidth(string s, double size, Typeface? face = null) =>
        new FormattedText(s, CultureInfo.CurrentUICulture, FlowDirection.LeftToRight, face ?? Sans, size, Brushes.White).Width;

    private static void FolderIcon(DrawingContext dc, double x, double y, double s = 1, double alpha = 1)
    {
        dc.DrawRectangle(Alpha(FolderDark, alpha), null, new Rect(x, y, 10 * s, 5 * s), 1.5, 1.5);
        dc.DrawRectangle(Alpha(Folder, alpha), null, new Rect(x, y + 3 * s, 20 * s, 13 * s), 2, 2);
    }

    private static void FileIcon(DrawingContext dc, double x, double y, IBrush color)
    {
        dc.DrawRectangle(color, null, new Rect(x + 3, y, 13, 16), 1.5, 1.5);
        dc.DrawRectangle(Bg, null, new Rect(x + 6, y + 5, 7, 1.5));
        dc.DrawRectangle(Bg, null, new Rect(x + 6, y + 9, 7, 1.5));
    }

    private static void Pill(DrawingContext dc, string s, double x, double y, IBrush color)
    {
        var w = TextWidth(s, 10, Mono) + 12;
        dc.DrawRectangle(null, new Pen(color, 1), new Rect(x, y, w, 17));
        Label(dc, s, x + 6, y + 2.5, 10, color, Mono);
    }

    private static void Cursor(DrawingContext dc, double x, double y, bool pressed)
    {
        var g = new StreamGeometry();
        using (var c = g.Open())
        {
            c.BeginFigure(new Point(x, y), true);
            c.LineTo(new Point(x, y + 19));
            c.LineTo(new Point(x + 5, y + 14.5));
            c.LineTo(new Point(x + 8.5, y + 22));
            c.LineTo(new Point(x + 11.5, y + 20.5));
            c.LineTo(new Point(x + 8, y + 13.5));
            c.LineTo(new Point(x + 14, y + 13.5));
            c.EndFigure(true);
        }
        dc.DrawGeometry(White, new Pen(Brushes.Black, 1.2), g);
        if (pressed) dc.DrawEllipse(null, new Pen(Alpha(White, 0.6), 1.5), new Point(x, y), 9, 9);
    }

    private static void Window(DrawingContext dc, Rect r, string title, string path, IBrush? glow)
    {
        dc.DrawRectangle(Cell, new Pen(glow ?? Line, glow != null ? 2 : 1), r);
        dc.DrawRectangle(null, new Pen(Line, 1), new Rect(r.X, r.Y, r.Width, 34));
        Label(dc, title.ToUpperInvariant(), r.X + 12, r.Y + 10, 11, Muted, Mono);
        Label(dc, path, r.Right - 12 - TextWidth(path, 11, Mono), r.Y + 10, 11, Faint, Mono);
    }

    private static void Row(DrawingContext dc, double x, double y, string name, double alpha = 1, bool highlight = false, double w = 300)
    {
        if (highlight) dc.DrawRectangle(Alpha(Blue, 0.18), new Pen(Alpha(Blue, 0.6), 1), new Rect(x - 6, y - 5, w, 26));
        FolderIcon(dc, x, y, 1, alpha);
        Label(dc, name, x + 28, y + 0.5, 14, Alpha(Text, alpha));
    }

    // ------------------------------------------------------------------ the scene

    public override void Render(DrawingContext dc)
    {
        var t = Time ?? _clock.Elapsed.TotalSeconds % Loop;
        dc.DrawRectangle(Bg, null, new Rect(0, 0, W, H));
        var fade = Math.Min(Phase(t, 0, 0.4), 1 - Phase(t, Loop - 0.4, Loop));
        using var _ = dc.PushOpacity(fade);

        var left = new Rect(20, 20, 330, 260);
        var right = new Rect(470, 20, 390, 260);

        // Timeline (seconds)
        const double press = 0.9, dragFrom = 1.2, dragTo = 3.0, dialogIn = 3.3, click = 4.7, copyFrom = 5.0,
            copyTo = 6.3, result = 6.4;

        var target = t >= dragFrom && t < dialogIn ? Amber : t >= result ? Green : null;
        Window(dc, left, L.T("anim_out"), "…\\NSMBW Switch", null);
        Window(dc, right, L.T("anim_sd"), "E:\\", target);

        // left: the switch folder of the build
        Row(dc, left.X + 18, left.Y + 52, "switch", 1, t >= press && t < dragTo, 294);

        // right: the SD card before / after
        double ry = right.Y + 52;
        if (t < result)
        {
            Row(dc, right.X + 18, ry, "atmosphere");
            Row(dc, right.X + 18, ry + 34, "bootloader");
            Row(dc, right.X + 18, ry + 68, "switch");
            if (target != null)
            {
                var hint = L.T("anim_drop_here");
                Label(dc, "↓ " + hint, right.X + 18, right.Bottom - 34, 12, Amber, Mono);
            }
        }
        else
        {
            var a = Phase(t, result, result + 0.6);
            Row(dc, right.X + 18, ry, "atmosphere", 0.5);
            Row(dc, right.X + 18, ry + 26, "bootloader", 0.5);
            Row(dc, right.X + 18, ry + 52, "switch");
            var lines = new (int Indent, bool IsFolder, string Name, int Kind)[]
            {
                (1, true, "nsmbw", 0), (2, false, "nsmbw.nro", 1), (2, true, "game", 1), (2, true, "Saves · NAND", 2),
                (1, true, "newer", 0), (2, false, "newer.nro", 1),
            };
            for (var i = 0; i < lines.Length; i++)
            {
                var li = lines[i];
                var al = Phase(t, result + 0.15 * i, result + 0.15 * i + 0.5);
                var y = ry + 78 + 22 * i;
                var x = right.X + 18 + 22 * li.Indent;
                using var __ = dc.PushOpacity(al * a);
                Label(dc, li.Indent == 1 ? "├" : "│ ├", x - 18 - (li.Indent - 1) * 4, y, 13, Faint, Mono);
                if (li.IsFolder) FolderIcon(dc, x, y + 1, 0.8);
                else FileIcon(dc, x, y, Blue);
                Label(dc, li.Name, x + 24, y, 13, Text);
                if (li.Kind == 1) Pill(dc, L.T("anim_new"), right.Right - 110, y, Blue);
                if (li.Kind == 2) Pill(dc, L.T("anim_kept"), right.Right - 110, y, Green);
            }
            var done = Phase(t, result + 1.4, result + 1.9);
            using (dc.PushOpacity(done))
            {
                Label(dc, "✔ " + L.T("anim_done"), right.X + 18, right.Bottom - 30, 13, Green, SansBold);
            }
        }

        // the dragged copy and the cursor
        var start = new Point(left.X + 60, left.Y + 60);
        var end = new Point(right.X + 190, right.Y + 170);
        Point cursor;
        if (t < press) cursor = Lerp(new Point(left.X + 220, left.Bottom - 40), start, Phase(t, 0.2, press));
        else if (t < dragFrom) cursor = start;
        else if (t < dragTo) cursor = Lerp(start, end, Phase(t, dragFrom, dragTo));
        else if (t < click) cursor = Lerp(end, DialogButton(), Phase(t, dialogIn + 0.5, click - 0.1));
        else cursor = DialogButton();

        if (t >= dragFrom && t < dialogIn)
        {
            var g = Phase(t, dragTo, dialogIn);
            using var __ = dc.PushOpacity(0.85 * (1 - g));
            FolderIcon(dc, cursor.X + 10, cursor.Y + 12, 1.3);
            Label(dc, "switch", cursor.X + 40, cursor.Y + 14, 14, Text, SansBold);
        }

        // the merge question
        if (t >= dialogIn && t < copyTo)
        {
            var d = Math.Min(Phase(t, dialogIn, dialogIn + 0.3), 1 - Phase(t, copyFrom - 0.1, copyFrom + 0.2));
            using var __ = dc.PushOpacity(d);
            var box = DialogBox;
            dc.DrawRectangle(Alpha(Bg, 0.6), null, new Rect(0, 0, W, H));
            dc.DrawRectangle(Cell, new Pen(Muted, 1), box);
            Wrapped(dc, L.T("anim_merge_q"), box.X + 18, box.Y + 16, 14, Text, box.Width - 36);
            Wrapped(dc, L.T(Windows ? "anim_merge_sub_win" : "anim_merge_sub_mac"), box.X + 18, box.Y + 42, 12, Muted, box.Width - 36);
            var b = DialogButtonRect();
            var flash = t >= click && t < click + 0.25;
            dc.DrawRectangle(flash ? Green : White, null, b);
            var merge = MergeLabel.ToUpperInvariant();
            Label(dc, merge, b.X + (b.Width - TextWidth(merge, 12, Mono)) / 2, b.Y + 8, 12, Bg, Mono);
            var skip = L.T("cancel").ToUpperInvariant();
            var sb = new Rect(b.X - 118, b.Y, 108, b.Height);
            dc.DrawRectangle(null, new Pen(Line, 1), sb);
            Label(dc, skip, sb.X + (sb.Width - TextWidth(skip, 12, Mono)) / 2, sb.Y + 8, 12, Muted, Mono);
        }

        // copying
        if (t >= copyFrom && t < result + 0.2)
        {
            var p = Phase(t, copyFrom, copyTo);
            var bar = new Rect(right.X + 18, right.Bottom - 26, right.Width - 36, 4);
            dc.DrawRectangle(Line, null, bar);
            dc.DrawRectangle(Purple, null, new Rect(bar.X, bar.Y, bar.Width * p, bar.Height));
            Label(dc, L.T("anim_copying") + $" {p * 100:0}%", bar.X, bar.Y - 20, 11, Muted, Mono);
        }

        if (t < copyFrom || (t >= dialogIn && t < click + 0.3)) Cursor(dc, cursor.X, cursor.Y, (t >= press && t < dragTo) || (t >= click && t < click + 0.25));
    }

    private static Point Lerp(Point a, Point b, double f) => new(a.X + (b.X - a.X) * f, a.Y + (b.Y - a.Y) * f);

    private static readonly Rect DialogBox = new(200, 80, 480, 150);

    private static Rect DialogButtonRect()
    {
        var w = Math.Max(130, TextWidth(MergeLabel.ToUpperInvariant(), 12, Mono) + 28);
        return new Rect(DialogBox.Right - 18 - w, DialogBox.Bottom - 18 - 30, w, 30);
    }

    private static Point DialogButton()
    {
        var r = DialogButtonRect();
        return new Point(r.X + r.Width / 2, r.Y + r.Height / 2);
    }
}
