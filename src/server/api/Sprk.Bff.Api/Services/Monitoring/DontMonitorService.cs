using System.Data;
using System.Globalization;
using Microsoft.Xrm.Sdk.Query;
using Spaarke.Dataverse;
using Spaarke.Dataverse.Invariants;
using Sprk.Bff.Api.Services.Signals;
using Sprk.Bff.Api.Services.Signals.Actions;

namespace Sprk.Bff.Api.Services.Monitoring;

/// <summary>
/// Sets and clears Don't Monitor on a record for a person the route's filter admitted (spaarke-data-onboarding-r1 task 046): the one writer of
/// the flag besides an import. The flag is written as the application, on the row version that was read, and one Decision Record states the
/// decision.
/// </summary>
/// <remarks>
/// <para><b>Order.</b> The Decision Record of the request id first: a repeat writes nothing, whatever the flag is now. Then everything that can
/// refuse the Decision Record. When the flag has the value already, only a Decision Record is written. Otherwise the request id is looked for once
/// more, the flag is written, and the Decision Record last.</para>
/// <para><b>A second attempt</b> follows a record that changed during the pass, or a flag write that met another row version, which can be the one
/// of this request's own write (<see cref="Progress"/>). It goes on with what this request did before: the counts of its last pass stay in the Decision Record, and nobody can
/// tell who set a flag that has the value after this request tried to write it; the record and the answer say that. An end without a Decision
/// Record is logged, and its answer does not say that nothing was changed.</para>
/// <para><b>A clear</b> baselines the record first, while the flag is on (<see cref="SignalBaseline.BaselineRecordAsync"/>); only Completed goes
/// on. What the pass could not take as the starting point is confirmed by the person, and compared here with this call's own pass. Then the
/// person's rights are asked again.</para>
/// <para><b>Time.</b> The passes of a request have <see cref="PassLimit"/>; a repeat goes on with what is not written yet. From the first flag write
/// on the request's own cancellation no longer counts, so that a closed browser does not leave a changed flag without its decision. Own limits do:
/// <see cref="WriteLimit"/> for a flag write and its Decision Record together, or for the Decision Record alone when the second attempt finds the
/// flag with the value; both limits together for the second attempt's questions.</para>
/// <para>§11: <i>Existing</i> - <c>RecordUpdateService</c> and the other generic writers refuse the flag. <i>Extension</i> - none of them has a
/// reason, a pass or a Decision Record. <i>Cost of doing nothing</i> - a flag that an import set can never be cleared.</para>
/// </remarks>
public sealed class DontMonitorService
{
    internal static readonly TimeSpan PassLimit = TimeSpan.FromSeconds(90);
    internal static readonly TimeSpan WriteLimit = TimeSpan.FromSeconds(30);

    private const string VersionColumn = "versionnumber";

    private readonly IGenericEntityService _entities;
    private readonly DecisionRecordWriter _decisions;
    private readonly DontMonitorAccess _access;
    private readonly RecordBaseline _baseline;
    private readonly TimeProvider _clock;
    private readonly ILogger<DontMonitorService> _logger;

    public DontMonitorService(
        IGenericEntityService entities, DecisionRecordWriter decisions, DontMonitorAccess access, RecordBaseline baseline, TimeProvider clock,
        ILogger<DontMonitorService> logger)
    {
        _entities = entities ?? throw new ArgumentNullException(nameof(entities));
        _decisions = decisions ?? throw new ArgumentNullException(nameof(decisions));
        _access = access ?? throw new ArgumentNullException(nameof(access));
        _baseline = baseline ?? throw new ArgumentNullException(nameof(baseline));
        _clock = clock ?? throw new ArgumentNullException(nameof(clock));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
    }

    /// <summary>Carries out <paramref name="request"/>. Throws only for the caller's own cancellation, and never once the flag write has begun.</summary>
    /// <param name="confirm">What the person confirmed, for a clear.</param>
    /// <param name="callerToken">The person's token, for the questions that are asked as them.</param>
    public async Task<DontMonitorResult> ApplyAsync(
        DontMonitorDecisionRecordRequest request, DontMonitorConfirmation? confirm, string? callerToken, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(request);
        var result = await DecideAsync().ConfigureAwait(false);
        _logger.LogInformation(
            "Don't Monitor={DontMonitor} on {Table} {RecordId}, request {RequestId}: {Status}, changed={Changed}",
            request.DontMonitor, request.Subject.Entity, request.Subject.Id, request.RequestId, result.Status, result.Response?.Changed);
        return result;

        async Task<DontMonitorResult> DecideAsync()
        {
            var progress = new Progress();
            var ended = await TryTwiceAsync(progress).ConfigureAwait(false);
            if (progress.WriteFault is null || ended.Status is DontMonitorStatus.Ok or DontMonitorStatus.DecisionNotRecorded)
                return ended;

            // The one place for every end after a flag write that may have landed: it is logged, and no answer says that nothing was changed.
            _logger.LogError(DecisionRecordEvents.DontMonitorNotAnswered,
                "Whether the write of Don't Monitor={DontMonitor} on {Table} {RecordId} by request {RequestId} landed is not known ({Fault}), and no Decision Record was written ({Status})",
                request.DontMonitor, request.Subject.Entity, request.Subject.Id, request.RequestId, progress.WriteFault, ended.Status);
            return ended.Status == DontMonitorStatus.Unavailable ? ended : new DontMonitorResult(DontMonitorStatus.RecordChanged);
        }

        async Task<DontMonitorResult> TryTwiceAsync(Progress progress)
        {
            using var limit = new CancellationTokenSource(PassLimit, _clock);
            try
            {
                if (await AttemptAsync(request, confirm, callerToken, progress, limit.Token, ct).ConfigureAwait(false) is { } first)
                    return first;

                // A record that changed between the read and the write is read and decided again, once, also for a caller who has
                // gone when the flag write may have landed.
                using var second = new CancellationTokenSource(PassLimit + WriteLimit, _clock);
                return await AttemptAsync(request, confirm, callerToken, progress, limit.Token, progress.WriteFault is null ? ct : second.Token).ConfigureAwait(false)
                    ?? new DontMonitorResult(DontMonitorStatus.RecordChanged);
            }
            catch (DecisionRecordRefusedException ex)
            {
                return new DontMonitorResult(ex.IsOtherContent ? DontMonitorStatus.RequestIdUsed
                    : ex.SubjectIsUnfiled == true ? DontMonitorStatus.RecordUnfiled
                    : ex.SubjectIsUnfiled == false ? DontMonitorStatus.ParentUnfiled
                    : IsForGood(ex.Reason) ? DontMonitorStatus.DecisionRefused
                    : DontMonitorStatus.Unavailable);
            }
            catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested || progress.WriteFault is not null)
            {
                _logger.LogError("Don't Monitor on {Table} {RecordId} failed ({Fault})", request.Subject.Entity, request.Subject.Id, ex.GetType().Name);
                return new DontMonitorResult(DontMonitorStatus.Unavailable);
            }
        }
    }

    /// <summary>What a request has done so far; its second attempt starts from it.</summary>
    private sealed class Progress
    {
        /// <summary>The counts of its last completed pass.</summary>
        public DontMonitorPassCounts? Pass { get; set; }

        /// <summary>The fault of its last flag write that may have landed: it met another row version, somebody else's or the one of this
        /// request's own write, or it was not answered.</summary>
        public string? WriteFault { get; set; }

        /// <summary>What a flag that has the value is for this request: not its change (false), or not known (null).</summary>
        public bool? ChangedWhenFound => WriteFault is null ? false : null;
    }

    /// <summary>One whole decision; null when the record has another row version than the one the pass evaluated, or the flag write met one.</summary>
    /// <param name="ct">The caller's cancellation, or for a second attempt its own limit.</param>
    private async Task<DontMonitorResult?> AttemptAsync(
        DontMonitorDecisionRecordRequest request, DontMonitorConfirmation? confirm, string? callerToken, Progress progress,
        CancellationToken passLimit, CancellationToken ct)
    {
        request = request with { Pass = progress.Pass };
        if (await _decisions.FindDontMonitorDecisionAsync(request, ct).ConfigureAwait(false) is { } recorded)
            return Done(request, progress.ChangedWhenFound, recorded);

        if (await ReadAsync(request.Subject, ct).ConfigureAwait(false) is not { } record)
            return new DontMonitorResult(DontMonitorStatus.RecordNotFound);

        var filing = await _decisions.PreflightDontMonitorDecisionAsync(request, ct).ConfigureAwait(false);
        if (record.Flag == request.DontMonitor)
            return await RecordFoundAsync(request, filing, progress, ct).ConfigureAwait(false);

        SignalBaselineResult? pass = null;
        if (!request.DontMonitor)
        {
            pass = await PassAsync(request.Subject, passLimit, ct).ConfigureAwait(false);
            if (pass.Outcome != SignalBaselineOutcome.Completed)
            {
                return new DontMonitorResult(
                    pass.Outcome == SignalBaselineOutcome.Busy ? DontMonitorStatus.BaselineBusy : DontMonitorStatus.BaselineFailed);
            }

            var readable = await _access.ReadablePoliciesAsync(callerToken, pass.PassedOver, ct).ConfigureAwait(false);
            var shown = new DontMonitorConfirmation(pass.WillRaise, pass.Refused, readable, pass.PassedOver.Count - readable.Count);
            if (shown.IsNeeded && confirm?.Says(shown) != true)
                return new DontMonitorResult(DontMonitorStatus.ConfirmationRequired, Confirm: shown, PastDue: pass.PastDue.Count);

            progress.Pass = new DontMonitorPassCounts(pass.WillRaise, pass.Refused, pass.StandsBaselined, pass.PassedOver.Count);
            request = request with { Pass = progress.Pass };
            if (await ReadAsync(request.Subject, ct).ConfigureAwait(false) is not { } after)
                return new DontMonitorResult(DontMonitorStatus.RecordNotFound);

            var evaluated = record.Version;
            record = after;
            filing = await _decisions.PreflightDontMonitorDecisionAsync(request, ct).ConfigureAwait(false);
            var again = await _access.DecideAsync(callerToken, request.Subject.Entity, request.Subject.Id, ct).ConfigureAwait(false);
            if (again.Status != DontMonitorStatus.Ok || again.SystemUserId != request.ConfirmedByUserId)
                return new DontMonitorResult(again.Status == DontMonitorStatus.Ok ? DontMonitorStatus.Unavailable : again.Status);
            if (!record.Flag)
                return await RecordFoundAsync(request, filing, progress, ct).ConfigureAwait(false);
            if (record.Version != evaluated)
                return null;
        }

        if (await _decisions.FindDontMonitorDecisionAsync(request, ct).ConfigureAwait(false) is { } meanwhile)
            return Done(request, progress.ChangedWhenFound, meanwhile);

        ct.ThrowIfCancellationRequested();
        using var limit = new CancellationTokenSource(WriteLimit, _clock);
        try
        {
            await _entities.UpdateIfRowVersionMatchesAsync(
                request.Subject.Entity, request.Subject.Id, record.Version,
                new Dictionary<string, object> { [RecordColumnSets.MonitoringFlagColumn] = request.DontMonitor }, limit.Token).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            progress.WriteFault = ex.GetType().Name;
            return ex is DBConcurrencyException ? null : new DontMonitorResult(DontMonitorStatus.Unavailable);
        }

        return await RecordChangeAsync(request, filing, limit.Token).ConfigureAwait(false) is { } written
            ? Done(request, changed: true, written, pass)
            : new DontMonitorResult(DontMonitorStatus.DecisionNotRecorded);
    }

    /// <summary>The flag was found with the value: only the Decision Record is written, and it says so. After a flag write that may have landed it
    /// is written as after a change.</summary>
    private async Task<DontMonitorResult> RecordFoundAsync(
        DontMonitorDecisionRecordRequest request, DontMonitorFiling filing, Progress progress, CancellationToken ct)
    {
        var changed = progress.ChangedWhenFound;
        request = request with { FlagChanged = changed };
        if (progress.WriteFault is null)
            return Done(request, changed, (await _decisions.WriteDontMonitorDecisionAsync(request, filing, ct).ConfigureAwait(false)).RecordId);

        using var limit = new CancellationTokenSource(WriteLimit, _clock);
        return await RecordChangeAsync(request, filing, limit.Token).ConfigureAwait(false) is { } written
            ? Done(request, changed, written)
            : new DontMonitorResult(DontMonitorStatus.DecisionNotRecorded);
    }

    /// <summary>
    /// Writes the Decision Record of a flag that changed while the request ran, tried twice at most, and never throws: null when it is not written.
    /// Both tries use the record id derived from the request, so a first try that landed without an answer is found by the second. Each try has
    /// half of <see cref="WriteLimit"/>, also when Dataverse does not answer to its cancellation.
    /// </summary>
    private async Task<Guid?> RecordChangeAsync(DontMonitorDecisionRecordRequest request, DontMonitorFiling filing, CancellationToken limit)
    {
        var fault = nameof(WriteLimit);
        for (var tries = 0; tries < 2 && !limit.IsCancellationRequested; tries++)
        {
            using var half = new CancellationTokenSource(WriteLimit / 2, _clock);
            using var either = CancellationTokenSource.CreateLinkedTokenSource(limit, half.Token);
            try
            {
                return (await _decisions.WriteDontMonitorDecisionAsync(request, filing, either.Token).WaitAsync(either.Token).ConfigureAwait(false)).RecordId;
            }
            catch (Exception ex)
            {
                var refusal = ex as DecisionRecordRefusedException;
                fault = refusal?.Reason ?? ex.GetType().Name;
                if (refusal?.IsOtherContent == true) break;
            }
        }

        _logger.LogError(DecisionRecordEvents.DontMonitorNotRecorded,
            "Don't Monitor on {Table} {RecordId} was changed to {DontMonitor} while request {RequestId} ran, and its Decision Record was not written ({Fault})",
            request.Subject.Entity, request.Subject.Id, request.DontMonitor, request.RequestId, fault);
        return null;
    }

    /// <summary>The pass, within its own limit. A limit that ran out, a refused run and a fault are Failed; a caller who went away is thrown.</summary>
    private async Task<SignalBaselineResult> PassAsync(DecisionRecordRef subject, CancellationToken passLimit, CancellationToken ct)
    {
        using var either = CancellationTokenSource.CreateLinkedTokenSource(ct, passLimit);
        try
        {
            return await _baseline(subject.Entity, subject.Id, either.Token).ConfigureAwait(false);
        }
        catch (Exception ex) when (!ct.IsCancellationRequested)
        {
            _logger.LogError("The baseline of {Table} {RecordId} did not end ({Fault})", subject.Entity, subject.Id, ex.GetType().Name);
            return new SignalBaselineResult(SignalBaselineOutcome.Failed);
        }
    }

    /// <summary>The flag and the row version, read as the application; null when the record is not there. An empty flag is not set.</summary>
    private async Task<(bool Flag, string Version)?> ReadAsync(DecisionRecordRef subject, CancellationToken ct)
    {
        var query = new QueryExpression(subject.Entity) { ColumnSet = new ColumnSet(RecordColumnSets.MonitoringFlagColumn, VersionColumn), TopCount = 1 };
        query.Criteria.AddCondition(subject.Entity + "id", ConditionOperator.Equal, subject.Id);
        if ((await _entities.RetrieveMultipleAsync(query, ct).ConfigureAwait(false)).Entities.FirstOrDefault() is not { } row)
            return null;

        var version = row.GetAttributeValue<long?>(VersionColumn)?.ToString(CultureInfo.InvariantCulture) ?? row.RowVersion;
        return version is null
            ? throw new InvalidOperationException($"{subject.Entity} was read without a row version.")
            : (row.GetAttributeValue<bool?>(RecordColumnSets.MonitoringFlagColumn) == true, version);
    }

    /// <summary>Whether the writer's refusal is one a repeat does not change.</summary>
    private static bool IsForGood(string reason) => reason is DecisionRecordRefusalReason.SubjectUnfileable
        or DecisionRecordRefusalReason.SubjectUnsupported or DecisionRecordRefusalReason.OwnerRefused or DecisionRecordRefusalReason.OwnerMissing
        or DecisionRecordRefusalReason.CoreUnsupported or DecisionRecordRefusalReason.ReviewInvalid
        or DecisionRecordRefusalReason.RecordClassUnderivable;

    private static DontMonitorResult Done(DontMonitorDecisionRecordRequest request, bool? changed, Guid recordId, SignalBaselineResult? pass = null) =>
        new(DontMonitorStatus.Ok, new DontMonitorResponse(request.DontMonitor, changed, recordId, pass?.StandsBaselined, pass?.PastDue.Count));
}
