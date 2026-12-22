using CloudSharp.Core.Abstractions.Messaging;
using CloudSharp.Core.Domain.FileAnalyses;
using CloudSharp.Core.Messaging;

namespace CloudSharp.Core.UseCases.Workers;

public static class JobRegistrationPolicy
{
    public static void Validate(
        WorkerJobSettings settings, IEnumerable<IJobHandler> handlers, TimeSpan shutdownTimeout)
    {
        var groups = settings.Groups;
        if (groups.Count == 0) throw new InvalidOperationException("At least one worker group is required.");
        var analysisGroups = new[] { Consumers.FileAnalysis, Consumers.MalwareScan, Consumers.Metadata };
        if (analysisGroups.Count(groups.ContainsKey) is 1 or 2)
            throw new InvalidOperationException("All three analysis groups must be enabled together.");

        var expected = new HashSet<(string Group, string Event)>();
        foreach (var route in EventCatalog.Routes.Values)
        {
            if (route.Name == "FileAnalysisPlanned")
            {
                foreach (var type in Enum.GetValues<FileAnalysisType>())
                {
                    var assignment = EventCatalog.AssignJob(route, 1, EventCatalog.AnalysisName(type));
                    var group = type == FileAnalysisType.MalwareScan ? Consumers.MalwareScan : Consumers.Metadata;
                    if (assignment.Kind != JobAssignmentKind.Execute || assignment.ConsumerGroup != group)
                        throw new InvalidOperationException($"Invalid analysis assignment for {type}.");
                    if (groups.ContainsKey(group)) expected.Add((group, route.Name));
                }
            }
            else if (route.Group is { } group && groups.ContainsKey(group))
            {
                expected.Add((group, route.Name));
            }
        }

        foreach (var (group, options) in groups)
        {
            var validLease = group == Consumers.Notification
                ? options.Mode == JobMode.Transactional && options.LeaseDuration == TimeSpan.Zero
                    && options.HeartbeatInterval == TimeSpan.Zero
                : options.Mode == JobMode.Leased && options.HeartbeatInterval >= TimeSpan.FromMilliseconds(1)
                    && options.HeartbeatInterval.TotalMilliseconds < uint.MaxValue
                    && options.HeartbeatInterval.Ticks <= options.LeaseDuration.Ticks / 3
                    && options.LeaseDuration.TotalMilliseconds < (long)options.ClaimIdle.TotalMilliseconds;
            if (!expected.Any(pair => pair.Group == group) || !validLease || options.Concurrency != 1
                || options.ClaimIdle < TimeSpan.FromMilliseconds(1) || options.ShutdownGrace <= TimeSpan.Zero
                || options.ShutdownGrace.TotalMilliseconds >= uint.MaxValue || options.ShutdownGrace >= shutdownTimeout)
                throw new InvalidOperationException($"Invalid worker settings for group '{group}'.");
        }

        foreach (var handler in handlers)
        {
            if (!expected.Remove((handler.ConsumerGroup, handler.EventType))
                || handler.Mode != groups[handler.ConsumerGroup].Mode
                || !handler.SupportedVersions.Contains(1) || handler.ContractVersion < 1)
                throw new InvalidOperationException(
                    $"Invalid or duplicate handler for '{handler.ConsumerGroup}/{handler.EventType}'.");
        }

        if (expected.Count != 0)
            throw new InvalidOperationException($"Missing worker handler for {expected.First()}.");
    }
}
