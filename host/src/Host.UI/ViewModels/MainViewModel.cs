using System.Collections.ObjectModel;
using System.Diagnostics;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using UsbPcGpuBridge.Config;
using UsbPcGpuBridge.Core;
using UsbPcGpuBridge.Core.Devices;
using UsbPcGpuBridge.Core.Games;
using UsbPcGpuBridge.Core.Logging;
using UsbPcGpuBridge.Core.Security;
using UsbPcGpuBridge.Core.Session;

namespace UsbPcGpuBridge.UI.ViewModels;

public sealed record SetupStep(string Title, string Detail, bool Done, bool Active)
{
    public string Glyph => Done ? "✔" : Active ? "●" : "○";
    public string State => Done ? "Completed" : Active ? "Current step" : "Not started";
}

public partial class MainViewModel : ObservableObject
{
    private readonly BridgeService _bridge;
    private readonly HostSettings _settings;
    private readonly IClassicDesktopStyleApplicationLifetime _desktop;
    private Window? _window;

    /// <summary>Set at publish time via -p:Version (release workflow); "dev" for local builds.</summary>
    public string AppVersion { get; } = FormatVersion(typeof(MainViewModel).Assembly.GetName().Version);

    private static string FormatVersion(Version? v)
        => v is null || (v.Major == 0 && v.Minor == 0 && v.Build <= 0) ? "dev" : v.ToString(3);

    [ObservableProperty] private string _statusTitle = "Waiting for your phone";
    [ObservableProperty] private string _statusDetail = Guidance.NoDevice;
    [ObservableProperty] private string _statusColor = "#FFC857";
    [ObservableProperty] private IBrush _statusBrush = Brush.Parse("#FFC857");
    [ObservableProperty] private string? _pendingPin;
    [ObservableProperty] private bool _isStreaming;
    [ObservableProperty] private string _fps = "–";
    [ObservableProperty] private string _latency = "–";
    [ObservableProperty] private string _encode = "–";
    [ObservableProperty] private string _decode = "–";
    [ObservableProperty] private string _bitrate = "–";
    [ObservableProperty] private string _loss = "–";
    [ObservableProperty] private string _usb = "–";
    [ObservableProperty] private string _battery = "–";
    [ObservableProperty] private string _encoderName = "–";
    [ObservableProperty] private string _resolution = "–";
    [ObservableProperty] private bool _tempWarning;
    [ObservableProperty] private string? _errorBanner;
    [ObservableProperty] private string _recommendation = "Balanced — 1080p60 HEVC is a good start for most USB 3 cables.";
    [ObservableProperty] private string _trayTooltip = "USB PC GPU Bridge — idle";
    [ObservableProperty] private InstalledGame? _selectedGame;
    [ObservableProperty] private string _gameFilter = "";

    public ObservableCollection<SetupStep> Steps { get; } = new();
    public ObservableCollection<InstalledGame> Games { get; } = new();
    public ObservableCollection<PairedDevice> PairedDevices { get; } = new();
    public HostSettings Settings => _settings;
    public string[] QualityModes { get; } = Enum.GetNames<QualityMode>();
    public string SelectedQuality
    {
        get => _settings.DefaultQuality.ToString();
        set { if (Enum.TryParse<QualityMode>(value, out var q)) { _settings.DefaultQuality = q; SaveSettings(); OnPropertyChanged(); } }
    }
    public string? GamepadWarning => _bridge.GamepadUnavailableReason is { } r
        ? $"Virtual controller unavailable: {r}. Install ViGEmBus to enable gamepad input." : null;

    public MainViewModel(BridgeService bridge, HostSettings settings, IClassicDesktopStyleApplicationLifetime desktop)
    {
        _bridge = bridge;
        _settings = settings;
        _desktop = desktop;
        _bridge.Changed += s => Dispatcher.UIThread.Post(() => Apply(s));
        Apply(_bridge.Snapshot);
        RefreshPaired();
    }

    public void AttachWindow(Window w)
    {
        _window = w;
        w.Closing += (_, e) =>
        {
            if (_settings.MinimizeToTray && !_quitting) { e.Cancel = true; w.Hide(); }
        };
    }

    private bool _quitting;

    public void ReportError(string message) => ErrorBanner = message;

    private void Apply(BridgeSnapshot s)
    {
        PendingPin = s.PendingPin;
        ErrorBanner = s.LastError ?? ErrorBanner;
        IsStreaming = s.Session is SessionState.Streaming or SessionState.Paused;

        (StatusTitle, StatusDetail, StatusColor) = (s.Device.Stage, s.Session) switch
        {
            (_, SessionState.AwaitingPin) => ("Pair your phone", "Enter the PIN below in the phone app.", "#7C8CFF"),
            (_, SessionState.Streaming) => ("Streaming", "Your PC is rendering; the phone is displaying.", "#5BD68A"),
            (_, SessionState.Paused) => ("Paused", "The phone app is in the background or the screen is locked.", "#FFC857"),
            (_, SessionState.Handshaking or SessionState.Negotiating or SessionState.Starting) => ("Connecting…", "Negotiating stream settings with the phone.", "#7C8CFF"),
            (DeviceSetupStage.Ready, _) => ("Ready", s.Device.Guidance, "#5BD68A"),
            (DeviceSetupStage.Error or DeviceSetupStage.Offline, _) => ("Needs attention", s.Device.Guidance, "#FF6B6B"),
            (DeviceSetupStage.Unauthorized, _) => ("Approve USB debugging", s.Device.Guidance, "#FFC857"),
            (DeviceSetupStage.Connecting, _) => ("Setting up USB tunnel…", s.Device.Guidance, "#7C8CFF"),
            _ => ("Waiting for your phone", s.Device.Guidance, "#FFC857"),
        };
        TrayTooltip = $"USB PC GPU Bridge — {StatusTitle}";

        if (s.Stats is { } st)
        {
            Fps = $"{st.Fps:0}";
            Latency = $"{st.E2eMs:0} ms";
            Encode = $"{st.EncodeMs:0.0} ms";
            Decode = $"{st.DecodeMs:0.0} ms";
            Bitrate = $"{st.BitrateKbps / 1000:0.0} Mbps";
            Loss = $"{st.PacketLossPct:0.0}%";
            Usb = $"{st.UsbThroughputKbps / 1000:0} Mbps";
            Battery = st.Battery.Level > 0 ? $"{st.Battery.Level * 100:0}% · {st.Battery.TempC:0}°C" : "–";
            TempWarning = st.TempWarn || st.Battery.TempC >= 40;
            EncoderName = st.Encoder;
            Resolution = $"{st.Config.Width}×{st.Config.Height} @ {st.Config.Fps} · {st.Config.Codec.ToUpperInvariant()}";
            Recommendation = st.UsbThroughputKbps switch
            {
                < 150_000 => "USB 2.0 link detected — Performance (720p60 H.264) keeps latency lowest.",
                < 400_000 => "Balanced (1080p60 HEVC) fits this cable comfortably.",
                _ => "Fast link — Quality (1440p60 HEVC 10-bit) is available.",
            };
        }
        else
        {
            Fps = Latency = Encode = Decode = Bitrate = Loss = Usb = Battery = Resolution = "–";
            TempWarning = false;
        }
        BuildSteps(s);
    }

    private void BuildSteps(BridgeSnapshot s)
    {
        var stage = s.Device.Stage;
        bool plugged = stage != DeviceSetupStage.NoDevice;
        bool authorized = stage is DeviceSetupStage.Connecting or DeviceSetupStage.Ready;
        bool tunnel = stage == DeviceSetupStage.Ready;
        bool paired = s.Session is SessionState.Negotiating or SessionState.Starting or SessionState.Streaming or SessionState.Paused;
        bool streaming = s.Session is SessionState.Streaming;
        Steps.Clear();
        Steps.Add(new("1. Connect USB", "Use a data-capable USB-C cable, ideally USB 3.", plugged, !plugged));
        Steps.Add(new("2. Enable USB debugging", "Settings → About phone → tap Build number 7×, then Developer options → USB debugging.", authorized, plugged && !authorized));
        Steps.Add(new("3. Approve permissions", "Tap Allow on the phone's RSA fingerprint prompt.", tunnel, authorized && !tunnel));
        Steps.Add(new("4. Pair devices", "Open the phone app and enter the 6-digit PIN shown here.", paired, tunnel && !paired));
        Steps.Add(new("5. Pick a game & stream", "Launch from the Library tab or start anything on your desktop.", streaming, paired && !streaming));
    }

    partial void OnGameFilterChanged(string value) => RefreshGames();

    partial void OnStatusColorChanged(string value) => StatusBrush = Brush.Parse(value);

    [RelayCommand]
    private async Task RescanLibrary()
    {
        await _bridge.ReloadLibraryAsync();
        RefreshGames();
    }

    [RelayCommand]
    private async Task AddCustomGame()
    {
        if (_window?.StorageProvider is not { CanOpen: true } storage) return;
        var files = await storage.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = "Add a game or app",
            AllowMultiple = false,
            FileTypeFilter = new[] { new FilePickerFileType("Programs") { Patterns = new[] { "*.exe" } } },
        });
        if (files.Count == 0 || files[0].TryGetLocalPath() is not { } path) return;
        try
        {
            var game = await _bridge.AddCustomGameAsync(path);
            RefreshGames();
            SelectedGame = Games.FirstOrDefault(g => g.Id == game.Id);
        }
        catch (Exception ex) when (ex is ArgumentException or IOException or UnauthorizedAccessException)
        {
            ErrorBanner = $"Couldn't add that program: {ex.Message}";
        }
    }

    [RelayCommand]
    private async Task RemoveCustomGame(InstalledGame? game)
    {
        if (game is not { IsCustom: true }) return;
        await _bridge.RemoveCustomGameAsync(game.Id);
        RefreshGames();
    }

    [RelayCommand]
    private void RefreshGames()
    {
        Games.Clear();
        foreach (var g in _bridge.Library.Where(g => string.IsNullOrWhiteSpace(GameFilter) ||
                                                     g.Name.Contains(GameFilter, StringComparison.OrdinalIgnoreCase)))
            Games.Add(g);
    }

    [RelayCommand]
    private async Task LaunchGame(InstalledGame? game)
    {
        game ??= SelectedGame;
        if (game is null) return;
        var profile = _bridge.Profiles.LoadAll().FirstOrDefault(p => p.GameId == game.Id);
        await _bridge.LaunchAsync(game, profile);
    }

    [RelayCommand]
    private void RefreshPaired()
    {
        PairedDevices.Clear();
        foreach (var d in _bridge.Tokens.List()) PairedDevices.Add(d);
    }

    [RelayCommand]
    private void Revoke(PairedDevice? d)
    {
        if (d is null) return;
        _bridge.Tokens.Revoke(d.DeviceId);
        RefreshPaired();
    }

    [RelayCommand] private async Task InstallClient()
    {
        var ok = await _bridge.Devices.InstallClientAsync();
        ErrorBanner = ok ? null : "Couldn't install the phone app. Is the phone connected and USB debugging approved?";
        if (ok) await _bridge.Devices.LaunchClientAsync();
    }

    [RelayCommand] private void OpenLogs() => OpenPath(LoggingSetup.LogDirectory);

    [RelayCommand]
    private async Task ExportDiagnostics()
    {
        var dir = Path.Combine(LoggingSetup.LogDirectory, $"diag-{DateTime.Now:yyyyMMdd-HHmmss}");
        Directory.CreateDirectory(dir);
        await File.WriteAllTextAsync(Path.Combine(dir, "device-logcat.txt"), await _bridge.Devices.CollectDeviceLogAsync());
        await File.WriteAllTextAsync(Path.Combine(dir, "status.txt"),
            $"Stage: {_bridge.Snapshot.Device.Stage}\nSession: {_bridge.Snapshot.Session}\nEncoder: {EncoderName}\n" +
            $"Gamepad: {GamepadWarning ?? "ok"}\nOS: {Environment.OSVersion}\n");
        OpenPath(dir);
    }

    [RelayCommand] private void DismissError() => ErrorBanner = null;

    [RelayCommand] private void SaveSettings() => _settings.Save();

    [RelayCommand] private void CompleteOnboarding() { _settings.OnboardingComplete = true; _settings.Save(); }

    [RelayCommand]
    private void ShowWindow()
    {
        if (_window is null) return;
        _window.Show();
        _window.WindowState = WindowState.Normal;
        _window.Activate();
    }

    [RelayCommand]
    private void Quit()
    {
        _quitting = true;
        _desktop.Shutdown();
    }

    private static void OpenPath(string path)
    {
        try { Process.Start(new ProcessStartInfo(path) { UseShellExecute = true }); } catch { }
    }
}
