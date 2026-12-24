using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Sprk.Bff.Api.Services.Intake.Engine;

// The BFF side of the intake engine job's contract (spaarke-intake-pipeline-r1 task 014, ADR-004 A2). The other side is
// src/server/services/Sprk.Intake.EngineJob/entrypoint/envelope.py (task 001): a change to a name, a key or a path here is a change
// there. Messages carry ids and closed codes only (NFR-03, ADR-015); every blob path is DERIVED from the run id by this file.

/// <summary>The engine job's closed set of operations (envelope.py <c>OPERATIONS</c>).</summary>
public static class IntakeEngineOperations
{
    /// <summary><c>segment_clauses.py</c>: the draft's clause list (<c>clauses.json</c>), run BEFORE the edit-plan AI.</summary>
    public const string Segment = "segment";

    /// <summary>dry-run, redline, summary and check: the three .docx outputs, the check report and the refused-edit report.</summary>
    public const string Redline = "redline";

    public static bool IsKnown(string? operation) => operation is Segment or Redline;

    /// <summary>
    /// The engine operation a run step runs (task 015b-3a): the step's own name when it is an operation, or the part before the
    /// first <c>.</c> of <c>operation.suffix</c> when that part is a known operation (<c>redline.repair</c> runs <c>redline</c>: a
    /// repair step NAMES its operation, the way a step named <c>redline</c> does). Anything else is no engine operation (null).
    /// Task 021c-1: a step key of a subject k ≥ 1 (<c>segment@1</c>, <c>redline.repair@1</c>, <see cref="IntakeSubjectKeys"/>) is split
    /// first, so it runs the operation its step name runs.
    /// </summary>
    public static string? OperationOfStep(string? step)
    {
        if (string.IsNullOrEmpty(step))
        {
            return null;
        }

        step = IntakeSubjectKeys.Split(step).Name;
        if (IsKnown(step))
        {
            return step;
        }

        var dot = step.IndexOf('.');
        return dot > 0 && dot < step.Length - 1 && IsKnown(step[..dot]) ? step[..dot] : null;
    }

    /// <summary>
    /// True for a step named <c>operation.suffix</c> (task 015b: <c>redline.repair</c>), a repair of a first pass that already stands. Such a
    /// step is best effort: every outcome of its dispatch that is not a passed check is recorded as a skip
    /// (<see cref="IntakeEngineResultKinds.RepairSkipped"/>) and the run continues, never held or failed (owner rule 2026-12-01).
    /// </summary>
    /// <remarks>Task 021c-1: the key is split first (<c>redline.repair@1</c> is a repair step, <c>redline@1</c> is not).</remarks>
    public static bool IsRepairStep(string? step) =>
        OperationOfStep(step) is { } operation && operation != IntakeSubjectKeys.Split(step!).Name;

    /// <summary>The order the NDA harness dispatches them in; a dispatch later in this order is "ahead of" an earlier one.</summary>
    internal static int Order(string operation) => operation == Segment ? 1 : 2;

    /// <summary>The run stage the operation belongs to (the NDA harness's Analyse and Build): what a hold or failure shows.</summary>
    internal static IntakeRunStage StageOf(string operation) => operation == Segment ? IntakeRunStage.Analyse : IntakeRunStage.Build;
}

/// <summary>
/// The operations the engine job runs for the specialist contract agents (specialist-legal-agents-contracts-r2 task 014): a SEPARATE
/// closed set, so <see cref="IntakeEngineOperations"/> (and with it <c>OperationOfStep</c>, <c>Order</c> and <c>StageOf</c>) keeps its two
/// operations and no intake harness step can ever resolve to one of these. Their runs are <c>sprk_playbookrun</c> rows, never intake
/// runs. The envelope and the staging layout are the same (envelope.py <c>OPERATIONS</c>); only the completion handler differs
/// (<see cref="IEngineCompletionHandler"/>).
/// </summary>
public static class ContractEngineOperations
{
    /// <summary><c>segment_clauses.py</c> on <c>{runId}/in/source.docx</c>, exactly as <see cref="IntakeEngineOperations.Segment"/> runs it; <c>clauses.json</c> is written to <c>out/review-segment/{attempt}/</c>.</summary>
    public const string ReviewSegment = "review-segment";

    /// <summary><c>markup_reader.py</c> on <c>{runId}/in/source.docx</c> (optional <c>in/markup/{attempt}/clause-topics.json</c>); <c>markup.json</c> is the output.</summary>
    public const string Markup = "markup";

    /// <summary><c>library_grid.py</c> over the staged reviews under <c>in/library-grid/{attempt}/</c> (no source document); <c>grid.xlsx</c> and <c>grid.html</c> are the outputs.</summary>
    public const string LibraryGrid = "library-grid";

    /// <summary>
    /// <c>render_word_playbook.py</c> over the staged <c>playbook.json</c>, <c>catalogue.json</c> and optional <c>preface.json</c> under <c>in/export-playbook/{attempt}/</c>
    /// (no source document), always with <c>--check</c>; <c>playbook.docx</c> is the output, written to <c>out/export-playbook/{attempt}/</c>.
    /// </summary>
    public const string ExportPlaybook = "export-playbook";

    public static bool IsKnown(string? operation) => operation is ReviewSegment or Markup or LibraryGrid or ExportPlaybook;

    /// <summary>
    /// True for an operation that has no source document: the dispatcher may be given no <c>OpenSource</c> and stages none
    /// (<see cref="LibraryGrid"/> and <see cref="ExportPlaybook"/>). Every other operation (intake's two and the other contract ones) needs one.
    /// </summary>
    public static bool NeedsNoSource(string? operation) => operation is LibraryGrid or ExportPlaybook;
}

/// <summary>
/// The union of the engine job's operations: intake's (<see cref="IntakeEngineOperations"/>) and the contract agents'
/// (<see cref="ContractEngineOperations"/>). Used ONLY where the envelope itself is validated (<c>IntakeEngineDispatchId.IsValid</c>,
/// <c>IntakeEngineCompletion.TryParse</c>), never to decide what an intake run step does.
/// </summary>
public static class EngineOperations
{
    public static bool IsKnown(string? operation) => IntakeEngineOperations.IsKnown(operation) || ContractEngineOperations.IsKnown(operation);
}

/// <summary>The job types the contract agents' engine dispatches add.</summary>
public static class ContractEngineJobTypes
{
    /// <summary>
    /// BFF → its own jobs queue, scheduled (the hard timeout of a contract engine dispatch), handled by the contract agents' own
    /// <see cref="Sprk.Bff.Api.Services.Jobs.IJobHandler"/>. A Service Bus job type string only: it is NOT a <c>sprk_processingjob</c> JobType choice value
    /// (contract runs live on <c>sprk_playbookrun</c>).
    /// </summary>
    public const string Timeout = "ContractEngineTimeout";
}

/// <summary>
/// The bounds of a <see cref="ContractEngineOperations.LibraryGrid"/> and a <see cref="ContractEngineOperations.ExportPlaybook"/> dispatch.
/// <see cref="ContractEngineDispatchService"/> enforces them before anything is staged; the engine job's wrapper enforces them again, on the
/// staged listing and on what it downloads, before it runs the engine (engines.py / main.py mirror these values).
/// </summary>
public static class ContractEngineLimits
{
    /// <summary>The most review files one library grid takes.</summary>
    public const int MaxLibraryGridReviewFiles = 25;

    /// <summary>The most clauses files one library grid takes.</summary>
    public const int MaxLibraryGridClausesFiles = 25;

    /// <summary>The most bytes of input (topics, reviews and clauses together) one library grid takes: 10 MB.</summary>
    public const long MaxLibraryGridTotalInputBytes = 10L * 1024 * 1024;

    /// <summary>The most bytes one input file may be: 2 MB.</summary>
    public const long MaxLibraryGridFileBytes = 2L * 1024 * 1024;

    /// <summary>The most bytes one export-playbook input file (<c>playbook.json</c>, <c>catalogue.json</c>, <c>preface.json</c>) may be: 2 MB.</summary>
    public const long MaxExportPlaybookFileBytes = 2L * 1024 * 1024;

    /// <summary>The most bytes of input (the playbook, the catalogue and the preface together) one playbook export takes: 4 MB.</summary>
    public const long MaxExportPlaybookTotalInputBytes = 4L * 1024 * 1024;
}

/// <summary>
/// The <see cref="Harnesses.IntakeHarnessResultReference.Kind"/> of the step result a completion stores; its
/// <c>Reference</c> is the dispatch's output prefix (<see cref="IntakeEngineDispatchId.OutPrefix"/>), never a path from a message.
/// </summary>
public static class IntakeEngineResultKinds
{
    /// <summary>A completed <c>segment</c>: <c>clauses.json</c> is under the prefix.</summary>
    public const string Segment = "engine-segment";

    /// <summary>A completed <c>redline</c> whose <c>check_outputs</c> passed (a failed check never stores a result): the .docx files, <c>check-report.json</c> and <c>refused-report.json</c> are under the prefix.</summary>
    public const string RedlinePassed = "engine-redline-passed";

    /// <summary>
    /// A repair step (<see cref="IntakeEngineOperations.IsRepairStep"/>) whose dispatch did not end in a passed check: its <c>Reference</c> is
    /// the closed token <see cref="IntakeEngineRepairSkips.TokenFor"/> (<c>repair_skipped:{code}</c>), not an output prefix. Nothing under
    /// the dispatch's prefix is used.
    /// </summary>
    public const string RepairSkipped = "engine-repair-skipped";
}

/// <summary>The closed tokens of a repair step that was skipped (<see cref="IntakeEngineResultKinds.RepairSkipped"/>): a code only, never content.</summary>
public static class IntakeEngineRepairSkips
{
    /// <summary>The prefix of every skip token.</summary>
    public const string Prefix = "repair_skipped:";

    internal static readonly string[] Codes = ["check_failed", "plan_does_not_fit", "contract_error", "input_invalid", "timeout"];

    /// <summary>The token for the code a hold or fail would have carried (<see cref="IntakeEngineCodes"/>); an unknown code is a contract error.</summary>
    public static string TokenFor(string engineCode) => Prefix + engineCode switch
    {
        IntakeEngineCodes.CheckFailed => "check_failed",
        IntakeEngineCodes.PlanDoesNotFit => "plan_does_not_fit",
        IntakeEngineCodes.InputInvalid => "input_invalid",
        IntakeEngineCodes.Timeout => "timeout",
        _ => "contract_error",
    };

    public static bool IsToken(string? reference) =>
        reference is not null && reference.StartsWith(Prefix, StringComparison.Ordinal) && Codes.Contains(reference[Prefix.Length..], StringComparer.Ordinal);
}

/// <summary>The job types of the engine's three messages.</summary>
public static class IntakeEngineJobTypes
{
    /// <summary>BFF → <c>intake-engine-requests</c> (envelope.py <c>REQUEST_JOB_TYPE</c>).</summary>
    public const string Request = "IntakeEngineRun";

    /// <summary>Engine → <c>intake-engine-completions</c> (envelope.py <c>COMPLETION_JOB_TYPE</c>); handled by <c>IntakeEngineCompletionJobHandler</c>.</summary>
    public const string Completed = "IntakeEngineCompleted";

    /// <summary>BFF → its own jobs queue, scheduled (the hard timeout); handled by <c>IntakeEngineTimeoutJobHandler</c>.</summary>
    public const string Timeout = "IntakeEngineTimeout";
}

/// <summary>The outcome codes an engine completion may carry (engines.py), and the check outcomes of a completed redline.</summary>
public static class IntakeEngineOutcomes
{
    public const string Completed = "completed";
    public const string PlanDoesNotFit = "plan_does_not_fit";
    public const string InputInvalid = "input_invalid";
    public const string ContractError = "contract_error";

    public const string CheckPassed = "passed";
    public const string CheckFailed = "failed";
}

/// <summary>The closed codes a run is held or failed with by the engine plumbing; shown as admin-attention text and logged, never content.</summary>
public static class IntakeEngineCodes
{
    /// <summary>No staging endpoint is configured on this stamp (no engine deployed): nothing was staged or sent.</summary>
    public const string NotConfigured = "intake.engine_not_configured";

    /// <summary><c>check_outputs</c> failed on the engine's outputs (FR-09c): held, nothing is sent for approval.</summary>
    public const string CheckFailed = "intake.engine_check_failed";

    /// <summary>The edit plan breaks the engine contract (or, in the engine's all-or-nothing mode, an edit does not fit): held.</summary>
    public const string PlanDoesNotFit = "intake.engine_plan_does_not_fit";

    /// <summary>The engine broke its own documented contract (an unknown code, bad stderr, an unreadable check): held.</summary>
    public const string ContractError = "intake.engine_contract_error";

    /// <summary>The engine could not read the draft (not a usable .docx): the run can never succeed, so it Fails.</summary>
    public const string InputInvalid = "intake.engine_input_invalid";

    /// <summary>No completion arrived within the hard timeout (NFR-05): the run is held with this code, "engine timeout".</summary>
    public const string Timeout = "intake.engine_timeout";

    /// <summary>A completion or timeout message names an operation that is not intake's (<see cref="IntakeEngineOperations.IsKnown"/>): refused, poisoned; no run is read.</summary>
    public const string NotAnIntakeOperation = "intake.engine_not_an_intake_operation";
}

/// <summary>
/// One dispatch of the engine job: a run, an operation and a dispatch attempt. Its <see cref="Key"/> is the request's idempotency
/// key (<c>IntakeEngine:{runId}:{operation}:{dispatchAttempt}</c>, envelope.py <c>idempotency_key</c>) and the run's
/// <c>sprk_engineexecutionid</c>; every staging path is derived from it, never read from a message.
/// </summary>
/// <remarks>
/// One run dispatches <c>segment</c> and then <c>redline</c> under the same attempt, so the key carries the operation. A second pass
/// over the same operation (the refused-edit rewrite, a re-drive after a held check) uses the next attempt: an attempt is spent once
/// its completion was handled, and its staged inputs and outputs are never overwritten.
/// <para>
/// Task 021c-2b: <see cref="Subject"/> is the run's subject document (0 for the first and for a run with one). It selects only the staged
/// source (<see cref="Source"/>); every other name below stays as it was, because the orchestrator's run-wide attempt numbering gives each
/// subject's dispatch its own attempt, so <see cref="Key"/> and the paths derived from it are already distinct per subject. It is not part
/// of <see cref="Key"/>, so a completion (which carries no subject) still names its dispatch, and the subject is never needed to read it.
/// </para>
/// </remarks>
/// <param name="RunId">The run.</param>
/// <param name="Operation">The engine operation.</param>
/// <param name="DispatchAttempt">The run-wide dispatch attempt.</param>
/// <param name="Subject">The subject document, 0 for the first.</param>
public readonly record struct IntakeEngineDispatchId(Guid RunId, string Operation, int DispatchAttempt, int Subject = 0)
{
    /// <summary>The engine's own bound (envelope.py <c>MAX_DISPATCH_ATTEMPT</c>).</summary>
    public const int MaxDispatchAttempt = 1000;

    /// <summary>The engine's own bound on the subject number (envelope.py <c>MAX_SUBJECTS</c> - 1): the BFF's default <c>MaxSubjectsPerRun</c> of 3 allows subjects 0..2.</summary>
    public const int MaxSubject = 2;

    /// <summary>
    /// True when the operation is known (intake's or a contract agent's: <see cref="EngineOperations.IsKnown"/>), the run id is set, the attempt is in
    /// 1..<see cref="MaxDispatchAttempt"/> and the subject is in 0..<see cref="MaxSubject"/>.
    /// </summary>
    public bool IsValid => RunId != Guid.Empty && EngineOperations.IsKnown(Operation) && DispatchAttempt is >= 1 and <= MaxDispatchAttempt
        && Subject is >= 0 and <= MaxSubject;

    /// <summary>The engine request's idempotency key and the run's execution id.</summary>
    public string Key => $"IntakeEngine:{RunId:D}:{Operation}:{DispatchAttempt.ToString(CultureInfo.InvariantCulture)}";

    /// <summary>The scheduled timeout message's idempotency key.</summary>
    public string TimeoutKey => $"IntakeEngineTimeout:{RunId:D}:{Operation}:{DispatchAttempt.ToString(CultureInfo.InvariantCulture)}";

    /// <summary>The scheduled timeout message's idempotency key for another timeout job type (<see cref="ContractEngineJobTypes.Timeout"/>): <c>{jobType}:{runId}:{operation}:{attempt}</c>.</summary>
    internal string TimeoutKeyFor(string jobType) => $"{jobType}:{RunId:D}:{Operation}:{DispatchAttempt.ToString(CultureInfo.InvariantCulture)}";

    /// <summary>The run state marker that the continuation of this dispatch's completion was enqueued.</summary>
    public string ContinuationMarker => $"engine-continued:{Operation}:{DispatchAttempt.ToString(CultureInfo.InvariantCulture)}";

    // Staging layout (envelope.py): the BFF writes in/, the job writes out/ and markers/. dispatch/ is the BFF's, under in/.

    /// <summary>
    /// The subject's draft: <c>{runId}/in/source.docx</c> for subject 0, <c>{runId}/in/source@{k}.docx</c> for subject k ≥ 1
    /// (<see cref="IntakeSubjectKeys.Scope"/>), so two subjects never share a staged source.
    /// </summary>
    public string Source => $"{RunId:D}/in/{IntakeSubjectKeys.Scope("source", Subject)}.docx";

    /// <summary>The edit plan of one redline attempt: <c>{runId}/in/redline/{attempt}/plan.json</c>.</summary>
    public string Plan => $"{RunId:D}/in/redline/{DispatchAttempt.ToString(CultureInfo.InvariantCulture)}/plan.json";

    /// <summary>Written once the request was sent: <c>{runId}/in/dispatch/{operation}/{attempt}.json</c> (a repeat dispatch sends nothing).</summary>
    public string DispatchMarker => $"{RunId:D}/in/dispatch/{Operation}/{DispatchAttempt.ToString(CultureInfo.InvariantCulture)}.json";

    /// <summary>Where the job writes this dispatch's outputs: <c>{runId}/out/{operation}/{attempt}/</c>. The run's stored step result references it.</summary>
    public string OutPrefix => $"{RunId:D}/out/{Operation}/{DispatchAttempt.ToString(CultureInfo.InvariantCulture)}/";

    /// <summary>One named output of this dispatch (<c>clauses.json</c>, <c>check-report.json</c>, <c>refused-report.json</c>, the .docx files).</summary>
    public string Output(string name) => OutPrefix + name;

    /// <summary>
    /// Position in a run's dispatch history: later attempts are "ahead", and within an attempt <c>redline</c> follows <c>segment</c>.
    /// A harness numbers its dispatches so this order is the order it sends them in; the orchestrator's run-wide numbering
    /// (<c>IntakeRunState.BeginExternalStep</c>) does this, including after a re-drive.
    /// </summary>
    internal (int Attempt, int Operation) Position => (DispatchAttempt, IntakeEngineOperations.Order(Operation));

    /// <summary>Reads a key written by <see cref="Key"/>; anything else (null, another shape, a bad run id or attempt) is false.</summary>
    public static bool TryParseKey(string? key, out IntakeEngineDispatchId id)
    {
        id = default;
        var parts = key?.Split(':');
        if (parts is not { Length: 4 } || parts[0] != "IntakeEngine"
            || !Guid.TryParseExact(parts[1], "D", out var runId)
            || !int.TryParse(parts[3], NumberStyles.None, CultureInfo.InvariantCulture, out var attempt))
        {
            return false;
        }

        var parsed = new IntakeEngineDispatchId(runId, parts[2], attempt);
        if (!parsed.IsValid || parsed.Key != key)
        {
            return false;
        }

        id = parsed;
        return true;
    }

    /// <summary>A deterministic job id for a message of this dispatch (a re-sent message is recognisably the same job).</summary>
    internal Guid JobIdFor(string jobType)
    {
        var hash = SHA256.HashData(Encoding.UTF8.GetBytes($"{jobType}|{Key}"));
        var bytes = hash.AsSpan(0, 16).ToArray();
        bytes[7] = (byte)((bytes[7] & 0x0F) | 0x50); // version 5 (name-based) in the Guid byte layout
        bytes[8] = (byte)((bytes[8] & 0x3F) | 0x80); // RFC 4122 variant
        return new Guid(bytes);
    }
}

/// <summary>
/// The payload of the engine request: the closed set <c>{operation, runId, dispatchAttempt}</c> plus, for a subject k ≥ 1 only,
/// <c>subject</c> (envelope.py <c>_PAYLOAD</c>, <c>_PAYLOAD_OPTIONAL</c>). Subject 0 is the absent property, so a one-subject run's message
/// is the one an engine image built before subjects accepts.
/// </summary>
public sealed record IntakeEngineRequestPayload(
    string Operation,
    Guid RunId,
    int DispatchAttempt,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] int? Subject = null)
{
    /// <summary>The payload of <paramref name="id"/>: <c>subject</c> only when it is not 0.</summary>
    internal static IntakeEngineRequestPayload For(IntakeEngineDispatchId id) =>
        new(id.Operation, id.RunId, id.DispatchAttempt, id.Subject == 0 ? null : id.Subject);
}

/// <summary>The payload of the scheduled timeout: the same three ids.</summary>
public sealed record IntakeEngineTimeoutPayload(string Operation, Guid RunId, int DispatchAttempt);

/// <summary>
/// What the BFF reads from an engine completion (UNTRUSTED: it comes from the container that parses untrusted documents): the
/// dispatch it names, the outcome and the check outcome, each checked against its closed set. Nothing else in the message is read,
/// and no path in it is ever used (ADR-028).
/// </summary>
public sealed record IntakeEngineCompletion(IntakeEngineDispatchId Dispatch, string Outcome, string? CheckOutcome, int RefusedEdits)
{
    private static readonly string[] Outcomes =
        [IntakeEngineOutcomes.Completed, IntakeEngineOutcomes.PlanDoesNotFit, IntakeEngineOutcomes.InputInvalid, IntakeEngineOutcomes.ContractError];

    /// <summary>The refused-edit count is logged only, so it is bounded.</summary>
    private const int MaxLoggedCount = 10_000;

    /// <summary>Reads the payload; false (and no value) when the dispatch ids or the outcome are not in their closed sets.</summary>
    public static bool TryParse(JsonDocument? payload, out IntakeEngineCompletion? completion)
    {
        completion = null;
        if (payload is null || payload.RootElement.ValueKind != JsonValueKind.Object)
        {
            return false;
        }

        var root = payload.RootElement;
        if (!TryString(root, "operation", out var operation) || !TryString(root, "runId", out var runIdText)
            || !TryString(root, "outcome", out var outcome)
            || !root.TryGetProperty("dispatchAttempt", out var attemptElement)
            || attemptElement.ValueKind != JsonValueKind.Number || !attemptElement.TryGetInt32(out var attempt)
            || !Guid.TryParseExact(runIdText, "D", out var runId))
        {
            return false;
        }

        var dispatch = new IntakeEngineDispatchId(runId, operation, attempt);
        if (!dispatch.IsValid || !Outcomes.Contains(outcome, StringComparer.Ordinal))
        {
            return false;
        }

        // checkOutcome is null for a segment and for every outcome but a completed redline; any other value is treated as absent
        // by the handler (a completed redline without a valid check outcome is a contract error, never a pass).
        var check = TryString(root, "checkOutcome", out var checkText)
            && (checkText == IntakeEngineOutcomes.CheckPassed || checkText == IntakeEngineOutcomes.CheckFailed)
            ? checkText
            : null;

        var refused = root.TryGetProperty("refusedEdits", out var refusedElement) && refusedElement.ValueKind == JsonValueKind.Array
            ? Math.Min(refusedElement.GetArrayLength(), MaxLoggedCount)
            : 0;

        completion = new IntakeEngineCompletion(dispatch, outcome, check, refused);
        return true;
    }

    private static bool TryString(JsonElement root, string name, out string value)
    {
        value = string.Empty;
        if (!root.TryGetProperty(name, out var element) || element.ValueKind != JsonValueKind.String)
        {
            return false;
        }

        value = element.GetString() ?? string.Empty;
        return value.Length > 0;
    }
}

/// <summary>The JSON options the engine's messages use (camelCase, as <c>JobSubmissionService</c> serialises a <c>JobContract</c>).</summary>
internal static class IntakeEngineJson
{
    internal static readonly JsonSerializerOptions Options = new(JsonSerializerDefaults.Web)
    {
        DefaultIgnoreCondition = JsonIgnoreCondition.Never,
    };

    /// <summary>A correlation id the engine accepts (envelope.py <c>_CORRELATION_RE</c>): <c>^[A-Za-z0-9._:|-]{1,128}$</c>.</summary>
    internal static bool IsEngineSafeCorrelationId(string? value) =>
        value is { Length: >= 1 and <= 128 } && value.All(c => c is (>= 'A' and <= 'Z') or (>= 'a' and <= 'z') or (>= '0' and <= '9') or '.' or '_' or ':' or '|' or '-');
}
