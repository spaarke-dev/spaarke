using System.Globalization;
using Microsoft.Extensions.Caching.Distributed;
using Microsoft.Extensions.Options;
using Microsoft.Xrm.Sdk;
using NodaTime;
using Spaarke.Dataverse;
using Sprk.Bff.Api.Services.Rules.Admin;
using Sprk.Bff.Api.Services.Rules.Evaluation;
using Sprk.Bff.Api.Services.Rules.Execution;
using Sprk.Bff.Api.Services.Rules.Execution.Core;
using Sprk.Bff.Api.Services.Rules.Execution.Outcomes.Events;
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
/// is then decided by <see cref="MissDecision.Decide"/>: only a verified engine row has a zone (task 405h); a row
/// without a trusted zone is skipped and counted by its <c>ReadOfficeTimeZone</c> code (never UTC); a watch item is counted
/// <see cref="MissDecision.WatchPendingCode"/> and left alone (owner decision W1: until Q-404-1).</para>
/// <para><b>TaskMissed (task 411c-2; design 8.3, FR-21).</b> After the notice and before the mark, a passed deadline records its TaskMissed
/// Action through <see cref="CompletionActionEnqueuer.RecordMissAsync"/> (the completion Actions' claim and enqueue: one per (Task, due date),
/// filed under the Task's source Action, about the Task's own K3-checked engine right, evaluated once). Deadlines only: the enqueuer
/// reads the class from the release (a Watch rule records nothing, W1). A refusal (no trusted right, a forged claim) is counted and logged, and
/// the Task is still marked: the miss is never held back by the emission. A fault leaves the Task open for the next run, like the notice's, until
/// the final delivery (<see cref="IsFinalDelivery"/>: <see cref="NoticeRetryDays"/> office-local days from the miss's first attempt, E-3, capped
/// at <see cref="FinalDeliveryCapDays"/> from the due date), when it is a counted drop and the Task is marked. Its own switch,
/// <see cref="MissSweepOptions.RecordTaskMissed"/>, defaults OFF (counted <see cref="TaskMissedOffCode"/>; the mark and the notice still run).</para>
/// <para><b>Idempotent and retry-safe.</b> A marked Task is Closed, so a later run never reads it again; the write is bound to the row version and
/// the due date the miss was decided on, and its run id is deterministic over (Task, due date) (<see cref="MissRunId"/>). A conflict or a fault is
/// counted and left for the next run (every 15 minutes).</para>
/// <para><b>Notice (task 411d).</b> Before the mark, each of the Task's slot assignees is told through THE rules notice delivery
/// (<see cref="MissNotifier"/>); the switches stop the notice as well as the mark.</para>
/// <para><b>An overdue Task that is not verified (task 405h; uac-r2, 2026-12-24).</b> It is not marked: no miss notice, no TaskMissed Action, no write of the
/// Task. A person is shown it once: one run row with one review item (<see cref="RunDiagnostics.OverdueTaskUnprovenKind"/>), found again by every later run
/// (<see cref="MissRunId.ReviewItemOf"/>). An item that could not be written is counted (<see cref="UnprovenRetryCode"/>) and tried again by the next run.
/// The item stays when the Task is verified later; the Task is then handled as any other.</para>
/// <para><b>Its notice (task 405ac).</b> Each of its assignees who can read it is told once (<see cref="MissNotifier.TellUnverifiedAsync"/>). The item says so
/// when none of them can be told (<see cref="MissDecision.TaskUnprovenNobodyToldCode"/>), and is written again only when that answer changes. A fault is no
/// answer: it is counted (<see cref="UnverifiedNoticeRetryCode"/>), and the next run asks again. Each answer is remembered per Task and assignee in the
/// distributed cache (<see cref="ToldLifetime"/>, <see cref="NotToldLifetime"/>), so a later run reads the item and at most three cache entries and asks
/// nobody again. The outbox row, not the cache, is what keeps a person from being told twice.</para>
/// <para><b>Notices on a right (task 405d).</b> A Task that <c>RightNotice</c> made keeps standing when its date passes: its people are told once for that date,
/// by the same notice, and the Task is neither marked nor closed and no Action is recorded. That they were told is a run row of its own
/// (<see cref="MissRunId.NoticeToldOf"/>, Completed), written after the notice; a sweep that stops between the two finds the notice delivered.</para>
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
    /// The final delivery (task 411d; E-3, owner 2026-12-16, option b: "two days from first attempt"): from this many office-local days after
    /// the miss's FIRST attempt (<see cref="IsFinalDelivery"/>), a notice fault and a TaskMissed record fault are counted drops and the Task is
    /// marked anyway, so a recipient whose check can never be made does not hold the miss forever. Counted from the first attempt, not the due
    /// date, so a Task first seen long after its due date (a turn-on backlog, a past-due import, a pause) still gets the whole window.
    /// </summary>
    internal const int NoticeRetryDays = 2;

    /// <summary>
    /// E-3's hard cap: from this many office-local days after the DUE date every attempt is final, whatever the first-attempt entry says. The
    /// entry lives in a cache (<see cref="FirstAttemptKeyOf"/>); a lost, evicted or unreadable entry is read as "this is the first attempt" (a
    /// retry, never an earlier drop), so without this bound a cache that keeps losing it would keep a faulting miss open forever. 14 days: a
    /// pause of up to about 12 days still gets the whole window; a Task first seen later than this gets one try, as before E-3.
    /// </summary>
    internal const int FinalDeliveryCapDays = 14;

    /// <summary>The distributed-cache key prefix of a miss's first attempt (E-3); the rest is the miss's run id (<see cref="MissRunId"/>): ids only.</summary>
    internal const string FirstAttemptKeyPrefix = "rules:miss-sweep:first-attempt:";

    /// <summary>One row's read, notice or mark threw (uac-r2 411 pass 1 F2): counted, the run goes on, the next run retries the row.</summary>
    internal const string RowFaultCode = "miss.row.fault";

    /// <summary>Task 411c-2: the TaskMissed record could not be made now (a release read, a create or a submit fault): the Task is left open, retried.</summary>
    internal const string TaskMissedRetryCode = "miss.task_missed.retry";

    /// <summary>Task 411c-2: the TaskMissed record still faulted on the final delivery: a counted drop (Warning), and the Task is marked.</summary>
    internal const string TaskMissedDroppedCode = "miss.task_missed.dropped";

    /// <summary>Task 411c-2: recording the TaskMissed Action is switched off (<see cref="MissSweepOptions.RecordTaskMissed"/>, the default).</summary>
    internal const string TaskMissedOffCode = "miss.task_missed.off";

    /// <summary>Task 411c-2: a TaskMissed refusal that named no code of its own (the enqueuer always names one; kept so a count is never lost).</summary>
    internal const string TaskMissedRefusedCode = "miss.task_missed.refused";

    /// <summary>Task 405h: the review item of an overdue Task that is not verified could not be written: the next run tries again.</summary>
    internal const string UnprovenRetryCode = "miss.task_unproven.retry";

    /// <summary>Task 405ac: telling an assignee of an overdue Task that is not verified met a fault: nothing is settled, and the next run asks again.</summary>
    internal const string UnverifiedNoticeRetryCode = "miss.task_unproven.notice_retry";

    /// <summary>Task 405ac: the distributed-cache key prefix of what telling one assignee came to; the rest is the Task's id and the contact's.</summary>
    internal const string UnverifiedNoticeKeyPrefix = "rules:miss-sweep:unverified-notice:";

    /// <summary>Task 405ac: how long "told" is remembered; after it the outbox row is found and nothing is sent.</summary>
    internal static readonly TimeSpan ToldLifetime = TimeSpan.FromDays(1);

    /// <summary>Task 405ac: how long "cannot be told" is remembered: a person who is given access is told within this time.</summary>
    internal static readonly TimeSpan NotToldLifetime = TimeSpan.FromHours(1);

    /// <summary>Task 405d: the date of a notice on a right has passed; its people were told, now or before. The Task stays open.</summary>
    internal const string RightNoticeToldCode = "miss.right_notice.told";

    /// <summary>Task 405d: the date of a notice on a right has passed and nobody could be told: asked again after <see cref="NotToldLifetime"/>.</summary>
    internal const string RightNoticeNobodyToldCode = "miss.right_notice.nobody_told";

    /// <summary>Task 405d: that the people of a notice were told could not be read or kept: the next run tries again.</summary>
    internal const string RightNoticeRetryCode = "miss.right_notice.retry";

    private const string RememberedTold = "told";
    private const string RememberedNotTold = "not_told";

    /// <summary>The distributed-cache key of the run cursor (uac-r2 411 pass 1 F1).</summary>
    internal const string CursorKey = "rules:miss-sweep:cursor";

    /// <summary>A cursor no run has moved for a week is dropped (the next run starts from the beginning, which is always safe).</summary>
    private static readonly DistributedCacheEntryOptions CursorEntry = new() { SlidingExpiration = TimeSpan.FromDays(7) };

    /// <summary>
    /// How long a first attempt is kept (uac-r2 411c-4 pass 1 (b)): absolute (never slid, so a later run never moves it), to the end of the cap
    /// (the day after <see cref="FinalDeliveryCapDays"/> from the due date, counted from the office-local date it is written on), so the entry
    /// is gone before the cap only by eviction. Never less than the window plus two days: the window ends two office-local dates (24–48 h)
    /// after the attempt. A first attempt is written at most 13 days after the due date (from due + 14 every attempt is final and nothing is
    /// read or recorded), so this is 4 to 14 days.
    /// </summary>
    internal static TimeSpan FirstAttemptLifetime(DateOnly localToday, DateOnly due) =>
        TimeSpan.FromDays(Math.Max(due.AddDays(FinalDeliveryCapDays + 1).DayNumber - localToday.DayNumber, NoticeRetryDays + 2));

    private readonly IGenericEntityService _dataverse;
    private readonly EngineEventWriter _writer;
    private readonly MissNotifier _notifier;
    private readonly CompletionActionEnqueuer _actions;
    private readonly RunRecorder _runs;
    private readonly DocketingSettingsStore _settings;
    private readonly MissSweepOptions _options;
    private readonly TimeProvider _time;
    private readonly ILogger<MissSweepService> _logger;
    private readonly IDistributedCache _cache;

    public MissSweepService(
        IGenericEntityService dataverse,
        EngineEventWriter writer,
        MissNotifier notifier,
        CompletionActionEnqueuer actions,
        RunRecorder runs,
        DocketingSettingsStore settings,
        IOptions<MissSweepOptions> options,
        TimeProvider time,
        IDistributedCache cache,
        ILogger<MissSweepService> logger)
    {
        _dataverse = dataverse ?? throw new ArgumentNullException(nameof(dataverse));
        _writer = writer ?? throw new ArgumentNullException(nameof(writer));
        _notifier = notifier ?? throw new ArgumentNullException(nameof(notifier));
        _actions = actions ?? throw new ArgumentNullException(nameof(actions));
        _runs = runs ?? throw new ArgumentNullException(nameof(runs));
        _settings = settings ?? throw new ArgumentNullException(nameof(settings));
        _options = options?.Value ?? throw new ArgumentNullException(nameof(options));
        _time = time ?? throw new ArgumentNullException(nameof(time));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
        _cache = cache ?? throw new ArgumentNullException(nameof(cache));
    }

    /// <summary>Test seam: the settings in force (production: <see cref="DocketingSettingsStore.ReadCurrentAsync"/>).</summary>
    internal Func<CancellationToken, Task<CurrentSettingsRead>>? SettingsSource { get; init; }

    /// <summary>
    /// One run. Throws (a failed run) only when the settings or the application's identity cannot be read or a page of Tasks cannot be listed;
    /// a fault on one row is counted (<see cref="RowFaultCode"/>) and the run goes on.
    /// </summary>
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

        // uac-r2 411 pass 1 F1: the run starts where the last one stopped (the cursor), so rows the run can never mark cannot hold back the
        // rows after them; a short page wraps the cursor to the start.
        var after = await ReadCursorAsync(correlationId, ct).ConfigureAwait(false);

        // K-10 (uac-r2 on 411c-3): the source Actions' confirmed rights this run has read, so a backlog of misses under one source Action asks
        // once. This run only: a right can change between runs, so nothing outlives it; a fault is never kept.
        var sourceRights = new Dictionary<Guid, Guid?>();

        for (var page = 1; ; page++)
        {
            if (page > _options.EffectiveMaxPages)
            {
                more = true;
                break;
            }

            var rows = (await _dataverse.RetrieveMultipleAsync(MissQuery.Page(latestDue, after, _options.EffectivePageSize, app), ct)
                .ConfigureAwait(false)).Entities;
            foreach (var row in rows)
            {
                read++;
                try
                {
                    switch (await ProcessRowAsync(row, app, instant, counts, sourceRights, correlationId, ct).ConfigureAwait(false))
                    {
                        case RowOutcome.Marked:
                            marked++;
                            break;
                        case RowOutcome.Retry:
                            failed++;
                            break;
                    }
                }
                catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
                {
                    // uac-r2 411 pass 1 F2: one row's fault (its read, its notice, its mark) never aborts the run; the next run retries it.
                    failed++;
                    Count(counts, RowFaultCode);
                    _logger.LogWarning("[RULES-MISS] Task {TaskId} not marked missed ({Code}, {ExceptionType}); the next run retries it: correlation {CorrelationId}.",
                        row.Id, RowFaultCode, ex.GetType().Name, correlationId);
                }
            }

            if (rows.Count < _options.EffectivePageSize)
            {
                after = null;
                break;
            }

            after = rows[^1].Id;
        }

        await WriteCursorAsync(after, correlationId, ct).ConfigureAwait(false);
        _logger.LogInformation(
            "[RULES-MISS] Miss sweep run: {Read} read, {Marked} marked, {Failed} to retry, more rows: {More}; correlation {CorrelationId}.",
            read, marked, failed, more, correlationId);
        return new MissSweepRun(true, null, read, marked, counts, failed, more);
    }

    private enum RowOutcome
    {
        Skipped,
        Marked,
        Retry,
    }

    /// <summary>One row: the decision, then the notice, then the mark. Counts every row not marked by its code.</summary>
    private async Task<RowOutcome> ProcessRowAsync(
        Entity row, Guid app, Instant instant, Dictionary<string, int> counts, Dictionary<Guid, Guid?> sourceRights, string correlationId,
        CancellationToken ct)
    {
        var verdict = MissDecision.Decide(row, app, instant);
        if (verdict.Unproven is { } unproven)
        {
            // The notice first: the item then says what came of it, in one write. Neither holds the other back.
            var (told, retry) = await TellAssigneesAsync(row, app, instant, counts, correlationId, ct).ConfigureAwait(false);
            var shown = await ShowUnprovenAsync(row.Id, unproven, told, instant, counts, correlationId, ct).ConfigureAwait(false);
            return retry ? RowOutcome.Retry : shown;
        }

        if (!verdict.Missed)
        {
            Count(counts, verdict.ReasonCode!);
            if (verdict.ReasonCode == ExecutorCodes.SealRefused)
            {
                // Task 405h: the event of a refused row. An overdue one has its review item and that item's own warning (above).
                EngineRowSeal.VerifyAndLog(row, app, _logger, "miss sweep");
            }
            else if (verdict.ReasonCode != MissDecision.NotYetDueCode)
            {
                _logger.LogInformation("[RULES-MISS] Task {TaskId} not marked missed ({Code}): correlation {CorrelationId}.",
                    row.Id, verdict.ReasonCode, correlationId);
            }

            return RowOutcome.Skipped;
        }

        // E-3 (owner 2026-12-16, option b): the final delivery is counted from this miss's first attempt, kept per run id in the cache, with a
        // hard cap from the due date. One `final` for the notice and the TaskMissed record alike.
        var due = verdict.DueDate!.Value;
        var today = verdict.LocalToday!.Value;
        var runId = MissRunId.For(row.Id, due);
        var first = await ReadFirstAttemptAsync(row.Id, runId, today, due, correlationId, ct).ConfigureAwait(false);
        var final = IsFinalDelivery(today, due, first.Date);

        var outcome = RowOutcome.Retry;
        try
        {
            outcome = await AttemptAsync(row, verdict, runId, app, final, counts, sourceRights, correlationId, ct).ConfigureAwait(false);
            return outcome;
        }
        finally
        {
            // A retry (a coded one, or a fault thrown to the run's per-row catch) starts the window, once: only when the read answered "none".
            if (outcome == RowOutcome.Retry && first.RecordOnRetry && !ct.IsCancellationRequested)
                await RecordFirstAttemptAsync(row.Id, runId, today, due, correlationId, ct).ConfigureAwait(false);
        }
    }

    /// <summary>
    /// Task 405ac: tells each assignee of an overdue Task that is not verified. <c>Told</c>: true when at least one of them has been told, false when it is
    /// settled that none can be, null when neither is known. <c>Retry</c>: a fault was met. One assignee's fault holds no other back.
    /// </summary>
    private async Task<(bool? Told, bool Retry)> TellAssigneesAsync(
        Entity row, Guid app, Instant instant, Dictionary<string, int> counts, string correlationId, CancellationToken ct)
    {
        bool told = false, settled = true, retry = false;
        foreach (var contactId in MissNotifier.SlotContacts(row))
        {
            if (await ReadToldAsync(row.Id, contactId, correlationId, ct).ConfigureAwait(false) is { } remembered)
            {
                told |= remembered;
                continue;
            }

            try
            {
                var (answer, code) = await _notifier.TellUnverifiedAsync(row.Id, contactId, MissRunId.ReviewItemOf(row.Id), app, instant, ct).ConfigureAwait(false);
                if (answer == UnverifiedNoticeAnswer.NotAsked)
                {
                    settled = false;
                    continue;
                }

                if (code is not null)
                {
                    Count(counts, code);
                    _logger.LogInformation("[RULES-MISS] Task {TaskId} is overdue and is not verified; assignee contact {ContactId} is not told ({Code}): correlation {CorrelationId}.",
                        row.Id, contactId, code, correlationId);
                }

                told |= answer == UnverifiedNoticeAnswer.Told;
                await RememberToldAsync(row.Id, contactId, answer == UnverifiedNoticeAnswer.Told, correlationId, ct).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
            {
                settled = false;
                retry = true;
                Count(counts, UnverifiedNoticeRetryCode);
                _logger.LogWarning(
                    "[RULES-MISS] Task {TaskId} is overdue and is not verified; assignee contact {ContactId} could not be told ({Code}, {NoticeCode}, {ExceptionType}); the next run tries again: correlation {CorrelationId}.",
                    row.Id, contactId, UnverifiedNoticeRetryCode, (ex as NotifyTransientFaultException)?.Code, ex.GetType().Name, correlationId);
            }
        }

        return (told ? true : settled ? false : null, retry);
    }

    private static string UnverifiedNoticeKeyOf(Guid taskId, Guid contactId) => $"{UnverifiedNoticeKeyPrefix}{taskId:D}:{contactId:D}";

    /// <summary>Task 405ac: whether this assignee is remembered as told or as one who cannot be; null when nothing readable is kept, and the assignee is then asked again.</summary>
    private async Task<bool?> ReadToldAsync(Guid taskId, Guid contactId, string correlationId, CancellationToken ct)
    {
        try
        {
            return await _cache.GetStringAsync(UnverifiedNoticeKeyOf(taskId, contactId), ct).ConfigureAwait(false) switch
            {
                RememberedTold => true,
                RememberedNotTold => false,
                _ => null,
            };
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            _logger.LogWarning("[RULES-MISS] Task {TaskId}: whether contact {ContactId} was told could not be read ({ExceptionType}); asked again: correlation {CorrelationId}.",
                taskId, contactId, ex.GetType().Name, correlationId);
            return null;
        }
    }

    /// <summary>Task 405ac: remembers what telling this assignee came to. A write fault is logged by type: the next run asks again.</summary>
    private async Task RememberToldAsync(Guid taskId, Guid contactId, bool told, string correlationId, CancellationToken ct)
    {
        try
        {
            var entry = new DistributedCacheEntryOptions { AbsoluteExpirationRelativeToNow = told ? ToldLifetime : NotToldLifetime };
            await _cache.SetStringAsync(UnverifiedNoticeKeyOf(taskId, contactId), told ? RememberedTold : RememberedNotTold, entry, ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            _logger.LogWarning("[RULES-MISS] Task {TaskId}: whether contact {ContactId} was told could not be kept ({ExceptionType}); the next run asks again: correlation {CorrelationId}.",
                taskId, contactId, ex.GetType().Name, correlationId);
        }
    }

    /// <summary>
    /// Task 405h: the one review item of an overdue Task that is not verified. An item that is there is left as it is, unless what
    /// <paramref name="told"/> settles is not what it says (task 405ac). A fault never leaves this method: it is counted, and the next run tries again. Ids and
    /// codes only.
    /// </summary>
    private async Task<RowOutcome> ShowUnprovenAsync(
        Guid taskId, UnprovenTask unproven, bool? told, Instant instant, Dictionary<string, int> counts, string correlationId, CancellationToken ct)
    {
        var runId = MissRunId.ReviewItemOf(taskId);
        try
        {
            var item = RunDiagnostics.OverdueTaskUnproven(taskId, nobodyTold: told == false);
            var stored = await _runs.ReadAsync(runId, ct).ConfigureAwait(false);
            var written = false;
            if (stored is not { IsIntact: true, Status: RulesRunStatus.Failed, State.Diagnostics: { } kept }
                || !kept.Any(d => d.Kind == item.Kind && (told is null || d.Code == item.Code)))
            {
                var seed = new RulesRunState
                {
                    RunId = runId,
                    ActionEventId = taskId,
                    RightId = Guid.Empty, // none: the Task's own is not proven, and the item names the Task
                    PassKey = MissRunId.ReviewItemPassKey,
                    AsOf = RulesRunState.FormatDate(instant.InUtc().Date),
                    EvaluatedAt = RulesRunState.FormatInstant(instant),
                };
                var state = stored?.State ?? (await _runs.StartAsync(seed, correlationId, ct).ConfigureAwait(false)).State;
                state.Status = RulesRunStatus.Failed;
                state.ErrorCode = MissDecision.TaskUnprovenCode;
                state.Diagnostics = [item];
                if (await _runs.FinishAsync(state, ct).ConfigureAwait(false) != RunWriteOutcome.Written)
                    throw new InvalidOperationException($"The review item {runId} was not written.");
                written = true;
            }

            Count(counts, MissDecision.TaskUnprovenCode);
            if (told == false)
                Count(counts, MissDecision.TaskUnprovenNobodyToldCode);
            _logger.Log(written ? LogLevel.Warning : LogLevel.Information,
                "[RULES-MISS] Task {TaskId} is overdue and is not verified ({Code}, {Reason}); it is not marked; run {RunId} holds the review item: correlation {CorrelationId}.",
                taskId, told == false ? MissDecision.TaskUnprovenNobodyToldCode : MissDecision.TaskUnprovenCode, unproven.Reason, runId, correlationId);
            return RowOutcome.Skipped;
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            Count(counts, UnprovenRetryCode);
            _logger.LogWarning(
                "[RULES-MISS] Task {TaskId} is overdue and is not verified ({Code}, {Reason}); its review item could not be written ({ExceptionType}); the next run tries again: correlation {CorrelationId}.",
                taskId, UnprovenRetryCode, unproven.Reason, ex.GetType().Name, correlationId);
            return RowOutcome.Retry;
        }
    }

    /// <summary>
    /// E-3: whether this attempt is the final delivery. Final from <see cref="FinalDeliveryCapDays"/> office-local days after the due date
    /// whatever the cache says (the bound); otherwise only with a first attempt on record, from <see cref="NoticeRetryDays"/> days after it. No
    /// first attempt (none yet, lost, evicted, unreadable) is never final below the cap: a retry, never an earlier drop. A first attempt is
    /// never taken as earlier than the day after the due date (the first day a miss can be decided), so a stray stored date cannot drop early.
    /// </summary>
    internal static bool IsFinalDelivery(DateOnly localToday, DateOnly due, DateOnly? firstAttempt)
    {
        if (localToday >= due.AddDays(FinalDeliveryCapDays))
            return true;
        if (firstAttempt is not { } first)
            return false;

        var earliest = due.AddDays(1);
        return localToday >= (first < earliest ? earliest : first).AddDays(NoticeRetryDays);
    }

    /// <summary>The cache key of a miss's first attempt: the miss's run id (<see cref="MissRunId"/>, over (Task, due date)), ids only.</summary>
    internal static string FirstAttemptKeyOf(Guid missRunId) => FirstAttemptKeyPrefix + missRunId.ToString("D");

    /// <summary>A miss's first attempt as read: its office-local date (none: this is the first), and whether a retry now should record it.</summary>
    private readonly record struct FirstAttempt(DateOnly? Date, bool RecordOnRetry);

    /// <summary>
    /// E-3: the first attempt of this miss. Past the cap nothing is read (final anyway). A read fault is "none" and records nothing (it never
    /// moves a kept first attempt later; the cap bounds it); a malformed entry is "none" and is replaced on a retry. A date later than today is
    /// malformed too (uac-r2 411c-4 pass 1 (a)): the sweep never writes one, and kept it would hold the miss open to the cap (or, near
    /// <see cref="DateOnly.MaxValue"/>, throw in the window arithmetic on every run). Logged by type only.
    /// </summary>
    private async Task<FirstAttempt> ReadFirstAttemptAsync(
        Guid taskId, Guid runId, DateOnly localToday, DateOnly due, string correlationId, CancellationToken ct)
    {
        if (localToday >= due.AddDays(FinalDeliveryCapDays))
            return new FirstAttempt(null, false);

        try
        {
            var stored = await _cache.GetStringAsync(FirstAttemptKeyOf(runId), ct).ConfigureAwait(false);
            if (stored is null)
                return new FirstAttempt(null, true);
            return DateOnly.TryParseExact(stored, FirstAttemptFormat, CultureInfo.InvariantCulture, DateTimeStyles.None, out var date) && date <= localToday
                ? new FirstAttempt(date, false)
                : new FirstAttempt(null, true);
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            _logger.LogWarning("[RULES-MISS] Task {TaskId}: its first attempt could not be read ({ExceptionType}); not the final delivery below the cap: correlation {CorrelationId}.",
                taskId, ex.GetType().Name, correlationId);
            return new FirstAttempt(null, false);
        }
    }

    /// <summary>E-3: records <paramref name="localToday"/> as this miss's first attempt. A write fault is logged by type: the next run counts from itself.</summary>
    private async Task RecordFirstAttemptAsync(Guid taskId, Guid runId, DateOnly localToday, DateOnly due, string correlationId, CancellationToken ct)
    {
        try
        {
            var entry = new DistributedCacheEntryOptions { AbsoluteExpirationRelativeToNow = FirstAttemptLifetime(localToday, due) };
            await _cache.SetStringAsync(FirstAttemptKeyOf(runId), localToday.ToString(FirstAttemptFormat, CultureInfo.InvariantCulture), entry, ct)
                .ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            _logger.LogWarning("[RULES-MISS] Task {TaskId}: its first attempt could not be recorded ({ExceptionType}); the next run counts from itself, up to the cap: correlation {CorrelationId}.",
                taskId, ex.GetType().Name, correlationId);
        }
    }

    private const string FirstAttemptFormat = "yyyy-MM-dd";

    /// <summary>One attempt at a decided miss: the notice, the TaskMissed record, the mark.</summary>
    private async Task<RowOutcome> AttemptAsync(
        Entity row, MissVerdict verdict, Guid runId, Guid app, bool final, Dictionary<string, int> counts, Dictionary<Guid, Guid?> sourceRights,
        string correlationId, CancellationToken ct)
    {
        if (EngineRowSeal.Verify(row, app).Verified is { } own && RightNoticeKinds.IsNotice(own))
            return await TellRightNoticeAsync(row, verdict, runId, app, final, counts, correlationId, ct).ConfigureAwait(false);

        // The notice FIRST (task 411d): a notice fault leaves the Task open, so the next run retries both; a mark that does not land
        // after a delivered notice is retried too, and the notice's deterministic outbox row is then found delivered (never sent twice).
        var due = verdict.DueDate!.Value;
        MissNoticeResult notice;
        try
        {
            notice = await _notifier.NotifyAsync(row, due, runId, app, final, ct).ConfigureAwait(false);
        }
        catch (NotifyTransientFaultException ex)
        {
            Count(counts, NoticeRetryCode);
            _logger.LogWarning("[RULES-MISS] Task {TaskId} not marked missed ({Code}, {NoticeCode}); the next run retries it: correlation {CorrelationId}.",
                row.Id, NoticeRetryCode, ex.Code, correlationId);
            return RowOutcome.Retry;
        }

        foreach (var (code, n) in notice.Counts)
            counts[code] = counts.GetValueOrDefault(code) + n;

        if (!await RecordTaskMissedAsync(row.Id, due, final, counts, sourceRights, correlationId, ct).ConfigureAwait(false))
            return RowOutcome.Retry;

        var result = await MarkAsync(row, verdict, ct).ConfigureAwait(false);
        switch (result.Outcome)
        {
            case EngineEventWriteOutcome.Written:
                _logger.LogInformation("[RULES-MISS] Task {TaskId} marked missed: correlation {CorrelationId}.", row.Id, correlationId);
                return RowOutcome.Marked;
            case EngineEventWriteOutcome.Conflict:
                Count(counts, WriteConflictCode);
                return RowOutcome.Retry;
            case EngineEventWriteOutcome.NotFound:
                Count(counts, WriteNotFoundCode);
                return RowOutcome.Skipped;
            default:
                Count(counts, WriteRefusedPrefix + (result.ReasonCode ?? "refused"));
                _logger.LogInformation("[RULES-MISS] Task {TaskId} not marked missed ({Code}): correlation {CorrelationId}.",
                    row.Id, result.ReasonCode, correlationId);
                return RowOutcome.Skipped;
        }
    }

    /// <summary>
    /// Task 405d: tells the people of a notice on a right that its date passed, once for that date, and writes nothing to the Task. Told: the mark is kept, and
    /// nothing is sent for the date again. Nobody could be told: no mark, and it is asked again after <see cref="NotToldLifetime"/>. A fault is a retry.
    /// </summary>
    private async Task<RowOutcome> TellRightNoticeAsync(
        Entity row, MissVerdict verdict, Guid runId, Guid app, bool final, Dictionary<string, int> counts, string correlationId, CancellationToken ct)
    {
        var due = verdict.DueDate!.Value;
        var markId = MissRunId.NoticeToldOf(row.Id, due);
        try
        {
            var stored = await _runs.ReadAsync(markId, ct).ConfigureAwait(false);
            if (stored is { Status: RulesRunStatus.Completed } && RunRecorder.IsTrustedRunOf(stored, row.Id, Guid.Empty, MissRunId.NoticeToldPassKey(due)))
            {
                Count(counts, RightNoticeToldCode);
                return RowOutcome.Skipped;
            }

            if (await ReadToldAsync(row.Id, markId, correlationId, ct).ConfigureAwait(false) == false)
            {
                Count(counts, RightNoticeNobodyToldCode);
                return RowOutcome.Skipped;
            }

            var notice = await _notifier.NotifyAsync(row, due, runId, app, final, ct).ConfigureAwait(false);
            foreach (var (code, n) in notice.Counts)
                counts[code] = counts.GetValueOrDefault(code) + n;
            if (notice.Delivered == 0)
            {
                await RememberToldAsync(row.Id, markId, told: false, correlationId, ct).ConfigureAwait(false);
                Count(counts, RightNoticeNobodyToldCode);
                return RowOutcome.Skipped;
            }

            var now = _time.GetUtcNow();
            var seed = new RulesRunState
            {
                RunId = markId,
                ActionEventId = row.Id,
                RightId = Guid.Empty, // no run of the right: the mark is about the Task
                PassKey = MissRunId.NoticeToldPassKey(due),
                AsOf = RulesRunState.FormatDate(Instant.FromDateTimeOffset(now).InUtc().Date),
                EvaluatedAt = RulesRunState.FormatInstant(Instant.FromDateTimeOffset(now)),
            };
            var state = stored?.State ?? (await _runs.StartAsync(seed, correlationId, ct).ConfigureAwait(false)).State;
            state.Status = RulesRunStatus.Completed;
            if (await _runs.FinishAsync(state, ct).ConfigureAwait(false) != RunWriteOutcome.Written)
                throw new InvalidOperationException($"The mark {markId} was not written.");

            Count(counts, RightNoticeToldCode);
            _logger.LogInformation("[RULES-MISS] Task {TaskId}: a notice on a right past its date; {Delivered} told, the Task stays open ({Code}): correlation {CorrelationId}.",
                row.Id, notice.Delivered, RightNoticeToldCode, correlationId);
            return RowOutcome.Skipped;
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            Count(counts, RightNoticeRetryCode);
            _logger.LogWarning(
                "[RULES-MISS] Task {TaskId}: a notice on a right past its date; its people could not be told or the mark not kept ({Code}, {NoticeCode}, {ExceptionType}); the next run tries again: correlation {CorrelationId}.",
                row.Id, RightNoticeRetryCode, (ex as NotifyTransientFaultException)?.Code, ex.GetType().Name, correlationId);
            return RowOutcome.Retry;
        }
    }

    /// <summary>
    /// Task 411c-2: the TaskMissed Action of this miss (<see cref="CompletionActionEnqueuer.RecordMissAsync"/>). False when the Task must stay
    /// open for the next run (a fault before the final delivery); true otherwise, the refusals and the W1 watch hold counted by their code.
    /// </summary>
    private async Task<bool> RecordTaskMissedAsync(
        Guid taskId, DateOnly due, bool final, Dictionary<string, int> counts, Dictionary<Guid, Guid?> sourceRights, string correlationId,
        CancellationToken ct)
    {
        if (!_options.RecordTaskMissed)
        {
            Count(counts, TaskMissedOffCode);
            return true;
        }

        CompletionRecordResult recorded;
        try
        {
            recorded = await _actions.RecordMissAsync(new MissedTask(taskId, due, MissRunId.For(taskId, due)), correlationId, sourceRights, ct)
                .ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            _logger.LogWarning("[RULES-MISS] Task {TaskId}: the TaskMissed record faulted ({ExceptionType}): correlation {CorrelationId}.",
                taskId, ex.GetType().Name, correlationId);
            recorded = new CompletionRecordResult(CompletionRecordState.Unavailable);
        }

        switch (recorded.State)
        {
            case CompletionRecordState.Enqueued:
                if (recorded.Code is { } recordedCode)
                    Count(counts, recordedCode); // recorded beside a squatted key (claim_untrusted): counted as well as logged
                return true;
            case CompletionRecordState.Unavailable when !final:
                Count(counts, TaskMissedRetryCode);
                _logger.LogWarning("[RULES-MISS] Task {TaskId} not marked missed ({Code}, {RecordCode}); the next run retries it: correlation {CorrelationId}.",
                    taskId, TaskMissedRetryCode, recorded.Code, correlationId);
                return false;
            case CompletionRecordState.Unavailable:
                Count(counts, TaskMissedDroppedCode);
                _logger.LogWarning("[RULES-MISS] Task {TaskId}: no TaskMissed Action on the final delivery ({Code}, {RecordCode}); marked anyway: correlation {CorrelationId}.",
                    taskId, TaskMissedDroppedCode, recorded.Code, correlationId);
                return true;
            default:
                // A refusal or the W1 watch hold: counted and logged by the enqueuer (ids and codes only); the miss itself is still marked.
                Count(counts, recorded.Code ?? TaskMissedRefusedCode);
                return true;
        }
    }

    /// <summary>
    /// The id the last run stopped after (uac-r2 411 pass 1 F1), kept in the distributed cache (Redis in the BFF), which only the run holding
    /// the job's lease writes. None, unreadable or malformed: start from the beginning (a full pass is always safe; logged by type only).
    /// </summary>
    private async Task<Guid?> ReadCursorAsync(string correlationId, CancellationToken ct)
    {
        try
        {
            var stored = await _cache.GetStringAsync(CursorKey, ct).ConfigureAwait(false);
            return Guid.TryParse(stored, out var id) && id != Guid.Empty ? id : null;
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            _logger.LogWarning("[RULES-MISS] The miss sweep cursor could not be read ({ExceptionType}); starting from the beginning: correlation {CorrelationId}.",
                ex.GetType().Name, correlationId);
            return null;
        }
    }

    /// <summary>Where the next run starts: after <paramref name="after"/>, or the beginning (null: the run reached the end and wraps).</summary>
    private async Task WriteCursorAsync(Guid? after, string correlationId, CancellationToken ct)
    {
        try
        {
            if (after is { } id)
                await _cache.SetStringAsync(CursorKey, id.ToString("D"), CursorEntry, ct).ConfigureAwait(false);
            else
                await _cache.RemoveAsync(CursorKey, ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            _logger.LogWarning("[RULES-MISS] The miss sweep cursor could not be written ({ExceptionType}); the next run starts from the last kept cursor: correlation {CorrelationId}.",
                ex.GetType().Name, correlationId);
        }
    }

    /// <summary>The miss write through the engine writer's Miss route (task 411a), under the run id of (Task, due date).</summary>
    private Task<EngineEventWriteResult> MarkAsync(Entity row, MissVerdict verdict, CancellationToken ct)
    {
        var due = verdict.DueDate!.Value;
        return _writer.MarkMissedAsync(
            new EngineRunRoute(EngineRunKind.Miss, MissRunId.For(row.Id, due)), new EngineEventMiss(row.Id, verdict.Stamp!, due, verdict.LocalToday!.Value), ct);
    }

    private static void Count(Dictionary<string, int> counts, string code) => counts[code] = counts.GetValueOrDefault(code) + 1;
}
