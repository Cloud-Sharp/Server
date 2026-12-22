using System.Text.Json;
using CloudSharp.Core.Abstractions.Messaging;
using CloudSharp.Core.Abstractions.Transactions;
using CloudSharp.Core.Common.Errors;
using CloudSharp.Core.Domain.TrashOperations.Event;
using CloudSharp.Core.Messaging;
using CloudSharp.Core.UseCases;
using CloudSharp.Core.UseCases.Notifications.Dtos;
using CloudSharp.Core.UseCases.Notifications.Projections;
using CloudSharp.Infrastructure.Persistence.DbContext;
using CloudSharp.Infrastructure.Persistence.Entities;
using FluentResults;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using NUnit.Framework;

namespace CloudSharp.Worker.IntegrationTests;

public sealed partial class ConsumerGroupTests
{
    [Test]
    public async Task ConsumeAsync_ShouldRollBackSavedNotificationAndQuarantineOnceWithHandlerCode()
    {
        var calls = 0;
        using var host = CreateHost(customize: services =>
            services.AddScoped<IUseCase<ProjectNotificationsCommand, ProjectNotificationsResultDto>>(provider =>
                new FailAfterSave(provider.GetRequiredService<ProjectNotificationsUseCase>(),
                    provider.GetRequiredService<IUnitOfWork>(), () => calls++)));
        var user = Guid.CreateVersion7();
        await using var scope = host.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        await db.Database.ExecuteSqlAsync($"""
            INSERT INTO users (public_id, email, normalized_email, password_hash, created_at, updated_at)
                VALUES ({user}, 'recipient@example.test', 'recipient@example.test', 'unused', now(), now())
            """);
        var notice = EventCatalog.Map(new TreePurged(Guid.CreateVersion7(), Guid.CreateVersion7(),
            Guid.CreateVersion7(), user, DateTimeOffset.UtcNow))!.Message;
        await SendAsync(notice);
        await SendAsync(notice);
        await Runner(host, Consumers.Notification).ConsumeAsync(default);
        Assert.That(calls, Is.EqualTo(1));
        Assert.That(await db.Notifications.CountAsync(), Is.Zero);
        var row = await db.WorkerJobExecutions.AsNoTracking().SingleAsync();
        Assert.That(row.Status, Is.EqualTo(WorkerExecutionStatus.Dead));
        Assert.That(row.LastErrorCode, Is.EqualTo(ErrorCodes.Trash.InvalidState));
        Assert.That(row.LeaseExpiresAt, Is.Null);
        var copy = (await Redis.StreamRangeAsync(Dlq)).Single();
        using var doc = JsonDocument.Parse(copy["failure"].ToString());
        Assert.That(doc.RootElement.GetProperty("errorCode").GetString(), Is.EqualTo(row.LastErrorCode));
        Assert.That(await PendingAsync(Consumers.Notification), Is.Zero);
    }

    private sealed class FailAfterSave(ProjectNotificationsUseCase projection, IUnitOfWork unit, Action recorded)
        : IUseCase<ProjectNotificationsCommand, ProjectNotificationsResultDto>
    {
        public async Task<Result<ProjectNotificationsResultDto>> ExecuteAsync(
            ProjectNotificationsCommand input, CancellationToken cancellationToken = default)
        {
            var projected = await projection.ExecuteAsync(input, cancellationToken);
            if (projected.IsFailed) return projected;
            var saved = await unit.SaveChangesAsync(cancellationToken);
            if (saved.Value == 1) recorded();
            return Result.Fail<ProjectNotificationsResultDto>(
                new Error("rejected").WithMetadata(CloudSharpError.ErrorCodeMetadataKey, ErrorCodes.Trash.InvalidState));
        }
    }
}
