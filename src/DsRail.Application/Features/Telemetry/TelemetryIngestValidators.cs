using System.Globalization;
using DsRail.Application.Contracts.Telemetry;
using FluentValidation;

namespace DsRail.Application.Features.Telemetry;

public static class TelemetryTimestampParser
{
    public static bool TryParseUtc(string? value, out DateTime utc)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            utc = default;
            return false;
        }

        if (DateTimeOffset.TryParse(
            value,
            CultureInfo.InvariantCulture,
            DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal,
            out DateTimeOffset dto))
        {
            utc = dto.UtcDateTime;
            return true;
        }

        utc = default;
        return false;
    }
}

public sealed class GpsIngestMessageDtoValidator : AbstractValidator<GpsIngestMessageDto>
{
    public GpsIngestMessageDtoValidator()
    {
        RuleFor(x => x.RouterId).NotEmpty().MaximumLength(64);
        RuleFor(x => x.MsgId).GreaterThan(0);
        RuleFor(x => x.Payload).NotNull();

        When(x => x.Payload is not null, () =>
        {
            RuleFor(x => x.Payload!.Ts)
                .NotEmpty()
                .Must(ts => TelemetryTimestampParser.TryParseUtc(ts, out _))
                .WithMessage("payload.ts must be a valid ISO-8601 UTC timestamp.");

            RuleFor(x => x.Payload!.Lat)
                .Must(double.IsFinite)
                .InclusiveBetween(-90.0, 90.0);

            RuleFor(x => x.Payload!.Lon)
                .Must(double.IsFinite)
                .InclusiveBetween(-180.0, 180.0);

            RuleFor(x => x.Payload!.Route)
                .NotEmpty()
                .MaximumLength(128);
        });
    }
}

public sealed class FeatureIngestMessageDtoValidator : AbstractValidator<FeatureIngestMessageDto>
{
    public FeatureIngestMessageDtoValidator()
    {
        RuleFor(x => x.RouterId).NotEmpty().MaximumLength(64);
        RuleFor(x => x.UnitId).NotEmpty().MaximumLength(64);
        RuleFor(x => x.MsgId).GreaterThan(0);
        RuleFor(x => x.Payload).NotNull();

        When(x => x.Payload is not null, () =>
        {
            RuleFor(x => x.Payload!.Ts)
                .NotEmpty()
                .Must(ts => TelemetryTimestampParser.TryParseUtc(ts, out _))
                .WithMessage("payload.ts must be a valid ISO-8601 UTC timestamp.");

            RuleFor(x => x.Payload!.RecordType).NotEmpty().MaximumLength(32);
            RuleFor(x => x.Payload!.RailRecord).NotNull();

            When(x => x.Payload!.RailRecord is not null, () =>
            {
                RuleFor(x => x.Payload!.RailRecord!.SampleCount).GreaterThan(0);
                RuleFor(x => x.Payload!.RailRecord!.RmsX).Must(v => double.IsFinite(v) && v >= 0.0);
                RuleFor(x => x.Payload!.RailRecord!.RmsY).Must(v => double.IsFinite(v) && v >= 0.0);
                RuleFor(x => x.Payload!.RailRecord!.RmsZ).Must(v => double.IsFinite(v) && v >= 0.0);
                RuleFor(x => x.Payload!.RailRecord!.MaxMicroRmsX).Must(v => double.IsFinite(v) && v >= 0.0);
                RuleFor(x => x.Payload!.RailRecord!.MaxMicroRmsY).Must(v => double.IsFinite(v) && v >= 0.0);
                RuleFor(x => x.Payload!.RailRecord!.MaxMicroRmsZ).Must(v => double.IsFinite(v) && v >= 0.0);
                RuleFor(x => x.Payload!.RailRecord!.PeakOffsetX).InclusiveBetween(0, 999);
                RuleFor(x => x.Payload!.RailRecord!.PeakOffsetY).InclusiveBetween(0, 999);
                RuleFor(x => x.Payload!.RailRecord!.PeakOffsetZ).InclusiveBetween(0, 999);
            });
        });
    }
}
