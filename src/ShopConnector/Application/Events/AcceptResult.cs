namespace ShopConnector.Application.Events;

/// <summary>
/// The outcome of accepting a batch: how many changes were stored and how many were repeats of stored ones, or the
/// problems that made the whole batch invalid (nothing stored then).
/// </summary>
internal sealed record AcceptResult
{
    private AcceptResult(int stored, int repeats, IReadOnlyList<ChangeError> errors)
    {
        Stored = stored;
        Repeats = repeats;
        Errors = errors;
    }

    public int Stored { get; }

    public int Repeats { get; }

    /// <summary>Empty when the batch was accepted.</summary>
    public IReadOnlyList<ChangeError> Errors { get; }

    public bool IsValid => Errors.Count == 0;

    public static AcceptResult Accepted(int stored, int repeats) => new(stored, repeats, []);

    public static AcceptResult Invalid(IReadOnlyList<ChangeError> errors) =>
        errors.Count > 0 ? new(0, 0, errors) : throw new ArgumentException("An invalid result needs at least one error.", nameof(errors));
}

/// <summary>One problem with a batch.</summary>
/// <param name="Index">The change's position in the batch, or null for a problem with the batch as a whole.</param>
/// <param name="Field">The field at fault, in the contract's naming (for example <c>eventId</c>), or null for the whole change or batch.</param>
internal sealed record ChangeError(int? Index, string? Field, string Message);
