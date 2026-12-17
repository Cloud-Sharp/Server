using CloudSharp.Core.Abstractions.Messaging;
using CloudSharp.Core.Abstractions.Persistence.Trash;
using CloudSharp.Core.Domain.Common.Event;
using CloudSharp.Core.Domain.TrashOperations.Event;
using CloudSharp.TestSupport.Fakes;
using FluentResults;

namespace CloudSharp.Core.Tests.UseCases.Trash;

internal sealed class RecordingTrashEffects(FakePersistenceSession session)
    : ITrashOperationEventWriter, ITrashOperationAuditWriter, IEventCollector
{
    public List<(TrashOperationEventKind Kind, Guid OperationPublicId)> Events { get; } = [];
    public List<(Guid OperationPublicId, long? ActorUserId, string? Reason)> Audits { get; } = [];

    public void Add(IDomainEvent domainEvent)
    {
        RequireTransaction();
        var request = (TrashOperationRequested)domainEvent;
        Events.Add((TrashOperationEventKind.TrashOperationRequested, request.TrashOperationPublicId));
    }

    public Task<Result> AddAsync(
        TrashOperationEventKind kind, Guid operationPublicId, CancellationToken cancellationToken = default)
    {
        RequireTransaction();
        Events.Add((kind, operationPublicId));
        return Task.FromResult(Result.Ok());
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
