using System.Diagnostics;
using System.Text;

namespace UsbPcGpuBridge.Transport.Adb;

public enum AdbState { Device, Offline, Unauthorized, Unknown }

public sealed class AdbDevice
{
    public string Serial { get; init; } = "";
    public AdbState State { get; init; }
    public string? Model { get; init; }
    public string? Product { get; init; }
    public bool Usb { get; init; }
}

public sealed class AdbTransportResult
{
    public string Serial { get; init; } = "";
    public int HostPort { get; init; }
    public string[] Command { get; init; } = Array.Empty<string>();
}

/// <summary>
/// ADB wrapper. Builds and parses Android Debug Bridge commands used for device
/// discovery, USB-tunnel setup, app install, and diagnostics. It does NOT shell
/// out by itself — callers execute the returned command arrays through their own
/// process runner, which keeps it trivially testable.
/// </summary>
public sealed class AdbClient
{
    private readonly string _adbBin;

    public AdbClient(string adbBin = "adb") => _adbBin = adbBin;

    public string[] DevicesCommand() => new[] { _adbBin, "devices", "-l" };

    public static List<AdbDevice> ParseDevices(string output)
    {
        var devices = new List<AdbDevice>();
        foreach (var raw in output.Replace("\r\n", "\n").Split('\n'))
        {
            var line = raw.Trim();
            // Device rows are tab-separated; header/daemon lines are not.
            if (!line.Contains('\t')) continue;
            var parts = line.Split(new[] { ' ', '\t' }, StringSplitOptions.RemoveEmptyEntries);
            var serial = parts[0];
            if (!Enum.TryParse<AdbState>(parts[1], ignoreCase: true, out var state))
                state = AdbState.Unknown;
            if (!new[] { AdbState.Device, AdbState.Offline, AdbState.Unauthorized, AdbState.Unknown }.Contains(state))
                continue;

            var attrs = new Dictionary<string, string>();
            foreach (var kv in parts.Skip(2))
            {
                var sep = kv.IndexOf(':');
                if (sep > 0) attrs[kv[..sep]] = kv[(sep + 1)..];
            }
            devices.Add(new AdbDevice
            {
                Serial = serial,
                State = state,
                Usb = !serial.Contains(':'),
                Model = attrs.GetValueOrDefault("model"),
                Product = attrs.GetValueOrDefault("product"),
            });
        }
        return devices;
    }

    public string[] ReverseCommand(string serial, int port)
        => new[] { _adbBin, "-s", serial, "reverse", $"tcp:{port}", $"tcp:{port}" };

    public string[] ReverseRemoveCommand(string serial, int port)
        => new[] { _adbBin, "-s", serial, "reverse", "--remove", $"tcp:{port}" };

    public string[] EnableTetherCommand(string serial)
        => new[] { _adbBin, "-s", serial, "shell", "svc", "usb", "setFunctions", "rndis" };

    public string[] InstallCommand(string serial, string apkPath)
        => new[] { _adbBin, "-s", serial, "install", "-r", "-g", apkPath };

    public string[] StartAppCommand(string serial, string pkg, string activity)
        => new[] { _adbBin, "-s", serial, "shell", "am", "start", "-n", $"{pkg}/{activity}" };

    /// <summary>
    /// Log tags used by the Android client. Only these are collected (`-s` silences everything
    /// else), so diagnostics never include other apps' logs. Keep in sync with the client's TAGs.
    /// </summary>
    public static readonly string[] ClientLogTags = { "UsbPcGpuBridge", "VideoDecoder", "AudioPlayer", "MicCapture", "SecureStore" };

    public string[] LogcatCommand(string serial, int lines = 200)
        => new[] { _adbBin, "-s", serial, "logcat", "-d", "-t", lines.ToString(System.Globalization.CultureInfo.InvariantCulture), "-s" }
            .Concat(ClientLogTags.Select(t => t + ":V"))
            .ToArray();

    /// <summary>Run a command and return its combined stdout.</summary>
    public static string Run(string[] command, TimeSpan? timeout = null)
    {
        var psi = new ProcessStartInfo
        {
            FileName = command[0],
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
        };
        foreach (var a in command.Skip(1)) psi.ArgumentList.Add(a);

        using var p = Process.Start(psi)
            ?? throw new InvalidOperationException($"failed to start {command[0]}");
        var sb = new StringBuilder();
        p.OutputDataReceived += (_, e) => { if (e.Data != null) sb.AppendLine(e.Data); };
        p.BeginOutputReadLine();
        p.WaitForExit(timeout ?? TimeSpan.FromSeconds(15));
        return sb.ToString();
    }
}
