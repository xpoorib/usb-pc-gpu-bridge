using System.Diagnostics;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using UsbPcGpuBridge.Protocol;

namespace UsbPcGpuBridge.Encoding;

/// <summary>
/// Hardware encoder driven through an ffmpeg child process (bundled
/// ffmpeg.exe, LGPL build). ffmpeg gives us one well-tested code path for
/// NVENC, AMF and QSV, plus software fallback, with GPU-resident capture via
/// ddagrab. The process writes an elementary stream to stdout which we split
/// into access units and timestamp.
/// </summary>
public sealed class FfmpegVideoEncoder : IVideoEncoder
{
    private readonly string _ffmpegPath;
    private readonly ILogger _log;
    private Process? _proc;
    private CancellationTokenSource? _cts;
    private Task? _pump;
    private uint _index;
    private volatile bool _keyFrameRequested;
    private readonly Stopwatch _clock = Stopwatch.StartNew();

    public EncoderChoice Choice { get; }
    public EncoderSettings Settings { get; private set; }
    public event Action<EncodedFrame>? FrameEncoded;
    public event Action<Exception>? Faulted;

    public FfmpegVideoEncoder(EncoderChoice choice, EncoderSettings settings, string ffmpegPath = "ffmpeg", ILogger? log = null)
    {
        Choice = choice;
        Settings = settings with { Codec = choice.Codec };
        _ffmpegPath = ffmpegPath;
        _log = log ?? NullLogger.Instance;
    }

    public Task StartAsync(CancellationToken ct = default)
    {
        if (_proc is not null) return Task.CompletedTask;
        var args = FfmpegArgs.Build(Choice, Settings);
        var psi = new ProcessStartInfo(_ffmpegPath)
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
        };
        foreach (var a in args) psi.ArgumentList.Add(a);
        _log.LogInformation("Starting encoder {Encoder} {W}x{H}@{Fps} {Kbps}kbps",
            Choice, Settings.Width, Settings.Height, Settings.Fps, Settings.BitrateKbps);

        _proc = Process.Start(psi) ?? throw new InvalidOperationException("failed to start ffmpeg");
        try { _proc.PriorityClass = ProcessPriorityClass.AboveNormal; } catch { /* best effort */ }
        _proc.ErrorDataReceived += (_, e) => { if (!string.IsNullOrWhiteSpace(e.Data)) _log.LogDebug("ffmpeg: {Line}", e.Data); };
        _proc.BeginErrorReadLine();

        _cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        _pump = Task.Run(() => PumpAsync(_proc, _cts.Token));
        return Task.CompletedTask;
    }

    private async Task PumpAsync(Process proc, CancellationToken ct)
    {
        var stdout = proc.StandardOutput.BaseStream;
        var buf = new byte[256 * 1024];
        AnnexBAccessUnitSplitter? annexB = Choice.Codec == VideoCodec.Av1 ? null : new(Choice.Codec);
        IvfReader? ivf = Choice.Codec == VideoCodec.Av1 ? new() : null;
        double frameIntervalMs = 1000.0 / Math.Max(1, Settings.Fps);
        try
        {
            while (!ct.IsCancellationRequested)
            {
                int n = await stdout.ReadAsync(buf.AsMemory(), ct).ConfigureAwait(false);
                if (n == 0) break;
                var units = annexB?.Feed(buf.AsSpan(0, n)) ?? ivf!.Feed(buf.AsSpan(0, n));
                var now = _clock.Elapsed.TotalMilliseconds;
                foreach (var (data, key) in units)
                {
                    if (key) _keyFrameRequested = false;
                    FrameEncoded?.Invoke(new EncodedFrame
                    {
                        Index = _index++,
                        Data = data,
                        KeyFrame = key,
                        Codec = Choice.Codec,
                        Width = Settings.Width,
                        Height = Settings.Height,
                        // ddagrab timestamps aren't exposed on the pipe; approximate capture
                        // time as one frame interval before emission (pipeline depth = 1).
                        CaptureMs = now - frameIntervalMs,
                        EncodedMs = now,
                    });
                }
            }
            if (!ct.IsCancellationRequested)
                Faulted?.Invoke(new EncoderFailedException($"{Choice} exited (code {SafeExitCode(proc)})"));
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            _log.LogWarning(ex, "Encoder pump failed");
            Faulted?.Invoke(ex);
        }
    }

    private static int? SafeExitCode(Process p)
    {
        try { return p.HasExited ? p.ExitCode : null; } catch { return null; }
    }

    public async Task StopAsync()
    {
        _cts?.Cancel();
        if (_proc is { } p)
        {
            try { if (!p.HasExited) p.Kill(entireProcessTree: true); } catch { }
            try { await p.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(3)); } catch { }
            p.Dispose();
        }
        if (_pump is not null) { try { await _pump; } catch { } }
        _proc = null; _pump = null; _cts = null;
    }

    public async Task ReconfigureAsync(EncoderSettings settings, CancellationToken ct = default)
    {
        // ffmpeg can't change bitrate/resolution live through a pipe, so restart.
        // A restart costs ~150-300 ms and always begins with an IDR, which is
        // why the adaptive controller rate-limits changes (1 s cooldown).
        await StopAsync();
        Settings = settings with { Codec = Choice.Codec };
        await StartAsync(ct);
    }

    public void RequestKeyFrame()
    {
        // The pipeline uses a short GOP with forced IDRs, so a keyframe is never
        // more than GopSeconds away. For immediate recovery we restart, which
        // always emits an IDR first.
        if (_keyFrameRequested) return;
        _keyFrameRequested = true;
        _ = Task.Run(() => ReconfigureAsync(Settings));
    }

    public async ValueTask DisposeAsync() => await StopAsync();
}

public sealed class EncoderFailedException : Exception
{
    public EncoderFailedException(string message) : base(message) { }
}
