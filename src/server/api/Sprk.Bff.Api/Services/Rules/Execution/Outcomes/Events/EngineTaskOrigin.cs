using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Query;
using Spaarke.Dataverse;
using Spaarke.Rules.Plans;

namespace Sprk.Bff.Api.Services.Rules.Execution.Outcomes.Events;

/// <summary>
/// Whether an engine Task's link to its source Action is the engine's own (uac-r2 409a K3 ruling, 2026-12-11; task 405h): the row is verified
/// (<see cref="EngineRowSeal.Verify"/>), its intent key binds it to that Action, and the Action exists.
/// </summary>
/// <remarks>
/// <para><b>What is trusted.</b> The Task's own columns only (the source Action's creator and stamps are not asked; see (3)): <c>createdby</c> (Dataverse sets it; a person cannot) and <c>sprk_intentkey</c>, set at create as the
/// executor's alternate-key claim. The intent key of a Task the executor created is the CreateTask intent id of (source Action, rule key,
/// rule version, member key) (<see cref="IntentId.Compute(string, string, int, IntentKind, string)"/>), so a Task re-pointed at another
/// Action, or given another member key, no longer matches its own key.</para>
/// <para><b>The check.</b> (1) The Task was created by this application's own identity, never on behalf of anyone, and for nobody (no
/// <c>sprk_createdbyperson</c>: a row the BFF creates app-only for a person is that person's row). (2) Its intent key is a
/// CreateTask intent id of its source Action, its rule key and its member key, for its stamped rule version or an earlier one (the key is the
/// creating version's and is never rewritten; a recalculation may stamp a later version: the same derivation as the recalculation's
/// <c>IsCreateTaskRow</c>, task 413a-3). (3) The source Action row exists and is readable app-only. Its creator and its stamps are NOT
/// required (coordinator correction, 2026-12-11): source Actions include Actions a person records (FR-07, FR-19: docketed office actions,
/// confirm closures), and the intent key already binds the Task to the Action id it was created for. Anything else, or a column that could
/// not be read, fails (fail closed).</para>
/// <para><b>The seal (task 405h).</b> The check above shows that a row's stamps agree with one another; the seal shows that they are the ones the engine
/// wrote. It is asked first: a row whose seal is missing or different is refused with that reason, and nothing else about it is asked. The seal covers
/// the source Action, so a Task whose Action was deleted (Dataverse empties the lookup) is refused too (<see cref="LostItsAction"/> words it).</para>
/// <para><b>Fold-in (task 413a-4).</b> <see cref="EngineTaskRow"/> owns the predicates: <see cref="IsCreatedBy"/> is
/// <see cref="EngineTaskRow.IsAppCreated"/>, <see cref="MaxRuleVersion"/> is <see cref="EngineTaskRow.MaxRuleVersion"/>, and
/// <see cref="IsCreateTaskIntentOf"/>, <see cref="IsCreateTaskRowOf"/> and <see cref="OwnVersionOf"/> ask
/// <see cref="EngineTaskRow.CreatingVersionOf(VerifiedEngineRow, Guid)"/>. Two differences are kept as named variants, so neither caller's behaviour
/// changed: this path refuses an empty Action id, and it does not require the type code <see cref="EngineTaskRow.IsCreateTaskRowOf"/> asks
/// recalculation for.</para>
/// <para><b>Component justification (CLAUDE.md section 11).</b> (1) Existing: <see cref="EngineEventColumns.IsEngineStamped"/> (the
/// writer-only stamps, which a native write can set) and <c>RunRecorder.IntegrityOf</c> (the run row's writer). (2) Extension: neither ties a
/// Task to its Action; this composes them with the intent key derivation the executor uses. It lives beside
/// <see cref="CompletionActionEnqueuer"/>, its first caller, so the close (<c>ClosureService</c>) and the enqueue ask one rule. (3) Cost of
/// doing nothing: a Task natively re-pointed at another engine Action records and enqueues a completion Action under that Action.</para>
/// </remarks>
internal static class EngineTaskOrigin
{
    /// <summary>The row's creator (Dataverse sets it). The same column <see cref="EngineTaskRow.IsAppCreated"/> reads.</summary>
    internal const string CreatedByColumn = Evaluation.RunRecorder.CreatedByColumn;

    /// <summary>Set when the row was created on behalf of another identity (impersonation): not this application's own create.</summary>
    internal const string CreatedOnBehalfByColumn = Evaluation.RunRecorder.CreatedOnBehalfByColumn;

    /// <summary>The highest rule version the intent key derivation walks down from (<see cref="EngineTaskRow.MaxRuleVersion"/>, the one owner).</summary>
    internal const int MaxRuleVersion = EngineTaskRow.MaxRuleVersion;

    /// <summary>The Task columns <see cref="RefusalAsync"/> reads: the check's own list (task 405h).</summary>
    internal static IReadOnlyList<string> TaskColumns => EngineRowSeal.ReadColumns;

    /// <summary>Why a Task's link to its source Action is not the engine's (a fixed word for the log, never content).</summary>
    internal static class Reasons
    {
        internal const string TaskCreator = "task_creator";
        internal const string TaskIntent = "task_intent";
        internal const string ActionMissing = "action_missing";

        /// <summary>Task 405h: whether <paramref name="reason"/> is the seal's own, and not the origin check's.</summary>
        internal static bool IsSeal(string? reason) => reason is EngineRowSeal.SealMissing or EngineRowSeal.SealMismatch;
    }

    /// <summary>
    /// True when <paramref name="row"/> was created by <paramref name="app"/> itself, never on behalf of anyone, and FOR nobody. Fail closed.
    /// <see cref="EngineTaskRow.IsAppCreated"/> is the one owner of the rule.
    /// </summary>
    /// <remarks>
    /// uac-r2 finding (after the lone-member close): the BFF also creates <c>sprk_event</c> app-only FOR a person (Office quick-create, the
    /// chat create, the child-records POST). Those rows carry the application as <c>createdby</c>, no <c>createdonbehalfby</c>, and the
    /// person in <c>sprk_createdbyperson</c> (<see cref="RecordCreatorPersonColumn"/>; field-secured, written only by the BFF). The engine
    /// creates its Tasks as the system principal with no requester (<c>EngineEventCreator</c>, <c>RecordCreationPrincipal.ForSystem()</c>), so
    /// its rows never carry it. A row that names a person there is a person's own row, however it is stamped.
    /// </remarks>
    internal static bool IsCreatedBy(Entity row, Guid app) => EngineTaskRow.IsAppCreated(row, app);

    /// <summary>
    /// True when <paramref name="intentKey"/> is the CreateTask intent id of (<paramref name="action"/>, <paramref name="ruleKey"/>,
    /// <paramref name="memberKey"/>) for <paramref name="version"/> or an earlier version (see the class remarks). False for an empty Action id,
    /// any blank value, a version outside 1 to <see cref="MaxRuleVersion"/>, or a value the id cannot be computed from
    /// (<see cref="EngineTaskRow.CreatingVersionOf(string, Guid, string, int, string)"/>, plus the empty-Action refusal this path keeps).
    /// </summary>
    internal static bool IsCreateTaskIntentOf(string? intentKey, Guid action, string? ruleKey, int version, string? memberKey) =>
        action != Guid.Empty && EngineTaskRow.CreatingVersionOf(intentKey, action, ruleKey, version, memberKey) is not null;

    /// <summary>
    /// True when <paramref name="task"/>, a verified row, is a Task the executor created under <paramref name="action"/>: with a member key and a
    /// stamped rule version, and an intent key that is a CreateTask intent id of that Action, rule and member (<see cref="IsCreateTaskIntentOf"/>).
    /// The named variant of <see cref="EngineTaskRow.IsCreateTaskRowOf"/> without its type-code requirement (a completion source or a closed
    /// Task is not asked for one; task 413a-4 fold-in kept each caller's behaviour), refusing an empty Action id.
    /// </summary>
    internal static bool IsCreateTaskRowOf(VerifiedEngineRow task, Guid action) => OwnVersionOf(task, action) is not null;

    /// <summary>
    /// The rule version <paramref name="task"/>'s intent key binds: the version, from its stamped one down to 1, whose CreateTask intent id of
    /// (<paramref name="action"/>, rule key, member key) is its intent key (the creating version; a recalculation may stamp a later one). Null
    /// when there is none (the same conditions as <see cref="IsCreateTaskRowOf"/>, which is true exactly when this is not null).
    /// </summary>
    internal static int? OwnVersionOf(VerifiedEngineRow task, Guid action)
    {
        ArgumentNullException.ThrowIfNull(task);
        return action == Guid.Empty ? null : EngineTaskRow.CreatingVersionOf(task, action);
    }

    /// <summary>
    /// Task 405b: true when <paramref name="task"/> names no source Action and its own row bears out that the Action was deleted. The engine names one on
    /// every Task it creates, and the lookup's delete behaviour (RemoveLink) empties it when that Action is deleted. So the row must be the engine's own
    /// in everything else: its stamps, a rule version, a member key and an intent key, created by this application for nobody.
    /// </summary>
    /// <remarks>
    /// <para>The intent key is a hash over the Action's id, so without that id it cannot be checked. It still disproves a deletion: a Task filed
    /// (<c>sprk_regardingevent</c>, which the caller must have read) under the very Action its intent key binds has an Action that exists, and only the
    /// source link is empty. That lookup is a person's column, so it is used for this and never as the source Action.</para>
    /// <para>It only chooses the words of a refusal and grants nothing. The row cannot be verified (its seal covers the link that is gone), so it is read
    /// as it is.</para>
    /// </remarks>
    internal static bool LostItsAction(Entity task, Guid app)
    {
        ArgumentNullException.ThrowIfNull(task);
        if ((task.GetAttributeValue<EntityReference>(EngineEventColumns.SourceAction)?.Id ?? Guid.Empty) != Guid.Empty
            || !EngineEventColumns.IsEngineStamped(task) || !IsCreatedBy(task, app)
            || !int.TryParse(task.GetAttributeValue<string>(EngineEventColumns.RuleVersion), System.Globalization.NumberStyles.None,
                System.Globalization.CultureInfo.InvariantCulture, out var version)
            || version is < 1 or > MaxRuleVersion
            || string.IsNullOrWhiteSpace(task.GetAttributeValue<string>(EngineEventColumns.MemberKey))
            || string.IsNullOrWhiteSpace(task.GetAttributeValue<string>(EngineEventColumns.IntentKey)))
        {
            return false;
        }

        return task.GetAttributeValue<EntityReference>(EngineEventCreator.RegardingEventColumn) is not { } filedUnder
               || !IsCreateTaskIntentOf(task.GetAttributeValue<string>(EngineEventColumns.IntentKey), filedUnder.Id,
                   task.GetAttributeValue<string>(EngineEventColumns.RuleKey), version, task.GetAttributeValue<string>(EngineEventColumns.MemberKey));
    }

    /// <summary>
    /// Null when <paramref name="task"/>'s link to <paramref name="action"/> is the engine's (see the class remarks); otherwise why not
    /// (<see cref="Reasons"/>). The row is verified first (task 405h). <paramref name="app"/> is this application's own identity (<see cref="IGenericEntityService.GetCurrentIdentityIdAsync"/>).
    /// Reads the Action row app-only, for its existence only (a person-recorded Action is a valid source); a fault is thrown (the caller fails
    /// closed).
    /// </summary>
    internal static async Task<string?> RefusalAsync(IGenericEntityService dataverse, Entity task, Guid action, Guid app, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(dataverse);
        ArgumentNullException.ThrowIfNull(task);
        var verdict = EngineRowSeal.Verify(task, app);
        if (verdict.Verified is not { } verified)
        {
            // The two reasons the check shares with this one keep the words they had here.
            return verdict.IsSealReason ? verdict.Reason : IsCreatedBy(task, app) ? Reasons.TaskIntent : Reasons.TaskCreator;
        }

        if (!IsCreateTaskRowOf(verified, action))
            return Reasons.TaskIntent;

        var query = new QueryExpression(EngineEventColumns.Table) { ColumnSet = new ColumnSet($"{EngineEventColumns.Table}id"), TopCount = 1 };
        query.Criteria.AddCondition($"{EngineEventColumns.Table}id", ConditionOperator.Equal, action);
        var exists = (await dataverse.RetrieveMultipleAsync(query, ct).ConfigureAwait(false)).Entities.Count > 0;
        return exists ? null : Reasons.ActionMissing;
    }

    /// <summary>
    /// Task 409b (uac-r2 F2-1: ONE test, applied by the service before it records anyone and by the writer on the read its write is bound to): a held item awaiting a person's confirmation, in the read the write is bound to: Pending, the Confirm gate's Yellow band (a Manual
    /// item is Red: a person does it, it is not confirmed here), open work, and none of the columns a confirmation writes (no Task type, no date).
    /// A status that was not read is not open (fail closed).
    /// </summary>
    internal static bool IsHeldItem(Entity row) =>
        AwaitsAPerson(row)
        && row.GetAttributeValue<OptionSetValue>(EngineEventColumns.ConfidenceBand)?.Value == (int)EngineConfidenceBand.Yellow
        && row.GetAttributeValue<OptionSetValue>(EventStateColumns.StateCode)?.Value == EventStatusCode.StateActive;

    /// <summary>
    /// Task 405n (slice 2e): the Task of <paramref name="plan"/>, the plan of the run a renewal period's item names, that the item is: a Task of the item's rule, at
    /// the version stamped on it, for its member. The item keeps the key and block it was created with when a later release plans it again, so neither is compared
    /// with the plan's; the key must still be the one of this member under <paramref name="action"/> at that version or an earlier one
    /// (<see cref="IsCreateTaskIntentOf"/>). <paramref name="action"/> is the item's own source Action, also when the plan is another Action's of the same right. Null
    /// when the plan holds none.
    /// </summary>
    internal static CreateTaskIntent? RenewalIntentOf(OutcomePlan plan, VerifiedEngineRow own, Guid action)
    {
        ArgumentNullException.ThrowIfNull(plan);
        ArgumentNullException.ThrowIfNull(own);
        return plan.Intents.OfType<CreateTaskIntent>().FirstOrDefault(i =>
            i.EventKind == PlanEventKind.Task
            && string.Equals(i.Rule.RuleKey, own.RuleKey, StringComparison.Ordinal)
            && string.Equals(i.Rule.Version.ToString(System.Globalization.CultureInfo.InvariantCulture), own.RuleVersion, StringComparison.Ordinal)
            && string.Equals(i.MemberKey, own.MemberKey, StringComparison.Ordinal)
            && IsCreateTaskIntentOf(own.IntentKey, action, i.Rule.RuleKey, i.Rule.Version, i.MemberKey));
    }

    /// <summary>
    /// Task 405n (slice 2e): the part of <see cref="IsHeldItem"/> that is the item's own: Pending, open work by its status, and nothing on it that a confirmation
    /// writes. It holds for an item to confirm and an item to do alike, and does not ask whether the row is active: inactive is never read as gone.
    /// </summary>
    internal static bool AwaitsAPerson(Entity row) =>
        row.GetAttributeValue<OptionSetValue>(EngineEventColumns.ConfirmationState)?.Value == (int)EngineConfirmationState.Pending
        && row.GetAttributeValue<OptionSetValue>(EventStateColumns.StatusCode) is { } status && EventStatusCode.IsOpenWork(status.Value)
        && string.IsNullOrWhiteSpace(row.GetAttributeValue<string>(CreateTaskHandler.TypeCodeColumn))
        && row.GetAttributeValue<DateTime?>(EventStateColumns.DueDate) is null
        && row.GetAttributeValue<DateTime?>(EngineEventColumns.FinalDueDate) is null
        && row.GetAttributeValue<DateTime?>(EngineEventColumns.BaseDate) is null;
}
