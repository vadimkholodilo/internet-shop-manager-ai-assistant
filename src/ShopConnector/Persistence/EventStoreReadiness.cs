namespace ShopConnector.Persistence;

/// <summary>Whether the schema has been applied in this process; the outbox refuses to work before that (research R4).</summary>
internal sealed class EventStoreReadiness
{
    private volatile bool prepared;

    public bool IsPrepared => prepared;

    public void MarkPrepared() => prepared = true;
}
