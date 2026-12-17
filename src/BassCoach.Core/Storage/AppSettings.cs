using System.Text.Json.Serialization;

namespace BassCoach.Core.Storage;

public sealed class AppSettings : INormalizable
{
    public string? InputDeviceId { get; set; }

    public string? OutputDeviceId { get; set; }

    /// <summary>4 or 5.</summary>
    public int StringCount { get; set; } = 4;

    /// <summary>Round-trip audio latency to subtract from note timing (ms). Tune with the Settings page.</summary>
    public double LatencyMs { get; set; } = 90;

    /// <summary>0 (needs a loud signal) to 1 (picks up soft notes).</summary>
    public double Sensitivity { get; set; } = 0.6;

    public double BackingVolume { get; set; } = 0.8;

    public bool BassGuide { get; set; } = true;

    [JsonIgnore]
    public double Gate => 0.003 * Math.Pow(20, 1 - Math.Clamp(Sensitivity, 0, 1));

    public void Normalize()
    {
        var defaults = new AppSettings();
        StringCount = StringCount >= 5 ? 5 : 4;
        LatencyMs = Range(LatencyMs, 0, 400, defaults.LatencyMs);
        Sensitivity = Range(Sensitivity, 0, 1, defaults.Sensitivity);
        BackingVolume = Range(BackingVolume, 0, 1, defaults.BackingVolume);
    }

    private static double Range(double value, double min, double max, double fallback) =>
        double.IsFinite(value) ? Math.Clamp(value, min, max) : fallback;
}
