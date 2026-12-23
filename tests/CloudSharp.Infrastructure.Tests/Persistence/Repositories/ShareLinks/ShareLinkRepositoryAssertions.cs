using System.Text.Json;
using CloudSharp.Core.Abstractions.Persistence.Folders;
using CloudSharp.Core.Abstractions.Persistence.ShareLinks;
using CloudSharp.Core.Domain.Common.Event;
using CloudSharp.Core.Domain.Folders;
using CloudSharp.Core.Domain.Mounts;
using CloudSharp.Core.Domain.ShareLinks;
using CloudSharp.Core.Domain.Spaces;
using CloudSharp.Infrastructure.Tests.Persistence.Repositories.Files;
using FluentResults;
using NUnit.Framework;
using FileDomain = CloudSharp.Core.Domain.Files.File;

namespace CloudSharp.Infrastructure.Tests.Persistence.Repositories.ShareLinks;

/// <summary>Share Link 저장소 계약 테스트의 snapshot과 저장 행 비교 도구다.</summary>
internal static class ShareLinkRepositoryAssertions
{
    public static void AssertSuccess(ResultBase result) =>
        Assert.That(result.IsSuccess, Is.True, result.ToString());

    public static T RequireSuccess<T>(Result<T> result)
    {
        Assert.That(result.IsSuccess, Is.True, result.ToString());
        return result.Value;
    }

    public static void AssertErrorCode(ResultBase result, string expectedCode) =>
        FolderRepositoryAssertions.AssertErrorCode(result, expectedCode);

    public static void AssertPreconditionFailed(ResultBase result) =>
        AssertErrorCode(result, CloudSharp.Core.Common.Errors.ErrorCodes.Common.PreconditionFailed);

    public static void AssertDependencyUnavailable(ResultBase result) =>
        AssertErrorCode(result, CloudSharp.Core.Common.Errors.ErrorCodes.Common.DependencyUnavailable);

    public static void AssertCursorInvalid(ResultBase result, string context) =>
        Assert.Multiple(() =>
        {
            Assert.That(result.IsFailed, Is.True, context);
            Assert.That(
                result.Errors.Any(error =>
                    error.Metadata.TryGetValue(
                        CloudSharp.Core.Common.Errors.CloudSharpError.ErrorCodeMetadataKey, out var code)
                    && code is string value
                    && value == CloudSharp.Core.Common.Errors.ErrorCodes.Common.CursorInvalid),
                Is.True,
                $"{context}: expected CURSOR_INVALID: {result}");
        });

    public static void AssertNoTracking(FolderRepositoryScope scope) =>
        Assert.That(scope.Context.ChangeTracker.Entries().ToArray(), Is.Empty,
            "The read must not leave EF tracking entries.");

    public static void AssertLinkMatchesRow(ShareLink link, ShareLinkRow row, ContentLocation? expectedLocation = null)
    {
        var expectedTargetType = link.Target.Type == ShareLinkTargetType.File ? "FILE" : "FOLDER";
        Assert.Multiple(() =>
        {
            Assert.That(link.Id, Is.EqualTo(row.Id));
            Assert.That(link.PublicId, Is.EqualTo(row.PublicId));
            Assert.That(link.SpaceId, Is.EqualTo(row.SpaceId));
            Assert.That(link.MountId, Is.EqualTo(row.MountId));
            Assert.That(link.CreatedByUserId, Is.EqualTo(row.CreatedByUserId));
            Assert.That(link.TokenHash.Value, Is.EqualTo(row.TokenHash));
            Assert.That(link.Title, Is.EqualTo(row.Title));
            Assert.That(link.PasswordHash, Is.EqualTo(row.PasswordHash));
            Assert.That(expectedTargetType, Is.EqualTo(row.TargetType));
            Assert.That(link.Target.Type, Is.EqualTo(row.TargetType == "FILE"
                ? ShareLinkTargetType.File : ShareLinkTargetType.Folder));
            Assert.That(link.Target.FileId, Is.EqualTo(row.FileId));
            Assert.That(link.Target.FolderId, Is.EqualTo(row.FolderId));
            Assert.That(link.Target.FileId is null || link.Target.FolderId is null, Is.True);
            Assert.That(link.Status.ToString().ToUpperInvariant(), Is.EqualTo(row.Status));
            Assert.That(link.AllowPreview, Is.EqualTo(row.AllowPreview));
            Assert.That(link.AllowDownload, Is.EqualTo(row.AllowDownload));
            Assert.That(link.ExpiresAt, Is.EqualTo(row.ExpiresAt));
            Assert.That(link.MaxDownloadCount, Is.EqualTo(row.MaxDownloadCount));
            Assert.That(link.DownloadAttemptCount, Is.EqualTo(row.DownloadAttemptCount));
            Assert.That(link.DownloadCompletedCount, Is.EqualTo(row.DownloadCompletedCount));
            Assert.That(link.Version, Is.EqualTo(row.Version));
            Assert.That(link.CreatedAt, Is.EqualTo(row.CreatedAt));
            Assert.That(link.UpdatedAt, Is.EqualTo(row.UpdatedAt));
            Assert.That(link.LastAccessedAt, Is.EqualTo(row.LastAccessedAt));
            Assert.That(link.DisabledAt, Is.EqualTo(row.DisabledAt));
            Assert.That(link.RevokedAt, Is.EqualTo(row.RevokedAt));
            if (expectedLocation is { } location)
            {
                Assert.That(link.Location, Is.EqualTo(location));
            }
        });
    }

    public static void AssertReadSnapshotMatchesRow(
        ShareLinkReadSnapshot snapshot,
        ShareLinkRow row,
        EntryRow targetRow,
        ShareLinkUserRow creatorRow,
        Guid? spacePublicId = null,
        Guid? mountPublicId = null)
    {
        var location = spacePublicId is { } space && mountPublicId is { } mount
            ? new ContentLocation(space, mount)
            : (ContentLocation?)null;
        AssertLinkMatchesRow(snapshot.Link, row, location);
        Assert.Multiple(() =>
        {
            Assert.That(snapshot.Target.PublicId, Is.EqualTo(targetRow.PublicId));
            Assert.That(snapshot.Target.Name, Is.EqualTo(targetRow.Name));
            Assert.That(FolderRepositoryTestDatabase.ToLabel(snapshot.Target.Status),
                Is.EqualTo(targetRow.LifecycleStatus));
            Assert.That(snapshot.CreatedByPublicId, Is.EqualTo(creatorRow.PublicId));
            Assert.That(snapshot.CreatedByDisplayName, Is.EqualTo(creatorRow.DisplayName));
        });
    }

    public static void AssertAncestorMatchesRow(FolderAncestor ancestor, EntryRow row) => Assert.Multiple(() =>
    {
        Assert.That(ancestor.Id, Is.EqualTo(row.Id));
        Assert.That(ancestor.PublicId, Is.EqualTo(row.PublicId));
        Assert.That(ancestor.Name, Is.EqualTo(row.Name));
        Assert.That(FolderRepositoryTestDatabase.ToLabel(ancestor.Status), Is.EqualTo(row.LifecycleStatus));
    });

    public static void AssertAccessSnapshotMatchesRows(
        ShareLinkAccessSnapshot snapshot,
        ShareLinkRow row,
        SpaceStatus spaceStatus,
        MountStatus mountStatus,
        EntryRow targetRow,
        IReadOnlyList<EntryRow> ancestorRows,
        StoredFileRows? fileRows,
        Guid spacePublicId,
        Guid mountPublicId)
    {
        AssertLinkMatchesRow(snapshot.Link, row, new ContentLocation(spacePublicId, mountPublicId));
        Assert.Multiple(() =>
        {
            Assert.That(snapshot.SpaceStatus, Is.EqualTo(spaceStatus));
            Assert.That(snapshot.MountStatus, Is.EqualTo(mountStatus));
            Assert.That(snapshot.Target.PublicId, Is.EqualTo(targetRow.PublicId));
            Assert.That(snapshot.Target.Name, Is.EqualTo(targetRow.Name));
            Assert.That(FolderRepositoryTestDatabase.ToLabel(snapshot.Target.Status),
                Is.EqualTo(targetRow.LifecycleStatus));
            Assert.That(snapshot.Ancestors.Select(ancestor => ancestor.Id),
                Is.EqualTo(ancestorRows.Select(ancestor => ancestor.Id)));
        });
        for (var index = 0; index < ancestorRows.Count; index++)
        {
            AssertAncestorMatchesRow(snapshot.Ancestors[index], ancestorRows[index]);
        }

        if (fileRows is null)
        {
            Assert.That(snapshot.File, Is.Null);
        }
        else
        {
            Assert.That(snapshot.File, Is.Not.Null);
            FileRepositoryAssertions.AssertMatchesRow(snapshot.File!, fileRows);
            Assert.Multiple(() =>
            {
                Assert.That(snapshot.Target.PublicId, Is.EqualTo(fileRows.Entry.PublicId));
                Assert.That(snapshot.Target.Name, Is.EqualTo(fileRows.Entry.Name));
                Assert.That(snapshot.Link.Target.FileId, Is.EqualTo(fileRows.Entry.Id));
            });
        }
    }

    public static void AssertAccessSnapshotsEquivalent(ShareLinkAccessSnapshot expected, ShareLinkAccessSnapshot actual)
    {
        AssertLinkEquivalent(expected.Link, actual.Link);
        Assert.Multiple(() =>
        {
            Assert.That(actual.SpaceStatus, Is.EqualTo(expected.SpaceStatus));
            Assert.That(actual.MountStatus, Is.EqualTo(expected.MountStatus));
            Assert.That(actual.Target, Is.EqualTo(expected.Target));
            Assert.That(actual.Ancestors, Is.EqualTo(expected.Ancestors));
        });
        AssertFileEquivalent(expected.File, actual.File);
    }

    public static void AssertLinkEquivalent(ShareLink expected, ShareLink actual) => Assert.Multiple(() =>
    {
        Assert.That(actual.Id, Is.EqualTo(expected.Id));
        Assert.That(actual.PublicId, Is.EqualTo(expected.PublicId));
        Assert.That(actual.Location, Is.EqualTo(expected.Location));
        Assert.That(actual.SpaceId, Is.EqualTo(expected.SpaceId));
        Assert.That(actual.MountId, Is.EqualTo(expected.MountId));
        Assert.That(actual.CreatedByUserId, Is.EqualTo(expected.CreatedByUserId));
        Assert.That(actual.TokenHash.Value, Is.EqualTo(expected.TokenHash.Value));
        Assert.That(actual.Target.Type, Is.EqualTo(expected.Target.Type));
        Assert.That(actual.Target.FileId, Is.EqualTo(expected.Target.FileId));
        Assert.That(actual.Target.FolderId, Is.EqualTo(expected.Target.FolderId));
        Assert.That(actual.Status, Is.EqualTo(expected.Status));
        Assert.That(actual.Policy, Is.EqualTo(expected.Policy));
        Assert.That(actual.PasswordHash, Is.EqualTo(expected.PasswordHash));
        Assert.That(actual.DownloadAttemptCount, Is.EqualTo(expected.DownloadAttemptCount));
        Assert.That(actual.DownloadCompletedCount, Is.EqualTo(expected.DownloadCompletedCount));
        Assert.That(actual.LastAccessedAt, Is.EqualTo(expected.LastAccessedAt));
        Assert.That(actual.Version, Is.EqualTo(expected.Version));
        Assert.That(actual.CreatedAt, Is.EqualTo(expected.CreatedAt));
        Assert.That(actual.UpdatedAt, Is.EqualTo(expected.UpdatedAt));
        Assert.That(actual.DisabledAt, Is.EqualTo(expected.DisabledAt));
        Assert.That(actual.RevokedAt, Is.EqualTo(expected.RevokedAt));
    });

    public static void AssertFileEquivalent(FileDomain? expected, FileDomain? actual)
    {
        if (expected is null || actual is null)
        {
            Assert.That(actual, Is.EqualTo(expected));
            return;
        }

        Assert.Multiple(() =>
        {
            Assert.That(actual.Id, Is.EqualTo(expected.Id));
            Assert.That(actual.PublicId, Is.EqualTo(expected.PublicId));
            Assert.That(actual.SpaceId, Is.EqualTo(expected.SpaceId));
            Assert.That(actual.MountId, Is.EqualTo(expected.MountId));
            Assert.That(actual.ParentFolderId, Is.EqualTo(expected.ParentFolderId));
            Assert.That(actual.CreatedByUserId, Is.EqualTo(expected.CreatedByUserId));
            Assert.That(actual.Name, Is.EqualTo(expected.Name));
            Assert.That(actual.NormalizedName, Is.EqualTo(expected.NormalizedName));
            Assert.That(actual.LifecycleStatus, Is.EqualTo(expected.LifecycleStatus));
            Assert.That(actual.TrashOperationId, Is.EqualTo(expected.TrashOperationId));
            Assert.That(actual.Version, Is.EqualTo(expected.Version));
            Assert.That(actual.CreatedAt, Is.EqualTo(expected.CreatedAt));
            Assert.That(actual.UpdatedAt, Is.EqualTo(expected.UpdatedAt));
            Assert.That(actual.TrashedAt, Is.EqualTo(expected.TrashedAt));
            Assert.That(actual.PurgedAt, Is.EqualTo(expected.PurgedAt));
            Assert.That(actual.StorageProvider, Is.EqualTo(expected.StorageProvider));
            Assert.That(actual.StorageObjectKey, Is.EqualTo(expected.StorageObjectKey));
            Assert.That(actual.SizeBytes, Is.EqualTo(expected.SizeBytes));
            Assert.That(actual.MimeType, Is.EqualTo(expected.MimeType));
            Assert.That(actual.Sha256Checksum, Is.EqualTo(expected.Sha256Checksum));
            Assert.That(actual.ScanStatus, Is.EqualTo(expected.ScanStatus));
            Assert.That(actual.MalwareReleasedAt, Is.EqualTo(expected.MalwareReleasedAt));
        });
    }

    public static long PayloadVersion(ShareLinkOutboxRow row) =>
        PayloadProperty(row.PayloadJson, "aggregateVersion").GetInt64();

    public static Guid PayloadGuid(ShareLinkOutboxRow row, string name)
    {
        var property = PayloadProperty(row.PayloadJson, name);
        return Guid.Parse(property.GetString()!);
    }

    public static string? PayloadString(ShareLinkOutboxRow row, string name)
    {
        using var document = JsonDocument.Parse(row.PayloadJson);
        if (!TryGetProperty(document.RootElement, name, out var property))
        {
            return null;
        }

        return property.ValueKind == JsonValueKind.Null ? null : property.GetString();
    }

    private static JsonElement PayloadProperty(string payloadJson, string name)
    {
        using var document = JsonDocument.Parse(payloadJson);
        return TryGetProperty(document.RootElement, name, out var property)
            ? property.Clone()
            : throw new AssertionException($"Outbox payload has no '{name}' property: {payloadJson}");
    }

    private static bool TryGetProperty(JsonElement element, string name, out JsonElement value)
    {
        if (element.ValueKind == JsonValueKind.Object)
        {
            if (element.TryGetProperty(name, out value))
            {
                return true;
            }

            foreach (var property in element.EnumerateObject())
            {
                if (string.Equals(property.Name, name, StringComparison.OrdinalIgnoreCase))
                {
                    value = property.Value;
                    return true;
                }
            }
        }

        value = default;
        return false;
    }

    public static void AssertSystemAudit(ShareLinkAuditRow row, DateTimeOffset occurredAt) => Assert.Multiple(() =>
    {
        Assert.That(row.EventId, Is.Not.EqualTo(Guid.Empty));
        Assert.That(string.IsNullOrWhiteSpace(row.EventType), Is.False);
        Assert.That(row.ActorType, Is.EqualTo("SYSTEM"));
        Assert.That(row.ActorUserId, Is.Null);
        Assert.That(row.ActorPublicId, Is.Null);
        Assert.That(row.Outcome, Is.EqualTo("SUCCESS"));
        Assert.That(row.OccurredAt, Is.EqualTo(occurredAt));
    });

    public static void AssertAuditReferences(
        ShareLinkAuditRow row,
        ShareLinkRow link,
        EntryRow target,
        Guid spacePublicId,
        Guid mountPublicId)
    {
        Assert.That(row.MetadataJson, Is.Not.Null.And.Not.Empty);
        using var document = JsonDocument.Parse(row.MetadataJson);
        Assert.That(document.RootElement.ValueKind, Is.EqualTo(JsonValueKind.Object));
        Assert.Multiple(() =>
        {
            Assert.That(row.SpaceId, Is.EqualTo(link.SpaceId));
            Assert.That(row.SpacePublicId, Is.EqualTo(spacePublicId));
            Assert.That(ContainsIdentifier(row, link.PublicId), Is.True,
                $"Audit row must preserve share link public id: {row.SubjectType} / {row.MetadataJson}");
            Assert.That(ContainsIdentifier(row, target.PublicId), Is.True,
                $"Audit row must preserve target public id: {row.SubjectType} / {row.MetadataJson}");
            Assert.That(ContainsIdentifier(row, mountPublicId), Is.True,
                $"Audit row must preserve mount public id: {row.SubjectType} / {row.MetadataJson}");
            Assert.That(ContainsTypeValue(row, link.TargetType), Is.True,
                $"Audit row must preserve target type {link.TargetType}: {row.SubjectType} / {row.MetadataJson}");
        });
    }

    public static void AssertAuditDoesNotContainSecret(ShareLinkAuditRow row, string? secret)
    {
        if (secret is null)
        {
            return;
        }

        Assert.That(row.MetadataJson, Does.Not.Contain(secret));
        Assert.That(row.SubjectType ?? string.Empty, Does.Not.Contain(secret));
        Assert.That(row.ReasonCode ?? string.Empty, Does.Not.Contain(secret));
        Assert.That(row.EventType, Does.Not.Contain(secret));
    }

    public static bool ContainsIdentifier(ShareLinkAuditRow row, Guid value)
    {
        if (row.SubjectPublicId == value)
        {
            return true;
        }

        var text = value.ToString("D");
        return row.MetadataJson.Contains(text, StringComparison.OrdinalIgnoreCase)
            || (row.SubjectType?.Contains(text, StringComparison.OrdinalIgnoreCase) ?? false);
    }

    public static bool ContainsTypeValue(ShareLinkAuditRow row, string targetType)
    {
        var labels = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            targetType,
            targetType == "FILE" ? "File" : "Folder",
        };
        var texts = JsonStringValues(row.MetadataJson).ToList();
        if (row.SubjectType is not null)
        {
            texts.Add(row.SubjectType);
        }

        return texts.Any(text => labels.Contains(text)) ||
               labels.Any(label => row.MetadataJson.Contains($"\"{label}\"", StringComparison.OrdinalIgnoreCase));
    }

    private static IReadOnlyList<string> JsonStringValues(string metadataJson)
    {
        using var document = JsonDocument.Parse(metadataJson);
        var values = new List<string>();
        CollectStrings(document.RootElement, values);
        return values;
    }

    private static void CollectStrings(JsonElement element, List<string> values)
    {
        switch (element.ValueKind)
        {
            case JsonValueKind.String:
                values.Add(element.GetString()!);
                break;
            case JsonValueKind.Object:
                foreach (var property in element.EnumerateObject())
                {
                    CollectStrings(property.Value, values);
                }
                break;
            case JsonValueKind.Array:
                foreach (var item in element.EnumerateArray())
                {
                    CollectStrings(item, values);
                }
                break;
        }
    }
}
