using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using UsbPcGpuBridge.Transport;
using UsbPcGpuBridge.Transport.Adb;

namespace UsbPcGpuBridge.Core.Devices;

public enum DeviceSetupStage
{
    /// <summary>No device on the cable.</summary>
    NoDevice,
    /// <summary>adb sees the phone but USB debugging hasn't been approved on it.</summary>
    Unauthorized,
    /// <summary>Phone in an offline/bad state (replug or revoke authorisations).</summary>
    Offline,
    /// <summary>Authorized; tunnel being set up.</summary>
    Connecting,
    /// <summary>Tunnel is up; waiting for the Android app to connect.</summary>
    Ready,
    /// <summary>Tunnel setup failed.</summary>
    Error,
}

public sealed record DeviceStatus(AdbDevice? Device, DeviceSetupStage Stage, TunnelMode? Tunnel, string Guidance);

/// <summary>Runs a command and returns stdout. Abstracted for tests.</summary>
public interface ICommandRunner
{
    Task<(int ExitCode, string Output)> RunAsync(string[] command, CancellationToken ct);
}

public sealed class ProcessCommandRunner : ICommandRunner
{
    public async Task<(int, string)> RunAsync(string[] command, CancellationToken ct)
    {
        var psi = new System.Diagnostics.ProcessStartInfo(command[0])
        {
            RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false, CreateNoWindow = true,
        };
        foreach (var a in command.Skip(1)) psi.ArgumentList.Add(a);
        using var p = System.Diagnostics.Process.Start(psi) ?? throw new InvalidOperationException($"cannot start {command[0]}");
        var stdout = p.StandardOutput.ReadToEndAsync(ct);
        var stderr = p.StandardError.ReadToEndAsync(ct);
        await p.WaitForExitAsync(ct);
        return (p.ExitCode, await stdout + await stderr);
    }
}

/// <summary>
/// Polls <c>adb devices -l</c>, walks each phone through the setup stages and
/// keeps the USB tunnel (adb reverse, falling back to RNDIS) alive. Emits
/// human-readable guidance for every stage so the UI can show it verbatim.
/// </summary>
public sealed class DeviceMonitor : IAsyncDisposable
{
    private readonly AdbClient _adb;
    private readonly ICommandRunner _run;
    private readonly int _port;
    private readonly ILogger _log;
    private readonly TimeSpan _interval;
    private CancellationTokenSource? _cts;
    private Task? _loop;
    private string? _tunneledSerial;

    public DeviceStatus Current { get; private set; } = new(null, DeviceSetupStage.NoDevice, null, Guidance.NoDevice);
    public event Action<DeviceStatus>? Changed;
    /// <summary>Path to the bundled Android APK for one-click install, if present.</summary>
    public string? ClientApkPath { get; set; }

    public DeviceMonitor(AdbClient adb, ICommandRunner runner, int port, ILogger? log = null, TimeSpan? interval = null)
    {
        _adb = adb; _run = runner; _port = port;
        _log = log ?? NullLogger.Instance;
        _interval = interval ?? TimeSpan.FromSeconds(2);
    }

    public void Start()
    {
        _cts = new CancellationTokenSource();
        _loop = Task.Run(() => LoopAsync(_cts.Token));
    }

    private async Task LoopAsync(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            try { await PollOnceAsync(ct); }
            catch (OperationCanceledException) { break; }
            catch (Exception ex)
            {
                _log.LogDebug(ex, "adb poll failed");
                Publish(new DeviceStatus(null, DeviceSetupStage.Error, null, Guidance.AdbMissing));
            }
            try { await Task.Delay(_interval, ct); } catch (OperationCanceledException) { break; }
        }
    }

    /// <summary>One discovery + tunnel iteration (public for tests).</summary>
    public async Task PollOnceAsync(CancellationToken ct = default)
    {
        var (_, output) = await _run.RunAsync(_adb.DevicesCommand(), ct);
        var devices = AdbClient.ParseDevices(output);
        var dev = devices.FirstOrDefault(d => d.Usb && d.State == AdbState.Device)
                  ?? devices.FirstOrDefault(d => d.Usb)
                  ?? devices.FirstOrDefault();

        if (dev is null)
        {
            _tunneledSerial = null;
            Publish(new DeviceStatus(null, DeviceSetupStage.NoDevice, null, Guidance.NoDevice));
            return;
        }
        switch (dev.State)
        {
            case AdbState.Unauthorized:
                _tunneledSerial = null;
                Publish(new DeviceStatus(dev, DeviceSetupStage.Unauthorized, null, Guidance.Unauthorized));
                return;
            case AdbState.Offline or AdbState.Unknown:
                _tunneledSerial = null;
                Publish(new DeviceStatus(dev, DeviceSetupStage.Offline, null, Guidance.Offline));
                return;
        }

        if (_tunneledSerial == dev.Serial && Current.Stage == DeviceSetupStage.Ready) return; // healthy

        Publish(new DeviceStatus(dev, DeviceSetupStage.Connecting, null, "Setting up the USB tunnel…"));
        var (code, _) = await _run.RunAsync(_adb.ReverseCommand(dev.Serial, _port), ct);
        if (code == 0)
        {
            _tunneledSerial = dev.Serial;
            Publish(new DeviceStatus(dev, DeviceSetupStage.Ready, TunnelMode.AdbReverse, Guidance.Ready));
            return;
        }

        _log.LogWarning("adb reverse failed for {Device}; trying USB tethering", Redact.Id(dev.Serial));
        var (tcode, _) = await _run.RunAsync(_adb.EnableTetherCommand(dev.Serial), ct);
        if (tcode == 0)
        {
            _tunneledSerial = dev.Serial;
            Publish(new DeviceStatus(dev, DeviceSetupStage.Ready, TunnelMode.UsbTether, Guidance.ReadyTether));
        }
        else
        {
            Publish(new DeviceStatus(dev, DeviceSetupStage.Error, null, Guidance.TunnelFailed));
        }
    }

    public async Task<bool> InstallClientAsync(CancellationToken ct = default)
    {
        if (Current.Device is not { } dev || ClientApkPath is null || !File.Exists(ClientApkPath)) return false;
        var (code, output) = await _run.RunAsync(_adb.InstallCommand(dev.Serial, ClientApkPath), ct);
        return code == 0 && output.Contains("Success");
    }

    public async Task<bool> LaunchClientAsync(CancellationToken ct = default)
    {
        if (Current.Device is not { } dev) return false;
        var (code, _) = await _run.RunAsync(_adb.StartAppCommand(dev.Serial, "io.github.usbpcgpubridge", ".MainActivity"), ct);
        return code == 0;
    }

    /// <summary>Collects a diagnostics bundle (filtered logcat of our app only).</summary>
    public async Task<string> CollectDeviceLogAsync(CancellationToken ct = default)
    {
        if (Current.Device is not { } dev) return "";
        var (_, output) = await _run.RunAsync(_adb.LogcatCommand(dev.Serial), ct);
        return output;
    }

    private void Publish(DeviceStatus s)
    {
        if (s.Stage == Current.Stage && s.Device?.Serial == Current.Device?.Serial && s.Tunnel == Current.Tunnel) return;
        Current = s;
        _log.LogInformation("Device stage {Stage} ({Device})", s.Stage, Redact.Id(s.Device?.Serial));
        Changed?.Invoke(s);
    }

    public async ValueTask DisposeAsync()
    {
        _cts?.Cancel();
        if (_loop is not null) { try { await _loop; } catch { } }
        if (_tunneledSerial is { } serial)
        {
            try { await _run.RunAsync(_adb.ReverseRemoveCommand(serial, _port), CancellationToken.None); } catch { }
        }
    }
}

/// <summary>User-facing troubleshooting strings (kept together for review/translation).</summary>
public static class Guidance
{
    public const string NoDevice =
        "Connect your phone with a USB data cable. If nothing happens, try another cable or port — many cables are charge-only.";
    public const string Unauthorized =
        "Unlock your phone and tap \"Allow\" on the \"Allow USB debugging?\" prompt. Tick \"Always allow from this computer\".";
    public const string Offline =
        "Your phone is connected but not responding. Unplug and replug the cable; if it persists, revoke USB debugging authorizations in Developer options.";
    public const string AdbMissing =
        "Android platform-tools (adb) were not found. The release zip includes them in the platform-tools folder — re-extract it, or set BRIDGE_ADB_PATH.";
    public const string Ready = "USB tunnel ready. Open USB PC GPU Bridge on your phone to connect.";
    public const string ReadyTether = "USB tethering active. Open USB PC GPU Bridge on your phone to connect.";
    public const string TunnelFailed =
        "Couldn't create the USB tunnel. Make sure USB debugging is on, set USB mode to \"File transfer\", then replug.";
}
