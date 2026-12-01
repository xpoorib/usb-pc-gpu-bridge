namespace UsbPcGpuBridge.Input;

/// <summary>Stick shaping: radial dead zone, anti-dead zone and response curve.</summary>
public static class InputMath
{
    /// <summary>
    /// Radial dead zone with rescale so output ramps smoothly from 0 at the
    /// dead-zone edge to 1 at full deflection (no "jump" past the dead zone).
    /// </summary>
    public static (double X, double Y) RadialDeadZone(double x, double y, double deadZone, double curve = 1.0)
    {
        var mag = Math.Sqrt(x * x + y * y);
        if (mag <= deadZone || mag == 0) return (0, 0);
        var clamped = Math.Min(1.0, mag);
        var scaled = (clamped - deadZone) / (1 - deadZone);
        scaled = Math.Pow(scaled, curve);
        return (x / mag * scaled, y / mag * scaled);
    }

    public static double TriggerDeadZone(double v, double deadZone)
        => v <= deadZone ? 0 : Math.Min(1, (v - deadZone) / (1 - deadZone));

    public static short ToXInputAxis(double v) => (short)Math.Round(Math.Clamp(v, -1, 1) * 32767);
    public static byte ToXInputTrigger(double v) => (byte)Math.Round(Math.Clamp(v, 0, 1) * 255);

    /// <summary>
    /// Gyro aiming: converts angular velocity (rad/s) into right-stick deflection.
    /// </summary>
    public static (double X, double Y) GyroToStick(double gx, double gy, double sensitivity, double smoothingDeadband = 0.02)
    {
        double sx = Math.Abs(gy) < smoothingDeadband ? 0 : -gy * sensitivity;
        double sy = Math.Abs(gx) < smoothingDeadband ? 0 : -gx * sensitivity;
        return (Math.Clamp(sx, -1, 1), Math.Clamp(sy, -1, 1));
    }

    /// <summary>Maps a normalized point to the 0..65535 virtual-desktop space used by SendInput.</summary>
    public static (int X, int Y) ToAbsolute(double nx, double ny)
        => ((int)Math.Round(Math.Clamp(nx, 0, 1) * 65535), (int)Math.Round(Math.Clamp(ny, 0, 1) * 65535));
}
