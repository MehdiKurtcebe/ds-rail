using DsRailSim.Geo;

namespace DsRailSim.Simulation;

public enum TrainPhase
{
    Dwell,
    Running,
    SignalHold,
    Turnaround
}

public sealed class Train
{
    private const double Accel = 0.85;
    private const double ServiceBrake = 0.75;
    private const double TunnelLimit = 80 / 3.6;

    private readonly RailLine _line;
    private readonly Random _rng;
    private readonly Action<string> _event;

    private double _phaseEndS;
    private double _cruise;
    private double? _holdAtM;
    private double _holdDurationS;

    public Train(RailLine line, Random rng, Action<string> onEvent, double startS)
    {
        _line = line;
        _rng = rng;
        _event = onEvent;
        FromIndex = 0;
        ToIndex = 0;
        ChainageM = line.Stations[0].ChainageM;
        Direction = +1;
        Phase = TrainPhase.Dwell;
        _phaseEndS = startS + rng.Range(20, 75);
        onEvent($"{line.Stations[0].Name} istasyonunda, kalkışa hazırlanıyor");
    }

    public double ChainageM { get; private set; }
    public double SpeedMs { get; private set; }

    public int Direction { get; private set; }

    public TrainPhase Phase { get; private set; }
    public int FromIndex { get; private set; }
    public int ToIndex { get; private set; }

    public event Action? Departed;

    public string RouteName => Direction > 0 ? "Marmaray: Halkalı - Gebze" : "Marmaray: Gebze - Halkalı";

    public string Where => Phase switch
    {
        TrainPhase.Running => $"{_line.Stations[FromIndex].Name} → {_line.Stations[ToIndex].Name}",
        TrainPhase.SignalHold => $"{_line.Stations[FromIndex].Name} → {_line.Stations[ToIndex].Name} (sinyalde)",
        _ => _line.Stations[FromIndex].Name
    };

    public void Step(double t, double dt)
    {
        switch (Phase)
        {
            case TrainPhase.Dwell:
            case TrainPhase.Turnaround:
                if (t >= _phaseEndS)
                {
                    Depart();
                }

                break;

            case TrainPhase.SignalHold:
                if (t >= _phaseEndS)
                {
                    _holdAtM = null;
                    Phase = TrainPhase.Running;
                    _event($"Sinyal açıldı, {_line.Stations[ToIndex].Name} yönüne devam ({_holdDurationS:0} sn beklendi)");
                }

                break;

            case TrainPhase.Running:
                Drive(t, dt);
                break;
        }
    }

    private void Depart()
    {
        ToIndex = FromIndex + Direction;
        _cruise = _rng.Range(62, 100) / 3.6;
        _holdAtM = null;

        if (_rng.Chance(0.12))
        {
            double a = _line.Stations[FromIndex].ChainageM;
            double b = _line.Stations[ToIndex].ChainageM;
            _holdAtM = a + ((b - a) * _rng.Range(0.3, 0.8));
            _holdDurationS = _rng.Chance(0.2) ? _rng.Range(90, 240) : _rng.Range(12, 90);
        }

        Phase = TrainPhase.Running;
        _event($"{_line.Stations[FromIndex].Name} istasyonundan kalktı → {_line.Stations[ToIndex].Name}");
        Departed?.Invoke();
    }

    private void Drive(double t, double dt)
    {
        double target = _holdAtM ?? _line.Stations[ToIndex].ChainageM;
        double remaining = (target - ChainageM) * Direction;
        double vMax = _line.InTunnel(ChainageM) ? Math.Min(_cruise, TunnelLimit) : _cruise;
        double v = SpeedMs;

        double a;
        if (remaining <= (v * v / (2 * ServiceBrake)) + (v * dt))
        {
            a = -Math.Min(1.3, v * v / (2 * Math.Max(remaining, 0.05)));
        }
        else if (v < vMax - 0.3)
        {
            a = Accel * (1 - (0.55 * v / vMax));
        }
        else if (v > vMax + 0.3)
        {
            a = -0.45;
        }
        else
        {
            a = _rng.Gaussian(0, 0.03);
        }

        v = Math.Max(0, v + (a * dt));
        double ds = Math.Min(v * dt, Math.Max(remaining, 0));
        ChainageM += Direction * ds;
        SpeedMs = v;
        remaining -= ds;

        if (remaining < 0.5 && v < 1.2)
        {
            ChainageM = target;
            SpeedMs = 0;
            if (_holdAtM is not null)
            {
                Phase = TrainPhase.SignalHold;
                _phaseEndS = t + _holdDurationS;
                _event($"Kırmızı sinyal: {_line.Stations[FromIndex].Name} → {_line.Stations[ToIndex].Name} arasında durdu");
            }
            else
            {
                Arrive(t);
            }
        }
    }

    private void Arrive(double t)
    {
        FromIndex = ToIndex;
        Station st = _line.Stations[FromIndex];
        bool terminal = FromIndex == 0 || FromIndex == _line.Stations.Count - 1;

        if (terminal)
        {
            Phase = TrainPhase.Turnaround;
            Direction = -Direction;
            double turn = _rng.Range(180, 540);
            _phaseEndS = t + turn;
            _event($"{st.Name} son durağına vardı, yön değiştiriyor ({turn / 60:0.0} dk)");
            return;
        }

        double dwell = _rng.Range(18, 45);
        if (_rng.Chance(0.18))
        {
            dwell += _rng.Range(30, 120);
        }

        if (_rng.Chance(0.05))
        {
            dwell += _rng.Range(120, 360);
        }

        Phase = TrainPhase.Dwell;
        _phaseEndS = t + dwell;
        _event($"{st.Name} istasyonuna vardı ({dwell:0} sn bekleyecek)");
    }
}
