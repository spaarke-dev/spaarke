using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Query;
using Spaarke.Dataverse;
using Sprk.Bff.Api.Api.ExternalAccess;
using Sprk.Bff.Api.Services.Ai.Nodes;
using Sprk.Bff.Api.Services.Ai.PlaybookRuns;

namespace Sprk.Bff.Api.Services.Ai.DurableWorkflows.Runner;

/// <summary>
/// What <see cref="RunOnBehalfOfResolver"/> decided at a run's start: the <c>systemuser</c> the run may name as
/// <c>sprk_onbehalfofuser</c> (<see langword="null"/>: name nobody) and how far that person may read the run.
/// </summary>
/// <param name="UserId">The eligible person, or <see langword="null"/> when nobody may be named.</param>
/// <param name="Scope">The person's read scope; always <see cref="RunOnBehalfOfScope.Status"/> when <paramref name="UserId"/> is null.</param>
public sealed record RunOnBehalfOfDecision(Guid? UserId, RunOnBehalfOfScope Scope)
{
    /// <summary>Nobody is named; nothing is written.</summary>
    public static RunOnBehalfOfDecision None { get; } = new(null, RunOnBehalfOfScope.Status);
}

/// <summary>
/// The run's subject, as the scope check asks it: the record the run is about (an intake run's request, a generic run's subject record)
/// and every document it covers.
/// </summary>
/// <param name="Record">The subject record, or <see langword="null"/> when the run has none.</param>
/// <param name="DocumentIds">The subject documents (<c>sprk_document</c>); may be empty.</param>
public sealed record RunOnBehalfOfSubject(PlaybookRunRegarding? Record, IReadOnlyList<Guid> DocumentIds);

/// <summary>
/// spaarke-ai-platform-consolidation-r1 task 063f (design <c>notes/task-063-design.md</c> §3.2, overridden by §8 items 2 and 4, §10 item 1;
/// uac-r2's binding of 2026-12-10 in <c>notes/task-062-notes.md</c>): decides, at a run's START, whether a server-recorded principal may be
/// named as the run's <c>sprk_onbehalfofuser</c>, and with which read scope. It writes nothing and assigns nothing: the producer that
/// builds the run record (063g's recorder, 064's scheduler) copies <see cref="RunOnBehalfOfDecision.UserId"/> and
/// <see cref="RunOnBehalfOfDecision.Scope"/> onto it.
/// </summary>
/// <remarks>
/// <para><b>Source.</b> The caller passes a principal its own code path recorded (an intake row's server-stamped <c>sprk_initiatedby</c>, a
/// schedule row's owner read app-only). This type never reads a request, a run argument or <c>sprk_inputcontextjson</c>, and has no
/// parameter a request DTO could fill.</para>
/// <para><b>Who</b> (one bounded, caught app-only read of <c>systemuser</c>):</para>
/// <list type="bullet">
/// <item>a principal that is not a <c>systemuser</c> (a team owner) names nobody;</item>
/// <item>the user must be <see cref="InternalShareEndpoints.ShareEligibility.Eligible"/> under the ONE eligibility rule,
/// <see cref="InternalShareEndpoints.ClassifyEligibility"/>, asked with <c>isExternal: null, rootIsRestricted: false</c> (design §3.2):
/// enabled (an unreadable flag is disabled), a person (access mode Read-Write, Administrative or Read; no application id). An
/// application user, a disabled user, a non-interactive, support or delegated-admin account, or a user that is not there names nobody;</item>
/// <item>a fault or a read past <see cref="CheckBudget"/> names nobody (fail closed).</item>
/// </list>
/// <para><b>Scope</b> (uac-r2 §8 item 2, and its ruling of 2026-12-11: an app-only principal-access check alone is not enough). The
/// BFF's per-person record evaluator, <see cref="NotificationRecipientAccess.CheckReadAsync"/>, is asked AS that user, as it is, over the subject
/// record and every subject document. Its decision is the ruling's three conditions, on each of them:</para>
/// <list type="number">
/// <item>the app-only <c>RetrievePrincipalAccess</c> answer for the user
/// (<c>CallerRecordAccessProbe.GetPrincipalRightsAppOnlyOrUnknownAsync</c>) includes Read;</item>
/// <item>THE No Access decision for the user (<c>SecureShareNoAccessGuard.CheckRecordAndSecureParentsAsync</c>, AsFlagged) is neither
/// Walled nor Unverifiable on any governing root: the request itself, a document's core ancestors (<c>CoreAncestorResolver</c>), and
/// every secure record each is filed under;</item>
/// <item>the user is enabled (K-a: this type's own eligibility read, before any record is asked) and, when flagged external
/// (<c>sprk_isexternal</c>), the external visibility predicate shows the record. That is stricter than "not external on a Restricted
/// record" and only narrows.</item>
/// </list>
/// <para><see cref="RunOnBehalfOfScope.Full"/> needs <see cref="NotificationRecipientDecision.Allowed"/> on every subject. A refusal, an
/// unverifiable answer, a fault, the shared <see cref="CheckBudget"/> passing, or a run with no subject at all, gives
/// <see cref="RunOnBehalfOfScope.Status"/>. No access component is added: the evaluator is reused unchanged.</para>
/// <para><b>Logs</b> of this type carry an outcome code, the run id, a reason code and an error type only: never the user's id, oid or name
/// (ADR-015). The access components it asks log their own answers with ids, as for every other check.</para>
/// </remarks>
public class RunOnBehalfOfResolver
{
    /// <summary>The bound on the eligibility read, and separately on the whole scope check (the same 3 s as the run-row read checks).</summary>
    public static readonly TimeSpan CheckBudget = TimeSpan.FromSeconds(3);

    /// <summary>The <c>systemuser</c> table, the only principal type that can be named.</summary>
    internal const string SystemUserEntity = "systemuser";

    /// <summary>The subject documents' table.</summary>
    internal const string DocumentEntity = "sprk_document";

    /// <summary>Outcome code: nobody is named (with a reason code).</summary>
    internal const string NoneOutcome = "run_on_behalf_of_none";

    /// <summary>Outcome code: the person is named at Status scope (with a reason code).</summary>
    internal const string StatusScopeOutcome = "run_on_behalf_of_status_scope";

    /// <summary>The <c>systemuser</c> columns the eligibility rule reads.</summary>
    internal static readonly string[] EligibilityColumns = ["isdisabled", "accessmode", "applicationid"];

    private readonly IGenericEntityService _dataverse;
    private readonly NotificationRecipientAccess _access;
    private readonly ILogger<RunOnBehalfOfResolver>? _logger;

    /// <param name="dataverse">The app-only Dataverse seam, for the one <c>systemuser</c> read.</param>
    /// <param name="access">The per-person record evaluator, asked as the named user (scoped: one instance per start).</param>
    /// <param name="logger">Outcome codes and reason codes only.</param>
    public RunOnBehalfOfResolver(IGenericEntityService dataverse, NotificationRecipientAccess access, ILogger<RunOnBehalfOfResolver>? logger = null)
    {
        _dataverse = dataverse ?? throw new ArgumentNullException(nameof(dataverse));
        _access = access ?? throw new ArgumentNullException(nameof(access));
        _logger = logger;
    }

    /// <summary>
    /// Decides who the run <paramref name="runId"/> may name as acting on behalf of, and with which scope. Never throws, except for the
    /// caller's own cancellation.
    /// </summary>
    /// <param name="runId">The run, for the logs only.</param>
    /// <param name="principal">The server-recorded principal (a <c>systemuser</c> or a team), or <see langword="null"/> for none.</param>
    /// <param name="subject">The run's subject record and documents.</param>
    /// <param name="cancellationToken">The caller's cancellation.</param>
    public async Task<RunOnBehalfOfDecision> ResolveAsync(
        Guid runId, EntityReference? principal, RunOnBehalfOfSubject subject, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(subject);

        if (principal is null || principal.Id == Guid.Empty)
        {
            return RunOnBehalfOfDecision.None;
        }

        if (!string.Equals(principal.LogicalName, SystemUserEntity, StringComparison.OrdinalIgnoreCase))
        {
            // A team (or any other owner type) is not a person: nothing is written.
            LogNone(runId, "not_a_systemuser", errorType: null);
            return RunOnBehalfOfDecision.None;
        }

        var eligibility = await ReadEligibilityAsync(runId, principal.Id, cancellationToken).ConfigureAwait(false);
        if (eligibility != InternalShareEndpoints.ShareEligibility.Eligible)
        {
            return RunOnBehalfOfDecision.None;
        }

        var scope = await DecideScopeAsync(runId, principal.Id, subject, cancellationToken).ConfigureAwait(false);
        return new RunOnBehalfOfDecision(principal.Id, scope);
    }

    /// <summary>
    /// The one eligibility rule over one bounded, caught <c>systemuser</c> read. <see langword="null"/> when the user cannot be read (not
    /// there, a fault, the budget): nobody is named.
    /// </summary>
    private async Task<InternalShareEndpoints.ShareEligibility?> ReadEligibilityAsync(Guid runId, Guid userId, CancellationToken cancellationToken)
    {
        using var bound = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        bound.CancelAfter(CheckBudget);
        try
        {
            if (await ClassifyPersonAsync(_dataverse, userId, bound.Token)
                .WaitAsync(CheckBudget, cancellationToken).ConfigureAwait(false) is not { } eligibility)
            {
                LogNone(runId, "user_not_found", errorType: null);
                return null;
            }

            if (eligibility != InternalShareEndpoints.ShareEligibility.Eligible)
            {
                LogNone(runId, "ineligible_" + eligibility.ToString().ToLowerInvariant(), errorType: null);
            }

            return eligibility;
        }
        catch (Exception ex) when (!cancellationToken.IsCancellationRequested)
        {
            LogNone(runId, "user_read_failed", ex.GetType().Name);
            return null;
        }
    }

    /// <summary>
    /// The one eligibility rule (the type remarks, "Who") over one app-only <c>systemuser</c> read; <see langword="null"/> when there is no such
    /// user. Also asked by <see cref="DurableRunAccessCheck"/>. Unbounded: a fault is the caller's, and so is the time limit.
    /// </summary>
    /// <exception cref="InvalidOperationException">The read gave no answer, which is not the same as no such user.</exception>
    internal static async Task<InternalShareEndpoints.ShareEligibility?> ClassifyPersonAsync(
        IGenericEntityService dataverse, Guid userId, CancellationToken cancellationToken)
    {
        var query = new QueryExpression(SystemUserEntity)
        {
            ColumnSet = new ColumnSet(EligibilityColumns),
            TopCount = 1,
        };
        query.Criteria.AddCondition("systemuserid", ConditionOperator.Equal, userId);

        var rows = await dataverse.RetrieveMultipleAsync(query, cancellationToken).ConfigureAwait(false);
        var found = rows?.Entities ?? throw new InvalidOperationException("The systemuser read gave no answer.");
        return found.FirstOrDefault() is not { } user
            ? null
            : InternalShareEndpoints.ClassifyEligibility(
                user.GetAttributeValue<bool?>("isdisabled"),
                user.GetAttributeValue<OptionSetValue>("accessmode")?.Value,
                user.GetAttributeValue<Guid?>("applicationid") is { } applicationId && applicationId != Guid.Empty ? applicationId : null,
                isExternal: null,
                rootIsRestricted: false);
    }

    /// <summary>
    /// Full only when the evaluator, as <paramref name="userId"/>, allows the subject record and every subject document, all within one
    /// shared <see cref="CheckBudget"/>. Stops at the first answer that is not Allowed.
    /// </summary>
    private async Task<RunOnBehalfOfScope> DecideScopeAsync(
        Guid runId, Guid userId, RunOnBehalfOfSubject subject, CancellationToken cancellationToken)
    {
        var targets = new List<(string Table, Guid Id)>();
        if (subject.Record is { } record && record.RecordId != Guid.Empty && !string.IsNullOrWhiteSpace(record.EntityLogicalName))
        {
            targets.Add((record.EntityLogicalName.Trim().ToLowerInvariant(), record.RecordId));
        }

        foreach (var documentId in subject.DocumentIds ?? [])
        {
            if (documentId != Guid.Empty && !targets.Contains((DocumentEntity, documentId)))
            {
                targets.Add((DocumentEntity, documentId));
            }
        }

        if (targets.Count == 0)
        {
            // Nothing to read means nothing proven: status only.
            LogStatus(runId, "no_subject", errorType: null);
            return RunOnBehalfOfScope.Status;
        }

        using var bound = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        bound.CancelAfter(CheckBudget);
        try
        {
            var allowed = await AllAllowedAsync(runId, userId, targets, bound.Token)
                .WaitAsync(CheckBudget, cancellationToken).ConfigureAwait(false);
            return allowed ? RunOnBehalfOfScope.Full : RunOnBehalfOfScope.Status;
        }
        catch (Exception ex) when (!cancellationToken.IsCancellationRequested)
        {
            LogStatus(runId, "scope_check_failed", ex.GetType().Name);
            return RunOnBehalfOfScope.Status;
        }
    }

    private async Task<bool> AllAllowedAsync(Guid runId, Guid userId, List<(string Table, Guid Id)> targets, CancellationToken token)
    {
        foreach (var (table, id) in targets)
        {
            var (decision, reason) = await _access.CheckReadAsync(userId, table, id, token).ConfigureAwait(false);
            if (decision != NotificationRecipientDecision.Allowed)
            {
                LogStatus(runId, (decision == NotificationRecipientDecision.Refused ? "subject_refused:" : "subject_unverified:") + reason, errorType: null);
                return false;
            }
        }

        return true;
    }

    private void LogNone(Guid runId, string reason, string? errorType) =>
        _logger?.LogInformation(
            "Run on-behalf-of: nobody is named - Outcome: {Outcome}, RunId: {RunId}, Reason: {Reason}, ErrorType: {ErrorType}",
            NoneOutcome, runId, reason, errorType);

    private void LogStatus(Guid runId, string reason, string? errorType) =>
        _logger?.LogInformation(
            "Run on-behalf-of: status scope - Outcome: {Outcome}, RunId: {RunId}, Reason: {Reason}, ErrorType: {ErrorType}",
            StatusScopeOutcome, runId, reason, errorType);
}
