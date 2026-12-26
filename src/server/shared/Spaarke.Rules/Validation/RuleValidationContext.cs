using Spaarke.Rules.Calendars;
using Spaarke.Rules.Model;

namespace Spaarke.Rules.Validation;

/// <summary>When the validator runs, and so how strict it is about missing reference data and missing citations.</summary>
public enum RuleValidationStage
{
    /// <summary>
    /// Loading a rule for authoring, review or a CI run. A reference whose reference data was not supplied is not checked, and a
    /// migrated or Helios draft without citations is a warning.
    /// </summary>
    Load = 0,

    /// <summary>
    /// Publishing a release. Every reference must be checkable: a reference whose reference data was not supplied is an error
    /// (<see cref="DiagnosticCodes.ReferenceDataMissing"/>), so a pipeline cannot publish by forgetting to pass the catalog. A rule
    /// without citations is an error.
    /// </summary>
    Publish = 1,
}

/// <summary>
/// The reference data a rule is validated against, as the caller loaded it. The core reads no file (NFR-01): the caller loads the
/// catalogs and parameter sets (<see cref="CatalogSet.Load"/>, <see cref="ParametersLoader"/>) and passes them in. Each part is
/// optional; a part that is null is not checked at <see cref="RuleValidationStage.Load"/> and is an error to leave out at
/// <see cref="RuleValidationStage.Publish"/> when the rule needs it.
/// </summary>
public sealed class RuleValidationContext
{
    private readonly IReadOnlyCollection<string>? _calendarIds;
    private string _source = string.Empty;

    /// <summary>A context with no reference data, at the load stage: shape, reserved names, parts and formulas only.</summary>
    public static RuleValidationContext Empty { get; } = new();

    /// <summary>Load or publish. Default <see cref="RuleValidationStage.Load"/>.</summary>
    public RuleValidationStage Stage { get; init; } = RuleValidationStage.Load;

    /// <summary>The release's catalogs: Action types (triggers, activations, closing Actions) and Task types.</summary>
    public CatalogSet? Catalog { get; init; }

    /// <summary>The release's parameter sets: period parameters and reminder sets.</summary>
    public IReadOnlyList<ParametersDocument>? Parameters { get; init; }

    /// <summary>
    /// The release's calendars as the caller loaded them (<see cref="CalendarSet.Load"/>, task 104). When supplied, they give
    /// <see cref="CalendarIds"/>, and each <c>notificationFiction</c> step is checked against the fictions its calendar defines
    /// (<see cref="DiagnosticCodes.UnknownNotificationFiction"/>).
    /// </summary>
    public CalendarSet? Calendars { get; init; }

    /// <summary>
    /// The ids of the release's calendars, for the <c>calendar</c> of a roll or notificationFiction step: the ids of
    /// <see cref="Calendars"/> when it is supplied, else the ids set here. Ids alone cannot check a fiction.
    /// </summary>
    public IReadOnlyCollection<string>? CalendarIds
    {
        get => Calendars?.CalendarIds ?? _calendarIds;
        init => _calendarIds = value;
    }

    /// <summary>The allow-list of fields an UpdateField outcome may write (design 8.2; the list itself is open item U-05).</summary>
    public IReadOnlyCollection<string>? UpdatableFields { get; init; }

    /// <summary>Names the file in diagnostics (may be empty).</summary>
    public string Source
    {
        get => _source;
        init => _source = value;
    }

    /// <summary>This context for another file: every other part is the same.</summary>
    internal RuleValidationContext For(string source)
    {
        var copy = (RuleValidationContext)MemberwiseClone();
        copy._source = source;
        return copy;
    }
}
