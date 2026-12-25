using Microsoft.Extensions.DependencyInjection;
using Sprk.Bff.Api.Infrastructure.ExternalAccess;

namespace Sprk.Bff.Api.Services.Communication;

/// <summary>
/// THE external document narrowing on the attachment refs of the impersonated thread reads
/// (<see cref="CommunicationThreadReadService"/>: the thread read and the by-regarding / filtered reads that share its message
/// pipeline), for a caller who is not an internal systemuser (messaging-communication-app-r4, unified-access-control-r2 access
/// gate F1). A <c>sprk_communicationattachment</c> link row carries the file's real name in <c>sprk_name</c> and is readable by
/// every reader of its message; its <c>sprk_document</c> may be hidden from that reader (own Restricted, FR-09 (c); a Restricted
/// parent; an internal-only email). An attachment ref whose document THE narrowing does not return as Visible is omitted, so
/// the name of a document the caller cannot open is never listed.
/// </summary>
/// <remarks>
/// <para><b>Why a type of its own</b> (K7, as <see cref="MessageAttachmentSourceRule"/>): the app-only narrowing seams have an
/// allow-list of consumers (<c>ExternalDocumentNarrowingGuardTests.AllowedSeamConsumers</c>), keyed on the OUTERMOST type. This
/// small type is the listed consumer, so <see cref="CommunicationThreadReadService"/> never holds the seam; and the read service
/// takes THIS type (not a service provider), so its constructor-shape guards (the seam tests' "no membership or grant seam")
/// still mean what they say. The request-scoped provider is held here only, to resolve the one seam per call: the seam is
/// registered by <c>AddExternalAccess</c>, and a host that does not compose it gets "nothing visible", never a startup or
/// resolution failure of the read service.</para>
/// <para><b>What decides.</b> The internal plane's narrowing seam (<see cref="InternalRouteDocumentNarrowing"/>: the documents
/// re-read BY ID under the BFF's app-only identity and decided by <see cref="ExternalDocumentNarrowing"/>), the same one the
/// internal plane's document routes and the Message pre-flight use. ONE call per read, over every distinct document id of the
/// page. It returns a hide decision only (a set of ids); no row data and no reason reaches the caller.</para>
/// <para><b>Fails closed</b>, as the internal plane's document routes do (<c>InternalPlaneDocumentNarrowing</c>: a fault hides
/// every document and the request still answers): a seam the host does not compose, a narrowing that throws, and an answer
/// that is <see cref="DocumentNarrowingResult.Faulted"/> all return the empty set (every ref is omitted, the messages are still
/// returned). The caller's own cancellation propagates.</para>
/// <para><b>Component Justification (CLAUDE.md §11).</b> (1) Existing — the narrowing seam and its decision are reused as they
/// are; <c>InternalPlaneDocumentNarrowing</c> applies the same seam to the document routes, but takes an <c>HttpContext</c>,
/// which the read service does not have. (2) Extension — the read service cannot hold the seam itself without becoming a K7
/// consumer as a whole (the reason <see cref="MessageAttachmentSourceRule"/> exists), so a small scoped type carries the one
/// call. (3) Cost of doing nothing — a flagged-external reader of a thread reads the file name of a Restricted attachment (or
/// of an internal-only email's attachment) whose document the narrowing hides from them.</para>
/// <para>ADR-015: logs counts and reason codes only, never ids or names.</para>
/// </remarks>
public sealed class ThreadAttachmentReadNarrowing
{
    private readonly IServiceProvider _services;
    private readonly ILogger<ThreadAttachmentReadNarrowing> _logger;

    public ThreadAttachmentReadNarrowing(IServiceProvider services, ILogger<ThreadAttachmentReadNarrowing> logger)
    {
        _services = services ?? throw new ArgumentNullException(nameof(services));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
    }

    /// <summary>
    /// The ids among <paramref name="documentIds"/> THE narrowing returns as Visible to a caller who is not an internal
    /// systemuser. <see cref="Guid.Empty"/> is never visible. Empty when nothing can be decided (see the remarks).
    /// </summary>
    /// <param name="documentIds">The attachment refs' document ids (one read's page).</param>
    /// <param name="ct">Cancellation token.</param>
    internal async Task<IReadOnlySet<Guid>> VisibleDocumentIdsAsync(IReadOnlyCollection<Guid> documentIds, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(documentIds);

        var ids = documentIds.Where(id => id != Guid.Empty).ToHashSet();
        if (ids.Count == 0)
            return ids;

        DocumentNarrowingResult narrowing;
        try
        {
            var narrow = _services.GetService<InternalRouteDocumentNarrowing>();
            if (narrow is null)
            {
                _logger.LogWarning(
                    "[THREAD-READ] The document narrowing is not composed; omitting {Count} attachment document(s) from a caller "
                    + "who is not an internal systemuser (fail closed)",
                    ids.Count);
                return new HashSet<Guid>();
            }

            narrowing = await narrow(ids, ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex,
                "[THREAD-READ] The document narrowing failed for {Count} attachment document(s); omitting all of them (fail closed)",
                ids.Count);
            return new HashSet<Guid>();
        }

        if (narrowing.Faulted)
        {
            _logger.LogWarning(
                "[THREAD-READ] The document narrowing could not read {Count} attachment document(s); omitting all of them (fail closed)",
                ids.Count);
            return new HashSet<Guid>();
        }

        var visible = ids.Where(narrowing.IsVisible).ToHashSet();
        if (visible.Count != ids.Count)
        {
            _logger.LogInformation(
                "[THREAD-READ] {Hidden} of {Count} attachment document(s) omitted for a caller who is not an internal systemuser ({Reasons})",
                ids.Count - visible.Count, ids.Count, narrowing.HiddenSummary(ids));
        }

        return visible;
    }
}
