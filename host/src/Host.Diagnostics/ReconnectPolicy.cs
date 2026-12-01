namespace UsbPcGpuBridge.Diagnostics;

public enum ReconnectPhase { Idle, Connecting, Connected, Retrying, Exhausted }

/// <summary>
/// Port of tools/src/reconnect.ts. Exponential backoff with full jitter, a
/// maximum attempt budget, and a session keep-warm window so a quick USB blip
/// does not force a full re-pair.
/// </summary>
public sealed class ReconnectPolicy
{
    private readonly ReconnectOptions _o;
    private readonly Func<double> _jitter;
    public int Attempt { get; private set; }
    public ReconnectPhase Phase { get; private set; } = ReconnectPhase.Idle;
    private long _lastDisconnectAt;

    public ReconnectPolicy(ReconnectOptions? opts = null, Func<double>? jitter = null)
    {
        _o = opts ?? ReconnectOptions.Default;
        _jitter = jitter ?? Random.Shared.NextDouble;
    }

    /// <summary>Compute the wait (ms) before the next attempt, or null if exhausted.</summary>
    public int? NextDelay()
    {
        if (Attempt >= _o.MaxAttempts)
        {
            Phase = ReconnectPhase.Exhausted;
            return null;
        }
        var exp = Math.Min(_o.MaxMs, (int)(_o.BaseMs * Math.Pow(2, Attempt - 1)));
        return (int)Math.Round(exp * _jitter());
    }

    public void OnAttempt()
    {
        Attempt++;
        Phase = Attempt == 1 ? ReconnectPhase.Connecting : ReconnectPhase.Retrying;
    }

    public void OnConnected()
    {
        Attempt = 0;
        Phase = ReconnectPhase.Connected;
    }

    public int? OnFailure(long nowMs)
    {
        _lastDisconnectAt = nowMs;
        var delay = NextDelay();
        return delay;
    }

    public bool IsSessionWarm(long nowMs) => nowMs - _lastDisconnectAt <= _o.ResumeGraceMs;

    public void Reset()
    {
        Attempt = 0;
        Phase = ReconnectPhase.Idle;
        _lastDisconnectAt = 0;
    }
}

public sealed class ReconnectOptions
{
    public int BaseMs { get; init; } = 250;
    public int MaxMs { get; init; } = 8000;
    public int MaxAttempts { get; init; } = 20;
    public int ResumeGraceMs { get; init; } = 8000;

    public static readonly ReconnectOptions Default = new();
}
