namespace ShopConnector.Application.Events;

/// <summary>
/// Accepts a batch of reported changes: checks the rules every adapter shares, then stores the new changes for
/// publishing and counts the repeats (research R1, R5). The whole batch is checked first and an invalid batch stores
/// nothing (FR-002, FR-003). Never calls the shop or the broker (FR-008), so neither being down affects senders.
/// </summary>
internal sealed class AcceptCatalogChanges(ICatalogChangeOutbox outbox, TimeProvider clock)
{
    public const int MaxChanges = 100;
    public const int MaxEventIdLength = 100;
    public const int MaxEntityIdLength = 255;

    /// <exception cref="EventStoreUnavailableException">The store cannot be used now; nothing was stored.</exception>
    public async Task<AcceptResult> HandleAsync(IReadOnlyList<CatalogChange> changes, CancellationToken cancellationToken = default)
    {
        var errors = Validate(changes);
        if (errors.Count > 0)
        {
            return AcceptResult.Invalid(errors);
        }

        var (stored, repeats) = await outbox.AddNewAsync(changes, clock.GetUtcNow(), cancellationToken);
        return AcceptResult.Accepted(stored, repeats);
    }

    /// <summary>
    /// Every problem with the batch by the shared rules: 1 to 100 changes, event ids of 1 to 100 characters and distinct
    /// (the later of two is named), entity ids of 1 to 255 characters, neither with control characters or unpaired
    /// surrogates. A null entry is a change the adapter could not read (it reports why); it still counts for the size and
    /// the positions.
    /// </summary>
    public static IReadOnlyList<ChangeError> Validate(IReadOnlyList<CatalogChange?> changes)
    {
        var errors = new List<ChangeError>();
        if (changes.Count is 0 or > MaxChanges)
        {
            errors.Add(new ChangeError(null, "events", $"Send 1 to {MaxChanges} notifications; got {changes.Count}."));
        }

        var seen = new HashSet<string>(StringComparer.Ordinal);
        for (var index = 0; index < changes.Count; index++)
        {
            if (changes[index] is not { } change)
            {
                continue;
            }

            if (change.EventId.Length is 0 or > MaxEventIdLength)
            {
                errors.Add(new ChangeError(index, "eventId", $"Must be 1 to {MaxEventIdLength} characters."));
            }
            else if (!IsStorableText(change.EventId))
            {
                errors.Add(new ChangeError(index, "eventId", ForbiddenCharacters));
            }
            else if (!seen.Add(change.EventId))
            {
                errors.Add(new ChangeError(index, "eventId", "Repeats an earlier event id of this batch."));
            }

            if (change.EntityId.Length is 0 or > MaxEntityIdLength)
            {
                errors.Add(new ChangeError(index, "entityId", $"Must be 1 to {MaxEntityIdLength} characters."));
            }
            else if (!IsStorableText(change.EntityId))
            {
                errors.Add(new ChangeError(index, "entityId", ForbiddenCharacters));
            }
        }
        return errors;
    }

    private const string ForbiddenCharacters = "Must not contain control characters or invalid Unicode.";

    // Ids are stored as text and logged: control characters (NUL above all, which PostgreSQL refuses) and unpaired
    // surrogates (not encodable as UTF-8) would fail on every retry, so they are refused here.
    private static bool IsStorableText(string text)
    {
        for (var i = 0; i < text.Length; i++)
        {
            var c = text[i];
            if (char.IsControl(c))
            {
                return false;
            }
            if (char.IsHighSurrogate(c) && i + 1 < text.Length && char.IsLowSurrogate(text[i + 1]))
            {
                i++;
            }
            else if (char.IsSurrogate(c))
            {
                return false;
            }
        }
        return true;
    }
}
