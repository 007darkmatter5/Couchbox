using System.Text.Json.Serialization;

namespace Couchbox.Launcher.Hardware;

/// <summary>A graphics device the PCI list shows ("8086:7d51").</summary>
public sealed record PciGpu(string VendorId, string DeviceId, string Name);

/// <summary>One graphics device Vulkan reports.</summary>
public sealed record VulkanDevice(string Name, string? VendorId, string? DeviceId, string Type, string? ApiVersion, string? DriverName)
{
    /// <summary>A software renderer (llvmpipe) or a virtual device: Vulkan works, but nothing here is a real graphics chip.</summary>
    [JsonIgnore]
    public bool IsSoftware => Type.Contains("_CPU", StringComparison.Ordinal) || Name.Contains("llvmpipe", StringComparison.OrdinalIgnoreCase)
        || Name.Contains("lavapipe", StringComparison.OrdinalIgnoreCase) || Name.Contains("SwiftShader", StringComparison.OrdinalIgnoreCase);
}

/// <summary>The processor: model, cores and threads, and the single-thread speed score (null when it was not measured).</summary>
public sealed record CpuProfile(string Model, int Cores, int Threads, int? Score);

/// <summary>
/// The graphics. <see cref="Vulkan"/> is "yes" (a real graphics device answered), "software" (only a software renderer), "no"
/// (nothing answered) or "unknown" (the tool is not on this image). <see cref="DrawTest"/> is "works", "failed" or "unknown".
/// <see cref="VulkanDeviceType"/> is Vulkan's own word for the device (discrete, integrated, cpu); the data file turns it and the name into a graphics tier.
/// </summary>
public sealed record GpuProfile(
    List<PciGpu> Pci,
    string? Name,
    string? VendorId,
    string? DeviceId,
    string Vulkan,
    string? VulkanVersion,
    string? VulkanDeviceName,
    long? VideoMemoryMb,
    string DrawTest,
    string? VulkanDeviceType);

/// <summary>What Couchbox knows about this box (hardware.json): written by the detection, read by the Systems page.</summary>
public sealed record HardwareProfile(
    int Version,
    string Board,
    string Fingerprint,
    DateTimeOffset DetectedAt,
    CpuProfile Cpu,
    GpuProfile Gpu,
    long RamMb)
{
    public const int CurrentVersion = 1;

    /// <summary>True when Vulkan can be used for graphics: a real device answered and the draw test did not fail.</summary>
    [JsonIgnore]
    public bool VulkanUsable => Gpu.Vulkan == "yes" && Gpu.DrawTest != "failed";
}
