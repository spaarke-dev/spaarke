using Sprk.Bff.Api.Services.Ai.Nodes;
using Sprk.Bff.Api.Services.Identity;
using Sprk.Bff.Api.Services.Notifications;
using Sprk.Bff.Api.Services.Notifications.Envelopes;
using Sprk.Bff.Api.Telemetry;

namespace Sprk.Bff.Api.Services.Rules.Execution.Outcomes.Notify;

/// <summary>One rules notice to one recipient: what <see cref="RulesNoticeDelivery.DeliverAsync"/> delivers.</summary>
/// <param name="RowId">The deterministic outbox row id (<see cref="NotifyHandler.OutboxRowIdFor"/>).</param>
/// <param name="Recipient">The recipient's systemuser (already resolved to one enabled person by the caller).</param>
/// <param name="Record">The record the notice names and links to; the access check is asked on it.</param>
/// <param name="RuleKey">The rule's key (ids and codes only); empty for a notice that names no rule (<see cref="RulesNoticeEnvelope.TaskUnverifiedOutcomeKind"/>, and those of a docket candidate).</param>
/// <param name="OutcomeKind">The envelope's outcome kind (<see cref="RulesNoticeEnvelope.NotifyOutcomeKind"/>, <see cref="RulesNoticeEnvelope.TaskMissedOutcomeKind"/>, <see cref="RulesNoticeEnvelope.TaskUnverifiedOutcomeKind"/> or one of the three of a docket candidate).</param>
/// <param name="RunId">The run the log lines name.</param>
/// <param name="FinalDelivery">True on the last attempt: a fault is then a counted drop, not a retry.</param>
/// <param name="ExternalFaultIsTransient">
/// Opt-in (uac-r2 411e ruling b; the miss notice sets it): a read of whether the recipient is external that THROWS is a fault, not an answer:
/// before the final delivery it throws <see cref="NotifyTransientFaultException"/> (<see cref="NotifyHandler.Codes.RecipientExternalUnverified"/>),
/// on it the recipient is skipped (fail closed) with that code, which is not a settled refusal. False (the default, the Notify handler): the
/// fault counts as external, as before.
/// </param>
internal sealed record RulesNoticeRequest(
    Guid RowId, Guid Recipient, (string Table, Guid Id) Record, string RuleKey, string OutcomeKind, Guid RunId, bool FinalDelivery,
    bool ExternalFaultIsTransient = false);

/// <summary>
/// THE per-recipient delivery of a rules notice (task 407a's pipeline, extracted unchanged by task 411d; ADR-047: one notification path): the
/// delivered-row lookup, the external skip, the recipient access check on the record the notice names, the outbox row under its deterministic
/// id, then the ping. <see cref="NotifyHandler"/> (a Notify intent's recipients) and the miss sweep's notice (task 411d) both deliver through
/// it, in the same order with the same gates; nothing else writes a rules notice's outbox row (pinned by <c>RulesNoticeOutboxWriterGuardTests</c>).
/// </summary>
/// <remarks>
/// <para><b>Result.</b> Null: delivered (or already delivered). A code: a permanent, coded refusal of this recipient (one of
/// <see cref="NotifyHandler.Codes"/>), already logged and counted (or held in <paramref name="pending"/>). A fault that is not an answer (an
/// access check that could not be made, an outbox write that failed) before the final delivery throws <see cref="NotifyTransientFaultException"/>
/// so the caller retries.</para>
/// <para><b>Logger.</b> The caller's own logger, so each caller's lines keep their category (the Notify handler's lines are unchanged).</para>
/// <para>§11: (1) Existing: <see cref="NotifyHandler"/>'s private <c>DeliverAsync</c>, of which this is that body moved. (2) Extension: a
/// second caller needs the same gates; a copy would be a second notification path (ADR-047), so the body moves here and both call it.
/// (3) Cost of doing nothing: the miss notice either has no access gate or duplicates one (uac-r2 411d ruling, path b).</para>
/// </remarks>
internal sealed class RulesNoticeDelivery
{
    internal const string Producer = NotificationOwnerRefusal.ProducerRulesNotice;

    private readonly ISystemUserIdentityResolver _identities;
    private readonly IServiceScopeFactory _scopes;
    private readonly OutboxService _outbox;
    private readonly SignalRDeliveryService _delivery;
    private readonly ILogger _logger;

    public RulesNoticeDelivery(
        ISystemUserIdentityResolver identities, IServiceScopeFactory scopes, OutboxService outbox, SignalRDeliveryService delivery, ILogger logger)
    {
        _identities = identities ?? throw new ArgumentNullException(nameof(identities));
        _scopes = scopes ?? throw new ArgumentNullException(nameof(scopes));
        _outbox = outbox ?? throw new ArgumentNullException(nameof(outbox));
        _delivery = delivery ?? throw new ArgumentNullException(nameof(delivery));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
    }

    /// <summary>
    /// The external check for a request with <see cref="RulesNoticeRequest.ExternalFaultIsTransient"/>: null when the recipient is not external
    /// (go on), <see cref="NotifyHandler.Codes.RecipientExternal"/> when it is, and, when the read throws, a retry before the final delivery or
    /// <see cref="NotifyHandler.Codes.RecipientExternalUnverified"/> on it. Every skip is the same fail-closed skip as the default path.
    /// </summary>
    private async Task<string?> ExternalFaultAsync(RulesNoticeRequest request, RulesNoticeCounts? pending, CancellationToken ct)
    {
        var user = request.Recipient;
        bool external;
        try
        {
            external = await _identities.IsExternalAsync(user, ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            if (!request.FinalDelivery)
            {
                _logger.LogWarning(
                    "[{Producer}] notice not written ({Code}): whether recipient {RecipientId} is external could not be read ({ExceptionType}); the run is retried (rule {RuleKey}).",
                    Producer, NotifyHandler.Codes.RecipientExternalUnverified, user, ex.GetType().Name, request.RuleKey);
                throw new NotifyTransientFaultException(NotifyHandler.Codes.RecipientExternalUnverified, ex);
            }

            _logger.LogWarning(
                "[{Producer}] notice not written ({Code}): whether recipient {RecipientId} is external could not be read ({ExceptionType}) on the final delivery; skipped (fail closed, rule {RuleKey}).",
                Producer, NotifyHandler.Codes.RecipientExternalUnverified, user, ex.GetType().Name, request.RuleKey);
            Skip();
            return NotifyHandler.Codes.RecipientExternalUnverified;
        }

        if (!external)
            return null;

        Skip();
        return NotifyHandler.Codes.RecipientExternal;

        void Skip()
        {
            NotificationOwnerRefusal.ReportRecipientSkipped(
                _logger, Producer, user, NotificationKind.RulesNotice, NotificationOwnerRefusal.ExternalRecipientCode,
                NotificationOwnerTelemetry.ReasonExternalRecipient, count: pending is null);
            pending?.Skipped(NotificationOwnerTelemetry.ReasonExternalRecipient);
        }
    }

    /// <summary>Delivers one notice to one recipient; see the class remarks for the result.</summary>
    internal async Task<string?> DeliverAsync(RulesNoticeRequest request, RulesNoticeCounts? pending, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(request);
        var (rowId, user, record, ruleKey) = (request.RowId, request.Recipient, request.Record, request.RuleKey);

        // 1b) Already delivered (uac-r2 pass 1): a retry skips a recipient whose row exists, before any re-judging. Only ever a skip.
        if (await AlreadyDeliveredAsync(rowId, user, request.RunId, ruleKey, ct).ConfigureAwait(false))
            return null;

        // 2) External skip: no notices to external users this release; a read that throws counts as external (fail closed). With
        // ExternalFaultIsTransient the throwing read is a fault: retried before the final delivery, a non-settled code on it.
        if (request.ExternalFaultIsTransient)
        {
            var faultCode = await ExternalFaultAsync(request, pending, ct).ConfigureAwait(false);
            if (faultCode is not null)
                return faultCode;
        }
        else if (await NotificationOwnerRefusal.IsExternalOrUnresolvableAsync(_identities, _logger, Producer, user, ct).ConfigureAwait(false))
        {
            NotificationOwnerRefusal.ReportRecipientSkipped(
                _logger, Producer, user, NotificationKind.RulesNotice, NotificationOwnerRefusal.ExternalRecipientCode,
                NotificationOwnerTelemetry.ReasonExternalRecipient, count: pending is null);
            pending?.Skipped(NotificationOwnerTelemetry.ReasonExternalRecipient);
            return NotifyHandler.Codes.RecipientExternal;
        }

        // 3) The recipient access check on the record the notice names, asked now (uac-r2 P2): only Allowed delivers.
        using (var lease = new NotificationRecipientAccessLease(_scopes))
        {
            var access = await NotificationOwnerRefusal.CheckRecipientAccessAsync(lease, _logger, Producer, user, record.Table, record.Id, ct)
                .ConfigureAwait(false);
            if (access != NotificationRecipientDecision.Allowed)
            {
                if (access != NotificationRecipientDecision.Refused && !request.FinalDelivery)
                {
                    // Could not be checked: a fault, not an answer. The run is retried; the drop is counted once, on the final delivery.
                    _logger.LogWarning(
                        "[{Producer}] notice not written ({Code}): the recipient access check for {RecipientId} could not be made; the run is retried (rule {RuleKey}).",
                        Producer, NotificationOwnerRefusal.AccessUnverifiedCode, user, ruleKey);
                    throw new NotifyTransientFaultException(NotifyHandler.Codes.AccessUnverified);
                }

                var refused = NotificationOwnerRefusal.ReportAccessWithheld(_logger, Producer, user, NotificationKind.RulesNotice, access, count: pending is null);
                pending?.Skipped(refused ? NotificationOwnerTelemetry.ReasonAccessRefused : NotificationOwnerTelemetry.ReasonAccessUnverified);
                return refused ? NotifyHandler.Codes.AccessRefused : NotifyHandler.Codes.AccessUnverified;
            }
        }

        // 4) The outbox row FIRST, under the deterministic id of (intent, recipient).
        var envelope = new RulesNoticeEnvelope
        {
            Kind = NotificationKind.RulesNotice,
            RegardingRecordId = record.Id.ToString("D"),
            RegardingRecordType = record.Table,
            RuleKey = ruleKey,
            OutcomeKind = request.OutcomeKind,
        }.Validate();
        try
        {
            await _outbox.WriteAsync(
                user, NotificationKind.RulesNotice, envelope,
                regardingRecordId: envelope.RegardingRecordId, regardingRecordType: envelope.RegardingRecordType,
                expiresAt: null, rowId: rowId, cancellationToken: ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (OutboxService.IsDuplicateRow(ex))
        {
            // A delivery of this run already wrote this recipient's row (the claim admits only this run): delivered, so no second ping.
            _logger.LogInformation(
                "[{Producer}] notice already delivered: outbox row {OutboxRowId} for recipient {RecipientId} exists (run {RunId}, rule {RuleKey}).",
                Producer, rowId, user, request.RunId, ruleKey);
            return null;
        }
        catch (Exception ex) when (NotificationOwnerRefusal.IsOwnerReadRefusal(ex))
        {
            NotificationOwnerRefusal.ReportOwnerReadMissing(_logger, Producer, user, NotificationKind.RulesNotice, ex, count: pending is null);
            pending?.OwnerRefused(NotificationOwnerTelemetry.ReasonOwnerReadMissing);
            return NotifyHandler.Codes.OwnerReadMissing;
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            if (!request.FinalDelivery)
            {
                // A fault, not an answer: the run is retried. The row id is deterministic, so a retry that finds the row written (a create
                // that succeeded but whose answer was lost) reads the duplicate as delivered. Counted once, on the final delivery.
                _logger.LogWarning(
                    "[{Producer}] notice not written ({Code}): the {Kind} outbox write for recipient {RecipientId} failed ({ExceptionType}); the run is retried (rule {RuleKey}).",
                    Producer, NotificationOwnerRefusal.OutboxWriteFailedCode, NotificationKind.RulesNotice, user, ex.GetType().Name, ruleKey);
                throw new NotifyTransientFaultException(NotifyHandler.Codes.OutboxWriteFailed, ex);
            }

            NotificationOwnerRefusal.ReportOutboxWriteFailed(_logger, Producer, user, NotificationKind.RulesNotice, ex, count: pending is null);
            pending?.Skipped(NotificationOwnerTelemetry.ReasonOutboxWriteFailed);
            return NotifyHandler.Codes.OutboxWriteFailed;
        }

        // 5) The ping, AFTER the row (best-effort: SignalRDeliveryService swallows its own faults; the row and the poll carry the truth).
        await _delivery.PingUserAsync(rowId, user, NotificationKind.RulesNotice, ct).ConfigureAwait(false);
        return null;
    }

    /// <summary>
    /// True when this recipient's row is already in the outbox (an earlier delivery wrote it). Only ever a SKIP: a row found means delivered;
    /// not found, or a read that faults, answers false and the caller takes the full path. A fault never skips and never throws (ids and
    /// exception type only are logged); only the caller's cancellation propagates.
    /// </summary>
    private async Task<bool> AlreadyDeliveredAsync(Guid rowId, Guid user, Guid runId, string ruleKey, CancellationToken ct)
    {
        try
        {
            if (!await _outbox.ExistsAsync(rowId, user, ct).ConfigureAwait(false))
                return false;
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            _logger.LogWarning(
                "[{Producer}] notice delivery lookup failed for outbox row {OutboxRowId} recipient {RecipientId} ({ExceptionType}); taking the full path (rule {RuleKey}).",
                Producer, rowId, user, ex.GetType().Name, ruleKey);
            return false;
        }

        _logger.LogInformation(
            "[{Producer}] notice already delivered: outbox row {OutboxRowId} for recipient {RecipientId} exists (run {RunId}, rule {RuleKey}); no recheck, no ping.",
            Producer, rowId, user, runId, ruleKey);
        return true;
    }
}

/// <summary>
/// uac-r2 407c pass 1 K2: the drops one delivery holds back, counted only by <see cref="Flush"/>, when the caller's unit of work settles. An
/// attempt that throws for a retry never flushes, so its drops are not counted twice. (Moved from <see cref="NotifyHandler"/> by task 411d.)
/// </summary>
internal sealed class RulesNoticeCounts
{
    private readonly List<(bool OwnerRefused, string Reason)> _counts = [];

    public void Skipped(string reason) => _counts.Add((false, reason));

    public void OwnerRefused(string reason) => _counts.Add((true, reason));

    public void Flush()
    {
        foreach (var (ownerRefused, reason) in _counts)
        {
            if (ownerRefused)
                NotificationOwnerTelemetry.RecordOwnerRefused(RulesNoticeDelivery.Producer, reason);
            else
                NotificationOwnerTelemetry.RecordRecipientSkipped(RulesNoticeDelivery.Producer, reason);
        }

        _counts.Clear();
    }
}
