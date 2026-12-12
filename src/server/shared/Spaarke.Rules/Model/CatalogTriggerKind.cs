namespace Spaarke.Rules.Model;

/// <summary>
/// What starts a rule: an open set, so a later kind is additive (task 008 hand-off, notes/todo-rules-fit.md TF-3).
/// Today the only implemented kind is <see cref="ActionTypeCode"/> (the rule's <c>match.trigger</c> names an Action type from
/// the catalog). A scheduled sweep and a platform event are reserved names: they are recognised so a diagnostic can say
/// "not yet" instead of "unknown", and no loader accepts them.
/// </summary>
/// <remarks>
/// This is the shared seam with task 101: the rule model's <c>match.trigger</c> can use this type instead of a hard-coded enum.
/// It is a value, not an enum, so a new kind is a new constant here and nothing else changes.
/// </remarks>
/// <param name="Name">The kind's spelling.</param>
public readonly record struct CatalogTriggerKind(string Name)
{
    /// <summary>The trigger is an Action type code from the catalog. The only kind in R1.</summary>
    public static readonly CatalogTriggerKind ActionTypeCode = new("actionTypeCode");

    /// <summary>Reserved: a scheduled sweep with a cadence (TF-3). Not accepted in R1.</summary>
    public static readonly CatalogTriggerKind Schedule = new("schedule");

    /// <summary>Reserved: a named platform event (TF-3). Not accepted in R1.</summary>
    public static readonly CatalogTriggerKind RecordEvent = new("recordEvent");

    /// <summary>The kinds the engine implements today.</summary>
    public static IReadOnlyList<CatalogTriggerKind> Known { get; } = [ActionTypeCode];

    /// <summary>The kinds named for a later version.</summary>
    public static IReadOnlyList<CatalogTriggerKind> Reserved { get; } = [Schedule, RecordEvent];

    /// <summary>True for a kind the engine implements.</summary>
    public bool IsKnown => Known.Contains(this);

    /// <summary>Parses an implemented kind (ordinal, case-sensitive). Returns false for a reserved or unknown name.</summary>
    public static bool TryParse(string? name, out CatalogTriggerKind kind)
    {
        foreach (var candidate in Known)
        {
            if (string.Equals(candidate.Name, name, StringComparison.Ordinal))
            {
                kind = candidate;
                return true;
            }
        }

        kind = default;
        return false;
    }

    /// <summary>The finding for <paramref name="name"/>: reserved (<c>TRIGGER-KIND-RESERVED</c>) or unknown (<c>TRIGGER-KIND-UNKNOWN</c>). Null when it is implemented.</summary>
    public static ContentDiagnostic? Diagnose(string? name, string source, string pointer)
    {
        if (TryParse(name, out _))
        {
            return null;
        }

        foreach (var reserved in Reserved)
        {
            if (string.Equals(reserved.Name, name, StringComparison.Ordinal))
            {
                return new ContentDiagnostic(
                    ContentSeverity.Error, "TRIGGER-KIND-RESERVED", "trigger kind '" + name + "' is reserved for a later version and is not accepted yet", source, pointer);
            }
        }

        return new ContentDiagnostic(
            ContentSeverity.Error, "TRIGGER-KIND-UNKNOWN", "'" + name + "' is not a trigger kind (known: " + string.Join(", ", Known.Select(k => k.Name)) + ")", source, pointer);
    }
}
