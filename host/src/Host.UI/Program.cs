using Avalonia;

namespace UsbPcGpuBridge.UI;

internal static class Program
{
    [STAThread]
    public static int Main(string[] args)
    {
        // Single instance: a second launch just exits (the tray icon is already there).
        using var mutex = new Mutex(true, @"Local\UsbPcGpuBridge.Host", out var first);
        if (!first) return 0;
        return BuildAvaloniaApp().StartWithClassicDesktopLifetime(args, Avalonia.Controls.ShutdownMode.OnExplicitShutdown);
    }

    public static AppBuilder BuildAvaloniaApp()
        => AppBuilder.Configure<App>().UsePlatformDetect().WithInterFont().LogToTrace();
}
