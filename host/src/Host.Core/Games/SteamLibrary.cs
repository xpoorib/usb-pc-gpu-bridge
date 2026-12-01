using System.Runtime.Versioning;
using System.Text.RegularExpressions;
using Microsoft.Win32;

namespace UsbPcGpuBridge.Core.Games;

public sealed record InstalledGame(string Id, string Name, string Type, string Target, string? InstallDir)
{
    /// <summary>User-added title (removable from the library).</summary>
    public bool IsCustom => Type == CustomGames.Type;
}

/// <summary>Discovers installed Steam games from libraryfolders.vdf + appmanifest_*.acf.</summary>
public static partial class SteamLibrary
{
    [GeneratedRegex("\"(?<k>[^\"]+)\"\\s+\"(?<v>(?:[^\"\\\\]|\\\\.)*)\"")]
    private static partial Regex KeyValue();

    /// <summary>Minimal Valve KeyValues reader: returns every "key" "value" pair in document order.</summary>
    public static IEnumerable<(string Key, string Value)> ParsePairs(string vdf)
    {
        foreach (Match m in KeyValue().Matches(vdf))
            yield return (m.Groups["k"].Value, m.Groups["v"].Value.Replace("\\\\", "\\"));
    }

    public static List<string> LibraryPaths(string libraryFoldersVdf)
        => ParsePairs(libraryFoldersVdf).Where(p => p.Key.Equals("path", StringComparison.OrdinalIgnoreCase))
                                         .Select(p => p.Value).Distinct(StringComparer.OrdinalIgnoreCase).ToList();

    public static InstalledGame? ParseManifest(string acf, string libraryPath)
    {
        string? appId = null, name = null, dir = null;
        foreach (var (k, v) in ParsePairs(acf))
        {
            if (k == "appid" && appId is null) appId = v;
            else if (k == "name" && name is null) name = v;
            else if (k == "installdir" && dir is null) dir = v;
        }
        if (appId is null || name is null) return null;
        // Skip runtimes/redistributables that show up as "apps".
        if (name.StartsWith("Steamworks Common", StringComparison.OrdinalIgnoreCase) ||
            name.StartsWith("Proton", StringComparison.OrdinalIgnoreCase) ||
            name.Contains("Redistributable", StringComparison.OrdinalIgnoreCase)) return null;
        return new InstalledGame($"steam:{appId}", name, "steam", appId,
            dir is null ? null : Path.Combine(libraryPath, "steamapps", "common", dir));
    }

    [SupportedOSPlatform("windows")]
    public static string? SteamPath()
        => Registry.GetValue(@"HKEY_CURRENT_USER\Software\Valve\Steam", "SteamPath", null) as string;

    public static List<InstalledGame> Discover(string? steamPath)
    {
        var games = new List<InstalledGame>();
        if (string.IsNullOrEmpty(steamPath)) return games;
        var vdf = Path.Combine(steamPath, "steamapps", "libraryfolders.vdf");
        var libs = File.Exists(vdf) ? LibraryPaths(File.ReadAllText(vdf)) : new List<string> { steamPath };
        foreach (var lib in libs)
        {
            var apps = Path.Combine(lib, "steamapps");
            if (!Directory.Exists(apps)) continue;
            foreach (var acf in Directory.EnumerateFiles(apps, "appmanifest_*.acf"))
            {
                try { if (ParseManifest(File.ReadAllText(acf), lib) is { } g) games.Add(g); }
                catch (IOException) { }
            }
        }
        return games.OrderBy(g => g.Name, StringComparer.OrdinalIgnoreCase).ToList();
    }
}

/// <summary>Well-known emulators detected in their default install locations.</summary>
public static class EmulatorCatalog
{
    public sealed record Emulator(string Id, string Name, string[] RelativeExePaths);

    public static readonly Emulator[] Known =
    {
        new("retroarch", "RetroArch", new[] { @"RetroArch-Win64\retroarch.exe", @"RetroArch\retroarch.exe" }),
        new("dolphin", "Dolphin", new[] { @"Dolphin\Dolphin.exe", @"Dolphin-x64\Dolphin.exe" }),
        new("pcsx2", "PCSX2", new[] { @"PCSX2\pcsx2-qt.exe", @"PCSX2\pcsx2.exe" }),
        new("ppsspp", "PPSSPP", new[] { @"PPSSPP\PPSSPPWindows64.exe" }),
        new("duckstation", "DuckStation", new[] { @"DuckStation\duckstation-qt-x64-ReleaseLTCG.exe" }),
        new("cemu", "Cemu", new[] { @"Cemu\Cemu.exe" }),
        new("rpcs3", "RPCS3", new[] { @"RPCS3\rpcs3.exe" }),
    };

    public static List<InstalledGame> Discover(IEnumerable<string>? roots = null)
    {
        roots ??= new[]
        {
            Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
            Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86),
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            @"C:\Emulators",
        };
        var found = new List<InstalledGame>();
        foreach (var emu in Known)
            foreach (var root in roots.Where(r => !string.IsNullOrEmpty(r)))
            {
                var hit = emu.RelativeExePaths.Select(p => Path.Combine(root, p)).FirstOrDefault(File.Exists);
                if (hit is null) continue;
                found.Add(new InstalledGame($"emu:{emu.Id}", emu.Name, "emu", hit, Path.GetDirectoryName(hit)));
                break;
            }
        return found;
    }
}
