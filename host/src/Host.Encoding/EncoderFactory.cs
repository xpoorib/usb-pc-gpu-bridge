using System.Diagnostics;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using UsbPcGpuBridge.Protocol;

namespace UsbPcGpuBridge.Encoding;

/// <summary>
/// Creates a working encoder, walking the fallback chain from
/// <see cref="EncoderProbe.Candidates"/> until one produces a first frame.
/// </summary>
public sealed class EncoderFactory
{
    private readonly string _ffmpegPath;
    private readonly ILogger _log;
    private HashSet<string>? _available;

    public EncoderFactory(string ffmpegPath = "ffmpeg", ILogger? log = null)
    {
        _ffmpegPath = ffmpegPath;
        _log = log ?? NullLogger.Instance;
    }

    public async Task<HashSet<string>> AvailableAsync()
    {
        if (_available is not null) return _available;
        var psi = new ProcessStartInfo(_ffmpegPath, "-hide_banner -encoders")
        {
            RedirectStandardOutput = true, UseShellExecute = false, CreateNoWindow = true,
        };
        try
        {
            using var p = Process.Start(psi)!;
            var output = await p.StandardOutput.ReadToEndAsync();
            await p.WaitForExitAsync();
            _available = EncoderProbe.ParseFfmpegEncoders(output);
        }
        catch (Exception ex)
        {
            _log.LogError(ex, "ffmpeg not found at {Path}", _ffmpegPath);
            _available = new HashSet<string>();
        }
        return _available;
    }

    /// <summary>
    /// Try each candidate; an encoder "works" if it emits a frame within
    /// <paramref name="probeTimeout"/>. Reports each failure through
    /// <paramref name="onFallback"/> so the UI and client can be told.
    /// </summary>
    public async Task<IVideoEncoder> CreateAsync(
        EncoderSettings settings, GpuVendor vendor, ISet<VideoCodec>? clientDecoders,
        Action<EncoderChoice, string>? onFallback = null, TimeSpan? probeTimeout = null,
        CancellationToken ct = default)
    {
        var available = await AvailableAsync();
        var candidates = EncoderProbe.Candidates(available, settings.Codec, vendor, clientDecoders);
        if (candidates.Count == 0)
            throw new EncoderFailedException("No usable video encoder. Install GPU drivers or the bundled ffmpeg.");

        foreach (var choice in candidates)
        {
            var enc = new FfmpegVideoEncoder(choice, settings, _ffmpegPath, _log);
            var first = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            void OnFrame(EncodedFrame _) => first.TrySetResult(true);
            void OnFault(Exception _) => first.TrySetResult(false);
            enc.FrameEncoded += OnFrame;
            enc.Faulted += OnFault;
            try
            {
                await enc.StartAsync(ct);
                var ok = await first.Task.WaitAsync(probeTimeout ?? TimeSpan.FromSeconds(4), ct);
                if (ok)
                {
                    enc.FrameEncoded -= OnFrame;
                    enc.Faulted -= OnFault;
                    _log.LogInformation("Using encoder {Choice}", choice);
                    return enc;
                }
            }
            catch (TimeoutException) { }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                _log.LogWarning(ex, "Encoder {Choice} failed to start", choice);
            }
            enc.FrameEncoded -= OnFrame;
            enc.Faulted -= OnFault;
            await enc.DisposeAsync();
            onFallback?.Invoke(choice, $"{choice} unavailable; trying next encoder");
        }
        throw new EncoderFailedException("All encoders failed to initialise.");
    }
}
