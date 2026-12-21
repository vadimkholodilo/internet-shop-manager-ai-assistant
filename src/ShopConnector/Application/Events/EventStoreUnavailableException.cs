namespace ShopConnector.Application.Events;

/// <summary>The store of changes cannot be used now: unreachable, slower than its limits, or not prepared yet.</summary>
internal sealed class EventStoreUnavailableException(string message, Exception? innerException = null)
    : Exception(message, innerException);
