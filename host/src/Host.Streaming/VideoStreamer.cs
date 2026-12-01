using System.Diagnostics;
using System.Threading.Channels;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using UsbPcGpuBridge.Encoding;
using UsbPcGpuBridge.Protocol;
using UsbPcGpuBridge.Transport;

namespace UsbPcGpuBridge.Streaming;

/// <summary>
/// Moves encoded frames from the encoder thread to the transport with strict
/// latency control. A tiny bounded queue absorbs jitter; if the USB link backs
/// up we drop the queue, ask the encoder for an IDR and skip inter frames until
/// it arrives — never letting latency accumulate ("drop, don't buffer").
/// </summary>
public sealed class VideoStreamer : IAsyncDisposable
{
    private readonly ITransport _transport;
    private readonly ILogger _log;
    private readonly Channel<EncodedFrame> _queue;
    private readonly CancellationTokenSource _cts = new();
    private readonly Task _sender;
    private IVideoEncoder? _encoder;
    private bool _awaitingKeyFrame = true;
    private readonly RollingRate _bytes = new(TimeSpan.FromSeconds(1));
    private readonly RollingRate _frames = new(TimeSpan.FromSeconds(1));
    private double _encodeMsEwma;

    public const int QueueDepth = 3;

    public long FramesSent { get; private set; }
    public long FramesDropped { get; private set; }
    public double Fps => _frames.PerSecond;
    public double BitrateKbps => _bytes.PerSecond * 8 / 1000.0;
    public double EncodeMs => _encodeMsEwma;
    public bool Paused { get; set; }

    public VideoStreamer(ITransport transport, ILogger? log = null)
    {
        _transport = transport;
        _log = log ?? NullLogger.Instance;
        _queue = Channel.CreateBounded<EncodedFrame>(new BoundedChannelOptions(QueueDepth)
        {
            SingleReader = true, SingleWriter = true, FullMode = BoundedChannelFullMode.Wait,
        });
        _sender = Task.Run(SendLoop);
    }

    public void Attach(IVideoEncoder encoder)
    {
        if (_encoder is not null) _encoder.FrameEncoded -= OnFrame;
        _encoder = encoder;
        _awaitingKeyFrame = true;
        encoder.FrameEncoded += OnFrame;
    }

    private void OnFrame(EncodedFrame f)
    {
        if (Paused) return;
        if (_awaitingKeyFrame && !f.KeyFrame) { FramesDropped++; return; }
        if (f.KeyFrame) _awaitingKeyFrame = false;

        if (!_queue.Writer.TryWrite(f))
        {
            // Link is congested: flush everything and resync on the next IDR.
            while (_queue.Reader.TryRead(out _)) FramesDropped++;
            FramesDropped++;
            _awaitingKeyFrame = true;
            _encoder?.RequestKeyFrame();
            _log.LogDebug("Video queue overflow → flushed, waiting for IDR");
        }
    }

    private async Task SendLoop()
    {
        var reader = _queue.Reader;
        try
        {
            while (await reader.WaitToReadAsync(_cts.Token))
            {
                while (reader.TryRead(out var f))
                {
                    var header = new VideoFrameHeader
                    {
                        FrameIndex = f.Index,
                        Width = (ushort)f.Width,
                        Height = (ushort)f.Height,
                        Codec = f.Codec,
                        FrameType = f.KeyFrame ? (byte)1 : (byte)0,
                        Pts = (uint)(f.CaptureMs * 90), // 90 kHz clock
                        Dts = (uint)(f.CaptureMs * 90),
                        DurationMs = (ushort)Math.Max(1, 1000 / Math.Max(1, _encoder?.Settings.Fps ?? 60)),
                        Flags = VideoFlags.None,
                        Data = f.Data,
                    };
                    foreach (var payload in VideoFragmenter.Fragment(header))
                    {
                        _transport.Send(new Frame(MessageType.VideoFrame, payload));
                        _bytes.Add(payload.Length);
                    }
                    _frames.Add(1);
                    FramesSent++;
                    _encodeMsEwma = _encodeMsEwma == 0 ? f.EncodeLatencyMs : _encodeMsEwma * 0.9 + f.EncodeLatencyMs * 0.1;
                }
            }
        }
        catch (OperationCanceledException) { }
        catch (Exception ex) { _log.LogWarning(ex, "Video send loop stopped"); }
    }

    public async ValueTask DisposeAsync()
    {
        if (_encoder is not null) _encoder.FrameEncoded -= OnFrame;
        _queue.Writer.TryComplete();
        _cts.Cancel();
        try { await _sender; } catch { }
    }
}

/// <summary>Thread-safe sliding-window rate counter.</summary>
public sealed class RollingRate
{
    private readonly TimeSpan _window;
    private readonly Queue<(long ticks, double value)> _samples = new();
    private readonly Func<long> _now;
    private double _sum;

    public RollingRate(TimeSpan window, Func<long>? nowTicks = null)
    {
        _window = window;
        _now = nowTicks ?? Stopwatch.GetTimestamp;
    }

    public void Add(double value)
    {
        lock (_samples)
        {
            _samples.Enqueue((_now(), value));
            _sum += value;
            Trim();
        }
    }

    public double PerSecond
    {
        get
        {
            lock (_samples)
            {
                Trim();
                return _sum / _window.TotalSeconds;
            }
        }
    }

    private void Trim()
    {
        var cutoff = _now() - (long)(_window.TotalSeconds * Stopwatch.Frequency);
        while (_samples.Count > 0 && _samples.Peek().ticks < cutoff)
            _sum -= _samples.Dequeue().value;
    }
}
