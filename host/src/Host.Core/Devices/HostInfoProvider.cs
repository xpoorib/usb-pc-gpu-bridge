using System.Runtime.Versioning;
using Microsoft.Win32;
using UsbPcGpuBridge.Encoding;
using UsbPcGpuBridge.Protocol;

namespace UsbPcGpuBridge.Core.Devices;

/// <summary>Builds the HOST_INFO advertisement (GPU, encoders, audio, games).</summary>
public static class HostInfoProvider
{
    public static async Task<HostInfo> BuildAsync(EncoderFactory encoders, IEnumerable<GameEntry> games, int usbThroughputKbps)
    {
        var gpuName = OperatingSystem.IsWindows() ? PrimaryGpuName() : "Unknown GPU";
        var vendor = EncoderProbe.VendorFromName(gpuName);
        var available = await encoders.AvailableAsync();
        var usable = EncoderProbe.Candidates(available, VideoCodec.Av1, vendor)
            .Concat(EncoderProbe.Candidates(available, VideoCodec.Hevc, vendor))
            .Select(c => c.FfmpegName).Distinct().ToList();

        return new HostInfo
        {
            HostName = Environment.MachineName,
            Gpu = new GpuInfo
            {
                Vendor = vendor.ToString().ToLowerInvariant(),
                Name = gpuName,
                Encoders = usable.Where(n => !n.StartsWith("lib")).ToList(),
            },
            Encoders = usable,
            Audio = new AudioInfo { SampleRates = new() { 48000 }, Codecs = new() { "opus", "pcm" } },
            MaxBitrateKbps = 120_000,
            Games = games.ToList(),
            Usb = new UsbInfo { Interface = "adb-reverse", ThroughputKbps = usbThroughputKbps },
        };
    }

    /// <summary>Reads the display adapter names from the registry (no WMI dependency).</summary>
    [SupportedOSPlatform("windows")]
    public static string PrimaryGpuName()
    {
        const string cls = @"SYSTEM\CurrentControlSet\Control\Class\{4d36e968-e325-11ce-bfc1-08002be10318}";
        try
        {
            using var key = Registry.LocalMachine.OpenSubKey(cls);
            if (key is null) return "Unknown GPU";
            var names = key.GetSubKeyNames()
                .Select(n => { try { return key.OpenSubKey(n)?.GetValue("DriverDesc") as string; } catch { return null; } })
                .Where(n => !string.IsNullOrEmpty(n)).Cast<string>().ToList();
            // Prefer a discrete GPU when the laptop also has an iGPU.
            return names.FirstOrDefault(n => EncoderProbe.VendorFromName(n) == GpuVendor.Nvidia)
                   ?? names.FirstOrDefault(n => EncoderProbe.VendorFromName(n) == GpuVendor.Amd)
                   ?? names.FirstOrDefault() ?? "Unknown GPU";
        }
        catch { return "Unknown GPU"; }
    }
}
