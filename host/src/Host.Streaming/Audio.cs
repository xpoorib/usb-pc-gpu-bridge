using System.Runtime.Versioning;
using Concentus.Enums;
using Concentus.Structs;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using NAudio.CoreAudioApi;
using NAudio.Wave;
using NAudio.Wave.SampleProviders;
using UsbPcGpuBridge.Protocol;
using UsbPcGpuBridge.Transport;

namespace UsbPcGpuBridge.Streaming;

/// <summary>Source of interleaved 48 kHz stereo 16-bit PCM.</summary>
public interface IAudioSource : IDisposable
{
    /// <summary>Raised with interleaved PCM16 samples at 48 kHz stereo.</summary>
    event Action<short[]>? Samples;
    void Start();
    void Stop();
}

/// <summary>
/// Opus packetiser: accumulates PCM into 10 ms frames (480 samples/channel)
/// using the RESTRICTED_LOWDELAY application for minimum algorithmic delay.
/// </summary>
public sealed class OpusPacketizer
{
    public const int SampleRate = 48000;
    public const int Channels = 2;
    public const int FrameSamplesPerChannel = 480; // 10 ms

    private readonly OpusEncoder _enc;
    private readonly short[] _frame = new short[FrameSamplesPerChannel * Channels];
    private int _fill;
    private readonly byte[] _out = new byte[4000];

    public OpusPacketizer(int bitrateBps = 128_000)
    {
        _enc = OpusEncoder.Create(SampleRate, Channels, OpusApplication.OPUS_APPLICATION_RESTRICTED_LOWDELAY);
        _enc.Bitrate = bitrateBps;
        _enc.Complexity = 5;
        _enc.SignalType = OpusSignal.OPUS_SIGNAL_MUSIC;
    }

    /// <summary>Push PCM; returns zero or more encoded Opus packets.</summary>
    public List<byte[]> Push(ReadOnlySpan<short> pcm)
    {
        var packets = new List<byte[]>();
        int i = 0;
        while (i < pcm.Length)
        {
            var take = Math.Min(pcm.Length - i, _frame.Length - _fill);
            pcm.Slice(i, take).CopyTo(_frame.AsSpan(_fill));
            _fill += take; i += take;
            if (_fill == _frame.Length)
            {
                int n = _enc.Encode(_frame, 0, FrameSamplesPerChannel, _out, 0, _out.Length);
                packets.Add(_out.AsSpan(0, n).ToArray());
                _fill = 0;
            }
        }
        return packets;
    }
}

/// <summary>Sends captured system audio to the client as AUDIO_FRAME messages.</summary>
public sealed class AudioStreamer : IDisposable
{
    private readonly ITransport _transport;
    private readonly IAudioSource _source;
    private readonly OpusPacketizer _opus = new();
    private uint _pts;
    private readonly ILogger _log;
    public bool Muted { get; set; }

    public AudioStreamer(ITransport transport, IAudioSource source, ILogger? log = null)
    {
        _transport = transport;
        _source = source;
        _log = log ?? NullLogger.Instance;
        _source.Samples += OnSamples;
    }

    public void Start() => _source.Start();
    public void Stop() => _source.Stop();

    private void OnSamples(short[] pcm)
    {
        if (Muted || !_transport.Connected) return;
        try
        {
            foreach (var pkt in _opus.Push(pcm))
            {
                var payload = AudioFrameCodec.Pack(new AudioFrameHeader
                {
                    Codec = AudioCodec.Opus,
                    Channels = OpusPacketizer.Channels,
                    SampleRate = OpusPacketizer.SampleRate,
                    Pts = _pts,
                    Data = pkt,
                });
                _pts += OpusPacketizer.FrameSamplesPerChannel;
                _transport.Send(new Frame(MessageType.AudioFrame, payload));
            }
        }
        catch (Exception ex) { _log.LogDebug(ex, "audio send failed"); }
    }

    public void Dispose()
    {
        _source.Samples -= OnSamples;
        _source.Dispose();
    }
}

/// <summary>WASAPI loopback capture of the default render device (what you hear).</summary>
[SupportedOSPlatform("windows")]
public sealed class WasapiLoopbackSource : IAudioSource
{
    private WasapiLoopbackCapture? _capture;
    private BufferedWaveProvider? _buffer;
    private ISampleProvider? _pipeline;
    public event Action<short[]>? Samples;

    public void Start()
    {
        _capture = new WasapiLoopbackCapture();
        _buffer = new BufferedWaveProvider(_capture.WaveFormat)
        {
            DiscardOnBufferOverflow = true,
            BufferDuration = TimeSpan.FromMilliseconds(200),
            ReadFully = false,
        };
        ISampleProvider sp = _buffer.ToSampleProvider();
        if (sp.WaveFormat.Channels == 1) sp = new MonoToStereoSampleProvider(sp);
        else if (sp.WaveFormat.Channels > 2) sp = new MultiplexingSampleProvider(new[] { sp }, 2);
        if (sp.WaveFormat.SampleRate != OpusPacketizer.SampleRate)
            sp = new WdlResamplingSampleProvider(sp, OpusPacketizer.SampleRate);
        _pipeline = sp;

        _capture.DataAvailable += OnData;
        _capture.StartRecording();
    }

    private void OnData(object? sender, WaveInEventArgs e)
    {
        if (_buffer is null || _pipeline is null) return;
        _buffer.AddSamples(e.Buffer, 0, e.BytesRecorded);
        var floats = new float[4096];
        int read;
        while ((read = _pipeline.Read(floats, 0, floats.Length)) > 0)
        {
            var pcm = new short[read];
            for (int i = 0; i < read; i++)
                pcm[i] = (short)Math.Clamp(floats[i] * 32767f, short.MinValue, short.MaxValue);
            Samples?.Invoke(pcm);
        }
    }

    public void Stop() => _capture?.StopRecording();

    public void Dispose()
    {
        if (_capture is not null) { _capture.DataAvailable -= OnData; _capture.Dispose(); }
        _capture = null;
    }
}

/// <summary>
/// Plays microphone audio received from the phone (AUDIO_FRAME client→host)
/// into a chosen output device — typically a virtual cable (e.g. VB-CABLE)
/// that games/voice chat select as their microphone.
/// </summary>
[SupportedOSPlatform("windows")]
public sealed class MicPassthroughSink : IDisposable
{
    private readonly OpusDecoder _dec = OpusDecoder.Create(OpusPacketizer.SampleRate, 1);
    private readonly BufferedWaveProvider _buffer = new(new WaveFormat(OpusPacketizer.SampleRate, 16, 1))
    {
        DiscardOnBufferOverflow = true,
        BufferDuration = TimeSpan.FromMilliseconds(120),
    };
    private readonly WasapiOut _out;
    private readonly short[] _pcm = new short[5760];

    public MicPassthroughSink(string? deviceNameContains = "CABLE Input")
    {
        using var en = new MMDeviceEnumerator();
        var device = en.EnumerateAudioEndPoints(DataFlow.Render, DeviceState.Active)
                         .FirstOrDefault(d => deviceNameContains != null &&
                                              d.FriendlyName.Contains(deviceNameContains, StringComparison.OrdinalIgnoreCase))
                     ?? en.GetDefaultAudioEndpoint(DataFlow.Render, Role.Communications);
        _out = new WasapiOut(device, AudioClientShareMode.Shared, true, 20);
        _out.Init(_buffer);
        _out.Play();
    }

    public static IReadOnlyList<string> OutputDevices()
    {
        using var en = new MMDeviceEnumerator();
        return en.EnumerateAudioEndPoints(DataFlow.Render, DeviceState.Active).Select(d => d.FriendlyName).ToList();
    }

    public void Push(AudioFrameHeader frame)
    {
        if (frame.Codec == AudioCodec.Opus)
        {
            int n = _dec.Decode(frame.Data, 0, frame.Data.Length, _pcm, 0, _pcm.Length, false);
            var bytes = new byte[n * 2];
            Buffer.BlockCopy(_pcm, 0, bytes, 0, bytes.Length);
            _buffer.AddSamples(bytes, 0, bytes.Length);
        }
        else if (frame.Codec == AudioCodec.Pcm)
        {
            _buffer.AddSamples(frame.Data, 0, frame.Data.Length);
        }
    }

    public void Dispose() => _out.Dispose();
}
