using Spaarke.Dataverse.Ip;
using Sprk.Bff.Api.Services.Dataverse;
using Sprk.Bff.Api.Services.RecordCreation;

namespace Sprk.Bff.Api.Services.Ip;

/// <summary>
/// spaarke-ip-module-r1 task 023 (FR-06, FR-14; design §5.5.5): the status of a right. The lifecycle and the ST.27 state and stage
/// are DERIVED from the stage row (and, for a Closed right, the ST.27 state from the closed-reason row) and written by the BFF; a
/// write that names the lifecycle is refused (<see cref="IpErrorCodes.LifecycleWrittenDirectly"/>), a close with no closed reason
/// is refused (<see cref="IpErrorCodes.CloseWithoutReason"/>), and so are a closed reason on a stage that does not close
/// (<see cref="IpErrorCodes.ClosedReasonWithoutClose"/>) and a stage of another IP type (<see cref="IpErrorCodes.StageIpTypeMismatch"/>).
/// </summary>
/// <remarks>
/// <para><b>Two entry points, one decision.</b> The PURE core is the shared one (task 029d: <c>IpStatus</c> in
/// <c>Spaarke.Dataverse.Ip</c>, which onboarding's import runs too): the parsed stage and closed reason in, the derived columns or
/// the first refusal out. <see cref="ResolveAsync"/> reads the stage and closed reason the row names through the reader it is
/// given (<see cref="IpRuleFactLoaders"/>, in the order they were read before the move) and runs it; <see cref="CheckAsync"/> wraps that as the caller-independent write-path core
/// (<see cref="IpRuleRow"/>): the create path runs it through <see cref="Rule"/> and the typed key-field change runs it on the stored
/// row (<see cref="IpKeyFieldChange"/>); the typed stage change (<see cref="IpStageChange"/>) calls <see cref="ResolveAsync"/>.</para>
/// <para><b>Where the status is written.</b> On create, the derived columns are added to the row (<see cref="PreWriteResult.Add"/>).
/// After create the stage moves ONLY through the typed stage change (<c>sprk_stageid</c> and <c>sprk_closedreasonid</c> are fixed
/// after create on every generic update path; the lifecycle and ST.27 columns are writer-only). The typed key-field change checks
/// the stored status and never writes it (<see cref="DerivedColumns"/> are dropped there).</para>
/// <para><b>Fail closed (ADR-002).</b> A stage or closed reason that cannot be read, or whose row lacks what the derivation needs (a
/// lifecycle, an ST.27 state on a closed reason), is <see cref="IpErrorCodes.CheckFailed"/> (undecided), never admitted; one that
/// does not exist is the uniform not-found.</para>
/// <para><b>Non-routine closes go through the stage change only (task 023 criterion 4, owner option a).</b> A close for a
/// non-routine reason (<see cref="IpClosedReason.NonRoutine"/>) must be recorded as a Decision Record entry in the same operation:
/// the typed stage change writes both in one writer transaction; the create refuses it (<see cref="NonRoutineCloseRefusal"/>, 400
/// <see cref="IpErrorCodes.NonRoutineCloseNeedsStageChange"/>), so no route writes such a close without its decision. Task 029d:
/// onboarding's import is the one writer that may land a right closed without a Decision (owner 2026-12-10, uac-r2 ruling): only as a
/// Released batch's own landed row, under the Migration principal, through the shared registry form (<c>IpStatusDerivation</c>). No
/// BFF path takes that branch; landing columns are writer-only here and never read (<c>IpLandingColumnGuardTests</c>).</para>
/// <para>ADR-010: a static class; no DI registration. ADR-015: nothing here logs; a refusal names codes, never a title or a number.</para>
/// </remarks>
internal static class IpStatusRules
{
    /// <summary>The right's closed-reason lookup.</summary>
    internal const string ClosedReasonColumn = IpStatus.ClosedReasonColumn;

    /// <summary>The right's lifecycle (<c>sprk_iplifecycle</c>): derived from the stage, never written directly.</summary>
    internal const string LifecycleColumn = IpStatus.LifecycleColumn;

    /// <summary>The right's ST.27 state (<c>sprk_ipst27state</c>): from the stage; for a Closed right from the closed reason.</summary>
    internal const string St27StateColumn = IpStatus.St27StateColumn;

    /// <summary>The right's ST.27 stage (<c>sprk_ipst27stage</c>): from the stage row.</summary>
    internal const string St27StageColumn = IpStatus.St27StageColumn;

    /// <summary>The closed-reason table.</summary>
    internal const string ClosedReasonTable = IpStatus.ClosedReasonTable;

    /// <summary>The lifecycle option of a Closed stage (global choice <c>sprk_iplifecycle</c>: Planned, Pending, In force, Closed).</summary>
    internal const long ClosedLifecycle = IpStatus.ClosedLifecycle;

    /// <summary>The stage code that stamps the filing-plan approval (design §5.5.6, Helios review R-04).</summary>
    internal const string ApprovedToFileStageCode = "APPROVED_TO_FILE";

    /// <summary>The columns this rule derives and writes: never written by a generic writer, and never by the key-field change.</summary>
    internal static readonly IReadOnlySet<string> DerivedColumns = IpStatus.DerivedColumns;

    /// <summary>The create path's pre-write rule over <see cref="CheckAsync"/>.</summary>
    internal static readonly PreWriteRule Rule = IpRuleRow.Rule(
        new NamedRule("IpStatus",
            "spaarke-ip-module-r1 task 023 (FR-14, FR-06): the lifecycle and the ST.27 state and stage are derived from the stage row (the state of " +
            "a Closed right from the closed-reason row) and never written directly; a close needs a closed reason; the stage is of the right's IP " +
            "type. Read on create and on a key-field change; fails closed."),
        CheckAsync);

    // =====================================================================================
    // The pure core
    // =====================================================================================

    /// <summary>A stage row: the part of <c>sprk_ipstage_ref</c> the derivation needs.</summary>
    internal sealed record IpStage(Guid Id, string Code, long IpType, long Lifecycle, long? St27State, long? St27Stage);

    /// <summary>A closed-reason row: the part of <c>sprk_ipclosedreason_ref</c> the derivation and the Decision Record question need.</summary>
    internal sealed record IpClosedReason(Guid Id, string Code, bool NonRoutine, long? St27State, bool ContinuedInLaterFilings);

    /// <summary>The columns derived from a stage (and closed reason): written together.</summary>
    internal sealed record Derived(long Lifecycle, long? St27State, long? St27Stage)
    {
        /// <summary>The derived columns as a pre-write result's added columns (a choice value as its number, a missing ST.27 value as a clear).</summary>
        internal IReadOnlyDictionary<string, object?> AsColumns() => new IpStatusValues(Lifecycle, St27State, St27Stage).ToColumns();

        /// <summary>Whether the derived lifecycle is Closed.</summary>
        internal bool IsClosed => new IpStatusValues(Lifecycle, St27State, St27Stage).IsClosed;
    }

    // =====================================================================================
    // The approval stamp (design §5.5.6, Helios review R-04)
    // =====================================================================================

    /// <summary>Who approved filing and when: a user or a contact (at most one), and the date.</summary>
    internal sealed record Approval(Guid? UserId, Guid? ContactId, DateOnly? On);

    /// <summary>
    /// The approval a move to <paramref name="stageCode"/> stamps. Only the stage <see cref="ApprovedToFileStageCode"/> stamps: when
    /// the caller gave no approver (neither a user nor a contact) the acting user is the approver, and when the caller gave no date,
    /// <paramref name="today"/> is. An approver or a date the caller gave is kept. Any other stage returns <paramref name="given"/> unchanged.
    /// </summary>
    internal static Approval StampApproval(string stageCode, Approval given, Guid actingUser, DateOnly today)
    {
        ArgumentNullException.ThrowIfNull(given);
        if (!string.Equals(stageCode, ApprovedToFileStageCode, StringComparison.OrdinalIgnoreCase))
            return given;

        var hasApprover = given.UserId is not null || given.ContactId is not null;
        return new Approval(hasApprover ? given.UserId : actingUser, hasApprover ? given.ContactId : null, given.On ?? today);
    }

    // =====================================================================================
    // The write-path core
    // =====================================================================================

    /// <summary>What <see cref="ResolveAsync"/> came to: a refusal, or the derived columns with the rows they came from.</summary>
    internal sealed record Resolution(PreWriteRefusal? Refusal, Derived? Derived, IpStage? Stage, IpClosedReason? ClosedReason);

    private static readonly string[] StageColumns = ["sprk_code", "sprk_iptype", LifecycleColumn, St27StateColumn, St27StageColumn];
    private static readonly string[] ClosedReasonColumns = ["sprk_code", "sprk_nonroutine", St27StateColumn, "sprk_continuedinlaterfilings"];

    /// <summary>
    /// The status of <paramref name="row"/> (a right; any other table has none), reading the stage and closed reason it names through
    /// <paramref name="read"/>. The closed reason is read only for a closing stage; a cheap refusal decides before the second read.
    /// </summary>
    internal static async Task<Resolution> ResolveAsync(IpRuleRow row, InvoiceFamilyCoreRecordGuard.RecordLookup? read, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(row);
        if (!string.Equals(row.Table, IpFamilyInvariant.RightTable, StringComparison.OrdinalIgnoreCase))
            return new Resolution(null, null, null, null);

        // Task 029d: the shared core (IpStatus.Plan) decides: the stage, then (for a closing stage whose cheap rules pass) the closed
        // reason, read as the caller in that order.
        var input = new IpStatusRow(row.Lookup(IpClassificationRules.StageColumn), row.Lookup(ClosedReasonColumn),
            row.Number(IpIdentity.IpTypeColumn), row.Names(LifecycleColumn), row.Number(LifecycleColumn));
        var step = await new IpRuleFactLoaders(read, null).RunAsync(refs => IpStatus.Plan(input, refs), ct).ConfigureAwait(false);
        if (step is not IpRuleStep.Status { Outcome: var outcome })
            throw new InvalidOperationException($"The IP status core ended at {step.GetType().Name}, not at a status.");

        return new Resolution(IpRuleFactLoaders.ToRefusal(outcome.Finding), FromShared(outcome.Derived),
            FromShared(outcome.Stage), FromShared(outcome.ClosedReason));
    }

    /// <summary>
    /// The caller-independent write-path core: the status of <paramref name="row"/> as a pre-write result (the derived columns to
    /// write, or the refusal). Any table but a right is admitted.
    /// </summary>
    internal static async Task<PreWriteResult> CheckAsync(
        IpRuleRow row, InvoiceFamilyCoreRecordGuard.RecordLookup? read, CancellationToken ct)
    {
        var resolution = await ResolveAsync(row, read, ct).ConfigureAwait(false);
        if (resolution.Refusal is { } refusal)
            return PreWriteResult.Refuse(refusal);
        // Task 023 c4 slice C: the create writes the close, so a non-routine one is refused (it needs its Decision Record); the
        // key-field change only READS the stored stage and closed reason (IpRuleRow.StatusIsStored) and writes neither, so a right
        // the stage route already closed with its Decision Record keeps its key fields editable, like a routine close.
        if (!row.StatusIsStored && NonRoutineCloseRefusal(resolution) is { } nonRoutine)
            return PreWriteResult.Refuse(nonRoutine);
        return resolution.Derived is { } derived ? PreWriteResult.Add(derived.AsColumns()) : PreWriteResult.Admit;
    }

    /// <summary>
    /// The refusal for a close whose reason is non-routine, written where its Decision Record cannot be (the create): 400
    /// <see cref="IpErrorCodes.NonRoutineCloseNeedsStageChange"/>, nothing written; <c>null</c> when the resolution is not such a
    /// close. The typed stage change (<see cref="IpStageChange"/>) takes a non-NULL answer as "write this close with its Decision
    /// Record" instead. Never names the reason's number or a title (ADR-015).
    /// </summary>
    internal static PreWriteRefusal? NonRoutineCloseRefusal(Resolution resolution) =>
        new IpStatusOutcome(null, ToShared(resolution.Derived), null, ToShared(resolution.ClosedReason)).IsNonRoutineClose
            ? PreWriteRefusal.Refused(IpErrorCodes.NonRoutineCloseNeedsStageChange,
                "a right cannot be created already closed for this reason, because the close must be recorded as a Decision: "
                + "create the right open, then close it through PATCH /api/ip/rights/{id}/stage, which records the Decision")
            : null;

    // =====================================================================================
    // Reads
    // =====================================================================================

    /// <summary>The stage <paramref name="id"/>, through <paramref name="read"/>. A row without a code, IP type or lifecycle is unreadable.</summary>
    internal static async Task<IpRecordRead<IpStage>> ReadStageAsync(
        InvoiceFamilyCoreRecordGuard.RecordLookup? read, Guid id, CancellationToken ct)
    {
        var (state, row) = await IpRuleRow.ReadAsync(read, IpFilingTypeReader.StageTable, id, StageColumns, ct).ConfigureAwait(false);
        if (state != IpRuleRow.ReadState.Read)
            return state == IpRuleRow.ReadState.Missing ? IpRecordRead<IpStage>.Missing : IpRecordRead<IpStage>.Unreadable;

        return IpFilingTypeReader.TextOf(row!, "sprk_code") is { Length: > 0 } code
               && IpFilingTypeReader.NumberOf(row!, "sprk_iptype") is { } ipType
               && IpFilingTypeReader.NumberOf(row!, LifecycleColumn) is { } lifecycle
            ? new IpRecordRead<IpStage>(IpRuleRow.ReadState.Read,
                new IpStage(id, code, ipType, lifecycle, IpFilingTypeReader.NumberOf(row!, St27StateColumn), IpFilingTypeReader.NumberOf(row!, St27StageColumn)))
            : IpRecordRead<IpStage>.Unreadable;
    }

    /// <summary>The closed reason <paramref name="id"/>, through <paramref name="read"/>. A row without a code is unreadable.</summary>
    internal static async Task<IpRecordRead<IpClosedReason>> ReadClosedReasonAsync(
        InvoiceFamilyCoreRecordGuard.RecordLookup? read, Guid id, CancellationToken ct)
    {
        var (state, row) = await IpRuleRow.ReadAsync(read, ClosedReasonTable, id, ClosedReasonColumns, ct).ConfigureAwait(false);
        if (state != IpRuleRow.ReadState.Read)
            return state == IpRuleRow.ReadState.Missing ? IpRecordRead<IpClosedReason>.Missing : IpRecordRead<IpClosedReason>.Unreadable;

        // A row that does not say whether its close is non-routine cannot be decided (fail closed), never taken as routine.
        return IpFilingTypeReader.TextOf(row!, "sprk_code") is { Length: > 0 } code && IpFilingTypeReader.TextOf(row!, "sprk_nonroutine") is not null
            ? new IpRecordRead<IpClosedReason>(IpRuleRow.ReadState.Read,
                new IpClosedReason(id, code, IpFilingTypeReader.FlagOf(row!, "sprk_nonroutine"), IpFilingTypeReader.NumberOf(row!, St27StateColumn),
                    IpFilingTypeReader.FlagOf(row!, "sprk_continuedinlaterfilings")))
            : IpRecordRead<IpClosedReason>.Unreadable;
    }

    // =====================================================================================
    // The shared core's records (task 029d): the BFF keeps its names, so its callers and tests are unchanged
    // =====================================================================================

    [return: System.Diagnostics.CodeAnalysis.NotNullIfNotNull(nameof(stage))]
    internal static IpStageFacts? ToShared(IpStage? stage) =>
        stage is null ? null : new(stage.Id, stage.Code, stage.IpType, stage.Lifecycle, stage.St27State, stage.St27Stage);

    [return: System.Diagnostics.CodeAnalysis.NotNullIfNotNull(nameof(reason))]
    internal static IpClosedReasonFacts? ToShared(IpClosedReason? reason) =>
        reason is null ? null : new(reason.Id, reason.Code, reason.NonRoutine, reason.St27State, reason.ContinuedInLaterFilings);

    private static IpStatusValues? ToShared(Derived? derived) =>
        derived is null ? null : new(derived.Lifecycle, derived.St27State, derived.St27Stage);

    private static IpStage? FromShared(IpStageFacts? stage) =>
        stage is null ? null : new(stage.Id, stage.Code, stage.IpType, stage.Lifecycle, stage.St27State, stage.St27Stage);

    private static IpClosedReason? FromShared(IpClosedReasonFacts? reason) =>
        reason is null ? null : new(reason.Id, reason.Code, reason.NonRoutine, reason.St27State, reason.ContinuedInLaterFilings);

    private static Derived? FromShared(IpStatusValues? derived) =>
        derived is null ? null : new(derived.Lifecycle, derived.St27State, derived.St27Stage);
}
