namespace ShopConnector.Application.Events;

/// <summary>The broker cannot take events now: unreachable, or did not confirm an event in time.</summary>
internal sealed class EventBrokerUnavailableException(string message, Exception? innerException = null)
    : Exception(message, innerException);
