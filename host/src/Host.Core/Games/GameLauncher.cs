using System.Diagnostics;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using UsbPcGpuBridge.Config;

namespace UsbPcGpuBridge.Core.Games;

/// <summary>One-click launch for Steam games, emulators and custom executables.</summary>
public sealed class GameLauncher
{
    private readonly ILogger _log;
    private Process? _running;
    private LaunchConfig? _runningCfg;

    public GameLauncher(ILogger? log = null) => _log = log ?? NullLogger.Instance;

    public bool IsRunning => _running is { HasExited: false };

    /// <summary>Builds the ProcessStartInfo without starting anything (unit-testable).</summary>
    public static ProcessStartInfo BuildStartInfo(LaunchConfig cfg)
    {
        switch (cfg.Type)
        {
            case LaunchType.Steam:
                if (cfg.Target.Length == 0 || !cfg.Target.All(char.IsAsciiDigit))
                    throw new ArgumentException("Steam target must be a numeric app id");
                // steam:// URI hands off to the Steam client (handles DRM, updates, overlays).
                return new ProcessStartInfo($"steam://rungameid/{cfg.Target}") { UseShellExecute = true };
            case LaunchType.Epic:
                return new ProcessStartInfo($"com.epicgames.launcher://apps/{Uri.EscapeDataString(cfg.Target)}?action=launch&silent=true")
                { UseShellExecute = true };
            default:
                if (!File.Exists(cfg.Target)) throw new FileNotFoundException("Executable not found", cfg.Target);
                var psi = new ProcessStartInfo(cfg.Target)
                {
                    UseShellExecute = false,
                    WorkingDirectory = cfg.Cwd ?? Path.GetDirectoryName(cfg.Target) ?? "",
                };
                foreach (var a in cfg.Args) psi.ArgumentList.Add(a);
                foreach (var (k, v) in cfg.Env) psi.Environment[k] = v;
                return psi;
        }
    }

    public async Task LaunchAsync(LaunchConfig cfg, CancellationToken ct = default)
    {
        foreach (var pre in cfg.PreLaunch)
        {
            _log.LogInformation("Running pre-launch step");
            using var p = Process.Start(new ProcessStartInfo("cmd.exe") { ArgumentList = { "/c", pre }, CreateNoWindow = true, UseShellExecute = false });
            if (p is not null) await p.WaitForExitAsync(ct);
        }
        var psi = BuildStartInfo(cfg);
        _running = Process.Start(psi);
        _runningCfg = cfg;
        _log.LogInformation("Launched {Type} title", cfg.Type);
    }

    /// <summary>Called when streaming stops; closes the title if the profile asks for it.</summary>
    public void OnStreamStopped()
    {
        if (_runningCfg?.CloseOnStop != true || _running is null) return;
        try
        {
            if (!_running.HasExited) { _running.CloseMainWindow(); if (!_running.WaitForExit(5000)) _running.Kill(true); }
        }
        catch (Exception ex) { _log.LogDebug(ex, "close-on-stop failed"); }
        _running = null; _runningCfg = null;
    }
}
