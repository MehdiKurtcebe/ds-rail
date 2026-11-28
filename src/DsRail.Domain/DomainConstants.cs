namespace DsRail.Domain;

/// <summary>
/// Documented physical constants for the rail vibration sensor and telemetry hardware.
/// </summary>
public static class DomainConstants
{
    /// <summary>
    /// Distance in metres that the rail vibration sensor sits toward the Halkalı end
    /// relative to the GPS antenna (constant in both travel directions because the train reverses without turning).
    /// </summary>
    public const double SensorOffsetFromAntennaM = 47.5;

    /// <summary>
    /// Accelerometer raw ADC counts equivalent to 1 g.
    /// </summary>
    public const double CountsPerG = 2048.0;

    /// <summary>
    /// Vibration sensor internal sampling rate in Hz (1000 samples per 1-second summary window).
    /// </summary>
    public const int SampleRateHz = 1000;

    /// <summary>
    /// Maximum unclipped 16-bit signed raw peak value; values reaching this trigger saturation bit 0.
    /// </summary>
    public const int MaxRawPeakCount = short.MaxValue;

    /// <summary>
    /// Saturation bitmask in rail_record.flags.
    /// </summary>
    public const int SaturationFlagMask = 0x1;
}
