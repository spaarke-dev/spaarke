using Spaarke.Rules.Model;
using Sprk.Bff.Api.Services.Ai.PublicContracts;

namespace Sprk.Bff.Api.Services.Rules.Intake.Extraction;

/// <summary>
/// The docketing intake's entry to field extraction (spaarke-rules-engine-r1 task 506, FR-32): turns a catalog Action type into the
/// extraction request, so the facts asked for are always the Action type's own declared facts (task 013: extracting with the type's own
/// fact list is what lifted accuracy to 98.3%), and calls <see cref="IDocketExtractionAi"/>.
/// </summary>
/// <remarks>
/// Callers: the AI signal interpreter after it has classified the residue (task 508, classify-then-extract) and the docketing intake
/// harness once the signal map has decided the type (task 511). Component justification (CLAUDE.md section 11): (1) Existing: none maps
/// a <see cref="CatalogActionType"/> to an extraction request. (2) Extension: the facade must not depend on the rules content model (it
/// keeps an SDAP-domain shape, ADR-013), so the mapping lives on the rules side. (3) Cost of doing nothing: each caller would build its
/// own fact list, and a caller that drifts from the catalog asks the model for the wrong facts.
/// </remarks>
public sealed class DocketFieldExtractor
{
    private readonly IDocketExtractionAi _extraction;

    public DocketFieldExtractor(IDocketExtractionAi extraction)
    {
        _extraction = extraction ?? throw new ArgumentNullException(nameof(extraction));
    }

    /// <summary>Extract the grounded fields of one item that records <paramref name="actionType"/>.</summary>
    public Task<DocketExtractionResult> ExtractAsync(
        CatalogActionType actionType,
        DocketExtractionSource source,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(actionType);
        ArgumentNullException.ThrowIfNull(source);

        return _extraction.ExtractAsync(
            new DocketExtractionRequest
            {
                SourceId = source.SourceId,
                SourceKind = source.SourceKind,
                Parts = source.Parts,
                ActionType = Describe(actionType),
                NumberKinds = source.NumberKinds,
                SentAt = source.SentAt,
                TenantId = source.TenantId,
                CorrelationId = source.CorrelationId,
            },
            cancellationToken);
    }

    /// <summary>
    /// The extraction descriptor of a catalog Action type: code, label, kind and declared facts in catalog order. The catalog declares no
    /// vocabularies yet, so a code or code-list fact is passed without one, and the Action omits it (and the verifier would drop it).
    /// </summary>
    public static DocketActionTypeDescriptor Describe(CatalogActionType actionType)
    {
        ArgumentNullException.ThrowIfNull(actionType);

        return new DocketActionTypeDescriptor(
            actionType.Code,
            actionType.Label,
            ContentEnumNames.ToSchemaName(actionType.Kind),
            actionType.Facts.Select(f => new DocketFactDeclaration(f.Name, MapType(f.Type), f.Required)).ToList());
    }

    private static DocketFactType MapType(CatalogFactType type) => type switch
    {
        CatalogFactType.Date => DocketFactType.Date,
        CatalogFactType.Period => DocketFactType.Period,
        CatalogFactType.Code => DocketFactType.Code,
        CatalogFactType.CodeList => DocketFactType.CodeList,
        CatalogFactType.Integer => DocketFactType.Integer,
        CatalogFactType.Boolean => DocketFactType.Boolean,
        _ => throw new ArgumentOutOfRangeException(nameof(type), type, "Unknown catalog fact type."),
    };
}

/// <summary>The item to extract from: ids, the quotable parts and context. Never logged beyond its ids and sizes.</summary>
public sealed record DocketExtractionSource
{
    /// <summary>The id of the communication, attachment or document row.</summary>
    public required Guid SourceId { get; init; }

    /// <summary>What kind of source the parts come from.</summary>
    public required DocketSourceKind SourceKind { get; init; }

    /// <summary>The quotable parts, in reading order.</summary>
    public required IReadOnlyList<DocketSourcePart> Parts { get; init; }

    /// <summary>Office number kinds the model may name, or null.</summary>
    public IReadOnlyList<string>? NumberKinds { get; init; }

    /// <summary>When an email was sent (context only), or null.</summary>
    public DateTimeOffset? SentAt { get; init; }

    /// <summary>Tenant id, or null for a system run.</summary>
    public string? TenantId { get; init; }

    /// <summary>Correlation id, or null.</summary>
    public string? CorrelationId { get; init; }
}
