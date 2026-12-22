using System.Collections.Concurrent;
using Microsoft.Extensions.Logging;

namespace CloudSharp.Infrastructure.Tests.Persistence.Repositories.ShareLinks;

/// <summary>
/// 테스트 서비스에 등록한 로거가 기록한 로그를 모은다. Share Link 공개 조회가 token 해시와
/// 비밀번호 해시를 로그에 남기지 않는지 확인할 때 쓴다.
/// </summary>
internal sealed class ShareLinkTestLogCollector : ILoggerProvider
{
    private readonly ConcurrentQueue<string> messages = new();

    public IReadOnlyList<string> Messages => messages.ToArray();

    public ILogger CreateLogger(string categoryName) => new CollectorLogger(this, categoryName);

    public void Add(string message) => messages.Enqueue(message);

    public void Clear()
    {
        while (messages.TryDequeue(out _))
        {
        }
    }

    public void Dispose()
    {
    }

    private sealed class CollectorLogger(ShareLinkTestLogCollector owner, string category) : ILogger
    {
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => logLevel != LogLevel.None;

        public void Log<TState>(
            LogLevel logLevel,
            EventId eventId,
            TState state,
            Exception? exception,
            Func<TState, Exception?, string> formatter)
        {
            var line = $"{logLevel}|{category}|{formatter(state, exception)}";
            if (exception is not null)
            {
                line += $"|{exception}";
            }

            owner.Add(line);
        }
    }
}
