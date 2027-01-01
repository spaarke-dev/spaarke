using Microsoft.Xrm.Sdk;
using Spaarke.Dataverse;
using Spaarke.Dataverse.Invariants;
using Spaarke.Dataverse.Ip.Reading;

namespace Spaarke.Rules.Data;

/// <summary>The columns of <c>sprk_event</c> and of its type that a reader of Actions and Tasks asks for (task 414c). The BFF's own names for them refer to these.</summary>
/// <remarks>
/// <para><b>Two lists.</b> <see cref="RestrictionColumns"/> say whether a row may be read at all; <see cref="FactColumns"/> are asked for afterwards, of rows that may. Neither asks for
/// what only the BFF reads of an engine row (its seal, its run, its confirmation and what else is field-secured for it): <c>RulesEventColumnGuardTests</c>.</para>
/// <para><b>Component justification (CLAUDE.md section 11).</b> Existing: <c>EngineEventColumns</c> of the BFF. Extension: it stays the BFF's list, with the columns only the BFF may
/// name; this library may not reference it. Cost of doing nothing: the names would be written down twice.</para>
/// </remarks>
internal static class RulesEventColumns
{
    internal const string Table = "sprk_event";
    internal const string IdColumn = "sprk_eventid";

    internal const string RegardingRight = "sprk_regardingipright";
    internal const string TypeCode = "sprk_eventtypecode";
    internal const string TypeLookup = "sprk_eventtype_ref";

    internal const string FinalDueDate = "sprk_finalduedate";
    internal const string BaseDate = "sprk_basedate";
    internal const string RuleKey = "sprk_rulekey";
    internal const string RuleVersion = "sprk_ruleversion";
    internal const string ReleaseId = "sprk_releaseid";
    internal const string ContentHash = "sprk_contenthash";
    internal const string EngineVersion = "sprk_engineversion";
    internal const string CalendarVersion = "sprk_calendarversion";
    internal const string SourceAction = "sprk_sourceaction";
    internal const string EngineRight = "sprk_engineright";
    internal const string BlockId = "sprk_blockid";
    internal const string MemberKey = "sprk_memberkey";
    internal const string ClosureGroup = "sprk_closuregroup";
    internal const string IntentKey = "sprk_intentkey";

    /// <summary><c>sprk_source</c> Engine.</summary>
    internal const int EngineSourceValue = 5;

    /// <summary>The table of the event types, and what its rows are asked for.</summary>
    internal const string TypeTable = "sprk_eventtype_ref";
    internal const string TypeIdColumn = "sprk_eventtype_refid";
    internal const string TypeKind = "sprk_catalogkind";

    /// <summary><c>sprk_catalogkind</c> of an Action type, and of a Task type.</summary>
    internal const int ActionKind = 100000000;
    internal const int TaskKind = 100000001;

    /// <summary>The type code of a docket candidate, which is neither an Action nor a Task.</summary>
    internal const string CandidateTypeCode = "SYS.DOCKET_CANDIDATE";

    /// <summary>What the intent key of a docket candidate starts with, and that of an Action recorded from one.</summary>
    internal const string CandidateKeyPrefix = "cand:";
    internal const string CandidateActionKeyPrefix = "cand-action:";

    private const string CreatedOn = "createdon";
    private const string Version = "versionnumber";

    /// <summary>The stamps every engine row carries.</summary>
    internal static IReadOnlyList<string> RequiredStamps => [RuleKey, RuleVersion, ReleaseId, ContentHash];

    /// <summary>The columns <see cref="IsAppCreated"/> reads; every read it is asked of selects all of them.</summary>
    internal static IReadOnlyList<string> CreatorColumns =>
        [IpRenewalRowColumns.CreatedByColumn, IpRenewalRowColumns.CreatedOnBehalfByColumn, RecordCreatorPersonColumn.LogicalName];

    /// <summary>Every lookup that files an event under another record, with the table it names: the shared filing list, and the core records the shared taxonomy adds to it.</summary>
    internal static IReadOnlyList<(string Column, string Target)> Filings =>
        [.. RecordFilingLookups.ByTable[Table].Union(CoreAncestorTaxonomy.CoreAncestorLookups.Select(l => (Column: l.LookupAttribute, Target: l.EntityType)))];

    /// <summary>What is asked of an event type: its code has the same column name as the event's.</summary>
    internal static IReadOnlyList<string> TypeColumns => [TypeCode, TypeKind];

    /// <summary>What is asked first: who owns the row, its Access Permission, and everything it is filed under or about.</summary>
    internal static IReadOnlyList<string> RestrictionColumns =>
    [
        RecordColumnSets.AccessPermissionColumn, IpRightParents.OwningTeamColumn, IpRightParents.OwningUserColumn,
        .. Filings.Select(f => f.Column), EngineRight, SourceAction, Version,
    ];

    /// <summary>What is asked of a row that may be read.</summary>
    internal static IReadOnlyList<string> FactColumns =>
    [
        TypeCode, TypeLookup, BaseDate, RegardingRight, EngineRight, RecordColumnSets.EventSourceColumn,
        .. RequiredStamps, EngineVersion, CalendarVersion, SourceAction, MemberKey, BlockId, ClosureGroup, IntentKey,
        EventStateColumns.DueDate, FinalDueDate, EventStateColumns.CompletedDate, EventStateColumns.StateCode, EventStateColumns.StatusCode,
        CreatedOn, .. CreatorColumns, Version,
    ];

    /// <summary>Whether a row's origin is the engine and every required stamp is there. A shape only: it does not say that the row can be trusted, because
    /// its seal is not asked about here, and this library cannot check it.</summary>
    internal static bool IsEngineStamped(Entity row)
    {
        ArgumentNullException.ThrowIfNull(row);
        return row.GetAttributeValue<OptionSetValue>(RecordColumnSets.EventSourceColumn)?.Value == EngineSourceValue
               && RequiredStamps.All(column => !string.IsNullOrWhiteSpace(row.GetAttributeValue<string>(column)));
    }

    /// <summary>Whether the application user <paramref name="app"/> created the row, on nobody's behalf and for no person. The row was read with <see cref="CreatorColumns"/>, by
    /// somebody who may read all of them: a person who cannot be seen looks like nobody. A run proves that before it starts (<see cref="IpFactReadProof"/>).</summary>
    internal static bool IsAppCreated(Entity row, Guid app)
    {
        ArgumentNullException.ThrowIfNull(row);
        return app != Guid.Empty
               && row.GetAttributeValue<EntityReference>(IpRenewalRowColumns.CreatedByColumn)?.Id == app
               && row.GetAttributeValue<EntityReference>(IpRenewalRowColumns.CreatedOnBehalfByColumn) is null
               && row.GetAttributeValue<EntityReference>(RecordCreatorPersonColumn.LogicalName) is null;
    }

    /// <summary>The row's version; null when it was not given.</summary>
    internal static long? VersionOf(Entity row)
    {
        ArgumentNullException.ThrowIfNull(row);
        return row.Attributes.TryGetValue(Version, out var version) && version is long number ? number : null;
    }

    /// <summary>When the row was created.</summary>
    internal static DateTime? CreatedOnOf(Entity row)
    {
        ArgumentNullException.ThrowIfNull(row);
        return row.GetAttributeValue<DateTime?>(CreatedOn);
    }

    /// <summary>The column <see cref="VersionOf"/> reads, to find a row by.</summary>
    internal static string VersionColumn => Version;
}
