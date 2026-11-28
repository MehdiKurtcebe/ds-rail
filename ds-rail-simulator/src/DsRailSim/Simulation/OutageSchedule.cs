namespace DsRailSim.Simulation;

public sealed class OutageSchedule
{
    private readonly Random _rng;
    private readonly double _meanGapS;
    private readonly Func<Random, double> _duration;
    private readonly Action<bool, double> _onChange;

    private double _nextStartS;
    private double _endS;

    public OutageSchedule(Random rng, double firstAfterS, double meanGapS, Func<Random, double> duration,
        Action<bool, double> onChange)
    {
        _rng = rng;
        _meanGapS = meanGapS;
        _duration = duration;
        _onChange = onChange;
        _nextStartS = firstAfterS;
    }

    public bool Active { get; private set; }

    public void Update(double t)
    {
        if (Active && t >= _endS)
        {
            Active = false;
            _nextStartS = t + _rng.Exponential(_meanGapS);
            _onChange(false, 0);
        }
        else if (!Active && t >= _nextStartS)
        {
            double d = _duration(_rng);
            Active = true;
            _endS = t + d;
            _onChange(true, d);
        }
    }
}
