using Microsoft.Extensions.Options;
using Microsoft.Xrm.Sdk;
using Spaarke.Core.Auth;
using Spaarke.Dataverse;
using Sprk.Bff.Api.Api.Filters;
using Sprk.Bff.Api.Api.Intake;
using Sprk.Bff.Api.Configuration;
using Sprk.Bff.Api.Infrastructure.Auth;
using Sprk.Bff.Api.Infrastructure.Authentication;
using Sprk.Bff.Api.Infrastructure.Dataverse;
using Sprk.Bff.Api.Infrastructure.Exceptions;
using Sprk.Bff.Api.Infrastructure.ExternalAccess;
using Sprk.Bff.Api.Infrastructure.Graph;
using Sprk.Bff.Api.Services.Dataverse;

namespace Sprk.Bff.Api.Services.Intake;

/// <summary>
/// "Accept" of a "Submit as request" suggestion (spaarke-intake-pipeline-r1 task 041, FR-18): the signed-in person turns the email and its
/// stored attachments into one Console-channel request and one run. The person answers the sender themselves (owner, 2026-12-27): Spaarke
/// sends no email, and the request names no requester.
/// </summary>
/// <remarks>
/// <para><b>Asked before anything is written</b>, each time: the Console door is on; the person may create a request and a document; the person
/// may read every attachment document; the email came to ordinary mailboxes only; the email and each document are filed under ordinary records
/// (<see cref="IntakeMailboxStep.MayBeAcceptedAsync"/>, asked again before each file is copied); the suggestion is still open. A no is 403 or
/// 409, an answer that cannot be told is 503.</para>
/// <para><b>One request per email.</b> It has the id the email door would give it. A request that exists wins over the state of the
/// suggestion. With a run: "already submitted", except for the person whose attempt made the run, who gets the same answer again. Without one:
/// any person who passes every question may finish it; its owner stays. A run that was made and never sent is sent by its person's next
/// attempt; when that attempt is refused, the run is held, so that an administrator can re-drive it. Once the request has ended without any
/// work on it, the suggestion can be dismissed.</para>
/// <para><b>The record.</b> One Applied row with a fixed id, written after the run exists, by the person the run names. Its owner is decided
/// before anything is created. When the write fails the suggestion stays open: the same person's next attempt writes it, and so does another
/// person's attempt once the run is under way, in the name of the person the run names.</para>
/// <para><b>ADR-015.</b> Logs and rows hold ids and codes. A refusal names no file, record or reason.</para>
/// <para>§11: <i>Existing</i> - <c>CommunicationProposalApplyService</c> applies a field value to a record; <see cref="IntakeRequestSubmitService"/>
/// writes a request and trusts its caller to have asked. <i>Extension</i> - the submit service is extended with the accepting person
/// (<see cref="IntakeMailDoor.Accept"/>), but the questions need the caller's request, which a job has not. <i>Cost of doing nothing</i> - the
/// suggestion can be shown and dismissed, never accepted (FR-18).</para>
/// </remarks>
public class SubmitAsRequestAccept
{
    /// <summary>The email's request exists. Nothing was changed.</summary>
    public const string AlreadySubmittedCode = "INTAKE_ALREADY_SUBMITTED";

    /// <summary>The email's request ended before its run was made: the suggestion can be dismissed.</summary>
    public const string RequestEndedCode = "INTAKE_REQUEST_ENDED";

    /// <summary>The email, or an attachment of it, may not become an ordinary request as it is now.</summary>
    public const string EmailRefusedCode = "INTAKE_EMAIL_REFUSED";

    /// <summary>The attachments are not all stored, their files cannot be used, or there are more than <see cref="IntakeMailboxStep.MaxFiles"/>.</summary>
    public const string FilesRefusedCode = "INTAKE_EMAIL_FILES_REFUSED";

    /// <summary>The body carries a value: there is nothing to override.</summary>
    public const string OverrideRefusedCode = "OVERRIDE_NOT_SUPPORTED";

    /// <summary>The request and its run exist, but the record of the decision was not written: the same person tries again.</summary>
    public const string AuditFailedCode = "AUDIT_WRITE_FAILED";

    internal const string CreateRequestPrivilege = "prvCreatesprk_ServiceRequest";
    internal const string CreateDocumentPrivilege = CommunicationRecordAuthorizationFilter.CreateDocumentPrivilege;

    internal const string AuditRowName = "Accepted: submit as request";

    private const string ReviewLogEntity = "sprk_emailreviewlog";
    private const string HasAttachments = "sprk_hasattachments";
    private const int ActionApplied = 100000005;
    private const int ActorTypeHuman = 100000001;
    private const string Surface = "intake-accept-email";

    internal static readonly string[] DocumentColumns =
        ["statecode", "sprk_filename", "sprk_documentname", "sprk_mimetype", "sprk_graphdriveid", "sprk_graphitemid"];

    private readonly IHttpContextAccessor _http;
    private readonly IOptionsMonitor<IntakePipelineOptions> _options;
    private readonly IAuthorizationService _authorization;
    private readonly CallerRecordAccessProbe _privileges;
    private readonly IGenericEntityService _entities;
    private readonly IRecordOwnershipResolver _ownership;
    private readonly IntakeRequestSubmitService _submit;
    private readonly IntakeMailboxStep _mail;
    private readonly RecordContainerResolver _pointers;
    private readonly ISpeFileOperations _files;
    private readonly ILogger<SubmitAsRequestAccept> _logger;

    public SubmitAsRequestAccept(
        IHttpContextAccessor http,
        IOptionsMonitor<IntakePipelineOptions> options,
        IAuthorizationService authorization,
        CallerRecordAccessProbe privileges,
        IGenericEntityService entities,
        IRecordOwnershipResolver ownership,
        IntakeRequestSubmitService submit,
        IntakeMailboxStep mail,
        RecordContainerResolver pointers,
        ISpeFileOperations files,
        ILogger<SubmitAsRequestAccept> logger)
    {
        _http = http ?? throw new ArgumentNullException(nameof(http));
        _options = options ?? throw new ArgumentNullException(nameof(options));
        _authorization = authorization ?? throw new ArgumentNullException(nameof(authorization));
        _privileges = privileges ?? throw new ArgumentNullException(nameof(privileges));
        _entities = entities ?? throw new ArgumentNullException(nameof(entities));
        _ownership = ownership ?? throw new ArgumentNullException(nameof(ownership));
        _submit = submit ?? throw new ArgumentNullException(nameof(submit));
        _mail = mail ?? throw new ArgumentNullException(nameof(mail));
        _pointers = pointers ?? throw new ArgumentNullException(nameof(pointers));
        _files = files ?? throw new ArgumentNullException(nameof(files));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
    }

    /// <summary>Whether a review-log row is this kind of suggestion.</summary>
    public static bool IsSubmitAsRequest(string? targetEntity, string? targetField) =>
        string.Equals(targetEntity, SubmitAsRequest.TargetEntity, StringComparison.Ordinal)
        && string.Equals(targetField, SubmitAsRequest.TargetField, StringComparison.Ordinal);

    /// <summary>The fixed id of the email's one Applied row.</summary>
    public static Guid AuditRowIdFor(Guid communicationId) => IntakeRunStore.NameGuid($"submit-as-request|applied|{communicationId:N}");

    /// <summary>Turns the email into a request and a run, as the person of the current HTTP request.</summary>
    /// <param name="communicationId">The email of the suggestion. The route's filter has asked that the person may see it.</param>
    /// <param name="hasOverride">Whether the body carried a value.</param>
    /// <param name="systemUserId">The person's systemuser, resolved by the server.</param>
    /// <param name="ensureStillOpenAsync">Throws the 409 of a suggestion that is no longer open.</param>
    /// <exception cref="SdapProblemException">Every refusal.</exception>
    public virtual async Task<(Guid RequestId, Guid AuditRowId)> AcceptAsync(
        Guid communicationId, bool hasOverride, Guid systemUserId, Func<CancellationToken, Task> ensureStillOpenAsync, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(ensureStillOpenAsync);
        if (hasOverride)
        {
            throw Refuse(communicationId, OverrideRefusedCode, "Value Not Supported", "This suggestion takes no value.", StatusCodes.Status422UnprocessableEntity);
        }

        if (!_options.CurrentValue.IsDoorEnabled(IntakeSubmitEndpoints.DoorName))
        {
            throw Refuse(communicationId, IntakeSubmitEndpoints.DisabledCode, "Service Unavailable",
                "Submitting requests is turned off. Nothing was submitted.", StatusCodes.Status503ServiceUnavailable);
        }

        var state = await AnswerAsync(communicationId, "the request", () => ReadStateAsync(communicationId, ct), ct).ConfigureAwait(false);
        if (state.Request is { } existing)
        {
            if (existing.Channel != IntakeChannels.Console)
            {
                throw AlreadySubmitted(communicationId);
            }

            if (state.HasEndedUnworked)
            {
                throw Refuse(communicationId, RequestEndedCode, "Request Ended",
                    "The request of this email has ended. Dismiss the suggestion.", StatusCodes.Status409Conflict);
            }

            if (state.Run is { } run && run.InitiatedBy != systemUserId)
            {
                if (run.IsUnderWay)
                {
                    await RecordForInitiatorAsync(communicationId, existing.RequestId, run.InitiatedBy, ct).ConfigureAwait(false);
                }

                throw AlreadySubmitted(communicationId);
            }

            if (state.Run is not null && (state.Run.IsUnderWay || existing.IsEnded))
            {
                // This person's own run: only the record of it can be missing.
                var ownRowOwner = await ResolveAuditOwnerAsync(communicationId, systemUserId, ct).ConfigureAwait(false);
                return (existing.RequestId, await WriteAppliedRowAsync(communicationId, existing.RequestId, systemUserId, ownRowOwner).ConfigureAwait(false));
            }
        }
        else
        {
            await EnsureOpenAsync(communicationId, ensureStillOpenAsync, ct).ConfigureAwait(false);
        }

        try
        {
            return await SubmitAsync(communicationId, systemUserId, state, ensureStillOpenAsync, ct).ConfigureAwait(false);
        }
        catch (SdapProblemException refusal) when (state.Run is not null && refusal.StatusCode < StatusCodes.Status500InternalServerError)
        {
            // This person's run was made and never sent, and now it may not be. Left as it is, nobody could re-drive it.
            var requestId = IntakeRequestSubmitService.MailRequestIdFor(communicationId);
            if (!await _submit.HoldRefusedRunAsync(requestId, IntakeMailboxStep.PassFor(communicationId)).ConfigureAwait(false))
            {
                throw Unavailable(communicationId, "the hold of the run", null);
            }

            throw;
        }
    }

    /// <summary>Every question, then the submit and its record.</summary>
    private async Task<(Guid RequestId, Guid AuditRowId)> SubmitAsync(
        Guid communicationId, Guid systemUserId, State state, Func<CancellationToken, Task> ensureStillOpenAsync, CancellationToken ct)
    {
        var (http, person, token) = Caller(communicationId);
        await EnsureMayCreateAsync(communicationId, token, ct).ConfigureAwait(false);
        var documents = await ReadDocumentsAsync(communicationId, ct).ConfigureAwait(false);
        await EnsureMayReadAsync(communicationId, http, person, token, documents, ct).ConfigureAwait(false);
        if (!await AnswerAsync(communicationId, "the mailboxes", () => SubmitAsRequest.CameToOrdinaryMailboxesOnlyAsync(_entities, communicationId, ct), ct).ConfigureAwait(false)
            || !await AnswerAsync(communicationId, "the filing", () => _mail.MayBeAcceptedAsync(communicationId, documents, ct), ct).ConfigureAwait(false))
        {
            throw EmailRefused(communicationId);
        }

        var rowOwner = await ResolveAuditOwnerAsync(communicationId, systemUserId, ct).ConfigureAwait(false);
        var files = state.Run is not null ? [] : await ReadFilesAsync(communicationId, documents, ct).ConfigureAwait(false);
        if (state.Request is null)
        {
            await EnsureOpenAsync(communicationId, ensureStillOpenAsync, ct).ConfigureAwait(false);
        }

        var result = await AnswerAsync(communicationId, "the submit", () => _submit.SubmitMailAsync(
            new IntakeMailSubmission(
                IntakeMailboxStep.PassFor(communicationId), new IntakeMailDoor.Accept(person, systemUserId), communicationId,
                RequestType: null, ReplyToRequestId: null, files,
                (file, asked) => _mail.MayBeAcceptedAsync(communicationId, file is null ? documents : [Guid.ParseExact(file.Key, "N")], asked)), ct), ct).ConfigureAwait(false);

        await EnsureOwnRunAsync(communicationId, systemUserId, result, ct).ConfigureAwait(false);
        var auditRowId = await WriteAppliedRowAsync(communicationId, result.RequestId, systemUserId, rowOwner).ConfigureAwait(false);
        _logger.LogInformation("Accept: {CommunicationId} became request {RequestId}, run {RunId}", communicationId, result.RequestId, result.RunId);
        return (result.RequestId, auditRowId);
    }

    /// <summary>
    /// Refuses the dismissal of a suggestion whose email has a request: 409 "already submitted". A request that ended before its run did
    /// anything no longer stands in the way.
    /// </summary>
    public virtual async Task EnsureMayDismissAsync(Guid communicationId, CancellationToken ct)
    {
        var state = await AnswerAsync(communicationId, "the request", () => ReadStateAsync(communicationId, ct), ct).ConfigureAwait(false);
        if (state.Request is not null && !state.HasEndedUnworked)
        {
            throw AlreadySubmitted(communicationId);
        }
    }

    /// <summary>The email's request and run as they are now.</summary>
    private sealed record State(IntakeRequestSnapshot? Request, IntakeAcceptedRun? Run)
    {
        /// <summary>The request has ended, and no run of the email was ever sent.</summary>
        public bool HasEndedUnworked => Request is { IsEnded: true } && Run is null or { WasNeverSent: true };
    }

    private async Task<State> ReadStateAsync(Guid communicationId, CancellationToken ct)
    {
        var requestId = IntakeRequestSubmitService.MailRequestIdFor(communicationId);
        if (await _submit.FindRequestAsync(requestId, ct).ConfigureAwait(false) is not { } request)
        {
            return new State(null, null);
        }

        return new State(request, await _submit.FindAcceptedRunAsync(requestId, IntakeMailboxStep.PassFor(communicationId), ct).ConfigureAwait(false));
    }

    private (HttpContext Http, IntakeSubmitCaller Person, string Token) Caller(Guid communicationId)
    {
        if (_http.HttpContext is { } http
            && CallerResolution.ResolveObjectId(http.User) is { Length: > 0 } objectId
            && TenantResolution.ResolveTenantId(http.User) is { Length: > 0 } tenantId
            && TokenHelper.ExtractBearerTokenOrNull(http) is { Length: > 0 } token)
        {
            return (http, new IntakeSubmitCaller(objectId, tenantId), token);
        }

        throw Forbidden(communicationId);
    }

    private async Task EnsureMayCreateAsync(Guid communicationId, string token, CancellationToken ct)
    {
        switch (await AnswerAsync(communicationId, "a privilege", () => AskMayCreateAsync(_privileges, token, ct), ct).ConfigureAwait(false))
        {
            case CallerPrivilegeAnswer.Held:
                break;
            case CallerPrivilegeAnswer.NotHeld:
                throw Forbidden(communicationId);
            default:
                throw Unavailable(communicationId, "a privilege", null);
        }
    }

    /// <summary>Whether the person may create a request and a document: held only when both are; otherwise the first answer that is not.</summary>
    internal static async Task<CallerPrivilegeAnswer> AskMayCreateAsync(CallerRecordAccessProbe privileges, string token, CancellationToken ct)
    {
        foreach (var privilege in new[] { CreateRequestPrivilege, CreateDocumentPrivilege })
        {
            if (await privileges.CallerPrivilegeAnswerAsync(token, privilege, ct).ConfigureAwait(false) is var answer && answer != CallerPrivilegeAnswer.Held)
            {
                return answer;
            }
        }

        return CallerPrivilegeAnswer.Held;
    }

    /// <summary>The read decision is no answer: it could not be told.</summary>
    internal static bool IsNotTold(AuthorizationResult decision) =>
        decision.AnswerIncomplete || decision.ReasonCode == AuthorizationResult.SystemFailureReasonCode;

    /// <summary>The name of a stored document's file, or null when the row has none or is not active: its file is then not used.</summary>
    internal static string? UsableFileNameOf(Entity document)
    {
        var name = document.GetAttributeValue<string>("sprk_filename") is { } stored && !string.IsNullOrWhiteSpace(stored)
            ? stored
            : document.GetAttributeValue<string>("sprk_documentname");
        return string.IsNullOrWhiteSpace(name) || (document.GetAttributeValue<OptionSetValue>("statecode")?.Value ?? 0) != 0 ? null : name;
    }

    /// <summary>The documents of the email's attachments. None is a valid email, unless the email says that it brought attachments.</summary>
    private async Task<IReadOnlyList<Guid>> ReadDocumentsAsync(Guid communicationId, CancellationToken ct)
    {
        var documents = await AnswerAsync(communicationId, "the attachments", () => _mail.ReadAttachmentDocumentsAsync(communicationId, ct), ct).ConfigureAwait(false);
        if (documents is null || documents.Count > IntakeMailboxStep.MaxFiles
            || (documents.Count == 0
                && (await AnswerAsync(communicationId, "the email", () => _entities.RetrieveAsync(
                    IntakeMailboxStep.CommunicationEntity, communicationId, [HasAttachments], ct), ct).ConfigureAwait(false))
                    .GetAttributeValue<bool?>(HasAttachments) == true))
        {
            throw FilesRefused(communicationId);
        }

        return documents;
    }

    /// <summary>The person may read every document: the decision the download routes make. One that may not be read refuses them all.</summary>
    private async Task EnsureMayReadAsync(
        Guid communicationId, HttpContext http, IntakeSubmitCaller person, string token, IReadOnlyList<Guid> documents, CancellationToken ct)
    {
        if (documents.Count == 0)
        {
            return;
        }

        var decision = await AnswerAsync(communicationId, "the document read", () => InternalPlaneDocumentNarrowing.AuthorizeDocumentsAsync(
            http, _authorization, person.ObjectId, documents, "read", token, Surface, _logger, ct), ct).ConfigureAwait(false);
        if (decision.IsAllowed)
        {
            return;
        }

        throw IsNotTold(decision)
            ? Unavailable(communicationId, "the document read", null)
            : Forbidden(communicationId);
    }

    /// <summary>The files, read as the application after the person's own read was asked. The key of each is its document's id.</summary>
    private async Task<IReadOnlyList<IntakeMailFile>> ReadFilesAsync(Guid communicationId, IReadOnlyList<Guid> documents, CancellationToken ct)
    {
        var files = new List<IntakeMailFile>();
        foreach (var documentId in documents)
        {
            var row = await AnswerAsync(communicationId, "a document",
                () => _entities.RetrieveAsync(IntakeRunStore.DocumentEntity, documentId, DocumentColumns, ct), ct).ConfigureAwait(false);
            var drive = row.GetAttributeValue<string>("sprk_graphdriveid")?.Trim();
            var item = row.GetAttributeValue<string>("sprk_graphitemid")?.Trim();
            if (UsableFileNameOf(row) is not { } name)
            {
                throw FilesRefused(communicationId);
            }

            // The pointer rule of every app-only download, in the form that tells a fault from a refusal.
            switch (await AnswerAsync(communicationId, "a file's place", () => _pointers.VerifyDocumentPointerForDeleteAsync(documentId, drive, item, ct), ct).ConfigureAwait(false))
            {
                case DocumentPointerDeleteVerdict.Verified:
                    break;
                case DocumentPointerDeleteVerdict.Fault:
                    throw Unavailable(communicationId, "a file's place", null);
                default:
                    throw FilesRefused(communicationId);
            }

            var content = await AnswerAsync(communicationId, "a file", async () =>
            {
                await using var stream = await _files.DownloadFileAsync(drive!, item!, ct).ConfigureAwait(false);
                if (stream is null)
                {
                    return null;
                }

                using var copy = new MemoryStream();
                await stream.CopyToAsync(copy, ct).ConfigureAwait(false);
                return copy.ToArray();
            }, ct).ConfigureAwait(false) ?? throw FilesRefused(communicationId);
            if (content.Length > 0)
            {
                files.Add(new IntakeMailFile(documentId.ToString("N"), new IntakeSubmitFile(name, content, row.GetAttributeValue<string>("sprk_mimetype")), documentId));
            }
        }

        return files;
    }

    private async Task EnsureOpenAsync(Guid communicationId, Func<CancellationToken, Task> ensureStillOpenAsync, CancellationToken ct)
    {
        try
        {
            await ensureStillOpenAsync(ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not SdapProblemException && (ex is not OperationCanceledException || !ct.IsCancellationRequested))
        {
            throw Unavailable(communicationId, "the suggestion", ex);
        }
    }

    /// <summary>The submit's answer as this person's: the run exists and names them.</summary>
    private async Task EnsureOwnRunAsync(Guid communicationId, Guid systemUserId, IntakeSubmitResult result, CancellationToken ct)
    {
        if (result.Outcome != IntakeSubmitOutcome.Accepted)
        {
            // The request can exist, with a part of the files on it: whoever looks into it needs its id.
            _logger.LogWarning("Accept: {CommunicationId} not submitted for request {RequestId} ({Outcome}, {ReasonCode})",
                communicationId, result.RequestId, result.Outcome, result.RefusalCode);
        }

        switch (result.Outcome)
        {
            case IntakeSubmitOutcome.Accepted:
            case IntakeSubmitOutcome.Unavailable:
                break;
            case IntakeSubmitOutcome.KeyReused:
                throw AlreadySubmitted(communicationId);
            case IntakeSubmitOutcome.ContainerRefused when result.RefusalCode == IntakeRequestSubmitService.NoStorageCode:
                throw Refuse(communicationId, IntakeSubmitEndpoints.ContainerRefusedCode, "Unprocessable Entity",
                    "You cannot submit this email: no storage is set up for your business unit. Contact your administrator.", StatusCodes.Status422UnprocessableEntity);
            case IntakeSubmitOutcome.ContainerRefused:
                throw EmailRefused(communicationId);
            case IntakeSubmitOutcome.OwnerUnresolved when result.RefusalCode == RecordOwnerRefusal.ActingUserUnresolved:
                throw Forbidden(communicationId);
            case IntakeSubmitOutcome.OwnerUnresolved:
                throw Refuse(communicationId, IntakeSubmitEndpoints.OwnerUnresolvedCode, "Internal Server Error",
                    "The owning team could not be determined. Contact your administrator.", StatusCodes.Status500InternalServerError);
            default:
                throw Unavailable(communicationId, "the submit", null);
        }

        // Two people at once make one run. It names the one whose attempt created it.
        var state = await AnswerAsync(communicationId, "the run", () => ReadStateAsync(communicationId, ct), ct).ConfigureAwait(false);
        if (state.Run is { } run && run.InitiatedBy != systemUserId)
        {
            throw AlreadySubmitted(communicationId);
        }

        if (state.Run is null || result.Outcome != IntakeSubmitOutcome.Accepted)
        {
            throw Unavailable(communicationId, "the submit", null);
        }
    }

    /// <summary>Who will own the Applied row: the email's team. A refusal is a 409 and nothing is written.</summary>
    private async Task<RecordOwnerResolution> ResolveAuditOwnerAsync(Guid communicationId, Guid systemUserId, CancellationToken ct)
    {
        var owner = await AnswerAsync(communicationId, "the record's owner", () => _ownership.ResolveOwnerAsync(
            RecordOwnershipContext.ContentOf(IntakeMailboxStep.CommunicationEntity, communicationId) with { RequestedBy = RecordRequester.Of(systemUserId) }, ct), ct).ConfigureAwait(false);
        return owner.IsRefused
            ? throw Refuse(communicationId, owner.RefusalCode ?? RecordOwnerRefusal.NoOwnerSource, "Record owner unresolved",
                "Nothing was written: the owner of the decision's record could not be resolved.", StatusCodes.Status409Conflict)
            : owner;
    }

    /// <summary>
    /// Another person's run is under way, and the record of their decision may be missing: it is written in their name, so that the
    /// suggestion closes for everybody. It never changes the caller's answer: a failure is logged. Nothing is written for a run that names
    /// no person.
    /// </summary>
    private async Task RecordForInitiatorAsync(Guid communicationId, Guid requestId, Guid? initiatedBy, CancellationToken ct)
    {
        if (initiatedBy is not { } person || person == Guid.Empty
            || await IsWrittenAsync(AuditRowIdFor(communicationId)).ConfigureAwait(false))
        {
            return;
        }

        try
        {
            var user = await _entities.RetrieveAsync("systemuser", person, ["applicationid"], ct).ConfigureAwait(false);
            if (user.GetAttributeValue<Guid?>("applicationid") is not null)
            {
                return;
            }

            var owner = await ResolveAuditOwnerAsync(communicationId, person, ct).ConfigureAwait(false);
            await WriteAppliedRowAsync(communicationId, requestId, person, owner).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            _logger.LogWarning("Accept: {CommunicationId}: the decision for request {RequestId} was not recorded ({Failure})",
                communicationId, requestId, (ex as SdapProblemException)?.Code ?? ex.GetType().Name);
        }
    }

    /// <summary>The one Applied row. The run exists, so the caller's cancellation no longer counts; a row that is there already is this one.</summary>
    private async Task<Guid> WriteAppliedRowAsync(Guid communicationId, Guid requestId, Guid systemUserId, RecordOwnerResolution owner)
    {
        var id = AuditRowIdFor(communicationId);
        var row = new Entity(ReviewLogEntity, id)
        {
            ["sprk_name"] = AuditRowName,
            ["sprk_communication"] = new EntityReference(IntakeMailboxStep.CommunicationEntity, communicationId),
            ["sprk_actortype"] = new OptionSetValue(ActorTypeHuman),
            ["sprk_action"] = new OptionSetValue(ActionApplied),
            ["sprk_actor"] = systemUserId.ToString(),
            ["sprk_targetentity"] = SubmitAsRequest.TargetEntity,
            ["sprk_targetrecordid"] = requestId.ToString(),
            ["sprk_targetfield"] = SubmitAsRequest.TargetField,
        };
        owner.ApplyTo(row);
        try
        {
            await _entities.CreateAsync(row, CancellationToken.None).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            if (!await IsWrittenAsync(id).ConfigureAwait(false))
            {
                _logger.LogError("Accept: {CommunicationId} is request {RequestId}, but the record of the decision was not written ({ExceptionType})",
                    communicationId, requestId, ex.GetType().Name);
                throw new SdapProblemException(AuditFailedCode, "Audit Write Failed",
                    "The request was submitted, but the decision could not be recorded. Try again to complete it; no second request is made.",
                    StatusCodes.Status500InternalServerError);
            }
        }

        return id;
    }

    private async Task<bool> IsWrittenAsync(Guid rowId)
    {
        try
        {
            return await _entities.RetrieveAsync(ReviewLogEntity, rowId, ["sprk_action"], CancellationToken.None).ConfigureAwait(false) is not null;
        }
        catch (Exception)
        {
            return false; // not there, or not told: both are "not known to be written"
        }
    }

    /// <summary>One question. A fault is never an answer: it is 503, with its type in the log and nothing of it in the response.</summary>
    private async Task<T> AnswerAsync<T>(Guid communicationId, string question, Func<Task<T>> ask, CancellationToken ct)
    {
        try
        {
            return await ask().ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            throw Unavailable(communicationId, question, ex);
        }
    }

    private SdapProblemException AlreadySubmitted(Guid communicationId) => Refuse(communicationId, AlreadySubmittedCode, "Already Submitted",
        "This email has already been submitted as a request.", StatusCodes.Status409Conflict);

    private SdapProblemException EmailRefused(Guid communicationId) => Refuse(communicationId, EmailRefusedCode, "Email Not Accepted",
        "This email cannot be submitted as a request.", StatusCodes.Status409Conflict);

    private SdapProblemException FilesRefused(Guid communicationId) => Refuse(communicationId, FilesRefusedCode, "Attachments Not Accepted",
        $"The email's attachments cannot be submitted: every attachment must be stored, and there can be at most {IntakeMailboxStep.MaxFiles}.", StatusCodes.Status409Conflict);

    private SdapProblemException Forbidden(Guid communicationId) => Refuse(communicationId, IntakeSubmitEndpoints.ForbiddenCode, "Forbidden",
        "You cannot submit this email as a request.", StatusCodes.Status403Forbidden);

    private SdapProblemException Unavailable(Guid communicationId, string question, Exception? fault)
    {
        _logger.LogWarning("Accept: {CommunicationId}: {Question} could not be answered ({ExceptionType})", communicationId, question, fault?.GetType().Name ?? "no answer");
        return new SdapProblemException(IntakeSubmitEndpoints.UnavailableCode, "Service Unavailable",
            "This could not be completed right now. Try again.", StatusCodes.Status503ServiceUnavailable);
    }

    private SdapProblemException Refuse(Guid communicationId, string code, string title, string detail, int status)
    {
        _logger.LogInformation("Accept: {CommunicationId} refused ({Code})", communicationId, code);
        return new SdapProblemException(code, title, detail, status);
    }
}
