using System.Diagnostics;
using DsRailSim.Geo;
using DsRailSim.Output;
using DsRailSim.Transport;

namespace DsRailSim.Simulation;

public sealed record SimOptions(string Host, string GpsPath, string FeaturePath, double Speed, int Seed, int DefectCount);

public sealed class Simulator : IAsyncDisposable
{
    private const int StepsPerSecond = 20;
    private const double Dt = 1.0 / StepsPerSecond;

    private readonly SimOptions _o;
    private readonly ConsoleUi _ui;
    private readonly DateTime _startUtc;
    private readonly DeviceLink _gpsLink;
    private readonly DeviceLink _railLink;
    private readonly Train _train;
    private readonly GpsDevice _gps;
    private readonly RailSensor _rail;
    private readonly OutageSchedule _gpsSignal;
    private readonly OutageSchedule _gpsUplink;
    private readonly OutageSchedule _railUplink;

    private double _t;

    public Simulator(SimOptions options, RailLine line, ConsoleUi ui)
    {
        _o = options;
        _ui = ui;

        DateTime now = DateTime.UtcNow;
        _startUtc = new DateTime(now.Ticks - (now.Ticks % TimeSpan.TicksPerSecond), DateTimeKind.Utc);

        var rng = new Random(options.Seed);

        string gpsRouter = $"MR-GPS-{rng.Next(100, 999)}";
        string railRouter = $"MR-RTR-{rng.Next(100, 999)}";
        var uuidBytes = new byte[16];
        rng.NextBytes(uuidBytes);
        string sensorUuid = new Guid(uuidBytes).ToString();

        _gpsLink = new DeviceLink("GPS", options.Host + options.GpsPath, gpsRouter, options.Seed + 1, Log);
        _railLink = new DeviceLink("RAIL", options.Host + options.FeaturePath, railRouter, options.Seed + 2, Log);

        IReadOnlyList<RailDefect> defects = DefectGenerator.Generate(line, rng, options.DefectCount);

        double offset = rng.Range(1.0, 4.0) * (rng.Chance(0.5) ? -1 : 1);
        double drift = rng.Range(-60, 60);
        _rail = new RailSensor(rng, _railLink, defects, _startUtc, sensorUuid, railRouter, 3, offset, drift);

        _train = new Train(line, rng, Log, 0);
        _train.Departed += _rail.StartSession;
        _gps = new GpsDevice(line, rng, _gpsLink, gpsRouter);

        _gpsSignal = new OutageSchedule(rng, rng.Range(60, 180), 300, GpsOutageDuration,
            (on, d) => Log(on ? $"GPS sinyali kesildi (~{d:0} sn), {_train.ChainageM / 1000:0.00} km" : "GPS sinyali geri geldi"));
        _gpsUplink = new OutageSchedule(rng, rng.Range(240, 600), 900, r => r.Range(20, 420),
            (on, d) => SetUplink(_gpsLink, on, d));
        _railUplink = new OutageSchedule(rng, rng.Range(240, 600), 900, r => r.Range(20, 420),
            (on, d) => SetUplink(_railLink, on, d));
    }

    public async Task RunAsync(CancellationToken ct)
    {
        _gpsLink.Start(ct);
        _railLink.Start(ct);

        var sw = Stopwatch.StartNew();
        long step = 0;
        TimeSpan lastStatus = TimeSpan.Zero;

        while (!ct.IsCancellationRequested)
        {
            long target = (long)(sw.Elapsed.TotalSeconds * _o.Speed * StepsPerSecond);
            for (int guard = 0; step < target && guard < 50_000; guard++)
            {
                Step(step++);
            }

            if (sw.Elapsed - lastStatus > TimeSpan.FromMilliseconds(250))
            {
                lastStatus = sw.Elapsed;
                _ui.Status(StatusLine());
            }

            try
            {
                await Task.Delay(20, ct);
            }
            catch (OperationCanceledException)
            {
                break;
            }
        }
    }

    private void Step(long step)
    {
        _t = step * Dt;
        double before = _train.ChainageM;
        _train.Step(_t, Dt);
        _rail.OnMotion(_t, Dt, before, _train.ChainageM, _train.SpeedMs);

        long next = step + 1;
        if (next % StepsPerSecond != 0)
        {
            return;
        }

        _t = next / (double)StepsPerSecond;
        _gpsSignal.Update(_t);
        _gpsUplink.Update(_t);
        _railUplink.Update(_t);

        _gps.Tick(_startUtc.AddSeconds(_t), _train, _gpsSignal.Active);
        _rail.CloseWindow(_t);
    }

    private void SetUplink(DeviceLink link, bool outage, double duration)
    {
        link.UplinkUp = !outage;
        Log(outage
            ? $"[{link.Name}] hücresel bağlantı koptu (~{duration:0} sn), kayıtlar cihazda birikecek"
            : $"[{link.Name}] hücresel bağlantı geri geldi, {link.Pending} birikmiş kayıt gönderiliyor");
    }

    private void Log(string text) => _ui.Event(Clock(), text);

    private string Clock() => _startUtc.AddSeconds(_t).ToString("HH:mm:ss") + "Z";

    private string StatusLine()
    {
        string gps = _gps.State switch
        {
            GpsState.Tunnel => "tünel",
            GpsState.SignalLost => "sinyal yok",
            _ => "fix",
        };

        return $"{Clock()} x{_o.Speed:0.#} | GPS {Link(_gpsLink)} {gps} | RAIL {Link(_railLink)} | " +
               $"{_train.ChainageM / 1000:0.00} km {(_train.Direction > 0 ? "→Gebze" : "→Halkalı")} {_train.SpeedMs * 3.6:0} km/h {_train.Where}";
    }

    private static string Link(DeviceLink l)
    {
        string conn = l.State == Microsoft.AspNetCore.SignalR.Client.HubConnectionState.Connected ? "✓" : "✗";
        string up = l.UplinkUp ? string.Empty : "⇣";
        return $"{conn}{up} {l.Delivered}/{l.Pending}";
    }

    public async ValueTask DisposeAsync()
    {
        await _gpsLink.DisposeAsync();
        await _railLink.DisposeAsync();
    }

    public (DeviceLink Gps, DeviceLink Rail) Links => (_gpsLink, _railLink);

    private static double GpsOutageDuration(Random r)
    {
        double p = r.NextDouble();
        return p < 0.70 ? r.Range(5, 60) : p < 0.95 ? r.Range(60, 300) : r.Range(300, 900);
    }
}
