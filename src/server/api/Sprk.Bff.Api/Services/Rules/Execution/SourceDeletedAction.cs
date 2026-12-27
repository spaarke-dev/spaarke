using Microsoft.Xrm.Sdk;
using Spaarke.Dataverse;
using Spaarke.Rules.Plans;
using Sprk.Bff.Api.Infrastructure.Dataverse;
using Sprk.Bff.Api.Services.Rules.Execution.Outcomes.Events;
using Sprk.Bff.Api.Services.Rules.Execution.Outcomes.Fields;

namespace Sprk.Bff.Api.Services.Rules.Execution;

/// <summary>What a question about a deleted source Action (<see cref="SourceDeletedAction"/>) found. Exactly one of the first two is set.</summary>
/// <param name="Action">The Action, verified, whose source Action was deleted.</param>
/// <param name="Reason">Why it is not one (<see cref="SourceDeletedAction.Reasons"/>).</param>
/// <param name="FaultType">The type name of the fault, for <see cref="SourceDeletedAction.Unreadable"/>.</param>
internal sealed record SourceDeletedAnswer(SourceDeletedAction? Action, string? Reason, string? FaultType = null);

/// <summary>
/// The answer "verified, source deleted" (task 405h; uac-r2, 2026-12-23): a completion Action whose every stamp is the engine's own and
/// whose source Action was deleted, so Dataverse emptied the link. It is an answer of its own, beside verified and refused: it is no
/// <see cref="VerifiedEngineRow"/>, <see cref="EngineRowSeal.Verify"/> refuses the row, and so does every reader that asks it. The row gets nothing else.
/// </summary>
/// <remarks>
/// <para><b>Two questions, one proof</b> (<see cref="ProveAsync"/>; who asks which: ArchTest <c>EngineRowSealGuardTests</c>).
/// <see cref="AskOfPeriodActionAsync"/> is about a renewal period's completion Action only. The evaluation of that Action asks it, so that the next period is
/// planned, and so does IP's completion intake (<c>IpRenewalCompletionIntake</c>), which compares the Action's right with the claim's own, and, for a period whose Action a person
/// deleted, answers that this Action has recorded it (task 405an); it records and evaluates nothing from it.
/// <see cref="AskToCompareRightsAsync"/> is about any completion Action the engine created, and any Action that records that a Task's date has passed
/// (<c>CompletionActionEnqueuer.RecordMissAsync</c>; task 405af), by the same proof. Its answer names and compares the Action's right, and says what the marks of its own
/// delete hold (task 405an), and is used for nothing else; the closed list of who asks it, each with its reason, is in that ArchTest.</para>
/// <para><b>The candidate.</b> One id (<see cref="ProveAsync"/>, where K is the Action asked about). Its entry is written with the Action, in its one create
/// (<see cref="EngineEventCreate.KeepsSourceActionId"/>), and read strictly (<see cref="FieldProvenance.SourceActionIdOf"/>). It is a candidate and proves
/// nothing: the seal does.</para>
/// <para><b>The order.</b> (1) The link is empty. (2) The seal of the row's own values with the one candidate as the source Action is the stored seal, and
/// those values are such an Action's: a right, a key, a type and a base date, no member and no block. (3) For a period's question only: the key is the renewal
/// period's. (4) The Action of that id does not exist: Dataverse's own not-found answer for that id, read as the application. Any other answer than found or
/// not found (refused access, a time-out, an answer with no row) is <see cref="Unreadable"/>, and the caller retries.</para>
/// <para><b>Filed under its own right</b> (task 405an; uac-r2, 2026-12-26). The link was the Action's only filing, so a kept Action is filed under its right in
/// <c>sprk_regardingipright</c>, a sealed value that the engine leaves empty. The proof takes that column as the empty one it was sealed as only when it names the
/// row's own sealed engine right; any other right is <see cref="NoMatch"/>. The right is always the sealed one, never that column's, and
/// <see cref="EngineRowSeal.Verify"/> and every other reader refuse the row as before.</para>
/// <para><b>Component justification (CLAUDE.md section 11).</b> (1) Existing: <see cref="EngineRowSeal"/> and <see cref="VerifiedEngineRow"/>. (2) Extension:
/// a verified row holds a source Action that exists and every reader relies on it, so this answer may not be one. (3) Cost of doing nothing: a paid
/// period whose source Action is deleted before its evaluation plans no next period (uac-r2's ruling on 405n).</para>
/// </remarks>
internal sealed class SourceDeletedAction
{
    /// <summary>The provenance entry gives no id: none, no single one, or no valid one.</summary>
    internal const string NoId = "source_id_missing";

    /// <summary>The seal is not the seal of the row's values with that id, or the row is no such Action.</summary>
    internal const string NoMatch = "source_id_no_match";

    /// <summary>
    /// The answer of <see cref="AskOfPeriodActionAsync"/> for any other completion Action, and for one that records that a Task's date has passed (uac-r2,
    /// 2026-12-24): its values are the sealed ones and its source link is empty. Whether the source Action exists is not read, so this never says that it was
    /// deleted.
    /// </summary>
    internal const string SourceLinkEmpty = "source_link_empty";

    /// <summary>
    /// What a person is told for <see cref="SourceLinkEmpty"/>, from the row alone: true also for a link that was removed while that Action is still there.
    /// Review items hold codes only and nothing shows their words yet, so the words are kept beside the code (as <c>UndoCodes</c> does).
    /// </summary>
    internal const string SourceLinkEmptyDetail =
        "The earlier Action this one came from was deleted, or its link was removed, so nothing was planned from this one. " +
        "Check the matter or right this one is about, and create the Tasks that are still needed by hand.";

    /// <summary>The Action of that id exists.</summary>
    internal const string SourceExists = "source_exists";

    /// <summary>Whether the Action of that id exists could not be read: retried.</summary>
    internal const string Unreadable = "source_unreadable";

    /// <summary>Every reason.</summary>
    internal static readonly IReadOnlyList<string> Reasons = [NoId, NoMatch, SourceLinkEmpty, SourceExists, Unreadable];

    private readonly EventSealValues _values;

    private SourceDeletedAction(EventSealValues values) => _values = values;

    internal Guid EventId => _values.EventId;

    internal Guid? RightId => _values.EngineRight;

    internal string? IntentKey => _values.IntentKey;

    internal DateOnly? BaseDate => _values.BaseDate;

    /// <summary>The Action it was filed under, which is gone: the candidate the seal bears out.</summary>
    internal Guid? SourceActionId => _values.SourceAction;

    internal string? TypeCode => _values.TypeCode;

    /// <summary>The rule stamp it was recorded with; null when it is not whole.</summary>
    internal EngineEventStamp? Stamp =>
        _values is { RuleKey: { } rule, RuleVersion: { } version, ReleaseId: { } release, ContentHash: { } hash } ? new EngineEventStamp(rule, version, release, hash) : null;

    /// <summary>
    /// Whether <see cref="AskOfPeriodActionAsync"/> is asked of <paramref name="row"/>, a row the check refused for its seal: its source link is empty, and it
    /// says it is an Action the engine recorded, by a provenance entry on the link (every completion Action has one, and every Action of a passed date since
    /// task 405af) or by a renewal period's key (for its own right or <paramref name="rightId"/>, the run's). It says nothing about trust: it only chooses
    /// which refusals a person is shown.
    /// </summary>
    internal static bool IsAbout(Entity row, Guid rightId)
    {
        ArgumentNullException.ThrowIfNull(row);
        if (VerifiedEngineRow.ValuesOf(row, null) is not { SourceAction: null } values)
            return false;
        if (FieldProvenance.NamesSourceAction(row.GetAttributeValue<string>(EngineEventColumns.FieldProvenance)))
            return true;
        return values is { IntentKey: { } key, TypeCode: { } type }
               && (IsPeriodKey(key, rightId, type) || (values.EngineRight is { } own && own != rightId && IsPeriodKey(key, own, type)));
    }

    /// <summary>
    /// The question about a renewal period's completion Action, for its evaluation and for IP's completion intake. Any other completion Action is
    /// <see cref="SourceLinkEmpty"/>, before anything is read about its source Action.
    /// </summary>
    internal static Task<SourceDeletedAnswer> AskOfPeriodActionAsync(IGenericEntityService entities, Entity row, CancellationToken ct) =>
        ProveAsync(entities, row, periodOnly: true, ct);

    /// <summary>
    /// The question about any completion Action the engine created, or any Action that records that a Task's date has passed: its answer is used to name or
    /// compare <see cref="RightId"/>, for the marks of its own delete, and for nothing else (who asks it: ArchTest <c>EngineRowSealGuardTests</c>).
    /// </summary>
    internal static Task<SourceDeletedAnswer> AskToCompareRightsAsync(IGenericEntityService entities, Entity row, CancellationToken ct) =>
        ProveAsync(entities, row, periodOnly: false, ct);

    /// <summary>The one proof (see the class remarks). Reads as the application; writes nothing. Only the caller's own cancellation is thrown.</summary>
    /// <remarks>
    /// One candidate only, from K's own provenance entry; this holds only while nobody but the BFF's application users can write <c>sprk_engineseal</c>.
    /// </remarks>
    private static async Task<SourceDeletedAnswer> ProveAsync(IGenericEntityService entities, Entity row, bool periodOnly, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(entities);
        ArgumentNullException.ThrowIfNull(row);
        try
        {
            var app = await entities.GetCurrentIdentityIdAsync(ct).ConfigureAwait(false);
            var verdict = EngineRowSeal.Verify(row, app);
            if (!verdict.IsSealReason || VerifiedEngineRow.ValuesOf(row, null) is not { SourceAction: null } values)
                return new SourceDeletedAnswer(null, NoMatch);
            if (FieldProvenance.SourceActionIdOf(row.GetAttributeValue<string>(EngineEventColumns.FieldProvenance)) is not { } candidate)
                return new SourceDeletedAnswer(null, NoId);

            // Filed under its own right since: that column was sealed empty. Any other right stays in the values, and then the seal is not theirs.
            var filing = values.RegardingRight is { } filed && filed == values.EngineRight ? null : values.RegardingRight;
            var whole = values with { SourceAction = candidate, RegardingRight = filing };
            if (verdict.Reason != EngineRowSeal.SealMismatch || !EngineRowSeal.IsSealOf(row, whole)
                || whole is not { EngineRight: { } right, IntentKey: { } key, TypeCode: { } type, BaseDate: not null, MemberKey: null, BlockId: null })
                return new SourceDeletedAnswer(null, NoMatch);
            if (periodOnly && !IsPeriodKey(key, right, type))
                return new SourceDeletedAnswer(null, SourceLinkEmpty);

            return await ExistsAsync(entities, candidate, ct).ConfigureAwait(false)
                ? new SourceDeletedAnswer(null, SourceExists)
                : new SourceDeletedAnswer(new SourceDeletedAction(whole), null);
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            return new SourceDeletedAnswer(null, Unreadable, ex.GetType().Name);
        }
    }

    /// <summary>Whether the Action exists: false only for Dataverse's own not-found answer. An answer with no row, and every other fault, is thrown.</summary>
    private static async Task<bool> ExistsAsync(IGenericEntityService entities, Guid actionId, CancellationToken ct)
    {
        try
        {
            return await entities.RetrieveAsync(EngineEventColumns.Table, actionId, [$"{EngineEventColumns.Table}id"], ct).ConfigureAwait(false) is { } found && found.Id == actionId
                ? true
                : throw new InvalidOperationException("The source Action's read answered no row.");
        }
        catch (Exception ex) when (RecordContainerResolver.IsRecordNotFoundInChain(ex))
        {
            return false;
        }
    }

    private static bool IsPeriodKey(string key, Guid rightId, string typeCode) =>
        rightId != Guid.Empty && !string.IsNullOrWhiteSpace(typeCode) && CompletionRegarding.IsPeriodKey(key, rightId, typeCode);
}
