using Microsoft.EntityFrameworkCore;
using Npgsql;
using ShopConnector.Application.Events;

namespace ShopConnector.Persistence;

/// <summary>
/// The outbox in the connector's PostgreSQL database (research R1, R5), with the five fixed queries of data-model.md.
/// Every database failure becomes <see cref="EventStoreUnavailableException"/>; the message never carries the
/// connection string.
/// </summary>
internal sealed class EfCatalogChangeOutbox(ConnectorDbContext db, EventStoreReadiness readiness, ILogger<EfCatalogChangeOutbox> logger)
    : ICatalogChangeOutbox
{
    private const string UniqueViolation = "23505";

    /// <summary>How many times a batch is stored again after a concurrent request stored some of the same ids.</summary>
    private const int MaxAttempts = 3;

    private static readonly TimeSpan ReachableTimeout = TimeSpan.FromSeconds(2);

    public Task PrepareAsync(CancellationToken cancellationToken = default) => GuardAsync(async () =>
    {
        await db.Database.ExecuteSqlRawAsync(SchemaScript.Text.Value, cancellationToken);
        readiness.MarkPrepared();
        return true;
    }, requirePrepared: false);

    public Task<(int Stored, int Repeats)> AddNewAsync(
        IReadOnlyList<CatalogChange> changes, DateTimeOffset receivedAt, CancellationToken cancellationToken = default) =>
        GuardAsync(async () =>
        {
            for (var attempt = 1; ; attempt++)
            {
                try
                {
                    return await AddNewOnceAsync(changes, receivedAt, cancellationToken);
                }
                catch (DbUpdateException e) when (attempt < MaxAttempts && e.InnerException is PostgresException { SqlState: UniqueViolation })
                {
                    // A concurrent request stored some of these ids after this one looked: look again, they are repeats now.
                    db.ChangeTracker.Clear();
                }
            }
        });

    public Task<IReadOnlyList<PendingChange>> TakePendingAsync(int max, CancellationToken cancellationToken = default) =>
        GuardAsync<IReadOnlyList<PendingChange>>(async () =>
        {
            var rows = await db.OutboxEvents.AsNoTracking()
                .Where(e => e.PublishedAt == null)
                .OrderBy(e => e.Sequence)
                .Take(max)
                .ToListAsync(cancellationToken);
            return [.. rows.Select(row => new PendingChange(
                new CatalogChange(row.EventId, row.EntityType, row.EntityId, row.Change, row.OccurredAt), row.ReceivedAt, row.Sequence))];
        });

    public Task MarkPublishedAsync(IReadOnlyCollection<string> eventIds, DateTimeOffset publishedAt, CancellationToken cancellationToken = default) =>
        GuardAsync(async () =>
        {
            List<string> ids = [.. eventIds];
            DateTimeOffset? at = publishedAt;
            await db.OutboxEvents.Where(e => ids.Contains(e.EventId))
                .ExecuteUpdateAsync(setters => setters.SetProperty(e => e.PublishedAt, e => at), cancellationToken);
            return true;
        });

    public Task<int> PurgePublishedBeforeAsync(DateTimeOffset cutoff, CancellationToken cancellationToken = default) =>
        GuardAsync(() => db.OutboxEvents
            .Where(e => e.PublishedAt != null && e.PublishedAt < cutoff)
            .ExecuteDeleteAsync(cancellationToken));

    // Usable means prepared too: until then the store refuses changes, so it is reported unavailable.
    public async Task<bool> IsReachableAsync(CancellationToken cancellationToken = default)
    {
        if (!readiness.IsPrepared)
        {
            return false;
        }

        using var limit = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        limit.CancelAfter(ReachableTimeout);
        try
        {
            return await db.Database.CanConnectAsync(limit.Token);
        }
        catch (Exception e) when (!cancellationToken.IsCancellationRequested && IsStoreFailure(e))
        {
            return false;
        }
    }

    // One transaction: look up which ids exist, insert the rest (research R5).
    private async Task<(int Stored, int Repeats)> AddNewOnceAsync(
        IReadOnlyList<CatalogChange> changes, DateTimeOffset receivedAt, CancellationToken cancellationToken)
    {
        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        List<string> ids = [.. changes.Select(change => change.EventId)];
        var existing = (await db.OutboxEvents.Where(e => ids.Contains(e.EventId)).Select(e => e.EventId).ToListAsync(cancellationToken))
            .ToHashSet(StringComparer.Ordinal);

        var rows = changes.Where(change => !existing.Contains(change.EventId)).Select(change => new OutboxEvent
        {
            EventId = change.EventId,
            EntityType = change.EntityType,
            EntityId = change.EntityId,
            Change = change.Change,
            OccurredAt = change.OccurredAt,
            ReceivedAt = receivedAt.ToUniversalTime(),
        }).ToList();
        // One row at a time: EF orders the rows of one SaveChanges by key, and the sequence must follow the batch's order.
        foreach (var row in rows)
        {
            db.OutboxEvents.Add(row);
            await db.SaveChangesAsync(cancellationToken);
        }
        await transaction.CommitAsync(cancellationToken);
        db.ChangeTracker.Clear();
        return (rows.Count, changes.Count - rows.Count);
    }

    private async Task<T> GuardAsync<T>(Func<Task<T>> action, bool requirePrepared = true)
    {
        if (requirePrepared && !readiness.IsPrepared)
        {
            throw new EventStoreUnavailableException("The event store is not prepared yet.");
        }
        try
        {
            return await action();
        }
        catch (Exception e) when (IsStoreFailure(e))
        {
            db.ChangeTracker.Clear();
            logger.LogWarning("The event store failed: {Reason}", e.GetBaseException().Message);
            throw new EventStoreUnavailableException("The event store cannot be used now.", e);
        }
    }

    // Unreachable, timed out, broken connection, or a failed statement: a store failure, never a bug to report as 500.
    private static bool IsStoreFailure(Exception e) =>
        e is NpgsqlException or TimeoutException or DbUpdateException
        || (e is InvalidOperationException && e.InnerException is NpgsqlException or TimeoutException)
        || (e is OperationCanceledException && e.InnerException is TimeoutException);

    private static class SchemaScript
    {
        private const string ResourceName = "ShopConnector.Persistence.Schema.schema.sql";

        public static readonly Lazy<string> Text = new(() =>
        {
            using var stream = typeof(EfCatalogChangeOutbox).Assembly.GetManifestResourceStream(ResourceName)
                ?? throw new InvalidOperationException($"The embedded resource {ResourceName} is missing.");
            using var reader = new StreamReader(stream);
            return reader.ReadToEnd();
        });
    }
}
