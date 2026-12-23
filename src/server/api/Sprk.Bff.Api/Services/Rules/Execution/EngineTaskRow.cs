using Microsoft.Xrm.Sdk;
using Spaarke.Dataverse;

namespace Sprk.Bff.Api.Services.Rules.Execution;

/// <summary>
/// What recalculation may treat as a plan's Task (spaarke-rules-engine-r1 task 413a-3; uac-r2 pass 1 F1-1 and the K3 ruling): the read-only
/// predicates compute's selection and the engine writer's re-read (<see cref="EngineEventUpdate.RequireOpenWork"/>,
/// <see cref="EngineEventUpdate.ExpectedMatch"/>) both ask, defined once here so the two cannot drift apart. Not a write route: it reads
/// a row already read and writes nothing (<c>EngineEventWriterCallerGuardTests</c> guards the routes).
/// </summary>
/// <remarks>
/// <para><b>Component justification (CLAUDE.md section 11).</b> (1) Existing: <c>RecalculationService.IsMovable</c> and <c>IsCreateTaskRow</c>
/// (private, compute only), <c>RunRecorder.IntegrityOf</c> (the run row's writer check), <see cref="ClaimOnlyRow"/> (the same idiom for the
/// claim-only shape). (2) Extension: the writer must ask the same rules in its row-versioned read, and recalculation may not call the writer
/// type (the C1 caller guard), so the private predicates move here unchanged. (3) Cost of doing nothing: apply and rollback would move a Task
/// that was completed, re-pointed or person-created since compute (uac-r2 F1-1, F1-2 and the K3 ruling).</para>
/// </remarks>
internal static class EngineTaskRow
{
    /// <summary>
    /// A Task that is open work and not awaiting a person's confirmation: the only kind recalculation moves (task 413a-3, compute's movable
    /// check, and apply's and rollback's <see cref="EngineEventUpdate.RequireOpenWork"/>: one rule). Open work is
    /// <see cref="EventStatusCode.IsOpenWork"/> (THE definition: Draft, Open, On Hold, Reassigned) with statecode Active; Completed and Closed
    /// are Active but finished. A status that was not read is not open work (fail closed).
    /// </summary>
    internal static bool IsOpenWork(Entity row)
    {
        ArgumentNullException.ThrowIfNull(row);
        return row.GetAttributeValue<OptionSetValue>(EventStateColumns.StateCode)?.Value == EventStatusCode.StateActive
               && row.GetAttributeValue<OptionSetValue>(EventStateColumns.StatusCode) is { } status && EventStatusCode.IsOpenWork(status.Value)
               && row.GetAttributeValue<OptionSetValue>(EngineEventColumns.ConfirmationState)?.Value != (int)EngineConfirmationState.Pending;
    }

    /// <summary>
    /// uac-r2 K3 ruling (413a-3): whether <paramref name="row"/> was created by this application (<paramref name="app"/>, its own systemuser) for
    /// nobody: not on anyone's behalf (the creator half of <c>RunRecorder.IntegrityOf</c>) and not FOR a person. The BFF creates
    /// <c>sprk_event</c> app-only for people too (Office quick-create, the chat create, the child-records POST), with <c>createdby</c> the app and
    /// an empty <c>createdonbehalfby</c>; those rows carry the person in <see cref="RecordCreatorPersonColumn.LogicalName"/>, which is
    /// field-secured and written only by the BFF (uac-r2 pass 2 F1). <c>createdby</c> cannot be patched, while the engine stamp columns are
    /// writer-only on BFF paths only, so a stamped row a person created, or one the BFF created for a person, is not an engine row. A row read
    /// without these columns fails closed only for <c>createdby</c>; callers read all three (<see cref="CreatorColumns"/>).
    /// </summary>
    internal static bool IsAppCreated(Entity row, Guid app)
    {
        ArgumentNullException.ThrowIfNull(row);
        return app != Guid.Empty
               && row.GetAttributeValue<EntityReference>(Evaluation.RunRecorder.CreatedByColumn)?.Id == app
               && row.GetAttributeValue<EntityReference>(Evaluation.RunRecorder.CreatedOnBehalfByColumn) is null
               && row.GetAttributeValue<EntityReference>(RecordCreatorPersonColumn.LogicalName) is null;
    }

    /// <summary>The columns <see cref="IsAppCreated"/> reads; every read it is asked of selects all of them.</summary>
    internal static readonly string[] CreatorColumns =
        [Evaluation.RunRecorder.CreatedByColumn, Evaluation.RunRecorder.CreatedOnBehalfByColumn, RecordCreatorPersonColumn.LogicalName];

    /// <summary>
    /// A row recalculation may treat as a plan's Task of <paramref name="actionId"/> (task 413a-3; uac-r2 K3 ruling): an engine Task with a member
    /// key whose <c>sprk_intentkey</c> (the alternate key set at create) is the CreateTask intent id the engine derives for this Action, its rule
    /// key and member key, for some rule version from 1 up to its stamped one (the key is the creating version's and never rewritten; rule
    /// versions only grow; capped at <see cref="MaxRuleVersion"/>): <see cref="CreatingVersionOf(Entity, Guid)"/> is not null. A Task re-pointed
    /// at the Action through <c>sprk_sourceaction</c> keeps the key of the Action that created it, so it is not one. It must carry a type code too
    /// (every plan Task has one, <c>PlanIntent.TypeCode</c> is required): a D7 claim-only row carries the same CreateTask intent key with no type
    /// code and no member key, so a member key added to it natively does not make it a Task (uac-r2 pass 2; the type code is not field-secured
    /// either, so this narrows, not closes, until the stamp field security ships). Compute's selection and apply's and rollback's re-read both ask
    /// this. The completion and close paths ask the same row check without the type code (<c>EngineTaskOrigin.IsCreateTaskRowOf</c>, which also
    /// refuses an empty Action id).
    /// </summary>
    internal static bool IsCreateTaskRowOf(Entity row, Guid actionId)
    {
        ArgumentNullException.ThrowIfNull(row);
        return !string.IsNullOrWhiteSpace(row.GetAttributeValue<string>(Outcomes.Events.CreateTaskHandler.TypeCodeColumn))
               && CreatingVersionOf(row, actionId) is not null;
    }

    /// <summary>
    /// The rule version <paramref name="row"/>'s intent key binds under <paramref name="actionId"/> (task 413a-4 fold-in: the one owner of the
    /// derivation <see cref="IsCreateTaskRowOf"/>, <c>EngineTaskOrigin.IsCreateTaskRowOf</c> and <c>EngineTaskOrigin.OwnVersionOf</c> ask): an
    /// engine-stamped row (<see cref="EngineEventColumns.IsEngineStamped"/>) whose stamped rule version parses (digits only, invariant) and
    /// whose intent key is the CreateTask intent id of (Action, its rule key, its member key) for that version or an earlier one
    /// (<see cref="CreatingVersionOf(string, Guid, string, int, string)"/>). Null otherwise. No type code is asked here.
    /// </summary>
    internal static int? CreatingVersionOf(Entity row, Guid actionId) => CreatingVersionOf(row, actionId, Spaarke.Rules.Plans.IntentKind.CreateTask);

    /// <summary>
    /// <see cref="CreatingVersionOf(Entity, Guid)"/> for a row another kind of intent created: task 405b asks it of a renewal period's claim row, whose
    /// key is the <see cref="Spaarke.Rules.Plans.IntentKind.RaiseRenewal"/> intent id. The kind is part of the key, so a Task's key never passes for a claim's.
    /// </summary>
    internal static int? CreatingVersionOf(Entity row, Guid actionId, Spaarke.Rules.Plans.IntentKind kind)
    {
        ArgumentNullException.ThrowIfNull(row);
        if (!EngineEventColumns.IsEngineStamped(row)
            || !int.TryParse(row.GetAttributeValue<string>(EngineEventColumns.RuleVersion), System.Globalization.NumberStyles.None,
                System.Globalization.CultureInfo.InvariantCulture, out var version))
        {
            return null;
        }

        return CreatingVersionOf(
            row.GetAttributeValue<string>(EngineEventColumns.IntentKey), actionId, row.GetAttributeValue<string>(EngineEventColumns.RuleKey), version,
            row.GetAttributeValue<string>(EngineEventColumns.MemberKey), kind);
    }

    /// <summary>
    /// The version, from <paramref name="version"/> down to 1, whose CreateTask intent id of (<paramref name="actionId"/>,
    /// <paramref name="ruleKey"/>, <paramref name="memberKey"/>) is <paramref name="intentKey"/>; null for any blank value, a version outside 1
    /// to <see cref="MaxRuleVersion"/>, a value the id cannot be computed from, or no match. An empty Action id is NOT refused here (the
    /// recalculation callers never pass one); <c>EngineTaskOrigin</c> refuses it before asking.
    /// </summary>
    internal static int? CreatingVersionOf(string? intentKey, Guid actionId, string? ruleKey, int version, string? memberKey) =>
        CreatingVersionOf(intentKey, actionId, ruleKey, version, memberKey, Spaarke.Rules.Plans.IntentKind.CreateTask);

    private static int? CreatingVersionOf(
        string? intentKey, Guid actionId, string? ruleKey, int version, string? memberKey, Spaarke.Rules.Plans.IntentKind kind)
    {
        if (string.IsNullOrWhiteSpace(intentKey) || string.IsNullOrWhiteSpace(ruleKey) || string.IsNullOrWhiteSpace(memberKey)
            || version < 1 || version > MaxRuleVersion)
        {
            return null;
        }

        try
        {
            var action = actionId.ToString("D", System.Globalization.CultureInfo.InvariantCulture);
            for (var v = version; v >= 1; v--)
            {
                if (string.Equals(intentKey,
                        Spaarke.Rules.Plans.IntentId.Compute(action, ruleKey, v, kind, memberKey), StringComparison.Ordinal))
                {
                    return v;
                }
            }

            return null;
        }
        catch (ArgumentException)
        {
            return null;
        }
    }

    /// <summary>
    /// Task 405c (uac-r2 ruling): whether <paramref name="row"/> is a renewal period's do-not-pay record Task, whatever its status says now. It is
    /// created closed; a person can reopen it natively, and an open one is still a record, never a live renewal deadline, so the miss sweep and
    /// recalculation leave it alone. Asked of the member key its intent key binds (<see cref="CreatingVersionOf(Entity, Guid)"/> under
    /// <paramref name="actionId"/>, its source Action), never of <c>sprk_memberkey</c> alone: a <c>/due</c> Task given this member key natively no
    /// longer matches its intent key, so it is not excused. No Action, or a column that was not read, answers <see langword="false"/> (the row is
    /// treated as a live Task).
    /// </summary>
    internal static bool IsDoNotPayRecord(Entity row, Guid? actionId)
    {
        ArgumentNullException.ThrowIfNull(row);
        return Spaarke.Rules.Evaluation.Cycles.CycleMemberKeys.IsDoNotPayRecord(row.GetAttributeValue<string>(EngineEventColumns.MemberKey))
               && actionId is { } action && action != Guid.Empty
               && CreatingVersionOf(row, action) is not null;
    }

    /// <summary>The highest stamped rule version <see cref="CreatingVersionOf(string, Guid, string, int, string)"/> walks back from (a bound on the per-row hashing, never reached by real content).</summary>
    internal const int MaxRuleVersion = 1000;
}
