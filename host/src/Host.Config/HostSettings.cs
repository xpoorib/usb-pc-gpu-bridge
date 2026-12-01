using System.Text.Json;
using System.Text.Json.Serialization;

namespace UsbPcGpuBridge.Config;

/// <summary>
/// Host preferences. Contains no secrets (pairing tokens live in the DPAPI
/// store). Environment variables override the file so CI / power users can
/// configure without editing JSON:
/// BRIDGE_PORT, BRIDGE_ADB_PATH, BRIDGE_FFMPEG_PATH, BRIDGE_MIC_DEVICE.
/// </summary>
public sealed class HostSettings
{
    public int Port { get; set; } = 19090;
    public string AdbPath { get; set; } = "adb";
    public string FfmpegPath { get; set; } = "ffmpeg";
    public QualityMode DefaultQuality { get; set; } = QualityMode.Balanced;
    public bool AdaptiveQuality { get; set; } = true;
    public bool StreamAudio { get; set; } = true;
    public string MicOutputDevice { get; set; } = "CABLE Input";
    public bool StartWithWindows { get; set; }
    public bool MinimizeToTray { get; set; } = true;
    public bool OnboardingComplete { get; set; }
    public int CaptureOutputIndex { get; set; }
    public double StickDeadZone { get; set; } = 0.12;
    public bool TouchAsMouse { get; set; } = true;
    public bool GyroAim { get; set; }
    /// <summary>Opt-in only; empty means crash reports never leave the PC.</summary>
    [JsonIgnore] public string? CrashEndpoint => Environment.GetEnvironmentVariable("BRIDGE_CRASH_ENDPOINT");

    private static readonly JsonSerializerOptions Opts = new() { WriteIndented = true, Converters = { new JsonStringEnumConverter() } };

    public static string DefaultPath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "UsbPcGpuBridge", "settings.json");

    public static HostSettings Load(string? path = null, IDictionary<string, string?>? env = null)
    {
        path ??= DefaultPath;
        HostSettings s;
        try { s = File.Exists(path) ? JsonSerializer.Deserialize<HostSettings>(File.ReadAllText(path), Opts) ?? new() : new(); }
        catch (JsonException) { s = new(); }
        s.ResolveBundledTools(AppContext.BaseDirectory);
        s.ApplyEnvironment(env ?? ReadEnv());
        return s;
    }

    /// <summary>
    /// Release builds ship <c>platform-tools\adb.exe</c> and <c>ffmpeg\ffmpeg.exe</c>
    /// next to the executable. Prefer them over PATH when the user hasn't chosen a
    /// path, or when a saved absolute path no longer exists (install moved).
    /// </summary>
    public void ResolveBundledTools(string baseDir)
    {
        AdbPath = ResolveTool(AdbPath, Path.Combine(baseDir, "platform-tools", "adb.exe"), "adb");
        FfmpegPath = ResolveTool(FfmpegPath, Path.Combine(baseDir, "ffmpeg", "ffmpeg.exe"), "ffmpeg");
    }

    public static string ResolveTool(string configured, string bundled, string bare)
    {
        var useDefault = string.IsNullOrWhiteSpace(configured) || configured == bare
                         || (Path.IsPathRooted(configured) && !File.Exists(configured));
        if (!useDefault) return configured;
        return File.Exists(bundled) ? bundled : bare;
    }

    public void Save(string? path = null)
    {
        path ??= DefaultPath;
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, JsonSerializer.Serialize(this, Opts));
    }

    public void ApplyEnvironment(IDictionary<string, string?> env)
    {
        if (env.TryGetValue("BRIDGE_PORT", out var p) && int.TryParse(p, out var port) && port is > 1024 and < 65536) Port = port;
        if (env.TryGetValue("BRIDGE_ADB_PATH", out var adb) && !string.IsNullOrWhiteSpace(adb)) AdbPath = adb;
        if (env.TryGetValue("BRIDGE_FFMPEG_PATH", out var ff) && !string.IsNullOrWhiteSpace(ff)) FfmpegPath = ff;
        if (env.TryGetValue("BRIDGE_MIC_DEVICE", out var mic) && !string.IsNullOrWhiteSpace(mic)) MicOutputDevice = mic;
    }

    private static Dictionary<string, string?> ReadEnv()
        => new[] { "BRIDGE_PORT", "BRIDGE_ADB_PATH", "BRIDGE_FFMPEG_PATH", "BRIDGE_MIC_DEVICE" }
            .ToDictionary(k => k, Environment.GetEnvironmentVariable);
}
