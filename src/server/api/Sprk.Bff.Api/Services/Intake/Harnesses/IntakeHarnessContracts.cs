using System.Text.Json.Serialization;

namespace Sprk.Bff.Api.Services.Intake.Harnesses;

// The intake harness contract records (spec FR-08: "takes request, run and content, and returns
// documents, results, an approval-required flag, a return payload and a persist hook"). Task 013 split the
// single RunAsync into named steps (IIntakeHarness remarks); the approval flag and return payload now come from
// the persist hook, because the outputs only exist once it has filed them.
// Every member is an id, a deterministic token or a staged-blob reference — never document bytes
// and never user-supplied text (NFR-03, ADR-015). The records are plain and serializable so the
// orchestrator can store a stage's result on the run and resume from it (FR-07).

/// <summary>The routing key a harness is chosen by: request type plus classified document type.</summary>
/// <param name="RequestType">Deterministic request-type token (e.g. <c>nda</c>).</param>
/// <param name="DocumentType">Classified document type (e.g. <c>nda</c>); null when not classified.</param>
public sealed record IntakeHarnessRoute(string RequestType, string? DocumentType);

/// <summary>One piece of submitted content, by reference.</summary>
public sealed record IntakeContentReference
{
    /// <summary>The <c>sprk_document</c> id when the content is already filed; otherwise null.</summary>
    public Guid? DocumentId { get; init; }

    /// <summary>Stamp-private staging blob path when the content is staged; otherwise null.</summary>
    public string? StagedBlobPath { get; init; }

    /// <summary>File name as filed (display and extension routing only).</summary>
    public string? FileName { get; init; }

    /// <summary>MIME type, when known.</summary>
    public string? MimeType { get; init; }
}

/// <summary>The input to a harness: the request, the run and the content.</summary>
public sealed record IntakeHarnessRequest
{
    /// <summary>The request (<c>sprk_servicerequest</c>) id.</summary>
    public required Guid RequestId { get; init; }

    /// <summary>The run (<c>sprk_processingjob</c>) id: one pass over the request.</summary>
    public required Guid RunId { get; init; }

    /// <summary>The routing key the harness was chosen by.</summary>
    public required IntakeHarnessRoute Route { get; init; }

    /// <summary>The submitted content, by reference.</summary>
    public IReadOnlyList<IntakeContentReference> Content { get; init; } = Array.Empty<IntakeContentReference>();

    /// <summary>End-to-end correlation id (door → run → engine → return).</summary>
    public string? CorrelationId { get; init; }

    /// <summary>
    /// For an external step: the engine dispatch attempt to send it under (<c>IntakeEngineDispatchRequest.DispatchAttempt</c>, #3353). 1
    /// the first time the step starts; one higher each time it starts again after its wait ended without a result and an administrator
    /// re-drove the run. A repeat delivery of the same start keeps the number. 1 for a step that is not external.
    /// </summary>
    public int DispatchAttempt { get; init; } = 1;

    /// <summary>
    /// Task 021c-1 (design §3): which of the run's subject documents this call is about, 0 first. <see cref="Content"/> then holds that
    /// subject only, and the completed steps passed with it are that subject's, by step name. A harness keys anything it creates per
    /// subject with <c>IntakeSubjectKeys.Scope(name, Subject)</c>, so subject 0 keeps the keys and ids of a run with one subject.
    /// </summary>
    public int Subject { get; init; }

    /// <summary>
    /// True on the delivery of the run's job that is the last one the broker will make (<c>JobContract.IsFinalDelivery</c>): a step that
    /// would otherwise throw a transient fault for a retry, and can end in a defined outcome that lets the run go on, ends in it now.
    /// A step that has no such outcome ignores this.
    /// </summary>
    public bool IsFinalDelivery { get; init; }
}

/// <summary>Which FR-07 stage a harness step belongs to (it is shown as the run's current stage while it runs).</summary>
public enum IntakeHarnessStage
{
    /// <summary>Stage 5: work out what to change (NDA: segmentation, then the edit plan).</summary>
    Analyse = 5,

    /// <summary>Stage 6: produce the outputs (NDA: the redline engine job).</summary>
    Build = 6,
}

/// <summary>One named step of a harness (task 013: the split of the former single <c>RunAsync</c>).</summary>
/// <param name="Name">Token, unique within the harness and stable across releases (the stored results are keyed by it).</param>
/// <param name="Stage">The FR-07 stage the step belongs to.</param>
/// <param name="External">
/// True when the step's result arrives later from outside the BFF (an engine job). The orchestrator marks the step
/// awaiting BEFORE it is called (marker before send, FR-07), and a duplicate delivery does not call it again while the
/// mark stands.
/// </param>
public sealed record IntakeHarnessStep(string Name, IntakeHarnessStage Stage, bool External = false);

/// <summary>One structured result of a run (a step result or an analysis output), by reference.</summary>
public sealed record IntakeHarnessResultReference
{
    /// <summary>Harness-defined kind token (e.g. <c>segmentation</c>, <c>edit-plan</c>, <c>redline</c>).</summary>
    public required string Kind { get; init; }

    /// <summary>Where the result lives: a staging blob path or a record id, as the kind defines. Never content.</summary>
    public required string Reference { get; init; }
}

/// <summary>How a step ended.</summary>
public enum IntakeHarnessStepOutcomeKind
{
    /// <summary>The step's result exists and is referenced by <see cref="IntakeHarnessStepOutcome.Result"/>.</summary>
    Completed = 0,

    /// <summary>External work was started; its completion (task 014) records the result and re-enqueues the run.</summary>
    Dispatched = 1,

    /// <summary>The run cannot continue without an administrator (<see cref="IntakeHarnessStepOutcome.HoldCode"/>).</summary>
    Held = 2,
}

/// <summary>The answer of <see cref="IIntakeHarness.RunStepAsync"/>.</summary>
public sealed record IntakeHarnessStepOutcome
{
    public required IntakeHarnessStepOutcomeKind Kind { get; init; }

    /// <summary>The step's result (<see cref="IntakeHarnessStepOutcomeKind.Completed"/> only).</summary>
    public IntakeHarnessResultReference? Result { get; init; }

    /// <summary>The external execution id (<see cref="IntakeHarnessStepOutcomeKind.Dispatched"/>; recorded on <c>sprk_engineexecutionid</c>).</summary>
    public string? ExecutionId { get; init; }

    /// <summary>A closed reason code (<see cref="IntakeHarnessStepOutcomeKind.Held"/>), shown as admin-attention text. Never content.</summary>
    public string? HoldCode { get; init; }

    public static IntakeHarnessStepOutcome Completed(IntakeHarnessResultReference result) =>
        new() { Kind = IntakeHarnessStepOutcomeKind.Completed, Result = result ?? throw new ArgumentNullException(nameof(result)) };

    public static IntakeHarnessStepOutcome Dispatched(string? executionId) =>
        new() { Kind = IntakeHarnessStepOutcomeKind.Dispatched, ExecutionId = executionId };

    public static IntakeHarnessStepOutcome Held(string holdCode) =>
        new() { Kind = IntakeHarnessStepOutcomeKind.Held, HoldCode = holdCode };
}

/// <summary>What returns through the door the request came in by, by document role.</summary>
public sealed record IntakeHarnessReturnPayload
{
    /// <summary>Roles (keys of <see cref="IntakeHarnessPersistResult.DocumentIdsByRole"/>) of the documents to return.</summary>
    public IReadOnlyList<string> DocumentRoles { get; init; } = Array.Empty<string>();
}

/// <summary>The output of the persist hook: the ids it wrote, and what happens next.</summary>
public sealed record IntakeHarnessPersistResult
{
    /// <summary>Filed <c>sprk_document</c> ids by document role.</summary>
    public IReadOnlyDictionary<string, Guid> DocumentIdsByRole { get; init; } =
        new Dictionary<string, Guid>(StringComparer.OrdinalIgnoreCase);

    /// <summary>Written result record ids (e.g. <c>sprk_analysis</c>), by result kind.</summary>
    public IReadOnlyDictionary<string, Guid> ResultIdsByKind { get; init; } =
        new Dictionary<string, Guid>(StringComparer.OrdinalIgnoreCase);

    /// <summary>The document the run produced, recorded on the run's <c>sprk_outputdocument</c> lookup; null when none.</summary>
    public Guid? OutputDocumentId { get; init; }

    /// <summary>
    /// Whether an attorney must approve before anything returns (FR-11). Defaults to <c>true</c>:
    /// AI output never leaves without approval unless a harness states otherwise.
    /// </summary>
    public bool ApprovalRequired { get; init; } = true;

    /// <summary>What to return through the door once approved (or immediately when no approval is required).</summary>
    public IntakeHarnessReturnPayload ReturnPayload { get; init; } = new();

    /// <summary>
    /// The standard the outputs were produced against, name and version (task 015, NFR-09: e.g. "Spaarke NDA – Mutual v1.3"),
    /// stamped on the run. Null when the harness works against no standard.
    /// </summary>
    public string? SourceStandard { get; init; }

    /// <summary>
    /// Task 015 (FR-09f, skip-and-report): the edits that were NOT applied and are left for the attorney to make by hand, so the run
    /// shows them before the external copy is approved. Codes and ids only, never clause text.
    /// </summary>
    public IReadOnlyList<IntakeRefusedEdit> RefusedEdits { get; init; } = Array.Empty<IntakeRefusedEdit>();

    /// <summary>
    /// The items of this document the harness could not place, for a person (rules engine task 511). With any, the whole run ends in manual
    /// triage with one Work Item that names them; what was filed stays filed. Only with <see cref="ApprovalRequired"/> false and nothing to
    /// return, in every document of the run; anything else is held as a broken contract.
    /// </summary>
    public IReadOnlyList<IntakeUnplacedItem> UnplacedItems { get; init; } = Array.Empty<IntakeUnplacedItem>();

    /// <summary>
    /// The harness filed everything and no document goes back to the requester (rules engine task 511): the run ends Returned without a
    /// release. Said explicitly and for every document of the run, with <see cref="ApprovalRequired"/> false: an empty
    /// <see cref="ReturnPayload"/> alone is held at Return, so a harness that forgot its roles never ends a request silently.
    /// </summary>
    public bool NothingToReturn { get; init; }
}

/// <summary>One item of a document that a person must handle: its number and a closed reason code, never the document's text (ADR-015).</summary>
/// <param name="Number">The item's place in its document, from 1; the same on a repeat.</param>
/// <param name="Code">One of <see cref="IntakeUnplacedReasons"/>.</param>
/// <param name="Subject">Which of the run's subject documents (0 first); null is subject 0. A harness leaves it null: the run sets it.</param>
public sealed record IntakeUnplacedItem(
    [property: JsonPropertyName("n")] int Number,
    [property: JsonPropertyName("c")] string Code,
    [property: JsonPropertyName("s")] int? Subject = null);

/// <summary>Why an item was not placed (closed set), and the words a person reads for each.</summary>
public static class IntakeUnplacedReasons
{
    public const string RightNotFound = "right-not-found";
    public const string RightAmbiguous = "right-ambiguous";
    public const string ActionUnresolved = "action-unresolved";
    public const string NoOfficeDate = "no-office-date";
    public const string AlreadyDecided = "already-decided";

    /// <summary>The document was not read to the end. Always the document's last item, at most once, and shown without its number.</summary>
    public const string NotReadWhole = "not-read-whole";

    /// <summary>The codes of a numbered item in the order they are shown, each with its words.</summary>
    internal static readonly IReadOnlyList<(string Code, string Words)> Numbered =
    [
        (RightNotFound, "the IP right was not found, ask whoever dockets for you"),
        (RightAmbiguous, "more than one IP right matches"),
        (ActionUnresolved, "the action could not be determined"),
        (NoOfficeDate, "no office date"),
        (AlreadyDecided, "this was already decided"),
    ];

    /// <summary>Whether <paramref name="code"/> is one of the closed set.</summary>
    internal static bool IsKnown(string? code) => code == NotReadWhole || Numbered.Any(r => r.Code == code);
}

/// <summary>
/// One edit of a plan that was not applied (task 015): where it was refused (<see cref="Sources"/>), its 0-based index, the closed
/// reason code, and its pinned topic id (empty when it named none). Never clause or plan text (ADR-015).
/// </summary>
/// <param name="Subject">
/// Task 021c-2: which of the run's subject documents the edit belongs to (0 first). The run sets it on every stored edit of a run with
/// more than one subject; null (absent from the stored state) is subject 0, which is what a run with one subject, and every state
/// stored before subjects existed, holds. A harness leaves it null: the run knows the subject.
/// </param>
public sealed record IntakeRefusedEdit(string Source, int Edit, string Code, string TopicId, int? Subject = null)
{
    /// <summary>The closed set of <see cref="Source"/> values.</summary>
    public static class Sources
    {
        /// <summary>
        /// Not in the plan the final engine pass ran: refused by the BFF's exact-match pre-check (first, or after its one rewrite), or a
        /// refused edit with no accepted rewrite (task 015b). <see cref="Edit"/> is numbered after that plan's edits (Nf + i).
        /// </summary>
        public const string Precheck = "precheck";

        /// <summary>The final engine pass refused it in skip-and-report mode; <see cref="Edit"/> is its index in the plan that pass ran.</summary>
        public const string Engine = "engine";
    }
}

/// <summary>Why the registry did or did not return a harness.</summary>
public enum IntakeHarnessResolutionOutcome
{
    /// <summary>A registered harness accepted the route.</summary>
    Resolved = 0,

    /// <summary>The request type was blank or not a deterministic token.</summary>
    InvalidRequestType = 1,

    /// <summary>No enabled <c>intake-harness</c> Binding matched the route.</summary>
    NoBinding = 2,

    /// <summary>A Binding matched but no harness is registered under its key.</summary>
    UnregisteredKey = 3,

    /// <summary>The harness's <see cref="IIntakeHarness.CanHandle"/> refused the route.</summary>
    Declined = 4,
}

/// <summary>
/// The registry's answer. When <see cref="Harness"/> is null the orchestrator sends the request to
/// manual triage (FR-08c, FR-10); this is a result, never an exception.
/// </summary>
public sealed record IntakeHarnessResolution
{
    /// <summary>The outcome.</summary>
    public required IntakeHarnessResolutionOutcome Outcome { get; init; }

    /// <summary>The harness, when <see cref="Outcome"/> is <see cref="IntakeHarnessResolutionOutcome.Resolved"/>.</summary>
    public IIntakeHarness? Harness { get; init; }

    /// <summary>The harness key looked up (the Binding's consumer code), when there was one.</summary>
    public string? HarnessKey { get; init; }

    /// <summary>The matched Binding row id, when routing matched one.</summary>
    public Guid? BindingId { get; init; }

    /// <summary>True when a harness was resolved.</summary>
    public bool HasHarness => Harness is not null;
}
