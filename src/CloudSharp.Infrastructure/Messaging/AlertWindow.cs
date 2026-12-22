using System.Diagnostics;

namespace CloudSharp.Infrastructure.Messaging;

internal sealed class AlertWindow
{
    private readonly HashSet<string> _seen = new(StringComparer.Ordinal);
    private long _start = Stopwatch.GetTimestamp();

    public bool ShouldReport(string key)
    {
        lock (_seen)
        {
            if (Stopwatch.GetElapsedTime(_start) >= TimeSpan.FromMinutes(5))
            {
                _seen.Clear();
                _start = Stopwatch.GetTimestamp();
            }
            if (_seen.Count >= 4096) _seen.Clear();
            return _seen.Add(key);
        }
    }
}
