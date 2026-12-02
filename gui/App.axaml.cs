using Avalonia;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;

namespace NsmbwBuilder;

public partial class App : Application
{
    public override void Initialize() => AvaloniaXamlLoader.Load(this);

    public override void OnFrameworkInitializationCompleted()
    {
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            var window = new MainWindow();
            if (Program.DemoPage is { } page) window.Demo(page);
            desktop.MainWindow = window;
            if (Program.ScreenshotPath is { } shot)
            {
                // --screenshot FILE: render the window into a PNG (for checking translations), then quit.
                window.Opened += async (_, _) =>
                {
                    await Task.Delay(1500);
                    var size = new Avalonia.PixelSize((int)window.Bounds.Width, (int)window.Bounds.Height);
                    using var bmp = new Avalonia.Media.Imaging.RenderTargetBitmap(size);
                    bmp.Render(window);
                    bmp.Save(shot);
                    desktop.Shutdown();
                };
            }
        }
        base.OnFrameworkInitializationCompleted();
    }
}
