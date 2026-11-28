using System.Globalization;
using System.Runtime.InteropServices;
using System.Text;
using DsRailSim.Geo;
using DsRailSim.Output;
using DsRailSim.Simulation;

Console.OutputEncoding = Encoding.UTF8;
CultureInfo.DefaultThreadCurrentCulture = CultureInfo.InvariantCulture;
CultureInfo.CurrentCulture = CultureInfo.InvariantCulture;

const string GpsPath = "/gps-telemetry";
const string FeaturePath = "/feature-telemetry";

RailLine line = RailLine.Load(Path.Combine(AppContext.BaseDirectory, "data", "marmaray.json"));

Console.ForegroundColor = ConsoleColor.Yellow;
Console.WriteLine("DS Rail Simulator — Marmaray B1 (Halkalı ⇄ Gebze)");
Console.ResetColor();
Console.WriteLine($"Hat: {line.LengthM / 1000:0.00} km, {line.Stations.Count} istasyon, {line.Tunnels.Count} tünel kesimi  ({line.Attribution})");
Console.WriteLine();
Console.WriteLine("Protokol: DsXr v2 — SignalR üzerinden");
Console.WriteLine($"  GPS fix'leri     → <host>{GpsPath}      metot: {DsRailSim.Transport.DeviceLink.IngestMethod}");
Console.WriteLine($"  RAIL kayıtları   → <host>{FeaturePath}  metot: {DsRailSim.Transport.DeviceLink.IngestMethod}");
Console.WriteLine();

(string? hostArg, double? speedArg) = ParseArgs(args);
string? host = hostArg;
while (!TryNormalizeHost(host, out host))
{
    if (Console.IsInputRedirected && host is not null)
    {
        return 2;
    }

    Console.Write("İstek atılacak host (ör. http://localhost:5080): ");
    host = Console.ReadLine();
    if (host is null)
    {
        Console.Error.WriteLine("Host girilmedi.");
        return 2;
    }
}

double speed = speedArg ?? AskSpeed();

var options = new SimOptions(
    Host: host!,
    GpsPath: GpsPath,
    FeaturePath: FeaturePath,
    Speed: speed,
    Seed: Random.Shared.Next(1, 1_000_000),
    DefectCount: 12);

Console.WriteLine();
Console.WriteLine($"  GPS  hub : {host}{GpsPath}");
Console.WriteLine($"  RAIL hub : {host}{FeaturePath}");
if (speed != 1)
{
    Console.ForegroundColor = ConsoleColor.Yellow;
    Console.WriteLine($"  zaman hızı x{speed:0.##}: zaman damgaları gerçek saatin önünde gider");
    Console.ResetColor();
}

var ui = new ConsoleUi();
using var cts = new CancellationTokenSource();
Console.CancelKeyPress += (_, e) =>
{
    e.Cancel = true;
    cts.Cancel();
};

using var sigterm = PosixSignalRegistration.Create(PosixSignal.SIGTERM, ctx =>
{
    ctx.Cancel = true;
    cts.Cancel();
});

await using var sim = new Simulator(options, line, ui);
Console.WriteLine("  durum satırı: ✓/✗ hub bağlantısı, ⇣ hücresel bağlantı kopuk, sayılar iletilen/bekleyen");
Console.WriteLine("  durdurmak için Ctrl+C");
Console.WriteLine();

await sim.RunAsync(cts.Token);

(var gpsLink, var railLink) = sim.Links;
Console.WriteLine();
Console.WriteLine();
Console.WriteLine("Simülasyon durdu.");
Console.WriteLine($"  GPS : üretilen {gpsLink.Produced}, iletilen {gpsLink.Delivered} (tekrar {gpsLink.Resent}, reddedilen {gpsLink.Rejected}), gönderilemeden kalan {gpsLink.Pending}");
Console.WriteLine($"  RAIL: üretilen {railLink.Produced}, iletilen {railLink.Delivered} (tekrar {railLink.Resent}, reddedilen {railLink.Rejected}), gönderilemeden kalan {railLink.Pending}");

if ((gpsLink.LastError ?? railLink.LastError) is { } err)
{
    Console.WriteLine($"  son hata: {err}");
}

return 0;

static double AskSpeed()
{
    if (Console.IsInputRedirected)
    {
        return 1;
    }

    while (true)
    {
        Console.Write("Zaman hızı (1 = gerçek zaman, en fazla 60) [1]: ");
        string? text = Console.ReadLine()?.Trim();
        if (string.IsNullOrEmpty(text))
        {
            return 1;
        }

        if (TryParseSpeed(text, out double v))
        {
            return v;
        }

        Console.Error.WriteLine($"Geçersiz hız: {text} (0,1 ile 60 arasında bir sayı girin)");
    }
}

static bool TryParseSpeed(string text, out double speed)
{
    bool ok = double.TryParse(text.Replace(',', '.'), NumberStyles.Float, CultureInfo.InvariantCulture, out speed)
              && speed >= 0.1 && speed <= 60;
    return ok;
}

static (string? Host, double? Speed) ParseArgs(string[] args)
{
    string? host = null;
    double? speed = null;
    for (int i = 0; i < args.Length; i++)
    {
        string a = args[i];
        string? value = null;
        if (a.StartsWith("--hiz=", StringComparison.OrdinalIgnoreCase))
        {
            value = a["--hiz=".Length..];
        }
        else if (a.Equals("--hiz", StringComparison.OrdinalIgnoreCase) && i + 1 < args.Length)
        {
            value = args[++i];
        }
        else
        {
            host ??= a;
            continue;
        }

        if (TryParseSpeed(value, out double v))
        {
            speed = v;
        }
        else
        {
            Console.Error.WriteLine($"Geçersiz hız: {value} (0,1 ile 60 arasında olmalı) — sorulacak.");
        }
    }

    return (host, speed);
}

static bool TryNormalizeHost(string? raw, out string? host)
{
    host = raw?.Trim();
    if (string.IsNullOrEmpty(host))
    {
        return false;
    }

    if (!host.Contains("://", StringComparison.Ordinal))
    {
        host = "http://" + host;
    }

    if (!Uri.TryCreate(host, UriKind.Absolute, out Uri? uri) || (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps))
    {
        Console.Error.WriteLine($"Geçersiz host: {raw} (http:// ya da https:// ile bir adres girin)");
        host = raw;
        return false;
    }

    host = uri.GetLeftPart(UriPartial.Path).TrimEnd('/');
    return true;
}
