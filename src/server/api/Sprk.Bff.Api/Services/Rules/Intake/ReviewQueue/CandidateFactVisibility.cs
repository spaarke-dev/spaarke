using Sprk.Bff.Api.Services.Ai;
using Sprk.Bff.Api.Services.Communication;
using Sprk.Bff.Api.Services.Rules.Intake.Gate;

namespace Sprk.Bff.Api.Services.Rules.Intake.ReviewQueue;

/// <summary>The kinds of source part a fact can be read from and a caller's read of it can be checked.</summary>
internal enum CandidateSourcePartKind
{
    /// <summary>The email itself: a <c>sprk_communication</c> row.</summary>
    Email,

    /// <summary>A document, an attachment's included: a <c>sprk_document</c> row.</summary>
    Document,
}

/// <summary>
/// The part of a source a fact was read from, as <see cref="GroundingSpan.SourceRef"/> writes it: <c>email:{sprk_communicationid}</c> or
/// <c>document:{sprk_documentid}</c>. A channel that grounds a fact writes this form (<see cref="ToRef"/>); any other value names no part whose
/// read can be checked.
/// </summary>
internal readonly record struct CandidateSourcePart(CandidateSourcePartKind Kind, Guid Id)
{
    private const string EmailPrefix = "email:";
    private const string DocumentPrefix = "document:";

    internal static CandidateSourcePart Email(Guid communicationId) => new(CandidateSourcePartKind.Email, communicationId);

    internal static CandidateSourcePart Document(Guid documentId) => new(CandidateSourcePartKind.Document, documentId);

    /// <summary>The reference a grounding span carries.</summary>
    internal string ToRef() => (Kind == CandidateSourcePartKind.Email ? EmailPrefix : DocumentPrefix) + Id.ToString("D");

    internal static bool TryParse(string? sourceRef, out CandidateSourcePart part)
    {
        part = default;
        if (sourceRef is null)
            return false;
        if (sourceRef.StartsWith(EmailPrefix, StringComparison.Ordinal))
            return TryRead(sourceRef[EmailPrefix.Length..], CandidateSourcePartKind.Email, out part);
        return sourceRef.StartsWith(DocumentPrefix, StringComparison.Ordinal)
            && TryRead(sourceRef[DocumentPrefix.Length..], CandidateSourcePartKind.Document, out part);
    }

    private static bool TryRead(string text, CandidateSourcePartKind kind, out CandidateSourcePart part)
    {
        var parsed = Guid.TryParseExact(text, "D", out var id) && id != Guid.Empty;
        part = parsed ? new CandidateSourcePart(kind, id) : default;
        return parsed;
    }
}

/// <summary>What of a candidate's card a caller may see.</summary>
/// <param name="Facts">One answer per fact, in order.</param>
/// <param name="OriginalFacts">Every value of the original (before a correction) is readable too; true when there is no original.</param>
/// <param name="SourceDocument">The caller can read the source document.</param>
/// <param name="Sources">One answer per source, in order: its reference names a part the caller can read.</param>
internal sealed record ReviewCardVisibility(IReadOnlyList<bool> Facts, bool OriginalFacts, bool SourceDocument, IReadOnlyList<bool> Sources);

/// <summary>
/// Which of a candidate's fact values a caller may see (task 501; uac-r2): a value follows the part it was read from, asked AS THE CALLER and
/// fail closed. A right's reader always sees that the candidate exists, its Action type, state and reviewer; a VALUE only with its source.
/// </summary>
/// <remarks>
/// <para><b>Email:</b> <see cref="CommunicationThreadReadService.ReadVisibleCommunicationAsync"/> (the caller's own read of the row, then the
/// communication access rules). <b>Document:</b> <see cref="IAiAuthorizationService"/> (the caller's own Read on the document, then the
/// document narrowing).</para>
/// <para><b>A typed value:</b> a fact without a span that a correction set is shown to the person who made that correction, and to nobody
/// else.</para>
/// <para>Withheld: any other fact with no grounding, a reference that names no checkable part, a part that is gone or not readable, and a check that
/// faults or cannot be built.</para>
/// </remarks>
internal sealed class CandidateFactVisibility
{
    private readonly IServiceProvider _services;
    private readonly ILogger<CandidateFactVisibility> _logger;

    public CandidateFactVisibility(IServiceProvider services, ILogger<CandidateFactVisibility> logger)
    {
        _services = services ?? throw new ArgumentNullException(nameof(services));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
    }

    // One answer per part for the request (the service is scoped), whoever asks for it again.
    private readonly Dictionary<CandidateSourcePart, bool> _asked = new();

    /// <summary>One answer per fact, in the facts' order: whether the part it names is readable. Each source part is asked once.</summary>
    internal async Task<IReadOnlyList<bool>> ReadableAsync(IReadOnlyList<ExtractedFact> facts, HttpContext http, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(facts);
        ArgumentNullException.ThrowIfNull(http);

        var readable = new bool[facts.Count];
        for (var i = 0; i < facts.Count; i++)
            readable[i] = await IsReadableRefAsync(facts[i].Span?.SourceRef, http, ct).ConfigureAwait(false);
        return readable;
    }

    /// <summary>
    /// As <see cref="ReadableAsync"/> for the candidate's stored facts, and also the values <paramref name="reviewer"/> typed in a correction.
    /// </summary>
    internal async Task<IReadOnlyList<bool>> StoredReadableAsync(DocketCandidate candidate, Guid? reviewer, HttpContext http, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(candidate);
        var readable = await ReadableAsync(candidate.Facts, http, ct).ConfigureAwait(false);
        return candidate.Facts.Select((fact, i) => readable[i] || TypedBy(candidate, fact, reviewer)).ToList();
    }

    /// <summary>What the caller may see on the candidate's card.</summary>
    internal async Task<ReviewCardVisibility> CardAsync(DocketCandidate candidate, Guid? reviewer, HttpContext http, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(candidate);
        var facts = await StoredReadableAsync(candidate, reviewer, http, ct).ConfigureAwait(false);
        var original = candidate.Original is null
            || (await ReadableAsync(candidate.Original.Facts, http, ct).ConfigureAwait(false)).All(shown => shown);
        var document = candidate.SourceDocumentId is { } id
            && await IsReadableRefAsync(CandidateSourcePart.Document(id).ToRef(), http, ct).ConfigureAwait(false);
        var sources = new bool[candidate.Sources.Count];
        for (var i = 0; i < sources.Length; i++)
            sources[i] = await IsReadableRefAsync(candidate.Sources[i].SignalRef, http, ct).ConfigureAwait(false);

        return new ReviewCardVisibility(facts, original, document, sources);
    }

    // A value with no span that this person's correction set.
    private static bool TypedBy(DocketCandidate candidate, ExtractedFact fact, Guid? reviewer) =>
        fact.Span is null
        && reviewer is { } person && person != Guid.Empty
        && candidate.Correction is { Facts: { } set } correction && correction.CorrectedBy == person
        && set.Any(f => f.Span is null
            && string.Equals(f.Name, fact.Name, StringComparison.Ordinal)
            && string.Equals(f.Value, fact.Value, StringComparison.Ordinal));

    // A reference that names no checkable part is not readable.
    private async Task<bool> IsReadableRefAsync(string? sourceRef, HttpContext http, CancellationToken ct)
    {
        if (!CandidateSourcePart.TryParse(sourceRef, out var part))
            return false;
        if (!_asked.TryGetValue(part, out var allowed))
            _asked[part] = allowed = await CanReadAsync(part, http, ct).ConfigureAwait(false);
        return allowed;
    }

    private async Task<bool> CanReadAsync(CandidateSourcePart part, HttpContext http, CancellationToken ct)
    {
        try
        {
            if (part.Kind == CandidateSourcePartKind.Email)
            {
                var emails = _services.GetRequiredService<CommunicationThreadReadService>();
                return await emails.ReadVisibleCommunicationAsync(part.Id, http.User, additionalColumns: null, ct).ConfigureAwait(false) is not null;
            }

            var documents = _services.GetRequiredService<IAiAuthorizationService>();
            var decision = await documents.AuthorizeAsync(http.User, [part.Id], http, ct).ConfigureAwait(false);
            return decision.Success && decision.AuthorizedDocumentIds.Contains(part.Id);
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            // Not answered is not readable. Type only (ADR-015).
            _logger.LogWarning("[RULES-REVIEW] a source read check did not answer ({PartKind} {PartId}, {ExceptionType}); the value is withheld.",
                part.Kind, part.Id, ex.GetType().Name);
            return false;
        }
    }
}
