using System.Globalization;
using Microsoft.Extensions.Logging;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Query;
using Spaarke.Dataverse;
using Sprk.Bff.Api.Telemetry;

namespace Sprk.Bff.Api.Services.Signals;

/// <summary>What a bulk system closure did (task 033).</summary>
/// <param name="Closed">Signals closed.</param>
/// <param name="ChangedSinceRead">Signals NOT closed because a person resolved them after they were read (row-version check).</param>
/// <param name="Failed">Signals whose close threw; the writer already logged and metered each one.</param>
/// <param name="PolicyFailures">Policies whose Signals could not be read or closed at all.</param>
/// <param name="AccessDenied">The part of <paramref name="Failed"/> that is a Dataverse privilege refusal
/// (<see cref="SignalWriter.IsDeterministicPrivilegeRefusal"/>): a retry is refused the same way, so a trigger does not redeliver on it.</param>
/// <remarks>
/// <b>Callers MUST check <see cref="IsComplete"/>.</b> A caller that reads only <see cref="Closed"/> reports "closed" while
/// Signals stay open (a failed close is counted here, not thrown, so one bad row cannot strand the rest).
/// </remarks>
public sealed record SignalClosureOutcome(int Closed, int ChangedSinceRead, int Failed, int PolicyFailures = 0, int AccessDenied = 0)
{
    public static SignalClosureOutcome None { get; } = new(0, 0, 0);

    /// <summary>True only when every targeted Signal was closed: nothing failed and no Signal was skipped because a person
    /// resolved it after it was read (benign, but the caller should re-run to confirm: the re-run finds it Resolved and is
    /// then complete).</summary>
    public bool IsComplete => Failed == 0 && ChangedSinceRead == 0 && PolicyFailures == 0;

    public SignalClosureOutcome Plus(SignalClosureOutcome other) =>
        new(Closed + other.Closed, ChangedSinceRead + other.ChangedSinceRead, Failed + other.Failed, PolicyFailures + other.PolicyFailures,
            AccessDenied + other.AccessDenied);
}

/// <summary>
/// The system closures that are not "the condition stopped holding" (task 033; spec FR-16, D-13, D-14, D-22, D-32): a Signal
/// citing a superseded policy version closes <c>Superseded</c>; a Signal of a policy that is Off (<c>sprk_enabled = No</c>) or
/// Retired closes <c>PolicyRetired</c>, and so does an open Signal of a policy that was deleted (task 102b fix round 3,
/// <see cref="CloseSignalsOfDeletedPoliciesAsync"/>). ConditionCleared (including a communication that simply aged out of the window) is
/// the job's own "not a hit" rule in <see cref="SignalEpisodePlanner"/>.
/// </summary>
/// <remarks>
/// <para><b>No Decision Record, no human.</b> Every close goes through <see cref="SignalWriter.CloseAsync"/>, which writes status,
/// resolution type, <c>sprk_resolvedon</c> and <c>sprk_lastevaluated</c> and nothing else: <c>sprk_decisionrecord</c> and
/// <c>sprk_resolvedby</c> stay null, and <c>sprk_suppresseduntil</c> is never set, so an auto-closure is never a dismissal and
/// never counts toward suppression (grain (policy, core record) or (policy, item), D-34/D-36/D-39). It also never touches
/// the Signal's policy, subject, core record, dedupe key or episode, so task 031 can find a <c>PolicyRetired</c> or
/// <c>Superseded</c> episode and re-raise from it (D-32). A Signal already Resolved is never read as open here, so no
/// closure path changes it. (Task 153, D-145b: only the job's Do-lane ConditionCleared closure is recorded, by the job after the
/// close; the closures here stay record-free.)</para>
/// <para><b>Callable.</b> <see cref="ClosePolicyRetiredNowAsync"/> is for task 100 (Retire closes immediately). Task 101
/// (publish) calls <see cref="SignalReevaluationJob.ReevaluatePolicyAsync"/> instead, which supersedes AND raises the new
/// episode in one pass (there is deliberately no close-only supersede: it would drop still-true items off the worklist until
/// the nightly run). The nightly job runs the same code, so the immediate and next-pass closures cannot disagree.</para>
/// <para><b>Superseded rule.</b> A Signal is superseded when the version it cites is not the policy's
/// <c>sprk_currentversion</c>. Publishing stamps the old version's <c>sprk_inforceto</c> and moves the pointer together (D-14), so a
/// cited version that is not current always has it set. A CURRENT version whose <c>sprk_inforceto</c> has passed has no
/// successor to re-raise under; the job refuses to evaluate such a policy (a failed run, nothing closed) rather than close
/// its Signals and reopen them on the same version every night.</para>
/// <para>§11: <i>Existing</i> — <see cref="SignalWriter.CloseAsync"/> closes one Signal; the job decides ConditionCleared only.
/// <i>Extension</i> — no existing component reads Signals by policy or state across the Off/Retire/publish triggers; the
/// writer and job are reused, not extended with admin-triggered callers. <i>Cost of doing nothing</i> — tasks 100 and 101
/// cannot close Signals immediately, and an Off or superseded policy's Signals stay Open in the worklist.</para>
/// <para>Not sealed (ebilling-r1 task 081): <see cref="SelectOpenSignalsOfPolicyAsync"/> and <see cref="ClosePolicySignalsRetiredAsync"/> are
/// virtual so the Procedure retire tests can run the real selection and observe the close without a full Signal writer; task 089e makes
/// <see cref="SupersedeInPassAsync"/> and <see cref="SelectOpenSignalsOfPolicyOnSubjectsAsync"/> virtual for the same reason (the record-rule
/// change selects and closes the base rule's findings through them). No other member is
/// overridable and nothing in production derives from it (enforced by <c>SignalClosureServiceDerivationGuardTests</c>).</para>
/// </remarks>
public class SignalClosureService
{
    private readonly SignalWriter _writer;
    private readonly IGenericEntityService _entities;
    private readonly TimeProvider _timeProvider;
    private readonly ILogger<SignalClosureService> _logger;

    public SignalClosureService(
        SignalWriter writer, IGenericEntityService entities, TimeProvider timeProvider, ILogger<SignalClosureService> logger)
    {
        _writer = writer ?? throw new ArgumentNullException(nameof(writer));
        _entities = entities ?? throw new ArgumentNullException(nameof(entities));
        _timeProvider = timeProvider ?? throw new ArgumentNullException(nameof(timeProvider));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
    }

    /// <summary>
    /// Task 100 (Retire): closes every open Signal of the policy as <c>PolicyRetired</c> now. The caller has already retired
    /// the policy (<c>statuscode</c> Retired + <c>sprk_retiredreason</c>); this method does not check, because the admin route
    /// that calls it owns that authorization. Calling it on a live policy only closes Signals the next pass re-raises.
    /// </summary>
    public async Task<SignalClosureOutcome> ClosePolicyRetiredNowAsync(Guid policyId, CancellationToken ct = default)
    {
        if (policyId == Guid.Empty) throw new ArgumentException("policyId must not be Guid.Empty.", nameof(policyId));
        var policy = await _entities.RetrieveAsync("sprk_policy", policyId, new[] { "sprk_policycode" }, ct).ConfigureAwait(false);
        var code = policy.GetAttributeValue<string>("sprk_policycode") ?? string.Empty;
        // No billing subject: this close serves every domain, and sprk_signal has the invoice columns only where ebilling is deployed.
        return (await ClosePolicySignalsRetiredAsync(policyId, code, withBillingSubject: false, ct).ConfigureAwait(false)).Outcome;
    }

    /// <summary>
    /// ebilling-r1 task 081 (model 3.1 I-P5, 15 answer 2): closes every open Signal of a policy that is now Off as <c>PolicyRetired</c>, exactly as
    /// <see cref="ClosePolicyRetiredNowAsync"/> and the job's sweep (<see cref="ClosePoliciesNotInForceAsync"/>) do — the same selection
    /// (<see cref="SelectOpenSignalsOfPolicyAsync"/>) and the same close — and returns the Signals it closed, with their regarding invoice and
    /// line, so a caller can count what the close reached as ITS caller may see it (the Procedure retire result). The caller has already
    /// switched the policy Off; this method does not check. A selection fault throws (nothing was closed); a per-Signal fault is counted in
    /// the outcome, as everywhere else here.
    /// </summary>
    /// <param name="withBillingSubject">True only for the Procedure retire, which reads the closed Signals' invoice subjects back; see
    /// <see cref="SelectOpenSignalsOfPolicyAsync"/>.</param>
    internal virtual async Task<PolicySignalClosure> ClosePolicySignalsRetiredAsync(
        Guid policyId, string policyCode, bool withBillingSubject, CancellationToken ct)
    {
        if (policyId == Guid.Empty) throw new ArgumentException("policyId must not be Guid.Empty.", nameof(policyId));
        var open = await SelectOpenSignalsOfPolicyAsync(policyId, withBillingSubject, ct).ConfigureAwait(false);
        var closedIds = new HashSet<Guid>();
        var outcome = await CloseAsync(policyCode, open.Select(s => s.Signal).ToList(), SignalWriter.ResolutionPolicyRetired, ct, closedIds)
            .ConfigureAwait(false);
        return new PolicySignalClosure(outcome, open.Where(s => closedIds.Contains(s.Signal.Id)).ToList());
    }

    /// <summary>
    /// The job's in-pass supersede: closes the open Signals in <paramref name="existing"/> that cite a version other than
    /// <paramref name="currentVersionId"/> and returns the list with each closed Signal shown as Resolved/Superseded, so the same
    /// pass's planner re-raises the subjects the current version still holds.
    /// </summary>
    /// <remarks>ebilling-r1 task 089e (owner option (b), 2026-11-04): also the close a record-level rule change runs after its commit, over the
    /// base rule's open Signals on that record's In Review invoices (chosen by <see cref="SelectOpenSignalsOfPolicyOnSubjectsAsync"/>), with
    /// every one of them outside the base rule's scope now. That caller passes the record rule's version as <paramref name="currentVersionId"/>,
    /// but with <paramref name="outsideScope"/> true for all it decides nothing, and the close records no successor version on the Signal (the
    /// writer stores the resolution only). Virtual only so that caller's tests can observe the close without a full Signal writer.</remarks>
    /// <param name="outsideScope">Task 102b (fix round 1, uac-r2 F2): for a policy limited to one matter, the Signals outside that scope.
    /// An open one closes <c>Superseded</c> as well, whatever version it cites (the current one, when the scope changed without a
    /// publish, or none): the policy's scope supersedes it. Null for an unscoped policy (only the version rule applies).</param>
    internal virtual async Task<(IReadOnlyList<ExistingSignal> Existing, SignalClosureOutcome Outcome, IReadOnlySet<Guid> NotClosed)> SupersedeInPassAsync(
        string policyCode, Guid currentVersionId, IReadOnlyList<ExistingSignal> existing, CancellationToken ct,
        Func<ExistingSignal, bool>? outsideScope = null)
    {
        var superseded = existing
            .Where(s => IsSuperseded(s, currentVersionId) || (outsideScope is not null && s.IsOpen && outsideScope(s)))
            .ToList();
        if (superseded.Count == 0) return (existing, SignalClosureOutcome.None, new HashSet<Guid>());

        var closedIds = new HashSet<Guid>();
        var outcome = await CloseAsync(policyCode, superseded, SignalWriter.ResolutionSuperseded, ct, closedIds).ConfigureAwait(false);
        var now = _timeProvider.GetUtcNow().UtcDateTime;
        var updated = existing
            .Select(s => closedIds.Contains(s.Id)
                ? s with { Status = SignalWriter.SignalStatusResolved, Resolution = SignalWriter.ResolutionSuperseded, ResolvedOn = now }
                : s)
            .ToList();
        // Targeted but not closed (changed since read, or the close failed): the planner must leave them alone this pass, or it
        // would retry the same stale row and count the same Signal twice. The next pass re-reads them.
        return (updated, outcome, superseded.Where(s => !closedIds.Contains(s.Id)).Select(s => s.Id).ToHashSet());
    }

    /// <summary>
    /// Data-onboarding task 041: closes the open Signals in <paramref name="existing"/> whose subject is in <paramref name="subjects"/> (a
    /// record that is not monitored, or a migrated history event) as <c>Baselined</c>, without a Decision Record, and returns the list with
    /// each of them shown as closed. Asked before <see cref="SupersedeInPassAsync"/>, so whether a new version was published first makes no
    /// difference.
    /// </summary>
    /// <param name="dueDates">The current date of each subject whose Signal carries one and is raised again by a changed one (the Do lane): the
    /// close writes it, or empties the column when it is null, so the condition is compared with the date it was closed on.</param>
    internal async Task<(IReadOnlyList<ExistingSignal> Existing, SignalClosureOutcome Outcome, IReadOnlySet<Guid> NotClosed)> BaselineInPassAsync(
        string policyCode, IReadOnlySet<(string, Guid)> subjects, IReadOnlyDictionary<(string, Guid), DateTime?> dueDates,
        IReadOnlyList<ExistingSignal> existing, CancellationToken ct)
    {
        var open = existing.Where(s => s.IsOpen && subjects.Contains((s.SubjectEntity, s.SubjectId))).ToList();
        if (open.Count == 0) return (existing, SignalClosureOutcome.None, new HashSet<Guid>());

        var closedIds = new HashSet<Guid>();
        var outcome = await CloseAsync(policyCode, open, SignalWriter.ResolutionBaselined, ct, closedIds, dueDates).ConfigureAwait(false);
        var now = _timeProvider.GetUtcNow().UtcDateTime;
        var updated = existing
            .Select(s => closedIds.Contains(s.Id)
                ? s with
                {
                    Status = SignalWriter.SignalStatusResolved,
                    Resolution = SignalWriter.ResolutionBaselined,
                    ResolvedOn = now,
                    LastEvaluated = now,
                    DueDate = dueDates.TryGetValue((s.SubjectEntity, s.SubjectId), out var due) ? due : s.DueDate,
                }
                : s)
            .ToList();
        return (updated, outcome, open.Where(s => !closedIds.Contains(s.Id)).Select(s => s.Id).ToHashSet());
    }

    /// <summary>
    /// The job's Off/Retired step: for every policy that is Off (<c>sprk_enabled = No</c>) or Inactive (Retired), closes its open
    /// Signals as <c>PolicyRetired</c>. Idempotent: a policy with no open Signal writes nothing (D-61). The Signals keep their
    /// policy, subject and episode, so switching an Ontology policy On again re-raises from them (D-32). A Billing-domain policy closes
    /// the same way (D-170, owner 2026-10-19) but is never re-raised.
    /// </summary>
    /// <remarks>
    /// <para><b>Complete or reported (D-78; #2982, DI-162).</b> The policies are read in id-cursor pages (<see cref="ReadPoliciesNotInForceAsync"/>),
    /// so a catalogue past one Dataverse page is closed in full. A read that faults or runs past <paramref name="maxPages"/> pages is not a
    /// silent partial success: the policies read before it ARE closed (a retry only has the rest to do), and the outcome carries one
    /// <see cref="SignalClosureOutcome.PolicyFailures"/>, so <see cref="SignalClosureOutcome.IsComplete"/> is false and the job fails the run
    /// (<c>policyFailures</c> in its result), as for any other policy it could not read.</para>
    /// <para><b>Only the policies with an open Signal are selected (#3014, DI-164, task 209).</b> One paged read of the open Signals whose
    /// policy is not in force (<see cref="ReadPoliciesWithOpenSignalsAsync"/>) names those policies; the per-policy selection
    /// (<see cref="SelectOpenSignalsOfPolicyAsync"/>) and close then run for those only, so the Signal reads grow with the policies that still
    /// have open Signals, not with every Off or Retired policy (ebilling switches record rules Off on every core-record delete). A policy
    /// that read names no open Signal for has nothing to close: the per-policy selection would return no row. Which Signals close, and
    /// how, is unchanged: a policy is closed only when the policy read returned it (D-170's set, as before), and its Signals are selected
    /// and closed exactly as before. That read is bounded and reported the same way: a fault, or <paramref name="maxPages"/> pages with
    /// more to come, adds one <see cref="SignalClosureOutcome.PolicyFailures"/> (the run fails), and the policies it did name are still
    /// closed.</para>
    /// </remarks>
    /// <param name="pageSize">Policies per read; a test lowers it. Production uses <see cref="NotInForcePageSize"/>.</param>
    /// <param name="maxPages">Pages per condition before the policy read is reported truncated, and pages of the open-Signal read; a test
    /// lowers it.</param>
    internal async Task<SignalClosureOutcome> ClosePoliciesNotInForceAsync(
        CancellationToken ct, int pageSize = NotInForcePageSize, int maxPages = SignalEvaluator.MaxPages)
    {
        // D-170: the Off/Retired CLOSE reads Billing policies too (their open Signals close PolicyRetired). Re-enabling a Billing policy
        // re-raises nothing, unlike an Ontology policy (D-32): Billing has no evaluator, so nothing ever re-raises its Signals.
        var read = await ReadPoliciesNotInForceAsync(includeBilling: true, pageSize, maxPages, ct).ConfigureAwait(false);

        // Task 209 (#3014): which of them still have an open Signal. No policy read: nothing to look for.
        var withOpen = read.Policies.Count == 0
            ? new PoliciesWithOpenSignals(new HashSet<Guid>(), 0, true)
            : await ReadPoliciesWithOpenSignalsAsync(maxPages, ct).ConfigureAwait(false);

        var total = SignalClosureOutcome.None;
        foreach (var (policyId, code) in read.Policies)
        {
            ct.ThrowIfCancellationRequested();
            if (!withOpen.PolicyIds.Contains(policyId)) continue; // no open Signal: the selection below would return no row
            try
            {
                // No billing subject: the sweep reads every domain's policies (Ontology included), and sprk_signal has the invoice columns
                // only where ebilling is deployed; selecting them elsewhere fails every per-policy read (ontology review F1, 2026-10-22).
                var open = await SelectOpenSignalsOfPolicyAsync(policyId, withBillingSubject: false, ct).ConfigureAwait(false);
                total = total.Plus(await CloseAsync(code, open.Select(s => s.Signal).ToList(), SignalWriter.ResolutionPolicyRetired, ct)
                    .ConfigureAwait(false));
            }
            catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
            {
                total = total with { PolicyFailures = total.PolicyFailures + 1 };
                _logger.LogError(OntologyWriterEvents.EvaluatorPolicyFailed,
                    "Policy {PolicyCode} is not in force but its open Signals could not be read ({ExceptionType}); they were not closed this run.",
                    code, ex.GetType().Name);
            }
        }

        if (!withOpen.IsComplete)
        {
            total = total with { PolicyFailures = total.PolicyFailures + 1 };
            _logger.LogError(OntologyWriterEvents.EvaluatorPolicyFailed,
                "The open Signals of the Off and Retired policies were not all read: {SignalsRead} were read, naming {PoliciesHandled} of the " +
                "policies read, whose open Signals were handled ({Closed} closed); the policies of the Signals after them were not checked, so " +
                "those Signals stay open until a run reads them. The run is reported failed.",
                // Only the named policies the policy read also returned were handled: a race or a cut-short policy read can name others.
                withOpen.SignalsRead, read.Policies.Keys.Count(withOpen.PolicyIds.Contains), total.Closed);
        }

        if (!read.IsComplete)
        {
            total = total with { PolicyFailures = total.PolicyFailures + 1 };
            _logger.LogError(OntologyWriterEvents.EvaluatorPolicyFailed,
                "The Off and Retired policies were not all read: {PoliciesRead} were read and their open Signals handled ({Closed} closed); the " +
                "policies after them were not checked, so their open Signals stay open until a run reads them. The run is reported failed.",
                read.Policies.Count, total.Closed);
        }

        return total;
    }

    /// <summary>The policies <see cref="ReadPoliciesWithOpenSignalsAsync"/> found an open Signal for, and whether it read to the end.</summary>
    /// <param name="PolicyIds">The policy of every open Signal read.</param>
    /// <param name="SignalsRead">The open Signals read, for the log.</param>
    /// <param name="IsComplete">False when a page read faulted or the page bound was reached; the cause was logged at Error with the counts and
    /// <paramref name="PolicyIds"/> is only the part read.</param>
    private sealed record PoliciesWithOpenSignals(IReadOnlySet<Guid> PolicyIds, int SignalsRead, bool IsComplete);

    /// <summary>
    /// Task 209 (#3014, DI-164): the policies that are not in force AND still have an Open or Acknowledged Signal, from ONE paged read of
    /// <c>sprk_signal</c> inner-joined to its policy, with D-170's conditions (<see cref="NotInForceConditions"/>, Off OR Inactive) and the
    /// close's domain allowlist (<see cref="RuleDomains.AddClosableOnRetirementAllowlist"/>) on the joined policy: the same predicate as the
    /// policy read, so it names every policy that read returns with an open Signal. Only the policy lookup is selected (it exists in every
    /// environment). A Signal whose policy was deleted has no row to join and is never returned
    /// (<see cref="CloseSignalsOfDeletedPoliciesAsync"/> handles it). <see cref="NotInForcePageSize"/> Signals per page, ordered by id, at most
    /// <paramref name="maxPages"/> pages; a page fault or the bound ends the read, logged at Error with the counts, as an incomplete result
    /// carrying the policies read so far.
    /// </summary>
    private async Task<PoliciesWithOpenSignals> ReadPoliciesWithOpenSignalsAsync(int maxPages, CancellationToken ct)
    {
        var query = new QueryExpression("sprk_signal")
        {
            ColumnSet = new ColumnSet("sprk_policy"),
            PageInfo = new PagingInfo { Count = NotInForcePageSize, PageNumber = 1 },
        };
        query.Criteria.AddCondition("sprk_signalstatus", ConditionOperator.In,
            OpenSignalStatuses());
        query.AddOrder("sprk_signalid", OrderType.Ascending);
        var policy = query.AddLink("sprk_policy", "sprk_policy", "sprk_policyid", JoinOperator.Inner);
        var notInForce = new FilterExpression(LogicalOperator.Or);
        foreach (var (attribute, value) in NotInForceConditions) notInForce.AddCondition(attribute, ConditionOperator.Equal, value);
        policy.LinkCriteria.AddFilter(notInForce);
        // The allowlist helper writes to a query's criteria; it reaches the joined policy's criteria through a carrier query, so the close's
        // domain rule keeps one definition.
        var domain = new QueryExpression("sprk_policy");
        RuleDomains.AddClosableOnRetirementAllowlist(domain);
        policy.LinkCriteria.AddFilter(domain.Criteria);

        var policyIds = new HashSet<Guid>();
        var signalsRead = 0;
        for (var page = 1; ; page++)
        {
            EntityCollection result;
            try
            {
                result = await _entities.RetrieveMultipleAsync(query, ct).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
            {
                _logger.LogError(OntologyWriterEvents.EvaluatorPolicyFailed,
                    "The open Signals of the Off and Retired policies could not be read on page {Page} ({ExceptionType}); {SignalsRead} were read " +
                    "in all, and the Signals after them were not checked this run.",
                    page, ex.GetType().Name, signalsRead);
                return new PoliciesWithOpenSignals(policyIds, signalsRead, false);
            }

            foreach (var row in result.Entities)
            {
                signalsRead++;
                if (row.GetAttributeValue<EntityReference>("sprk_policy") is { } policyRef) policyIds.Add(policyRef.Id);
            }

            if (!result.MoreRecords) return new PoliciesWithOpenSignals(policyIds, signalsRead, true);

            if (page >= maxPages)
            {
                _logger.LogError(OntologyWriterEvents.EvaluatorPolicyFailed,
                    "More than {MaxPages} pages of {PageSize} open Signals of the Off and Retired policies exist; {SignalsRead} were read in all, " +
                    "and the Signals after them were not checked this run.",
                    maxPages, NotInForcePageSize, signalsRead);
                return new PoliciesWithOpenSignals(policyIds, signalsRead, false);
            }

            query.PageInfo.PageNumber = page + 1;
            query.PageInfo.PagingCookie = result.PagingCookie;
        }
    }

    /// <summary>Every ONTOLOGY policy that is Off (<c>sprk_enabled = No</c>) or Inactive (Retired), by id, with its code. The job's
    /// stored-evidence redaction of those policies' Signals (task 145) reads this; it stays Ontology-only (D-170 widens only the close,
    /// <see cref="ClosePoliciesNotInForceAsync"/>). An incomplete read THROWS (#2982): a partial list would redact less than the whole with
    /// nothing saying so; the job counts the throw as a policy failure and the next run retries.</summary>
    /// <exception cref="InvalidOperationException">A page read failed or the page bound was reached (logged with counts).</exception>
    internal async Task<IReadOnlyDictionary<Guid, string>> PoliciesNotInForceAsync(
        CancellationToken ct, int pageSize = NotInForcePageSize, int maxPages = SignalEvaluator.MaxPages)
    {
        var read = await ReadPoliciesNotInForceAsync(includeBilling: false, pageSize, maxPages, ct).ConfigureAwait(false);
        if (!read.IsComplete)
        {
            throw new InvalidOperationException($"The Off and Retired policies were not all read ({read.Policies.Count} read); the list is incomplete.");
        }

        return read.Policies;
    }

    /// <summary>The codes <see cref="PoliciesNotInForceWithStoredDetailAsync"/> named, and whether both of its reads reached the end.</summary>
    /// <param name="Codes">The codes, among the policies it was given, that have a Signal whose stored evidence may still carry detail.</param>
    /// <param name="IsComplete">False when a page read faulted or the page bound was reached (logged at Warning with the counts):
    /// <paramref name="Codes"/> is then only the part read, and the caller must not take a policy missing from it as having nothing to redact.</param>
    internal sealed record NotInForceStoredDetail(IReadOnlySet<string> Codes, bool IsComplete);

    /// <summary>
    /// Task 217 (#3091, DI-172): which of <paramref name="policies"/> (the Off or Retired ONTOLOGY policies, <see cref="PoliciesNotInForceAsync"/>)
    /// still have a Signal whose stored evidence may carry detail (<see cref="SignalSuppressionService.AddStoredDetailFilter"/>), so the
    /// job's stored-evidence redaction reads only those policies' Signals instead of every Off or Retired policy's, every night. Two paged reads
    /// of <c>sprk_signal</c>, the stored-detail filter on both, selecting only what names the policy:
    /// <list type="number">
    /// <item>inner-joined to its policy (the pattern of <see cref="ReadPoliciesWithOpenSignalsAsync"/>), with D-170's conditions
    /// (<see cref="NotInForceConditions"/>, Off OR Inactive) and the Ontology allowlist (<see cref="RuleDomains.AddOntologyPolicyAllowlist"/>) on the
    /// joined policy: the predicate of <see cref="PoliciesNotInForceAsync"/>. Names each policy by id.</item>
    /// <item>with an EMPTY policy lookup, named by its dedupe key's code. The per-policy sweep reads by dedupe-key prefix, so it also reaches a
    /// Signal of the policy whose lookup is empty (a deleted policy's code reused, or a hand edit); this keeps every such Signal reached.</item>
    /// </list>
    /// A Signal's lookup and its key name the same policy otherwise: the code is written on create only and is an alternate key of
    /// <c>sprk_policy</c>. Only a name in <paramref name="policies"/> is returned. <see cref="NotInForcePageSize"/> Signals per page, ordered by
    /// id, at most <paramref name="maxPages"/> pages per read. A page fault or the bound ends the read as incomplete, logged at Warning: the
    /// caller then reads every policy, as before task 217 (a fault here never leaves evidence unredacted).
    /// </summary>
    internal async Task<NotInForceStoredDetail> PoliciesNotInForceWithStoredDetailAsync(
        IReadOnlyDictionary<Guid, string> policies, CancellationToken ct, int maxPages = SignalEvaluator.MaxPages)
    {
        ArgumentNullException.ThrowIfNull(policies);
        var codes = new HashSet<string>(StringComparer.Ordinal);
        if (policies.Count == 0) return new NotInForceStoredDetail(codes, true);

        var joined = new QueryExpression("sprk_signal") { ColumnSet = new ColumnSet("sprk_policy") };
        SignalSuppressionService.AddStoredDetailFilter(joined.Criteria);
        var policy = joined.AddLink("sprk_policy", "sprk_policy", "sprk_policyid", JoinOperator.Inner);
        var notInForce = new FilterExpression(LogicalOperator.Or);
        foreach (var (attribute, value) in NotInForceConditions) notInForce.AddCondition(attribute, ConditionOperator.Equal, value);
        policy.LinkCriteria.AddFilter(notInForce);
        // The allowlist helper writes to a query's criteria; it reaches the joined policy's criteria through a carrier query (as the close does).
        var domain = new QueryExpression("sprk_policy");
        RuleDomains.AddOntologyPolicyAllowlist(domain);
        policy.LinkCriteria.AddFilter(domain.Criteria);
        var joinedComplete = await ReadStoredDetailPagesAsync(joined, "of Off or Retired policies", maxPages, row =>
        {
            if (row.GetAttributeValue<EntityReference>("sprk_policy") is { } policyRef && policies.TryGetValue(policyRef.Id, out var code)) codes.Add(code);
        }, ct).ConfigureAwait(false);
        if (!joinedComplete) return new NotInForceStoredDetail(codes, false); // the caller reads every policy: the second read would not change that

        var notInForceCodes = policies.Values.ToHashSet(StringComparer.Ordinal);
        var withoutPolicy = new QueryExpression("sprk_signal") { ColumnSet = new ColumnSet("sprk_dedupekey", "sprk_policy") };
        withoutPolicy.Criteria.AddCondition("sprk_policy", ConditionOperator.Null);
        SignalSuppressionService.AddStoredDetailFilter(withoutPolicy.Criteria);
        var withoutComplete = await ReadStoredDetailPagesAsync(withoutPolicy, "with no policy", maxPages, row =>
        {
            if (row.GetAttributeValue<EntityReference>("sprk_policy") is null // defence in depth, as the deleted-policy reads
                && SignalWriter.TryParseDedupeKey(row.GetAttributeValue<string>("sprk_dedupekey"), out var code, out _, out _, out _)
                && notInForceCodes.Contains(code))
            {
                codes.Add(code);
            }
        }, ct).ConfigureAwait(false);

        return new NotInForceStoredDetail(codes, joinedComplete && withoutComplete);
    }

    /// <summary>Task 217: one paged read for <see cref="PoliciesNotInForceWithStoredDetailAsync"/>, <see cref="NotInForcePageSize"/> rows per page
    /// in id order, each row handed to <paramref name="onRow"/>. False when a page faulted or <paramref name="maxPages"/> pages had more to come,
    /// logged at Warning with the counts (the caller falls back to reading every policy).</summary>
    private async Task<bool> ReadStoredDetailPagesAsync(
        QueryExpression query, string whose, int maxPages, Action<Entity> onRow, CancellationToken ct)
    {
        query.PageInfo = new PagingInfo { Count = NotInForcePageSize, PageNumber = 1 };
        query.AddOrder("sprk_signalid", OrderType.Ascending);
        var rowsRead = 0;
        for (var page = 1; ; page++)
        {
            EntityCollection result;
            try
            {
                result = await _entities.RetrieveMultipleAsync(query, ct).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
            {
                _logger.LogWarning(OntologyWriterEvents.EvaluatorPolicyFailed,
                    "The Signals {Whose} whose stored evidence may carry detail could not be read on page {Page} ({ExceptionType}); {RowsRead} were " +
                    "read. The redaction reads every Off or Retired policy's Signals instead this run.",
                    whose, page, ex.GetType().Name, rowsRead);
                return false;
            }

            foreach (var row in result.Entities)
            {
                rowsRead++;
                onRow(row);
            }

            if (!result.MoreRecords) return true;

            if (page >= maxPages)
            {
                _logger.LogWarning(OntologyWriterEvents.EvaluatorPolicyFailed,
                    "More than {MaxPages} pages of {PageSize} Signals {Whose} whose stored evidence may carry detail exist; {RowsRead} were read. " +
                    "The redaction reads every Off or Retired policy's Signals instead this run.",
                    maxPages, NotInForcePageSize, whose, rowsRead);
                return false;
            }

            query.PageInfo.PageNumber = page + 1;
            query.PageInfo.PagingCookie = result.PagingCookie;
        }
    }

    /// <summary>Policies per "not in force" read: Dataverse's limit on the rows of one query, so N policies take ceil(N / 5,000) reads
    /// per condition. Also the page of the close's open-Signal read (<see cref="ReadPoliciesWithOpenSignalsAsync"/>).</summary>
    internal const int NotInForcePageSize = 5000;

    /// <summary>D-170's "not in force" on <c>sprk_policy</c>: Off (<c>sprk_enabled</c> No) or Retired (<c>statecode</c> Inactive). The policy
    /// read (<see cref="ReadPoliciesNotInForceAsync"/>, one read per condition) and the close's open-Signal read (both, OR-ed, on the joined
    /// policy) take them from here, so the two cannot disagree.</summary>
    private static readonly (string Attribute, object Value)[] NotInForceConditions = { ("sprk_enabled", false), ("statecode", 1) };

    /// <summary>The statuses every open-Signal read here selects: Open and Acknowledged (a Resolved Signal is never read as open). One
    /// definition for the three reads; a new array per call, so no two queries' conditions share one array of values.</summary>
    private static object[] OpenSignalStatuses() => new object[] { SignalWriter.SignalStatusOpen, SignalWriter.SignalStatusAcknowledged };

    /// <summary>The not-in-force policies read, and whether the read reached the end of both conditions.</summary>
    /// <param name="Policies">Every policy read, by id, with its code (a policy both Off and Inactive appears once).</param>
    /// <param name="IsComplete">False when a page read faulted or the page bound was reached. <paramref name="Policies"/> is then only the
    /// part read (each condition in id order); the cause was logged at Error with the counts.</param>
    internal sealed record NotInForceRead(IReadOnlyDictionary<Guid, string> Policies, bool IsComplete);

    /// <summary>The one query of "not in force" (Off = <c>sprk_enabled</c> No, Retired = <c>statecode</c> Inactive), by id with its code.
    /// <paramref name="includeBilling"/> adds Billing-domain policies (<see cref="RuleDomains.IsClosableOnRetirement"/>); false is the
    /// Ontology allowlist every other reader uses.</summary>
    /// <remarks>Each condition is read by the shared id-cursor reader (<see cref="ReadPolicyPagesAsync"/>, #2982); a condition that faults or
    /// hits the bound stops THAT condition only, the other still runs, and the result says it is incomplete.</remarks>
    private async Task<NotInForceRead> ReadPoliciesNotInForceAsync(bool includeBilling, int pageSize, int maxPages, CancellationToken ct)
    {
        var policies = new Dictionary<Guid, string>();
        var complete = true;
        foreach (var (attribute, value) in NotInForceConditions)
        {
            var condition = attribute == "sprk_enabled" ? "Off" : "Inactive";
            var read = await ReadPolicyPagesAsync(_entities, _logger, $"{condition} policies", new ColumnSet("sprk_policycode", RuleDomains.PolicyDomainColumn),
                query =>
                {
                    query.Criteria.AddCondition(attribute, ConditionOperator.Equal, value);
                    // ebilling-r1 task 070: the same Ontology allowlist as the enabled-policies readers, kept consistent; D-170 adds Billing for the close.
                    if (includeBilling) RuleDomains.AddClosableOnRetirementAllowlist(query);
                    else RuleDomains.AddOntologyPolicyAllowlist(query);
                },
                pageSize, maxPages, ct).ConfigureAwait(false);
            complete &= read.IsComplete;
            foreach (var row in read.Rows.Where(includeBilling ? RuleDomains.IsClosableOnRetirement : RuleDomains.IsOntologyPolicy))
            {
                policies[row.Id] = row.GetAttributeValue<string>("sprk_policycode") ?? string.Empty;
            }
        }

        return new NotInForceRead(policies, complete);
    }

    /// <summary>The policy rows one id-cursor read returned, and whether it reached the end.</summary>
    /// <param name="Rows">Every row read, each id once, in id order.</param>
    /// <param name="IsComplete">False when a page read faulted, the cursor did not advance, or <c>maxPages</c> full pages had no end; the cause
    /// was logged at Error with the counts and <paramref name="Rows"/> is only the part read.</param>
    internal sealed record PolicyPagesRead(IReadOnlyList<Entity> Rows, bool IsComplete);

    /// <summary>
    /// <b>The one id-cursor read of <c>sprk_policy</c> (#2982)</b>, shared by the not-in-force close (<see cref="ReadPoliciesNotInForceAsync"/>) and
    /// the job's enabled-policies read (<c>SignalReevaluationJob.ReadEnabledPoliciesAsync</c>). One <c>RetrieveMultipleAsync</c> returns at most
    /// one Dataverse page (5,000 rows) and does not follow <c>MoreRecords</c> (<see cref="IGenericEntityService"/> does not page), so a read
    /// taking that page as the whole list silently dropped every policy past it. Here the rows are read <paramref name="pageSize"/> at a time,
    /// ordered by <c>sprk_policyid</c> and continued after the last id read (the paging of
    /// <c>RuleSetService.RetireUnlinkedRecordSetsAsync</c>), until a page comes back short. A page that adds no id not already read (a store
    /// ignoring the cursor) ends the read as a fault rather than looping. A fault, or <paramref name="maxPages"/> full pages with no end, is
    /// logged at Error with the counts and returned as an incomplete read; the rows read before it are returned too.
    /// </summary>
    /// <param name="label">What is being read, for the log ("Off policies").</param>
    /// <param name="applyFilter">Adds the caller's conditions (state, domain allowlist); the cursor, <c>TopCount</c> and order are added here.</param>
    internal static async Task<PolicyPagesRead> ReadPolicyPagesAsync(
        IGenericEntityService entities, ILogger logger, string label, ColumnSet columns, Action<QueryExpression> applyFilter,
        int pageSize, int maxPages, CancellationToken ct)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(pageSize, 1);
        ArgumentOutOfRangeException.ThrowIfLessThan(maxPages, 1);
        const string IdColumn = "sprk_policyid";
        var rows = new List<Entity>();
        var seen = new HashSet<Guid>();
        Guid? after = null;
        for (var page = 1; ; page++)
        {
            var query = new QueryExpression("sprk_policy") { ColumnSet = columns, TopCount = pageSize };
            applyFilter(query);
            if (after is { } cursor) query.Criteria.AddCondition(IdColumn, ConditionOperator.GreaterThan, cursor);
            query.AddOrder(IdColumn, OrderType.Ascending);

            IReadOnlyList<Entity> pageRows;
            try
            {
                pageRows = (await entities.RetrieveMultipleAsync(query, ct).ConfigureAwait(false)).Entities;
                if (pageRows.Count > 0 && pageRows.Count(r => seen.Add(r.Id)) == 0)
                {
                    throw new InvalidOperationException("The page held only policies already read, so the id cursor did not advance.");
                }
            }
            catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
            {
                logger.LogError(OntologyWriterEvents.EvaluatorPolicyFailed,
                    "The {Label} could not be read on page {Page} ({ExceptionType}); {RowsRead} were read in all, and the {Label} after them " +
                    "were not checked this run.",
                    label, page, ex.GetType().Name, rows.Count, label);
                return new PolicyPagesRead(rows, false);
            }

            rows.AddRange(pageRows);
            if (pageRows.Count < pageSize) return new PolicyPagesRead(rows, true);

            if (page >= maxPages)
            {
                logger.LogError(OntologyWriterEvents.EvaluatorPolicyFailed,
                    "More than {MaxPages} pages of {PageSize} {Label} exist; {RowsRead} were read in all, and the {Label} after them " +
                    "were not checked this run.",
                    maxPages, pageSize, label, rows.Count, label);
                return new PolicyPagesRead(rows, false);
            }

            after = pageRows[^1].Id;
        }
    }

    /// <summary>
    /// Task 102b fix round 3 (owner 2026-10-17: a matter's delete deletes a rule limited to it; <c>sprk_policy_matter</c> is
    /// CascadeDelete=Cascade). A deleted policy's Signals keep their rows with <c>sprk_policy</c> nulled (<c>sprk_signal_policy</c> is
    /// RemoveLink), so neither the policy loop (by dedupe-key prefix of an EXISTING policy) nor the Off/Retired close (by the lookup)
    /// ever reaches them again, and an open one would stay in the worklist forever. This closes every Open or Acknowledged Signal whose
    /// <c>sprk_policy</c> is empty AND that <paramref name="existing"/> calls an orphan (<see cref="ExistingPolicyCodes.IsOrphan"/>: its
    /// dedupe key names a code no <c>sprk_policy</c> row carries, in any state, or (fix round 4, F1) the policy now holding that code was
    /// created after the Signal), as <c>PolicyRetired</c>: the same write as <see cref="ClosePolicyRetiredNowAsync"/> (status, resolution,
    /// resolvedon, lastevaluated; no Decision Record).
    /// </summary>
    /// <remarks>
    /// <para><b>Never fires on a live policy's Signal.</b> A Signal whose key's code matches an existing policy (compared ignoring case, so
    /// a doubt counts as "exists") is left alone, whatever that policy's state or scope, unless it was created BEFORE that policy (a reused
    /// code: the Signal was another, deleted policy's). A Signal created at or after it, or with either date unknown, is left alone even
    /// with an empty lookup (a hand edit). So is a Signal whose key cannot be parsed, and a row read back with a <c>sprk_policy</c> despite
    /// the condition.</para>
    /// <para><b>Fail closed.</b> <paramref name="existing"/> is read in full (<see cref="ExistingPolicyCodesAsync"/>) and the candidate
    /// Signals are read before anything is closed; either read faulting throws and nothing is closed. The Signals read is bounded to
    /// <see cref="SignalEvaluator.MaxPages"/> pages per run: the rest are reported (<see cref="DeletedPolicySweep.MoreRemain"/>) and closed
    /// by the next run, since a closed one drops out.</para>
    /// </remarks>
    internal async Task<DeletedPolicySweep> CloseSignalsOfDeletedPoliciesAsync(ExistingPolicyCodes existing, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(existing);
        var (candidates, moreRemain) = await ReadOpenSignalsWithoutPolicyAsync(ct).ConfigureAwait(false);

        var orphans = new Dictionary<string, List<ExistingSignal>>(StringComparer.Ordinal);
        var unparseableIds = new List<Guid>();
        var stillExists = 0;
        foreach (var (signal, key, createdOn) in candidates)
        {
            if (!SignalWriter.TryParseDedupeKey(key, out var code, out _, out _, out _))
            {
                unparseableIds.Add(signal.Id);
                continue;
            }

            if (!existing.IsOrphan(code, createdOn))
            {
                stillExists++;
                continue;
            }

            if (!orphans.TryGetValue(code, out var list)) orphans[code] = list = new List<ExistingSignal>();
            list.Add(signal);
        }

        var closedIds = new HashSet<Guid>();
        var total = SignalClosureOutcome.None;
        foreach (var (code, signals) in orphans)
        {
            ct.ThrowIfCancellationRequested();
            total = total.Plus(await CloseAsync(code, signals, SignalWriter.ResolutionPolicyRetired, ct, closedIds).ConfigureAwait(false));
        }

        var closedInOrder = candidates.Select(c => c.Signal.Id).Where(closedIds.Contains).ToList();
        var closedCodes = orphans.Where(o => o.Value.Any(s => closedIds.Contains(s.Id))).Select(o => o.Key)
            .Order(StringComparer.Ordinal).ToList();
        return new DeletedPolicySweep(total, closedInOrder, stillExists, unparseableIds.Count, moreRemain)
        {
            ClosedCodes = closedCodes,
            UnparseableIds = unparseableIds,
        };
    }

    /// <summary>
    /// Task 102b fix round 4 (item 1, D-123): the codes of deleted policies that still have Signals, in ANY status (Resolved included),
    /// for the stored-evidence redaction sweep. Reads the dedupe key and <c>createdon</c> of every Signal whose <c>sprk_policy</c> is empty,
    /// and keeps each parseable code that <paramref name="existing"/> calls an orphan for at least one of them (the same rule as
    /// <see cref="CloseSignalsOfDeletedPoliciesAsync"/>, so a reused code's older Signals are included). A read fault throws: the caller
    /// redacts nothing extra and fails the run. Bounded to <see cref="SignalEvaluator.MaxPages"/> pages: past it the codes read so far are
    /// returned with <see cref="DeletedPolicyCodes.MoreRemain"/> set (a partial list redacts less than the whole, never something else) and
    /// <see cref="DeletedPolicyCodes.ResumeAfter"/> naming the last Signal read.
    /// Task 224 (#2085): <paramref name="after"/> continues an earlier run's read after that Signal id (<c>sprk_signalid</c> greater than it,
    /// in the same id order, so Dataverse compares and orders by the same rule); null reads from the start.
    /// </summary>
    internal async Task<DeletedPolicyCodes> DeletedPolicyCodesWithSignalsAsync(ExistingPolicyCodes existing, CancellationToken ct, Guid? after = null)
    {
        ArgumentNullException.ThrowIfNull(existing);
        var query = new QueryExpression("sprk_signal")
        {
            ColumnSet = new ColumnSet("sprk_dedupekey", "createdon"),
            PageInfo = new PagingInfo { Count = SignalEvaluator.PageSize, PageNumber = 1 },
        };
        query.Criteria.AddCondition("sprk_policy", ConditionOperator.Null);
        if (after is { } cursor) query.Criteria.AddCondition("sprk_signalid", ConditionOperator.GreaterThan, cursor);
        query.AddOrder("sprk_signalid", OrderType.Ascending);

        var codes = new SortedSet<string>(StringComparer.Ordinal);
        var read = 0;
        Guid? last = null;
        for (var page = 1; ; page++)
        {
            var result = await _entities.RetrieveMultipleAsync(query, ct).ConfigureAwait(false);
            foreach (var row in result.Entities)
            {
                read++;
                last = row.Id;
                if (row.GetAttributeValue<EntityReference>("sprk_policy") is not null) continue; // defence in depth, as above
                if (SignalWriter.TryParseDedupeKey(row.GetAttributeValue<string>("sprk_dedupekey"), out var code, out _, out _, out _)
                    && existing.IsOrphan(code, row.GetAttributeValue<DateTime?>("createdon")))
                {
                    codes.Add(code);
                }
            }

            if (!result.MoreRecords) return new DeletedPolicyCodes(codes.ToList(), false) { SignalsRead = read };
            if (page >= SignalEvaluator.MaxPages) return new DeletedPolicyCodes(codes.ToList(), true) { SignalsRead = read, ResumeAfter = last };
            query.PageInfo.PageNumber = page + 1;
            query.PageInfo.PagingCookie = result.PagingCookie;
        }
    }

    /// <summary>Every <c>sprk_policy</c> row's code, whatever its state (Off and Retired included), with its <c>createdon</c>, paged; throws
    /// past <see cref="SignalEvaluator.MaxPages"/> pages rather than return a partial list (an incomplete list could make a live policy look
    /// deleted). One read serves both deleted-policy steps of a run, the close and the redaction (fix round 4).</summary>
    internal async Task<ExistingPolicyCodes> ExistingPolicyCodesAsync(CancellationToken ct)
    {
        // Keep this query UNFILTERED by domain: billing (ebilling-r1) depends on it seeing every policy code, and ebilling pins that in a test.
        var query = new QueryExpression("sprk_policy")
        {
            ColumnSet = new ColumnSet("sprk_policycode", "createdon"),
            PageInfo = new PagingInfo { Count = SignalEvaluator.PageSize, PageNumber = 1 },
        };
        query.AddOrder("sprk_policyid", OrderType.Ascending);

        var codes = new ExistingPolicyCodes();
        for (var page = 1; ; page++)
        {
            if (page > SignalEvaluator.MaxPages)
            {
                throw new InvalidOperationException($"There are more than {SignalEvaluator.MaxPages} pages of policies; the list is incomplete.");
            }

            var result = await _entities.RetrieveMultipleAsync(query, ct).ConfigureAwait(false);
            foreach (var row in result.Entities)
            {
                if (row.GetAttributeValue<string>("sprk_policycode") is { Length: > 0 } code) codes.Add(code, row.GetAttributeValue<DateTime?>("createdon"));
            }

            if (!result.MoreRecords) return codes;
            query.PageInfo.PageNumber = page + 1;
            query.PageInfo.PagingCookie = result.PagingCookie;
        }
    }

    /// <summary>Open or Acknowledged Signals whose <c>sprk_policy</c> is empty, with the row version the conditional close needs, their
    /// dedupe key and <c>createdon</c>; at most <see cref="SignalEvaluator.MaxPages"/> pages (MoreRemain when Dataverse has more).</summary>
    private async Task<(IReadOnlyList<(ExistingSignal Signal, string? Key, DateTime? CreatedOn)> Signals, bool MoreRemain)> ReadOpenSignalsWithoutPolicyAsync(CancellationToken ct)
    {
        var query = new QueryExpression("sprk_signal")
        {
            ColumnSet = new ColumnSet("sprk_signalstatus", "sprk_policy", "sprk_policyversion", "sprk_dedupekey", "versionnumber", "createdon"),
            PageInfo = new PagingInfo { Count = SignalEvaluator.PageSize, PageNumber = 1 },
        };
        query.Criteria.AddCondition("sprk_policy", ConditionOperator.Null);
        query.Criteria.AddCondition("sprk_signalstatus", ConditionOperator.In,
            OpenSignalStatuses());
        query.AddOrder("sprk_signalid", OrderType.Ascending);

        var signals = new List<(ExistingSignal, string?, DateTime?)>();
        for (var page = 1; ; page++)
        {
            var result = await _entities.RetrieveMultipleAsync(query, ct).ConfigureAwait(false);
            foreach (var row in result.Entities)
            {
                // Defence in depth: a row that carries a policy is never this sweep's, whatever the query returned.
                if (row.GetAttributeValue<EntityReference>("sprk_policy") is not null) continue;
                signals.Add((ToOpenSignal(row), row.GetAttributeValue<string>("sprk_dedupekey"), row.GetAttributeValue<DateTime?>("createdon")));
            }

            if (!result.MoreRecords) return (signals, false);
            if (page >= SignalEvaluator.MaxPages) return (signals, true);
            query.PageInfo.PageNumber = page + 1;
            query.PageInfo.PagingCookie = result.PagingCookie;
        }
    }

    /// <summary>An open Signal of another version of its policy: the next run of the policy closes it, and raises the condition again if it still
    /// holds.</summary>
    internal static bool IsSuperseded(ExistingSignal signal, Guid currentVersionId) =>
        signal.IsOpen && signal.PolicyVersionId is { } cited && cited != currentVersionId;

    private async Task<SignalClosureOutcome> CloseAsync(
        string policyCode, IReadOnlyList<ExistingSignal> signals, int resolution, CancellationToken ct, HashSet<Guid>? closedIds = null,
        IReadOnlyDictionary<(string, Guid), DateTime?>? dueDates = null)
    {
        int closed = 0, changed = 0, failed = 0, denied = 0;
        foreach (var signal in signals)
        {
            try
            {
                DateTime? due = null;
                var withDueDate = dueDates?.TryGetValue((signal.SubjectEntity, signal.SubjectId), out due) == true;
                var outcome = await _writer.CloseAsync(signal.Id, signal.RowVersion, resolution, policyCode, ct, withDueDate, due).ConfigureAwait(false);
                if (outcome == SignalCloseOutcome.Closed)
                {
                    closed++;
                    closedIds?.Add(signal.Id);
                }
                else
                {
                    changed++;
                }
            }
            catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
            {
                // The writer logged (50300-series WriteRefused) and metered it; the run counts it as refused.
                failed++;
                if (SignalWriter.IsDeterministicPrivilegeRefusal(ex))
                {
                    // K1: deterministic, so counted apart (a trigger does not redeliver on it) and logged as a Warning without a
                    // second Error: the writer's Error carries the exception.
                    denied++;
                    _logger.LogWarning(OntologyWriterEvents.EvaluatorPolicyFailed,
                        "Signal {SignalId} of policy {PolicyCode} was not closed (resolution {Resolution}, reason={Reason}); a retry cannot fix a missing privilege.",
                        signal.Id, policyCode, resolution, OntologyWriterFailureReason.DataverseAccessDenied);
                    continue;
                }

                _logger.LogError(OntologyWriterEvents.EvaluatorPolicyFailed,
                    "Signal {SignalId} of policy {PolicyCode} was not closed (resolution {Resolution}, {ExceptionType}).",
                    signal.Id, policyCode, resolution, ex.GetType().Name);
            }
        }

        return new SignalClosureOutcome(closed, changed, failed, AccessDenied: denied);
    }

    /// <summary>A billing Signal's invoice subject (<c>sprk_signal.sprk_regardinginvoice</c> → <c>sprk_invoice</c>).</summary>
    internal const string RegardingInvoiceColumn = "sprk_regardinginvoice";

    /// <summary>A billing Signal's invoice-line subject (<c>sprk_signal.sprk_regardinginvoiceline</c> → <c>sprk_billingevent</c>).</summary>
    internal const string RegardingInvoiceLineColumn = "sprk_regardinginvoiceline";

    /// <summary>The Signal columns every PolicyRetired selection reads: what the close needs. Every environment's <c>sprk_signal</c>
    /// has them.</summary>
    internal static readonly string[] OpenSignalColumns =
    {
        "sprk_signalstatus", "sprk_policyversion", "sprk_dedupekey", "versionnumber",
    };

    /// <summary>The billing subject lookups the Procedure retire count maps to invoices (ebilling-r1 task 081). They exist only where
    /// ebilling's Signal schema is deployed, and Dataverse answers 400 to a ColumnSet naming a column the table lacks, so only a caller
    /// that opts in (<c>withBillingSubject</c>) selects them (ontology review F1, 2026-10-22).</summary>
    internal static readonly string[] BillingSubjectColumns = { RegardingInvoiceColumn, RegardingInvoiceLineColumn };

    /// <summary>
    /// THE criteria of "a policy's open Signals" (ebilling-r1 task 081, model 15 answer 2 "preview = sweep"): every Open or Acknowledged
    /// Signal of the policy, by the policy lookup, paged and ordered by id. Every caller's query is built here; <paramref name="withBillingSubject"/>
    /// changes only the ColumnSet (it adds <see cref="BillingSubjectColumns"/>), never which rows are selected.
    /// </summary>
    internal static QueryExpression OpenSignalsOfPolicyQuery(Guid policyId, bool withBillingSubject)
    {
        var query = new QueryExpression("sprk_signal")
        {
            ColumnSet = new ColumnSet(withBillingSubject ? OpenSignalColumns.Concat(BillingSubjectColumns).ToArray() : OpenSignalColumns),
            PageInfo = new PagingInfo { Count = SignalEvaluator.PageSize, PageNumber = 1 },
        };
        query.Criteria.AddCondition("sprk_policy", ConditionOperator.Equal, policyId);
        query.Criteria.AddCondition("sprk_signalstatus", ConditionOperator.In,
            OpenSignalStatuses());
        query.AddOrder("sprk_signalid", OrderType.Ascending);
        return query;
    }

    /// <summary>
    /// THE selection of a policy's open Signals (ebilling-r1 task 081, model 15 answer 2 "preview = sweep"): every Open or Acknowledged
    /// Signal of the policy, by the policy lookup (so no dedupe-key parsing and no Resolved row can be returned), with the row version the
    /// conditional close needs and, when <paramref name="withBillingSubject"/>, the billing subject (invoice or invoice line); the rows
    /// selected are <see cref="OpenSignalsOfPolicyQuery"/>'s for every caller. The job's Off/Retired sweep
    /// (<see cref="ClosePoliciesNotInForceAsync"/>), the immediate retire close (<see cref="ClosePolicyRetiredNowAsync"/>,
    /// <see cref="ClosePolicySignalsRetiredAsync"/>) and the Procedure retire PREVIEW (<c>ProcedureService.PreviewRetireAsync</c>; task 089's
    /// override-removal preview) all call this one method, so a preview never claims a set the close does not touch. No other BFF code
    /// selects a policy's open Signals for a PolicyRetired close (<c>ProcedureRetireSelectionGuardTests</c>). Reads only; never writes.
    /// </summary>
    /// <param name="withBillingSubject">Select the invoice and invoice-line lookups too. Only the Procedure retire (its preview and its close)
    /// passes true: those columns exist only where ebilling's Signal schema is deployed, while the sweep and the admin retire close run in
    /// every environment (ontology review F1, 2026-10-22). False: both subject ids come back null.</param>
    /// <exception cref="InvalidOperationException">The policy has more than <see cref="SignalEvaluator.MaxPages"/> pages of open Signals.</exception>
    internal virtual Task<IReadOnlyList<OpenPolicySignal>> SelectOpenSignalsOfPolicyAsync(
        Guid policyId, bool withBillingSubject, CancellationToken ct) =>
        ReadOpenSignalsAsync(OpenSignalsOfPolicyQuery(policyId, withBillingSubject), policyId, ct);

    /// <summary>
    /// ebilling-r1 task 089e (pass-1 K4): THE selection (<see cref="OpenSignalsOfPolicyQuery"/>, with the billing subject), bounded to the
    /// Signals whose invoice is one of <paramref name="invoiceIds"/> or whose invoice line is one of <paramref name="lineIds"/>. The rows are
    /// exactly those of <see cref="SelectOpenSignalsOfPolicyAsync"/>(<paramref name="policyId"/>, <c>withBillingSubject: true</c>) that
    /// regard one of those subjects, each once; nothing is read across the organisation. For a caller that already knows the subjects (a
    /// record-level rule change's close of the base rule's findings on that record's invoices). No subject: no read, an empty list.
    /// </summary>
    /// <exception cref="InvalidOperationException">One batch of subjects has more than <see cref="SignalEvaluator.MaxPages"/> pages of open Signals.</exception>
    internal virtual async Task<IReadOnlyList<OpenPolicySignal>> SelectOpenSignalsOfPolicyOnSubjectsAsync(
        Guid policyId, IReadOnlyCollection<Guid> invoiceIds, IReadOnlyCollection<Guid> lineIds, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(invoiceIds);
        ArgumentNullException.ThrowIfNull(lineIds);
        var signals = new Dictionary<Guid, OpenPolicySignal>();
        foreach (var (column, ids) in new[] { (RegardingInvoiceColumn, invoiceIds), (RegardingInvoiceLineColumn, lineIds) })
        {
            foreach (var batch in ids.Where(id => id != Guid.Empty).Distinct().Select(id => (object)id).Chunk(MaxSubjectsPerQuery))
            {
                var query = OpenSignalsOfPolicyQuery(policyId, withBillingSubject: true);
                query.Criteria.AddCondition(column, ConditionOperator.In, batch);
                foreach (var signal in await ReadOpenSignalsAsync(query, policyId, ct).ConfigureAwait(false))
                {
                    signals.TryAdd(signal.Signal.Id, signal);
                }
            }
        }

        return signals.Values.ToList();
    }

    /// <summary>The subject ids per <c>In</c> condition of <see cref="SelectOpenSignalsOfPolicyOnSubjectsAsync"/>.</summary>
    internal const int MaxSubjectsPerQuery = 500;

    /// <summary>Reads every page of one open-Signal query (at most <see cref="SignalEvaluator.MaxPages"/>).</summary>
    private async Task<IReadOnlyList<OpenPolicySignal>> ReadOpenSignalsAsync(QueryExpression query, Guid policyId, CancellationToken ct)
    {
        var signals = new List<OpenPolicySignal>();
        for (var page = 1; ; page++)
        {
            if (page > SignalEvaluator.MaxPages)
            {
                throw new InvalidOperationException($"Policy {policyId} has more than {SignalEvaluator.MaxPages} pages of open Signals.");
            }

            var result = await _entities.RetrieveMultipleAsync(query, ct).ConfigureAwait(false);
            foreach (var row in result.Entities)
            {
                signals.Add(new OpenPolicySignal(
                    ToOpenSignal(row),
                    row.GetAttributeValue<EntityReference>(RegardingInvoiceColumn)?.Id,
                    row.GetAttributeValue<EntityReference>(RegardingInvoiceLineColumn)?.Id));
            }

            if (!result.MoreRecords) return signals;
            query.PageInfo.PageNumber = page + 1;
            query.PageInfo.PagingCookie = result.PagingCookie;
        }
    }

    /// <summary>The fields a system close needs (id, row version, status, cited version), from a Signal row.</summary>
    private static ExistingSignal ToOpenSignal(Entity row) => new(
        Id: row.Id,
        RowVersion: row.RowVersion ?? (row.GetAttributeValue<long?>("versionnumber") is { } v ? v.ToString(CultureInfo.InvariantCulture) : null),
        SubjectEntity: string.Empty,
        SubjectId: Guid.Empty,
        Episode: 0,
        Status: row.GetAttributeValue<OptionSetValue>("sprk_signalstatus")?.Value,
        Resolution: null,
        ResolvedOn: null,
        SuppressedUntil: null,
        DueDate: null,
        CoreTypeRefId: null,
        CoreRecordId: null,
        Owner: null,
        PolicyVersionId: row.GetAttributeValue<EntityReference>("sprk_policyversion")?.Id);
}

/// <summary>
/// One open Signal of a policy as <see cref="SignalClosureService.SelectOpenSignalsOfPolicyAsync"/> selects it (ebilling-r1 task 081): what the
/// close needs, and the billing subject a caller-scoped count maps to an invoice. Both subject ids are null for a non-billing Signal, and
/// whenever the selection was made without <c>withBillingSubject</c>.
/// </summary>
internal sealed record OpenPolicySignal(ExistingSignal Signal, Guid? RegardingInvoiceId, Guid? RegardingInvoiceLineId);

/// <summary>What <see cref="SignalClosureService.ClosePolicySignalsRetiredAsync"/> did: the outcome, and the Signals it closed (with their subject).</summary>
internal sealed record PolicySignalClosure(SignalClosureOutcome Outcome, IReadOnlyList<OpenPolicySignal> Closed);

/// <summary>What <see cref="SignalClosureService.CloseSignalsOfDeletedPoliciesAsync"/> did (task 102b fix round 3).</summary>
/// <param name="Outcome">The closes, as for every system closure (callers add it to the run's counts).</param>
/// <param name="ClosedIds">The Signals closed <c>PolicyRetired</c>, in read order.</param>
/// <param name="PolicyStillExists">Signals with no policy lookup whose key names a policy that exists and is not younger than them: left alone.</param>
/// <param name="Unparseable">Signals with no policy lookup whose dedupe key cannot be parsed: left alone.</param>
/// <param name="MoreRemain">The per-run bound was reached; the next run continues.</param>
internal sealed record DeletedPolicySweep(
    SignalClosureOutcome Outcome, IReadOnlyList<Guid> ClosedIds, int PolicyStillExists, int Unparseable, bool MoreRemain)
{
    /// <summary>Fix round 4 (K a): the deleted policies' codes at least one Signal was closed for, in ordinal order.</summary>
    public IReadOnlyList<string> ClosedCodes { get; init; } = [];

    /// <summary>Fix round 4 (K b): the Signals counted in <see cref="Unparseable"/>, in read order.</summary>
    public IReadOnlyList<Guid> UnparseableIds { get; init; } = [];
}

/// <summary>What <see cref="SignalClosureService.DeletedPolicyCodesWithSignalsAsync"/> found (task 102b fix round 4).</summary>
/// <param name="Codes">The deleted policies' codes that still have Signals, in ordinal order.</param>
/// <param name="MoreRemain">The per-run bound was reached: more Signals with no policy lookup were not read this run.</param>
internal sealed record DeletedPolicyCodes(IReadOnlyList<string> Codes, bool MoreRemain)
{
    /// <summary>Task 224: the Signals with no policy lookup this read returned.</summary>
    public int SignalsRead { get; init; }

    /// <summary>Task 224: when <see cref="MoreRemain"/>, the id of the last Signal read, after which the next run continues; otherwise null.</summary>
    public Guid? ResumeAfter { get; init; }
}

/// <summary>
/// Every existing <c>sprk_policy</c> code (any state), compared ignoring case, with the <c>createdon</c> of the policy holding it (task 102b
/// fix rounds 3 and 4). When two rows hold the same code ignoring case, the EARLIEST date is kept, and an unknown date wins over any date:
/// both count more Signals as "still exists", the direction that never closes a live policy's Signal.
/// </summary>
internal sealed class ExistingPolicyCodes
{
    private readonly Dictionary<string, DateTime?> _createdOn = new(StringComparer.OrdinalIgnoreCase);

    internal void Add(string code, DateTime? createdOn)
    {
        if (!_createdOn.TryGetValue(code, out var known))
        {
            _createdOn[code] = createdOn;
        }
        else if (known is { } k)
        {
            _createdOn[code] = createdOn is { } c ? (c < k ? c : k) : null;
        }
    }

    /// <summary>True when a policy row (any state) holds the code.</summary>
    public bool Contains(string code) => _createdOn.ContainsKey(code);

    /// <summary>
    /// True when a Signal of <paramref name="code"/>, created at <paramref name="signalCreatedOn"/>, with an EMPTY <c>sprk_policy</c>
    /// belongs to a policy that no longer exists: no policy holds the code; or (fix round 4, F1) the policy holding it was created after
    /// the Signal, so the code was reused after the Signal's own policy was deleted. False when either date is unknown, and for a Signal
    /// created at or after the policy (a hand-edited lookup on a live policy's Signal is never an orphan).
    /// </summary>
    public bool IsOrphan(string code, DateTime? signalCreatedOn) =>
        !_createdOn.TryGetValue(code, out var policyCreatedOn)
        || (policyCreatedOn is { } policy && signalCreatedOn is { } signal && signal < policy);
}
