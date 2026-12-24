using Microsoft.Xrm.Sdk;
using Spaarke.Dataverse;
using Spaarke.Rules.Plans;
using Sprk.Bff.Api.Infrastructure.Dataverse;
using Sprk.Bff.Api.Services.Rules.Execution.Outcomes.Events;
using Sprk.Bff.Api.Services.Rules.Execution.Outcomes.Fields;

namespace Sprk.Bff.Api.Services.Rules.Execution;

/// <summary>What <see cref="SourceDeletedAction.AskAsync"/> found. Exactly one of the first two is set.</summary>
/// <param name="Action">The completion Action, verified, whose source Action was deleted.</param>
/// <param name="Reason">Why it is not one (<see cref="SourceDeletedAction.Reasons"/>).</param>
/// <param name="FaultType">The type name of the fault, for <see cref="SourceDeletedAction.Unreadable"/>.</param>
internal sealed record SourceDeletedAnswer(SourceDeletedAction? Action, string? Reason, string? FaultType = null);

/// <summary>
/// The answer "verified, source deleted" (task 405h; uac-r2, 2026-12-23): a renewal period's completion Action whose every stamp is the engine's own and
/// whose source Action was deleted, so Dataverse emptied the link. It is an answer of its own, beside verified and refused: it is no
/// <see cref="VerifiedEngineRow"/>, <see cref="EngineRowSeal.Verify"/> refuses the row, and so does every reader that asks it. Three ask this question
/// (ArchTest <c>EngineRowSealGuardTests</c>): the evaluation of that Action, so that the next period is planned; and the right check of a close or confirm
/// (<c>ClosureRight</c>) and of IP's completion intake (<c>IpRenewalCompletionIntake</c>), which only compare its right with the own right of the next
/// period's row. The row gets nothing else.
/// </summary>
/// <remarks>
/// <para><b>The candidate.</b> One id (<see cref="AskAsync"/>, where K is the completion Action). Its entry is written with the Action, in its one create
/// (<see cref="EngineEventCreate.KeepsSourceActionId"/>), and read strictly (<see cref="FieldProvenance.SourceActionIdOf"/>). It is a candidate and proves
/// nothing: the seal does.</para>
/// <para><b>The order.</b> (1) The link is empty. (2) The seal of the row's own values with the one candidate as the source Action is the stored seal. (3) The
/// key is the renewal period's. (4) The Action of that id does not exist: Dataverse's own not-found answer for that id, read as the application. Any
/// other answer than found or not found (refused access, a time-out, an answer with no row) is <see cref="Unreadable"/>, and the caller retries.</para>
/// <para><b>Component justification (CLAUDE.md section 11).</b> (1) Existing: <see cref="EngineRowSeal"/> and <see cref="VerifiedEngineRow"/>. (2) Extension:
/// a verified row holds a source Action that exists and every reader relies on it, so this answer may not be one. (3) Cost of doing nothing: a paid
/// period whose source Action is deleted before its evaluation plans no next period (uac-r2's ruling on 405n).</para>
/// </remarks>
internal sealed class SourceDeletedAction
{
    /// <summary>The provenance entry gives no id: none, no single one, or no valid one.</summary>
    internal const string NoId = "source_id_missing";

    /// <summary>The seal is not the seal of the row's values with that id, or the row is no renewal period's completion Action.</summary>
    internal const string NoMatch = "source_id_no_match";

    /// <summary>The Action of that id exists.</summary>
    internal const string SourceExists = "source_exists";

    /// <summary>Whether the Action of that id exists could not be read: retried.</summary>
    internal const string Unreadable = "source_unreadable";

    /// <summary>Every reason.</summary>
    internal static readonly IReadOnlyList<string> Reasons = [NoId, NoMatch, SourceExists, Unreadable];

    private readonly EventSealValues _values;

    private SourceDeletedAction(EventSealValues values) => _values = values;

    internal Guid EventId => _values.EventId;

    internal Guid? RightId => _values.EngineRight;

    internal string? IntentKey => _values.IntentKey;

    internal DateOnly? BaseDate => _values.BaseDate;

    /// <summary>
    /// Whether the question is one for <paramref name="row"/>, a row the check refused for its seal: its source link is empty, and it says it is a renewal
    /// period's completion Action, by its key (for its own right or <paramref name="rightId"/>, the run's) or by a provenance entry on the link. It says
    /// nothing about trust: it only chooses which refusals a person is shown.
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

    /// <summary>The question (see the class remarks). Reads as the application; writes nothing. Only the caller's own cancellation is thrown.</summary>
    /// <remarks>
    /// One candidate only, from K's own provenance entry; this holds only while nobody but the BFF's application users can write <c>sprk_engineseal</c>.
    /// </remarks>
    internal static async Task<SourceDeletedAnswer> AskAsync(IGenericEntityService entities, Entity row, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(entities);
        ArgumentNullException.ThrowIfNull(row);
        try
        {
            var app = await entities.GetCurrentIdentityIdAsync(ct).ConfigureAwait(false);
            if (EngineRowSeal.Verify(row, app).Reason != EngineRowSeal.SealMismatch || VerifiedEngineRow.ValuesOf(row, null) is not { SourceAction: null } values)
                return new SourceDeletedAnswer(null, NoMatch);
            if (FieldProvenance.SourceActionIdOf(row.GetAttributeValue<string>(EngineEventColumns.FieldProvenance)) is not { } candidate)
                return new SourceDeletedAnswer(null, NoId);

            var whole = values with { SourceAction = candidate };
            if (!EngineRowSeal.IsSealOf(row, whole) || whole is not { EngineRight: { } right, IntentKey: { } key, TypeCode: { } type } || !IsPeriodKey(key, right, type))
                return new SourceDeletedAnswer(null, NoMatch);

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
