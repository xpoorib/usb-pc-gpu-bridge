using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using Nefarius.ViGEm.Client;
using Nefarius.ViGEm.Client.Targets;
using Nefarius.ViGEm.Client.Targets.Xbox360;

namespace UsbPcGpuBridge.Input;

/// <summary>Mouse + keyboard injection via Win32 SendInput.</summary>
[SupportedOSPlatform("windows")]
public sealed class SendInputSink : IPointerSink, IKeyboardSink
{
    private const uint INPUT_MOUSE = 0, INPUT_KEYBOARD = 1;
    private const uint MOUSEEVENTF_MOVE = 0x0001, MOUSEEVENTF_LEFTDOWN = 0x0002, MOUSEEVENTF_LEFTUP = 0x0004,
        MOUSEEVENTF_RIGHTDOWN = 0x0008, MOUSEEVENTF_RIGHTUP = 0x0010, MOUSEEVENTF_MIDDLEDOWN = 0x0020,
        MOUSEEVENTF_MIDDLEUP = 0x0040, MOUSEEVENTF_WHEEL = 0x0800, MOUSEEVENTF_VIRTUALDESK = 0x4000,
        MOUSEEVENTF_ABSOLUTE = 0x8000;
    private const uint KEYEVENTF_EXTENDEDKEY = 0x0001, KEYEVENTF_KEYUP = 0x0002;

    [StructLayout(LayoutKind.Sequential)]
    private struct MOUSEINPUT { public int dx, dy; public uint mouseData, dwFlags, time; public nint dwExtraInfo; }
    [StructLayout(LayoutKind.Sequential)]
    private struct KEYBDINPUT { public ushort wVk, wScan; public uint dwFlags, time; public nint dwExtraInfo; }
    [StructLayout(LayoutKind.Explicit)]
    private struct InputUnion { [FieldOffset(0)] public MOUSEINPUT mi; [FieldOffset(0)] public KEYBDINPUT ki; }
    [StructLayout(LayoutKind.Sequential)]
    private struct INPUT { public uint type; public InputUnion u; }

    [DllImport("user32.dll", SetLastError = true)]
    private static extern uint SendInput(uint nInputs, INPUT[] pInputs, int cbSize);
    [DllImport("user32.dll")]
    private static extern uint MapVirtualKey(uint uCode, uint uMapType);

    private static void Send(INPUT input) => SendInput(1, new[] { input }, Marshal.SizeOf<INPUT>());

    public void MoveAbsolute(double nx, double ny)
    {
        var (x, y) = InputMath.ToAbsolute(nx, ny);
        Send(new INPUT { type = INPUT_MOUSE, u = { mi = { dx = x, dy = y, dwFlags = MOUSEEVENTF_MOVE | MOUSEEVENTF_ABSOLUTE | MOUSEEVENTF_VIRTUALDESK } } });
    }

    public void MoveRelative(int dx, int dy)
        => Send(new INPUT { type = INPUT_MOUSE, u = { mi = { dx = dx, dy = dy, dwFlags = MOUSEEVENTF_MOVE } } });

    public void Button(int button, bool down)
    {
        uint flag = button switch
        {
            0 => down ? MOUSEEVENTF_LEFTDOWN : MOUSEEVENTF_LEFTUP,
            1 => down ? MOUSEEVENTF_RIGHTDOWN : MOUSEEVENTF_RIGHTUP,
            _ => down ? MOUSEEVENTF_MIDDLEDOWN : MOUSEEVENTF_MIDDLEUP,
        };
        Send(new INPUT { type = INPUT_MOUSE, u = { mi = { dwFlags = flag } } });
    }

    public void Wheel(double delta)
        => Send(new INPUT { type = INPUT_MOUSE, u = { mi = { mouseData = unchecked((uint)(int)Math.Round(delta * 120)), dwFlags = MOUSEEVENTF_WHEEL } } });

    public void Key(ushort vk, bool down)
    {
        uint flags = (down ? 0u : KEYEVENTF_KEYUP) | (KeyMap.IsExtended(vk) ? KEYEVENTF_EXTENDEDKEY : 0u);
        // Include the scan code: many DirectInput/raw-input games ignore VK-only events.
        var scan = (ushort)MapVirtualKey(vk, 0);
        Send(new INPUT { type = INPUT_KEYBOARD, u = { ki = { wVk = vk, wScan = scan, dwFlags = flags } } });
    }
}

/// <summary>Virtual Xbox 360 controllers via the ViGEmBus driver (one per client gamepad).</summary>
[SupportedOSPlatform("windows")]
public sealed class ViGEmGamepadSink : IGamepadSink
{
    private readonly ViGEmClient? _client;
    private readonly Dictionary<int, IXbox360Controller> _pads = new();
    private readonly object _gate = new();
    public bool Available => _client is not null;
    public string? UnavailableReason { get; }

    public ViGEmGamepadSink()
    {
        try { _client = new ViGEmClient(); }
        catch (Exception ex) { UnavailableReason = $"ViGEmBus driver not installed ({ex.GetType().Name})"; }
    }

    private static readonly (GamepadButtons Flag, Xbox360Button Button)[] Buttons =
    {
        (GamepadButtons.A, Xbox360Button.A), (GamepadButtons.B, Xbox360Button.B),
        (GamepadButtons.X, Xbox360Button.X), (GamepadButtons.Y, Xbox360Button.Y),
        (GamepadButtons.Lb, Xbox360Button.LeftShoulder), (GamepadButtons.Rb, Xbox360Button.RightShoulder),
        (GamepadButtons.Start, Xbox360Button.Start), (GamepadButtons.Select, Xbox360Button.Back),
        (GamepadButtons.Home, Xbox360Button.Guide), (GamepadButtons.L3, Xbox360Button.LeftThumb),
        (GamepadButtons.R3, Xbox360Button.RightThumb), (GamepadButtons.Up, Xbox360Button.Up),
        (GamepadButtons.Down, Xbox360Button.Down), (GamepadButtons.Left, Xbox360Button.Left),
        (GamepadButtons.Right, Xbox360Button.Right),
    };

    public void Submit(int deviceId, GamepadAxes axes, GamepadButtons buttons)
    {
        if (_client is null) return;
        lock (_gate)
        {
            if (!_pads.TryGetValue(deviceId, out var pad))
            {
                pad = _client.CreateXbox360Controller();
                pad.AutoSubmitReport = false;
                pad.Connect();
                _pads[deviceId] = pad;
            }
            foreach (var (flag, btn) in Buttons) pad.SetButtonState(btn, (buttons & flag) != 0);
            pad.SetAxisValue(Xbox360Axis.LeftThumbX, InputMath.ToXInputAxis(axes.Lx));
            pad.SetAxisValue(Xbox360Axis.LeftThumbY, InputMath.ToXInputAxis(-axes.Ly)); // Android Y is down-positive
            pad.SetAxisValue(Xbox360Axis.RightThumbX, InputMath.ToXInputAxis(axes.Rx));
            pad.SetAxisValue(Xbox360Axis.RightThumbY, InputMath.ToXInputAxis(-axes.Ry));
            pad.SetSliderValue(Xbox360Slider.LeftTrigger, InputMath.ToXInputTrigger(axes.Lt));
            pad.SetSliderValue(Xbox360Slider.RightTrigger, InputMath.ToXInputTrigger(axes.Rt));
            pad.SubmitReport();
        }
    }

    public void Release(int deviceId)
    {
        lock (_gate)
        {
            if (_pads.Remove(deviceId, out var pad)) { try { pad.Disconnect(); } catch { } }
        }
    }

    public void Dispose()
    {
        lock (_gate)
        {
            foreach (var p in _pads.Values) { try { p.Disconnect(); } catch { } }
            _pads.Clear();
        }
        _client?.Dispose();
    }
}
