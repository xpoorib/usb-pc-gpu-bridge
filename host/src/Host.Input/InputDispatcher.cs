using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using UsbPcGpuBridge.Protocol;

namespace UsbPcGpuBridge.Input;

public sealed class InputOptions
{
    public double StickDeadZone { get; set; } = 0.12;
    public double TriggerDeadZone { get; set; } = 0.05;
    public double StickCurve { get; set; } = 1.0;
    /// <summary>Touch acts as an absolute mouse (tap = click). Disable for touch-native games.</summary>
    public bool TouchAsMouse { get; set; } = true;
    public bool GyroAim { get; set; }
    public double GyroSensitivity { get; set; } = 0.35;
}

/// <summary>
/// Routes client input to OS sinks. Drops stale out-of-order continuous events
/// (moves/axes) because applying an older position after a newer one causes
/// visible jitter; discrete events (key/button edges) are always applied.
/// </summary>
public sealed class InputDispatcher
{
    private readonly IGamepadSink? _pad;
    private readonly IPointerSink? _pointer;
    private readonly IKeyboardSink? _keys;
    private readonly ILogger _log;
    private int _lastContinuousSeq = -1;
    private int _primaryPointer = -1;
    /// <summary>Last applied state per client gamepad (0 = on-screen pad, 1..4 = physical pads).</summary>
    private readonly Dictionary<int, (GamepadAxes Axes, GamepadButtons Buttons)> _padState = new();
    /// <summary>Pad that most recently sent input; gyro aim is mixed into this one.</summary>
    private int _activePad;
    /// <summary>XInput exposes at most four controllers.</summary>
    public const int MaxPads = 4;
    private int _mouseButtons;
    private readonly HashSet<ushort> _heldKeys = new();

    public InputOptions Options { get; } = new();
    public BatteryInput? LastBattery { get; private set; }
    public long Applied { get; private set; }
    public long DroppedStale { get; private set; }

    public InputDispatcher(IGamepadSink? pad, IPointerSink? pointer, IKeyboardSink? keys, ILogger? log = null)
    {
        _pad = pad; _pointer = pointer; _keys = keys;
        _log = log ?? NullLogger.Instance;
    }

    /// <summary>Returns true if the event was applied (used to decide INPUT_ACK).</summary>
    public bool Dispatch(InputEvent e)
    {
        var input = InputParser.Parse(e);
        if (input is null) return false;

        // Button edges on mouse events are discrete and must never be stale-dropped.
        bool continuous = input is MouseInput mi ? mi.Buttons == _mouseButtons
            : input is GyroInput or TouchInput { Action: TouchAction.Move };
        if (continuous)
        {
            if (input.Seq <= _lastContinuousSeq && _lastContinuousSeq - input.Seq < 10_000) { DroppedStale++; return false; }
            _lastContinuousSeq = input.Seq;
        }

        switch (input)
        {
            case TouchInput t when Options.TouchAsMouse && _pointer is not null:
                HandleTouch(t);
                break;
            case MouseInput m when _pointer is not null:
                if (m.AbsX is { } ax && m.AbsY is { } ay) _pointer.MoveAbsolute(ax, ay);
                else if (m.Dx != 0 || m.Dy != 0) _pointer.MoveRelative((int)Math.Round(m.Dx), (int)Math.Round(m.Dy));
                if (m.Wheel != 0) _pointer.Wheel(m.Wheel);
                if (m.Buttons != _mouseButtons)
                {
                    // bit0 = left, bit1 = right, bit2 = middle (spec §4.9)
                    for (int bit = 0; bit < 3; bit++)
                    {
                        bool was = (_mouseButtons & (1 << bit)) != 0, now = (m.Buttons & (1 << bit)) != 0;
                        if (was != now) _pointer.Button(bit, now);
                    }
                    _mouseButtons = m.Buttons;
                }
                break;
            case KeyInput k when _keys is not null:
                if (KeyMap.ToVirtualKey(k.KeyCode) is { } vk)
                {
                    _keys.Key(vk, k.Down);
                    if (k.Down) _heldKeys.Add(vk); else _heldKeys.Remove(vk);
                }
                break;
            case GamepadInput g when _pad is not null:
                var (lx, ly) = InputMath.RadialDeadZone(g.Axes.Lx, g.Axes.Ly, Options.StickDeadZone, Options.StickCurve);
                var (rx, ry) = InputMath.RadialDeadZone(g.Axes.Rx, g.Axes.Ry, Options.StickDeadZone, Options.StickCurve);
                if (!_padState.ContainsKey(g.DeviceId) && _padState.Count >= MaxPads)
                {
                    _log.LogDebug("Ignoring gamepad {Id}: {Max} pads already active", g.DeviceId, MaxPads);
                    return false;
                }
                var axes = new GamepadAxes(lx, ly, rx, ry,
                    InputMath.TriggerDeadZone(g.Axes.Lt, Options.TriggerDeadZone),
                    InputMath.TriggerDeadZone(g.Axes.Rt, Options.TriggerDeadZone));
                _padState[g.DeviceId] = (axes, g.Buttons);
                _activePad = g.DeviceId;
                _pad.Submit(g.DeviceId, axes, g.Buttons);
                break;
            case GyroInput gy when Options.GyroAim && _pad is not null:
                var (sx, sy) = InputMath.GyroToStick(gy.Gx, gy.Gy, Options.GyroSensitivity);
                var (baseAxes, baseButtons) = _padState.TryGetValue(_activePad, out var st)
                    ? st : (new GamepadAxes(0, 0, 0, 0, 0, 0), GamepadButtons.None);
                if (!_padState.ContainsKey(_activePad)) _padState[_activePad] = (baseAxes, baseButtons);
                _pad.Submit(_activePad, baseAxes with { Rx = Math.Clamp(baseAxes.Rx + sx, -1, 1), Ry = Math.Clamp(baseAxes.Ry + sy, -1, 1) }, baseButtons);
                break;
            case BatteryInput b:
                LastBattery = b;
                break;
            default:
                return false;
        }
        Applied++;
        return true;
    }

    private void HandleTouch(TouchInput t)
    {
        // Only the first finger drives the cursor; a second finger tap = right click.
        switch (t.Action)
        {
            case TouchAction.Down when _primaryPointer < 0:
                _primaryPointer = t.PointerId;
                _pointer!.MoveAbsolute(t.X, t.Y);
                _pointer.Button(0, true);
                break;
            case TouchAction.Down:
                _pointer!.Button(1, true);
                _pointer.Button(1, false);
                break;
            case TouchAction.Move when t.PointerId == _primaryPointer:
                _pointer!.MoveAbsolute(t.X, t.Y);
                break;
            case TouchAction.Up or TouchAction.Cancel when t.PointerId == _primaryPointer:
                _pointer!.MoveAbsolute(t.X, t.Y);
                _pointer.Button(0, false);
                _primaryPointer = -1;
                break;
        }
    }

    /// <summary>Release everything — called on disconnect so no key/button stays stuck.</summary>
    public void ReleaseAll()
    {
        if (_primaryPointer >= 0) { _pointer?.Button(0, false); _primaryPointer = -1; }
        for (int bit = 0; bit < 3; bit++) if ((_mouseButtons & (1 << bit)) != 0) _pointer?.Button(bit, false);
        _mouseButtons = 0;
        foreach (var id in _padState.Keys) _pad?.Release(id);
        _padState.Clear();
        _activePad = 0;
        foreach (var vk in _heldKeys) _keys?.Key(vk, false);
        _heldKeys.Clear();
        _lastContinuousSeq = -1;
    }
}
