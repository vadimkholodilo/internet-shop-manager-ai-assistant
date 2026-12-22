namespace ShopConnector.Persistence;

/// <summary>
/// Whether the schema is applied in the connector's database, as far as this process knows; the outbox refuses to work
/// before that (research R4). The schema can be lost while the connector runs (the database is recreated): the outbox
/// then marks it lost, which wakes whoever waits in <see cref="WhenLostAsync"/> to prepare it again (FR-013).
/// </summary>
internal sealed class EventStoreReadiness
{
    private readonly Lock sync = new();
    private bool prepared;
    private TaskCompletionSource lost = new(TaskCreationOptions.RunContinuationsAsynchronously);

    public bool IsPrepared
    {
        get
        {
            lock (sync)
            {
                return prepared;
            }
        }
    }

    public void MarkPrepared()
    {
        lock (sync)
        {
            prepared = true;
        }
    }

    /// <returns>Whether it was prepared until now (false: already marked lost, or never prepared).</returns>
    public bool MarkLost()
    {
        lock (sync)
        {
            if (!prepared)
            {
                return false;
            }
            prepared = false;
            lost.TrySetResult();
            lost = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            return true;
        }
    }

    /// <summary>Completes once the schema is not (or no longer) prepared; at once if it is not prepared now.</summary>
    public Task WhenLostAsync(CancellationToken cancellationToken = default)
    {
        lock (sync)
        {
            return prepared ? lost.Task.WaitAsync(cancellationToken) : Task.CompletedTask;
        }
    }
}
