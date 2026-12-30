using Microsoft.Extensions.Options;
using Spaarke.Core.Auth;
using Spaarke.Dataverse;
using Sprk.Bff.Api.Api.Ai;
using Sprk.Bff.Api.Api.Filters;
using Sprk.Bff.Api.Configuration;
using Sprk.Bff.Api.Infrastructure.Dataverse;
using Sprk.Bff.Api.Infrastructure.ExternalAccess;
using Sprk.Bff.Api.Infrastructure.Graph;
using Sprk.Bff.Api.Services.Dataverse;

namespace Sprk.Bff.Api.Services.Intake;

/// <summary>Whether a person may read a document.</summary>
public enum IntakeDocumentRead
{
    /// <summary>It could not be told. Never shown as a refusal.</summary>
    Unavailable = 0,

    /// <summary>The person may read it.</summary>
    Allowed,

    /// <summary>The one answer for a document that is refused, hidden or unknown.</summary>
    NotFound,
}

/// <summary>What <see cref="IntakeDocumentSubmit.SubmitAsync"/> did.</summary>
public enum IntakeDocumentSubmitOutcome
{
    /// <summary>A question could not be answered, or a step failed. The same card can be submitted again.</summary>
    Unavailable = 0,

    /// <summary>The request and its run exist (<see cref="IntakeDocumentSubmitResult.RequestId"/>).</summary>
    Submitted,

    /// <summary>The Copilot door is off.</summary>
    Disabled,

    /// <summary>Nobody is signed in, or the person may not create a request or a document.</summary>
    Forbidden,

    /// <summary>The request type cannot be asked for: only NDA review, or none.</summary>
    RequestTypeUnsupported,

    /// <summary>The document is refused, hidden or unknown.</summary>
    NotFound,

    /// <summary>The document cannot be submitted, as it is filed now.</summary>
    DocumentRefused,

    /// <summary>The chosen review cannot take a file of this type.</summary>
    NotReviewable,

    /// <summary>The document is not active, or its file has no name, cannot be used or is empty.</summary>
    FileRefused,

    /// <summary>The file is larger than <see cref="IntakeDocumentSubmit.MaxFileBytes"/>.</summary>
    FileTooLarge,

    /// <summary>The card was submitted before with another request type.</summary>
    KeyReused,

    /// <summary>The request has no usable storage.</summary>
    ContainerRefused,

    /// <summary>No owning team resolves for the person.</summary>
    OwnerUnresolved,
}

/// <summary>The outcome; the ids only with <see cref="IntakeDocumentSubmitOutcome.Submitted"/>.</summary>
/// <param name="Outcome">What was done.</param>
/// <param name="RequestId">The request.</param>
/// <param name="RunId">Its run.</param>
/// <param name="Created">False when an earlier submit of the same card made the request.</param>
public sealed record IntakeDocumentSubmitResult(IntakeDocumentSubmitOutcome Outcome, Guid? RequestId = null, Guid? RunId = null, bool Created = false);

/// <summary>
/// The Copilot door (spaarke-intake-pipeline-r1 task 044, FR-21): the signed-in person turns one document that is stored in Spaarke into one
/// Copilot-channel request and one run. The document itself is only read; its file is copied.
/// </summary>
/// <remarks>
/// <para><b>Everything is asked again when the person presses Submit</b>, and on every later submit of the same card until the run exists: the door
/// is on; the person may create a request and a document; the person may read the document; the document may be copied to an ordinary request
/// (<see cref="IntakeFilingQuestion"/>, asked again by <see cref="IntakeRequestSubmitService"/> before the create and right before the copy); its
/// file can be used and is not too large.</para>
/// <para><b>Once per card.</b> The request is named by the person, the card and the document (<see cref="KeyOf"/>): another document is another
/// request, another request type is <see cref="IntakeDocumentSubmitOutcome.KeyReused"/>.</para>
/// <para><b>ADR-015.</b> Logs hold ids and codes only.</para>
/// <para>§11: <i>Existing</i> - <see cref="SubmitAsRequestAccept"/> asks the same of an email and its attachments;
/// <see cref="IntakeRequestSubmitService"/> writes the request and trusts its caller to have asked. <i>Extension</i> - the accept is built around
/// the email, its suggestion and the record of the decision, and none of them exists here; what both ask is shared. <i>Cost of doing nothing</i>
/// - a stored document cannot be submitted from Copilot (FR-21).</para>
/// </remarks>
public class IntakeDocumentSubmit
{
    /// <summary>The door's name in <see cref="IntakePipelineOptions.Doors"/>.</summary>
    public const string DoorName = "Copilot";

    /// <summary>The largest file that is submitted: the limit of an upload in the Console.</summary>
    internal const long MaxFileBytes = ChatDocumentEndpoints.MaxFileSizeBytes;

    internal static readonly IntakeRunPass Pass = new(DoorName, "copilot", "copilot-enqueued");

    private const string Surface = "intake-submit-document";

    private readonly IOptionsMonitor<IntakePipelineOptions> _options;
    private readonly IAuthorizationService _authorization;
    private readonly CallerRecordAccessProbe _privileges;
    private readonly IGenericEntityService _entities;
    private readonly IntakeFilingQuestion _filing;
    private readonly IntakeRequestSubmitService _submit;
    private readonly RecordContainerResolver _pointers;
    private readonly ISpeFileOperations _files;
    private readonly ILogger<IntakeDocumentSubmit> _logger;

    public IntakeDocumentSubmit(
        IOptionsMonitor<IntakePipelineOptions> options,
        IAuthorizationService authorization,
        CallerRecordAccessProbe privileges,
        IGenericEntityService entities,
        IntakeFilingQuestion filing,
        IntakeRequestSubmitService submit,
        RecordContainerResolver pointers,
        ISpeFileOperations files,
        ILogger<IntakeDocumentSubmit> logger)
    {
        _options = options ?? throw new ArgumentNullException(nameof(options));
        _authorization = authorization ?? throw new ArgumentNullException(nameof(authorization));
        _privileges = privileges ?? throw new ArgumentNullException(nameof(privileges));
        _entities = entities ?? throw new ArgumentNullException(nameof(entities));
        _filing = filing ?? throw new ArgumentNullException(nameof(filing));
        _submit = submit ?? throw new ArgumentNullException(nameof(submit));
        _pointers = pointers ?? throw new ArgumentNullException(nameof(pointers));
        _files = files ?? throw new ArgumentNullException(nameof(files));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
    }

    /// <summary>Whether the door is on.</summary>
    public virtual bool IsOn => _options.CurrentValue.IsDoorEnabled(DoorName);

    /// <summary>The idempotency key of one card and one document (<see cref="IntakeRequestSubmitService.RequestIdFor"/> adds the person).</summary>
    internal static string KeyOf(Guid cardKey, Guid documentId) => $"copilot|{cardKey:D}|{documentId:D}";

    /// <summary>Whether the person may read the document, as the submit asks it.</summary>
    /// <param name="http">The person's request.</param>
    /// <param name="person">The signed-in person.</param>
    /// <param name="token">Their bearer token.</param>
    /// <param name="documentId">The document.</param>
    /// <param name="ct">Cancellation token.</param>
    public virtual async Task<IntakeDocumentRead> MayReadAsync(
        HttpContext http, IntakeSubmitCaller person, string? token, Guid documentId, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(http);
        ArgumentNullException.ThrowIfNull(person);
        if (documentId == Guid.Empty || !IsSignedIn(person, token))
        {
            return IntakeDocumentRead.NotFound;
        }

        try
        {
            var decision = await InternalPlaneDocumentNarrowing.AuthorizeDocumentsAsync(
                http, _authorization, person.ObjectId, [documentId], "read", token, Surface, _logger, ct).ConfigureAwait(false);
            return decision.IsAllowed ? IntakeDocumentRead.Allowed
                : SubmitAsRequestAccept.IsNotTold(decision) ? IntakeDocumentRead.Unavailable
                : IntakeDocumentRead.NotFound;
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            _logger.LogWarning("Copilot submit: document {DocumentId}: the read could not be asked ({ExceptionType})", documentId, ex.GetType().Name);
            return IntakeDocumentRead.Unavailable;
        }
    }

    /// <summary>Submits the document as a request of the person. Never throws except for the caller's cancellation and an empty card key.</summary>
    /// <param name="http">The person's request.</param>
    /// <param name="person">The signed-in person.</param>
    /// <param name="token">Their bearer token.</param>
    /// <param name="documentId">The stored document.</param>
    /// <param name="requestType">The <c>sprk_requesttype</c> option, or null to let the run classify.</param>
    /// <param name="cardKey">The key of the card: the same key names the same request.</param>
    /// <param name="ct">Cancellation token.</param>
    public virtual async Task<IntakeDocumentSubmitResult> SubmitAsync(
        HttpContext http, IntakeSubmitCaller person, string? token, Guid documentId, int? requestType, Guid cardKey, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(http);
        ArgumentNullException.ThrowIfNull(person);
        if (cardKey == Guid.Empty)
        {
            throw new ArgumentException("A card key is required.", nameof(cardKey));
        }

        IntakeDocumentSubmitResult result;
        try
        {
            result = await AskAndSubmitAsync(http, person, token, documentId, requestType, cardKey, ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            // A fault is never an answer. Ids and the exception type only (ADR-015).
            _logger.LogWarning("Copilot submit: document {DocumentId}: a question could not be answered ({ExceptionType})", documentId, ex.GetType().Name);
            return new IntakeDocumentSubmitResult(IntakeDocumentSubmitOutcome.Unavailable);
        }

        _logger.LogInformation("Copilot submit: document {DocumentId}: {Outcome}, request {RequestId}, run {RunId}",
            documentId, result.Outcome, result.RequestId, result.RunId);
        return result;
    }

    private async Task<IntakeDocumentSubmitResult> AskAndSubmitAsync(
        HttpContext http, IntakeSubmitCaller person, string? token, Guid documentId, int? requestType, Guid cardKey, CancellationToken ct)
    {
        static IntakeDocumentSubmitResult Refused(IntakeDocumentSubmitOutcome outcome) => new(outcome);

        if (!IsOn)
        {
            return Refused(IntakeDocumentSubmitOutcome.Disabled);
        }

        if (!IsSignedIn(person, token))
        {
            return Refused(IntakeDocumentSubmitOutcome.Forbidden);
        }

        if (requestType is { } type && type != FrontDoorIntake.NdaRequestType)
        {
            return Refused(IntakeDocumentSubmitOutcome.RequestTypeUnsupported);
        }

        // The person's own submit of this card, when its run exists.
        var key = KeyOf(cardKey, documentId);
        var sourceKey = documentId.ToString("D");
        if (await _submit.RepeatAsync(Pass, IntakeChannels.Copilot, person, key, sourceKey, requestType, http.TraceIdentifier, ct).ConfigureAwait(false) is { } repeat)
        {
            return ResultOf(repeat);
        }

        switch (await SubmitAsRequestAccept.AskMayCreateAsync(_privileges, token!, ct).ConfigureAwait(false))
        {
            case CallerPrivilegeAnswer.Held:
                break;
            case CallerPrivilegeAnswer.NotHeld:
                return Refused(IntakeDocumentSubmitOutcome.Forbidden);
            default:
                return Refused(IntakeDocumentSubmitOutcome.Unavailable);
        }

        switch (await MayReadAsync(http, person, token, documentId, ct).ConfigureAwait(false))
        {
            case IntakeDocumentRead.Allowed:
                break;
            case IntakeDocumentRead.NotFound:
                return Refused(IntakeDocumentSubmitOutcome.NotFound);
            default:
                return Refused(IntakeDocumentSubmitOutcome.Unavailable);
        }

        var filed = await _filing.AskDocumentAsync(documentId, ct).ConfigureAwait(false);
        if (filed is IntakeFilingAnswer.No or IntakeFilingAnswer.Yes { Level: not InheritedAccessPermission.Standard })
        {
            await _submit.MakeNameNeutralAsync(person, key, requestType, ct).ConfigureAwait(false);
        }

        switch (filed)
        {
            case IntakeFilingAnswer.Yes:
                break;
            case IntakeFilingAnswer.No:
                return Refused(IntakeDocumentSubmitOutcome.DocumentRefused);
            default:
                return Refused(IntakeDocumentSubmitOutcome.Unavailable);
        }

        var (file, refusal) = await ReadFileAsync(documentId, requestType, ct).ConfigureAwait(false);
        if (file is null)
        {
            return Refused(refusal);
        }

        return ResultOf(await _submit.SubmitAsync(
            new IntakeSubmission(
                Pass, IntakeChannels.Copilot, person, key, sourceKey, requestType, file,
                new IntakeFileOrigin.StoredDocument(documentId, asked => _filing.AskDocumentAsync(documentId, asked))),
            http.TraceIdentifier, ct).ConfigureAwait(false));
    }

    /// <summary>The document's file, read as the application after the person's own read was asked; or why it is not used.</summary>
    private async Task<(IntakeSubmitFile? File, IntakeDocumentSubmitOutcome Refusal)> ReadFileAsync(Guid documentId, int? requestType, CancellationToken ct)
    {
        var row = await _entities.RetrieveAsync(IntakeRunStore.DocumentEntity, documentId, SubmitAsRequestAccept.DocumentColumns, ct).ConfigureAwait(false);
        if (SubmitAsRequestAccept.UsableFileNameOf(row) is not { } name)
        {
            return (null, IntakeDocumentSubmitOutcome.FileRefused);
        }

        if (!IntakeSubjectClassifier.IsReviewableFileName(IntakeSubjectClassifier.RequestTypeToken(requestType), name))
        {
            return (null, IntakeDocumentSubmitOutcome.NotReviewable);
        }

        // The pointer rule of every app-only download, in the form that tells a fault from a refusal.
        var drive = row.GetAttributeValue<string>("sprk_graphdriveid")?.Trim();
        var item = row.GetAttributeValue<string>("sprk_graphitemid")?.Trim();
        switch (await _pointers.VerifyDocumentPointerForDeleteAsync(documentId, drive, item, ct).ConfigureAwait(false))
        {
            case DocumentPointerDeleteVerdict.Verified:
                break;
            case DocumentPointerDeleteVerdict.Fault:
                return (null, IntakeDocumentSubmitOutcome.Unavailable);
            default:
                return (null, IntakeDocumentSubmitOutcome.FileRefused);
        }

        // The stored size first, so that a file that is too large is never read; then the bytes are counted, because the file can change.
        if (await _files.GetFileMetadataUncachedAsync(drive!, item!, ct).ConfigureAwait(false) is not { } stored)
        {
            return (null, IntakeDocumentSubmitOutcome.FileRefused);
        }

        if (stored.Size > MaxFileBytes)
        {
            return (null, IntakeDocumentSubmitOutcome.FileTooLarge);
        }

        await using var stream = await _files.DownloadFileAsync(drive!, item!, ct).ConfigureAwait(false);
        if (stream is null)
        {
            return (null, IntakeDocumentSubmitOutcome.FileRefused);
        }

        if (await ReadAtMostAsync(stream, MaxFileBytes, ct).ConfigureAwait(false) is not { } content)
        {
            return (null, IntakeDocumentSubmitOutcome.FileTooLarge);
        }

        return content.Length == 0
            ? (null, IntakeDocumentSubmitOutcome.FileRefused)
            : (new IntakeSubmitFile(name, content, row.GetAttributeValue<string>("sprk_mimetype")), default);
    }

    /// <summary>The whole stream, or null as soon as it holds more than <paramref name="limit"/> bytes.</summary>
    private static async Task<byte[]?> ReadAtMostAsync(Stream stream, long limit, CancellationToken ct)
    {
        using var copy = new MemoryStream();
        var buffer = new byte[81920];
        int read;
        while ((read = await stream.ReadAsync(buffer, ct).ConfigureAwait(false)) > 0)
        {
            if (copy.Length + read > limit)
            {
                return null;
            }

            copy.Write(buffer, 0, read);
        }

        return copy.ToArray();
    }

    private static bool IsSignedIn(IntakeSubmitCaller person, string? token) =>
        !string.IsNullOrWhiteSpace(person.ObjectId) && !string.IsNullOrWhiteSpace(person.TenantId) && !string.IsNullOrWhiteSpace(token);

    private static IntakeDocumentSubmitResult ResultOf(IntakeSubmitResult submitted) => submitted.Outcome switch
    {
        IntakeSubmitOutcome.Accepted => new(IntakeDocumentSubmitOutcome.Submitted, submitted.RequestId, submitted.RunId, submitted.Created),
        IntakeSubmitOutcome.KeyReused => new(IntakeDocumentSubmitOutcome.KeyReused),
        IntakeSubmitOutcome.SourceRefused => new(IntakeDocumentSubmitOutcome.DocumentRefused),
        IntakeSubmitOutcome.NotReviewable => new(IntakeDocumentSubmitOutcome.NotReviewable),
        IntakeSubmitOutcome.ContainerRefused => new(IntakeDocumentSubmitOutcome.ContainerRefused),
        IntakeSubmitOutcome.OwnerUnresolved when submitted.RefusalCode == RecordOwnerRefusal.ActingUserUnresolved => new(IntakeDocumentSubmitOutcome.Forbidden),
        IntakeSubmitOutcome.OwnerUnresolved => new(IntakeDocumentSubmitOutcome.OwnerUnresolved),
        _ => new(IntakeDocumentSubmitOutcome.Unavailable),
    };
}
