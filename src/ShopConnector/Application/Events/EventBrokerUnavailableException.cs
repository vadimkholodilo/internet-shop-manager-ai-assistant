namespace ShopConnector.Application.Events;

/// <summary>The broker cannot take an event now: unreachable, refused it, or did not confirm it in time.</summary>
internal sealed class EventBrokerUnavailableException(string message, Exception? innerException = null)
    : Exception(message, innerException);
