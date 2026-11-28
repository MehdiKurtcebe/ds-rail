using DsRailSim.Simulation;
using Microsoft.AspNetCore.SignalR;
using Microsoft.AspNetCore.SignalR.Client;

namespace DsRailSim.Transport;

public sealed class DeviceLink : IAsyncDisposable
{
    public const string IngestMethod = "ingest";

    private const int MaxBacklog = 100_000;
    private const int MaxLive = 1_000;
    private const int FlushChunk = 25;
    private const double DuplicateProbability = 0.015;

    private readonly HubConnection _hub;
    private readonly object _gate = new();
    private readonly Queue<object> _live = new();
    private readonly LinkedList<object> _backlog = new();
    private readonly Queue<object> _flushBatch = new();
    private readonly SemaphoreSlim _wake = new(0);
    private readonly Random _rng;
    private readonly Action<string> _event;

    private CancellationToken _ct;
    private Task? _sendLoop;
    private int _connecting;
    private volatile bool _uplinkUp = true;
    private bool _backlogTurn;

    private long _produced;
    private long _delivered;
    private long _resent;
    private long _rejected;

    public DeviceLink(string name, string hubUrl, string routerId, int seed, Action<string> onEvent)
    {
        Name = name;
        HubUrl = hubUrl;
        _rng = new Random(seed);
        _event = onEvent;

        string url = hubUrl + (hubUrl.Contains('?') ? "&" : "?") + "routerId=" + Uri.EscapeDataString(routerId);
        _hub = new HubConnectionBuilder()
            .WithUrl(url)
            .WithAutomaticReconnect(new ForeverRetryPolicy())
            .Build();

        _hub.On<object?>("server_message", m => _event($"[{Name}] sunucudan mesaj: {m}"));
        _hub.Reconnecting += ex =>
        {
            _event($"[{Name}] hub bağlantısı koptu, yeniden deneniyor ({ex?.Message ?? "sebep yok"})");
            return Task.CompletedTask;
        };
        _hub.Reconnected += _ =>
        {
            LastError = null;
            _event($"[{Name}] hub'a yeniden bağlandı");
            Wake();
            return Task.CompletedTask;
        };
        _hub.Closed += closedError =>
        {
            LastError = closedError?.Message ?? LastError;
            if (!_ct.IsCancellationRequested)
            {
                _ = ConnectLoopAsync();
            }

            return Task.CompletedTask;
        };
    }

    public string Name { get; }
    public string HubUrl { get; }
    public HubConnectionState State => _hub.State;
    public string? LastError { get; private set; }

    public long Produced => Interlocked.Read(ref _produced);
    public long Delivered => Interlocked.Read(ref _delivered);
    public long Resent => Interlocked.Read(ref _resent);
    public long Rejected => Interlocked.Read(ref _rejected);

    public int Pending
    {
        get
        {
            lock (_gate)
            {
                return _live.Count + _backlog.Count + _flushBatch.Count;
            }
        }
    }

    public bool UplinkUp
    {
        get => _uplinkUp;
        set
        {
            _uplinkUp = value;
            if (value)
            {
                Wake();
            }
        }
    }

    private bool CanSend => _uplinkUp && _hub.State == HubConnectionState.Connected;

    public void Start(CancellationToken ct)
    {
        _ct = ct;
        _ = ConnectLoopAsync();
        _sendLoop = Task.Run(SendLoopAsync, CancellationToken.None);
    }

    public void Enqueue(object message)
    {
        Interlocked.Increment(ref _produced);
        lock (_gate)
        {
            if (CanSend && _live.Count < MaxLive)
            {
                _live.Enqueue(message);
            }
            else
            {
                _backlog.AddLast(message);
                TrimBacklog();
            }
        }

        Wake();
    }

    private async Task ConnectLoopAsync()
    {
        if (Interlocked.Exchange(ref _connecting, 1) == 1)
        {
            return;
        }

        try
        {
            int attempt = 0;
            while (!_ct.IsCancellationRequested && _hub.State == HubConnectionState.Disconnected)
            {
                try
                {
                    await _hub.StartAsync(_ct);
                    LastError = null;
                    _event($"[{Name}] hub'a bağlandı: {HubUrl}");
                    Wake();
                    return;
                }
                catch (OperationCanceledException) when (_ct.IsCancellationRequested)
                {
                    return;
                }
                catch (Exception ex)
                {
                    LastError = ex.Message;
                    if (attempt == 0 || attempt % 10 == 0)
                    {
                        _event($"[{Name}] {HubUrl} adresine bağlanılamadı: {ex.Message} — kayıtlar cihazda birikiyor, tekrar denenecek");
                    }

                    attempt++;
                    await Task.Delay(TimeSpan.FromSeconds(Math.Min(15, 1 << Math.Min(attempt, 4))), _ct)
                        .ContinueWith(_ => { }, TaskScheduler.Default);
                }
            }
        }
        finally
        {
            Interlocked.Exchange(ref _connecting, 0);
        }
    }

    private async Task SendLoopAsync()
    {
        while (!_ct.IsCancellationRequested)
        {
            if (!CanSend)
            {
                await WaitAsync(200);
                continue;
            }

            object? message = TakeNext();
            if (message is null)
            {
                await WaitAsync(250);
                continue;
            }

            try
            {
                using var timeout = CancellationTokenSource.CreateLinkedTokenSource(_ct);
                timeout.CancelAfter(TimeSpan.FromSeconds(10));
                await _hub.InvokeAsync(IngestMethod, message, timeout.Token);
                Interlocked.Increment(ref _delivered);

                if (_rng.Chance(DuplicateProbability))
                {
                    lock (_gate)
                    {
                        _backlog.AddLast(message);
                    }

                    Interlocked.Increment(ref _resent);
                }
            }
            catch (OperationCanceledException) when (_ct.IsCancellationRequested)
            {
                return;
            }
            catch (HubException ex)
            {
                Interlocked.Increment(ref _rejected);
                LastError = ex.Message;
            }
            catch (Exception ex)
            {
                LastError = ex.Message;
                lock (_gate)
                {
                    _backlog.AddFirst(message);
                }

                await WaitAsync(1000);
            }
        }
    }

    private object? TakeNext()
    {
        lock (_gate)
        {
            bool backlogWaiting = _flushBatch.Count > 0 || _backlog.Count > 0;
            if (_live.Count > 0 && !(backlogWaiting && _backlogTurn))
            {
                _backlogTurn = true;
                return _live.Dequeue();
            }

            _backlogTurn = false;

            if (_flushBatch.Count == 0 && _backlog.Count > 0)
            {
                var chunk = new List<object>(FlushChunk);
                while (chunk.Count < FlushChunk && _backlog.First is { } node)
                {
                    chunk.Add(node.Value);
                    _backlog.RemoveFirst();
                }

                for (int i = chunk.Count - 1; i > 0; i--)
                {
                    if (_rng.Chance(0.35))
                    {
                        int j = _rng.Next(i + 1);
                        (chunk[i], chunk[j]) = (chunk[j], chunk[i]);
                    }
                }

                chunk.ForEach(_flushBatch.Enqueue);
            }

            if (_flushBatch.Count > 0)
            {
                return _flushBatch.Dequeue();
            }

            return _live.Count > 0 ? _live.Dequeue() : null;
        }
    }

    private void TrimBacklog()
    {
        while (_backlog.Count > MaxBacklog)
        {
            _backlog.RemoveFirst();
        }
    }

    private void Wake()
    {
        if (_wake.CurrentCount == 0)
        {
            _wake.Release();
        }
    }

    private async Task WaitAsync(int ms)
    {
        try
        {
            await _wake.WaitAsync(ms, _ct);
        }
        catch (OperationCanceledException)
        {
        }
    }

    public async ValueTask DisposeAsync()
    {
        if (_sendLoop is not null)
        {
            await _sendLoop.ContinueWith(_ => { }, TaskScheduler.Default);
        }

        await _hub.DisposeAsync();
        _wake.Dispose();
    }

    private sealed class ForeverRetryPolicy : IRetryPolicy
    {
        public TimeSpan? NextRetryDelay(RetryContext retryContext) =>
            TimeSpan.FromSeconds(Math.Min(15, 1 << Math.Min((int)retryContext.PreviousRetryCount, 4)));
    }
}
