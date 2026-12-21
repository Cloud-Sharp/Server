using CloudSharp.Core.Abstractions.Transactions;
using CloudSharp.Core.Common.Errors;
using CloudSharp.Infrastructure.Persistence.DbContext;
using CloudSharp.Infrastructure.Persistence.Entities;
using FluentResults;
using Microsoft.EntityFrameworkCore;

namespace CloudSharp.Infrastructure.Persistence.Transactions;

internal sealed class EfCoreUnitOfWork(AppDbContext dbContext) : IUnitOfWork
{
    public async Task<Result<int>> SaveChangesAsync(CancellationToken cancellationToken = default)
    {
        var events = dbContext.Events;
        var standalone = !events.InAttempt && dbContext.Database.CurrentTransaction is null;
        if (!events.InAttempt) events.ManualTransaction = dbContext.Database.CurrentTransaction?.TransactionId;
        var saved = false;
        try
        {
            var staged = await events.StageAsync(dbContext, cancellationToken);
            var result = await dbContext.TrySaveChangesAsync(cancellationToken);
            if (result.IsSuccess)
            {
                events.Saved(staged);
                saved = true;
                if (standalone) events.Committed();
            }
            return result.IsSuccess
                ? result
                : Result.Fail<int>(result.Errors.Select(TranslateConstraintError));
        }
        catch (DbUpdateConcurrencyException)
        {
            return Result.Fail<int>(CommonError.PreconditionFailed());
        }
        catch (Exception exception) when (PostgresAvailabilityErrors.IsDependencyUnavailable(exception))
        {
            return Result.Fail<int>(CommonError.DependencyUnavailable());
        }
        finally
        {
            if (!saved)
            {
                if (standalone) events.Reset();
                else events.SaveFailed();
            }
        }
    }

    private IError TranslateConstraintError(IError error) => error switch
    {
        DbConstraintViolationError { Kind: DbConstraintKind.Check, ConstraintName: "chk_share_links_limit" }
            => ShareLinkError.DownloadLimitTooSmall(),
        DbConstraintViolationError { Kind: DbConstraintKind.Unique, ConstraintName: "ux_file_analyses_execution" }
            => new AnalysisExecutionConflictError(),
        DbConstraintViolationError { Kind: DbConstraintKind.Unique } constraint
            when TrashOperationConflictError.IsActiveConstraint(constraint.ConstraintName)
            => new TrashOperationConflictError(),
        DbConstraintViolationError { Kind: DbConstraintKind.Unique, ConstraintName: "ux_users_normalized_email" }
            => UserError.EmailConflict(),
        DbConstraintViolationError { Kind: DbConstraintKind.Unique, ConstraintName: "ux_users_normalized_user_name" }
            => UserError.NameConflict(),
        DbConstraintViolationError { Kind: DbConstraintKind.Unique, ConstraintName: "ux_entries_parent_name_live" }
            => new ContentNameConflictError(),
        DbConstraintViolationError { Kind: DbConstraintKind.Unique, ConstraintName: "ux_tags_space_name" }
            => new TagNameConflictError(),
        DbConstraintViolationError { Kind: DbConstraintKind.Unique, ConstraintName: "ux_tags_space_auto_tag_key" }
            => new TagAutoTagKeyConflictError(),
        DbConstraintViolationError { Kind: DbConstraintKind.Unique, ConstraintName: "ux_file_tags_file_tag_live" }
            => new FileTagConflictError(),
        // 여러 INSERT/UPDATE가 같은 배치에 있으면 Npgsql이 앞 명령의 Entry를 보고할 수 있다.
        DbConstraintViolationError { Kind: DbConstraintKind.Unique, ConstraintName: "ux_space_memberships_current_space_user" }
            when dbContext.ChangeTracker.Entries<SpaceMembershipEntity>().Any(entry => entry.State == EntityState.Added)
            => CommonError.PreconditionFailed(),
        DbConstraintViolationError constraintError when IsMembershipRoleWriteConflict(constraintError)
            => CommonError.PreconditionFailed(),
        DbConstraintViolationError constraintError when IsMountGrantWriteConflict(constraintError)
            => CommonError.PreconditionFailed(),
        _ => error,
    };

    private bool IsMembershipRoleWriteConflict(DbConstraintViolationError error)
    {
        if (error is not ({ Kind: DbConstraintKind.Unique, ConstraintName: "pk_space_membership_roles" }
            or { Kind: DbConstraintKind.ForeignKey, ConstraintName: "fk_space_membership_roles_membership" }))
        {
            return false;
        }

        // A role insert can lose to a concurrent update or delete before the parent version check runs.
        var updatedMemberships = dbContext.ChangeTracker.Entries<SpaceMembershipEntity>()
            .Where(entry => entry.State == EntityState.Modified && entry.Property(member => member.Version).IsModified)
            .Select(entry => (entry.Entity.Id, entry.Entity.SpaceId))
            .ToHashSet();

        return error.OriginalException.Entries.Any(entry =>
            entry.State == EntityState.Added
            && entry.Entity is SpaceMembershipRoleEntity link
            && updatedMemberships.Contains((link.MembershipId, link.SpaceId)));
    }

    private bool IsMountGrantWriteConflict(DbConstraintViolationError error)
    {
        var isRoleConflict = error is { Kind: DbConstraintKind.Unique, ConstraintName: "pk_mount_role_grants" }
            or { Kind: DbConstraintKind.ForeignKey, ConstraintName: "fk_mount_role_grants_mount" };
        var isUserConflict = error is { Kind: DbConstraintKind.Unique, ConstraintName: "pk_mount_user_grants" }
            or { Kind: DbConstraintKind.ForeignKey, ConstraintName: "fk_mount_user_grants_mount" };
        if (!isRoleConflict && !isUserConflict)
        {
            return false;
        }

        var updatedMountIds = dbContext.ChangeTracker.Entries<MountEntity>()
            .Where(entry => entry.State == EntityState.Modified && entry.Property(mount => mount.Version).IsModified)
            .Select(entry => entry.Entity.Id)
            .ToHashSet();

        return error.OriginalException.Entries.Any(entry =>
            entry.State == EntityState.Added
            && ((isRoleConflict && entry.Entity is MountRoleGrantEntity roleGrant
                    && updatedMountIds.Contains(roleGrant.MountId))
                || (isUserConflict && entry.Entity is MountUserGrantEntity userGrant
                    && updatedMountIds.Contains(userGrant.MountId))));
    }

    private sealed class AnalysisExecutionConflictError()
        : CloudSharpError(new ErrorDefinition(ErrorCodes.FileAnalysis.InvalidState),
            "This analysis execution sequence already exists.");

    private sealed class ContentNameConflictError()
        : CloudSharpError(
            new ErrorDefinition(ErrorCodes.Content.NameConflict),
            "The destination already contains an entry with this name.");

    private sealed class TagNameConflictError()
        : CloudSharpError(
            new ErrorDefinition(ErrorCodes.Tag.NameConflict),
            "The space already contains an active tag with this name.");

    private sealed class TagAutoTagKeyConflictError()
        : CloudSharpError(
            new ErrorDefinition(ErrorCodes.Tag.AutoTagKeyConflict),
            "The space already contains a tag with this automatic tag key.");

    private sealed class FileTagConflictError()
        : CloudSharpError(
            new ErrorDefinition(ErrorCodes.Tag.FileTagConflict),
            "The file already has a live connection to this tag.");
}
