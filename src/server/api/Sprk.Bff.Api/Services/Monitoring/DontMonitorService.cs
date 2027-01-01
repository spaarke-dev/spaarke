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
/// <para><b>Order.</b> The Decision Record of the request id first: a repeat writes nothing, whatever the flag is now. Then the flag: when it has
/// the value already, only a Decision Record is written, and none when the newest one says the same. Otherwise everything that can refuse the
/// Decision Record is asked, the flag is written, and the Decision Record last.</para>
/// <para><b>A clear</b> baselines the record first, while the flag is on (<see cref="SignalBaseline.BaselineRecordAsync"/>); only Completed goes
/// on. What the pass could not take as the starting point is confirmed by the person, and compared here with this call's own pass. Then the
/// person's rights are asked again, directly before the write.</para>
/// <para><b>Time.</b> The passes of a request have <see cref="PassLimit"/>; a repeat goes on with what is not written yet. From the flag write on
/// the request's own cancellation no longer counts, so that a closed browser does not leave a changed flag without its decision;
/// <see cref="WriteLimit"/> does.</para>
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

    /// <summary>Carries out <paramref name="request"/>. Throws only for the caller's own cancellation, and never once the flag is written.</summary>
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
            using var limit = new CancellationTokenSource(PassLimit, _clock);
            try
            {
                // A record that changed between the read and the write is read and decided again, once.
                return await AttemptAsync(request, confirm, callerToken, limit.Token, ct).ConfigureAwait(false)
                    ?? await AttemptAsync(request, confirm, callerToken, limit.Token, ct).ConfigureAwait(false)
                    ?? new DontMonitorResult(DontMonitorStatus.RecordChanged);
            }
            catch (DecisionRecordRefusedException ex)
            {
                return new DontMonitorResult(ex.IsOtherContent ? DontMonitorStatus.RequestIdUsed
                    : IsForGood(ex.Reason) ? DontMonitorStatus.DecisionRefused
                    : DontMonitorStatus.Unavailable);
            }
            catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
            {
                _logger.LogError("Don't Monitor on {Table} {RecordId} failed ({Fault})", request.Subject.Entity, request.Subject.Id, ex.GetType().Name);
                return new DontMonitorResult(DontMonitorStatus.Unavailable);
            }
        }
    }

    /// <summary>One whole decision; null when the record changed meanwhile and nothing was written.</summary>
    private async Task<DontMonitorResult?> AttemptAsync(
        DontMonitorDecisionRecordRequest request, DontMonitorConfirmation? confirm, string? callerToken, CancellationToken passLimit, CancellationToken ct)
    {
        if (await _decisions.FindDontMonitorDecisionAsync(request, ct).ConfigureAwait(false) is { } recorded)
            return Done(request, changed: false, recorded);

        if (await ReadAsync(request.Subject, ct).ConfigureAwait(false) is not { } record)
            return new DontMonitorResult(DontMonitorStatus.RecordNotFound);

        if (record.Flag == request.DontMonitor)
        {
            if (await _decisions.NewestDontMonitorDecisionAsync(request.Subject, ct).ConfigureAwait(false) is { } newest
                && newest.DontMonitor == request.DontMonitor)
            {
                return Done(request, changed: false, newest.RecordId);
            }

            request = request with { HadTheValue = true };
            var asItIs = await _decisions.PreflightDontMonitorDecisionAsync(request, ct).ConfigureAwait(false);
            return Done(request, changed: false, (await _decisions.WriteDontMonitorDecisionAsync(request, asItIs, ct).ConfigureAwait(false)).RecordId);
        }

        var filing = await _decisions.PreflightDontMonitorDecisionAsync(request, ct).ConfigureAwait(false);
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

            request = request with { Pass = new DontMonitorPassCounts(pass.WillRaise, pass.Refused, pass.Baselined, pass.PassedOver.Count) };
            if (await ReadAsync(request.Subject, ct).ConfigureAwait(false) is not { } after)
                return new DontMonitorResult(DontMonitorStatus.RecordNotFound);
            if (!after.Flag)
                return null;

            record = after;
            filing = await _decisions.PreflightDontMonitorDecisionAsync(request, ct).ConfigureAwait(false);
            var again = await _access.DecideAsync(callerToken, request.Subject.Entity, request.Subject.Id, ct).ConfigureAwait(false);
            if (again.Status != DontMonitorStatus.Ok || again.SystemUserId != request.ConfirmedByUserId)
                return new DontMonitorResult(again.Status == DontMonitorStatus.Ok ? DontMonitorStatus.Unavailable : again.Status);
        }

        ct.ThrowIfCancellationRequested();
        using var limit = new CancellationTokenSource(WriteLimit, _clock);
        try
        {
            await _entities.UpdateIfRowVersionMatchesAsync(
                request.Subject.Entity, request.Subject.Id, record.Version,
                new Dictionary<string, object> { [RecordColumnSets.MonitoringFlagColumn] = request.DontMonitor }, limit.Token).ConfigureAwait(false);
        }
        catch (DBConcurrencyException)
        {
            return null;
        }

        try
        {
            var written = await _decisions.WriteDontMonitorDecisionAsync(request, filing, limit.Token).ConfigureAwait(false);
            return Done(request, changed: true, written.RecordId, pass);
        }
        catch (Exception ex) when (ex is DecisionRecordRefusedException or OperationCanceledException)
        {
            _logger.LogError(
                "Don't Monitor on {Table} {RecordId} was changed to {DontMonitor}, and its Decision Record could not be written ({Fault})",
                request.Subject.Entity, request.Subject.Id, request.DontMonitor, (ex as DecisionRecordRefusedException)?.Reason ?? ex.GetType().Name);
            return new DontMonitorResult(DontMonitorStatus.DecisionNotRecorded);
        }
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

    private static DontMonitorResult Done(DontMonitorDecisionRecordRequest request, bool changed, Guid recordId, SignalBaselineResult? pass = null) =>
        new(DontMonitorStatus.Ok, new DontMonitorResponse(request.DontMonitor, changed, recordId, pass?.Baselined, pass?.PastDue.Count));
}
