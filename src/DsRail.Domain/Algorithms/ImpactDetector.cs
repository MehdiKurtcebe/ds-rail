namespace DsRail.Domain.Algorithms;

public readonly record struct RailSignalInput(
    long RailRecordId,
    DateTime SensorTsUtc,
    long SessionId,
    long Sequence,
    double RmsX,
    double RmsY,
    double RmsZ,
    double MaxMicroRmsX,
    double MaxMicroRmsY,
    double MaxMicroRmsZ,
    int PeakRawX,
    int PeakRawY,
    int PeakRawZ,
    int PeakOffsetX,
    int PeakOffsetY,
    int PeakOffsetZ,
    int Flags);

public readonly record struct ImpactDetectionResult(
    bool IsImpactCandidate,
    double ImpactScore,
    double MicroRmsRatioZ,
    double ExcessPeakCountsZ,
    bool HasCrossAxisCoincidence,
    bool IsSaturated);

/// <summary>
/// Detects short, high-energy vertical rail impacts from 1-second vibration summaries using
/// speed-normalized background ratios (max_micro_rms_z / rms_z, excess peak_raw_z above rolling baseline,
/// cross-axis millisecond peak coincidence, and ADC saturation flag).
/// </summary>
public sealed class ImpactDetector
{
    private const double BackgroundPeakMultiplier = 4.6;
    private const double BackgroundMicroRatio = 1.30;
    private const double MinMicroRatioStrong = 1.80;
    private const double MinMicroRatioCoincident = 1.58;
    private const double MinExcessPeakStrong = 520.0;
    private const double MinExcessPeakCoincident = 320.0;
    private const double MinCrestFactorStrong = 5.8;
    private const int CrossAxisToleranceMs = 10;

    public ImpactDetectionResult Evaluate(RailSignalInput input)
    {
        bool isSaturated = (input.Flags & DomainConstants.SaturationFlagMask) != 0 ||
                           input.PeakRawZ >= DomainConstants.MaxRawPeakCount;

        // Estimate clean rolling Z background RMS (guard against extreme impact inflating rms_z)
        double horizontalBaselineZ = Math.Max(input.RmsX / 0.6, input.RmsY / 0.8);
        double effectiveRmsZ = horizontalBaselineZ > 0.005
            ? Math.Min(Math.Max(input.RmsZ, 0.008), horizontalBaselineZ * 1.45)
            : Math.Max(input.RmsZ, 0.008);

        double microRatioZ = input.MaxMicroRmsZ / effectiveRmsZ;
        double expectedMaxBgPeakZ = effectiveRmsZ * DomainConstants.CountsPerG * BackgroundPeakMultiplier;
        double excessPeakZ = input.PeakRawZ - expectedMaxBgPeakZ;
        double crestFactorZ = input.PeakRawZ / Math.Max(effectiveRmsZ * DomainConstants.CountsPerG, 20.0);

        bool xzCoincident = Math.Abs(input.PeakOffsetX - input.PeakOffsetZ) <= CrossAxisToleranceMs;
        bool yzCoincident = Math.Abs(input.PeakOffsetY - input.PeakOffsetZ) <= CrossAxisToleranceMs;
        bool hasCrossAxisCoincidence = xzCoincident && yzCoincident;

        // Ignore nearly-silent idle windows unless ADC saturation occurred
        bool isActiveSignal = input.RmsZ > 0.006 || input.MaxMicroRmsZ > 0.025 || isSaturated;
        if (!isActiveSignal)
        {
            return new ImpactDetectionResult(false, 0.0, microRatioZ, excessPeakZ, hasCrossAxisCoincidence, isSaturated);
        }

        bool isCandidate =
            isSaturated ||
            (microRatioZ >= MinMicroRatioStrong && (excessPeakZ >= MinExcessPeakStrong || crestFactorZ >= MinCrestFactorStrong)) ||
            (hasCrossAxisCoincidence && microRatioZ >= MinMicroRatioCoincident && excessPeakZ >= MinExcessPeakCoincident);

        if (!isCandidate)
        {
            return new ImpactDetectionResult(false, 0.0, microRatioZ, excessPeakZ, hasCrossAxisCoincidence, isSaturated);
        }

        // Dimensionless speed-normalized impact severity score
        double microComponent = Math.Max(0.0, microRatioZ - BackgroundMicroRatio);
        double peakComponent = Math.Max(0.0, excessPeakZ) / 2500.0;
        double coincidenceBonus = hasCrossAxisCoincidence ? 0.5 : 0.0;
        double saturationBonus = isSaturated ? 2.0 : 0.0;
        double score = Math.Round(microComponent + peakComponent + coincidenceBonus + saturationBonus, 3);

        return new ImpactDetectionResult(
            IsImpactCandidate: true,
            ImpactScore: score,
            MicroRmsRatioZ: Math.Round(microRatioZ, 3),
            ExcessPeakCountsZ: Math.Round(excessPeakZ, 1),
            HasCrossAxisCoincidence: hasCrossAxisCoincidence,
            IsSaturated: isSaturated);
    }
}
