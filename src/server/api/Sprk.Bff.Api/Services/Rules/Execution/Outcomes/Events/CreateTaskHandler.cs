using System.Globalization;
using NodaTime;
using Spaarke.Dataverse;
using Spaarke.Rules.Plans;
using Sprk.Bff.Api.Services.Rules.Execution.Core;

namespace Sprk.Bff.Api.Services.Rules.Execution.Outcomes.Events;

/// <summary>
/// The <see cref="IntentKind.CreateTask"/> outcome handler (spaarke-rules-engine-r1 task 403; design 8.1 CreateEvent, 6.2 task blocks; FR-05,
/// FR-14, FR-18): a Task, or a system Action, as one <c>sprk_event</c> row. The executor's claim row IS the effect: the engine creator writes
/// it once through the one server create (<see cref="EngineEventCreator"/>), with every stamp, the origin Engine, the intent key, the block id,
/// member key and closure group the intent carries (task 010 block decision: a text block id on each member, <c>BlockKeys.BlockId</c>), and the
/// source Action (<c>sprk_sourceaction</c>). This handler gives only the row's ordinary columns.
/// </summary>
/// <remarks>
/// <para><b>Idempotent on the intent id (task 402 D4).</b> <see cref="ApplyAsync"/> writes nothing: a resumed delivery of the same run, which
/// reaches it again, re-applies nothing, so a claimed intent is never re-applied with a different payload (wave 3b review K2). The first
/// delivery's row stands.</para>
/// <para><b>Columns written at create.</b> The name and type code (identity by code, design 6.7; rules never read the name), the base date of
/// a system Action, and, for a Task, its working due date <c>sprk_duedate</c> (the intent's rolled <see cref="CreateTaskIntent.DueDate"/>) and
/// the statutory bar <c>sprk_finalduedate</c> (ontology D-27 / D-63 Path A: the engine may set it). Task 404, after issue #3933 (PR #4009):
/// the due date is named by its one owner's constant (<see cref="EventStateColumns.DueDate"/>) in the owner's Date Only shape
/// (<see cref="DataverseDateOnly.Format"/>). It is a CREATE value, so it carries no reschedule stamps: <see cref="EventStateColumns.AddDueDate"/>
/// is the UPDATE builder (a due-date change), and <see cref="EventStateColumns"/> leaves a new row's initial values to the create pipeline. The
/// status triple is never named by this handler (<see cref="NeverWrittenAtCreate"/>): a new row takes the platform default, and a close or
/// cancel is an update through the owner. The one exception is not here: a Task planned closed (<see cref="CreateTaskIntent.ClosedOutcome"/>,
/// task 405c) is created closed by the engine creator (<see cref="EngineEventCreate.Closed"/>), from the owner's own builder.</para>
/// <para><b>No assignment email</b> (decision U-21): the create goes through the engine creator, never the Assign Task decision.</para>
/// <para><b>Drafts.</b> A Task has no draft form: a Draft gate is held for confirmation by the executor (<see cref="CanDraft"/> false).</para>
/// <para><b>Component justification (CLAUDE.md section 11).</b> (1) Existing: <c>IEventsCapability.CreateAsync</c> and
/// <c>IActionSeam.CreateTaskAsync</c> (person creates, no stamps or claim: task 402 D1), <see cref="EngineEventCreator"/> (the engine create).
/// (2) Extension: the creator is the write; this class only maps a plan intent onto its columns, which is the per-kind part the registry
/// (task 402) leaves to a handler. (3) Cost of doing nothing: every CreateTask intent is held (<c>HeldNoHandler</c>) and no engine Task is
/// ever created (FR-05, FR-18).</para>
/// </remarks>
internal sealed class CreateTaskHandler : IOutcomeHandler
{
    /// <summary>The <c>sprk_event</c> name column.</summary>
    internal const string NameColumn = "sprk_eventname";

    /// <summary>The <c>sprk_event</c> type code column (text 100): what rules and the evaluation job read (FR-06, design 6.7).</summary>
    internal const string TypeCodeColumn = "sprk_eventtypecode";

    /// <summary>The <c>sprk_event</c> name column's length.</summary>
    internal const int NameMaxLength = 200;

    /// <summary>
    /// The status triple, which this handler never names at create (issue #3933: a status change is an update through its one owner,
    /// <see cref="EventStateColumns.AddStatus"/>). A guard on <see cref="ClaimColumns"/>'s output, so a later edit that adds one fails the
    /// handler's tests, not a live write.
    /// </summary>
    internal static readonly IReadOnlyList<string> NeverWrittenAtCreate =
        [EventStateColumns.StateCode, EventStateColumns.StatusCode, EventStateColumns.CompletedDate];

    /// <inheritdoc />
    public IntentKind Kind => IntentKind.CreateTask;

    /// <inheritdoc />
    public bool CanDraft => false;

    /// <inheritdoc />
    public IReadOnlyDictionary<string, object?> ClaimColumns(OutcomeContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        var intent = context.Intent as CreateTaskIntent
                     ?? throw new ArgumentException($"The CreateTask handler was given a {context.Intent.Kind} intent.", nameof(context));

        var effect = EffectOf(intent);
        var columns = new Dictionary<string, object?>(StringComparer.Ordinal)
        {
            [NameColumn] = effect.Name,
            [TypeCodeColumn] = effect.TypeCode,
        };

        if (effect.BaseDate is { } baseDate)
            columns[EngineEventColumns.BaseDate] = baseDate.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        // Task 404 (#3933 fixed): the working due date, at create only (no reschedule stamps: see the class remarks).
        if (effect.DueDate is { } due)
            columns[EventStateColumns.DueDate] = DataverseDateOnly.Format(due);
        if (effect.FinalDueDate is { } bar)
            columns[EngineEventColumns.FinalDueDate] = bar.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

        return columns;
    }

    /// <summary>
    /// What a CreateTask intent makes of its row (task 409b): the ONE place the intent's ordinary columns are decided, asked by
    /// <see cref="ClaimColumns"/> at create and by the confirm route when a person confirms a held item, so the two cannot drift apart. The name
    /// and type code are never clipped beyond the name's length: a cut code would be another identity (the catalog sync, task 301, admits only
    /// codes that fit the column).
    /// </summary>
    internal static TaskEffect EffectOf(CreateTaskIntent intent)
    {
        ArgumentNullException.ThrowIfNull(intent);
        return intent.EventKind switch
        {
            PlanEventKind.SystemAction => new TaskEffect(Clip(intent.TypeCode, NameMaxLength), intent.TypeCode, IsTask: false,
                BaseDate: intent.BaseDate?.ToDateOnly(), DueDate: null, FinalDueDate: null),
            _ => new TaskEffect(Clip(intent.TypeCode, NameMaxLength), intent.TypeCode, IsTask: true,
                BaseDate: null, DueDate: intent.DueDate?.ToDateOnly(), FinalDueDate: intent.FinalDueDate?.ToDateOnly()),
        };
    }

    /// <inheritdoc />
    /// <remarks>The claim row is the Task: nothing more to write, on the first delivery or a resumed one.</remarks>
    public Task<OutcomeApplyResult> ApplyAsync(OutcomeContext context, OutcomeApplyMode mode, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(context);
        return Task.FromResult(OutcomeApplyResult.Done);
    }

    /// <inheritdoc />
    /// <remarks>Nothing of its own to undo: the executor releases the claim row, which is the Task.</remarks>
    public Task CompensateAsync(OutcomeContext context, CancellationToken ct) => Task.CompletedTask;

    /// <summary>A Date Only value as the Web API takes it.</summary>
    internal static string DateText(LocalDate date) => date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

    private static string Clip(string text, int max) => text.Length > max ? text[..max] : text;
}

/// <summary>
/// The ordinary columns a CreateTask intent gives its row (<see cref="CreateTaskHandler.EffectOf"/>), as typed values: a Task has a due date and
/// a statutory bar; a system Action has a base date. <paramref name="IsTask"/> says whether the row is assigned (task 404).
/// </summary>
internal sealed record TaskEffect(string Name, string TypeCode, bool IsTask, DateOnly? BaseDate, DateOnly? DueDate, DateOnly? FinalDueDate);
