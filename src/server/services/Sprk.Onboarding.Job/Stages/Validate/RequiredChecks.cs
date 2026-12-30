namespace Sprk.Onboarding.Job.Stages.Validate;

/// <summary>
/// The sections a validation report needs, in the order they are made: a closed list. One that no registered check gives blocks the batch,
/// and so does a registered check the list does not name, so a check is never half added.
/// </summary>
/// <remarks>Component justification (CLAUDE.md section 11): Existing: <see cref="Registry.ValidationCheckRegistry"/>. Extension: it knows
/// what is registered, not what must be. Cost of doing nothing: a check that is missing reads like one that found nothing.</remarks>
internal static class RequiredChecks
{
    /// <summary>The section of <see cref="PolicyStep"/>; the stage gives it itself, so no check is registered under it.</summary>
    public const string TriggerPolicy = "triggerPolicy";

    /// <summary>The section of the values the code lists lacked. After a stop of the map at a code list the stage gives it itself.</summary>
    public const string UnmappedCodeValues = "unmappedCodeValues";

    /// <summary>The section of the source users that were not taken. After a stop of the map at an undecided user its check still runs.</summary>
    public const string UnresolvedUsers = "unresolvedUsers";

    /// <summary>The section of the parents that rows name. <see cref="ParentCascade"/> adds the children of rejected rows to it.</summary>
    public const string Referential = "referential";

    /// <summary>The section of the source ids and record numbers that rows share.</summary>
    public const string SourceKeys = "sourceKeys";

    /// <summary>The section that decides which rows take an existing record.</summary>
    public const string Dedupe = "dedupe";

    /// <summary>The section of the quality rules of the mapping, <c>required</c> apart, and of the rows that a later pass loads.</summary>
    public const string Plausibility = "plausibility";

    /// <summary>The section of the owners the loaded rows would have.</summary>
    public const string Owners = "owners";

    /// <summary>The section of the people that rows name in the columns that give somebody access.</summary>
    public const string People = "people";

    /// <summary>The section of the staged values that do not fit their columns. The record rules do not judge the rows it rejects.</summary>
    public const string Schema = "schema";

    /// <summary>The section of the record rules.</summary>
    public const string Invariants = "invariants";

    /// <summary>The section of the values that rows get from their filing parents. It stands after <see cref="Invariants"/>, which judges
    /// them.</summary>
    public const string FieldMapping = "fieldMapping";

    /// <summary>The section of the rights the job's own identity holds.</summary>
    public const string EnvironmentRole = "environment.role";

    /// <summary>The section of the automations that a load would start.</summary>
    public const string EnvironmentAutomations = "environment.automations";

    /// <summary>What the report says of a section of <see cref="NotBlocking"/> that no check gives.</summary>
    public const string NotChecked = "not checked: the load refuses until this is asked again";

    /// <summary>The sections, in the order of the design (<c>notes/034-validation-design.md</c> section 3.4).</summary>
    public static readonly IReadOnlyList<string> Names =
    [
        Schema,
        UnmappedCodeValues,
        UnresolvedUsers,
        "volume",
        TriggerPolicy,
        Referential,
        SourceKeys,
        Dedupe,
        Plausibility,
        Owners,
        People,
        Invariants,
        FieldMapping,
        EnvironmentRole,
        EnvironmentAutomations,
    ];

    /// <summary>The sections that hold no batch back: the load asks for them itself.</summary>
    public static readonly IReadOnlySet<string> NotBlocking = new HashSet<string>(StringComparer.Ordinal) { EnvironmentRole, EnvironmentAutomations };
}
