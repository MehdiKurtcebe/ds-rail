using DsRailSim.Transport;

namespace DsRailSim.Simulation;

internal sealed record Impact(double TimeS, double AmplitudeCounts);

public sealed class RailSensor
{
    private const int SampleRateHz = 1000;
    private const int WindowSamples = SampleRateHz;
    private const double OffsetFromAntennaM = 47.5;
    private const double CountsPerG = 2048;
    private const double SpuriousMeanGapS = 300;

    private readonly Random _rng;
    private readonly DeviceLink _link;
    private readonly IReadOnlyList<RailDefect> _defects;
    private readonly DateTime _startUtc;
    private readonly string _uuid;
    private readonly string _routerId;
    private readonly int _canId;
    private readonly List<Impact> _windowImpacts = [];
    private readonly double _clockOffsetS;
    private readonly double _clockDriftPpm;

    private long _windowIndex;
    private double _windowStartS;
    private double _windowMaxSpeed;
    private long _sampleIndex;
    private long _sessionId;
    private long _sequence;
    private long _msgId;

    public RailSensor(Random rng, DeviceLink link, IReadOnlyList<RailDefect> defects, DateTime startUtc, string uuid,
        string routerId, int canId, double clockOffsetS, double clockDriftPpm)
    {
        _rng = rng;
        _link = link;
        _defects = defects;
        _startUtc = startUtc;
        _uuid = uuid;
        _routerId = routerId;
        _canId = canId;
        _clockOffsetS = clockOffsetS;
        _clockDriftPpm = clockDriftPpm;
        _sampleIndex = rng.NextInt64(1_000_000, 50_000_000);
        _sessionId = rng.Next(1000, 9000);
    }


    public void StartSession()
    {
        _sessionId++;
        _sequence = 0;
    }

    public void OnMotion(double t, double dt, double antennaBefore, double antennaAfter, double speedMs)
    {
        _windowMaxSpeed = Math.Max(_windowMaxSpeed, speedMs);
        double s0 = antennaBefore - OffsetFromAntennaM;
        double s1 = antennaAfter - OffsetFromAntennaM;
        if (s0 == s1)
        {
            return;
        }

        double lo = Math.Min(s0, s1);
        double hi = Math.Max(s0, s1);
        foreach (RailDefect d in _defects)
        {
            if (d.ChainageM <= lo || d.ChainageM > hi)
            {
                continue;
            }

            double frac = (d.ChainageM - s0) / (s1 - s0);
            double amplitude = 30000 * d.Severity * Math.Pow(Math.Max(speedMs, 0.5) / 27.8, 0.7) * Math.Exp(_rng.Gaussian(0, 0.25));

            if (_rng.Chance(0.15))
            {
                amplitude *= _rng.Range(0.15, 0.4);
            }

            _windowImpacts.Add(new Impact(t + (frac * dt), amplitude));
        }

        if (speedMs > 3 && _rng.Chance(dt / SpuriousMeanGapS))
        {
            double frac = _rng.NextDouble();
            _windowImpacts.Add(new Impact(t + (frac * dt), _rng.Range(2500, 12000)));
        }
    }

    public void CloseWindow(double windowEndS)
    {
        bool moving = _windowMaxSpeed > 0.3;
        bool emit = moving || _windowImpacts.Count > 0 || _windowIndex % 10 == 0;

        if (emit)
        {
            Emit();
        }

        _windowImpacts.Clear();
        _windowIndex++;
        _windowStartS = windowEndS;
        _windowMaxSpeed = 0;
        _sampleIndex += WindowSamples;
    }

    private void Emit()
    {
        double v = _windowMaxSpeed;
        double baseRms = 0.012 + (0.0035 * v);
        double rx = baseRms * 0.6 * Jitter();
        double ry = baseRms * 0.8 * Jitter();
        double rz = baseRms * Jitter();

        int OffsetRandom() => _rng.Next(WindowSamples);
        int BackgroundPeak(double rms) => (int)(rms * CountsPerG * _rng.Range(2.8, 4.5));

        int px = BackgroundPeak(rx), py = BackgroundPeak(ry), pz = BackgroundPeak(rz);
        int ox = OffsetRandom(), oy = OffsetRandom(), oz = OffsetRandom();
        double mx = rx * 1.3, my = ry * 1.3, mz = rz * 1.3;
        int flags = 0;

        Impact? strongest = _windowImpacts.MaxBy(i => i.AmplitudeCounts);
        if (strongest is not null)
        {
            int offset = Math.Clamp((int)Math.Floor((strongest.TimeS - _windowStartS) * SampleRateHz), 0, WindowSamples - 1);
            double a = strongest.AmplitudeCounts;
            pz += (int)a;
            px += (int)(a * _rng.Range(0.15, 0.35));
            py += (int)(a * _rng.Range(0.25, 0.5));
            oz = offset;
            ox = Math.Clamp(offset + _rng.Next(-4, 5), 0, WindowSamples - 1);
            oy = Math.Clamp(offset + _rng.Next(-3, 4), 0, WindowSamples - 1);
            mz += a / CountsPerG * 0.35;
            mx += a / CountsPerG * 0.08;
            my += a / CountsPerG * 0.12;
            rz += a / CountsPerG * 0.03;
        }

        if (pz > short.MaxValue || px > short.MaxValue || py > short.MaxValue)
        {
            flags |= 0x1;
        }

        double deviceS = _windowStartS + _clockOffsetS + (_windowStartS * _clockDriftPpm / 1e6);
        string ts = _startUtc.AddSeconds(deviceS).ToString("yyyy-MM-ddTHH:mm:ss.fffZ");

        long id = ++_msgId;
        _link.Enqueue(new FeatureIngestMessage(
            _routerId,
            _uuid,
            id,
            new RailRecordPayload(
                _uuid,
                id,
                _canId,
                ts,
                id,
                "rail",
                new RailRecord
                {
                    SessionId = _sessionId,
                    Sequence = _sequence++,
                    FirstSampleIndex = _sampleIndex,
                    RmsX = Math.Round(rx, 5),
                    RmsY = Math.Round(ry, 5),
                    RmsZ = Math.Round(rz, 5),
                    MaxMicroRmsX = Math.Round(mx, 5),
                    MaxMicroRmsY = Math.Round(my, 5),
                    MaxMicroRmsZ = Math.Round(mz, 5),
                    PeakRawX = Math.Min(px, short.MaxValue),
                    PeakRawY = Math.Min(py, short.MaxValue),
                    PeakRawZ = Math.Min(pz, short.MaxValue),
                    PeakOffsetX = ox,
                    PeakOffsetY = oy,
                    PeakOffsetZ = oz,
                    SampleCount = WindowSamples,
                    Flags = flags,
                })));
    }

    private double Jitter() => Math.Exp(_rng.Gaussian(0, 0.12));
}
