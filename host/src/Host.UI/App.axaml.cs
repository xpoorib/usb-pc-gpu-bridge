using Avalonia;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;
using Microsoft.Extensions.Logging;
using UsbPcGpuBridge.Config;
using UsbPcGpuBridge.Core;
using UsbPcGpuBridge.Core.Logging;
using UsbPcGpuBridge.UI.ViewModels;

namespace UsbPcGpuBridge.UI;

public partial class App : Application
{
    private BridgeService? _bridge;

    public override void Initialize() => AvaloniaXamlLoader.Load(this);

    public override async void OnFrameworkInitializationCompleted()
    {
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            var logs = LoggingSetup.Create();
            var log = logs.CreateLogger<App>();
            LoggingSetup.InstallCrashHandlers(log);

            var settings = HostSettings.Load();
            _bridge = new BridgeService(settings, logs);
            var vm = new MainViewModel(_bridge, settings, desktop);
            DataContext = vm; // tray icon bindings

            var window = new MainWindow { DataContext = vm };
            vm.AttachWindow(window);
            var minimized = desktop.Args?.Contains("--minimized") == true;
            if (!settings.OnboardingComplete || !minimized) window.Show();

            desktop.Exit += async (_, _) => { if (_bridge is not null) await _bridge.DisposeAsync(); };
            try { await _bridge.StartAsync(); }
            catch (Exception ex) { vm.ReportError($"Couldn't start the bridge: {ex.Message}"); }
        }
        base.OnFrameworkInitializationCompleted();
    }
}
