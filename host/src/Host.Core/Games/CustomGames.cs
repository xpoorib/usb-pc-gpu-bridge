using System.Security.Cryptography;
using UsbPcGpuBridge.Config;

namespace UsbPcGpuBridge.Core.Games;

/// <summary>
/// User-added titles (any .exe). They are persisted as <see cref="StreamProfile"/>s whose
/// <c>GameId</c> starts with <see cref="Prefix"/>, so the launch config, quality and controller
/// settings for a custom game all live in one place (profiles.json).
/// </summary>
public static class CustomGames
{
    public const string Prefix = "custom:";
    public const string Type = "custom";

    /// <summary>Stable id derived from the executable path, so re-adding the same exe updates it in place.</summary>
    public static string IdFor(string exePath)
    {
        var normalized = Path.GetFullPath(exePath).ToUpperInvariant();
        var hash = SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(normalized));
        return Prefix + Convert.ToHexString(hash, 0, 6).ToLowerInvariant();
    }

    public static StreamProfile CreateProfile(string exePath, string? displayName, long nowMs)
    {
        if (string.IsNullOrWhiteSpace(exePath)) throw new ArgumentException("Executable path is required", nameof(exePath));
        var full = Path.GetFullPath(exePath);
        if (!full.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
            throw new ArgumentException("Only .exe files can be added", nameof(exePath));
        var id = IdFor(full);
        var name = string.IsNullOrWhiteSpace(displayName) ? Path.GetFileNameWithoutExtension(full) : displayName.Trim();
        return new StreamProfile
        {
            Id = id,
            GameId = id,
            Name = name,
            Launch = new LaunchConfig { Type = LaunchType.Exe, Target = full, Cwd = Path.GetDirectoryName(full) },
            CreatedAt = nowMs,
            UpdatedAt = nowMs,
        };
    }

    /// <summary>Library entries for custom profiles, skipping ids already discovered elsewhere.</summary>
    public static IEnumerable<InstalledGame> FromProfiles(IEnumerable<StreamProfile> profiles, IEnumerable<InstalledGame> discovered)
    {
        var known = discovered.Select(g => g.Id).ToHashSet(StringComparer.Ordinal);
        foreach (var p in profiles)
        {
            if (p.GameId is not { } id || !id.StartsWith(Prefix, StringComparison.Ordinal) || !known.Add(id)) continue;
            if (p.Launch.Type is not (LaunchType.Exe or LaunchType.Custom) || string.IsNullOrWhiteSpace(p.Launch.Target)) continue;
            yield return new InstalledGame(id, string.IsNullOrWhiteSpace(p.Name) ? id : p.Name, Type, p.Launch.Target, p.Launch.Cwd);
        }
    }
}
