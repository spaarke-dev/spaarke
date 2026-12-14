using Microsoft.Extensions.Options;
using Microsoft.Xrm.Sdk;
using NodaTime;
using Spaarke.Dataverse;
using Sprk.Bff.Api.Services.Rules.Admin;
using Sprk.Bff.Api.Services.Rules.Execution;
using Sprk.Bff.Api.Services.Rules.Execution.Outcomes.Notify;

namespace Sprk.Bff.Api.Services.Rules.Sweeps.Miss;

/// <summary>What one miss sweep run did. Ids and codes only (ADR-015).</summary>
/// <param name="Ran">False when a switch stopped the run before any read of a Task.</param>
/// <param name="SwitchCode">Which switch stopped it (<see cref="MissSweepSwitch"/> codes), when <paramref name="Ran"/> is false.</param>
/// <param name="Read">Rows the query returned.</param>
/// <param name="Marked">Tasks marked missed by this run.</param>
/// <param name="Counts">Every row not marked, and every write that did not land, by stable code.</param>
/// <param name="Failed">Writes that should be retried by the next run (a conflict, a fault).</param>
/// <param name="MoreRows">The page budget ran out with rows left: the next run continues.</param>
internal sealed record MissSweepRun(
    bool Ran, string? SwitchCode, int Read, int Marked, IReadOnlyDictionary<string, int> Counts, int Failed, bool MoreRows);

/// <summary>
/// The miss sweep's work (spaarke-rules-engine-r1 task 411b; FR-21, NFR-05; design 8.3): finds the open engine Tasks whose due date has
/// passed in their office's local date and marks each missed through the engine writer's Miss route (task 411a), app-only, as the system.
/// </summary>
/// <remarks>
/// <para><b>Switches (ADR-018; owner 2026-12-14).</b> It runs only when the deployment flag (<see cref="MissSweepOptions.Enabled"/>, default
/// OFF) AND the tenant's kill switches (<see cref="MissSweepSwitch"/>: <c>engine</c> and <c>missSweep</c>) both allow it. Either off: nothing
/// is read and nothing written.</para>
/// <para><b>Which rows.</b> The M6 query (<see cref="MissQuery"/>) narrows to open engine-origin rows due on or before today's UTC date; each row
/// is then decided by <see cref="MissDecision.Decide"/>: only an engine-stamped row this application created for nobody has a zone (K3); a row
/// without a trusted zone is skipped and counted by its <c>ReadOfficeTimeZone</c> code (never UTC); a watch item is counted
/// <see cref="MissDecision.WatchPendingCode"/> and left alone (task 411c decides the watch rule).</para>
/// <para><b>Idempotent and retry-safe.</b> A marked Task is Closed, so a later run never reads it again; the write is bound to the row version and
/// the due date the miss was decided on, and its run id is deterministic over (Task, due date) (<see cref="MissRunId"/>). A conflict or a fault is
/// counted and left for the next run (every 15 minutes).</para>
/// <para><b>Notice (task 411d).</b> Before the mark, each of the Task's slot assignees is told through THE rules notice delivery
/// (<see cref="MissNotifier"/>); the switches stop the notice as well as the mark.</para>
/// <para><b>Identity.</b> Background: app-only reads and writes, no caller, no caller-scoped facts (this sweep reads no facts).</para>
/// <para><b>Placement</b> (bff-extensions.md; design 16.3): the BFF, on the ADR-036 in-process scheduler (<see cref="MissSweepJob"/>); the write
/// is the engine writer's, which lives here; nothing pure is added to Spaarke.Rules.</para>
/// <para>§11: (1) Existing: the <c>IScheduledJob</c> infrastructure, <see cref="EngineEventWriter"/> (the close write), <see cref="EngineEventColumns.ReadOfficeTimeZone"/>,
/// <see cref="DocketingSettingsStore"/>. (2) Extension: each is called unchanged except the writer, which gains the narrow Miss route; no
/// component finds missed Tasks. (3) Cost of doing nothing: missed deadlines go unnoticed (FR-21).</para>
/// </remarks>
internal sealed class MissSweepService
{
    /// <summary>A write the writer refused, by its code (the row changed since the query; counted, never retried blindly).</summary>
    internal const string WriteRefusedPrefix = "miss.write.";

    /// <summary>The write met a row changed since its read: counted, and the next run retries it.</summary>
    internal const string WriteConflictCode = "miss.write.conflict";

    /// <summary>The row was gone when written.</summary>
    internal const string WriteNotFoundCode = "miss.write.not_found";

    /// <summary>
    /// The miss notice met a fault that is not an answer (a contact read, an access check, an outbox write; task 411d): the Task is left
    /// unmarked and the next run retries it, the notice included (its outbox rows are deterministic, so nothing is sent twice).
    /// </summary>
    internal const string NoticeRetryCode = "miss.notice.retry";

    /// <summary>
    /// The notice's final delivery (task 411d): from this many office-local days after the due date, a notice fault is a counted drop and the
    /// Task is marked anyway, so a recipient whose check can never be made does not hold the miss forever (about 96 runs of retries first).
    /// </summary>
    internal const int NoticeRetryDays = 2;

    private readonly IGenericEntityService _dataverse;
    private readonly EngineEventWriter _writer;
    private readonly MissNotifier _notifier;
    private readonly DocketingSettingsStore _settings;
    private readonly MissSweepOptions _options;
    private readonly TimeProvider _time;
    private readonly ILogger<MissSweepService> _logger;

    public MissSweepService(
        IGenericEntityService dataverse,
        EngineEventWriter writer,
        MissNotifier notifier,
        DocketingSettingsStore settings,
        IOptions<MissSweepOptions> options,
        TimeProvider time,
        ILogger<MissSweepService> logger)
    {
        _dataverse = dataverse ?? throw new ArgumentNullException(nameof(dataverse));
        _writer = writer ?? throw new ArgumentNullException(nameof(writer));
        _notifier = notifier ?? throw new ArgumentNullException(nameof(notifier));
        _settings = settings ?? throw new ArgumentNullException(nameof(settings));
        _options = options?.Value ?? throw new ArgumentNullException(nameof(options));
        _time = time ?? throw new ArgumentNullException(nameof(time));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
    }

    /// <summary>Test seam: the settings in force (production: <see cref="DocketingSettingsStore.ReadCurrentAsync"/>).</summary>
    internal Func<CancellationToken, Task<CurrentSettingsRead>>? SettingsSource { get; init; }

    /// <summary>One run. Throws (a failed run) only when the Tasks cannot be listed or the application's identity cannot be read.</summary>
    internal async Task<MissSweepRun> RunAsync(string correlationId, CancellationToken ct)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(correlationId);
        var none = new Dictionary<string, int>(StringComparer.Ordinal);

        if (!_options.Enabled)
            return new MissSweepRun(false, MissSweepSwitch.DeploymentOffCode, 0, 0, none, 0, false);

        var tenant = MissSweepSwitch.Of(await (SettingsSource ?? _settings.ReadCurrentAsync)(ct).ConfigureAwait(false));
        if (!tenant.Allowed)
        {
            _logger.LogInformation("[RULES-MISS] The miss sweep did not run ({Code}): correlation {CorrelationId}.", tenant.ReasonCode, correlationId);
            return new MissSweepRun(false, tenant.ReasonCode, 0, 0, none, 0, false);
        }

        var app = await _dataverse.GetCurrentIdentityIdAsync(ct).ConfigureAwait(false);
        if (app == Guid.Empty)
            throw new InvalidOperationException("miss.app_identity_unknown: the application's own systemuser could not be read; nothing is decided.");

        var now = _time.GetUtcNow();
        var instant = Instant.FromDateTimeOffset(now);
        var latestDue = MissQuery.LatestDue(now);
        var counts = new Dictionary<string, int>(StringComparer.Ordinal);
        int read = 0, marked = 0, failed = 0;
        var more = false;
        Guid? after = null;

        for (var page = 1; ; page++)
        {
            if (page > _options.EffectiveMaxPages)
            {
                more = true;
                break;
            }

            var rows = (await _dataverse.RetrieveMultipleAsync(MissQuery.Page(latestDue, after, _options.EffectivePageSize), ct).ConfigureAwait(false)).Entities;
            foreach (var row in rows)
            {
                read++;
                var verdict = MissDecision.Decide(row, app, instant);
                if (!verdict.Missed)
                {
                    Count(counts, verdict.ReasonCode!);
                    if (verdict.ReasonCode != MissDecision.NotYetDueCode)
                    {
                        _logger.LogInformation("[RULES-MISS] Task {TaskId} not marked missed ({Code}): correlation {CorrelationId}.",
                            row.Id, verdict.ReasonCode, correlationId);
                    }

                    continue;
                }

                // The notice FIRST (task 411d): a notice fault leaves the Task open, so the next run retries both; a mark that does not land
                // after a delivered notice is retried too, and the notice's deterministic outbox row is then found delivered (never sent twice).
                var due = verdict.DueDate!.Value;
                MissNoticeResult notice;
                try
                {
                    notice = await _notifier.NotifyAsync(
                        row, due, MissRunId.For(row.Id, due), verdict.LocalToday!.Value >= due.AddDays(NoticeRetryDays), ct).ConfigureAwait(false);
                }
                catch (NotifyTransientFaultException ex)
                {
                    failed++;
                    Count(counts, NoticeRetryCode);
                    _logger.LogWarning("[RULES-MISS] Task {TaskId} not marked missed ({Code}, {NoticeCode}); the next run retries it: correlation {CorrelationId}.",
                        row.Id, NoticeRetryCode, ex.Code, correlationId);
                    continue;
                }

                foreach (var (code, n) in notice.Counts)
                    counts[code] = counts.GetValueOrDefault(code) + n;

                var result = await MarkAsync(row, verdict, ct).ConfigureAwait(false);
                switch (result.Outcome)
                {
                    case EngineEventWriteOutcome.Written:
                        marked++;
                        _logger.LogInformation("[RULES-MISS] Task {TaskId} marked missed: correlation {CorrelationId}.", row.Id, correlationId);
                        break;
                    case EngineEventWriteOutcome.Conflict:
                        failed++;
                        Count(counts, WriteConflictCode);
                        break;
                    case EngineEventWriteOutcome.NotFound:
                        Count(counts, WriteNotFoundCode);
                        break;
                    default:
                        Count(counts, WriteRefusedPrefix + (result.ReasonCode ?? "refused"));
                        _logger.LogInformation("[RULES-MISS] Task {TaskId} not marked missed ({Code}): correlation {CorrelationId}.",
                            row.Id, result.ReasonCode, correlationId);
                        break;
                }
            }

            if (rows.Count < _options.EffectivePageSize)
                break;
            after = rows[^1].Id;
        }

        _logger.LogInformation(
            "[RULES-MISS] Miss sweep run: {Read} read, {Marked} marked, {Failed} to retry, more rows: {More}; correlation {CorrelationId}.",
            read, marked, failed, more, correlationId);
        return new MissSweepRun(true, null, read, marked, counts, failed, more);
    }

    /// <summary>The miss write through the engine writer's Miss route (task 411a), under the run id of (Task, due date).</summary>
    private Task<EngineEventWriteResult> MarkAsync(Entity row, MissVerdict verdict, CancellationToken ct)
    {
        var due = verdict.DueDate!.Value;
        var stamp = new EngineEventStamp(
            row.GetAttributeValue<string>(EngineEventColumns.RuleKey), row.GetAttributeValue<string>(EngineEventColumns.RuleVersion),
            row.GetAttributeValue<string>(EngineEventColumns.ReleaseId), row.GetAttributeValue<string>(EngineEventColumns.ContentHash));
        return _writer.MarkMissedAsync(
            new EngineRunRoute(EngineRunKind.Miss, MissRunId.For(row.Id, due)), new EngineEventMiss(row.Id, stamp, due, verdict.LocalToday!.Value), ct);
    }

    private static void Count(Dictionary<string, int> counts, string code) => counts[code] = counts.GetValueOrDefault(code) + 1;
}
