namespace UsbPcGpuBridge.Input;

/// <summary>Injects input into the host OS. Implementations must be thread-safe.</summary>
public interface IGamepadSink : IDisposable
{
    bool Available { get; }
    void Submit(int deviceId, GamepadAxes axes, GamepadButtons buttons);
    void Release(int deviceId);
}

public interface IPointerSink
{
    void MoveAbsolute(double nx, double ny);
    void MoveRelative(int dx, int dy);
    void Button(int button, bool down);
    void Wheel(double delta);
}

public interface IKeyboardSink
{
    void Key(ushort vk, bool down);
}
