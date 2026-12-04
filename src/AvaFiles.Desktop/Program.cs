using Avalonia;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;
using Avalonia.Threading;

namespace AvaFiles.Desktop;

internal static class Program
{
    [STAThread]
    public static void Main(string[] args) => AppBuilder.Configure<App>().UsePlatformDetect()
        .WithInterFont().LogToTrace().StartWithClassicDesktopLifetime(args);
}

public partial class App : Application
{
    public override void Initialize() => AvaloniaXamlLoader.Load(this);
    public override void OnFrameworkInitializationCompleted()
    {
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            var window = new MainWindow(desktop.Args?.FirstOrDefault());
            // A launcher behind another window, such as River Code's "Open in", must not leave this window behind it.
            window.Opened += (_, _) => Dispatcher.UIThread.Post(() => WindowsForeground.Bring(window), DispatcherPriority.Background);
            desktop.MainWindow = window;
        }
        base.OnFrameworkInitializationCompleted();
    }
}
