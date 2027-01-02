using System.Reflection;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.Json.Serialization.Metadata;
using Sprk.Bff.Api.Services.Ai.DurableWorkflows.Runner;
using Sprk.Bff.Api.Services.Intake.Harnesses;

namespace Sprk.Bff.Api.Services.Intake;

// The intake run's stored shape (spaarke-intake-pipeline-r1 task 013, FR-07). Every value is an id, a key, a token, a
// number or a time — never document text, classification reasoning or plan content (ADR-015): the state is stored on
// the run row (sprk_processingjob.sprk_stagestatus, 20 000 characters; 10 000 on an environment not yet enlarged, which the
// stored form still fits, task 021 review F1) and read by operators. One exception (task 021c-5, no
// existing feedback sink fits without a schema change): IntakeRunState.AssertionReasons holds the requester's own short note,
// length-bounded, which no route returns and nothing logs or prompts with.

/// <summary>The ten stages of an intake run (spec FR-07), in order. The name is what <c>sprk_currentstage</c> shows.</summary>
public enum IntakeRunStage
{
    Receive = 1,
    Store = 2,
    Classify = 3,
    Route = 4,
    Analyse = 5,
    Build = 6,
    Persist = 7,
    Approve = 8,
    Return = 9,
    Record = 10,
}

/// <summary><c>sprk_servicerequest.sprk_intakestage</c> option values (notes/decisions.md 2026-11-27). Written by the BFF only.</summary>
public static class IntakeRequestStages
{
    public const int Submitted = 100000000;
    public const int InReview = 100000001;
    public const int NeedsTriage = 100000002;
    public const int AwaitingApproval = 100000003;
    public const int Returned = 100000004;
    public const int Closed = 100000005;

    /// <summary>
    /// THE set of stages a claim is possible in: Awaiting approval (the approval's claim) and Needs triage (the triage's claim). These are the
    /// two stages <see cref="IntakeApprovalService"/>'s claim chain accepts (its approval and triage state checks); any other stage refuses a
    /// claim as wrong state. The claim describer keys "this item needs a claim" on it (issue #3449), so a screen never offers or holds on a
    /// claim the claim write would refuse.
    /// </summary>
    public static bool IsClaimable(int? stage) => stage is AwaitingApproval or NeedsTriage;
}

/// <summary><c>sprk_servicerequest.sprk_intakechannel</c> option values (notes/decisions.md 2026-11-27).</summary>
public static class IntakeChannels
{
    public const int FrontDoor = 100000000;
    public const int Console = 100000001;
    public const int Email = 100000002;
    public const int Copilot = 100000003;

    /// <summary>
    /// The value of "send email updates" (<c>sprk_sendemailupdates</c>) a new request takes from its door (FR-12 d; spec Assumptions): ON for
    /// the Email channel, OFF for Front Door, Console and Copilot (the Copilot default is an open owner question: it stays OFF until the
    /// owner decides). A door sets the column from this at create; the column's own default never decides. Lives here, not on the status
    /// notifier, so a door can call it without naming the notifier (only the stage owner may; task 020).
    /// </summary>
    public static bool DefaultSendEmailUpdates(int? channel) => channel == Email;
}

/// <summary>
/// The closed codes a run is held or triaged with. Shown as admin-attention text (<c>sprk_errorcode</c>,
/// <c>sprk_errormessage</c>) and logged; never content.
/// </summary>
public static class IntakeRunCodes
{
    public const string HarnessDisabled = "intake.harness_disabled";
    public const string AiDisabled = "intake.ai_disabled";
    public const string ReturnUnavailable = "intake.return_unavailable";
    public const string HarnessContract = "intake.harness_contract";
    public const string Exhausted = "intake.retries_exhausted";
    public const string ProcessingFailed = "intake.processing_failed";
    public const string NotAnIntakeRequest = "intake.not_an_intake_request";
    public const string ContentInvalid = "intake.content_invalid";

    // Triage reasons (FR-10).
    public const string TriageNoContent = "triage.no_content";
    public const string TriageUnreadable = "triage.content_unreadable";
    public const string TriageNotAgreement = "triage.not_an_agreement";
    public const string TriageLowConfidence = "triage.low_confidence";
    public const string TriageNoHarness = "triage.no_harness";

    /// <summary>
    /// Task 021c-1 (design §4, owner Q2): a run with no door-fixed subjects where the classifier found more subject documents than
    /// <c>IntakePipeline:MaxSubjectsPerRun</c> allows. A person decides which ones are reviewed.
    /// </summary>
    public const string TriageTooManySubjects = "intake.triage.too_many_subjects";

    /// <summary>The harness filed what it could and left items it could not place (<see cref="IntakePersistedOutputs.UnplacedCounts"/>).
    /// Unlike the other triage reasons it is decided after Persist, so the stored outputs carry it, not the route.</summary>
    public const string TriageUnplacedItems = "intake.triage.unplaced_items";

    /// <summary>Task 016: the triage step's Signal trigger could not be queued; retried, then held (never Completed without it).</summary>
    public const string TriageTriggerNotQueued = "intake.triage_trigger_not_queued";

    /// <summary>Task 016 follow-up: the approval step's Signal trigger could not be queued; retried, then held (never marked as waiting without it).</summary>
    public const string ApprovalTriggerNotQueued = "intake.approval_trigger_not_queued";

    /// <summary>The requester's status email could not be sent. For a run with nothing to return, the only answer its requester gets, it is
    /// retried, then held; every other run records it and goes on.</summary>
    public const string StatusEmailUnavailable = "intake.status_email_unavailable";

    /// <summary>It is not known whether the requester of a run with nothing to return got their email, and it is not sent again: an
    /// administrator looks in the mailbox's Sent Items and writes to the requester if it is not there.</summary>
    public const string StatusEmailUnconfirmed = "intake.status_email_unconfirmed";

    /// <summary>
    /// Task 021a: a door created the run but its first <c>IntakeRun</c> job could not be sent. The run is held at Receive (status stays
    /// Pending, nothing ran) so an administrator's run re-drive (task 023, <c>requireHeld</c>) sends it.
    /// </summary>
    public const string EnqueueFailed = "intake.enqueue_failed";

    /// <summary>
    /// Task 040: a reply arrived by email while an earlier run of its request is still open. An approval acts on the request's current run
    /// only, so the reply's run is created and held at Receive; the re-drive starts it once the open review has ended.
    /// </summary>
    public const string ReplyWaitsForOpenReview = "intake.reply_waits_for_open_review";

    /// <summary>Task 040: the email door refused the email of a run that was made but never sent. The re-drive asks the door again.</summary>
    public const string EmailNotTaken = "intake.email_not_taken";

    /// <summary>
    /// Task 021b: the Front Door's Return could not release the approved outputs (a document is not the run's approved output, its
    /// version changed since approval, the release could not be decided, or its all-or-nothing write failed). Nothing was released.
    /// </summary>
    public const string ReturnReleaseFailed = "intake.return_release_failed";

    /// <summary>
    /// Task 021b: the outputs were released but the return message could not be posted (no author, the thread step failed, or a fault).
    /// A re-drive counts the release as done and posts the message once. Task 043: also the email door's return email; when an input
    /// of it is missing or the outputs are too large to email, nothing is released either.
    /// </summary>
    public const string ReturnMessageFailed = "intake.return_message_failed";
}

/// <summary>The classification the run stored (FR-07 stage 3). The model's reasoning is never stored.</summary>
public sealed record IntakeClassification(bool IsAgreement, string? SubDomain, double Confidence);

/// <summary>
/// Task 021c-1 (design §3): the one key convention of a run with several subject documents. Every per-subject key (a stored step, an
/// output role, an output kind) is <c>name</c> for subject 0 and <c>name@k</c> for subject k ≥ 1, so a run with one subject stores
/// exactly the keys it stored before subjects existed.
/// </summary>
public static class IntakeSubjectKeys
{
    /// <summary>The separator between a key's name and its subject number.</summary>
    public const char Separator = '@';

    /// <summary><paramref name="name"/> for subject 0, <c>name@k</c> for subject k ≥ 1.</summary>
    public static string Scope(string name, int subject)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(subject);
        return subject == 0 ? name : $"{name}{Separator}{subject.ToString(System.Globalization.CultureInfo.InvariantCulture)}";
    }

    /// <summary>
    /// The name and subject of a key made by <see cref="Scope"/>. Only a suffix of <c>@</c> and a positive number with no sign and no
    /// leading zero is a subject; any other key (including <c>name@</c>, <c>name@0</c>, <c>name@x</c>) is a subject 0 name as written.
    /// </summary>
    public static (string Name, int Subject) Split(string key)
    {
        ArgumentNullException.ThrowIfNull(key);
        var at = key.LastIndexOf(Separator);
        if (at <= 0 || at == key.Length - 1 || key[at + 1] is < '1' or > '9')
        {
            return (key, 0);
        }

        for (var i = at + 1; i < key.Length; i++)
        {
            if (key[i] is < '0' or > '9')
            {
                return (key, 0);
            }
        }

        return int.TryParse(key.AsSpan(at + 1), System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out var subject)
            ? (key[..at], subject)
            : (key, 0);
    }

    /// <summary>The entries of <paramref name="scoped"/> that belong to <paramref name="subject"/>, keyed by their name (suffix stripped).</summary>
    public static Dictionary<string, T> OfSubject<T>(IReadOnlyDictionary<string, T> scoped, int subject)
    {
        var view = new Dictionary<string, T>(StringComparer.Ordinal);
        foreach (var (key, value) in scoped)
        {
            var (name, k) = Split(key);
            if (k == subject)
            {
                view[name] = value;
            }
        }

        return view;
    }
}

/// <summary>The routing decision the run stored (stage 4): a harness key, or a triage code.</summary>
public sealed record IntakeRouteDecision(string? RequestType, string? DocumentType, string? HarnessKey, string? TriageCode);

/// <summary>
/// An external harness step the run waits on. Written BEFORE the step is called (marker before send); <see cref="Dispatched"/>
/// is set once the call returned. A delivery that finds the mark without <see cref="Dispatched"/> (the dispatching delivery
/// crashed) calls the step again, and the dispatch is idempotent on the run id (task 014); one that finds it dispatched waits.
/// </summary>
public sealed record IntakeAwaitingStep(string Step, DateTimeOffset Since, bool Dispatched = false);

/// <summary>What the persist hook wrote (stage 7), by id.</summary>
/// <param name="SourceStandard">Task 015 (NFR-09): the standard name and version the outputs were produced against; null when none.</param>
/// <param name="RefusedEditCount">Task 015 (FR-09f): how many edits were left for the attorney to make by hand (exact).</param>
/// <param name="RefusedEdits">
/// Those edits, codes and ids only, capped at <see cref="MaxStoredRefusedEdits"/> (the state column holds the run). Stored grouped by
/// subject and source (<see cref="IntakeRefusedEditListConverter"/>, task 021 review F1).
/// </param>
/// <param name="NothingToReturn">The harness said that no document goes back to the requester. Absent when false.</param>
/// <param name="UnplacedCounts">How many items each subject document left for a person (exact, by subject). Absent when none has any: a
/// run that has it ends in manual triage after Persist, on this delivery or a later one.</param>
/// <param name="UnplacedItems">Those items, numbers and codes only, at most <see cref="MaxStoredUnplacedItems"/>.</param>
public sealed record IntakePersistedOutputs(
    IReadOnlyDictionary<string, Guid> DocumentIdsByRole,
    IReadOnlyDictionary<string, Guid> ResultIdsByKind,
    Guid? OutputDocumentId,
    bool ApprovalRequired,
    IReadOnlyList<string> ReturnDocumentRoles,
    string? SourceStandard = null,
    int RefusedEditCount = 0,
    [property: JsonConverter(typeof(IntakeRefusedEditListConverter))] IReadOnlyList<IntakeRefusedEdit>? RefusedEdits = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] bool NothingToReturn = false,
    IReadOnlyList<int>? UnplacedCounts = null,
    IReadOnlyList<IntakeUnplacedItem>? UnplacedItems = null)
{
    /// <summary>The most unplaced items stored on the run; <see cref="UnplacedCounts"/> stay exact beyond it.</summary>
    public const int MaxStoredUnplacedItems = 25;

    /// <summary>The most refused edits stored on the run; <see cref="RefusedEditCount"/> stays exact beyond it.</summary>
    public const int MaxStoredRefusedEdits = 25;
}

/// <summary>Why a run stopped for an administrator.</summary>
/// <param name="AwaitsDecision">The run is held at Return and waits for a decision
/// (<see cref="IntakeDoorReturnBase.DecisionHolds"/>): return again, or finish without documents.</param>
/// <param name="DecidedBy">Who decided, until a delivery takes the run up and the hold ends.</param>
/// <param name="DecidedAt">When.</param>
public sealed record IntakeRunHold(
    string Stage, string Code, DateTimeOffset At,
    [property: JsonPropertyName("ad"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] bool AwaitsDecision = false,
    [property: JsonPropertyName("db")] string? DecidedBy = null,
    [property: JsonPropertyName("da")] DateTimeOffset? DecidedAt = null);

/// <summary>An administrator's decision to finish a run without documents: who (the Entra object id) and when.</summary>
public sealed record IntakeWithoutDocuments(string By, DateTimeOffset At);

/// <summary>
/// Task 021c-5: what a door that lets the requester pick the documents writes into a new run's state at create
/// (<see cref="IntakeRunStore.CreateRunAsync"/>): the ticked subjects in tick order, the classifications it already has (the picker's
/// cache hits), the subjects among them not classified as the request type, and the requester's bounded notes.
/// </summary>
public sealed record IntakeRunSeed(
    IReadOnlyList<Guid> SubjectDocumentIds,
    IReadOnlyDictionary<Guid, IntakeClassification?>? Classifications = null,
    IReadOnlyList<Guid>? AssertedSubjectIds = null,
    IReadOnlyDictionary<Guid, string>? AssertionReasons = null);

/// <summary>
/// What <see cref="IntakeRunStore.TryCreateRunAsync"/> did (task 021 review): the run's id, and whether this call wrote the row (false: the
/// row already existed for the same request, with whatever state its creator gave it).
/// </summary>
public sealed record IntakeRunCreation(Guid RunId, bool Created);

/// <summary>What <see cref="IntakeRunStore.OpenRequestAsync"/> found or did (task 021c-5).</summary>
public enum IntakeRequestOpenOutcome
{
    /// <summary>The request is (now) Submitted on the door's channel.</summary>
    Open,

    /// <summary>The request already has another intake stage or channel; nothing was written.</summary>
    Elsewhere,

    /// <summary>The request does not exist.</summary>
    Missing,
}

/// <summary>How an external step's wait ends without a result (<c>IntakeRunStore.StopAwaitedStepAsync</c>, task 014).</summary>
public enum IntakeExternalStopKind
{
    /// <summary>Held for an administrator: status stays In Progress, nothing continues.</summary>
    Hold = 0,

    /// <summary>Failed for good: terminal Failed with the code; the request moves to Needs triage.</summary>
    Fail = 1,
}

/// <summary>Why and how the wait ends: a closed code, admin-attention text (ids and codes only), and the stage shown.</summary>
public sealed record IntakeExternalStop(IntakeExternalStopKind Kind, IntakeRunStage Stage, string Code, string Message);

/// <summary>The answer of <c>IntakeRunStore.StopAwaitedStepAsync</c>.</summary>
public enum IntakeExternalWriteResult
{
    /// <summary>The run was updated.</summary>
    Written = 0,

    /// <summary>The run is gone, terminal, not awaiting that dispatch (or not at all): nothing was written.</summary>
    NotApplicable = 1,

    /// <summary>A live delivery holds the run: nothing was written, the caller retries later.</summary>
    Busy = 2,

    /// <summary>
    /// A fail's request moved to Needs triage but its triage trigger was not queued: the run stays held (not failed) and the caller
    /// retries, which finishes the fail. Task 016 follow-up.
    /// </summary>
    TriggerNotQueued = 3,
}

/// <summary>The delivery that holds the run (the atomic receive-side claim, ADR-004 A1 §4).</summary>
public sealed record IntakeRunClaim(string Owner, DateTimeOffset At);

/// <summary>
/// The run's stored state (<c>sprk_stagestatus</c>). Stage results are written here BEFORE the run advances, so a
/// resumed run reads them instead of computing them again (FR-07a).
/// </summary>
/// <remarks>
/// The runner core reads and writes it through <see cref="IDurableRunState"/> (task 063c). That interface is implemented EXPLICITLY, so the
/// serializer never sees those members and the stored form is unchanged.
/// </remarks>
public sealed class IntakeRunState : IDurableRunState
{
    public int Version { get; set; } = 1;

    /// <summary>Stages whose result is stored, by name.</summary>
    public List<string> Completed { get; set; } = new();

    /// <summary>The run's input: the request's filed documents the door named at create; verified by Store.</summary>
    public List<Guid> ContentDocumentIds { get; set; } = new();

    /// <summary>
    /// Task 021c-1 (design §3–§4): the documents the run reviews, subject 0 first. Set by the door when the requester ticked them (the
    /// subjects are then FIXED: always reviewed, whatever the classifier says); otherwise null until Classify, which selects them and
    /// stores the selection here in the write that completes the stage. Null after Classify only on a state stored before subjects
    /// existed: that run has one subject and passes all its content to the harness, as it did then.
    /// </summary>
    public List<Guid>? SubjectDocumentIds { get; set; }

    /// <summary>
    /// Task 021c-1: the classification of each document Classify read, by document id (null value: no readable text, or, task 021c-4, a request type with no classifier). One write per
    /// document; a document with an entry is never classified again. Ids, tokens and numbers only (ADR-015).
    /// </summary>
    public Dictionary<Guid, IntakeClassification?>? Classifications { get; set; }

    /// <summary>
    /// Task 021c-1 (owner Q1, 2026-12-02): the fixed subjects the classifier does not rate as the request type's document at or above
    /// the threshold. They are reviewed anyway (the requester's tick wins) and listed here for the approval view and the classifier
    /// feedback. Null when there is none.
    /// </summary>
    public List<Guid>? AssertedSubjectIds { get; set; }

    /// <summary>
    /// Task 021c-5 (design §8, owner Q1): the requester's own note on a ticked document ("why this is the request type's document"), by
    /// document id, stored as a classifier signal. Data only: never shown to another user by any route, never put in a prompt, never
    /// logged. A note is at most <see cref="MaxStoredAssertionReasonLength"/> characters of stored JSON (<see cref="StoredReasonLength"/>):
    /// the submit route refuses a longer one and never trims it (<see cref="BoundReason"/> is the defensive bound for other callers), so
    /// the notes of a run at the subject cap fit the state column. Null when there is none.
    /// </summary>
    public Dictionary<Guid, string>? AssertionReasons { get; set; }

    /// <summary>
    /// The most characters one stored note takes in the state's JSON, escapes included (<see cref="StoredReasonLength"/>): three at the
    /// subject cap add under 700 characters to the state, which stays under 9 600 characters at its three-subject worst case (measured
    /// 9 581; the worst-case seam test pins it under 9 600, the legacy 10 000-character column less a 400 margin), so it fits a column not
    /// yet enlarged to 20 000. The submit route's input limit is this same measure (<see cref="FrontDoorIntake.MaxAssertionReasonLength"/>),
    /// so an accepted note is stored whole.
    /// </summary>
    public const int MaxStoredAssertionReasonLength = 150;

    /// <summary>
    /// The one measure of a note's length: the characters of its JSON string form under the state's own serializer, without the surrounding
    /// quotes. The state serializer's relaxed encoder writes an apostrophe, <c>&amp;</c>, angle brackets and <c>+</c> as themselves, so only a
    /// quote, a backslash and a control character take more than one character (two or six). A character outside the Basic Multilingual
    /// Plane (an emoji) is written as two six-character escapes, so it takes twelve; the clients add ten per such character to
    /// <c>JSON.stringify(text).length - 2</c> so they count it the same, and the server is the authority. The route refuses a note over <see cref="MaxStoredAssertionReasonLength"/> by
    /// this measure; the clients show the same count.
    /// </summary>
    public static int StoredReasonLength(string text) => JsonSerializer.Serialize(text, Json).Length - 2;

    /// <summary>
    /// <paramref name="reason"/> trimmed and cut to the longest prefix whose <see cref="StoredReasonLength"/> is at most
    /// <see cref="MaxStoredAssertionReasonLength"/>, never splitting a surrogate pair. Null for a blank reason. The submit route refuses a
    /// longer note before it gets here, so on that path nothing is cut; this is the defensive bound for any other caller.
    /// </summary>
    public static string? BoundReason(string? reason)
    {
        var text = reason?.Trim();
        if (string.IsNullOrEmpty(text))
        {
            return null;
        }

        // An escape is never shorter than its character, so no longer prefix than the limit can fit.
        var length = Math.Min(text.Length, MaxStoredAssertionReasonLength);
        if (length < text.Length && char.IsHighSurrogate(text[length - 1]))
        {
            length--;
        }

        while (length > 0 && StoredReasonLength(text[..length]) > MaxStoredAssertionReasonLength)
        {
            length--;
            if (length > 0 && char.IsHighSurrogate(text[length - 1]))
            {
                length--;
            }
        }

        var bounded = text[..length].TrimEnd();
        return bounded.Length == 0 ? null : bounded;
    }

    /// <summary>Subject 0's classification (or, with no subject, the first content document's): what tasks 023/024 read.</summary>
    public IntakeClassification? Classification { get; set; }

    /// <summary>
    /// Owner decision 2026-12-10: the request-type token (e.g. <c>nda</c>) Classify inferred for an UNTYPED request (no
    /// <c>sprk_requesttype</c>) from subject 0's classification, written in the write that completes Classify; Route routes on it, so a
    /// resumed run never classifies again. Null for a typed request, and for an untyped one whose type could not be inferred.
    /// </summary>
    public string? InferredRequestType { get; set; }

    /// <summary>
    /// The triage code of an UNTYPED request whose type was not inferred (not an agreement, low confidence, unreadable, a sub-domain no
    /// request type maps to, a subject 0 its inferred type's harness cannot review, or agreement AI switched off), decided at Classify with
    /// the threshold Classify used and stored in the write that completes it, so Route never re-reads a threshold that may have changed.
    /// Null (omitted) otherwise.
    /// </summary>
    public string? UntypedTriageCode { get; set; }

    public IntakeRouteDecision? Route { get; set; }

    /// <summary>
    /// Stored harness step results by step key (stages 5–6): <see cref="IntakeSubjectKeys.Scope"/>(step name, subject). A stored step
    /// never runs again.
    /// </summary>
    public Dictionary<string, IntakeHarnessResultReference> Steps { get; set; } = new(StringComparer.Ordinal);

    public IntakeAwaitingStep? Awaiting { get; set; }

    /// <summary>
    /// The engine dispatch attempt each external step was last started under, by step name (#3353; numbered across the run, see
    /// <see cref="BeginExternalStep"/>). A step whose wait ended without a result (a held check, the hard timeout) and is started again
    /// after an administrator re-drove the run gets a new number: attempt N is spent once its completion or timeout was handled, and the
    /// dispatcher treats a repeat of N as already sent.
    /// </summary>
    public Dictionary<string, int> DispatchAttempts { get; set; } = new(StringComparer.Ordinal);

    public IntakePersistedOutputs? Outputs { get; set; }

    /// <summary>Set by the approval endpoint (task 017) when the attorney approves; the run then continues at Return.</summary>
    public DateTimeOffset? ApprovedOn { get; set; }

    /// <summary>Task 017 (ADR-007): the current SPE version id of each output document when it was approved (document id → version
    /// id), written in the same write as <see cref="ApprovedOn"/>. Ids only.</summary>
    public Dictionary<Guid, string>? ApprovedVersions { get; set; }

    /// <summary>Task 043: the contact who approved, written in the same write as <see cref="ApprovedOn"/>. Null on a run approved before it
    /// was stored.</summary>
    public Guid? ApprovedByContactId { get; set; }

    /// <summary>Task 043: which files were approved (<see cref="IntakeApprovalFingerprint.OfFiles"/> over the documents of
    /// <see cref="ApprovedVersions"/>), written with <see cref="ApprovedOn"/>. Null on a run approved before it was stored.</summary>
    [JsonPropertyName("af")]
    public string? ApprovedFiles { get; set; }

    /// <summary>Task 043: who the approved documents of an Email request go to (<see cref="IntakeApprovalFingerprint.OfRecipient"/>), written
    /// with <see cref="ApprovedOn"/>. Null on another door's run, and when the requester could not be read at the approval.</summary>
    [JsonPropertyName("ar")]
    public string? ApprovedRecipient { get; set; }

    /// <summary>Task 017: set when the attorney rejected the run (the run then ends Cancelled, never Failed, and the request goes back
    /// to In review).</summary>
    public DateTimeOffset? RejectedOn { get; set; }

    /// <summary>Markers written BEFORE a create or a send (FR-07): marker name → deterministic key passed to the step.</summary>
    public Dictionary<string, string> Markers { get; set; } = new(StringComparer.Ordinal);

    public IntakeRunHold? Held { get; set; }

    /// <summary>Set by an administrator's re-drive of a run that waits for this decision (<see cref="IntakeRunHold.AwaitsDecision"/>): Return
    /// releases nothing and tells the requester so. Kept with the run, over every retry.</summary>
    [JsonPropertyName("wd")]
    public IntakeWithoutDocuments? WithoutDocuments { get; set; }

    /// <summary>
    /// Task 020 (FR-12): the status emails that could not be sent, keyed <c>status-email-failed:{stage}</c> (the request stage the email
    /// was for), valued with the closed failure code. A run-state entry, not <c>sprk_errorcode</c>: the terminal write of a run clears
    /// the error columns and a held run owns them, but nothing clears this, and the admin read (task 023) shows the state. Codes only.
    /// </summary>
    public Dictionary<string, string>? StatusEmailFailures { get; set; }

    public IntakeRunClaim? Claim { get; set; }

    /// <summary>
    /// Marks the external <paramref name="step"/> awaiting (not dispatched yet) and returns the attempt to dispatch it under (#3353).
    /// Attempts are numbered across the whole run, not per step, so the order the dispatches are sent in is the order the completion
    /// handler ranks them in (<c>IntakeEngineDispatchId.Position</c>: attempt first, then segment before redline):
    /// <list type="bullet">
    /// <item>A delivery that finds the step already marked awaiting and not dispatched (the delivery that marked it crashed before
    /// recording the send) keeps the attempt, so the repeat is the same dispatch and the dispatcher's marker makes it a no-op.</item>
    /// <item>A step started again (its wait was cleared by a hold, and an administrator re-drove the run) takes one more than the
    /// highest attempt of the run.</item>
    /// <item>A step's first start takes the highest attempt of the run (1 for the first step), so the redline after a re-driven segment
    /// ranks after it.</item>
    /// </list>
    /// A step is named by its operation (task 014) or by <c>operation.suffix</c> (task 015b: <c>redline.repair</c> runs <c>redline</c>
    /// again). Two steps on one operation must not share a key, an output path or a dispatch order, so a step's first start after
    /// another step of the run used the same operation takes at least one more than that operation's highest attempt (segment 1,
    /// redline 1, redline.repair 2). A run with no suffixed step never has two steps on one operation: the rule changes nothing.
    /// </summary>
    public int BeginExternalStep(string step, DateTimeOffset now)
    {
        var highest = DispatchAttempts.Count == 0 ? 0 : DispatchAttempts.Values.Max();
        var last = DispatchAttempts.TryGetValue(step, out var recorded) ? recorded : 0;
        var attempt = last == 0
            ? Math.Max(Math.Max(highest, 1), HighestAttemptOfOtherStepOnSameOperation(step) + 1)
            : Awaiting is { Dispatched: false } awaiting && awaiting.Step == step ? last : highest + 1;
        DispatchAttempts[step] = attempt;
        Awaiting = new IntakeAwaitingStep(step, now);
        return attempt;
    }

    /// <summary>The highest attempt another step of the run used on <paramref name="step"/>'s operation; 0 when none (or no operation).</summary>
    private int HighestAttemptOfOtherStepOnSameOperation(string step)
    {
        var operation = Engine.IntakeEngineOperations.OperationOfStep(step);
        if (operation is null)
        {
            return 0;
        }

        var highest = 0;
        foreach (var (other, attempt) in DispatchAttempts)
        {
            if (other != step && Engine.IntakeEngineOperations.OperationOfStep(other) == operation)
            {
                highest = Math.Max(highest, attempt);
            }
        }

        return highest;
    }

    /// <summary>
    /// Whether <paramref name="step"/> is the step that runs the engine dispatch <paramref name="dispatch"/> (task 015b-3a): the step's
    /// operation is the dispatch's, and, for a step named <c>operation.suffix</c>, the attempt is the one the step was started under.
    /// A step named by its operation keeps the step-only rule (the run's recorded execution id binds the attempt, and a state written
    /// before attempts were stored has none). Every place that matches a completion or a timeout to the awaited step uses this.
    /// </summary>
    public bool StepRunsDispatch(string? step, Engine.IntakeEngineDispatchId dispatch)
    {
        var operation = Engine.IntakeEngineOperations.OperationOfStep(step);
        if (operation is null || operation != dispatch.Operation)
        {
            return false;
        }

        return step == operation || (DispatchAttempts.TryGetValue(step!, out var attempt) && attempt == dispatch.DispatchAttempt);
    }

    /// <summary>
    /// The step the run awaits when it is the step that runs <paramref name="dispatch"/>; otherwise null. When <paramref name="dispatched"/>
    /// is true the wait must already be a dispatched one.
    /// </summary>
    public string? AwaitedStepFor(Engine.IntakeEngineDispatchId dispatch, bool dispatched = false) =>
        Awaiting is { } awaiting && (!dispatched || awaiting.Dispatched) && StepRunsDispatch(awaiting.Step, dispatch) ? awaiting.Step : null;

    public bool IsCompleted(IntakeRunStage stage) => Completed.Contains(stage.ToString(), StringComparer.Ordinal);

    public void MarkCompleted(IntakeRunStage stage)
    {
        if (!IsCompleted(stage))
        {
            Completed.Add(stage.ToString());
        }
    }

    // ── The runner core's view (explicit, over the members above) ─────────────────────────────────────────────────

    DurableRunClaim? IDurableRunState.Claim
    {
        get => Claim is { } claim ? new DurableRunClaim(claim.Owner, claim.At) : null;
        set => Claim = value is null ? null : new IntakeRunClaim(value.Owner, value.At);
    }

    DurableRunHold? IDurableRunState.Held
    {
        get => Held is { } held ? new DurableRunHold(held.Stage, held.Code, held.At) : null;
        set => Held = value is null ? null : new IntakeRunHold(value.Stage, value.Code, value.At);
    }

    DurableRunAwaiting? IDurableRunState.Awaiting
    {
        get => Awaiting is { } awaiting ? new DurableRunAwaiting(awaiting.Step, awaiting.Since, awaiting.Dispatched) : null;
        set => Awaiting = value is null ? null : new IntakeAwaitingStep(value.Step, value.Since, value.Dispatched);
    }

    IDictionary<string, string> IDurableRunState.Markers => Markers;

    IReadOnlyList<string> IDurableRunState.Completed => Completed;

    IReadOnlyCollection<string> IDurableRunState.Steps => Steps.Keys;

    IReadOnlyDictionary<string, int> IDurableRunState.DispatchAttempts => DispatchAttempts;

    bool IDurableRunState.HasStepResult(string step) => Steps.ContainsKey(step);

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        // The state is stored in a Dataverse column and never embedded in HTML, so it is written without the HTML-safe escaping that
        // would turn an apostrophe or an ampersand into a six-character escape. Reading an older row that has those escapes is unchanged.
        // If the raw column is ever returned to a browser, re-encode it there with the default (HTML-safe) encoder; never serve it as is.
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        TypeInfoResolver = new DefaultJsonTypeInfoResolver { Modifiers = { OmitEmptyCollections } },
    };

    /// <summary>
    /// The collections every state has from its initializer (task 021 review F1): written only when they hold something. An absent one
    /// reads as its initial value, so <see cref="Steps"/>, <see cref="DispatchAttempts"/> and <see cref="Markers"/> keep their ordinal
    /// comparer either way. The nullable collections are untouched: their null means "none" and is already not written.
    /// </summary>
    private static readonly HashSet<string> CollectionsOmittedWhenEmpty = new(StringComparer.Ordinal)
    {
        nameof(Completed), nameof(ContentDocumentIds), nameof(Steps), nameof(DispatchAttempts), nameof(Markers),
    };

    private static void OmitEmptyCollections(JsonTypeInfo info)
    {
        if (info.Type != typeof(IntakeRunState))
        {
            return;
        }

        foreach (var property in info.Properties)
        {
            if (property.AttributeProvider is MemberInfo member && CollectionsOmittedWhenEmpty.Contains(member.Name))
            {
                property.ShouldSerialize = static (_, value) => value is not System.Collections.ICollection { Count: 0 };
            }
        }
    }

    /// <summary>
    /// The state as JSON, with every step reference as it is in memory. The run's own row is written with <see cref="Serialize(Guid)"/>.
    /// </summary>
    public string Serialize() => JsonSerializer.Serialize(this, Json);

    /// <summary>
    /// The stored form of the run <paramref name="runId"/>'s state (task 021 review F1): a step reference to one of the run's own staged
    /// blobs is written relative to the run's staging root (<c>out/redline/2/</c>, not <c>{runId}/out/redline/2/</c>), because the run id
    /// is already the row's id. <see cref="Parse(string?, Guid)"/> rebuilds the full path, so in memory a reference is always the full
    /// path the engine contract and the harness compare against. Every other reference (a token, a target) is written as it is.
    /// </summary>
    public string Serialize(Guid runId)
    {
        var root = StagingRoot(runId);
        if (!Steps.Values.Any(step => IsUnderStagingRoot(step.Reference, root)))
        {
            return Serialize();
        }

        var stored = (IntakeRunState)MemberwiseClone();
        stored.Steps = Steps.ToDictionary(
            step => step.Key,
            step => IsUnderStagingRoot(step.Value.Reference, root) ? step.Value with { Reference = step.Value.Reference[root.Length..] } : step.Value,
            StringComparer.Ordinal);
        return JsonSerializer.Serialize(stored, Json);
    }

    /// <summary>Reads the stored state; an empty column is a fresh state. A column that is not this shape throws. Step references as stored.</summary>
    public static IntakeRunState Parse(string? json) =>
        string.IsNullOrWhiteSpace(json)
            ? new IntakeRunState()
            : JsonSerializer.Deserialize<IntakeRunState>(json, Json) ?? new IntakeRunState();

    /// <summary>
    /// Reads the run <paramref name="runId"/>'s stored state (<see cref="Serialize(Guid)"/>): a step reference stored relative to the run's
    /// staging root gets the root back. A reference stored as a full path (a state written before task 021 review F1) starts with the run
    /// id, not with a staging folder, and is used as it is, so old and new states read the same.
    /// </summary>
    public static IntakeRunState Parse(string? json, Guid runId)
    {
        var state = Parse(json);
        var relative = state.Steps.Where(step => IsRelativeToStagingRoot(step.Value.Reference)).Select(step => step.Key).ToList();
        if (relative.Count > 0)
        {
            var root = StagingRoot(runId);
            foreach (var key in relative)
            {
                state.Steps[key] = state.Steps[key] with { Reference = root + state.Steps[key].Reference };
            }
        }

        return state;
    }

    /// <summary>
    /// The folders directly under a run's staging root (<c>{runId}/</c>) that hold its staged blobs: <c>in/</c> (sources, plans, dispatch
    /// markers: <see cref="Engine.IntakeEngineDispatchId"/>, <c>NdaIntakeHarness.PlanBlob</c>) and <c>out/</c> (engine outputs,
    /// <see cref="Engine.IntakeEngineDispatchId.OutPrefix"/>). No token or other reference a step stores starts with one of them.
    /// </summary>
    private static readonly string[] StagingFolders = ["in/", "out/"];

    private static string StagingRoot(Guid runId) => $"{runId:D}/";

    private static bool IsUnderStagingRoot(string? reference, string root) =>
        reference is not null && reference.StartsWith(root, StringComparison.Ordinal) && IsRelativeToStagingRoot(reference[root.Length..]);

    private static bool IsRelativeToStagingRoot(string? reference) =>
        reference is not null && StagingFolders.Any(folder => reference.StartsWith(folder, StringComparison.Ordinal));
}

/// <summary>
/// The stored form of <see cref="IntakePersistedOutputs.RefusedEdits"/> (task 021 review F1): the largest block of a run's state, so the
/// subject and the source an edit shares with its neighbours are written once per group instead of once per edit. Every field the approval
/// view (<see cref="IntakeRefusedEditsView"/>) and the decision plan show is kept, by its full name:
/// <code>[{"subject":1,"engine":[{"edit":3,"code":"not_found","topicId":"nda.term"}],"precheck":[{"edit":21,"code":"para_not_found"}]}]</code>
/// A group holds consecutive edits of one subject (no <c>subject</c> for a run with one subject, whose edits have none), one array per
/// source in the order stored; a source seen again after another starts a new group, so the order is kept exactly. An empty topic id is
/// not written (absent reads as empty). An edit whose source cannot be a group's property name (empty, <c>subject</c>, or <c>source</c>,
/// which marks the flat form) is written in the flat form. Reads both forms: the flat form (one object per edit with its <c>source</c>
/// and <c>subject</c>) is what states written before this change hold.
/// </summary>
internal sealed class IntakeRefusedEditListConverter : JsonConverter<IReadOnlyList<IntakeRefusedEdit>>
{
    private const string SubjectName = "subject";
    private const string SourceName = "source";

    public override IReadOnlyList<IntakeRefusedEdit>? Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        if (reader.TokenType == JsonTokenType.Null)
        {
            return null;
        }

        using var document = JsonDocument.ParseValue(ref reader);
        if (document.RootElement.ValueKind != JsonValueKind.Array)
        {
            throw new JsonException("The stored refused edits are not a list.");
        }

        var edits = new List<IntakeRefusedEdit>();
        foreach (var item in document.RootElement.EnumerateArray())
        {
            if (item.ValueKind != JsonValueKind.Object)
            {
                throw new JsonException("A stored refused edit is not an object.");
            }

            if (IsFlat(item))
            {
                edits.Add(Edit(item, options));
                continue;
            }

            int? subject = null;
            foreach (var property in item.EnumerateObject())
            {
                if (IsSubject(property.Name) && property.Value.ValueKind != JsonValueKind.Null)
                {
                    subject = property.Value.GetInt32();
                }
            }

            foreach (var property in item.EnumerateObject())
            {
                if (IsSubject(property.Name))
                {
                    continue;
                }

                if (property.Value.ValueKind != JsonValueKind.Array)
                {
                    throw new JsonException("A stored refused-edit group holds something that is not a list.");
                }

                foreach (var edit in property.Value.EnumerateArray())
                {
                    edits.Add(Edit(edit, options) with { Source = property.Name, Subject = subject });
                }
            }
        }

        return edits;
    }

    public override void Write(Utf8JsonWriter writer, IReadOnlyList<IntakeRefusedEdit> value, JsonSerializerOptions options)
    {
        writer.WriteStartArray();
        for (var i = 0; i < value.Count;)
        {
            if (!CanGroup(value[i]))
            {
                WriteFlat(writer, value[i++]);
                continue;
            }

            var subject = value[i].Subject;
            var sources = new HashSet<string>(StringComparer.Ordinal);
            writer.WriteStartObject();
            if (subject is { } number)
            {
                writer.WriteNumber(SubjectName, number);
            }

            while (i < value.Count && CanGroup(value[i]) && value[i].Subject == subject && sources.Add(value[i].Source))
            {
                var source = value[i].Source;
                writer.WriteStartArray(source);
                while (i < value.Count && value[i].Subject == subject && string.Equals(value[i].Source, source, StringComparison.Ordinal))
                {
                    writer.WriteStartObject();
                    WriteFields(writer, value[i++]);
                    writer.WriteEndObject();
                }

                writer.WriteEndArray();
            }

            writer.WriteEndObject();
        }

        writer.WriteEndArray();
    }

    private static bool CanGroup(IntakeRefusedEdit edit) =>
        !string.IsNullOrEmpty(edit.Source) && !IsSubject(edit.Source) && !string.Equals(edit.Source, SourceName, StringComparison.OrdinalIgnoreCase);

    private static bool IsSubject(string name) => string.Equals(name, SubjectName, StringComparison.OrdinalIgnoreCase);

    /// <summary>An edit in the flat form names its source; a group never has a <c>source</c> property (its sources are its property names).</summary>
    private static bool IsFlat(JsonElement item) =>
        item.EnumerateObject().Any(property => string.Equals(property.Name, SourceName, StringComparison.OrdinalIgnoreCase));

    private static IntakeRefusedEdit Edit(JsonElement item, JsonSerializerOptions options)
    {
        var edit = item.Deserialize<IntakeRefusedEdit>(options) ?? throw new JsonException("A stored refused edit is empty.");
        return edit.TopicId is null ? edit with { TopicId = string.Empty } : edit;
    }

    private static void WriteFlat(Utf8JsonWriter writer, IntakeRefusedEdit edit)
    {
        writer.WriteStartObject();
        writer.WriteString(SourceName, edit.Source);
        WriteFields(writer, edit);
        if (edit.Subject is { } subject)
        {
            writer.WriteNumber(SubjectName, subject);
        }

        writer.WriteEndObject();
    }

    private static void WriteFields(Utf8JsonWriter writer, IntakeRefusedEdit edit)
    {
        writer.WriteNumber("edit", edit.Edit);
        writer.WriteString("code", edit.Code);
        if (!string.IsNullOrEmpty(edit.TopicId))
        {
            writer.WriteString("topicId", edit.TopicId);
        }
    }
}

/// <summary>The run row as one delivery read it.</summary>
public sealed record IntakeRunSnapshot
{
    public required Guid RunId { get; init; }
    public Guid? RequestId { get; init; }
    public int? JobType { get; init; }
    public int? Status { get; init; }
    public string? CurrentStage { get; init; }
    public string? CorrelationId { get; init; }
    public string? HarnessKey { get; init; }

    /// <summary>
    /// The engine dispatch the run waits on (<c>sprk_engineexecutionid</c>): the idempotency key of the engine request
    /// (<c>IntakeEngine:{runId}:{operation}:{dispatchAttempt}</c>, task 014), written by the orchestrator from the step's
    /// <see cref="Harnesses.IntakeHarnessStepOutcome.ExecutionId"/>. Null before any dispatch was recorded.
    /// </summary>
    public string? EngineExecutionId { get; init; }

    public required IntakeRunState State { get; init; }

    /// <summary>The row's <c>versionnumber</c> as read: every write of the delivery is conditional on it.</summary>
    public string? RowVersion { get; init; }
}

/// <summary>
/// A run as an administrator reads it (task 023, FR-15): ids, stage and status values, closed codes, admin-attention text and times only.
/// <see cref="State"/> is read for the detail view and is null in a list; neither it nor any other member ever carries document text.
/// </summary>
public sealed record IntakeRunAdminView
{
    public required Guid RunId { get; init; }
    public Guid? RequestId { get; init; }
    public int? Status { get; init; }
    public string? CurrentStage { get; init; }
    public string? HarnessKey { get; init; }
    public string? CorrelationId { get; init; }

    /// <summary>The closed code the run is held, failed or triaged with (<c>sprk_errorcode</c>), or null.</summary>
    public string? ErrorCode { get; init; }

    /// <summary>The admin-attention text (<c>sprk_errormessage</c>): ids and codes only, written by the orchestrator.</summary>
    public string? ErrorMessage { get; init; }

    public DateTimeOffset? CreatedOn { get; init; }
    public DateTimeOffset? StartedOn { get; init; }
    public DateTimeOffset? CompletedOn { get; init; }
    public DateTimeOffset? ModifiedOn { get; init; }

    /// <summary>The operator re-drives so far (<c>sprk_redrivecount</c>; the column is empty until the first, which reads as 0).</summary>
    public int RedriveCount { get; init; }

    public DateTimeOffset? LastRedriveOn { get; init; }

    /// <summary>Detail only: the engine dispatch the run waits on.</summary>
    public string? EngineExecutionId { get; init; }

    /// <summary>Detail only: the stored state, or null in a list or when <see cref="StateUnreadable"/>.</summary>
    public IntakeRunState? State { get; init; }

    /// <summary>Detail only: the state column holds something that is not the stored shape (a hand edit): shown, never thrown.</summary>
    public bool StateUnreadable { get; init; }

    /// <summary>The row version as read, for the re-drive marker's conditional write.</summary>
    public string? RowVersion { get; init; }
}

/// <summary>One page of <see cref="IntakeRunAdminView"/> rows, newest first.</summary>
public sealed record IntakeRunAdminPage(IReadOnlyList<IntakeRunAdminView> Runs, bool HasMore);

/// <summary>Tasks 041 and 044: a request a person started, with no current run. Ids and the creation time only.</summary>
/// <param name="CommunicationId">The email it was started from; null for a stored document submitted from Copilot.</param>
public sealed record IntakeRequestWithoutRun(Guid RequestId, Guid? CommunicationId, DateTimeOffset? CreatedOn);

/// <summary>How <c>IntakeRunStore.RecordRedriveAsync</c> ended.</summary>
public enum IntakeRedriveMarkOutcome
{
    /// <summary>The marker was written: the re-drive may go ahead.</summary>
    Marked = 0,

    /// <summary>No such row, or it is not an intake run (an Office row is never touched): nothing was written.</summary>
    NotFound = 1,

    /// <summary>The run is Completed, Failed or Cancelled: nothing was written and nothing may be re-driven.</summary>
    Terminal = 2,

    /// <summary>Other writers kept changing the row (the live delivery, an engine completion): nothing was written, try again.</summary>
    Changed = 3,

    /// <summary>The marker was asked for a held run only, and the run is not held (it is running, waiting or was resumed): nothing was written.</summary>
    NotHeld = 4,

    /// <summary>The run was to finish without documents, but its hold does not wait for that decision: nothing was written.</summary>
    NotAwaitingDecision = 5,
}

/// <summary>The answer of <c>IntakeRunStore.RecordRedriveAsync</c>; <see cref="RedriveCount"/> is the count after a <see cref="IntakeRedriveMarkOutcome.Marked"/>.</summary>
public sealed record IntakeRedriveMark(IntakeRedriveMarkOutcome Outcome, int RedriveCount = 0);

/// <summary>The request row as one delivery read it.</summary>
public sealed record IntakeRequestSnapshot
{
    public required Guid RequestId { get; init; }

    /// <summary>Null for a row that is not an intake request (ontology's outbound inquiry rows): never processed.</summary>
    public int? IntakeStage { get; init; }

    public int? RequestType { get; init; }
    public int? Channel { get; init; }
    public Guid? CurrentRunId { get; init; }

    /// <summary>The request is closed, returned or inactive: an email does not reopen it (task 040).</summary>
    public bool IsEnded { get; init; }

    /// <summary>The request's row is inactive.</summary>
    public bool IsInactive { get; init; }

    /// <summary>The <c>versionnumber</c> read, for the conditional stage write.</summary>
    public string? RowVersion { get; init; }
}

/// <summary>
/// The request row as the approval checks read it (task 017): the stage, the current run, the claimer (<c>sprk_assignedtointernal</c>, a
/// contact), the owner and the row version the claim write is conditional on. Read app-only, after the caller's own record check.
/// </summary>
public sealed record IntakeApprovalRequestSnapshot
{
    public required Guid RequestId { get; init; }
    public int? IntakeStage { get; init; }
    public Guid? CurrentRunId { get; init; }
    public Guid? ClaimedByContactId { get; init; }
    public int? Channel { get; init; }
    public Guid? RequestedByContactId { get; init; }

    /// <summary>The owning team, or null when the row is owned by a user (or the owner was not returned): no team, no approver.</summary>
    public Guid? OwningTeamId { get; init; }

    public string? RowVersion { get; init; }
}

/// <summary>How a conditional approval write ended (task 017).</summary>
public enum IntakeApprovalWriteResult
{
    /// <summary>Written.</summary>
    Written = 0,

    /// <summary>The row changed since it was read (another claim, another decision): nothing was written.</summary>
    Changed = 1,

    /// <summary>The row is gone or not in a state this write applies to: nothing was written.</summary>
    NotApplicable = 2,
}

/// <summary>
/// The ids-only payload of an <c>IntakeRun</c> job (ADR-004: no content in a payload). The correlation id travels on the
/// <see cref="Sprk.Bff.Api.Services.Jobs.JobContract"/> itself.
/// </summary>
public sealed record IntakeRunJobPayload(Guid RequestId, Guid RunId);

/// <summary>What a door's return receives (stage 9). Ids and keys only.</summary>
public sealed record IntakeReturnContext
{
    public required Guid RequestId { get; init; }
    public required Guid RunId { get; init; }

    /// <summary>The deterministic key the door's send is idempotent on (the marker written before the call).</summary>
    public required string IdempotencyKey { get; init; }

    public IReadOnlyDictionary<string, Guid> DocumentIdsByRole { get; init; } = new Dictionary<string, Guid>();
    public IReadOnlyList<string> ReturnDocumentRoles { get; init; } = Array.Empty<string>();
    public string? CorrelationId { get; init; }

    /// <summary>
    /// Task 021 review: how many subject documents the run reviewed (<see cref="IntakeRunState.SubjectDocumentIds"/>; 1 when the state has
    /// none). The door returns the outputs of subjects 0 to N-1, so a subject with no stored output holds the run instead of being missed.
    /// </summary>
    public int SubjectCount { get; init; } = 1;

    /// <summary>The documents the run reviewed: its subjects, or all its content documents when its state names no subject. The returned
    /// outputs are never looser than the strictest of them; with none here nothing is released.</summary>
    public IReadOnlyList<Guid> SubjectDocumentIds { get; init; } = Array.Empty<Guid>();

    /// <summary>An administrator decided to finish the run without documents (<see cref="IntakeRunState.WithoutDocuments"/>): the door
    /// releases nothing and tells the requester that none are returned.</summary>
    public bool WithoutDocuments { get; init; }

    /// <summary>The run has no document for the requester (<see cref="IntakePersistedOutputs.NothingToReturn"/>) and nobody approved it: the
    /// door releases nothing, and a door whose message is written in the approver's name sends none.</summary>
    public bool NothingToReturn { get; init; }

    /// <summary>Task 021b: the SPE version id of each output document when it was approved (<see cref="IntakeRunState.ApprovedVersions"/>,
    /// document id → version id). A document with no entry was not approved.</summary>
    public IReadOnlyDictionary<Guid, string> ApprovedVersions { get; init; } = new Dictionary<Guid, string>();

    /// <summary>Task 043: the contact who approved the run (<see cref="IntakeRunState.ApprovedByContactId"/>), or null when it is not stored.</summary>
    public Guid? ApprovedByContactId { get; init; }

    /// <summary>Task 043: which files were approved (<see cref="IntakeRunState.ApprovedFiles"/>), or null when it is not stored.</summary>
    public string? ApprovedFiles { get; init; }

    /// <summary>Task 043: who the email door may return to (<see cref="IntakeRunState.ApprovedRecipient"/>), or null when it is not stored.</summary>
    public string? ApprovedRecipient { get; init; }

    /// <summary>Task 021b: the run's markers as read before the door was called (marker name → key).</summary>
    public IReadOnlyDictionary<string, string> Markers { get; init; } = new Dictionary<string, string>();

    /// <summary>
    /// Task 021b: writes (key) or removes (null) one run marker through the delivery's own fenced run write, so a door can put its
    /// marker down BEFORE a send and take it back when the send is known not to have happened.
    /// </summary>
    public required Func<string, string?, CancellationToken, Task> WriteMarkerAsync { get; init; }
}

/// <summary>Task 021b: how a door's return ended. <see cref="HoldCode"/> set (an <see cref="IntakeRunCodes"/> value): the run is held at
/// Return with admin attention, never reported as returned.</summary>
public sealed record IntakeDoorReturnOutcome
{
    public string? HoldCode { get; private init; }

    /// <summary>A closed sub-code for the admin-attention text (never content).</summary>
    public string? Detail { get; private init; }

    /// <summary>Task 043: a run marker the hold sets, in the hold's own state write; null for none.</summary>
    public (string Name, string Value)? Marker { get; private init; }

    public static IntakeDoorReturnOutcome Returned { get; } = new();

    public static IntakeDoorReturnOutcome Held(string code, string? detail = null, (string Name, string Value)? marker = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(code);
        return new IntakeDoorReturnOutcome { HoldCode = code, Detail = detail, Marker = marker };
    }
}

/// <summary>
/// The Return stage's slot (FR-07 stage 9): one implementation per door, chosen by the request's
/// <c>sprk_intakechannel</c>. The door bodies are later tasks (Front Door 021, Console 022, email 043, Copilot 044); each
/// adds one class and one <c>AddScoped&lt;IIntakeDoorReturn, …&gt;</c> line in <c>JobProcessingModule</c>.
/// </summary>
/// <remarks>
/// The orchestrator writes the <c>return</c> marker before it calls <see cref="ReturnAsync"/> and passes its key; a
/// redelivered run calls the door again with the SAME key, so the door's send must be idempotent on it (marker before
/// send, FR-07; one return, FR-11b). No door registered for the channel holds the run (<see cref="IntakeRunCodes.ReturnUnavailable"/>):
/// nothing is reported as returned that was not. ADR-010: a genuine seam, four doors.
/// </remarks>
public interface IIntakeDoorReturn
{
    /// <summary>The <see cref="IntakeChannels"/> value this door returns through.</summary>
    int Channel { get; }

    /// <summary>Returns the run through the door. Task 021b: <see cref="IntakeDoorReturnOutcome.Held"/> holds the run at Return (the
    /// orchestrator writes the hold); an exception is a retryable failure of the delivery, as before.</summary>
    Task<IntakeDoorReturnOutcome> ReturnAsync(IntakeReturnContext context, CancellationToken cancellationToken);
}
