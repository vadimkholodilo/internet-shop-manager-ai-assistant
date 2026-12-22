namespace ShopConnector.Application.Events;

/// <summary>
/// The broker is reachable but refused this one event (a negative confirm), for example because a consumer's queue is
/// full and set to refuse new messages. Unlike an outage, it may never succeed, so it must not hold up later events.
/// </summary>
internal sealed class EventRejectedException(string message, Exception? innerException = null)
    : Exception(message, innerException);
