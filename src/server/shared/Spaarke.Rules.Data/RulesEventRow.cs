using Microsoft.Xrm.Sdk;
using NodaTime;
using Spaarke.Dataverse;

namespace Spaarke.Rules.Data;

/// <summary>What a run without the BFF's own columns can say about where a row comes from. It has no answer "valid": whoever needs that asks the BFF.</summary>
internal enum RulesRowStanding
{
    /// <summary>It cannot be told. Never counted as an ordinary row, as absent or as unchanged.</summary>
    NotChecked = 0,

    /// <summary>Nothing on the row comes from the engine.</summary>
    Person,

    /// <summary>An engine row by everything that can be read of it. Its seal and whether it waits for a person's confirmation are not checked.</summary>
    EngineSealAndHoldNotChecked,
}

/// <summary>An Action or a Task about one right of a page.</summary>
/// <param name="Version">The row version it was read at.</param>
/// <param name="RightId">The right it is about.</param>
/// <param name="IsActionKind">Whether its type is an Action's in the catalog; null when that cannot be told: no type, a type without a known kind, or one with another code than the row.</param>
/// <param name="RuleVersion">The stamped rule version, as it is stored.</param>
internal sealed record RulesEventRow(
    Guid Id,
    long Version,
    Guid RightId,
    RulesRowStanding Standing,
    string? TypeCode,
    bool? IsActionKind,
    LocalDate? BaseDate,
    string? RuleKey,
    string? RuleVersion,
    string? ReleaseId,
    string? ContentHash,
    string? EngineVersion,
    string? CalendarVersion,
    Guid? SourceActionId,
    string? MemberKey,
    string? BlockId,
    string? ClosureGroup,
    string? IntentKey,
    LocalDate? DueDate,
    LocalDate? FinalDueDate,
    LocalDate? CompletedDate,
    int? StateCode,
    int? StatusCode,
    Instant? CreatedOn)
{
    /// <summary>The row from what was read of it with <see cref="RulesEventColumns.FactColumns"/>.</summary>
    /// <param name="app">The BFF's application user, whose rows are the engine's.</param>
    internal static RulesEventRow Of(Entity row, long version, Guid rightId, bool? isActionKind, Guid app)
    {
        ArgumentNullException.ThrowIfNull(row);
        return new RulesEventRow(
            row.Id, version, rightId, StandingOf(row, isActionKind, app), Text(row, RulesEventColumns.TypeCode), isActionKind, Date(row, RulesEventColumns.BaseDate),
            Text(row, RulesEventColumns.RuleKey), Text(row, RulesEventColumns.RuleVersion), Text(row, RulesEventColumns.ReleaseId), Text(row, RulesEventColumns.ContentHash),
            Text(row, RulesEventColumns.EngineVersion), Text(row, RulesEventColumns.CalendarVersion), IdOf(row, RulesEventColumns.SourceAction),
            Text(row, RulesEventColumns.MemberKey), Text(row, RulesEventColumns.BlockId), Text(row, RulesEventColumns.ClosureGroup), Text(row, RulesEventColumns.IntentKey),
            Date(row, EventStateColumns.DueDate), Date(row, RulesEventColumns.FinalDueDate), Date(row, EventStateColumns.CompletedDate),
            row.GetAttributeValue<OptionSetValue>(EventStateColumns.StateCode)?.Value, row.GetAttributeValue<OptionSetValue>(EventStateColumns.StatusCode)?.Value,
            RulesEventColumns.CreatedOnOf(row) is { } created ? Instant.FromDateTimeUtc(DateTime.SpecifyKind(created, DateTimeKind.Utc)) : null);
    }

    /// <summary>
    /// Where the row comes from. One trace of the engine makes it more than a person's row, and it is the engine's only with everything an engine row has: origin and stamps, the
    /// BFF's application as its creator and no person behind it, its right, no other right beside it, a type code of a known kind, and an intent key that is no docket candidate's. A Task
    /// has a member key as well; an Action has none, and no block.
    /// </summary>
    /// <remarks>An Action recorded from a docket candidate is told by its intent key alone; it was confirmed by what this library may not read.</remarks>
    internal static RulesRowStanding StandingOf(Entity row, bool? isActionKind, Guid app)
    {
        ArgumentNullException.ThrowIfNull(row);
        var engineRight = row.GetAttributeValue<EntityReference>(RulesEventColumns.EngineRight);
        var source = row.GetAttributeValue<OptionSetValue>(Spaarke.Dataverse.Invariants.RecordColumnSets.EventSourceColumn)?.Value;
        if (source != RulesEventColumns.EngineSourceValue && engineRight is null && row.GetAttributeValue<EntityReference>(RulesEventColumns.SourceAction) is null
            && EngineTexts.All(column => Text(row, column) is null))
            return RulesRowStanding.Person;

        return RulesEventColumns.IsEngineStamped(row)
               && RulesEventColumns.IsAppCreated(row, app)
               && engineRight is { } right && right.Id != Guid.Empty
               && (row.GetAttributeValue<EntityReference>(RulesEventColumns.RegardingRight) is not { } filed || filed.Id == right.Id)
               && Text(row, RulesEventColumns.TypeCode) is not null
               && isActionKind switch
               {
                   true => Text(row, RulesEventColumns.MemberKey) is null && Text(row, RulesEventColumns.BlockId) is null,
                   false => Text(row, RulesEventColumns.MemberKey) is not null,
                   null => false,
               }
               && Text(row, RulesEventColumns.IntentKey) is { } key
               && !key.StartsWith(RulesEventColumns.CandidateActionKeyPrefix, StringComparison.OrdinalIgnoreCase)
               && !key.StartsWith(RulesEventColumns.CandidateKeyPrefix, StringComparison.OrdinalIgnoreCase)
            ? RulesRowStanding.EngineSealAndHoldNotChecked
            : RulesRowStanding.NotChecked;
    }

    /// <summary>The texts only the engine writes.</summary>
    private static IReadOnlyList<string> EngineTexts =>
    [
        .. RulesEventColumns.RequiredStamps, RulesEventColumns.EngineVersion, RulesEventColumns.CalendarVersion, RulesEventColumns.MemberKey, RulesEventColumns.BlockId,
        RulesEventColumns.ClosureGroup, RulesEventColumns.IntentKey,
    ];

    private static string? Text(Entity row, string column) =>
        row.GetAttributeValue<string>(column) is { } text && !string.IsNullOrWhiteSpace(text) ? text : null;

    private static LocalDate? Date(Entity row, string column) =>
        row.GetAttributeValue<DateTime?>(column) is { } date ? new LocalDate(date.Year, date.Month, date.Day) : null;

    private static Guid? IdOf(Entity row, string column) =>
        row.GetAttributeValue<EntityReference>(column) is { } named && named.Id != Guid.Empty ? named.Id : null;
}
