using Microsoft.Extensions.DependencyInjection;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Query;
using Spaarke.Dataverse;
using Spaarke.Dataverse.Onboarding;
using Spaarke.Scheduling;
using Sprk.Bff.Api.Services.Dataverse;

namespace Sprk.Bff.Api.Services.Workspace;

// ─────────────────────────────────────────────────────────────────────────────
// Configuration
// ─────────────────────────────────────────────────────────────────────────────

/// <summary>
/// Configuration options for the <see cref="TodoGenerationService"/>.
/// Binds from appsettings.json section "TodoGeneration".
/// </summary>
public sealed class TodoGenerationOptions
{
    public const string SectionName = "TodoGeneration";

    /// <summary>
    /// Interval between successive runs in hours. Default: 24. Since task 152 (ADR-052 §1 migration to
    /// <see cref="IScheduledJob"/>) this and <see cref="StartHourUtc"/> compile to the job's cron schedule at startup
    /// (<see cref="TodoGenerationService.BuildCronSchedule"/>); a change needs a restart.
    /// </summary>
    public int IntervalHours { get; set; } = 24;

    /// <summary>UTC hour at which the first run of the day fires (0-23). Default: 2 (2 AM UTC).</summary>
    public int StartHourUtc { get; set; } = 2;

    /// <summary>Number of days before a deadline that triggers a to-do. Default: 14.</summary>
    public int DeadlineWindowDays { get; set; } = 14;

    /// <summary>Budget utilization percentage threshold that triggers a to-do. Default: 85.</summary>
    public decimal BudgetAlertThresholdPercent { get; set; } = 85m;

    /// <summary>
    /// Feature gate for event-sourced To Do generation — Rules 1 (overdue events) and
    /// 3 (deadline proximity), which read <c>sprk_event</c>. Default <c>false</c> =
    /// <b>dry-run</b>: the rules query real events (via <see cref="IEventDataverseService"/>)
    /// and LOG how many To Dos they would create, but create none — so an operator can
    /// validate first-run volume, the same-name dedupe, and notification side-effects
    /// before enabling. Set <c>true</c> to create for real.
    /// <para>
    /// Introduced by smart-todo-r5 (2026-08-17, "Option A gated") to fix the latent bug
    /// where Rules 1 &amp; 3 routed event queries through the composite
    /// <c>IDataverseService</c> whose <c>QueryEventsAsync</c> is a silent-empty stub, so
    /// they produced ZERO To Dos. See
    /// <c>projects/smart-todo-r5/notes/INBOUND-event-sourced-todo-generation-broken.md</c>.
    /// </para>
    /// </summary>
    public bool EnableEventSourcedGeneration { get; set; } = false;
}

// ─────────────────────────────────────────────────────────────────────────────
// Internal models used only within this service
// ─────────────────────────────────────────────────────────────────────────────

/// <summary>
/// Lightweight representation of a matter record used for budget-alert scanning.
/// </summary>
internal sealed class MatterScanRecord
{
    public Guid Id { get; init; }
    public string Name { get; init; } = string.Empty;
    public decimal UtilizationPercent { get; init; }

    /// <summary>Data onboarding task 016: the landing batch lookup, for <see cref="MigrationGuard"/>.</summary>
    public Guid? ImportBatchId { get; init; }
}

/// <summary>
/// Lightweight representation of an invoice record used for pending-invoice scanning.
/// </summary>
internal sealed class InvoiceScanRecord
{
    public Guid Id { get; init; }
    public string Name { get; init; } = string.Empty;

    /// <summary>Data onboarding task 016 (E-4): the batch lookup, for <see cref="MigrationGuard"/>; null where the column is absent.</summary>
    public Guid? ImportBatchId { get; init; }
}

/// <summary>
/// Lightweight representation of a task record used for assigned-task scanning.
/// </summary>
internal sealed class TaskScanRecord
{
    public Guid Id { get; init; }
    public string Subject { get; init; } = string.Empty;

    /// <summary>Task 152: the source event's assigned contact — Rule 5's triggering person.</summary>
    public Guid? AssignedToContactId { get; init; }

    /// <summary>Data onboarding task 016: the landing batch lookup, for <see cref="MigrationGuard"/>.</summary>
    public Guid? ImportBatchId { get; init; }

    /// <summary>Data onboarding task 016: <c>sprk_source</c> (4 = Migration), for <see cref="MigrationGuard"/>.</summary>
    public int? Source { get; init; }
}

// ─────────────────────────────────────────────────────────────────────────────
// Service
// ─────────────────────────────────────────────────────────────────────────────

/// <summary>
/// Scheduled job (<see cref="IScheduledJob"/>, ADR-036) that auto-generates <c>sprk_todo</c>
/// records for actionable conditions.
/// </summary>
/// <remarks>
/// <para>
/// Runs daily at the configured start hour (default 02:00 UTC; <c>TodoGeneration:StartHourUtc</c> /
/// <c>TodoGeneration:IntervalHours</c> compile to the cron schedule). <b>Migrated from a hand-rolled
/// <c>PeriodicTimer</c> <c>BackgroundService</c> by unified-access-control-r2 task 152</b> — ADR-052 §1 requires an
/// existing timer service to migrate when a PR changes its behaviour, and task 152 does (Assigned To). Under
/// <c>ScheduledJobHost</c> the run is dispatched ONCE per schedule across instances (ADR-036 A1 distributed lease):
/// the old timer ran on every BFF instance, so a scaled-out BFF raced itself past the same-name dedupe.
/// </para>
/// <para>
/// <b>Who each to-do is FOR</b> (task 152, #1044 split agreed with word-add-in-r1): Created By is the BFF
/// application user for every to-do this job creates, so the job fills <c>sprk_assignedto</c> through
/// <see cref="AssignedToDefaults"/> — the triggering person (Rule 5: the source event's assigned contact), else the
/// regarding parent's responsible internal contact, else blank with <c>todo_unassigned</c>. Never a team, never an
/// email match.
/// </para>
///
/// <para><strong>Rules (5 total)</strong></para>
/// <list type="number">
///   <item>Overdue events → "Overdue: {event name}" (regarding: <c>sprk_event</c>)</item>
///   <item>Budget &gt;85% utilization → "Budget Alert: {matter name}" (regarding: <c>sprk_matter</c>)</item>
///   <item>Deadline within 14 days → "Deadline: {event name} (due {date})" (regarding: <c>sprk_event</c>)</item>
///   <item>Invoices under review → "Invoice Pending: {invoice name}" (regarding: <c>sprk_invoice</c>), one per eligible approver, only with eBilling on (ebilling-r1 EB-D-278)</item>
///   <item>Assigned tasks → "Assigned: {task subject}" (standalone, no regarding)</item>
/// </list>
///
/// <para><strong>Output entity</strong>: <c>sprk_todo</c> (first-class custom entity per
/// smart-todo-decoupling-r3 D-1). Previously created <c>sprk_event</c> records with
/// <c>sprk_todoflag=true</c>; that legacy model was removed in r3 Phase 1.
/// All regarding associations go through <see cref="TodoRegardingBuilder"/> which
/// enforces ADR-024 (one specific lookup + 4 resolver fields, set atomically).</para>
///
/// <para><strong>Idempotency</strong>: Before creating a to-do, the service queries
/// <c>sprk_todo</c> for an existing record with the same name, in any status (Rule 4: the same invoice and assignee).
/// If a match is found the item is skipped.</para>
///
/// <para><strong>Error handling</strong>: Each candidate is wrapped in its own try/catch.
/// A single failure never blocks the remaining items. Cancellation of the run is not a failure: it propagates out of
/// every rule (task 097 round 11) instead of being logged once per remaining candidate.</para>
///
/// <para>Placement (ADR-052): stays in the BFF — B2 (uses BFF domain code: TodoRegardingBuilder, CoreAncestorResolver),
/// B3 (low volume, once a day, same identity and release cadence). Registered with <c>AddScheduledJob</c> in
/// <see cref="Infrastructure.DI.WorkspaceModule"/>.</para>
/// <para>Per ADR-024: All regarding fields applied via <see cref="TodoRegardingBuilder"/>.</para>
/// </remarks>
public sealed class TodoGenerationService : IScheduledJob
{
    /// <summary>The scheduled job id (ADR-036).</summary>
    public const string JobIdConstant = "todo-generation";

    // ──────────────────────────────────────────────────────────────────────────
    // Dataverse field / value constants for sprk_todo
    // ──────────────────────────────────────────────────────────────────────────

    /// <summary>Logical name of the to-do entity.</summary>
    internal const string EntityTodo = "sprk_todo";

    /// <summary>Primary name field on sprk_todo.</summary>
    private const string FieldTodoName = "sprk_name";

    /// <summary>Rich-notes field on sprk_todo (replaces legacy sprk_eventtodo.sprk_todonotes).</summary>
    private const string FieldTodoNotes = "sprk_notes";

    /// <summary>Due-date field on sprk_todo.</summary>
    private const string FieldTodoDueDate = "sprk_duedate";

    /// <summary>Priority score (0-100) on sprk_todo.</summary>
    private const string FieldTodoPriorityScore = "sprk_priorityscore";

    /// <summary>Effort score (0-100) on sprk_todo.</summary>
    private const string FieldTodoEffortScore = "sprk_effortscore";

    /// <summary>Owner attribute (User/Team) on sprk_todo.</summary>
    private const string FieldOwnerId = "ownerid";

    /// <summary>
    /// Status reason values for sprk_todo — verified against the LIVE option set (spaarkedev1, 2026-10-05, task 097)
    /// and src/solutions/SpaarkeCore/entities/sprk_todo/entity-schema.md: Open 1 / In Progress 659490001 (Active),
    /// Completed 2 / Dismissed 659490002 (Inactive). Dismissed was 3, a value that does not exist.
    /// </summary>
    internal const int StatusCodeOpen = 1;                 // Active
    internal const int StatusCodeInProgress = 659490001;   // Active
    internal const int StatusCodeCompleted = 2;            // Inactive
    internal const int StatusCodeDismissed = 659490002;    // Inactive

    /// <summary>
    /// Event statuses Rules 1 and 3 never generate a To Do for, excluded IN the query (review F5): everything that is not
    /// open work — Completed, Closed, Cancelled, Transferred, No Further Action (review L2). Defined by the one
    /// predicate <see cref="EventStatusCode.IsOpenWork"/>, so the owner's decision on "open work" changes one place.
    /// </summary>
    internal static readonly IReadOnlyCollection<int> ExcludedFromGeneration = EventStatusCode.NotOpenWork;

    /// <summary>statecode values for sprk_todo.</summary>
    private const int StateCodeActive = 0;
    private const int StateCodeInactive = 1;

    // ──────────────────────────────────────────────────────────────────────────
    // Fields
    // ──────────────────────────────────────────────────────────────────────────

    private readonly IServiceProvider _serviceProvider;
    private readonly ILogger<TodoGenerationService> _logger;
    private readonly TodoGenerationOptions _options;

    // Lazily resolved to avoid forcing Dataverse connection at host startup.
    // DataverseServiceClientImpl connects eagerly in its constructor — if that
    // connection fails (transient auth, Key Vault cold start, etc.) it throws,
    // which crashes the host with HTTP 500.30 because BackgroundService
    // resolution happens during IHost.StartAsync().
    // INTENTIONAL: Keeps IDataverseService — QueryExpression reads + CreateAsync across multiple domain groups.
    private IDataverseService? _dataverse;

    // Lazily resolved alongside _dataverse so the regarding builder
    // can use the same lifetime semantics (no eager Dataverse touch at host startup).
    private TodoRegardingBuilder? _regardingBuilder;

    // Lazily resolved alongside _dataverse. Rules 1 & 3 (event-sourced) MUST query
    // events through IEventDataverseService — the REAL sprk_event query lives on
    // DataverseWebApiService, reachable only via this interface. The composite
    // IDataverseService (DataverseServiceClientImpl) has only a silent-empty
    // QueryEventsAsync stub, so routing event queries through _dataverse produced
    // ZERO To Dos (smart-todo-r5 INBOUND fix, 2026-08-17).
    private IEventDataverseService? _events;

    // Lazily resolved alongside _dataverse (unified-access-control-r2 task 146): every generated to-do is owned by
    // the team of the record it regards (or, for a standalone to-do, of the record its content is about) — the named
    // Secure team when that record is secure. Never app-owned: with no record at all, the to-do is not created.
    private Sprk.Bff.Api.Services.Dataverse.IRecordOwnershipResolver? _ownership;

    // #4948: the shared step after a direct create (CreateTodoAsync). Resolved on first use, like the dependencies above.
    private CoreAncestorAfterWriteRestamp? _restamp;

    // Data onboarding task 016 (FR-19): every rule asks the guard about its row before anything else, so a migrated row of
    // an unreleased batch, and a migrated history event at any time, never produces a to-do. Lazily resolved alongside
    // _dataverse (it reads batch status through the same Dataverse service).
    private MigrationGuard? _guard;

    // ──────────────────────────────────────────────────────────────────────────
    // Constructor
    // ──────────────────────────────────────────────────────────────────────────

    // Task 098 (D-25): the run's instant, from which each recipient's "today" is taken. TimeProvider is registered by
    // WorkspaceModule; tests pin it (an evening west of UTC).
    private readonly TimeProvider _clock;

    public TodoGenerationService(
        IServiceProvider serviceProvider,
        ILogger<TodoGenerationService> logger,
        Microsoft.Extensions.Options.IOptions<TodoGenerationOptions> options,
        TimeProvider? clock = null)
    {
        _serviceProvider = serviceProvider ?? throw new ArgumentNullException(nameof(serviceProvider));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
        _options = options?.Value ?? throw new ArgumentNullException(nameof(options));
        _clock = clock ?? TimeProvider.System;
    }

    // ──────────────────────────────────────────────────────────────────────────
    // IScheduledJob (ADR-036) — migrated from the PeriodicTimer loop by task 152 (ADR-052 §1)
    // ──────────────────────────────────────────────────────────────────────────

    /// <inheritdoc/>
    public string JobId => JobIdConstant;

    /// <inheritdoc/>
    public string DisplayName => "To Do Generation";

    /// <inheritdoc/>
    public string Description =>
        "Daily scan that creates sprk_todo records for overdue events, budget alerts, deadlines, pending invoices and "
        + "assigned tasks, each assigned to the person it is for (unified-access-control-r2 task 152).";

    /// <summary>
    /// The cron schedule <see cref="TodoGenerationOptions"/> compiles to: daily at <c>StartHourUtc</c> when the interval
    /// is 24 hours or more, otherwise every <c>IntervalHours</c> hours anchored on <c>StartHourUtc</c>. Out-of-range
    /// values are clamped rather than failing startup. Cron cannot express a period longer than a day or one that does
    /// not divide 24: an interval above 24 runs daily (the old timer ran every N hours), and a non-divisor leaves a
    /// shorter gap across midnight (e.g. 5 h from 02:00 fires 02, 07, 12, 17, 22).
    /// </summary>
    public static string BuildCronSchedule(TodoGenerationOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        var hour = Math.Clamp(options.StartHourUtc, 0, 23);
        var interval = options.IntervalHours;
        return interval is >= 24 or <= 0
            ? $"0 {hour} * * *"
            : $"0 {hour % interval}/{interval} * * *";
    }

    /// <inheritdoc/>
    public async Task<JobRunResult> ExecuteAsync(JobRunContext context, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        var started = DateTimeOffset.UtcNow;

        // Lazily resolve the Dataverse dependencies on the first run rather than at host startup (avoids a 500.30 when
        // the Dataverse connection is unavailable during a cold start — the reason the old timer service did the same).
        if (!TryEnsureDependencies())
        {
            return new JobRunResult(
                Success: false,
                ErrorMessage: "TodoGenerationService could not resolve its Dataverse dependencies.",
                ProcessedItems: 0,
                Duration: DateTimeOffset.UtcNow - started);
        }

        var (created, skipped, failed) = await RunGenerationPassAsync(cancellationToken).ConfigureAwait(false);

        return new JobRunResult(
            Success: true,
            ErrorMessage: null,
            ProcessedItems: created,
            Duration: DateTimeOffset.UtcNow - started,
            ResultJson: $"{{\"created\":{created},\"skipped\":{skipped},\"failed\":{failed}}}");
    }

    private bool TryEnsureDependencies()
    {
        if (_dataverse is not null && _events is not null && _regardingBuilder is not null && _ownership is not null
            && _guard is not null)
        {
            return true;
        }

        try
        {
            _dataverse ??= _serviceProvider.GetRequiredService<IDataverseService>();
            _events ??= _serviceProvider.GetRequiredService<IEventDataverseService>();
            if (_regardingBuilder is null)
            {
                var commService = _serviceProvider.GetRequiredService<ICommunicationDataverseService>();
                var builderLogger = _serviceProvider.GetRequiredService<ILogger<TodoRegardingBuilder>>();
                // FR-26 (task 052): the builder stamps the regarding target's core-record ancestor onto every
                // to-do it writes, so generated to-dos inherit access the same way PCF-authored ones do.
                var coreAncestors = _serviceProvider.GetRequiredService<CoreAncestorResolver>();
                _regardingBuilder = new TodoRegardingBuilder(commService, coreAncestors, builderLogger);
            }

            // Task 146: every generated to-do's owner comes from the one resolver (CreateTodoAsync).
            _ownership ??= _serviceProvider
                .GetRequiredService<Sprk.Bff.Api.Services.Dataverse.IRecordOwnershipResolver>();
            _guard ??= _serviceProvider.GetRequiredService<MigrationGuard>();
            return true;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex,
                "TodoGenerationService failed to resolve Dataverse dependencies; this run is skipped.");
            return false;
        }
    }

    // ──────────────────────────────────────────────────────────────────────────
    // Generation pass
    // ──────────────────────────────────────────────────────────────────────────

    /// <summary>
    /// Executes a single generation pass: scans all 5 rules and creates missing to-dos.
    /// </summary>
    internal async Task<(int Created, int Skipped, int Failed)> RunGenerationPassAsync(CancellationToken ct)
    {
        if (_dataverse is null)
        {
            _logger.LogWarning("TodoGenerationService: IDataverseService not available, skipping pass");
            return (0, 0, 0);
        }

        if (_guard is null)
        {
            // Fail closed (FR-19): without the guard no rule can tell an imported row from a live one.
            _logger.LogWarning("TodoGenerationService: MigrationGuard not available, skipping pass");
            return (0, 0, 0);
        }

        _logger.LogInformation("TodoGenerationService: starting generation pass");

        // Task 098 (owner decision D-25, 2026-10-06): "today" is the recipient's — the assignee's zone, else the owner's,
        // else UTC with a warning — judged per event. One resolver per run, so each distinct user's zone is read once.
        var recipients = new DataverseRecipientDays(_dataverse, _clock.GetUtcNow());
        var totalCreated = 0;
        var totalSkipped = 0;
        var totalFailed = 0;

        // ── Rule 1: Overdue events ────────────────────────────────────────────
        var (created1, skipped1, failed1) =
            await ProcessOverdueEventsAsync(recipients, ct);
        totalCreated += created1;
        totalSkipped += skipped1;
        totalFailed += failed1;

        // ── Rule 2: Budget > threshold ────────────────────────────────────────
        var (created2, skipped2, failed2) =
            await ProcessBudgetAlertsAsync(ct);
        totalCreated += created2;
        totalSkipped += skipped2;
        totalFailed += failed2;

        // ── Rule 3: Deadline within window ───────────────────────────────────
        var (created3, skipped3, failed3) =
            await ProcessDeadlineProximityAsync(recipients, ct);
        totalCreated += created3;
        totalSkipped += skipped3;
        totalFailed += failed3;

        // ── Rule 4: Pending invoices ──────────────────────────────────────────
        var (created4, skipped4, failed4) =
            await ProcessPendingInvoicesAsync(ct);
        totalCreated += created4;
        totalSkipped += skipped4;
        totalFailed += failed4;

        // ── Rule 5: Assigned tasks ────────────────────────────────────────────
        var (created5, skipped5, failed5) =
            await ProcessAssignedTasksAsync(ct);
        totalCreated += created5;
        totalSkipped += skipped5;
        totalFailed += failed5;

        await LogFlaggedEventsWithoutBatchAsync(ct);

        _logger.LogInformation(
            "TodoGeneration completed: {Created} created, {Skipped} skipped, {Failed} failed",
            totalCreated,
            totalSkipped,
            totalFailed);

        return (totalCreated, totalSkipped, totalFailed);
    }

    // ──────────────────────────────────────────────────────────────────────────
    // Rule 1: Overdue events
    // ──────────────────────────────────────────────────────────────────────────

    /// <summary>
    /// Scans for overdue <c>sprk_event</c> records (duedate &lt; the recipient's today) and creates
    /// "Overdue: {event name}" <c>sprk_todo</c> records regarding each event.
    /// </summary>
    private async Task<(int Created, int Skipped, int Failed)> ProcessOverdueEventsAsync(
        DataverseRecipientDays recipients, CancellationToken ct)
    {
        var created = 0;
        var skipped = 0;
        var failed = 0;

        var wouldCreate = 0;

        _logger.LogDebug("TodoGeneration Rule 1: scanning for overdue events");

        IEnumerable<EventEntity> overdueEvents;
        try
        {
            // IEventDataverseService (real sprk_event query), NOT the _dataverse
            // composite whose QueryEventsAsync is a silent-empty stub (INBOUND fix).
            // Task 097 review F5: the not-open-work statuses are excluded IN the query (live values). Round 11: every page
            // is read (ReadAllPagesAsync), not only the first 100. Task 098 (D-25): the bound admits everything overdue for
            // SOMEONE — before the latest today anyone has (the UTC date + 1), i.e. due on or before the UTC date — and each
            // event is then judged by its own recipient's today.
            overdueEvents = await ReadAllPagesAsync(
                "Rule 1", EventPages(dueDateFrom: null, dueDateTo: AsQueryDate(recipients.UtcToday)), ct);
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            _logger.LogError(ex, "TodoGeneration Rule 1: failed to query overdue events");
            return (0, 0, 1);
        }

        var utcFallbacks = new UtcFallbackTally();
        foreach (var evt in overdueEvents)
        {
            var todoTitle = $"Overdue: {evt.Name}";
            try
            {
                if (await IsSuppressedAsync("Rule 1", new MigrationGuardRow("sprk_event", evt.ImportBatchId, evt.Source), evt.Id, ct))
                {
                    skipped++;
                    continue;
                }

                if (evt.DueDate is not { } due
                    || !await HoldsForRecipientAsync("Rule 1", evt, recipients, today => due < today, utcFallbacks, ct))
                {
                    continue; // not overdue yet where its recipient is (D-25)
                }

                if (await TodoExistsAsync(todoTitle, ct))
                {
                    _logger.LogDebug(
                        "TodoGeneration Rule 1: skipping existing to-do '{Title}'", todoTitle);
                    skipped++;
                    continue;
                }

                if (!_options.EnableEventSourcedGeneration)
                {
                    // Dry-run gate (default): the reroute above is live so the rule now
                    // sees real events, but creation stays OFF until an operator validates
                    // volume / dedupe / notification impact and flips the flag.
                    wouldCreate++;
                    _logger.LogInformation(
                        "TodoGeneration Rule 1 [dry-run]: WOULD create to-do '{Title}' for event {EventId} "
                        + "(set TodoGeneration:EnableEventSourcedGeneration=true to enable)",
                        todoTitle, evt.Id);
                    continue;
                }

                await CreateTodoAsync(
                    name: todoTitle,
                    regardingEntityName: "sprk_event",
                    regardingId: evt.Id,
                    regardingDisplayName: evt.Name,
                    ct: ct);

                _logger.LogInformation(
                    "TodoGeneration Rule 1: created to-do '{Title}' for event {EventId}",
                    todoTitle, evt.Id);
                created++;
            }
            catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
            {
                _logger.LogError(
                    ex,
                    "TodoGeneration Rule 1: failed creating to-do '{Title}' for event {EventId}",
                    todoTitle, evt.Id);
                failed++;
            }
        }

        LogUtcFallbacks("Rule 1", utcFallbacks);

        if (!_options.EnableEventSourcedGeneration && wouldCreate > 0)
        {
            _logger.LogInformation(
                "TodoGeneration Rule 1 [dry-run]: {WouldCreate} to-do(s) would be created "
                + "once TodoGeneration:EnableEventSourcedGeneration=true", wouldCreate);
        }

        return (created, skipped, failed);
    }

    // ──────────────────────────────────────────────────────────────────────────
    // Rule 2: Budget alert
    // ──────────────────────────────────────────────────────────────────────────

    /// <summary>
    /// Scans for matters with utilizationpercent &gt; threshold and creates
    /// "Budget Alert: {matter name}" <c>sprk_todo</c> records regarding each matter.
    /// </summary>
    private async Task<(int Created, int Skipped, int Failed)> ProcessBudgetAlertsAsync(
        CancellationToken ct)
    {
        var created = 0;
        var skipped = 0;
        var failed = 0;

        _logger.LogDebug(
            "TodoGeneration Rule 2: scanning for matters with budget > {Threshold}%",
            _options.BudgetAlertThresholdPercent);

        IEnumerable<MatterScanRecord> matters;
        try
        {
            matters = await QueryMattersOverBudgetAsync(ct);
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            _logger.LogError(ex, "TodoGeneration Rule 2: failed to query matters over budget");
            return (0, 0, 1);
        }

        foreach (var matter in matters)
        {
            var todoTitle = $"Budget Alert: {matter.Name}";
            try
            {
                if (await IsSuppressedAsync("Rule 2", new MigrationGuardRow("sprk_matter", matter.ImportBatchId), matter.Id, ct))
                {
                    skipped++;
                    continue;
                }

                if (await TodoExistsAsync(todoTitle, ct))
                {
                    _logger.LogDebug(
                        "TodoGeneration Rule 2: skipping existing to-do '{Title}'", todoTitle);
                    skipped++;
                    continue;
                }

                await CreateTodoAsync(
                    name: todoTitle,
                    regardingEntityName: "sprk_matter",
                    regardingId: matter.Id,
                    regardingDisplayName: matter.Name,
                    ct: ct);

                _logger.LogInformation(
                    "TodoGeneration Rule 2: created to-do '{Title}' for matter {MatterId} ({Utilization:0.#}%)",
                    todoTitle, matter.Id, matter.UtilizationPercent);
                created++;
            }
            catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
            {
                _logger.LogError(
                    ex,
                    "TodoGeneration Rule 2: failed creating to-do '{Title}' for matter {MatterId}",
                    todoTitle, matter.Id);
                failed++;
            }
        }

        return (created, skipped, failed);
    }

    // ──────────────────────────────────────────────────────────────────────────
    // Rule 3: Deadline proximity
    // ──────────────────────────────────────────────────────────────────────────

    /// <summary>
    /// Scans for <c>sprk_event</c> records with duedate within the deadline window and creates
    /// "Deadline: {event name} (due {date})" <c>sprk_todo</c> records regarding each event.
    /// </summary>
    private async Task<(int Created, int Skipped, int Failed)> ProcessDeadlineProximityAsync(
        DataverseRecipientDays recipients, CancellationToken ct)
    {
        var created = 0;
        var skipped = 0;
        var failed = 0;

        // Task 098 (D-25): the window is [recipient's today, + N days]. The query takes the union over every today anyone
        // can have (UTC date ± 1); each event is then judged by its own recipient's today.
        var window = _options.DeadlineWindowDays;
        var queryFrom = recipients.UtcToday.AddDays(-1);
        var queryTo = recipients.UtcToday.AddDays(1 + window);
        var wouldCreate = 0;

        _logger.LogDebug(
            "TodoGeneration Rule 3: scanning for events due between {From:yyyy-MM-dd} and {To:yyyy-MM-dd} "
            + "(every recipient's {Window}-day window)",
            queryFrom, queryTo, window);

        IEnumerable<EventEntity> upcomingEvents;
        try
        {
            // IEventDataverseService (real sprk_event query), NOT the _dataverse
            // composite whose QueryEventsAsync is a silent-empty stub (INBOUND fix).
            // Task 097 review F5: the not-open-work statuses are excluded in the query (live values). Round 11: every page.
            upcomingEvents = await ReadAllPagesAsync(
                "Rule 3", EventPages(dueDateFrom: AsQueryDate(queryFrom), dueDateTo: AsQueryDate(queryTo)), ct);
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            _logger.LogError(ex, "TodoGeneration Rule 3: failed to query upcoming events");
            return (0, 0, 1);
        }

        var utcFallbacks = new UtcFallbackTally();
        foreach (var evt in upcomingEvents)
        {
            if (evt.DueDate is not { } due)
                continue;

            var dueDateDisplay = due.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture);
            var todoTitle = $"Deadline: {evt.Name} (due {dueDateDisplay})";

            try
            {
                if (await IsSuppressedAsync("Rule 3", new MigrationGuardRow("sprk_event", evt.ImportBatchId, evt.Source), evt.Id, ct))
                {
                    skipped++;
                    continue;
                }

                if (!await HoldsForRecipientAsync(
                        "Rule 3", evt, recipients, today => today <= due && due <= today.AddDays(window), utcFallbacks, ct))
                {
                    continue; // outside its recipient's window (D-25)
                }

                if (await TodoExistsAsync(todoTitle, ct))
                {
                    _logger.LogDebug(
                        "TodoGeneration Rule 3: skipping existing to-do '{Title}'", todoTitle);
                    skipped++;
                    continue;
                }

                if (!_options.EnableEventSourcedGeneration)
                {
                    // Dry-run gate (default): the reroute above is live so the rule now
                    // sees real events, but creation stays OFF until an operator validates
                    // volume / dedupe / notification impact and flips the flag.
                    wouldCreate++;
                    _logger.LogInformation(
                        "TodoGeneration Rule 3 [dry-run]: WOULD create to-do '{Title}' for event {EventId} "
                        + "(set TodoGeneration:EnableEventSourcedGeneration=true to enable)",
                        todoTitle, evt.Id);
                    continue;
                }

                await CreateTodoAsync(
                    name: todoTitle,
                    regardingEntityName: "sprk_event",
                    regardingId: evt.Id,
                    regardingDisplayName: evt.Name,
                    // Task 098: the event's due date is a calendar date (DateOnly). The to-do column is unchanged, so it is
                    // written exactly as before — UTC midnight of that day (what the former DateTime.Parse of
                    // "yyyy-MM-ddT00:00:00Z" produced on the UTC app server).
                    dueDate: evt.DueDate.Value.ToDateTime(TimeOnly.MinValue, DateTimeKind.Utc),
                    ct: ct);

                _logger.LogInformation(
                    "TodoGeneration Rule 3: created to-do '{Title}' for event {EventId}",
                    todoTitle, evt.Id);
                created++;
            }
            catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
            {
                _logger.LogError(
                    ex,
                    "TodoGeneration Rule 3: failed creating to-do '{Title}' for event {EventId}",
                    todoTitle, evt.Id);
                failed++;
            }
        }

        LogUtcFallbacks("Rule 3", utcFallbacks);

        if (!_options.EnableEventSourcedGeneration && wouldCreate > 0)
        {
            _logger.LogInformation(
                "TodoGeneration Rule 3 [dry-run]: {WouldCreate} to-do(s) would be created "
                + "once TodoGeneration:EnableEventSourcedGeneration=true", wouldCreate);
        }

        return (created, skipped, failed);
    }

    // ──────────────────────────────────────────────────────────────────────────
    // Task 098 (D-25): a Date Only rule judged on the recipient's "today"
    // ──────────────────────────────────────────────────────────────────────────

    /// <summary>
    /// Whether <paramref name="holds"/> is true on the "today" of the person <paramref name="evt"/>'s To Do is FOR —
    /// the person <see cref="AssignedToDefaults"/> assigns it to (the event's responsible internal contact), else the
    /// event's owner, else UTC with a warning (owner decision D-25).
    /// </summary>
    /// <remarks>
    /// When the judgement is the same on every today anyone can have at this instant (UTC date ± 1), it is decided
    /// without a lookup — so only events due within a day of a boundary cost the event read and, per distinct person,
    /// the time-zone read. A failed event read is a UTC judgement, never a failed rule. Each UTC judgement is logged at
    /// Debug and counted in <paramref name="utcFallbacks"/>; the rule logs ONE warning with the count
    /// (<see cref="LogUtcFallbacks"/>), so a nightly run over team-owned, unassigned events is not a warning per event.
    /// </remarks>
    private async Task<bool> HoldsForRecipientAsync(
        string rule, EventEntity evt, DataverseRecipientDays recipients, Func<DateOnly, bool> holds,
        UtcFallbackTally utcFallbacks, CancellationToken ct)
    {
        var verdicts = recipients.PossibleTodays.Select(holds).Distinct().ToList();
        if (verdicts.Count == 1)
            return verdicts[0];

        RecipientDay day;
        try
        {
            var row = await _dataverse!.RetrieveAsync(
                "sprk_event", evt.Id, AssignedToDefaults.ResponsibleContactColumns.Append(FieldOwnerId).ToArray(), ct);
            day = await recipients.ForAsync(
                AssignedToDefaults.ResponsibleContactOf(row), row?.GetAttributeValue<EntityReference>(FieldOwnerId), ct);
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            day = new RecipientDay(recipients.UtcToday, RecipientDaySource.Utc, null, "event-read-failed", ex);
        }

        if (day.Source == RecipientDaySource.Utc)
        {
            utcFallbacks.Add(evt.Id, day);
            _logger.LogDebug(day.Error,
                "todo_today_utc_fallback: TodoGeneration {Rule}: event {EventId} has no assignee or owner with a time zone "
                + "({Reason}); judged on the UTC date {Today:yyyy-MM-dd}", rule, evt.Id, day.FallbackReason, day.Today);
        }

        return holds(day.Today);
    }

    /// <summary>The events of one rule that were judged on the UTC date, for the rule's one summary warning.</summary>
    private sealed class UtcFallbackTally
    {
        public int Count { get; private set; }
        public Guid? FirstEventId { get; private set; }
        public string? FirstReason { get; private set; }
        public Exception? FirstError { get; private set; }

        public void Add(Guid eventId, RecipientDay day)
        {
            Count++;
            FirstEventId ??= eventId;
            FirstReason ??= day.FallbackReason;
            FirstError ??= day.Error;
        }
    }

    /// <summary>One warning per rule when any event was judged on the UTC date (D-25: "UTC with a warning").</summary>
    private void LogUtcFallbacks(string rule, UtcFallbackTally tally)
    {
        if (tally.Count == 0)
            return;

        _logger.LogWarning(tally.FirstError,
            "todo_today_utc_fallback: TodoGeneration {Rule}: {Count} event(s) near a day boundary had no assignee or owner "
            + "with a readable time zone and were judged on the UTC date (first: event {EventId}, {Reason}; the rest are "
            + "logged at Debug)", rule, tally.Count, tally.FirstEventId, tally.FirstReason);
    }

    /// <summary>A calendar date as the event query's due-date bound (it formats <c>yyyy-MM-dd</c>).</summary>
    private static DateTime AsQueryDate(DateOnly date) => date.ToDateTime(TimeOnly.MinValue, DateTimeKind.Unspecified);

    // ──────────────────────────────────────────────────────────────────────────
    // Rule 4: Pending invoices
    // ──────────────────────────────────────────────────────────────────────────

    /// <summary>The title every Rule 4 to-do starts with; the Rule 4 dedup also keys on it.</summary>
    internal const string PendingInvoiceTitlePrefix = "Invoice Pending: ";

    /// <summary>Invoices per approver read (one portion query and one N:N query per batch).</summary>
    internal const int ApproverReadBatchSize = 100;

    /// <summary>
    /// Rule 4: for every invoice under review, an "Invoice Pending: {invoice name}" <c>sprk_todo</c> regarding the invoice
    /// for each person who can approve it (ebilling-r1 EB-D-278, agreed with unified-access-control-r2 2026-12-08).
    /// </summary>
    /// <remarks>
    /// <para><b>eBilling switch first.</b> With <c>Ebilling:Enabled</c> off (or the options absent) the rule reads nothing
    /// and creates nothing (ADR-018: the same flag in endpoints and background work).</para>
    /// <para><b>Who each to-do is for.</b> The eligible approvers stored on the invoice's Pending approval portion (the N:N
    /// <see cref="Finance.EligibleApproverResolver.EligibleRelationship"/>, the set the "Invoices to review" view lists and
    /// <c>EligibleApproverRefreshJob</c> keeps current), read app-only at generation time through the resolver's batched
    /// <see cref="Finance.EligibleApproverResolver.ReadStoredForPendingPortionsAsync"/>: one to-do per approver, the
    /// approver as the supplied assignee. Only contacts in that set are named, and naming one grants nothing: the to-do's
    /// owner and the assignee's sight of it come from the invoice family, as for every generated to-do. With no stored
    /// approver the invoice gets one to-do with the default assignee (<see cref="AssignedToDefaults"/>, unchanged).</para>
    /// <para><b>Dedup</b> by (invoice, assignee) in any status (<see cref="TodoExistsAsync(Guid, Guid?, CancellationToken)"/>),
    /// never by title: two invoices with the same name each get theirs, and a dismissed one is not re-created.</para>
    /// <para>A failed approver read counts that batch's invoices as failed and creates nothing for them (no fallback to
    /// the default person, who would then hold a stray to-do); the next run retries them.</para>
    /// <para><b>After review (task 202b).</b> Before creating, the rule closes the open Rule 4 to-dos of invoices that
    /// have left In Review (<see cref="CloseSettledInvoiceTodosAsync"/>), so the approvers who did not act are not left
    /// holding them. It runs first so this run's new to-dos are never candidates.</para>
    /// </remarks>
    private async Task<(int Created, int Skipped, int Failed)> ProcessPendingInvoicesAsync(
        CancellationToken ct)
    {
        if (_serviceProvider.GetService<Microsoft.Extensions.Options.IOptions<Sprk.Bff.Api.Configuration.EbillingOptions>>()?.Value is not { Enabled: true })
        {
            _logger.LogInformation("TodoGeneration Rule 4: skipped, eBilling is off; no invoice is read");
            return (0, 0, 0);
        }

        var created = 0;
        var skipped = 0;
        var (closed, failed) = await CloseSettledInvoiceTodosAsync(ct);
        if (closed > 0)
            _logger.LogInformation("TodoGeneration Rule 4: closed {Count} to-do(s) of invoices no longer in review", closed);

        _logger.LogDebug("TodoGeneration Rule 4: scanning invoices under review");

        IReadOnlyList<InvoiceScanRecord> invoices;
        try
        {
            invoices = (await QueryPendingInvoicesAsync(ct)).ToList();
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            _logger.LogError(ex, "TodoGeneration Rule 4: failed to query invoices under review");
            return (0, 0, failed + 1);
        }

        // Data onboarding task 016, owner decision E-4 (2026-12-14): sprk_invoice carries the batch lookup, so an invoice of an
        // unreleased batch is skipped here, before the approver read and before any to-do. Where the lookup does not exist yet
        // the query leaves it out and every invoice reads as native (not suppressed).
        var guarded = new List<InvoiceScanRecord>(invoices.Count);
        foreach (var invoice in invoices)
        {
            if (await IsSuppressedAsync("Rule 4", new MigrationGuardRow(MigrationGuard.InvoiceTable, invoice.ImportBatchId), invoice.Id, ct))
            {
                skipped++;
                continue;
            }

            guarded.Add(invoice);
        }

        invoices = guarded;

        for (var start = 0; start < invoices.Count; start += ApproverReadBatchSize)
        {
            var batch = invoices.Skip(start).Take(ApproverReadBatchSize).ToList();
            IReadOnlyDictionary<Guid, IReadOnlyList<Guid>> approvers;
            try
            {
                // The one reader of "who is an approver" (uac-r2 review of #3942): the resolver's batched read of the
                // stored set, which throws on a fault or a cut-off result rather than returning part of it.
                approvers = await Finance.EligibleApproverResolver.ReadStoredForPendingPortionsAsync(
                    _dataverse!, batch.Select(i => i.Id).ToList(), ct);
            }
            catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
            {
                _logger.LogError(ex, "TodoGeneration Rule 4: failed to read the eligible approvers of {Count} invoice(s); none of them is handled this run", batch.Count);
                failed += batch.Count;
                continue;
            }

            foreach (var invoice in batch)
            {
                var title = PendingInvoiceTitlePrefix + invoice.Name;
                IReadOnlyList<Guid?> assignees = approvers.TryGetValue(invoice.Id, out var set) && set.Count > 0
                    ? set.Select(id => (Guid?)id).ToList()
                    : [null];

                foreach (var assignee in assignees)
                {
                    try
                    {
                        if (await TodoExistsAsync(invoice.Id, assignee, ct))
                        {
                            skipped++;
                            continue;
                        }

                        await CreateTodoAsync(
                            name: title,
                            regardingEntityName: "sprk_invoice",
                            regardingId: invoice.Id,
                            regardingDisplayName: invoice.Name,
                            assignedToContactId: assignee,
                            ct: ct);

                        _logger.LogInformation(
                            "TodoGeneration Rule 4: created a to-do for invoice {InvoiceId} (approver {ContactId})",
                            invoice.Id, assignee);
                        created++;
                    }
                    catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
                    {
                        _logger.LogError(
                            ex,
                            "TodoGeneration Rule 4: failed creating a to-do for invoice {InvoiceId} (approver {ContactId})",
                            invoice.Id, assignee);
                        failed++;
                    }
                }
            }
        }

        return (created, skipped, failed);
    }

    /// <summary>
    /// The statuscode Rule 4 closes a settled invoice's to-dos with (task 202b; the owner's product call, recorded in the PR).
    /// Its statecode is Inactive.
    /// </summary>
    internal const int SettledInvoiceTodoStatusCode = StatusCodeCompleted;

    /// <summary>The person a to-do was made by (task 152); Rule 4 never writes it, so a row with one is someone's own.</summary>
    internal const string FieldTodoCreatedByPerson = "sprk_createdbyperson";

    /// <summary>
    /// Task 202b (owner "Yes, close them" 2026-12-08; scope agreed with unified-access-control-r2 the same day): closes every
    /// open Rule 4 to-do whose invoice was read and is no longer Active / In Review (approved, sent to AP, or closed), except a
    /// Superseded invoice, which can still be reopened (see <see cref="ReadSettledInvoicesAsync"/>).
    /// </summary>
    /// <remarks>
    /// <para><b>Which rows.</b> <c>sprk_todo</c> with statecode Active, a regarding invoice, a name starting
    /// <see cref="PendingInvoiceTitlePrefix"/>, NO <see cref="FieldTodoCreatedByPerson"/>, and <c>createdby</c> = the identity this
    /// job runs as (<see cref="IGenericEntityService.GetCurrentIdentityIdAsync"/>, read once per run): Rule 4's shape. A person-made
    /// "Invoice Pending: …" to-do is never touched: one made through the BFF carries its maker in the person column, one made in
    /// the native form has the person as <c>createdby</c> (uac-r2 gate on #3958). If the identity cannot be read, nothing is
    /// closed this run. No assignee condition: the approver set may have changed since the to-do was made.</para>
    /// <para><b>The write.</b> An Update of statecode and statuscode only, as system work: no owner, regarding or person
    /// column, so nobody's access changes.</para>
    /// <para><b>Fail closed.</b> The invoices are read in batches of <see cref="ApproverReadBatchSize"/> by one unpaged
    /// query; a faulted or cut-off read closes nothing for that batch and counts its invoices as failed. An invoice the read
    /// does not return (deleted, or not readable) closes nothing. A failed update counts one failure; the run goes on.</para>
    /// </remarks>
    private async Task<(int Closed, int Failed)> CloseSettledInvoiceTodosAsync(CancellationToken ct)
    {
        var regardingInvoice = TodoRegardingBuilder.RegardingLookupByEntity["sprk_invoice"];

        // The identity Dataverse stamps in createdby of every row this job creates (Rule 4's to-dos are created app-only).
        Guid jobIdentity;
        try
        {
            jobIdentity = await _dataverse!.GetCurrentIdentityIdAsync(ct);
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            _logger.LogError(ex, "TodoGeneration Rule 4: could not read the job's own identity; no to-do is closed this run");
            return (0, 1);
        }

        if (jobIdentity == Guid.Empty)
        {
            _logger.LogError("TodoGeneration Rule 4: the job's own identity came back empty; no to-do is closed this run");
            return (0, 1);
        }

        IReadOnlyList<(Guid TodoId, Guid InvoiceId)> open;
        try
        {
            open = await ReadAllPagesAsync("Rule 4 close", QueryPages(
                () =>
                {
                    var query = new QueryExpression(EntityTodo)
                    {
                        ColumnSet = new ColumnSet("sprk_todoid", regardingInvoice),
                    };
                    query.Criteria.AddCondition("statecode", ConditionOperator.Equal, StateCodeActive);
                    query.Criteria.AddCondition(FieldTodoName, ConditionOperator.BeginsWith, PendingInvoiceTitlePrefix);
                    query.Criteria.AddCondition(regardingInvoice, ConditionOperator.NotNull);
                    query.Criteria.AddCondition(FieldTodoCreatedByPerson, ConditionOperator.Null);
                    query.Criteria.AddCondition("createdby", ConditionOperator.Equal, jobIdentity);
                    query.AddOrder("createdon", OrderType.Ascending);
                    query.AddOrder("sprk_todoid", OrderType.Ascending);
                    return query;
                },
                e => (e.Id, e.GetAttributeValue<EntityReference>(regardingInvoice)?.Id ?? Guid.Empty)), ct);
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            _logger.LogError(ex, "TodoGeneration Rule 4: failed to read the open to-dos of invoices; none is closed this run");
            return (0, 1);
        }

        var byInvoice = open.Where(t => t.InvoiceId != Guid.Empty).GroupBy(t => t.InvoiceId).ToList();
        var closed = 0;
        var failed = 0;

        for (var start = 0; start < byInvoice.Count; start += ApproverReadBatchSize)
        {
            var batch = byInvoice.Skip(start).Take(ApproverReadBatchSize).ToList();
            IReadOnlySet<Guid> settled;
            try
            {
                settled = await ReadSettledInvoicesAsync(batch.Select(g => g.Key).ToList(), ct);
            }
            catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
            {
                _logger.LogError(ex, "TodoGeneration Rule 4: failed to read the status of {Count} invoice(s); none of their to-dos is closed this run", batch.Count);
                failed += batch.Count;
                continue;
            }

            foreach (var invoice in batch.Where(g => settled.Contains(g.Key)))
            {
                foreach (var (todoId, _) in invoice)
                {
                    try
                    {
                        await _dataverse!.UpdateAsync(EntityTodo, todoId, new Dictionary<string, object>
                        {
                            ["statecode"] = new OptionSetValue(StateCodeInactive),
                            ["statuscode"] = new OptionSetValue(SettledInvoiceTodoStatusCode),
                        }, ct);
                        closed++;
                    }
                    catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
                    {
                        _logger.LogError(ex, "TodoGeneration Rule 4: failed closing to-do {TodoId} of invoice {InvoiceId}", todoId, invoice.Key);
                        failed++;
                    }
                }
            }
        }

        return (closed, failed);
    }

    /// <summary>
    /// The invoices among <paramref name="invoiceIds"/> that were read and are no longer Active / In Review. One unpaged
    /// read; a result that says more rows follow throws rather than answering from part of them. A row without both status
    /// values is not counted as settled.
    /// </summary>
    /// <remarks>
    /// <b>Superseded is not settled</b> (202b review F1): it is the one status that can go back to In Review (the supersede undo,
    /// <c>SubmissionCommitGate.ReopenSupersededAsync</c>, possibly days later), and the Rule 4 dedup counts a closed to-do as
    /// existing, so closing them would leave a reopened invoice with no to-do for anyone. A superseded invoice's to-dos stay open,
    /// as they did before this step.
    /// </remarks>
    private async Task<IReadOnlySet<Guid>> ReadSettledInvoicesAsync(IReadOnlyCollection<Guid> invoiceIds, CancellationToken ct)
    {
        var query = new QueryExpression("sprk_invoice")
        {
            ColumnSet = new ColumnSet("sprk_invoiceid", "statecode", "statuscode"),
        };
        query.Criteria.AddCondition("sprk_invoiceid", ConditionOperator.In, invoiceIds.Cast<object>().ToArray());

        var result = await _dataverse!.RetrieveMultipleAsync(query, ct);
        if (result.MoreRecords)
            throw new InvalidOperationException($"The status read of {invoiceIds.Count} invoice(s) came back cut off.");

        return result.Entities
            .Where(e => e.GetAttributeValue<OptionSetValue>("statecode")?.Value is { } state
                && e.GetAttributeValue<OptionSetValue>("statuscode")?.Value is { } status
                && !(state == Finance.InvoiceStatusCodes.StateActive && status == Finance.InvoiceStatusCodes.InReview)
                && status != Finance.InvoiceStatusCodes.Superseded)
            .Select(e => e.Id)
            .ToHashSet();
    }

    // ──────────────────────────────────────────────────────────────────────────
    // Rule 5: Assigned tasks (standalone — no regarding parent)
    // ──────────────────────────────────────────────────────────────────────────

    /// <summary>
    /// Scans for active <c>sprk_event</c> records and creates "Assigned: {task subject}"
    /// standalone <c>sprk_todo</c> records (no regarding parent).
    /// </summary>
    private async Task<(int Created, int Skipped, int Failed)> ProcessAssignedTasksAsync(
        CancellationToken ct)
    {
        var created = 0;
        var skipped = 0;
        var failed = 0;

        _logger.LogDebug("TodoGeneration Rule 5: scanning for assigned tasks");

        IEnumerable<TaskScanRecord> tasks;
        try
        {
            tasks = await QueryAssignedTasksAsync(ct);
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            _logger.LogError(ex, "TodoGeneration Rule 5: failed to query assigned tasks");
            return (0, 0, 1);
        }

        foreach (var task in tasks)
        {
            var todoTitle = $"Assigned: {task.Subject}";
            try
            {
                if (await IsSuppressedAsync("Rule 5", new MigrationGuardRow("sprk_event", task.ImportBatchId, task.Source), task.Id, ct))
                {
                    skipped++;
                    continue;
                }

                if (await TodoExistsAsync(todoTitle, ct))
                {
                    _logger.LogDebug(
                        "TodoGeneration Rule 5: skipping existing to-do '{Title}'", todoTitle);
                    skipped++;
                    continue;
                }

                // Standalone — no regarding parent. Its content (the title) IS the source event's, so the event is
                // the OWNERSHIP source (task 146): a to-do naming a secure event is owned by the named Secure team.
                // It is not written as a regarding — the to-do stays standalone, as before. Task 152: the source
                // event also names the person — its assigned contact (triggering person), else its responsible
                // internal contact.
                await CreateTodoAsync(
                    name: todoTitle,
                    ownershipSource: new Sprk.Bff.Api.Services.Dataverse.RecordOwnershipParent("sprk_event", task.Id),
                    triggeringContactId: task.AssignedToContactId,
                    assigneeParentEntity: "sprk_event",
                    assigneeParentId: task.Id,
                    ct: ct);

                _logger.LogInformation(
                    "TodoGeneration Rule 5: created to-do '{Title}' for task {TaskId}",
                    todoTitle, task.Id);
                created++;
            }
            catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
            {
                _logger.LogError(
                    ex,
                    "TodoGeneration Rule 5: failed creating to-do '{Title}' for task {TaskId}",
                    todoTitle, task.Id);
                failed++;
            }
        }

        return (created, skipped, failed);
    }

    // ──────────────────────────────────────────────────────────────────────────
    // Idempotency check
    // ──────────────────────────────────────────────────────────────────────────

    /// <summary>
    /// Returns <c>true</c> if a <c>sprk_todo</c> with <paramref name="title"/> already exists in ANY status —
    /// Open, In Progress, Completed or Dismissed.
    /// </summary>
    /// <remarks>
    /// A to-do is considered a duplicate when <c>sprk_name</c> = <paramref name="title"/> (exact match), whatever its
    /// status — there is deliberately NO status condition. A DISMISSED To Do (live 659490002) therefore counts as
    /// existing and is never re-created: the user who dismissed it must not see it re-appear on the next run (task 097
    /// coordinator decision; the former "!= Dismissed (3)" filter was a no-op, which is what produced this behaviour).
    /// </remarks>
    internal async Task<bool> TodoExistsAsync(string title, CancellationToken ct)
    {
        var query = new QueryExpression(EntityTodo)
        {
            ColumnSet = new ColumnSet("sprk_todoid", "sprk_name", "statuscode"),
            TopCount = 1,
            NoLock = true
        };

        // Task 097 review F6: NO status condition — a same-titled To Do in ANY status (Open, In Progress, Completed,
        // Dismissed, or any status added later) counts as existing, so a dismissed To Do is never regenerated.
        query.Criteria.AddCondition("sprk_name", ConditionOperator.Equal, title);

        var results = await _dataverse!.RetrieveMultipleAsync(query, ct);
        return results.Entities.Count > 0;
    }

    /// <summary>
    /// Rule 4's dedup (ebilling-r1 EB-D-278): <c>true</c> if a Rule 4 to-do (title starting
    /// <see cref="PendingInvoiceTitlePrefix"/>) regarding <paramref name="invoiceId"/> already exists in ANY status, assigned
    /// to <paramref name="assignedToContactId"/>; with no assignee (the default-person fallback), any Rule 4 to-do regarding
    /// the invoice counts. The title is not the key: two invoices with the same name each get their own to-do.
    /// </summary>
    /// <remarks>No status condition, as for the title overload (task 097 F6): a dismissed to-do is never re-created.</remarks>
    internal async Task<bool> TodoExistsAsync(Guid invoiceId, Guid? assignedToContactId, CancellationToken ct)
    {
        var query = new QueryExpression(EntityTodo)
        {
            ColumnSet = new ColumnSet("sprk_todoid"),
            TopCount = 1,
            NoLock = true
        };

        query.Criteria.AddCondition(TodoRegardingBuilder.RegardingLookupByEntity["sprk_invoice"], ConditionOperator.Equal, invoiceId);
        query.Criteria.AddCondition(FieldTodoName, ConditionOperator.BeginsWith, PendingInvoiceTitlePrefix);
        if (assignedToContactId is { } contactId)
        {
            query.Criteria.AddCondition(AssignedToDefaults.AssignedToAttribute, ConditionOperator.Equal, contactId);
        }

        var results = await _dataverse!.RetrieveMultipleAsync(query, ct);
        return results.Entities.Count > 0;
    }

    // ──────────────────────────────────────────────────────────────────────────
    // To-do creation
    // ──────────────────────────────────────────────────────────────────────────

    /// <summary>
    /// Creates a single <c>sprk_todo</c> record. When
    /// <paramref name="regardingEntityName"/> is non-null, the matching specific
    /// regarding lookup and all four resolver fields are populated atomically by
    /// <see cref="TodoRegardingBuilder"/> (ADR-024).
    /// </summary>
    /// <param name="name">Card title (<c>sprk_name</c>).</param>
    /// <param name="regardingEntityName">Optional regarding parent entity logical name.</param>
    /// <param name="regardingId">Required when <paramref name="regardingEntityName"/> is non-null.</param>
    /// <param name="regardingDisplayName">Display name of the regarding parent (for the resolver name field).</param>
    /// <param name="notes">Optional rich notes (<c>sprk_notes</c>).</param>
    /// <param name="dueDate">Optional due date (<c>sprk_duedate</c>).</param>
    /// <param name="priorityScore">Optional priority score 0-100 (<c>sprk_priorityscore</c>).</param>
    /// <param name="effortScore">Optional effort score 0-100 (<c>sprk_effortscore</c>).</param>
    /// <param name="ownershipSource">
    /// For a STANDALONE to-do (no regarding), the record its content is about — the ownership parent (task 146). Not
    /// written to the row. Ignored when a regarding is supplied (the regarding is the parent).
    /// </param>
    /// <param name="assignedToContactId">A SUPPLIED assignee (contact). Never overwritten.</param>
    /// <param name="triggeringContactId">Task 152: the triggering person's contact, when the rule has one.</param>
    /// <param name="assigneeParentEntity">
    /// Task 152: the record whose responsible internal contact names the person when there is no triggering person.
    /// Defaults to the regarding parent.
    /// </param>
    /// <param name="assigneeParentId">Id for <paramref name="assigneeParentEntity"/>.</param>
    /// <param name="ct">Cancellation token.</param>
    /// <remarks>
    /// <para><b>Owner (unified-access-control-r2 task 146).</b> The to-do is owned by the team the ONE resolver names
    /// over every parent on the row — the regarding and its FR-26 core-ancestor stamps — or the
    /// <paramref name="ownershipSource"/>: the named Secure team when any is secure, else the primary parent's
    /// business-unit team. This is a background writer with NO acting user, so a to-do with neither a parent nor a
    /// source is NOT created: <see cref="Sprk.Bff.Api.Services.Dataverse.RecordOwnerUnresolvedException"/> is thrown, and
    /// each rule's own catch logs it with the reason and counts it, as for any failed row — the pass continues.</para>
    /// <para>The former <c>ownerId</c>/<c>ownerEntityName</c> parameters were removed: no caller passed them
    /// (word-add-in-r1 note 080 §6.5 item 3), and a second way to set the owner is a way around the resolver.</para>
    /// </remarks>
    internal async Task<Guid> CreateTodoAsync(
        string name,
        string? regardingEntityName = null,
        Guid? regardingId = null,
        string? regardingDisplayName = null,
        string? notes = null,
        DateTime? dueDate = null,
        int? priorityScore = null,
        int? effortScore = null,
        Sprk.Bff.Api.Services.Dataverse.RecordOwnershipParent? ownershipSource = null,
        Guid? assignedToContactId = null,
        Guid? triggeringContactId = null,
        string? assigneeParentEntity = null,
        Guid? assigneeParentId = null,
        CancellationToken ct = default)
    {
        var entity = new Entity(EntityTodo)
        {
            [FieldTodoName] = name,
            ["statuscode"] = new OptionSetValue(StatusCodeOpen),
            ["statecode"] = new OptionSetValue(StateCodeActive)
        };

        if (!string.IsNullOrEmpty(notes))
            entity[FieldTodoNotes] = notes;

        if (dueDate.HasValue)
            entity[FieldTodoDueDate] = dueDate.Value;

        if (priorityScore.HasValue)
            entity[FieldTodoPriorityScore] = priorityScore.Value;

        if (effortScore.HasValue)
            entity[FieldTodoEffortScore] = effortScore.Value;

        if (assignedToContactId is { } suppliedAssignee && suppliedAssignee != Guid.Empty)
            entity[AssignedToDefaults.AssignedToAttribute] = new EntityReference("contact", suppliedAssignee);

        // ADR-024: regarding fields applied atomically by the builder when present.
        var hasRegarding = !string.IsNullOrEmpty(regardingEntityName) && regardingId.HasValue && regardingId.Value != Guid.Empty;
        if (hasRegarding)
        {
            if (_regardingBuilder is null)
            {
                throw new InvalidOperationException(
                    "TodoRegardingBuilder not initialized. Service was called before ExecuteAsync " +
                    "completed lazy resolution of Dataverse dependencies.");
            }

            await _regardingBuilder.ApplyResolverFieldsAsync(
                entity,
                regardingEntityName!,
                regardingId!.Value,
                regardingDisplayName ?? string.Empty,
                ct: ct);
        }

        // Task 146: owner from every parent now on the row (regarding + FR-26 stamps), or the standalone to-do's
        // content source. Resolved AFTER the regarding fields so the stamps count. No acting user on this path.
        if (_ownership is null)
        {
            throw new InvalidOperationException(
                "IRecordOwnershipResolver not initialized. Service was called before ExecuteAsync completed lazy "
                + "resolution of Dataverse dependencies; refusing to create an app-owned to-do (task 146).");
        }

        // UAC task 194b fix round R (B3): in sprk_todo's primary order (ForChild → ForRow; the regarding written above is its
        // subject). With no regarding, the content source — not a lookup on the row — is asked after whatever the row holds.
        var ownerContext = Sprk.Bff.Api.Services.Dataverse.RecordOwnershipContext.ForChild(entity);
        if (!hasRegarding && ownershipSource is { IsSpecified: true } source)
        {
            ownerContext = ownerContext with { Parents = ownerContext.Parents.Append(source).ToArray() };
        }

        var owner = await _ownership.ResolveOwnerAsync(ownerContext, ct);
        if (!owner.IsOwned)
        {
            throw new Sprk.Bff.Api.Services.Dataverse.RecordOwnerUnresolvedException(EntityTodo, owner);
        }

        entity[FieldOwnerId] = new EntityReference("team", owner.OwningTeamId!.Value);

        // Task 152 (#1044): name the person this to-do is FOR — after the regarding + core-ancestor stamp, so a parent
        // without responsible columns (an invoice) defers to its stamped core record.
        await AssignedToDefaults.ApplyAsync(
            _dataverse!,
            entity,
            triggeringContactId,
            assigneeParentEntity ?? regardingEntityName,
            assigneeParentId ?? regardingId,
            _logger,
            ct).ConfigureAwait(false);

        var todoId = await _dataverse!.CreateAsync(entity, ct);
        await RestampAfterCreateAsync(todoId, entity.Attributes.Keys.ToArray()).ConfigureAwait(false);
        return todoId;
    }

    /// <summary>
    /// #4948: a row created directly runs the same after-create step as the record-creation service's
    /// (<see cref="CoreAncestorAfterWriteRestamp.AfterWriteAsync"/>: the stamp columns only). It takes no caller token, has its own
    /// time limit and never throws: the to-do is committed, so the step's outcome never changes the rule's result.
    /// </summary>
    private async Task RestampAfterCreateAsync(Guid todoId, IReadOnlyCollection<string> writtenColumns)
    {
        try
        {
            _restamp ??= _serviceProvider.GetRequiredService<CoreAncestorAfterWriteRestamp>();
            var report = await _restamp.AfterWriteAsync(EntityTodo, todoId, writtenColumns)
                .WaitAsync(CoreAncestorAfterWriteRestamp.AfterCreateTimeLimit, CancellationToken.None).ConfigureAwait(false);
            if (!report.Complete)
            {
                _logger.LogWarning(
                    "To-do {TodoId} was created; its core-ancestor stamp did not finish (failures={Failures}).",
                    todoId, report.Failures.Count);
            }
        }
        catch (Exception ex)
        {
            _logger.LogWarning(
                "To-do {TodoId} was created; the step for its core-ancestor stamp failed ({ExceptionType}).",
                todoId, ex.GetType().Name);
        }
    }

    // ──────────────────────────────────────────────────────────────────────────
    // Dataverse queries for non-event entities
    // ──────────────────────────────────────────────────────────────────────────

    /// <summary>
    /// Queries active matters where utilizationpercent exceeds the configured threshold.
    /// </summary>
    /// <remarks>
    /// Uses QueryExpression via ServiceClient to query:
    ///   sprk_matter where statecode eq 0 and sprk_utilizationpercent gt {threshold}
    /// Explicit column selection per ADR-002.
    /// </remarks>
    private async Task<IEnumerable<MatterScanRecord>> QueryMattersOverBudgetAsync(CancellationToken ct)
    {
        // _dataverse is lazily resolved (nullable field) but these private query helpers only run after
        // the pass-level `if (_dataverse is null) return;` guard — non-null here. Task 152: queried through the
        // IGenericEntityService surface rather than an unwrapped ServiceClient — same query, and Rules 2/4/5 become
        // testable at the module boundary (their Assigned-To precedence is pinned by TodoGenerationServiceTests).

        // Task 016: the guard's columns, only where this environment has them (one remembered metadata read).
        var guardColumns = await _guard!.PresentColumnsForAsync("sprk_matter", ct);

        // Round 11: paged (ReadAllPagesAsync), not TopCount = 100. Most over budget first, so a capped run handles the
        // worst; the id ends the order so pages neither overlap nor skip.
        return await ReadAllPagesAsync("Rule 2", QueryPages(
            () =>
            {
                var query = new QueryExpression("sprk_matter")
                {
                    ColumnSet = new ColumnSet("sprk_matterid", "sprk_name", "sprk_utilizationpercent"),
                };
                // Task 016: the guard's columns, so Rule 2 asks MigrationGuard from the row it reads (no extra read). The query
                // leaves out the rows it suppresses, so an unreleased import does not use up the scan's cap (MaxScanPages).
                query.ColumnSet.AddColumns(guardColumns);
                MigrationGuard.LeaveOutSuppressed(query, guardColumns);
                query.Criteria.AddCondition("statecode", ConditionOperator.Equal, 0);
                query.Criteria.AddCondition(
                    "sprk_utilizationpercent", ConditionOperator.GreaterThan, _options.BudgetAlertThresholdPercent);
                query.AddOrder("sprk_utilizationpercent", OrderType.Descending);
                query.AddOrder("sprk_matterid", OrderType.Ascending);
                return query;
            },
            e => new MatterScanRecord
            {
                Id = e.Id,
                Name = e.GetAttributeValue<string>("sprk_name") ?? string.Empty,
                UtilizationPercent = e.GetAttributeValue<decimal?>("sprk_utilizationpercent") ?? 0m,
                ImportBatchId = MigrationGuardRow.From(e).ImportBatchId,
            }), ct);
    }

    /// <summary>
    /// Queries invoices under review: <c>sprk_invoice</c> where statecode is Active and statuscode is In Review
    /// (<see cref="Finance.InvoiceStatusCodes.InReview"/>; ebilling-r1 D-41 gave value 1 that name).
    /// </summary>
    /// <remarks>Explicit column selection per ADR-002.</remarks>
    private async Task<IEnumerable<InvoiceScanRecord>> QueryPendingInvoicesAsync(CancellationToken ct)
    {
        // _dataverse is lazily resolved (nullable field) but these private query helpers only run after
        // the pass-level `if (_dataverse is null) return;` guard — non-null here. Task 152: queried through the
        // IGenericEntityService surface rather than an unwrapped ServiceClient — same query, and Rules 2/4/5 become
        // testable at the module boundary (their Assigned-To precedence is pinned by TodoGenerationServiceTests).

        // Task 016 (E-4): the batch lookup, only where this environment has it (one remembered metadata read), so the
        // read still answers before task 012's invoice lookup is applied.
        var guardColumns = await _guard!.PresentColumnsForAsync(MigrationGuard.InvoiceTable, ct);

        // Round 11: paged (ReadAllPagesAsync), not TopCount = 100. Oldest first, so a capped run handles the longest
        // pending; the id ends the order so pages neither overlap nor skip.
        return await ReadAllPagesAsync("Rule 4", QueryPages(
            () =>
            {
                var query = new QueryExpression("sprk_invoice")
                {
                    ColumnSet = new ColumnSet("sprk_invoiceid", "sprk_name"),
                };
                query.ColumnSet.AddColumns(guardColumns);
                query.Criteria.AddCondition("statecode", ConditionOperator.Equal, Finance.InvoiceStatusCodes.StateActive);
                query.Criteria.AddCondition("statuscode", ConditionOperator.Equal, Finance.InvoiceStatusCodes.InReview);
                query.AddOrder("createdon", OrderType.Ascending);
                query.AddOrder("sprk_invoiceid", OrderType.Ascending);
                return query;
            },
            e => new InvoiceScanRecord
            {
                Id = e.Id,
                Name = e.GetAttributeValue<string>("sprk_name") ?? string.Empty,
                ImportBatchId = MigrationGuardRow.From(e).ImportBatchId,
            }), ct);
    }

    /// <summary>
    /// Queries task-type events that are open work (<see cref="EventStatusCode.IsOpenWork"/>).
    /// </summary>
    /// <remarks>
    /// Uses QueryExpression via ServiceClient.
    /// Explicit column selection per ADR-002.
    /// Note: r3 Phase 1 removed the legacy <c>sprk_todoflag</c> field from <c>sprk_event</c>,
    /// so we no longer filter on it. Every open-work event is a candidate.
    /// </remarks>
    private async Task<IEnumerable<TaskScanRecord>> QueryAssignedTasksAsync(CancellationToken ct)
    {
        // _dataverse is lazily resolved (nullable field) but these private query helpers only run after
        // the pass-level `if (_dataverse is null) return;` guard — non-null here. Task 152: queried through the
        // IGenericEntityService surface rather than an unwrapped ServiceClient — same query, and Rules 2/4/5 become
        // testable at the module boundary (their Assigned-To precedence is pinned by TodoGenerationServiceTests).

        // Task 097 round 10. The rule is for ASSIGNED events: sprk_assignedto — the column the To Do's "Assigned: X" person
        // comes from (TaskScanRecord.AssignedToContactId) — must be set. Without it every open-work event qualified, and
        // since new events default to Draft (open work, owner decision A) that was every event (spaarkedev1 2026-10-06:
        // 69 candidates, 58 unassigned; the old Open-only query had 12 unassigned among 20).

        // Task 016: the guard's columns, only where this environment has them (one remembered metadata read).
        var guardColumns = await _guard!.PresentColumnsForAsync(MigrationGuard.EventTable, ct);
        return await ReadAllPagesAsync("Rule 5", QueryPages(
            () =>
            {
                var query = new QueryExpression("sprk_event")
                {
                    ColumnSet = new ColumnSet("sprk_eventid", "sprk_eventname", AssignedToDefaults.AssignedToAttribute),
                };
                // Task 016: the guard's columns (batch lookup and sprk_source), read with the row. The query leaves out the
                // rows it suppresses: a migrated event stays suppressed after release, so it would use the scan's cap for good.
                query.ColumnSet.AddColumns(guardColumns);
                MigrationGuard.LeaveOutSuppressed(query, guardColumns);

                // OWNER DECISION A (task 097 round 9): the ONE "open work" predicate, EventStatusCode.IsOpenWork, selects the
                // events — expressed exactly as Rules 1 and 3 express it (statuscode ne each NOT-open status).
                foreach (var excluded in ExcludedFromGeneration)
                    query.Criteria.AddCondition("statuscode", ConditionOperator.NotEqual, excluded);
                query.Criteria.AddCondition(AssignedToDefaults.AssignedToAttribute, ConditionOperator.NotNull);

                // Rules engine task 500b: a docket candidate is not work yet. An event without a type code stays (as in Rules 1 and 3).
                var type = query.Criteria.AddFilter(LogicalOperator.Or);
                type.AddCondition("sprk_eventtypecode", ConditionOperator.Null);
                type.AddCondition("sprk_eventtypecode", ConditionOperator.NotEqual, Sprk.Bff.Api.Services.Rules.Intake.Gate.DocketCandidate.TypeCode);

                // Deterministic order — the same as Rules 1 and 3 (DataverseWebApiService.BuildEventQueryUrl): due date
                // ascending, newest first, then the id as the final tiebreak, so pages never overlap or skip rows.
                query.AddOrder("sprk_duedate", OrderType.Ascending);
                query.AddOrder("createdon", OrderType.Descending);
                query.AddOrder("sprk_eventid", OrderType.Ascending);
                return query;
            },
            e => new TaskScanRecord
            {
                Id = e.Id,
                Subject = e.GetAttributeValue<string>("sprk_eventname") ?? string.Empty,
                AssignedToContactId = e.GetAttributeValue<EntityReference>(AssignedToDefaults.AssignedToAttribute) is { } assignee
                    && assignee.Id != Guid.Empty
                    ? assignee.Id
                    : null,
                ImportBatchId = MigrationGuardRow.From(e).ImportBatchId,
                Source = MigrationGuardRow.From(e).EventSource,
            }), ct);
    }

    // ──────────────────────────────────────────────────────────────────────────
    // Paging (task 097 round 11) — the ONE pager every rule reads its candidates through
    // ──────────────────────────────────────────────────────────────────────────

    /// <summary>One page of a rule's candidates: the rows, whether more follow, and the cookie for the next page.</summary>
    internal readonly record struct ScanPage<T>(IReadOnlyList<T> Items, bool MoreRecords, string? PagingCookie);

    /// <summary>Candidates per page, for every rule.</summary>
    internal const int ScanPageSize = 100;

    /// <summary>
    /// Pages per rule per run (<see cref="ScanPageSize"/> × this = 5000 candidates per rule). Not raised: a run handles each
    /// candidate with at least an existence query plus a create (ownership, regarding, assignee reads), and five rules at
    /// 5000 each already exceed what fits in the scheduler's 2-hour run budget (ScheduledJobHostOptions.MaxRunDuration).
    /// It equals the Web API's 5000-row window, the hard bound for Rules 1 and 3.
    /// </summary>
    internal const int MaxScanPages = 50;

    /// <summary>
    /// Reads every page of a rule's candidates: page 1, then page N+1 with page N's returned cookie, until a page says no
    /// more follow — or <see cref="MaxScanPages"/> is reached, which is logged once and is never silent.
    /// </summary>
    private async Task<IReadOnlyList<T>> ReadAllPagesAsync<T>(
        string rule, Func<int, string?, CancellationToken, Task<ScanPage<T>>> readPage, CancellationToken ct)
    {
        var records = new List<T>();
        var page = 1;
        string? pagingCookie = null;
        while (true)
        {
            var result = await readPage(page, pagingCookie, ct);
            records.AddRange(result.Items);

            if (!result.MoreRecords)
                return records;

            if (page >= MaxScanPages)
            {
                // Every run starts again at page 1 in the same order, so what lies past the cap is not reached by a later
                // run either — only once enough earlier candidates leave the result set (closed, paid, under budget…).
                _logger.LogWarning(
                    "TodoGeneration {Rule}: read the first {Count} candidates ({Pages} pages) and stopped at the cap. "
                    + "Candidates after them are NOT processed this run, and will not be until earlier ones leave the "
                    + "result set (every run starts again at page 1).",
                    rule, records.Count, page);
                return records;
            }

            page++;
            pagingCookie = result.PagingCookie;
        }
    }

    /// <summary>A QueryExpression source: Dataverse paging by <see cref="PagingInfo"/>, the cookie carried forward.</summary>
    private Func<int, string?, CancellationToken, Task<ScanPage<T>>> QueryPages<T>(
        Func<QueryExpression> buildQuery, Func<Entity, T> map) => async (page, pagingCookie, ct) =>
    {
        var query = buildQuery();
        query.PageInfo = new PagingInfo { Count = ScanPageSize, PageNumber = page, PagingCookie = pagingCookie };
        var results = await _dataverse!.RetrieveMultipleAsync(query, ct);
        return new ScanPage<T>(results.Entities.Select(map).ToList(), results.MoreRecords, results.PagingCookie);
    };

    /// <summary>
    /// Rules 1 and 3's source: the app-only sprk_event query on <see cref="IEventDataverseService"/>, which the rules must
    /// keep — its due-date bounds are task 098's day boundary. That Web API query has no paging cookie: it pages by an
    /// ordered window (<c>$top = skip + top</c>, the order ending on <c>sprk_eventid</c>; the Web API rejects
    /// <c>$skip</c>), so the cookie stays null and "more" comes from the count, which Dataverse caps at 5000.
    /// </summary>
    private Func<int, string?, CancellationToken, Task<ScanPage<EventEntity>>> EventPages(
        DateTime? dueDateFrom, DateTime? dueDateTo) => async (page, _, ct) =>
    {
        var skip = (page - 1) * ScanPageSize;
        var (items, totalCount) = await _events!.QueryEventsAsync(
            dueDateFrom: dueDateFrom,
            dueDateTo: dueDateTo,
            skip: skip,
            top: ScanPageSize,
            excludeStatusCodes: ExcludedFromGeneration,
            ct: ct);
        var more = items.Length == ScanPageSize
            && (skip + ScanPageSize < totalCount || totalCount >= ScanPageSize * MaxScanPages);
        return new ScanPage<EventEntity>(items, more, null);
    };    // ──────────────────────────────────────────────────────────────────────────
    // Test seam
    // ──────────────────────────────────────────────────────────────────────────

    /// <summary>
    /// Data onboarding task 016: the event queries of Rules 1, 3 and 5 leave migrated events out, so no rule logs one. This logs how many
    /// active ones have no import batch (one count query per run; a count that fails is logged by the guard and changes nothing).
    /// </summary>
    private async Task LogFlaggedEventsWithoutBatchAsync(CancellationToken ct)
    {
        var active = new QueryExpression(MigrationGuard.EventTable);
        active.Criteria.AddCondition("statecode", ConditionOperator.Equal, 0);
        var guardColumns = await _guard!.PresentColumnsForAsync(MigrationGuard.EventTable, ct);
        if (await _guard.CountFlaggedWithoutBatchAsync(active, guardColumns, ct: ct) is { } count and > 0)
        {
            _logger.LogInformation(
                "TodoGeneration: {Count} active events left out of Rules 1, 3 and 5 ({ReasonCode})",
                count, MigrationGuard.ReasonFlagWithoutBatch);
        }
    }

    /// <summary>
    /// Data onboarding task 016 (FR-19): true when <see cref="MigrationGuard"/> suppresses the rule's row, logged with the
    /// row's id and the reason code only (never a column value). Runs first for each row, before any read or write the rule
    /// makes for it.
    /// </summary>
    private async Task<bool> IsSuppressedAsync(string rule, MigrationGuardRow row, Guid recordId, CancellationToken ct)
    {
        var suppression = await _guard!.GetSuppressionAsync(row, null, ct).ConfigureAwait(false);
        if (!suppression.IsSuppressed)
        {
            return false;
        }

        _logger.LogInformation(
            "TodoGeneration {Rule}: skipped {Table} {RecordId}, suppressed ({ReasonCode})",
            rule, row.Table, recordId, suppression.ReasonCode);
        return true;
    }

    /// <summary>
    /// Internal test seam (task 097 round 11): injects the two Dataverse services that <c>ExecuteAsync</c> otherwise
    /// resolves lazily (<c>TryEnsureDependencies</c>), so <see cref="RunGenerationPassAsync"/> can run against fakes
    /// without reflection into private fields (tests/CLAUDE.md B8). The production path never calls it.
    /// </summary>
    internal void SetDataverseForTest(IDataverseService dataverse, IEventDataverseService events)
    {
        _dataverse = dataverse ?? throw new ArgumentNullException(nameof(dataverse));
        _events = events ?? throw new ArgumentNullException(nameof(events));
        // Task 016: the production guard over the same fake, so a test's batch rows answer it as Dataverse would.
        _guard = new MigrationGuard(
            dataverse, Microsoft.Extensions.Logging.Abstractions.NullLogger<MigrationGuard>.Instance, _clock);
    }

    /// <summary>
    /// Internal test seam (task 146): injects the ownership resolver that <c>ExecuteAsync</c> otherwise resolves
    /// lazily, so creation paths can run without the BackgroundService loop — the same shape as
    /// <see cref="SetRegardingBuilderForTest"/>.
    /// </summary>
    internal void SetOwnershipResolverForTest(Sprk.Bff.Api.Services.Dataverse.IRecordOwnershipResolver ownership)
    {
        _ownership = ownership ?? throw new ArgumentNullException(nameof(ownership));
    }

    /// <summary>
    /// Internal test seam: allows unit tests to inject a pre-built
    /// <see cref="TodoRegardingBuilder"/> so creation paths can exercise resolver
    /// field population without running the full BackgroundService loop.
    /// </summary>
    internal void SetRegardingBuilderForTest(TodoRegardingBuilder builder)
    {
        _regardingBuilder = builder ?? throw new ArgumentNullException(nameof(builder));
    }
}
