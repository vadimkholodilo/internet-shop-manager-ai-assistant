using Microsoft.Extensions.Logging.Abstractions;
using ShopConnector.Application.Events;

namespace ShopConnector.UnitTests;

/// <summary>
/// Publishing (research R6): an outage stops the run and keeps the order; an event the broker refuses while it is
/// reachable is retried like an outage, but after <see cref="PublishPendingChanges.MaxRejections"/> refusals in a row it
/// is skipped, so it does not hold up later events. The real broker's refusal is in the integration tests.
/// </summary>
public sealed class PublishingTests
{
    private readonly FakeOutbox outbox = new();
    private readonly FakePublisher publisher = new();
    private readonly EventRejections rejections = new();

    [Fact]
    public async Task AnEventRefusedFewerTimesThanTheLimitStopsTheRunAndIsPublishedLater()
    {
        outbox.Add("a", "b", "c");
        publisher.Refuse("b", times: PublishPendingChanges.MaxRejections - 1);

        for (var run = 1; run < PublishPendingChanges.MaxRejections; run++)
        {
            await Assert.ThrowsAsync<EventRejectedException>(() => NewRun().HandleAsync());
        }
        Assert.Equal(2, await NewRun().HandleAsync());

        Assert.Equal(["a", "b", "c"], publisher.Published);
        Assert.Empty(outbox.Pending);
    }

    [Fact]
    public async Task AnEventRefusedAsOftenAsTheLimitIsSkippedAndLaterEventsArePublished()
    {
        outbox.Add("a", "b", "c");
        publisher.Refuse("b", times: int.MaxValue);

        for (var run = 1; run < PublishPendingChanges.MaxRejections; run++)
        {
            await Assert.ThrowsAsync<EventRejectedException>(() => NewRun().HandleAsync());
        }
        Assert.Equal(2, await NewRun().HandleAsync());

        Assert.Equal(["a", "c"], publisher.Published);
        Assert.Empty(outbox.Pending);
    }

    [Fact]
    public async Task AnOutageStopsTheRunAndDoesNotCountAsARefusal()
    {
        outbox.Add("a", "b");
        publisher.FailAll = true;

        for (var run = 0; run < PublishPendingChanges.MaxRejections * 2; run++)
        {
            await Assert.ThrowsAsync<EventBrokerUnavailableException>(() => NewRun().HandleAsync());
        }
        publisher.FailAll = false;

        Assert.Equal(2, await NewRun().HandleAsync());
        Assert.Equal(["a", "b"], publisher.Published);
    }

    private PublishPendingChanges NewRun() =>
        new(outbox, publisher, rejections, TimeProvider.System, NullLogger<PublishPendingChanges>.Instance);

    private sealed class FakeOutbox : ICatalogChangeOutbox
    {
        private readonly List<PendingChange> pending = [];

        public IEnumerable<string> Pending => pending.Select(p => p.Change.EventId);

        public void Add(params string[] eventIds)
        {
            foreach (var id in eventIds)
            {
                pending.Add(new PendingChange(
                    new CatalogChange(id, CatalogEntityType.Product, "SKU-" + id, CatalogChangeKind.Changed, DateTimeOffset.UnixEpoch),
                    DateTimeOffset.UnixEpoch, pending.Count + 1));
            }
        }

        public Task<IReadOnlyList<PendingChange>> TakePendingAsync(int max, CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyList<PendingChange>>([.. pending.Take(max)]);

        public Task MarkPublishedAsync(IReadOnlyCollection<string> eventIds, DateTimeOffset publishedAt, CancellationToken cancellationToken = default)
        {
            pending.RemoveAll(p => eventIds.Contains(p.Change.EventId));
            return Task.CompletedTask;
        }

        public Task PrepareAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;

        public Task WaitUntilUnpreparedAsync(CancellationToken cancellationToken = default) => Task.Delay(Timeout.Infinite, cancellationToken);

        public Task<(int Stored, int Repeats)> AddNewAsync(IReadOnlyList<CatalogChange> changes, DateTimeOffset receivedAt, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();

        public Task<int> PurgePublishedBeforeAsync(DateTimeOffset cutoff, CancellationToken cancellationToken = default) => Task.FromResult(0);

        public Task<bool> IsReachableAsync(CancellationToken cancellationToken = default) => Task.FromResult(true);
    }

    private sealed class FakePublisher : ICatalogEventPublisher
    {
        private readonly Dictionary<string, int> refusalsLeft = [];

        public List<string> Published { get; } = [];

        public bool FailAll { get; set; }

        public void Refuse(string eventId, int times) => refusalsLeft[eventId] = times;

        public Task PublishAsync(PendingChange change, CancellationToken cancellationToken = default)
        {
            var id = change.Change.EventId;
            if (FailAll)
            {
                throw new EventBrokerUnavailableException("down");
            }
            if (refusalsLeft.GetValueOrDefault(id) > 0)
            {
                refusalsLeft[id]--;
                throw new EventRejectedException("refused");
            }
            Published.Add(id);
            return Task.CompletedTask;
        }

        public Task<bool> IsReachableAsync(CancellationToken cancellationToken = default) => Task.FromResult(!FailAll);
    }
}
