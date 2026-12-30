using Sprk.Onboarding.Job.Registry;

namespace Sprk.Onboarding.Job.Mapping;

/// <summary>
/// How one customer's data from one source system becomes Spaarke rows (spec FR-06, design §6.1): the YAML definition as
/// <see cref="MappingDefinitionLoader"/> read and checked it. A definition with an error does not load, so every name in here is one the
/// loader found: a table with a descriptor, a column it holds, a registered function with arguments it accepts.
/// </summary>
/// <remarks>It holds customer values (source users, code values): it goes to staging, never into a log (ADR-015, NFR-07).</remarks>
public sealed record MappingDefinition
{
    /// <summary>The definition's name, for people.</summary>
    public required string Name { get; init; }

    /// <summary>What the definition is for, or null.</summary>
    public string? Description { get; init; }

    /// <summary>Where the rows come from.</summary>
    public required MappingSource Source { get; init; }

    /// <summary>What becomes rows of which table, by <see cref="MappingEntity.Order"/>, then by name. The order of the file has no meaning.</summary>
    public required IReadOnlyList<MappingEntity> Entities { get; init; }

    /// <summary>How children find their parents, by entity and lookup name.</summary>
    public IReadOnlyList<MappingRelationship> Relationships { get; init; } = [];

    /// <summary>The code lists by name (applied by task 033).</summary>
    public IReadOnlyDictionary<string, CodeList> CodeLists { get; init; } = new Dictionary<string, CodeList>();

    /// <summary>The source's users (applied by task 035), or null when the definition maps none.</summary>
    public UsersMap? Users { get; init; }

    /// <summary>The quality rules by entity name (applied by task 034).</summary>
    public IReadOnlyDictionary<string, EntityQuality> QualityRules { get; init; } = new Dictionary<string, EntityQuality>();

    /// <summary>What becomes of the environment's automations while the batch is loaded.</summary>
    public AutomationDispositions Automations { get; init; } = AutomationDispositions.None;
}

/// <summary>What a definition says of the automations that a load would start.</summary>
/// <param name="SuppressesCloudFlows">Whether the load starts no cloud flow; it holds for all of them together.</param>
/// <param name="Items">The plug-in steps, classic workflows, business rules and process flows by id.</param>
public sealed record AutomationDispositions(bool SuppressesCloudFlows, IReadOnlyDictionary<Guid, AutomationDisposition> Items)
{
    public static readonly AutomationDispositions None = new(false, new Dictionary<Guid, AutomationDisposition>());
}

/// <summary>What a definition says of one automation. It runs during the load in either case.</summary>
/// <param name="Fingerprint">The item it speaks of, as the validation report named it. A changed item has no disposition.</param>
/// <param name="IsDeferred">Whether something is done after the load on its account; otherwise it is harmless.</param>
/// <param name="Reason">Why.</param>
/// <param name="Later">What is done later, when <paramref name="IsDeferred"/>.</param>
/// <param name="Step">The step that does it, when <paramref name="IsDeferred"/>.</param>
public sealed record AutomationDisposition(string Fingerprint, bool IsDeferred, string Reason, string? Later, string? Step);

/// <summary>The source of a definition.</summary>
/// <param name="System">The registered code of the source system, the <c>sprk_sourcesystem</c> of every row.</param>
/// <param name="Format">The name of the source adapter that reads it.</param>
/// <param name="Options">The adapter's settings by name, as text.</param>
public sealed record MappingSource(string System, string Format, IReadOnlyDictionary<string, string> Options);

/// <summary>One set of source rows that becomes rows of one table. Two entities may fill the same table.</summary>
public sealed record MappingEntity
{
    /// <summary>The entity's name in the definition.</summary>
    public required string Name { get; init; }

    /// <summary>The target table's logical name.</summary>
    public required string Table { get; init; }

    /// <summary>The source set the rows come from.</summary>
    public required string Source { get; init; }

    /// <summary>The entity's place among the entities of the same table, lowest first. Two of one table never share it.</summary>
    public long Order { get; init; }

    /// <summary>The conditions a source row meets to be taken; all of them. None: every row.</summary>
    public IReadOnlyList<SourceFilter> Filters { get; init; } = [];

    /// <summary>The rules by target column, in column order. The rule for the source id is one of them.</summary>
    public required IReadOnlyList<FieldRule> Fields { get; init; }
}

/// <summary>
/// One condition on a source column. The row's value is compared as text, exactly, after trimming; a missing value is the empty text.
/// </summary>
/// <param name="Column">The source column.</param>
/// <param name="In">The value is one of these. Null: not asked.</param>
/// <param name="NotIn">The value is none of these. Null: not asked.</param>
public sealed record SourceFilter(string Column, IReadOnlyList<string>? In, IReadOnlyList<string>? NotIn);

/// <summary>How one target column gets its value.</summary>
public sealed record FieldRule(string Column, TransformRule Rule);

/// <summary>A named function and its arguments, in the function's order.</summary>
public sealed record TransformRule(string Function, IReadOnlyList<TransformArgument> Arguments);

/// <summary>How the rows of an entity find their parent.</summary>
/// <param name="Entity">The child entity's name.</param>
/// <param name="Lookup">The child's lookup column.</param>
/// <param name="Parent">The parent entity's name; its table is the one the lookup points at.</param>
/// <param name="MatchOn">The parent's column the rule's value is compared with (a natural key), or null: the parent's source id.</param>
/// <param name="Rule">Gives the value that names the parent; an empty value means the row has no parent.</param>
public sealed record MappingRelationship(string Entity, string Lookup, string Parent, string? MatchOn, TransformRule Rule);

/// <summary>What a code list translates to.</summary>
public enum CodeListKind
{
    /// <summary>A value of a choice column.</summary>
    Choice,

    /// <summary>A row of a reference table, found by its match column.</summary>
    Reference,
}

/// <summary>The target of a code list.</summary>
/// <param name="Kind">What the values are.</param>
/// <param name="Table">The table of the choice column, or the reference table.</param>
/// <param name="Column">The choice column, or the reference table's match column.</param>
public sealed record CodeListTarget(CodeListKind Kind, string Table, string Column);

/// <summary>One code list: source value to target value.</summary>
public sealed record CodeList
{
    /// <summary>The list's name, which a rule states.</summary>
    public required string Name { get; init; }

    /// <summary>What the values translate to.</summary>
    public required CodeListTarget Target { get; init; }

    /// <summary>
    /// The target value (a text, a <see cref="long"/>, a <see cref="decimal"/> or a <see cref="bool"/>) by source value. The dictionary
    /// compares with <see cref="KeyComparer"/>. No key has white space around it: a row's value is trimmed, then looked up.
    /// </summary>
    public required IReadOnlyDictionary<string, object> Values { get; init; }

    /// <summary>The target of a source value the list lacks. Null: such a value is unmapped, and the row keeps no value.</summary>
    public object? Default { get; init; }

    /// <summary>Whether source values are compared without regard to case.</summary>
    public bool IgnoreCase { get; init; }

    /// <summary>How two source values are the same: exactly, or without regard to case. The one comparison for the keys and the rows.</summary>
    public static StringComparer KeyComparer(bool ignoreCase) => ignoreCase ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;
}

/// <summary>The source's users and what becomes of those who left.</summary>
/// <param name="Map">What each source user is in Spaarke. A user name is compared without regard to case.</param>
/// <param name="Departed">What a user who left becomes.</param>
/// <param name="Creators">The source column that holds a record's creator, by entity; only the owner question uses it.</param>
public sealed record UsersMap(
    IReadOnlyDictionary<string, MappedUser> Map, DepartedPolicy Departed, IReadOnlyDictionary<string, string> Creators);

/// <summary>What a source user is in Spaarke.</summary>
public enum MappedUserKind
{
    /// <summary>A user of the environment, by user principal name.</summary>
    SystemUser,

    /// <summary>A contact, by its source id.</summary>
    Contact,

    /// <summary>A user who left, as the author states it; the job never infers it.</summary>
    Departed,
}

/// <summary>One mapped user.</summary>
/// <param name="Kind">User, contact or departed.</param>
/// <param name="Key">The user principal name, or the contact's source id as <c>source_key</c> gives it. Null: a departed user whose
/// entry names no contact.</param>
public sealed record MappedUser(MappedUserKind Kind, string? Key);

/// <summary>What a user who left becomes: a contact, or the placeholder user.</summary>
/// <param name="PlaceholderUpn">The placeholder's user principal name, or null: a contact.</param>
public sealed record DepartedPolicy(string? PlaceholderUpn);

/// <summary>The quality rules of one entity.</summary>
/// <param name="AllOrNothing">Whether one rejected row keeps the whole batch from being validated.</param>
/// <param name="Checks">The rules that judge a mapped row, by name.</param>
/// <param name="Dedupe">The keys that find duplicates, by name.</param>
public sealed record EntityQuality(bool AllOrNothing, IReadOnlyList<QualityCheck> Checks, IReadOnlyList<DedupeKey> Dedupe);

/// <summary>One use of a quality rule.</summary>
/// <param name="Name">Its name in the definition, unique within the entity.</param>
/// <param name="Rule">The registered rule.</param>
/// <param name="Arguments">The rule's arguments, as text.</param>
public sealed record QualityCheck(string Name, string Rule, IReadOnlyList<string> Arguments);

/// <summary>What finds duplicates and what becomes of them.</summary>
/// <param name="Name">Its name in the definition, unique within the entity.</param>
/// <param name="Columns">The target columns that make the key.</param>
/// <param name="WithinSource">What becomes of rows of the source with the same key.</param>
/// <param name="AgainstDataverse">What becomes of a row whose key an existing record has that is not found by the row's source id.</param>
public sealed record DedupeKey(string Name, IReadOnlyList<string> Columns, SourceDuplicate WithinSource, ExistingDuplicate AgainstDataverse);

/// <summary>What becomes of rows of the source with the same key.</summary>
public enum SourceDuplicate
{
    /// <summary>A person decides.</summary>
    Flag,

    /// <summary>The first row in source order survives.</summary>
    KeepFirst,

    /// <summary>The last row in source order survives.</summary>
    KeepLast,
}

/// <summary>What becomes of a row that an existing record matches.</summary>
public enum ExistingDuplicate
{
    /// <summary>A person decides.</summary>
    Flag,

    /// <summary>The existing record is updated.</summary>
    Update,

    /// <summary>The row is not loaded.</summary>
    Skip,
}
