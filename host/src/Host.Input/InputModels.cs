using System.Text.Json;
using UsbPcGpuBridge.Protocol;

namespace UsbPcGpuBridge.Input;

public enum TouchAction { Down, Move, Up, Cancel }

public abstract record TypedInput(long Ts, int Seq);
public sealed record TouchInput(long Ts, int Seq, int PointerId, double X, double Y, TouchAction Action, double Pressure) : TypedInput(Ts, Seq);
public sealed record MouseInput(long Ts, int Seq, double Dx, double Dy, int Buttons, double Wheel, double? AbsX, double? AbsY) : TypedInput(Ts, Seq);
public sealed record KeyInput(long Ts, int Seq, int KeyCode, bool Down, int Modifiers) : TypedInput(Ts, Seq);
public sealed record GyroInput(long Ts, int Seq, double Ax, double Ay, double Az, double Gx, double Gy, double Gz) : TypedInput(Ts, Seq);
public sealed record BatteryInput(long Ts, int Seq, double Level, double TempC, bool Charging) : TypedInput(Ts, Seq);

public sealed record GamepadAxes(double Lx, double Ly, double Rx, double Ry, double Lt, double Rt);

[Flags]
public enum GamepadButtons
{
    None = 0, A = 1 << 0, B = 1 << 1, X = 1 << 2, Y = 1 << 3, Lb = 1 << 4, Rb = 1 << 5,
    Start = 1 << 6, Select = 1 << 7, Home = 1 << 8, L3 = 1 << 9, R3 = 1 << 10,
    Up = 1 << 11, Down = 1 << 12, Left = 1 << 13, Right = 1 << 14,
}

public sealed record GamepadInput(long Ts, int Seq, int DeviceId, GamepadAxes Axes, GamepadButtons Buttons) : TypedInput(Ts, Seq);

/// <summary>Validates and converts wire <see cref="InputEvent"/>s into typed records.</summary>
public static class InputParser
{
    private static readonly (string Name, GamepadButtons Flag)[] ButtonNames =
    {
        ("a", GamepadButtons.A), ("b", GamepadButtons.B), ("x", GamepadButtons.X), ("y", GamepadButtons.Y),
        ("lb", GamepadButtons.Lb), ("rb", GamepadButtons.Rb), ("start", GamepadButtons.Start),
        ("select", GamepadButtons.Select), ("home", GamepadButtons.Home), ("l3", GamepadButtons.L3),
        ("r3", GamepadButtons.R3), ("up", GamepadButtons.Up), ("down", GamepadButtons.Down),
        ("left", GamepadButtons.Left), ("right", GamepadButtons.Right),
    };

    /// <summary>Returns null for malformed / unknown events (never throws on bad input).</summary>
    public static TypedInput? Parse(InputEvent e)
    {
        try
        {
            var d = e.Data;
            if (d.ValueKind != JsonValueKind.Object) return null;
            return e.Kind switch
            {
                "touch" => new TouchInput(e.Ts, e.Seq,
                    Int(d, "pointerId"), Clamp01(Num(d, "x")), Clamp01(Num(d, "y")),
                    Str(d, "action") switch
                    {
                        "down" => TouchAction.Down, "move" => TouchAction.Move,
                        "up" => TouchAction.Up, _ => TouchAction.Cancel,
                    },
                    Clamp01(Num(d, "pressure", 1))),
                "mouse" => new MouseInput(e.Ts, e.Seq, Num(d, "dx"), Num(d, "dy"), Int(d, "buttons"), Num(d, "wheel"),
                    d.TryGetProperty("x", out var ax) ? Clamp01(ax.GetDouble()) : null,
                    d.TryGetProperty("y", out var ay) ? Clamp01(ay.GetDouble()) : null),
                "key" => new KeyInput(e.Ts, e.Seq, Int(d, "keyCode"), Bool(d, "down"), Int(d, "modifiers")),
                "gamepad" => ParseGamepad(e, d),
                "gyro" => new GyroInput(e.Ts, e.Seq, Num(d, "ax"), Num(d, "ay"), Num(d, "az"), Num(d, "gx"), Num(d, "gy"), Num(d, "gz")),
                "battery" => new BatteryInput(e.Ts, e.Seq, Clamp01(Num(d, "level")), Num(d, "tempC"), Bool(d, "charging")),
                _ => null,
            };
        }
        catch (Exception ex) when (ex is InvalidOperationException or FormatException or KeyNotFoundException)
        {
            return null;
        }
    }

    private static GamepadInput ParseGamepad(InputEvent e, JsonElement d)
    {
        var axes = d.TryGetProperty("axes", out var a) && a.ValueKind == JsonValueKind.Object
            ? new GamepadAxes(Axis(a, "lx"), Axis(a, "ly"), Axis(a, "rx"), Axis(a, "ry"),
                              Clamp01(Num(a, "lt")), Clamp01(Num(a, "rt")))
            : new GamepadAxes(0, 0, 0, 0, 0, 0);
        var buttons = GamepadButtons.None;
        if (d.TryGetProperty("buttons", out var b) && b.ValueKind == JsonValueKind.Object)
            foreach (var (name, flag) in ButtonNames)
                if (b.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.True) buttons |= flag;
        return new GamepadInput(e.Ts, e.Seq, Int(d, "deviceId"), axes, buttons);
    }

    private static double Num(JsonElement d, string k, double def = 0)
        => d.TryGetProperty(k, out var v) && v.ValueKind == JsonValueKind.Number ? v.GetDouble() : def;
    private static int Int(JsonElement d, string k) => (int)Num(d, k);
    private static bool Bool(JsonElement d, string k) => d.TryGetProperty(k, out var v) && v.ValueKind == JsonValueKind.True;
    private static string Str(JsonElement d, string k) => d.TryGetProperty(k, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString()! : "";
    private static double Clamp01(double v) => double.IsFinite(v) ? Math.Clamp(v, 0, 1) : 0;
    private static double Axis(JsonElement d, string k) { var v = Num(d, k); return double.IsFinite(v) ? Math.Clamp(v, -1, 1) : 0; }
}
