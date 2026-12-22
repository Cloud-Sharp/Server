using System.Collections.Concurrent;
using System.Threading.Channels;
using CloudSharp.Core.Abstractions.Messaging;
using CloudSharp.Core.Messaging;

namespace CloudSharp.Api.Realtime;

/// <summary>API 프로세스마다 Stream을 한 번 읽는다. 각 연결은 쓰기 직전에 독립적으로 인가한다.</summary>
internal sealed class RealtimeHub(IRealtimeStream stream, ILogger<RealtimeHub> logger) : BackgroundService
{
    private readonly ConcurrentDictionary<Subscription, byte> _clients = new();
    private string? _position;

    internal sealed class Subscription(RealtimeHub owner) : IDisposable
    {
        // null은 화면 전체 재조회다. 영속 알림의 Last-Event-ID에는 영향을 주지 않는다.
        internal readonly Channel<StreamEvent?> Queue = Channel.CreateBounded<StreamEvent?>(128);
        internal readonly TaskCompletionSource Ready = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private int _closed;

        internal bool Closed => Volatile.Read(ref _closed) != 0;

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _closed, 1) != 0)
            {
                return;
            }
            owner._clients.TryRemove(this, out _);
            Queue.Writer.TryComplete();
            Ready.TrySetCanceled();
        }
    }

    internal Subscription Subscribe()
    {
        var subscription = new Subscription(this);
        _clients.TryAdd(subscription, 0);
        return subscription;
    }

    internal async Task<bool> PollAsync(CancellationToken ct)
    {
        var clients = _clients.Keys;
        if (clients.Count == 0)
        {
            _position = null;
            return false;
        }

        // 마지막 연결 종료와 새 구독이 같은 폴링 주기 안에 일어나도 이전 연결의 위치를 쓰지 않는다.
        if (!clients.Any(c => c.Ready.Task.IsCompletedSuccessfully))
        {
            _position = null;
        }
        var batch = await stream.ReadAsync(_position, ct);
        if (batch is null)
        {
            return false; // Redis만 단절됐다. 기준점을 유지한다.
        }

        foreach (var client in clients)
        {
            if (client.Ready.TrySetResult())
            {
                // 현재 배치의 끝이 이 연결의 시작점이다.
                continue;
            }
            if (batch.Reset)
            {
                if (!client.Queue.Writer.TryWrite(null))
                {
                    client.Dispose();
                }
                continue;
            }

            foreach (var message in batch.Messages)
            {
                if (!client.Queue.Writer.TryWrite(message))
                {
                    // 느린 연결 하나로 모든 사용자의 전송을 막지 않는다. 재연결 시 화면을 갱신한다.
                    client.Dispose();
                    break;
                }
            }
        }

        var advanced = _position != batch.Position;
        _position = batch.Position;
        return advanced;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        try
        {
            while (!stoppingToken.IsCancellationRequested)
            {
                try
                {
                    if (!await PollAsync(stoppingToken))
                    {
                        await Task.Delay(TimeSpan.FromMilliseconds(250), stoppingToken);
                    }
                }
                catch (Exception ex) when (!stoppingToken.IsCancellationRequested)
                {
                    logger.LogError("Realtime stream read failed ({ErrorType})", ex.GetType().Name);
                    await Task.Delay(TimeSpan.FromSeconds(2), stoppingToken);
                }
            }
        }
        finally
        {
            foreach (var client in _clients.Keys)
            {
                client.Dispose();
            }
        }
    }
}
