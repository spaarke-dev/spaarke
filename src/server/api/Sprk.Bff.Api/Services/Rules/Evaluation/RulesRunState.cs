using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;
using Spaarke.Rules.Plans;

namespace Sprk.Bff.Api.Services.Rules.Evaluation;

/// <summary>How a run stands. Written to <c>sprk_result</c> as text; <c>sprk_status</c> carries the coarse pipeline status.</summary>
public enum RulesRunStatus
{
    /// <summary>The run row exists and a delivery is working on it (or a delivery failed and will be retried).</summary>
    InProgress,

    /// <summary>The Action was evaluated and the plan recorded, with nothing for a person to look at.</summary>
    Completed,

    /// <summary>The run finished and recorded what it could; its diagnostics say what it could not decide (a missing fact, a conflict, a content defect, facts that could not be read) or what to know (a warning).</summary>
    CompletedWithDiagnostics,

    /// <summary>The run could not evaluate or execute; <see cref="RulesRunState.ErrorCode"/> says why.</summary>
    Failed,
}

/// <summary>What a diagnostic asks of a person. Closed.</summary>
public enum RunDiagnosticSeverity
{
    /// <summary>Something was not decided or is not as it should be: review it.</summary>
    Review,

    /// <summary>Information only: never a review item, never blocking (review R4c-7).</summary>
    Info,
}

/// <summary>One diagnostic of a run, in the compact form the run record keeps beside the plan: ids, codes and fact names only, no message text.</summary>
/// <param name="Kind">A <see cref="PlanDiagnosticKind"/> name, or a run-level kind (<c>FactsUnavailable</c>).</param>
/// <param name="Severity">What it asks of a person.</param>
/// <param name="RuleKey">The rule concerned, when one is.</param>
/// <param name="MemberKey">The member concerned, when one is.</param>
/// <param name="MissingFacts">The missing fact names, when the kind is a missing fact; the fact that is not counted, for a renewal period's review (task 405n).</param>
/// <param name="ActionTypeCode">A not-started diagnostic's start Action type code.</param>
/// <param name="StageCode">A not-started diagnostic's right stage.</param>
/// <param name="StartStageCodes">A not-started diagnostic's start stages.</param>
/// <param name="Code">Task 405n: why a renewal period is shown, an executor code (<c>rules.exec.*</c>); task 405h: why a completion Action stays refused.</param>
/// <param name="RowIds">Task 405n: the renewal rows a person looks at; never what they hold. Task 405h: the completion Action.</param>
/// <param name="RightUnproven">Task 405h: true when the run's right (<see cref="RulesRunState.RightId"/>) comes from a stamp that is not proven, so a person
/// checks it before relying on it; null otherwise.</param>
public sealed record RunDiagnostic(
    string Kind,
    RunDiagnosticSeverity Severity,
    string? RuleKey = null,
    string? MemberKey = null,
    IReadOnlyList<string>? MissingFacts = null,
    string? ActionTypeCode = null,
    string? StageCode = null,
    IReadOnlyList<string>? StartStageCodes = null,
    string? Code = null,
    IReadOnlyList<Guid>? RowIds = null,
    bool? RightUnproven = null);

/// <summary>What the executor did with the plan (<see cref="PlanExecutionResult"/>), as the run records it.</summary>
/// <param name="State">The execution state name, or <c>NothingToExecute</c> when the plan has no intent, or <c>Skipped</c> (task 405a,
/// Q-IP-4043) when the run's right is Closed and nothing was evaluated.</param>
/// <param name="Code">The executor's stable code, when it gave one; <c>rules.subject.inactive</c> for a Skipped run.</param>
/// <param name="Intents">Task 402: each intent's state in plan order (the partial state a retry resumes from). Null when nothing ran.</param>
/// <param name="IntentsTruncated">True when <see cref="Intents"/> was cut to fit the run record (the applied ones are dropped first).</param>
public sealed record RunExecution(string State, string? Code = null, IReadOnlyList<IntentOutcome>? Intents = null, bool IntentsTruncated = false);

/// <summary>
/// Task 405h (slice 5): the engine rows a run met and did not use because they are not verified. A row that is secure, or of which that cannot be told, is not
/// in it, so it never says that there is one. <see cref="RowIds"/> stays on the server (uac-r2, 2026-12-24): an endpoint, an export or a screen shows the
/// code and the count at most, and one that returned the stored state as it is would have to leave the ids out.
/// </summary>
/// <param name="Code"><c>rules.exec.seal_refused</c>.</param>
/// <param name="Count">How many rows, each once.</param>
/// <param name="RowIds">Their ids, <see cref="MaxRowIds"/> at most: what a later delivery of the run compares its own with. Left out when the result would be too long.</param>
public sealed record RunRefusedRows(string Code, int Count, IReadOnlyList<Guid>? RowIds = null)
{
    /// <summary>The most ids a run keeps. Above it a later delivery cannot tell every row, so the count then stays at the larger of the two: never a row twice.</summary>
    public const int MaxRowIds = 50;

    /// <summary><paramref name="stored"/> with the rows of <paramref name="met"/> it does not have yet; null when there are none.</summary>
    internal static RunRefusedRows? Of(RunRefusedRows? stored, IEnumerable<Guid> met)
    {
        var ids = (stored?.RowIds ?? []).Union(met.Order()).ToList();
        var count = stored is null || stored.Count == (stored.RowIds?.Count ?? 0) ? ids.Count : Math.Max(stored.Count, ids.Count);
        return count == 0 ? null : new RunRefusedRows(Execution.Core.ExecutorCodes.SealRefused, count, ids.Count == 0 ? null : ids.Take(MaxRowIds).ToList());
    }

    /// <summary>These without <paramref name="row"/>, a row that is verified now; null when none is left.</summary>
    internal RunRefusedRows? Without(Guid row) =>
        RowIds is null || !RowIds.Contains(row) ? this
        : Count == 1 ? null
        : this with { Count = Count - 1, RowIds = RowIds.Where(id => id != row).ToList() };
}

/// <summary>Task 409b: the confirmation a confirmation row records: who (the authenticated caller's systemuser), which intent and Task, and the intent's version and plan at that moment.</summary>
public sealed record RunConfirmation(Guid ConfirmedBy, string IntentId, Guid TaskId, string RuleKey, string RuleVersion, string? PlanHash)
{
    /// <summary>
    /// Task 405n (uac-r2 2026-12-24): the note the confirmation went on with (a <see cref="RenewalItemCodes"/> code): the renewal switch is off, and what the item was
    /// planned from is no longer so, the period's outcome included, or could not be read. Null: none. It is no part of which confirmation this is.
    /// </summary>
    public string? Note { get; init; }
}

/// <summary>
/// Task 405b: the close a closure record records: the renewal Task, the member key its intent key binds, the outcome's catalog name, the completion
/// date (<c>yyyy-MM-dd</c>) and the closer (the checked caller's systemuser, never the request's). The right is <see cref="RulesRunState.RightId"/>.
/// </summary>
/// <param name="RenewalRowProblem">
/// Set when the close went through as another outcome than Completed although IP's renewal row of the period was missing or not trusted: the stable code
/// that says which (<c>rules.closure.renewal_missing</c>, <c>rules.closure.renewal_untrusted</c>). Such a close says nothing about whether the period is
/// paid. It is recorded only when that close replaces an open closure record; where no record exists the close's log line and its answer name the code.
/// Null on a record: the row was read and trusted when the close was recorded.
/// </param>
public sealed record RunClosure(Guid TaskId, string MemberKey, string Outcome, string CompletedOn, Guid ClosedBy, string? RenewalRowProblem = null);

/// <summary>Task 405o: the slot a check pass is for, with the keys of its rules in the release the pass was planned under. The period is in <see cref="RulesRunState.PassKey"/>.</summary>
/// <remarks>
/// Component justification (CLAUDE.md section 11). (1) Existing: <see cref="RenewalPeriodInput"/> names the slot of a rule that planned a period. (2) Extension: a plan that holds nothing for the
/// period has none of those. (3) Cost of doing nothing: such a pass, taken up again, would show nothing of its period.
/// </remarks>
/// <param name="Slot">The slot whose fingerprint the pass key names.</param>
/// <param name="RuleKeys">The keys of every rule of the slot.</param>
public sealed record RunCheckPass(string Slot, IReadOnlyList<string> RuleKeys);

/// <summary>
/// The stored form of one rules run (<c>sprk_processingjob.sprk_result</c>, job type RulesEvaluation; FR-17, task 106's constraint: the
/// plan's canonical JSON and its <c>sha256:</c> hash are on the run record). Ids, codes, dates, fact names and the plan: never rule
/// text, fact values beyond what the plan's own trace carries, or document text (ADR-015).
/// </summary>
/// <remarks>
/// <para><b>One run is about one right.</b> Its row is owned through the owner resolver over the source Action (uac-r2 absent-record
/// rule 2), so the plan is as walled as the Action is. It stores no total over other rights (rule 1: counts are computed per reader at
/// read time); the diagnostic and intent counts are those of this run's own plan and are not stored: read them from the plan.
/// <see cref="RefusedRows"/> counts the rows this run met itself, and never a secure one.</para>
/// <para><b>Size.</b> The column holds 50,000 characters. A plan that does not fit is left out (<see cref="PlanStored"/> false) and the hash
/// and the compact diagnostics stay, so a run is never lost for being large; the executor still received the whole plan.</para>
/// </remarks>
public sealed class RulesRunState
{
    /// <summary>The schema of this document.</summary>
    public const string SchemaId = "rules-run/1";

    /// <summary>The characters <c>sprk_result</c> holds.</summary>
    public const int MaxLength = 50_000;

    /// <summary>The most diagnostics a run keeps in its compact list (the plan, when stored, keeps all of its own).</summary>
    public const int MaxDiagnostics = 100;

    private static readonly JsonSerializerOptions Options = new(JsonSerializerDefaults.Web)
    {
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        Converters = { new JsonStringEnumConverter() },
    };

    /// <summary>The schema id.</summary>
    public string Schema { get; init; } = SchemaId;

    /// <summary>How the run stands.</summary>
    public RulesRunStatus Status { get; set; }

    /// <summary>The run id (the row's primary key).</summary>
    public Guid RunId { get; init; }

    /// <summary>The source Action's <c>sprk_event</c> row.</summary>
    public Guid ActionEventId { get; init; }

    /// <summary>The right the Action is about.</summary>
    public Guid RightId { get; init; }

    /// <summary>The family the Action named when the run was made, when it named one: a record, which decides nothing (task 405ag).</summary>
    public Guid? FamilyId { get; init; }

    /// <summary>The pass key (what distinguishes this evaluation of the Action from another).</summary>
    public string PassKey { get; init; } = string.Empty;

    /// <summary>The Action type code, when the Action row was read.</summary>
    public string? ActionTypeCode { get; set; }

    /// <summary>The run's as-of date, <c>yyyy-MM-dd</c>. Fixed at the first delivery so a retry evaluates as the first delivery did.</summary>
    public string? AsOf { get; init; }

    /// <summary>The instant the run began, ISO 8601 UTC; also the calendar lookup's known-at instant. Fixed at the first delivery.</summary>
    public string? EvaluatedAt { get; init; }

    /// <summary>The release the rules came from.</summary>
    public string? ReleaseId { get; set; }

    /// <summary>The applied release's content hash.</summary>
    public string? ReleaseContentHash { get; set; }

    /// <summary>The version of the docketing settings the run evaluated under.</summary>
    public string? SettingsVersion { get; set; }

    /// <summary>The engine version that produced the plan.</summary>
    public string? EngineVersion { get; set; }

    /// <summary>Where the facts came from (<c>Fixture</c>, <c>Ip</c>, <c>Synthetic</c>: the development-only synthetic portfolio).</summary>
    public string? FactSource { get; set; }

    /// <summary>The fact contract version of the source document.</summary>
    public string? FactContractVersion { get; set; }

    /// <summary>The facts the source reported null with the meaning "unknown" (names only).</summary>
    public IReadOnlyList<string>? UnknownFacts { get; set; }

    /// <summary>The plan's <c>sha256:</c> hash (<see cref="PlanJson.Hash"/>), when the run produced a plan.</summary>
    public string? PlanHash { get; set; }

    /// <summary>True when <see cref="Plan"/> is in this document.</summary>
    public bool PlanStored { get; set; }

    /// <summary>The plan's canonical JSON (<see cref="PlanJson.Canonical"/>), embedded as JSON.</summary>
    public JsonElement? Plan { get; set; }

    /// <summary>The compact diagnostics of the run: the plan's, then the run's own.</summary>
    public IReadOnlyList<RunDiagnostic>? Diagnostics { get; set; }

    /// <summary>True when the plan or the run had more diagnostics than <see cref="MaxDiagnostics"/>.</summary>
    public bool DiagnosticsTruncated { get; set; }

    /// <summary>
    /// Task 405n: what the plan's renewal parts were made from, written with the plan before its execution starts. Null when the plan has none, and on
    /// a run stored before this existed. It stays when the plan is dropped for size.
    /// </summary>
    public RenewalInputs? RenewalInputs { get; set; }

    /// <summary>
    /// Task 405o: what a check pass is for, set once it is found current and before anything is planned, so every later store of the run holds it. A pass that is taken up again applies this
    /// and nothing else. Null on every other run. It stays when the plan is dropped for size.
    /// </summary>
    public RunCheckPass? CheckPass { get; set; }

    /// <summary>What the executor did with the plan.</summary>
    public RunExecution? Execution { get; set; }

    /// <summary>Task 405h: the engine rows the run did not use because they are not verified. Null when there are none.</summary>
    public RunRefusedRows? RefusedRows { get; set; }

    /// <summary>
    /// Task 409b (binding for 406, ip-contract-alignment 19.1): who confirmed a held intent. Present only on a confirmation row written by
    /// <see cref="RunRecorder.BeginConfirmationAsync"/>; an evaluation run never holds one.
    /// </summary>
    public RunConfirmation? Confirmation { get; set; }

    /// <summary>
    /// Task 405b: the close a renewal Task was closed with. Present only on a closure record, which <see cref="RunRecorder"/> alone writes
    /// (<see cref="RunRecorder.OpenClosureAsync"/>, <see cref="RunRecorder.ClosureCompletion"/>).
    /// </summary>
    public RunClosure? Closure { get; set; }

    /// <summary>
    /// Task 500b: what the register knows of a docket candidate. Present only on a register entry, which <see cref="RunRecorder"/> alone writes
    /// (<see cref="RunRecorder.OpenCandidateAsync"/>).
    /// </summary>
    public RunCandidate? Candidate { get; set; }

    /// <summary>
    /// Task 408b-2: the Tasks a person left out when recording the Action. Present only on a choice row, which <see cref="RunRecorder"/> alone writes
    /// (<see cref="RunRecorder.RecordTaskChoiceAsync"/>); an evaluation run never holds one.
    /// </summary>
    public RunTaskChoice? TaskChoice { get; set; }

    /// <summary>
    /// Task 408b-2: a close of a Task at which a person left out Tasks of the Action it records. Present only on a close record, which <see cref="RunRecorder"/> alone writes
    /// (<see cref="RunRecorder.OpenCloseChoiceAsync"/>); an evaluation run never holds one.
    /// </summary>
    public RunCloseChoice? CloseChoice { get; set; }

    /// <summary>
    /// Task 405as: how finishing the present close of one Task stands. Present only on a row <see cref="RunRecorder"/> opens for it (<see cref="RunRecorder.OpenCloseFinishAsync"/>); an evaluation
    /// run never holds one.
    /// </summary>
    public RunCloseFinish? CloseFinish { get; set; }

    /// <summary>The stable code of the failure, when <see cref="Status"/> is Failed (and the last failed delivery's code while InProgress).</summary>
    public string? ErrorCode { get; set; }

    /// <summary>
    /// Clears what a delivery computes (facts, release, plan, diagnostics, execution, error), keeping the run's identity, as-of and instant.
    /// A delivery that takes a stored run up works from here, so nothing an earlier delivery stored can be mistaken for this one's result.
    /// </summary>
    public void ResetForAttempt()
    {
        ReleaseId = null;
        ReleaseContentHash = null;
        SettingsVersion = null;
        EngineVersion = null;
        FactSource = null;
        FactContractVersion = null;
        UnknownFacts = null;
        PlanHash = null;
        PlanStored = false;
        Plan = null;
        Diagnostics = null;
        DiagnosticsTruncated = false;
        RenewalInputs = null;
        CheckPass = null;
        Execution = null;
        RefusedRows = null;
        ErrorCode = null;
    }

    /// <summary>The JSON stored in <c>sprk_result</c>. Drops the ids of the refused rows, then the plan, then trims diagnostics, until it fits <see cref="MaxLength"/>.</summary>
    public string Serialize()
    {
        var json = JsonSerializer.Serialize(this, Options);
        if (json.Length <= MaxLength)
        {
            return json;
        }

        if (RefusedRows is { RowIds: not null } refused)
        {
            RefusedRows = refused with { RowIds = null };
            json = JsonSerializer.Serialize(this, Options);
            if (json.Length <= MaxLength)
            {
                return json;
            }
        }

        PlanStored = false;
        Plan = null;
        json = JsonSerializer.Serialize(this, Options);
        if (Diagnostics is { Count: > 1 } unordered)
        {
            Diagnostics = RunDiagnostics.ReviewFirst(unordered);
        }

        while (json.Length > MaxLength && Diagnostics is { Count: > 1 } diagnostics)
        {
            Diagnostics = diagnostics.Take(diagnostics.Count / 2).ToList();
            DiagnosticsTruncated = true;
            json = JsonSerializer.Serialize(this, Options);
        }

        // Task 402: then the per-intent states, the applied ones first (the claims on the rows keep them); a held or failed intent is kept longest.
        if (json.Length > MaxLength && Execution is { Intents.Count: > 0 } execution)
        {
            // The failed intent first (the one a retry resumes from), then the held ones in plan order (OrderBy is stable).
            var kept = execution.Intents.Where(i => i.State is not ("Applied" or "AlreadyApplied")).OrderBy(i => i.State == "Failed" ? 0 : 1).ToList();
            Execution = execution with { Intents = kept, IntentsTruncated = true };
            json = JsonSerializer.Serialize(this, Options);
            while (json.Length > MaxLength && Execution.Intents is { Count: > 0 } intents)
            {
                Execution = Execution with { Intents = intents.Take(intents.Count / 2).ToList() };
                json = JsonSerializer.Serialize(this, Options);
            }
        }

        return json;
    }

    /// <summary>Reads a stored document; null when the text is empty or is not a rules run (never throws).</summary>
    public static RulesRunState? TryParse(string? json)
    {
        if (string.IsNullOrWhiteSpace(json))
        {
            return null;
        }

        try
        {
            var state = JsonSerializer.Deserialize<RulesRunState>(json, Options);
            return state is not null && string.Equals(state.Schema, SchemaId, StringComparison.Ordinal) ? state : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    /// <summary>An as-of date as the state stores it.</summary>
    internal static string FormatDate(NodaTime.LocalDate date) =>
        date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

    /// <summary>An instant as the state stores it.</summary>
    internal static string FormatInstant(NodaTime.Instant instant) =>
        instant.ToString("uuuu'-'MM'-'dd'T'HH':'mm':'ss'Z'", CultureInfo.InvariantCulture);
}
