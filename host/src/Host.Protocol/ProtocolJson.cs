using System.Text.Json;
using System.Text.Json.Serialization;

namespace UsbPcGpuBridge.Protocol;

/// <summary>
/// Shared JSON options. The wire format is camelCase with nulls omitted, to
/// match protocol/spec.md, the TypeScript reference, and the Kotlin client.
/// </summary>
public static class ProtocolJson
{
    public static readonly JsonSerializerOptions Options = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        PropertyNameCaseInsensitive = true,
    };

    public static T Parse<T>(Frame frame)
        => JsonSerializer.Deserialize<T>(frame.Payload, Options)
           ?? throw new InvalidDataException($"empty {typeof(T).Name} payload");

    public static string Serialize<T>(T value) => JsonSerializer.Serialize(value, Options);
}
