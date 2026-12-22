using CloudSharp.Core.Abstractions.Messaging;
using CloudSharp.Core.Abstractions.Persistence.Trash;
using CloudSharp.Core.Domain.Common.Event;
using CloudSharp.Core.Domain.TrashOperations;
using CloudSharp.Core.Domain.TrashOperations.Event;
using CloudSharp.TestSupport.Fakes;
using FluentResults;

namespace CloudSharp.Core.Tests.UseCases.Trash;

internal sealed class RecordingTrashEffects(FakePersistenceSession session)
    : ITrashOperationAuditWriter, IEventCollector
{
    public List<(Type Kind, Guid OperationPublicId)> Events { get; } = [];
    public List<(Guid OperationPublicId, long? ActorUserId, string? Reason)> Audits { get; } = [];

    public void Add(IDomainEvent domainEvent)
    {
        RequireTransaction();
        var request = (TrashOperationRequested)domainEvent;
        Events.Add((typeof(TrashOperationRequested), request.TrashOperationPublicId));
    }

    public void Capture(TrashOperation operation)
    {
        RequireTransaction();
        Events.AddRange(operation.DomainEvents.Select(e => (e.GetType(), operation.PublicId)));
    }

    public Task<Result> RecordRequestAsync(
        TrashOperationSnapshot operation, CancellationToken cancellationToken = default)
    {
        RequireTransaction();
        Audits.Add((operation.PublicId, operation.RequestedByUserId, null));
        return Task.FromResult(Result.Ok());
    }

    public Task<Result> RecordRestartAsync(
        TrashOperationSnapshot operation, long adminUserId, string reason, CancellationToken cancellationToken = default)
    {
        RequireTransaction();
        Audits.Add((operation.PublicId, adminUserId, reason));
        return Task.FromResult(Result.Ok());
    }

    private void RequireTransaction()
    {
        if (!session.IsTransactionActive)
        {
            throw new InvalidOperationException("Trash events and audits must be registered inside a transaction.");
        }
    }
}
