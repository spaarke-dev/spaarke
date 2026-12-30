using Microsoft.Xrm.Sdk;
using Spaarke.Dataverse;
using Sprk.Bff.Api.Infrastructure.Dataverse;
using Sprk.Bff.Api.Infrastructure.Exceptions;
using Sprk.Bff.Api.Infrastructure.ExternalAccess;
using Sprk.Bff.Api.Infrastructure.Graph;
using Sprk.Bff.Api.Models;
using Sprk.Bff.Api.Services.Access;
using Sprk.Bff.Api.Services.Ai;
using Sprk.Bff.Api.Services.Ai.Jobs;
using Sprk.Bff.Api.Services.Ai.PublicContracts;
using Sprk.Bff.Api.Services.Dataverse;
using Sprk.Bff.Api.Services.Jobs;

namespace Sprk.Bff.Api.Services.Intake;

/// <summary>The signed-in person a door acts for: their Entra object id and tenant. The systemuser is resolved by the ownership resolver, never taken from a client.</summary>
public sealed record IntakeSubmitCaller(string ObjectId, string TenantId);

/// <summary>The one file a submission carries (the bytes the door read from its own store). Never logged.</summary>
public sealed record IntakeSubmitFile(string FileName, byte[] Content, string? ContentType);

/// <summary>
/// Where the one file of a submission comes from. Exactly one of the two cases, and a submission cannot be made without saying which.
/// </summary>
/// <remarks>§11: <i>Existing</i> - <see cref="IntakeMailFile.SourceDocumentId"/>, optional and for an email's file only. <i>Extension</i> - an
/// optional value can be left out; here the caller has to say it. <i>Cost of doing nothing</i> - nothing makes a
/// door bring the question of a stored document.</remarks>
public abstract record IntakeFileOrigin
{
    private IntakeFileOrigin() { }

    /// <summary>The person's own upload.</summary>
    public sealed record OwnUpload : IntakeFileOrigin;

    /// <summary>A copy of a stored document. A copy takes over the Access Permission of its source.</summary>
    public sealed record StoredDocument : IntakeFileOrigin
    {
        /// <param name="documentId">The stored document.</param>
        /// <param name="askAsync">Whether it may be copied to an ordinary request, as it is filed now. Asked before the request is created and
        /// again right before the copy, whose level is that second answer's.</param>
        public StoredDocument(Guid documentId, Func<CancellationToken, Task<IntakeFilingAnswer>> askAsync)
        {
            DocumentId = documentId != Guid.Empty ? documentId : throw new ArgumentException("A document is required.", nameof(documentId));
            AskAsync = askAsync ?? throw new ArgumentNullException(nameof(askAsync));
        }

        public Guid DocumentId { get; }

        public Func<CancellationToken, Task<IntakeFilingAnswer>> AskAsync { get; }
    }
}

/// <summary>
/// One internal submission: a person turns one file into one request and one run. <see cref="SourceKey"/> names the file at its door (the
/// Console: the session file id), so a repeat of the same <see cref="IdempotencyKey"/> for another file is told apart.
/// </summary>
/// <param name="Pass">The door's run pass (log label, pass key, enqueued marker).</param>
/// <param name="Channel">The request's <see cref="IntakeChannels"/> value.</param>
/// <param name="IdempotencyKey">The client's key for this one click; with the caller it names the request.</param>
/// <param name="SourceKey">Names the file at its door; with the request it names the document.</param>
/// <param name="RequestType">The <c>sprk_requesttype</c> option, or null to let the run classify.</param>
/// <param name="Origin">Where the file comes from.</param>
public sealed record IntakeSubmission(
    IntakeRunPass Pass, int Channel, IntakeSubmitCaller Caller, string IdempotencyKey, string SourceKey, int? RequestType, IntakeSubmitFile File,
    IntakeFileOrigin Origin)
{
    public IntakeFileOrigin Origin { get; init; } = Origin ?? throw new ArgumentNullException(nameof(Origin));
}

/// <summary>One file of an email. <paramref name="Key"/> names it within the email the same way on every run.</summary>
/// <param name="SourceDocumentId">The document the file is a copy of, whose access level the new document takes over; null for a file of the mailbox.</param>
public sealed record IntakeMailFile(string Key, IntakeSubmitFile File, Guid? SourceDocumentId = null);

/// <summary>
/// Who turns an email into a request, and with it the request's channel and owner. Exactly one of the two cases: the channel is never given
/// apart from its person.
/// </summary>
public abstract record IntakeMailDoor
{
    private IntakeMailDoor(int channel) => Channel = channel;

    /// <summary>The request's <see cref="IntakeChannels"/> value.</summary>
    public int Channel { get; }

    /// <summary>The email door (task 040). Nobody is signed in: the mailbox's business-unit team owns the request.</summary>
    /// <param name="MailboxId">The mailbox record the email arrived at: the only parent of the owner question.</param>
    /// <param name="RequesterContactId">The one contact with the sender's address, or null.</param>
    public sealed record Email(Guid MailboxId, Guid? RequesterContactId) : IntakeMailDoor(IntakeChannels.Email);

    /// <summary>
    /// A person accepted the "Submit as request" suggestion of the email (task 041). Their business-unit team owns the request, the run records
    /// them, and the request names no requester.
    /// </summary>
    public sealed record Accept : IntakeMailDoor
    {
        /// <param name="person">The signed-in person.</param>
        /// <param name="systemUserId">Their systemuser: the run's initiator.</param>
        public Accept(IntakeSubmitCaller person, Guid systemUserId)
            : base(IntakeChannels.Console)
        {
            Person = person ?? throw new ArgumentNullException(nameof(person));
            SystemUserId = systemUserId != Guid.Empty ? systemUserId : throw new ArgumentException("A person is required.", nameof(systemUserId));
        }

        public IntakeSubmitCaller Person { get; }

        public Guid SystemUserId { get; }
    }
}

/// <summary>
/// One email turned into a request (or, with <see cref="ReplyToRequestId"/>, into a further run of one): tasks 040 and 041.
/// </summary>
/// <param name="Pass">The email's own run pass.</param>
/// <param name="Door">Who turns the email into a request.</param>
/// <param name="CommunicationId">The filed email; it names the request, and the request points at it.</param>
/// <param name="RequestType">The mailbox's default request type, or null to let the run classify.</param>
/// <param name="ReplyToRequestId">The Email-channel request the email replies on, or null for a new request.</param>
/// <param name="Files">The email's files. None is a valid email: its run goes to manual triage.</param>
/// <param name="MayCopyAsync">Whether the email, and the named file of it, may still be copied; asked before each file with that file, and once
/// more before the run starts with none.</param>
public sealed record IntakeMailSubmission(
    IntakeRunPass Pass, IntakeMailDoor Door, Guid CommunicationId, int? RequestType, Guid? ReplyToRequestId,
    IReadOnlyList<IntakeMailFile> Files, Func<IntakeMailFile?, CancellationToken, Task<bool>> MayCopyAsync);

/// <summary>What <see cref="IntakeRequestSubmitService.SubmitAsync"/> did.</summary>
public enum IntakeSubmitOutcome
{
    /// <summary>The request, its document and its run exist and the run is sent (or held for an administrator). See <see cref="IntakeSubmitResult.Created"/>.</summary>
    Accepted,

    /// <summary>The key was used before for another file, request type or door. Nothing was written by this call.</summary>
    KeyReused,

    /// <summary>The request has no usable storage container (secure, fail-closed, unresolved or empty). Decided before the upload.</summary>
    ContainerRefused,

    /// <summary>No owner team resolves for the caller (see <see cref="IntakeSubmitResult.RefusalCode"/>). Nothing was created for the refusal.</summary>
    OwnerUnresolved,

    /// <summary>A transient fault; the same submission (same key) can be retried and resumes from the first missing step.</summary>
    Unavailable,

    /// <summary>
    /// The chosen request type's harness cannot review the file's format (NDA review: .docx only; the harness would hold the run with
    /// <c>intake.nda.source_not_docx</c>). Decided from the file name before anything is created.
    /// </summary>
    NotReviewable,

    /// <summary>The stored document may not be copied to an ordinary request, as it is filed now. Nothing was copied.</summary>
    SourceRefused,
}

/// <summary>The run of an accepted email (task 041): whether it is under way (<see cref="IntakeRequestSubmitService.FindRunAsync"/>), whether no
/// job of it was ever sent (<see cref="IntakeRunStarter.WasNeverSent"/>), and the person it records.</summary>
public sealed record IntakeAcceptedRun(bool IsUnderWay, bool WasNeverSent, Guid? InitiatedBy);

/// <summary>The outcome and the ids the repeat of the same key returns.</summary>
public sealed record IntakeSubmitResult(
    IntakeSubmitOutcome Outcome, Guid RequestId, Guid DocumentId, Guid RunId, bool Created, string? RefusalCode = null)
{
    public static IntakeSubmitResult Of(IntakeSubmitOutcome outcome, Guid requestId, Guid documentId, Guid runId, string? code = null) =>
        new(outcome, requestId, documentId, runId, Created: false, code);
}

/// <summary>
/// The internal doors' submit (spaarke-intake-pipeline-r1 task 022, FR-14; reused by 041 Job B accept and 044 MCP submit): a signed-in
/// person turns one file into one <c>sprk_servicerequest</c>, its <c>sprk_document</c> and one intake run, once per idempotency key.
/// </summary>
/// <remarks>
/// <para><b>Idempotency by deterministic ids, not a cache lock (ADR-004, decision 3).</b> The request id is a name-based Guid of (tenant,
/// caller, key); the document id of (request, source); the run id is <see cref="IntakeRunStore.RunIdFor"/>(request, pass). Each create
/// sends its primary key, and a duplicate-key answer re-reads the row (the pattern of <see cref="IntakeRunStore.TryCreateRunAsync"/>), so the
/// create IS the atomic claim. A retry resumes from the first missing step; a repeat returns the same ids and creates nothing. A repeat whose
/// stored request does not match (another file, request type or channel) is <see cref="IntakeSubmitOutcome.KeyReused"/>.</para>
/// <para><b>Order.</b> 1. Owner of the request: the acting user's business-unit default team through <see cref="IRecordOwnershipResolver"/>
/// (the ordinary BFF rule for an acting user; the Front Door resolves from the requester's contact, which an internal user need not have).
/// A refusal creates nothing. 2. The request (channel is written at open, below). 3. The request's container, decided BEFORE the upload:
/// secure, fail-closed, unresolved or empty is refused (the NDA harness would hold the run with <c>output_container_refused</c>; task 015a).
/// 4. The upload, app-only, at a path unique to this request and file (a retry replaces its own copy). 5. The document row (id, owner from
/// the request, the person who asked, the pointer, filed on the request), then its file columns. 6. Best-effort index and profile
/// (<see cref="PostUploadFollowUp"/>). 7. <see cref="IntakeRunStore.OpenRequestAsync"/> (channel, stage Submitted, the channel's send-email
/// default: off for the Console). 8. The run (<see cref="IntakeRunStarter"/>, shared with the Front Door).</para>
/// <para><b>Who asked.</b> <c>sprk_servicerequest</c> has no systemuser requester column (its <c>sprk_requestedby</c> is a contact, and the
/// create-by-person column is on other tables only; adding one is a schema change). The person is recorded on the run
/// (<c>sprk_initiatedby</c>) and the document (<c>sprk_createdbyperson</c>); the request itself records its owning team.</para>
/// <para>Logs carry ids and codes only (ADR-015): never the file name or bytes.</para>
/// <para>§11: <i>Existing</i> - <c>FrontDoorIntake</c> (run start, now <see cref="IntakeRunStarter"/>), the external upload's order
/// (<c>ExternalProjectDataEndpoints.UploadDocumentForParent</c>) and <see cref="IntakeRunStore.OpenRequestAsync"/>. <i>Extension</i> - the
/// external create binds the caller to a CIAM contact and its plane's gates, so an internal person cannot use it; the order is copied, the run
/// start is shared. <i>Cost of doing nothing</i> - the Console door (FR-14) does not exist.</para>
/// </remarks>
public class IntakeRequestSubmitService
{
    private const string RequestEntity = IntakeRunStore.RequestEntity;
    private const string RequestName = "sprk_name";
    private const string RequestDirection = "sprk_direction";
    private const string CreatedOn = "createdon";
    private const int DirectionInbound = 100000000;
    private const string HasFileColumn = "sprk_hasfile";
    private const string RequestNumberColumn = "sprk_servicerequestnumber";
    private const int MaxRequestNameLength = 200;
    private const string DocumentSource = "ConsoleUpload";
    private const string MailDocumentSource = "IntakeEmail";
    private const string StoredDocumentSource = "IntakeStoredDocument";
    internal const int MaxNameInStoredName = 120;
    private static readonly TimeSpan OwnUploadCleanupBudget = TimeSpan.FromSeconds(30);
    private const string MailboxEntity = "sprk_communicationaccount";
    private const string CommunicationEntity = "sprk_communication";

    /// <summary>The email a request came in by.</summary>
    internal const string RequestCommunication = "sprk_regardingcommunication";

    private readonly IntakeRunStore _store;
    private readonly IntakeRunStarter _starter;
    private readonly IGenericEntityService _entities;
    private readonly IRecordOwnershipResolver _ownership;
    private readonly RecordContainerResolver _containers;
    private readonly ISpeFileOperations _files;
    private readonly IDocumentDataverseService _documents;
    private readonly IRelocatedFileIndexing _indexing;
    private readonly JobSubmissionService _jobs;
    private readonly ILogger<IntakeRequestSubmitService> _logger;

    public IntakeRequestSubmitService(
        IntakeRunStore store,
        IntakeRunStarter starter,
        IGenericEntityService entities,
        IRecordOwnershipResolver ownership,
        RecordContainerResolver containers,
        ISpeFileOperations files,
        IDocumentDataverseService documents,
        IRelocatedFileIndexing indexing,
        JobSubmissionService jobs,
        ILogger<IntakeRequestSubmitService> logger)
    {
        _store = store ?? throw new ArgumentNullException(nameof(store));
        _starter = starter ?? throw new ArgumentNullException(nameof(starter));
        _entities = entities ?? throw new ArgumentNullException(nameof(entities));
        _ownership = ownership ?? throw new ArgumentNullException(nameof(ownership));
        _containers = containers ?? throw new ArgumentNullException(nameof(containers));
        _files = files ?? throw new ArgumentNullException(nameof(files));
        _documents = documents ?? throw new ArgumentNullException(nameof(documents));
        _indexing = indexing ?? throw new ArgumentNullException(nameof(indexing));
        _jobs = jobs ?? throw new ArgumentNullException(nameof(jobs));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
    }

    /// <summary>The request id of (tenant, caller, key): the same click always names the same request.</summary>
    public static Guid RequestIdFor(IntakeSubmitCaller caller, string idempotencyKey) =>
        IntakeRunStore.NameGuid($"intake-request|{caller.TenantId.Trim().ToLowerInvariant()}|{caller.ObjectId.Trim().ToLowerInvariant()}|{idempotencyKey}");

    /// <summary>The document id of (request, source): the same file of the same click always names the same document.</summary>
    public static Guid DocumentIdFor(Guid requestId, string sourceKey) =>
        IntakeRunStore.NameGuid($"intake-document|{requestId:N}|{sourceKey}");

    /// <summary>Submits. Never throws except for the caller's cancellation: every fault is <see cref="IntakeSubmitOutcome.Unavailable"/>.</summary>
    public virtual async Task<IntakeSubmitResult> SubmitAsync(IntakeSubmission submission, string? correlationId, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(submission);
        var requestId = RequestIdFor(submission.Caller, submission.IdempotencyKey);
        var documentId = DocumentIdFor(requestId, submission.SourceKey);
        var runId = IntakeRunStore.RunIdFor(requestId, submission.Pass.PassKey);
        IntakeSubmitResult Result(IntakeSubmitOutcome outcome, string? code = null, bool created = false) =>
            new(outcome, requestId, documentId, runId, created, code);

        // The acting user's owner answer (their team and their systemuser), asked at most once per submit.
        RecordOwnerResolution? acting = null;
        async Task<RecordOwnerResolution> ActingAsync() =>
            acting ??= await _ownership.ResolveOwnerAsync(ActingUserQuestion(submission.Caller), ct).ConfigureAwait(false);

        // The chosen type's harness must be able to review the file (the Front Door's submit rule, IntakeSubjectClassifier's file rule);
        // refused before anything is created. An untyped submission is not refused here: its run triages a file it cannot review.
        if (!IntakeSubjectClassifier.IsReviewableFileName(IntakeSubjectClassifier.RequestTypeToken(submission.RequestType), submission.File.FileName))
        {
            _logger.LogInformation("Submit: request {RequestId}: the file is not a format its request type can review; nothing created", requestId);
            return Result(IntakeSubmitOutcome.NotReviewable);
        }

        try
        {
            // The request: read first (a repeat, or a retry that resumes), else create it.
            var request = await _store.ReadRequestAsync(requestId, ct).ConfigureAwait(false);
            var created = false;
            var source = submission.Origin as IntakeFileOrigin.StoredDocument;
            if (request is null)
            {
                var name = RequestNameOf(submission.File.FileName);
                IReadOnlyDictionary<string, object>? more = null;
                if (source is not null)
                {
                    var asFiledNow = await source.AskAsync(ct).ConfigureAwait(false);
                    if (LevelToCopyAt(asFiledNow) is not { } levelNow)
                    {
                        return Result(RefusalOf(requestId, source.DocumentId, asFiledNow));
                    }

                    name = levelNow == InheritedAccessPermission.Standard ? name : NeutralNameOf(submission.RequestType, DateTime.UtcNow, NeutralRequestName);
                    // In the create: a request that stops before its run shows which door made it.
                    more = new Dictionary<string, object> { [IntakeRunStore.RequestChannel] = new OptionSetValue(submission.Channel) };
                }

                var ownerRefusal = await CreateRequestAsync(
                    requestId, name, submission.RequestType, await ActingAsync().ConfigureAwait(false), more, ct).ConfigureAwait(false);
                if (ownerRefusal is not null)
                {
                    return Result(IntakeSubmitOutcome.OwnerUnresolved, ownerRefusal);
                }

                request = await _store.ReadRequestAsync(requestId, ct).ConfigureAwait(false);
                if (request is null)
                {
                    return Result(IntakeSubmitOutcome.Unavailable);
                }

                created = true;
            }

            if (await AnswerRepeatAsync(
                    submission.Pass, submission.Channel, submission.RequestType, request, documentId, runId, correlationId, ct).ConfigureAwait(false) is { } repeat)
            {
                return Result(repeat, created: created && repeat == IntakeSubmitOutcome.Accepted);
            }

            // A stored document is not copied to a request that has ended meanwhile.
            if (source is not null && request.IsEnded)
            {
                _logger.LogInformation("Submit: request {RequestId} has ended; nothing copied", requestId);
                return Result(IntakeSubmitOutcome.KeyReused);
            }

            // The container is decided before any byte is written.
            ContainerDecision decision;
            try
            {
                decision = await _containers.ResolveForRecordAsync(RequestEntity, requestId, ct).ConfigureAwait(false);
            }
            catch (SdapProblemException problem) when (problem.StatusCode < 500)
            {
                // A fail-closed or unverifiable decision is the resolver's refusal (4xx), not a fault: no upload (a 5xx is a fault and retries).
                _logger.LogWarning("Submit: request {RequestId}: its container was refused ({Code}); nothing uploaded", requestId, problem.Code);
                return Result(IntakeSubmitOutcome.ContainerRefused, created: created);
            }

            if (decision.Outcome is not ContainerDecisionOutcome.ResolvedFallback || string.IsNullOrWhiteSpace(decision.ContainerId))
            {
                _logger.LogWarning("Submit: request {RequestId} has no usable container ({Outcome}); nothing uploaded", requestId, decision.Outcome);
                return Result(IntakeSubmitOutcome.ContainerRefused, created: created);
            }

            // Another document already filed on the request is another file under this key.
            if (await HasOtherDocumentAsync(requestId, documentId, ct).ConfigureAwait(false))
            {
                _logger.LogInformation("Submit: request {RequestId} already holds another document; the key was reused", requestId);
                return Result(IntakeSubmitOutcome.KeyReused);
            }

            var level = InheritedAccessPermission.Standard;
            if (source is not null)
            {
                // Right before the copy: the copy starts with the level of this answer.
                var asFiledNow = await source.AskAsync(ct).ConfigureAwait(false);
                var levelNow = LevelToCopyAt(asFiledNow);
                if (levelNow != InheritedAccessPermission.Standard && asFiledNow is not IntakeFilingAnswer.NotTold)
                {
                    await EnsureNeutralNameAsync(requestId, request.RequestType, ct).ConfigureAwait(false);
                }

                if (levelNow is null)
                {
                    return Result(RefusalOf(requestId, source.DocumentId, asFiledNow), created: created);
                }

                level = levelNow.Value;

                // The person's document may have changed since an earlier attempt copied it: that copy is not used, and a new card starts anew.
                if (await RetrieveOrNullAsync(IntakeRunStore.DocumentEntity, documentId, [IntakeRunStore.DocumentRequest], ct).ConfigureAwait(false) is not null)
                {
                    _logger.LogWarning("Submit: request {RequestId}: an earlier attempt stopped after its copy {DocumentId}; not continued", requestId, documentId);
                    return Result(IntakeSubmitOutcome.KeyReused);
                }
            }

            // For a stored document each attempt stores its file under its own name.
            var storedName = source is null
                ? $"intake-{requestId:N}_{submission.File.FileName}"
                : $"intake-{requestId:N}_{Guid.NewGuid():N}_{ShortFileName(submission.File.FileName)}";
            var documentRefusal = await EnsureDocumentAsync(
                requestId, documentId, decision.ContainerId!, submission.File, storedName, submission.Caller.ObjectId,
                source is null ? DocumentSource : StoredDocumentSource, correlationId, ct, level).ConfigureAwait(false);
            if (documentRefusal is not null)
            {
                return Result(IntakeSubmitOutcome.OwnerUnresolved, documentRefusal, created);
            }

            switch (await _store.OpenRequestAsync(requestId, submission.Channel, ct).ConfigureAwait(false))
            {
                case IntakeRequestOpenOutcome.Missing:
                    return Result(IntakeSubmitOutcome.Unavailable, created: created);
                case IntakeRequestOpenOutcome.Elsewhere:
                    _logger.LogInformation("Submit: request {RequestId} is already in the intake pipeline elsewhere", requestId);
                    return Result(IntakeSubmitOutcome.KeyReused);
            }

            // The run: the one document is the subject; a type the person chose is their assertion, otherwise the run classifies.
            var asserted = submission.RequestType == FrontDoorIntake.NdaRequestType ? new List<Guid> { documentId } : null;
            var seed = new IntakeRunSeed([documentId], Classifications: null, AssertedSubjectIds: asserted, AssertionReasons: null);
            var started = await _starter.CreateAndSendAsync(
                submission.Pass, requestId, [documentId], seed, initiatedBy: (await ActingAsync().ConfigureAwait(false)).CreatedByPerson,
                run => IsRunOf(run, documentId), CorrelationFor(correlationId, runId), ct).ConfigureAwait(false);
            return started.Outcome switch
            {
                IntakeRunStartOutcome.Accepted => Result(IntakeSubmitOutcome.Accepted, created: created),
                IntakeRunStartOutcome.AlreadySubmitted => Result(IntakeSubmitOutcome.KeyReused),
                IntakeRunStartOutcome.OwnerUnresolved => Result(IntakeSubmitOutcome.OwnerUnresolved, "record_owner_unresolved", created),
                _ => Result(IntakeSubmitOutcome.Unavailable, created: created),
            };
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            // Ids and the exception type only (ADR-015): the text can carry a row or a file name.
            _logger.LogWarning("Submit: request {RequestId}: the submit faulted ({ExceptionType}); the same key can be retried", requestId, ex.GetType().Name);
            return Result(IntakeSubmitOutcome.Unavailable);
        }
    }

    /// <summary>
    /// The answer to a submission whose request exists already, as <see cref="SubmitAsync"/> gives it, for a door that asks more before it reads
    /// the file: the same ids when its run exists (sending only what is missing), or that the key was used for something else. Null when there
    /// is no request, or it has no run yet: the door then asks everything again and submits. Faults are <see cref="IntakeSubmitOutcome.Unavailable"/>.
    /// </summary>
    public virtual async Task<IntakeSubmitResult?> RepeatAsync(
        IntakeRunPass pass, int channel, IntakeSubmitCaller caller, string idempotencyKey, string sourceKey, int? requestType, string? correlationId,
        CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(pass);
        ArgumentNullException.ThrowIfNull(caller);
        var requestId = RequestIdFor(caller, idempotencyKey);
        var documentId = DocumentIdFor(requestId, sourceKey);
        var runId = IntakeRunStore.RunIdFor(requestId, pass.PassKey);
        try
        {
            return await _store.ReadRequestAsync(requestId, ct).ConfigureAwait(false) is { } request
                && await AnswerRepeatAsync(pass, channel, requestType, request, documentId, runId, correlationId, ct).ConfigureAwait(false) is { } outcome
                ? IntakeSubmitResult.Of(outcome, requestId, documentId, runId)
                : null;
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            _logger.LogWarning("Submit: request {RequestId}: whether it was submitted already could not be read ({ExceptionType})", requestId, ex.GetType().Name);
            return IntakeSubmitResult.Of(IntakeSubmitOutcome.Unavailable, requestId, documentId, runId);
        }
    }

    /// <summary>
    /// Gives the request of an earlier attempt its neutral name, when there is one: the person's document may no longer be named to everyone
    /// who can open the request.
    /// </summary>
    public virtual async Task MakeNameNeutralAsync(IntakeSubmitCaller caller, string idempotencyKey, int? requestType, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(caller);
        var requestId = RequestIdFor(caller, idempotencyKey);
        if (await _store.ReadRequestAsync(requestId, ct).ConfigureAwait(false) is not null)
        {
            await EnsureNeutralNameAsync(requestId, requestType, ct).ConfigureAwait(false);
        }
    }

    /// <summary>The outcome when the request is of another type or door, or its run exists; null when the submission goes on.</summary>
    private async Task<IntakeSubmitOutcome?> AnswerRepeatAsync(
        IntakeRunPass pass, int submittedChannel, int? requestType, IntakeRequestSnapshot request, Guid documentId, Guid runId, string? correlationId,
        CancellationToken ct)
    {
        var requestId = request.RequestId;
        if (!await IsSameRequestTypeAsync(request, requestType, runId, ct).ConfigureAwait(false)
            || (request.Channel is { } channel && channel != submittedChannel))
        {
            _logger.LogInformation("Submit: key of request {RequestId} was used for another request type or door", requestId);
            return IntakeSubmitOutcome.KeyReused;
        }

        // A repeat whose run exists: the same file is a repeat (resend only what is missing), another file is a reused key.
        if (await _store.ReadRunAsync(runId, ct).ConfigureAwait(false) is not { } existingRun)
        {
            return null;
        }

        var repeat = await _starter.ResubmitAsync(
            pass, requestId, runId, existingRun, run => IsRunOf(run, documentId), CorrelationFor(correlationId, runId), ct).ConfigureAwait(false);
        return repeat.Outcome switch
        {
            IntakeRunStartOutcome.Accepted => IntakeSubmitOutcome.Accepted,
            IntakeRunStartOutcome.AlreadySubmitted => IntakeSubmitOutcome.KeyReused,
            _ => IntakeSubmitOutcome.Unavailable,
        };
    }

    /// <summary>The level a copy starts with, or null when the answer allows none.</summary>
    private static int? LevelToCopyAt(IntakeFilingAnswer answer) =>
        answer is IntakeFilingAnswer.Yes { Level: InheritedAccessPermission.Standard or InheritedAccessPermission.Limited } yes ? yes.Level : null;

    private IntakeSubmitOutcome RefusalOf(Guid requestId, Guid sourceDocumentId, IntakeFilingAnswer answer)
    {
        var outcome = answer is IntakeFilingAnswer.NotTold ? IntakeSubmitOutcome.Unavailable : IntakeSubmitOutcome.SourceRefused;
        _logger.LogInformation("Submit: request {RequestId}: document {DocumentId} is not copied ({Outcome})", requestId, sourceDocumentId, outcome);
        return outcome;
    }

    /// <summary>Gives the request its neutral name, unless it has it.</summary>
    private async Task EnsureNeutralNameAsync(Guid requestId, int? requestType, CancellationToken ct)
    {
        var named = await _entities.RetrieveAsync(RequestEntity, requestId, [RequestName, CreatedOn], ct).ConfigureAwait(false);
        var neutral = NeutralNameOf(requestType, named.GetAttributeValue<DateTime?>(CreatedOn) ?? DateTime.UtcNow, NeutralRequestName);
        if (named.GetAttributeValue<string>(RequestName) != neutral)
        {
            await _entities.UpdateAsync(RequestEntity, requestId, new Dictionary<string, object> { [RequestName] = neutral }, ct).ConfigureAwait(false);
        }
    }

    /// <summary>The request id of an email: the same email always names the same request.</summary>
    public static Guid MailRequestIdFor(Guid communicationId) => IntakeRunStore.NameGuid($"intake-request|email|{communicationId:N}");

    private const string RequestRequestedBy = "sprk_requestedby";

    /// <summary>The request, or null.</summary>
    public virtual Task<IntakeRequestSnapshot?> FindRequestAsync(Guid requestId, CancellationToken ct) => _store.ReadRequestAsync(requestId, ct);

    /// <summary>
    /// Whether the pass's run of the request exists, and whether it is under way: sent, held, claimed or finished. A run that still awaits its
    /// first send is not, so everything is asked again before it is sent.
    /// </summary>
    public virtual async Task<(bool Exists, bool UnderWay)> FindRunAsync(Guid requestId, IntakeRunPass pass, CancellationToken ct) =>
        await _store.ReadRunAsync(IntakeRunStore.RunIdFor(requestId, pass.PassKey), ct).ConfigureAwait(false) is { } run
            ? (true, !_starter.AwaitsItsFirstSend(pass, run, requestId))
            : (false, false);

    /// <summary>The pass's run of the request as an accept or a dismissal needs it, or null when it does not exist.</summary>
    public virtual async Task<IntakeAcceptedRun?> FindAcceptedRunAsync(Guid requestId, IntakeRunPass pass, CancellationToken ct)
    {
        var runId = IntakeRunStore.RunIdFor(requestId, pass.PassKey);
        return await _store.ReadRunAsync(runId, ct).ConfigureAwait(false) is { } run
            ? new IntakeAcceptedRun(
                !_starter.AwaitsItsFirstSend(pass, run, requestId), _starter.WasNeverSent(pass, run, requestId),
                await _store.ReadRunInitiatorAsync(runId, ct).ConfigureAwait(false))
            : null;
    }

    /// <summary>Holds the pass's never-sent run after the door refused its email (<see cref="IntakeRunCodes.EmailNotTaken"/>): left as it is,
    /// nobody could re-drive it, nor a later run of the request. False when the hold was not written.</summary>
    public virtual Task<bool> HoldRefusedRunAsync(Guid requestId, IntakeRunPass pass) =>
        _starter.TryHoldUnsentAsync(pass, requestId, IntakeRunCodes.EmailNotTaken);

    /// <summary>
    /// The submit of an email, by the email door (task 040) or by the person who accepted its suggestion (task 041): the order of
    /// <see cref="SubmitAsync"/>, for an email with any number of files. A reply skips the request's create and open and starts a further run on
    /// it; while the request's current run is still open that run is created held (<see cref="IntakeRunCodes.ReplyWaitsForOpenReview"/>),
    /// because an approval acts on the current run only and the open review is never cancelled by an email.
    /// </summary>
    /// <remarks>
    /// <para>Every step is skipped when an earlier attempt did it, so the same email can be run again. Unlike <see cref="SubmitAsync"/>, faults
    /// PROPAGATE: the caller is a job that retries.</para>
    /// <para>The caller has asked that the email may be copied (<see cref="IntakeMailboxStep"/>), before any file was read, and is asked again
    /// before each file. The request points at its email (<see cref="RequestCommunication"/>), so its container is decided over the same filing:
    /// before the create, over the row as it will be written, and after it. Until the files are stored the request has a neutral name.</para>
    /// <para>A copy takes over the Access Permission of its source (<see cref="LevelOfCopyAsync"/>). With a copy that is not Standard the
    /// request is never named after a file.</para>
    /// <para>Both doors name the same request, so an email has at most one. An accepted request carries its channel from the create on; the
    /// other door's request is left as it is (<see cref="IntakeSubmitOutcome.KeyReused"/>, or a retry for the email door, which then files it).
    /// The owner is decided once, by the create: a person who continues another's request changes nothing of it.</para>
    /// </remarks>
    public virtual async Task<IntakeSubmitResult> SubmitMailAsync(IntakeMailSubmission mail, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(mail);
        ArgumentNullException.ThrowIfNull(mail.Door);
        var acceptedBy = mail.Door as IntakeMailDoor.Accept;
        if (acceptedBy is not null && mail.ReplyToRequestId is not null)
        {
            throw new ArgumentException("An accepted email is always a new request.", nameof(mail));
        }

        var requestId = mail.ReplyToRequestId ?? MailRequestIdFor(mail.CommunicationId);
        var runId = IntakeRunStore.RunIdFor(requestId, mail.Pass.PassKey);
        var correlation = mail.CommunicationId.ToString("D");
        var created = false;
        IntakeSubmitResult Result(IntakeSubmitOutcome outcome, string? code = null) => new(outcome, requestId, Guid.Empty, runId, created, code);

        var request = await _store.ReadRequestAsync(requestId, ct).ConfigureAwait(false);
        if (request is null)
        {
            if (mail.ReplyToRequestId is not null)
            {
                return Result(IntakeSubmitOutcome.Unavailable);
            }

            var more = new Dictionary<string, object> { [RequestCommunication] = new EntityReference(CommunicationEntity, mail.CommunicationId) };
            RecordOwnershipContext ownerQuestion;
            switch (mail.Door)
            {
                case IntakeMailDoor.Email email:
                    ownerQuestion = new RecordOwnershipContext { TargetEntityLogicalName = MailboxEntity, TargetRecordId = email.MailboxId };
                    if (email.RequesterContactId is { } contact)
                    {
                        more[RequestRequestedBy] = new EntityReference("contact", contact);
                    }

                    break;
                case IntakeMailDoor.Accept accept:
                    ownerQuestion = ActingUserQuestion(accept.Person);
                    more[IntakeRunStore.RequestChannel] = new OptionSetValue(accept.Channel); // the two doors are told apart from the first write
                    break;
                default:
                    throw new InvalidOperationException("The email's door is not known.");
            }

            var owner = await _ownership.ResolveOwnerAsync(ownerQuestion, ct).ConfigureAwait(false);
            if (acceptedBy is not null && owner.IsOwned && !await HasStorageAsync(requestId, acceptedBy.Person, ct).ConfigureAwait(false))
            {
                return Result(IntakeSubmitOutcome.ContainerRefused, NoStorageCode);
            }

            if (!await IsPreparedRequestOrdinaryAsync(requestId, mail.CommunicationId, ct).ConfigureAwait(false))
            {
                return Result(IntakeSubmitOutcome.ContainerRefused);
            }

            if (await CreateRequestAsync(requestId, NeutralMailRequestName, mail.RequestType, owner, more, ct).ConfigureAwait(false) is { } refusal)
            {
                return Result(IntakeSubmitOutcome.OwnerUnresolved, refusal);
            }

            created = true;
            request = await _store.ReadRequestAsync(requestId, ct).ConfigureAwait(false)
                ?? throw new InvalidOperationException($"Request {requestId}: created, but not found.");
        }

        // One request per email, whichever door made it (the create above can have met the other door's).
        if (acceptedBy is not null && request.Channel != acceptedBy.Channel)
        {
            return Result(IntakeSubmitOutcome.KeyReused);
        }

        if (acceptedBy is null && mail.ReplyToRequestId is null && request.Channel == IntakeChannels.Console)
        {
            return Result(IntakeSubmitOutcome.Unavailable); // the job retries, and the door files the email
        }

        // Read ahead of the work; the starter decides again on the conditional write, because another reply can arrive in between.
        // For a new email too: a reply can become the current run while the email's own run, stopped after its create, still waits for its retry.
        // Not for an accepted one: no reply starts a run on it, and no job retries it. Its run is sent, or held for an administrator, by the
        // starter's rule for the signed-in doors.
        var holdCode = acceptedBy is null ? IntakeRunCodes.ReplyWaitsForOpenReview : null;
        var openReview = mail.ReplyToRequestId is not null && request.CurrentRunId is { } current && current != runId
            && await _store.ReadRunAsync(current, ct).ConfigureAwait(false) is { } currentRun && !IntakeRunStore.IsTerminalStatus(currentRun.Status);

        var existing = await _store.ReadRunAsync(runId, ct).ConfigureAwait(false);
        if (existing is not null && _starter.IsUnsentButClaimed(mail.Pass, existing, requestId))
        {
            return Result(IntakeSubmitOutcome.Unavailable); // the job retries: by its last delivery the run shows progress or the claim is old
        }

        if (existing is not null && _starter.AwaitsItsFirstSend(mail.Pass, existing, requestId) && !await mail.MayCopyAsync(null, ct).ConfigureAwait(false))
        {
            return Result(IntakeSubmitOutcome.ContainerRefused);
        }

        if (existing is not null && openReview && _starter.AwaitsItsFirstSend(mail.Pass, existing, requestId))
        {
            // An earlier attempt stopped between the create and the hold.
            return Result(OutcomeOf(await _starter.CreateHeldAsync(
                mail.Pass, requestId, existing.State.ContentDocumentIds, seed: null, IntakeRunCodes.ReplyWaitsForOpenReview, correlation, ct).ConfigureAwait(false)));
        }

        if (existing is not null && existing.State.Held is null)
        {
            // The run id names the email, so an existing run is this email's own.
            return Result(OutcomeOf(await _starter.ResubmitAsync(
                mail.Pass, requestId, runId, existing, _ => true, correlation, ct, holdCode).ConfigureAwait(false)));
        }

        if (existing is not null)
        {
            return Result(IntakeSubmitOutcome.Accepted); // held for an administrator, who re-drives it
        }

        if (await RequestContainerAsync(requestId, ct).ConfigureAwait(false) is not { } containerId)
        {
            return Result(IntakeSubmitOutcome.ContainerRefused);
        }

        var documents = new List<(Guid Id, string FileName)>();
        foreach (var mailFile in mail.Files)
        {
            if (!await mail.MayCopyAsync(mailFile, ct).ConfigureAwait(false))
            {
                return Result(IntakeSubmitOutcome.ContainerRefused);
            }

            var (key, file, source) = mailFile;
            var level = await LevelOfCopyAsync(mail.CommunicationId, source, ct).ConfigureAwait(false);
            if (level == InheritedAccessPermission.Restricted)
            {
                return Result(IntakeSubmitOutcome.Unavailable); // the caller has just said that neither is Restricted, so it could not be told
            }

            var documentId = DocumentIdFor(requestId, $"{mail.CommunicationId:N}|{key}");
            // The document's id in the stored name: two files of one name, or a reply with the same name, never replace each other.
            if (await EnsureDocumentAsync(requestId, documentId, containerId, file, $"intake-{documentId:N}_{file.FileName}", acceptedBy?.Person.ObjectId,
                    MailDocumentSource, correlation, ct, level).ConfigureAwait(false) is { } refusal)
            {
                return Result(IntakeSubmitOutcome.OwnerUnresolved, refusal);
            }

            documents.Add((documentId, file.FileName));
        }

        if (!await mail.MayCopyAsync(null, ct).ConfigureAwait(false))
        {
            return Result(IntakeSubmitOutcome.ContainerRefused);
        }

        if (mail.ReplyToRequestId is null && documents.Count > 0)
        {
            var named = await _entities.RetrieveAsync(RequestEntity, requestId, [RequestName, CreatedOn], ct).ConfigureAwait(false);
            if (named.GetAttributeValue<string>(RequestName) == NeutralMailRequestName)
            {
                var name = await AreAllStandardAsync(documents.Select(d => d.Id), ct).ConfigureAwait(false)
                    ? RequestNameOf(documents[0].FileName)
                    : NeutralNameOf(request.RequestType, named.GetAttributeValue<DateTime?>(CreatedOn));
                await _entities.UpdateAsync(RequestEntity, requestId, new Dictionary<string, object> { [RequestName] = name }, ct).ConfigureAwait(false);
            }
        }

        if (mail.ReplyToRequestId is null
            && await _store.OpenRequestAsync(requestId, mail.Door.Channel, ct).ConfigureAwait(false) != IntakeRequestOpenOutcome.Open)
        {
            return Result(IntakeSubmitOutcome.Unavailable);
        }

        // A type with a classifier (NDA) selects its own subjects. A type without one takes the files its harness can read.
        var token = IntakeSubjectClassifier.RequestTypeToken(request.RequestType);
        var subjects = token is null || IntakeSubjectClassifier.SubDomainOf(token) is not null
            ? []
            : documents.Where(d => IntakeSubjectClassifier.IsReviewableFileName(token, d.FileName)).Select(d => d.Id).ToList();
        var seed = subjects.Count > 0 ? new IntakeRunSeed(subjects) : null;
        var content = documents.Select(d => d.Id).ToList();

        return Result(OutcomeOf(openReview
            ? await _starter.CreateHeldAsync(mail.Pass, requestId, content, seed, IntakeRunCodes.ReplyWaitsForOpenReview, correlation, ct).ConfigureAwait(false)
            : await _starter.CreateAndSendAsync(
                mail.Pass, requestId, content, seed, acceptedBy?.SystemUserId, _ => true, correlation, ct, holdCode).ConfigureAwait(false)));
    }

    private static IntakeSubmitOutcome OutcomeOf(IntakeRunStartResult started) => started.Outcome switch
    {
        IntakeRunStartOutcome.Accepted => IntakeSubmitOutcome.Accepted,
        IntakeRunStartOutcome.AlreadySubmitted => IntakeSubmitOutcome.KeyReused,
        IntakeRunStartOutcome.OwnerUnresolved => IntakeSubmitOutcome.OwnerUnresolved,
        _ => IntakeSubmitOutcome.Unavailable,
    };

    /// <summary>With <see cref="IntakeSubmitOutcome.ContainerRefused"/>: the accepting person's business unit has no storage. Nothing was created.</summary>
    internal const string NoStorageCode = "no_storage";

    /// <summary>Whether the request will have a container: its owner is the person's business-unit team, so it is that unit's.</summary>
    private async Task<bool> HasStorageAsync(Guid requestId, IntakeSubmitCaller person, CancellationToken ct)
    {
        try
        {
            var decision = await _containers.ResolveForActingUserAsync(person.ObjectId, ct).ConfigureAwait(false);
            if (decision.Outcome == ContainerDecisionOutcome.ResolvedFallback && !string.IsNullOrWhiteSpace(decision.ContainerId))
            {
                return true;
            }

            _logger.LogWarning("Email submit: request {RequestId} would have no container ({Outcome}); not created", requestId, decision.Outcome);
        }
        catch (SdapProblemException problem) when (problem.StatusCode < 500)
        {
            _logger.LogWarning("Email submit: request {RequestId}: the person's container was refused ({Code}); not created", requestId, problem.Code);
        }

        return false;
    }

    /// <summary>The name of an email's request until its files are stored, and for good when it has none.</summary>
    internal const string NeutralMailRequestName = "Email request";

    /// <summary>The name of a stored document's request whose copy is not Standard, when its type is not known.</summary>
    internal const string NeutralRequestName = "Submitted request";

    /// <summary>The name of a request with a copy that is not Standard: its request type, when that is known, and the day it was made.</summary>
    internal static string NeutralNameOf(int? requestType, DateTime? createdOn, string withoutType = NeutralMailRequestName)
    {
        var name = requestType is { } type && ExternalDataService.ServiceRequestTypes.TryGetValue(type, out var label)
            ? $"{label} request"
            : withoutType;
        return createdOn is { } day ? $"{name} {day.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture)}" : name;
    }

    /// <summary>
    /// Whether every stored copy is Standard. Asked of the rows, because an earlier attempt can have made a copy at another level than its
    /// source has now. A copy that cannot be read is not Standard.
    /// </summary>
    private async Task<bool> AreAllStandardAsync(IEnumerable<Guid> documentIds, CancellationToken ct)
    {
        foreach (var documentId in documentIds)
        {
            if (await SourceDocumentAccessPermission.ReadAsync(_entities, documentId, _logger, ct).ConfigureAwait(false) != InheritedAccessPermission.Standard)
            {
                return false;
            }
        }

        return true;
    }

    /// <summary>Whether the request the email would get is under no secure record, decided before it exists.</summary>
    private async Task<bool> IsPreparedRequestOrdinaryAsync(Guid requestId, Guid communicationId, CancellationToken ct)
    {
        const string ordinary = "ordinary"; // the answer for a request under no secure record; never used as a container
        var asked = new Entity(RequestEntity, requestId);
        asked[RequestCommunication] = new EntityReference(CommunicationEntity, communicationId);
        try
        {
            var decision = await _containers.ResolvePreparedRowWithFixedFallbackAsync(asked, ordinary, ct).ConfigureAwait(false);
            if (decision.Outcome == ContainerDecisionOutcome.ResolvedFallback)
            {
                return true;
            }

            _logger.LogWarning("Email submit: request {RequestId} would have no ordinary container ({Outcome}); not created", requestId, decision.Outcome);
        }
        catch (SdapProblemException problem) when (problem.StatusCode < 500)
        {
            _logger.LogWarning("Email submit: request {RequestId}: its container would be refused ({Code}); not created", requestId, problem.Code);
        }

        return false;
    }

    /// <summary>The request's ordinary container, or null when it is secure, fail-closed or unresolved: nothing is then copied.</summary>
    private async Task<string?> RequestContainerAsync(Guid requestId, CancellationToken ct)
    {
        try
        {
            var decision = await _containers.ResolveForRecordAsync(RequestEntity, requestId, ct).ConfigureAwait(false);
            if (decision.Outcome is ContainerDecisionOutcome.ResolvedFallback && !string.IsNullOrWhiteSpace(decision.ContainerId))
            {
                return decision.ContainerId;
            }

            _logger.LogWarning("Email submit: request {RequestId} has no ordinary container ({Outcome}); nothing is copied", requestId, decision.Outcome);
        }
        catch (SdapProblemException problem) when (problem.StatusCode < 500)
        {
            _logger.LogWarning("Email submit: request {RequestId}: its container was refused ({Code}); nothing is copied", requestId, problem.Code);
        }

        return null;
    }

    /// <summary>
    /// The request has the submission's type. Owner decision 2026-12-10: the run of an untyped submission writes the type it inferred onto
    /// the request, so a repeat of that submission (no type) finds the type its own run inferred, and is still the same request. A TYPED
    /// submission whose key's run inferred its type is another request type (the key was used untyped): never the same request.
    /// </summary>
    private async Task<bool> IsSameRequestTypeAsync(IntakeRequestSnapshot request, int? submitted, Guid runId, CancellationToken ct)
    {
        if (request.RequestType == submitted)
        {
            return submitted is null || (await _store.ReadRunAsync(runId, ct).ConfigureAwait(false))?.State.InferredRequestType is null;
        }

        if (submitted is not null || IntakeSubjectClassifier.RequestTypeToken(request.RequestType) is not { } token)
        {
            return false;
        }

        var run = await _store.ReadRunAsync(runId, ct).ConfigureAwait(false);
        return run?.State.InferredRequestType == token;
    }

    private static string CorrelationFor(string? correlationId, Guid runId) =>
        string.IsNullOrWhiteSpace(correlationId) ? runId.ToString("D") : correlationId;

    private static bool IsRunOf(IntakeRunSnapshot run, Guid documentId) =>
        run.State.SubjectDocumentIds is { Count: 1 } subjects && subjects[0] == documentId;

    /// <summary>The caller's owner question: the acting user's business-unit default team, by Entra object id (the resolver finds the systemuser).</summary>
    private static RecordOwnershipContext ActingUserQuestion(IntakeSubmitCaller caller) => new()
    {
        CallerObjectId = Guid.TryParse(caller.ObjectId, out var oid) ? oid : null,
        WhenUnfiled = UnfiledOwnership.ActingUserTeam,
        RequestedBy = RecordRequester.OfObjectId(caller.ObjectId),
    };

    /// <summary>
    /// Creates the request with its primary key as the application, owned by the resolved team (the acting user's, or the mailbox's). A duplicate-key answer (a concurrent twin of
    /// the same click) is taken as ours: the row is re-read. Returns the owner refusal code, or null when the request exists.
    /// </summary>
    private async Task<string?> CreateRequestAsync(
        Guid requestId, string name, int? requestType, RecordOwnerResolution owner, IReadOnlyDictionary<string, object>? more, CancellationToken ct)
    {
        if (!owner.IsOwned)
        {
            _logger.LogWarning("Submit: request {RequestId} not created: no owner resolved ({ReasonCode})", requestId, owner.RefusalCode);
            return owner.RefusalCode ?? RecordOwnerRefusal.NoOwnerSource;
        }

        var row = new Entity(RequestEntity, requestId)
        {
            [RequestName] = name,
            [RequestDirection] = new OptionSetValue(DirectionInbound),
            ["ownerid"] = new EntityReference("team", owner.OwningTeamId!.Value),
        };
        if (requestType is { } type)
        {
            row[IntakeRunStore.RequestType] = new OptionSetValue(type);
        }

        foreach (var (column, value) in more ?? new Dictionary<string, object>())
        {
            row[column] = value;
        }

        try
        {
            await _entities.CreateAsync(row, ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            // A duplicate key means the same click created it first; anything else rethrows (the row is not there).
            if (await _store.ReadRequestAsync(requestId, ct).ConfigureAwait(false) is null)
            {
                throw;
            }

            _logger.LogInformation("Submit: request {RequestId} was created by a concurrent twin ({ExceptionType})", requestId, ex.GetType().Name);
        }

        return null;
    }

    private static string RequestNameOf(string fileName)
    {
        var name = Path.GetFileNameWithoutExtension(fileName)?.Trim();
        if (string.IsNullOrEmpty(name))
        {
            name = "Submitted document";
        }

        return name.Length <= MaxRequestNameLength ? name : name[..MaxRequestNameLength];
    }

    /// <summary>True when an active document other than <paramref name="documentId"/> is filed on the request.</summary>
    private async Task<bool> HasOtherDocumentAsync(Guid requestId, Guid documentId, CancellationToken ct)
    {
        var query = new Microsoft.Xrm.Sdk.Query.QueryExpression(IntakeRunStore.DocumentEntity)
        {
            ColumnSet = new Microsoft.Xrm.Sdk.Query.ColumnSet(IntakeRunStore.DocumentRequest),
            PageInfo = new Microsoft.Xrm.Sdk.Query.PagingInfo { Count = 5, PageNumber = 1 },
        };
        query.Criteria.AddCondition(IntakeRunStore.DocumentRequest, Microsoft.Xrm.Sdk.Query.ConditionOperator.Equal, requestId);
        query.Criteria.AddCondition("statecode", Microsoft.Xrm.Sdk.Query.ConditionOperator.Equal, 0);
        var found = await _entities.RetrieveMultipleAsync(query, ct).ConfigureAwait(false);
        return found.Entities.Any(e => e.Id != documentId);
    }

    /// <summary>
    /// The upload, the document row and its file columns; each step is skipped when a previous attempt already did it. Returns the owner refusal
    /// code (nothing uploaded), or null.
    /// </summary>
    private async Task<string?> EnsureDocumentAsync(
        Guid requestId, Guid documentId, string containerId, IntakeSubmitFile file, string storedName, string? callerObjectId, string source,
        string? correlationId, CancellationToken ct, int level = InheritedAccessPermission.Standard)
    {
        var existing = await RetrieveOrNullAsync(IntakeRunStore.DocumentEntity, documentId, [IntakeRunStore.DocumentRequest, HasFileColumn], ct).ConfigureAwait(false);
        if (existing is not null && existing.GetAttributeValue<EntityReference>(IntakeRunStore.DocumentRequest)?.Id != requestId)
        {
            throw new InvalidOperationException($"Document {documentId} exists but is not filed on request {requestId}.");
        }

        FileHandleDto? handle = null;
        if (existing is null)
        {
            // The document's owner is the request's (ForRow: the row's table and the lookup it will hold, as the reconciler asks).
            var owner = await _ownership.ResolveOwnerAsync(
                RecordOwnershipContext.ForRow(
                    IntakeRunStore.DocumentEntity,
                    [new(IntakeRunStore.DocumentRequest, new RecordOwnershipParent(RequestEntity, requestId))],
                    callerObjectId: Guid.TryParse(callerObjectId, out var oid) ? oid : null)
                with
                { RequestedBy = RecordRequester.OfObjectId(callerObjectId) }, ct).ConfigureAwait(false);
            if (!owner.IsOwned)
            {
                _logger.LogWarning("Submit: request {RequestId}: no owner resolved for its document ({ReasonCode}); nothing uploaded", requestId, owner.RefusalCode);
                return owner.RefusalCode ?? RecordOwnerRefusal.NoOwnerSource;
            }

            // A flat path (no folder segment), unique to this request and file: a retry replaces its own copy and nothing else's. For a stored
            // document it is unique to the attempt.
            var uploadPath = SpeUploadPath.SanitizeFileName(storedName);
            using (var stream = new MemoryStream(file.Content, writable: false))
            {
                handle = await _files.UploadSmallAsync(containerId, uploadPath, stream, ConflictBehavior.Replace, ct).ConfigureAwait(false)
                    ?? throw new InvalidOperationException($"Request {requestId}: the upload returned no item.");
            }

            try
            {
                var create = new CreateDocumentRequest
                {
                    Id = documentId,
                    Name = file.FileName,
                    ContainerId = containerId,
                    OwningTeamId = owner.OwningTeamId,
                    CreatedByPersonId = owner.CreatedByPerson,
                    FilePointer = new DocumentFilePointer(containerId, handle.Id, handle.WebUrl),
                    RelatedServiceRequestId = requestId,
                };
                TakeOverSourceLevel(create, level);
                await _documents.CreateDocumentAsync(create, ct).ConfigureAwait(false);
            }
            catch (Exception ex) when (source == StoredDocumentSource)
            {
                // Another attempt's copy is not taken over: the fault stands, and the next press asks again.
                _logger.LogWarning("Submit: document {DocumentId} was not created ({ExceptionType})", documentId, ex.GetType().Name);
                await RemoveOwnUploadAsync(documentId, containerId, handle.Id).ConfigureAwait(false);
                throw;
            }
            catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
            {
                // A duplicate key means a concurrent twin of the same click created the document first (as for the request): take it
                // as ours when it is there and filed on this request; anything else rethrows (the row is not there, or is someone else's).
                var twin = await RetrieveOrNullAsync(IntakeRunStore.DocumentEntity, documentId, [IntakeRunStore.DocumentRequest], ct).ConfigureAwait(false);
                if (twin?.GetAttributeValue<EntityReference>(IntakeRunStore.DocumentRequest)?.Id != requestId)
                {
                    throw;
                }

                _logger.LogInformation("Submit: document {DocumentId} was created by a concurrent twin ({ExceptionType})", documentId, ex.GetType().Name);
                handle = null; // the twin created it and owns the follow-up; this attempt only completes the file columns below
            }
        }
        else if (existing.GetAttributeValue<bool?>(HasFileColumn) == true)
        {
            return null;
        }

        var extension = Path.GetExtension(file.FileName).TrimStart('.').ToLowerInvariant();
        await _documents.UpdateDocumentAsync(documentId.ToString(), new UpdateDocumentRequest
        {
            FileName = file.FileName,
            FileSize = file.Content.LongLength,
            MimeType = file.ContentType,
            FileType = extension.Length == 0 ? null : extension,
            HasFile = true,
        }, ct).ConfigureAwait(false);

        if (handle is not null)
        {
            // Index and profile, best effort, only for the document THIS attempt created (decision 13).
            await PostUploadFollowUp.QueueIndexingAndProfileAsync(
                "ServiceRequest", requestId, documentId.ToString(),
                new PostUploadFilePointers(containerId, handle.Id, file.FileName, file.Content.LongLength, handle.WebUrl),
                file.ContentType, source, "[INTAKE-SUBMIT]", _indexing, _jobs,
                CorrelationFor(correlationId, documentId), _logger).ConfigureAwait(false);
        }

        return null;
    }

    /// <summary>
    /// The file name as part of a stored name: at most <see cref="MaxNameInStoredName"/> characters, the extension kept. SharePoint takes 400
    /// characters for the whole path. The document's own name is not shortened.
    /// </summary>
    internal static string ShortFileName(string fileName)
    {
        if (fileName.Length <= MaxNameInStoredName)
        {
            return fileName;
        }

        var extension = Path.GetExtension(fileName);
        extension = extension.Length <= 20 ? extension : string.Empty;
        var length = MaxNameInStoredName - extension.Length;
        // Never half of a character that takes two places.
        length = char.IsHighSurrogate(fileName[length - 1]) ? length - 1 : length;
        return fileName[..length].TrimEnd() + extension;
    }

    /// <summary>
    /// Removes the file this attempt uploaded when its document was not created: only when the document names another file, or is not there.
    /// When that cannot be told, or the document names this file, the file stays. Never throws, and is not cut short by the caller.
    /// </summary>
    private async Task RemoveOwnUploadAsync(Guid documentId, string containerId, string itemId)
    {
        using var budget = new CancellationTokenSource(OwnUploadCleanupBudget);
        try
        {
            var row = await RetrieveOrNullAsync(IntakeRunStore.DocumentEntity, documentId, [IntakeRunStore.DocumentItemId], budget.Token).ConfigureAwait(false);
            var named = row?.GetAttributeValue<string>(IntakeRunStore.DocumentItemId)?.Trim();
            if (row is not null && (string.IsNullOrEmpty(named) || string.Equals(named, itemId, StringComparison.OrdinalIgnoreCase)))
            {
                _logger.LogWarning("Submit: document {DocumentId}: the uploaded file {ItemId} stays", documentId, itemId);
                return;
            }

            await _files.DeleteFileAsync(containerId, itemId, budget.Token).ConfigureAwait(false);
            _logger.LogInformation("Submit: document {DocumentId}: the uploaded file {ItemId} was removed", documentId, itemId);
        }
        catch (Exception ex)
        {
            _logger.LogWarning("Submit: document {DocumentId}: the uploaded file {ItemId} may be left over ({ExceptionType})", documentId, itemId, ex.GetType().Name);
        }
    }

    /// <summary>
    /// Writes the level of the copy's source (<see cref="LevelOfCopyAsync"/>, or the answer of its <see cref="IntakeFileOrigin"/>) in the copy's create, with its own-narrowing record, so that it stays the document's
    /// own. Standard writes nothing; a Restricted document or email is never copied.
    /// </summary>
    internal static void TakeOverSourceLevel(CreateDocumentRequest create, int level)
    {
        ArgumentNullException.ThrowIfNull(create);
        if (level == InheritedAccessPermission.Standard)
        {
            return;
        }

        if (level != InheritedAccessPermission.Limited)
        {
            throw new ArgumentOutOfRangeException(nameof(level), level, "Only a Standard or Limited document is copied to a request.");
        }

        create.AccessPermission = level;
        create.AccessInheritanceRecord = AccessInheritance.OwnNarrowing(level).Serialize();
    }

    /// <summary>
    /// The access level a copy of an email's file starts with: the email's, or the stricter of that and the attachment document's when the file
    /// is copied from one. A request has no level itself, so the copies carry the email's. Restricted when either is, or is not known; an
    /// email that cannot be read throws, and nothing is copied.
    /// </summary>
    private async Task<int> LevelOfCopyAsync(Guid communicationId, Guid? sourceDocumentId, CancellationToken ct)
    {
        var email = await _entities.RetrieveAsync(CommunicationEntity, communicationId, [InheritedAccessPermission.Column], ct).ConfigureAwait(false);
        return InheritedAccessPermission.MostRestrictive(
            [
                sourceDocumentId is { } document
                    ? await SourceDocumentAccessPermission.ReadAsync(_entities, document, _logger, ct).ConfigureAwait(false)
                    : InheritedAccessPermission.Standard,
                email.GetAttributeValue<OptionSetValue>(InheritedAccessPermission.Column)?.Value,
            ]) ?? InheritedAccessPermission.Restricted;
    }

    private async Task<Entity?> RetrieveOrNullAsync(string entity, Guid id, string[] columns, CancellationToken ct)
    {
        try
        {
            return await _entities.RetrieveAsync(entity, id, columns, ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (RecordContainerResolver.IsRecordNotFoundInChain(ex))
        {
            return null;
        }
    }

    /// <summary>The request number Dataverse assigned (null when none yet), for the success message. A fault is null: the number is a courtesy.</summary>
    public virtual async Task<string?> ReadRequestNumberAsync(Guid requestId, CancellationToken ct)
    {
        try
        {
            var row = await _entities.RetrieveAsync(RequestEntity, requestId, [RequestNumberColumn], ct).ConfigureAwait(false);
            return row.GetAttributeValue<string>(RequestNumberColumn)?.Trim();
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            _logger.LogInformation("Submit: request {RequestId}: the request number could not be read ({ExceptionType})", requestId, ex.GetType().Name);
            return null;
        }
    }
}
