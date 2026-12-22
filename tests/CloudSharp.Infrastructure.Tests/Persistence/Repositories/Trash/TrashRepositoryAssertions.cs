using CloudSharp.Core.Abstractions.Persistence.Trash;
using CloudSharp.Core.Domain.Common.Event;
using CloudSharp.Core.Domain.TrashOperations;
using CloudSharp.Core.UseCases.Contents.Dtos;
using CloudSharp.Core.UseCases.Trash;
using CloudSharp.Infrastructure.Tests.Persistence.Repositories.Contents;
using FluentResults;
using NUnit.Framework;

namespace CloudSharp.Infrastructure.Tests.Persistence.Repositories.Trash;

internal static class TrashRepositoryAssertions
{
    public static void AssertOperationMatchesRow(TrashOperationSnapshot snapshot, TrashOperationRow row)
    {
        var targetEntryId = row.FileId ?? row.FolderId;
        Assert.Multiple(() =>
        {
            Assert.That(snapshot.Id, Is.EqualTo(row.Id));
            Assert.That(snapshot.PublicId, Is.EqualTo(row.PublicId));
            Assert.That(snapshot.SpaceId, Is.EqualTo(row.SpaceId));
            Assert.That(snapshot.MountId, Is.EqualTo(row.MountId));
            Assert.That(snapshot.RequestedByUserId, Is.EqualTo(row.RequestedByUserId));
            Assert.That(snapshot.OperationType, Is.EqualTo(Enum.Parse<TrashOperationType>(row.OperationType, true)));
            Assert.That(snapshot.TargetEntryId, Is.EqualTo(targetEntryId));
            Assert.That(snapshot.Target, Is.EqualTo(new TrashTarget(
                row.TargetType == "FILE" ? ContentEntryType.File : ContentEntryType.Folder,
                row.TargetPublicId)));
            Assert.That(snapshot.Status, Is.EqualTo(Enum.Parse<TrashOperationStatus>(row.Status, true)));
            Assert.That(snapshot.ProcessedCount, Is.EqualTo(row.ProcessedCount));
            Assert.That(snapshot.Attempt, Is.EqualTo(row.Attempt));
            Assert.That(snapshot.LastErrorCode, Is.EqualTo(row.LastErrorCode));
            Assert.That(snapshot.CreatedAt, Is.EqualTo(row.CreatedAt));
            Assert.That(snapshot.UpdatedAt, Is.EqualTo(row.UpdatedAt));
            Assert.That(snapshot.Location, Is.EqualTo(new ContentLocation(row.SpacePublicId, row.MountPublicId)));
            Assert.That(snapshot.RequesterPublicId, Is.EqualTo(row.RequesterPublicId));
            Assert.That(snapshot.WorkerId, Is.EqualTo(row.WorkerId));
            Assert.That(snapshot.LeaseExpiresAt, Is.EqualTo(row.LeaseExpiresAt));
            Assert.That(snapshot.Cursor, Is.EqualTo(row.Cursor));
            Assert.That(snapshot.StartedAt, Is.EqualTo(row.StartedAt));
            Assert.That(snapshot.CompletedAt, Is.EqualTo(row.CompletedAt));
        });
    }

    public static void AssertCursorInvalid(ResultBase result, string context) =>
        ContentRepositoryAssertions.AssertCursorInvalid(result, context);
}
