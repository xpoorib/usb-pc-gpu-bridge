using System.Text.Json;
using System.Text.Json.Serialization;

namespace UsbPcGpuBridge.Config;

/// <summary>
/// Persistent store for stream profiles. Profiles are kept in a single JSON
/// document under the user's local app-data directory. No credentials are ever
/// stored here.
/// </summary>
public sealed class ProfileStore
{
    private static readonly JsonSerializerOptions JsonOpts = new()
    {
        WriteIndented = true,
        Converters = { new JsonStringEnumConverter() },
    };

    private readonly string _filePath;
    private readonly object _gate = new();

    public ProfileStore(string? directory = null)
    {
        var dir = directory
            ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                            "UsbPcGpuBridge");
        Directory.CreateDirectory(dir);
        _filePath = Path.Combine(dir, "profiles.json");
    }

    public List<StreamProfile> LoadAll()
    {
        lock (_gate)
        {
            if (!File.Exists(_filePath)) return new List<StreamProfile>();
            try
            {
                var json = File.ReadAllText(_filePath);
                return JsonSerializer.Deserialize<List<StreamProfile>>(json, JsonOpts) ?? new();
            }
            catch (JsonException)
            {
                // Corrupt file → start fresh rather than crashing the app.
                return new List<StreamProfile>();
            }
        }
    }

    public void SaveAll(IEnumerable<StreamProfile> profiles)
    {
        lock (_gate)
        {
            var json = JsonSerializer.Serialize(profiles.ToList(), JsonOpts);
            File.WriteAllText(_filePath, json);
        }
    }

    public StreamProfile? Get(string id) => LoadAll().FirstOrDefault(p => p.Id == id);

    public void Upsert(StreamProfile profile)
    {
        var all = LoadAll();
        var idx = all.FindIndex(p => p.Id == profile.Id);
        profile.UpdatedAt = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        if (idx >= 0) all[idx] = profile; else all.Add(profile);
        SaveAll(all);
    }

    public void Delete(string id)
    {
        var all = LoadAll();
        all.RemoveAll(p => p.Id == id);
        SaveAll(all);
    }
}
