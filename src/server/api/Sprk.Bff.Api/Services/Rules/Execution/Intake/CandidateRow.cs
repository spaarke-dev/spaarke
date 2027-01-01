using Microsoft.Xrm.Sdk;
using Spaarke.Dataverse;
using Spaarke.Rules.Plans;
using Sprk.Bff.Api.Services.Rules.Evaluation;
using Sprk.Bff.Api.Services.Rules.Intake.Gate;

namespace Sprk.Bff.Api.Services.Rules.Execution.Intake;

/// <summary>What <see cref="CandidateRow.Check"/> found. Exactly one is set: the checked row, or the reason there is none.</summary>
internal readonly record struct CandidateRowVerdict(CandidateRow? Row, string? Reason);

/// <summary>
/// A stored docket candidate whose stamps and payload are the store's own (spaarke-rules-engine-r1 task 500b). Only <see cref="Check"/> gives one: the
/// constructor is private. The store answers from this type, and <see cref="CandidateRowReplacer"/> takes nothing else.
/// </summary>
/// <remarks>
/// <para><b>The check.</b> The row's type is <see cref="DocketCandidate.TypeCode"/>, its origin is Engine and it has no rule stamp; this application created it for
/// nobody (<see cref="EngineTaskRow.IsAppCreated"/>); its seal is the seal of its own id and stamps; the right it is filed under is the right it is about; and its
/// payload names that id, that right and, as its first key, the stored <c>sprk_intentkey</c>; and <c>sprk_candidatefinished</c> says what the payload says
/// (<see cref="DocketCandidate.IsFinished"/>; an empty one says "not finished"). Anything else is refused with one reason.</para>
/// <para><b>The last writer.</b> It decides nothing here but whether the payload's <see cref="DocketCandidate.TaskChoice"/> counts (<see cref="CandidateTaskChoice.NotTrusted"/>).</para>
/// <para><b>The payload decides.</b> The state, the person, the time and the band are the payload's. The columns that repeat them are not read.</para>
/// </remarks>
internal sealed class CandidateRow
{
    /// <summary>The row is not of the candidate type.</summary>
    internal const string NotCandidate = "not_candidate";

    /// <summary>The origin is not Engine, or the row has a rule stamp.</summary>
    internal const string OtherOrigin = "other_origin";

    /// <summary>The right the row is filed under is not the right it is about, or there is none.</summary>
    internal const string RightMismatch = "right_mismatch";

    /// <summary>The payload did not come with the row, or it is empty.</summary>
    internal const string PayloadMissing = "payload_missing";

    /// <summary>The payload is not a candidate.</summary>
    internal const string PayloadInvalid = "payload_invalid";

    /// <summary>The payload names another id, right or first key than the row.</summary>
    internal const string PayloadMismatch = "payload_mismatch";

    /// <summary>The finished column does not say what the payload says.</summary>
    internal const string FinishedMismatch = "finished_mismatch";

    /// <summary>The row came without its row version.</summary>
    internal const string VersionMissing = "version_missing";

    /// <summary>The columns every read of a candidate selects: the seal check's, the payload, the finished marker and the row version.</summary>
    internal static readonly string[] ReadColumns = EngineRowSeal.With(
        EngineEventColumns.CandidatePayload, EngineEventColumns.CandidateFinished, EngineEventWriter.VersionNumberColumn,
        RunRecorder.ModifiedByColumn, RunRecorder.ModifiedOnBehalfByColumn);

    /// <summary>The columns that must be field-secured before anything of a candidate is read or written.</summary>
    internal static readonly string[] SecuredColumns = [EngineEventColumns.CandidatePayload, EngineEventColumns.CandidateFinished];

    private CandidateRow(Guid eventId, string rowVersion, string firstKey, DocketCandidate candidate)
    {
        EventId = eventId;
        RowVersion = rowVersion;
        FirstKey = firstKey;
        Candidate = candidate;
    }

    internal Guid EventId { get; }

    /// <summary>The Dataverse row version of the read this row came from: what its one replace is conditional on.</summary>
    internal string RowVersion { get; }

    /// <summary>The key the row was created with (<c>sprk_intentkey</c>). It never changes.</summary>
    internal string FirstKey { get; }

    /// <summary>The candidate, with the payload's own version.</summary>
    internal DocketCandidate Candidate { get; }

    /// <summary>Whether the candidate holds <paramref name="key"/>: its key as it stands, or the one it was created with.</summary>
    internal bool Holds(CandidateKey key)
    {
        var asked = key.ToClaimKey();
        return SameKey(Candidate.Key.ToClaimKey(), asked) || SameKey(FirstKey, asked);
    }

    /// <summary>
    /// The first of <see cref="SecuredColumns"/> that the column metadata does not say is field-secured, and whether it exists; null when both are. One that exists
    /// and is not secured comes before one that does not exist.
    /// </summary>
    internal static async Task<(string Column, bool Exists)?> UnsecuredColumnAsync(IGenericEntityService dataverse, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(dataverse);
        var columns = await dataverse.GetColumnMetadataAsync(EngineEventColumns.Table, ct).ConfigureAwait(false);
        if (SecuredColumns.FirstOrDefault(name => columns.TryGetValue(name, out var column) && column.IsSecured != true) is { } open)
            return (open, true);
        return SecuredColumns.FirstOrDefault(name => !columns.ContainsKey(name)) is { } missing ? (missing, false) : null;
    }

    /// <summary>Whether two claim keys are one key. Dataverse compares the key column without case, so this does too.</summary>
    internal static bool SameKey(string one, string other) => string.Equals(one, other, StringComparison.OrdinalIgnoreCase);

    /// <summary>The key a candidate was created with, before any correction.</summary>
    internal static string FirstKeyOf(DocketCandidate candidate) => (candidate.Original ?? candidate).Key.ToClaimKey();

    /// <summary>
    /// The checked row, or the one reason there is none. <paramref name="app"/> is this application's own systemuser. Pure; it never throws for what a row holds.
    /// </summary>
    internal static CandidateRowVerdict Check(Entity row, Guid app)
    {
        var (values, right, refusal) = StampsOf(row, app);
        if (values is null)
            return Refused(refusal!);

        if (row.GetAttributeValue<object>(EngineEventColumns.CandidatePayload) is not string { Length: > 0 } json)
            return Refused(PayloadMissing);
        if (CandidatePayload.TryParseStored(json) is not { } candidate)
            return Refused(PayloadInvalid);
        if (candidate.Id != row.Id || candidate.RightId != right
            || (candidate.Original is { } original && (original.Id != row.Id || original.RightId != right))
            || values.IntentKey is not { } firstKey || !string.Equals(FirstKeyOf(candidate), firstKey, StringComparison.Ordinal))
        {
            return Refused(PayloadMismatch);
        }

        if (!SaysFinished(row, candidate.IsFinished))
            return Refused(FinishedMismatch);

        // What a person left out counts only while this application was the last to write the row that says so. The mark goes into the payload with this application's next write.
        if (candidate.TaskChoice is { NotTrusted: false } choice && !IsLastWrittenBy(row, app))
            candidate = candidate with { TaskChoice = choice with { NotTrusted = true } };

        return EngineEventWriter.VersionOf(row) is { } version
            ? new CandidateRowVerdict(new CandidateRow(row.Id, version, firstKey, candidate), null)
            : Refused(VersionMissing);
    }

    /// <summary>
    /// Whether <paramref name="row"/> carries a candidate's stamps, unchanged, with a claim key of its right. It reads only
    /// <see cref="EngineRowSeal.ReadColumns"/> and says nothing about the payload: it names a row and accepts none.
    /// </summary>
    internal static bool HasCandidateStamps(Entity row, Guid app) =>
        StampsOf(row, app) is { Values.IntentKey: { } key } stamps && key.StartsWith(CandidateKey.ClaimPrefixOf(stamps.Right), StringComparison.Ordinal);

    /// <summary>
    /// Whether <paramref name="row"/> has a candidate's type and no seal, no claim key and no payload: an ordinary event that a person gave the type. Each of the three
    /// is written by the engine alone. A candidate that lost all of them is still a case: the register knows its id.
    /// </summary>
    internal static bool HasOnlyTheType(Entity row) =>
        !EngineRowSeal.HasSeal(row)
        && row.GetAttributeValue<object>(EngineEventColumns.CandidatePayload) is null
        && row.GetAttributeValue<string>(EngineEventColumns.IntentKey)?.StartsWith(CandidateKey.ClaimPrefix, StringComparison.OrdinalIgnoreCase) != true;

    /// <summary>The row's sealed values and its right when its stamps are a candidate's; otherwise the one reason they are not.</summary>
    private static (EventSealValues? Values, Guid Right, string? Refusal) StampsOf(Entity row, Guid app)
    {
        ArgumentNullException.ThrowIfNull(row);
        if (VerifiedEngineRow.ValuesOf(row, null) is not { } values)
            return (null, Guid.Empty, EngineRowSeal.SealMismatch);
        if (!string.Equals(values.TypeCode, DocketCandidate.TypeCode, StringComparison.Ordinal))
            return (null, Guid.Empty, NotCandidate);
        if (values.Source != EngineEventColumns.EngineSourceValue || HasRuleStamp(values))
            return (null, Guid.Empty, OtherOrigin);
        if (!EngineTaskRow.IsAppCreated(row, app))
            return (null, Guid.Empty, EngineRowSeal.NotAppCreated);
        if (!EngineRowSeal.HasSeal(row))
            return (null, Guid.Empty, EngineRowSeal.SealMissing);
        if (!EngineRowSeal.IsSealOf(row, values))
            return (null, Guid.Empty, EngineRowSeal.SealMismatch);
        return values.EngineRight is { } right && right != Guid.Empty && values.RegardingRight == right
            ? (values, right, null)
            : (null, Guid.Empty, RightMismatch);
    }

    private static bool IsLastWrittenBy(Entity row, Guid app) =>
        app != Guid.Empty && row.GetAttributeValue<EntityReference>(RunRecorder.ModifiedByColumn)?.Id == app
        && row.GetAttributeValue<EntityReference>(RunRecorder.ModifiedOnBehalfByColumn) is null;

    private static bool SaysFinished(Entity row, bool finished) =>
        row.GetAttributeValue<object>(EngineEventColumns.CandidateFinished) switch
        {
            null => !finished,
            bool says => says == finished,
            _ => false,
        };

    private static bool HasRuleStamp(EventSealValues values) =>
        values.RuleKey is not null || values.RuleVersion is not null || values.ReleaseId is not null || values.ContentHash is not null
        || values.SourceAction is not null || values.MemberKey is not null || values.BlockId is not null || values.ClosureGroup is not null;

    private static CandidateRowVerdict Refused(string reason) => new(null, reason);
}
