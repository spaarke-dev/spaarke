using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using Microsoft.Extensions.Options;
using Sprk.Bff.Api.Configuration;
using Sprk.Bff.Api.Infrastructure.Cache;
using Sprk.Bff.Api.Services.Ai.PublicContracts;

namespace Sprk.Bff.Api.Services.Intake;

/// <summary>
/// The ONE place a request's document is classified for intake (spaarke-intake-pipeline-r1 task 021c-4, design §1 and §8): the external
/// subject picker's classify route and the run's Classify stage both call it, so the two can never disagree on what a document is.
/// </summary>
/// <remarks>
/// <para><b>Per request type.</b> A request type with a classifier (r1: NDA Assessment → <c>agreement-classify</c>, sub-domain
/// <c>nda</c>; <see cref="RequestTypeSubDomains"/>) is classified by <see cref="IAgreementAi.ClassifyAsync"/> over the text
/// <see cref="IntakeContentTextReader"/> reads. Its threshold is the <c>sprk_agreementtype</c> row's <c>sprk_confidencethreshold</c>, else
/// <see cref="IntakePipelineOptions.EffectiveTriageConfidenceThreshold"/>; its label is the row's <c>sprk_name</c>. A request type with
/// no classifier (owner Q4) is answered from the upload profile's generic document type, and the agreement classifier is never called.
/// An UNTYPED request (no <c>sprk_requesttype</c>; owner decision 2026-12-10) is classified by the agreement classifier through
/// <see cref="ClassifyUntypedAsync"/>, and its request type is inferred from subject 0 (<see cref="InferRequestTypeAsync"/>).</para>
/// <para><b>Cache (ADR-009/014).</b> A <see cref="IntakeSubjectStatus.Classified"/> verdict of the classifier (sub-domain, confidence,
/// is-agreement; never the reasoning or any text) is kept 24 h in Redis through <see cref="ITenantCache"/>, keyed by the stamp tenant,
/// the document id, a hash of the file's SPE eTag, the classifier key and a hash of the registry rows. A replaced file, or a changed
/// registry, is classified again. Unreadable and unavailable answers are never cached. A cache read or write that fails, a missing eTag
/// or a registry that cannot be read only means no cache: logged with ids and the exception type, never an error.</para>
/// <para><b>Failures.</b> The classifier's own failures (<see cref="FeatureDisabledException"/>, <see cref="AgreementAiException"/>,
/// transport faults, cancellation) reach the caller: the run holds or retries as it did before, and the route answers
/// <c>unavailable</c>.</para>
/// <para><b>ADR-015.</b> Logs carry ids, keys and exception type names only; the document text and the model's reasoning never leave
/// this class.</para>
/// <para>§11: <i>Existing</i> - <see cref="IAgreementAi"/> and <see cref="IntakeContentTextReader"/>, and the run's Classify call site
/// (task 021c-1). <i>Extension</i> - it wraps both and adds the cache, the registry label and threshold, and the per-request-type map; the
/// run's call site now calls it instead of keeping a second copy. <i>Cost of doing nothing</i> - the picker and the run would classify
/// through two paths that can disagree, and the requester could not see which file is the NDA. Concrete, no interface (ADR-010).</para>
/// </remarks>
public class IntakeSubjectClassifier
{
    /// <summary><c>source</c> of an answer from a request type's classifier (design §8).</summary>
    public const string SourceClassifier = "classifier";

    /// <summary><c>source</c> of an answer from the upload profile, for a request type with no classifier (design §8, owner Q4).</summary>
    public const string SourceProfile = "profile";

    /// <summary>The cache resource of a classification (key part after the tenant, ADR-009).</summary>
    internal const string CacheResource = "intake-classification";

    /// <summary>The schema version of <see cref="CachedVerdict"/>.</summary>
    internal const int CacheVersion = 1;

    /// <summary>How long a classification is kept (design §1).</summary>
    internal static readonly TimeSpan CacheTtl = TimeSpan.FromHours(24);

    /// <summary>The classifier every r1 request type with a classifier uses: the <c>agreement-classify</c> Action.</summary>
    internal const string AgreementClassifierKey = ConsumerTypes.AgreementClassify;

    /// <summary>
    /// Request-type token → the sub-domain key its documents are (the request type's classifier map; task 021c-1 kept it in the run
    /// handler). A type with no entry has no classifier yet (owner Q4).
    /// </summary>
    internal static readonly IReadOnlyDictionary<string, string> RequestTypeSubDomains = new Dictionary<string, string>(StringComparer.Ordinal)
    {
        ["nda"] = AgreementSubDomains.Nda,
    };

    private readonly IAgreementAi _agreementAi;
    private readonly IntakeContentTextReader _text;
    private readonly ITenantCache _cache;
    private readonly IOptionsMonitor<IntakePipelineOptions> _options;
    private readonly IConfiguration _configuration;
    private readonly ILogger<IntakeSubjectClassifier> _logger;

    public IntakeSubjectClassifier(
        IAgreementAi agreementAi,
        IntakeContentTextReader text,
        ITenantCache cache,
        IOptionsMonitor<IntakePipelineOptions> options,
        IConfiguration configuration,
        ILogger<IntakeSubjectClassifier> logger)
    {
        _agreementAi = agreementAi ?? throw new ArgumentNullException(nameof(agreementAi));
        _text = text ?? throw new ArgumentNullException(nameof(text));
        _cache = cache ?? throw new ArgumentNullException(nameof(cache));
        _options = options ?? throw new ArgumentNullException(nameof(options));
        _configuration = configuration ?? throw new ArgumentNullException(nameof(configuration));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
    }

    /// <summary>The routing token of a <c>sprk_requesttype</c> option, or null for an unknown or missing type.</summary>
    public static string? RequestTypeToken(int? requestType) =>
        requestType is { } option && IntakeRunJobHandler.RequestTypeTokens.TryGetValue(option, out var token) ? token : null;

    /// <summary>The request type's document type (its classifier's sub-domain key), or null for a type with no classifier yet.</summary>
    public static string? SubDomainOf(string? requestType) =>
        requestType is not null && RequestTypeSubDomains.TryGetValue(requestType, out var subDomain) ? subDomain : null;

    /// <summary>
    /// The confirm threshold of the request type: its registry row's <c>sprk_confidencethreshold</c> when that is within the global bounds,
    /// else the global <see cref="IntakePipelineOptions.EffectiveTriageConfidenceThreshold"/>. A registry that cannot be read (or AI that is
    /// switched off) gives the global value.
    /// </summary>
    public virtual async Task<double> ThresholdAsync(string? requestType, CancellationToken ct)
    {
        var registry = SubDomainOf(requestType) is null ? null : await ReadRegistryAsync(subjectId: null, ct).ConfigureAwait(false);
        return ThresholdOf(SubDomainOf(requestType), registry);
    }

    /// <summary>
    /// Classifies one document of a request of <paramref name="requestType"/> (a routing token). See the class remarks for the cache, the
    /// threshold and the profile answer. Never returns <see cref="IntakeSubjectStatus.Unavailable"/>: a failure throws.
    /// </summary>
    /// <param name="subjectId">The id the classifier logs against (the run or the document). Never content.</param>
    public virtual async Task<IntakeSubjectResult> ClassifyAsync(string? requestType, Guid documentId, Guid? subjectId, CancellationToken ct)
    {
        var subDomain = SubDomainOf(requestType);
        if (subDomain is null)
        {
            // Owner Q4: every type gets the table, but a type with no classifier is never sent to the agreement classifier.
            var label = await _text.ReadProfileTypeLabelAsync(documentId, ct).ConfigureAwait(false);
            return new IntakeSubjectResult
            {
                Status = IntakeSubjectStatus.Classified,
                Source = SourceProfile,
                TypeLabel = label,
                Threshold = _options.CurrentValue.EffectiveTriageConfidenceThreshold(),
            };
        }

        return await ClassifyByAgreementAsync(subDomain, documentId, subjectId, ct).ConfigureAwait(false);
    }

    /// <summary>
    /// Owner decision 2026-12-10: classifies one document of an UNTYPED request (the requester chose "Let Spaarke classify", so
    /// <c>sprk_requesttype</c> is empty) through the same agreement classifier, cache and registry as <see cref="ClassifyAsync"/>.
    /// <see cref="IntakeSubjectResult.MatchesRequestType"/> is true when the document is, at or above that type's threshold, the document
    /// of the request type <see cref="RequestTypeOfSubDomain"/> names. An unknown request-type option is NOT untyped: it keeps
    /// <see cref="ClassifyAsync"/>'s answer for a type with no classifier.
    /// </summary>
    public virtual Task<IntakeSubjectResult> ClassifyUntypedAsync(Guid documentId, Guid? subjectId, CancellationToken ct) =>
        ClassifyByAgreementAsync(subDomain: null, documentId, subjectId, ct);

    /// <summary>
    /// Owner decision 2026-12-10: the request type an untyped request is, inferred from its subject 0's stored classification: the token
    /// whose sub-domain (<see cref="RequestTypeSubDomains"/>) is the classified one, when the document is an agreement at or above that
    /// type's threshold (<see cref="ThresholdAsync"/>). Null when none is (not an agreement, low confidence, unreadable, or a sub-domain no
    /// request type maps to). Never calls the classifier.
    /// </summary>
    /// <returns>
    /// The inferred token (or null) and the ONE threshold the inference was decided at: the threshold of the type the classified sub-domain
    /// maps to, the global one when none does. A caller that also needs a triage code decides it at this threshold (no second read).
    /// </returns>
    public virtual async Task<(string? RequestType, double Threshold)> InferRequestTypeAsync(IntakeClassification? classification, CancellationToken ct)
    {
        var candidate = RequestTypeOfSubDomain(classification?.SubDomain);
        var threshold = await ThresholdAsync(candidate, ct).ConfigureAwait(false);
        if (classification is not { IsAgreement: true } || candidate is null)
        {
            return (null, threshold);
        }

        return (classification.Confidence >= threshold ? candidate : null, threshold);
    }

    /// <summary>The request-type token whose classifier's sub-domain is <paramref name="subDomain"/>, or null when no type maps to it.</summary>
    public static string? RequestTypeOfSubDomain(string? subDomain) =>
        subDomain is null
            ? null
            : RequestTypeSubDomains.FirstOrDefault(p => string.Equals(p.Value, subDomain, StringComparison.OrdinalIgnoreCase)).Key;

    /// <summary>
    /// The agreement classifier's answer, through the cache. <paramref name="subDomain"/> is the request type's document type; null for an
    /// untyped request, whose match is decided against the type the classified sub-domain maps to, at that type's threshold.
    /// </summary>
    private async Task<IntakeSubjectResult> ClassifyByAgreementAsync(string? subDomain, Guid documentId, Guid? subjectId, CancellationToken ct)
    {
        var registry = await ReadRegistryAsync(subjectId, ct).ConfigureAwait(false);
        var threshold = ThresholdOf(subDomain, registry);
        var key = await CacheKeyAsync(documentId, registry, ct).ConfigureAwait(false);

        IntakeClassification classification;
        if (key is { } cacheKey && await ReadCacheAsync(cacheKey, documentId, ct).ConfigureAwait(false) is { } cached)
        {
            _logger.LogInformation("Intake classification of document {DocumentId}: cache hit", documentId);
            classification = new IntakeClassification(cached.IsAgreement, cached.SubDomain, cached.Confidence);
        }
        else
        {
            var text = await _text.ReadTextAsync(documentId, ct).ConfigureAwait(false);
            if (string.IsNullOrWhiteSpace(text))
            {
                return new IntakeSubjectResult
                {
                    Status = IntakeSubjectStatus.Unreadable,
                    Source = SourceClassifier,
                    Threshold = threshold,
                };
            }

            var verdict = await _agreementAi.ClassifyAsync(new AgreementClassifyRequest { DocumentText = text, SubjectId = subjectId }, ct)
                .ConfigureAwait(false);
            classification = new IntakeClassification(verdict.IsAgreement, verdict.Top?.SubDomainKey, verdict.Top?.Confidence ?? 0);

            if (key is { } writeKey)
            {
                await WriteCacheAsync(writeKey, documentId, new CachedVerdict(classification.IsAgreement, classification.SubDomain, classification.Confidence), ct)
                    .ConfigureAwait(false);
            }
        }

        if (subDomain is null)
        {
            // Untyped: the type the classified sub-domain maps to, at its own threshold (none: no match, the global threshold).
            var inferred = classification.IsAgreement ? SubDomainOf(RequestTypeOfSubDomain(classification.SubDomain)) : null;
            return Result(classification, inferred, ThresholdOf(inferred, registry), registry);
        }

        return Result(classification, subDomain, threshold, registry);
    }

    /// <summary>
    /// Task 021 review: request-type token → the file rule of the harness that reviews that type's subjects. The rule is the harness's own
    /// (never a copy), so the picker, the submit route and the run agree. A type with no entry has no file rule: every file is reviewable.
    /// </summary>
    internal static readonly IReadOnlyDictionary<string, Func<string?, bool>> RequestTypeReviewableFiles =
        new Dictionary<string, Func<string?, bool>>(StringComparer.Ordinal)
        {
            ["nda"] = Harnesses.Nda.NdaIntakeHarness.IsReviewableFileName,
            [Harnesses.Docketing.DocketingIntakeHarness.HarnessKey] = Harnesses.Docketing.DocketingIntakeHarness.IsReviewableFileName,
        };

    /// <summary>
    /// Task 021 review: true when the document's file is a format the harness of <paramref name="requestType"/> can review (NDA: .docx
    /// only), read from the file the harness itself would locate (<see cref="IntakeContentTextReader.LocateSourceAsync"/>). A file that
    /// cannot be located is not reviewable for a type with a file rule (the harness would hold the run on it). A type with no file rule
    /// reads nothing and answers true. A read fault propagates.
    /// </summary>
    public virtual async Task<bool> IsReviewableAsync(string? requestType, Guid documentId, CancellationToken ct)
    {
        if (!HasFileRule(requestType))
        {
            return true;
        }

        var source = await _text.LocateSourceAsync(documentId, ct).ConfigureAwait(false);
        return source is not null && IsReviewableFileName(requestType, source.FileName);
    }

    /// <summary>
    /// The same file rule as <see cref="IsReviewableAsync"/>, over a file name a door holds before any document exists (the Console door's
    /// typed submit refuses a file the harness cannot review before it creates anything). A type with no file rule answers true.
    /// </summary>
    public static bool IsReviewableFileName(string? requestType, string? fileName) =>
        !HasFileRule(requestType) || RequestTypeReviewableFiles[requestType!](fileName);

    private static bool HasFileRule(string? requestType) => requestType is not null && RequestTypeReviewableFiles.ContainsKey(requestType);

    /// <summary>
    /// Task 021c-5 (design §2, Submit): the cached classification of a document the picker classified, matched against the request type
    /// exactly as <see cref="ClassifyAsync"/> matches it; null when there is none (a cache miss, no eTag, a registry that cannot be read, or
    /// a request type with no classifier). Never reads the text and never calls the classifier: a miss is classified by the run.
    /// </summary>
    public virtual async Task<IntakeSubjectResult?> CachedAsync(string? requestType, Guid documentId, CancellationToken ct)
    {
        var subDomain = SubDomainOf(requestType);
        if (subDomain is null)
        {
            return null;
        }

        var registry = await ReadRegistryAsync(documentId, ct).ConfigureAwait(false);
        if (await CacheKeyAsync(documentId, registry, ct).ConfigureAwait(false) is not { } key
            || await ReadCacheAsync(key, documentId, ct).ConfigureAwait(false) is not { } cached)
        {
            return null;
        }

        return Result(new IntakeClassification(cached.IsAgreement, cached.SubDomain, cached.Confidence), subDomain, ThresholdOf(subDomain, registry), registry);
    }

    private static IntakeSubjectResult Result(IntakeClassification classification, string? subDomain, double threshold, IReadOnlyList<AgreementTypeInfo>? registry)
    {
        var typeKey = classification.IsAgreement ? classification.SubDomain : null;
        var matches = typeKey is not null
            && subDomain is not null
            && string.Equals(typeKey, subDomain, StringComparison.OrdinalIgnoreCase)
            && classification.Confidence >= threshold;
        return new IntakeSubjectResult
        {
            Status = IntakeSubjectStatus.Classified,
            Source = SourceClassifier,
            Classification = classification,
            TypeKey = typeKey,
            TypeLabel = typeKey is null ? null : registry?.FirstOrDefault(r => string.Equals(r.Key, typeKey, StringComparison.OrdinalIgnoreCase))?.Label,
            Confidence = classification.IsAgreement ? classification.Confidence : null,
            MatchesRequestType = matches,
            Threshold = threshold,
        };
    }

    private double ThresholdOf(string? subDomain, IReadOnlyList<AgreementTypeInfo>? registry)
    {
        var row = subDomain is null ? null : registry?.FirstOrDefault(r => string.Equals(r.Key, subDomain, StringComparison.OrdinalIgnoreCase));
        return row?.ConfidenceThreshold is double own
               and >= IntakePipelineOptions.MinTriageConfidenceThreshold
               and <= IntakePipelineOptions.MaxTriageConfidenceThreshold
            ? own
            : _options.CurrentValue.EffectiveTriageConfidenceThreshold();
    }

    /// <summary>The registry rows, or null when they cannot be read (AI off, a read fault): then no cache, the global threshold, no label.</summary>
    private async Task<IReadOnlyList<AgreementTypeInfo>?> ReadRegistryAsync(Guid? subjectId, CancellationToken ct)
    {
        try
        {
            return await _agreementAi.GetAgreementTypesAsync(ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            _logger.LogInformation("Intake classification {SubjectId}: the agreement type registry was not read ({ExceptionType}); no cache, global threshold",
                subjectId, ex.GetType().Name);
            return null;
        }
    }

    /// <summary>
    /// The cache id (tenant, document, eTag hash, classifier key, registry hash), or null when one part is missing: no stamp tenant, no
    /// registry, or no eTag. An eTag read that fails is no cache, not an error.
    /// </summary>
    private async Task<(string Tenant, string Id)?> CacheKeyAsync(Guid documentId, IReadOnlyList<AgreementTypeInfo>? registry, CancellationToken ct)
    {
        var tenant = StampTenant();
        if (string.IsNullOrWhiteSpace(tenant) || registry is null)
        {
            return null;
        }

        string? eTag;
        try
        {
            eTag = await _text.ReadVersionTagAsync(documentId, ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            _logger.LogInformation("Intake classification of document {DocumentId}: the file version was not read ({ExceptionType}); no cache",
                documentId, ex.GetType().Name);
            return null;
        }

        if (string.IsNullOrWhiteSpace(eTag))
        {
            return null;
        }

        return (tenant!, $"{documentId:N}:{Hash(eTag)}:{AgreementClassifierKey}:{RegistryHash(registry)}");
    }

    /// <summary>The stamp's tenant, the same value the external routes use (<c>TENANT_ID</c>, else <c>AzureAd:TenantId</c>).</summary>
    private string? StampTenant() => _configuration["TENANT_ID"] is { Length: > 0 } tenant ? tenant : _configuration["AzureAd:TenantId"];

    private async Task<CachedVerdict?> ReadCacheAsync((string Tenant, string Id) key, Guid documentId, CancellationToken ct)
    {
        try
        {
            return await _cache.GetAsync<CachedVerdict>(key.Tenant, CacheResource, key.Id, CacheVersion, ct: ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            _logger.LogWarning("Intake classification of document {DocumentId}: the cache read failed ({ExceptionType}); classifying without it",
                documentId, ex.GetType().Name);
            return null;
        }
    }

    private async Task WriteCacheAsync((string Tenant, string Id) key, Guid documentId, CachedVerdict verdict, CancellationToken ct)
    {
        try
        {
            await _cache.SetAsync(key.Tenant, CacheResource, key.Id, CacheVersion, verdict, CacheTtl, ct: ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            _logger.LogWarning("Intake classification of document {DocumentId}: the cache write failed ({ExceptionType}); the answer stands",
                documentId, ex.GetType().Name);
        }
    }

    /// <summary>A stable hash of every registry field the classifier prompt or the answer depends on, in key order.</summary>
    internal static string RegistryHash(IReadOnlyList<AgreementTypeInfo> registry)
    {
        var text = new StringBuilder();
        foreach (var row in registry.OrderBy(r => r.Key, StringComparer.Ordinal))
        {
            text.Append(row.Key).Append('\u001f')
                .Append(row.Label).Append('\u001f')
                .Append(row.ConfidenceThreshold?.ToString("R", CultureInfo.InvariantCulture)).Append('\u001f')
                .Append(row.ClassificationCue).Append('\u001f')
                .Append(row.IsFallback ? '1' : '0').Append('\u001e');
        }

        return Hash(text.ToString());
    }

    private static string Hash(string value) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(value)), 0, 16).ToLowerInvariant();

    /// <summary>What is cached: the verdict only, never reasoning or text (ADR-015).</summary>
    internal sealed record CachedVerdict(bool IsAgreement, string? SubDomain, double Confidence);
}

/// <summary>The status of one document's classification (design §8).</summary>
public enum IntakeSubjectStatus
{
    Classified,
    Unreadable,
    Unavailable,
}

/// <summary>One document's classification from <see cref="IntakeSubjectClassifier.ClassifyAsync"/> (task 021c-4).</summary>
public sealed record IntakeSubjectResult
{
    public required IntakeSubjectStatus Status { get; init; }

    /// <summary><see cref="IntakeSubjectClassifier.SourceClassifier"/> or <see cref="IntakeSubjectClassifier.SourceProfile"/>.</summary>
    public required string Source { get; init; }

    /// <summary>The classifier's verdict as the run stores it; null when unreadable or answered from the profile.</summary>
    public IntakeClassification? Classification { get; init; }

    /// <summary>The classified sub-domain key of an agreement, or null.</summary>
    public string? TypeKey { get; init; }

    /// <summary>The registry label of <see cref="TypeKey"/>, or the profile's generic document type; null when not known.</summary>
    public string? TypeLabel { get; init; }

    /// <summary>The classifier's confidence in <see cref="TypeKey"/>; null for a non-agreement, an unreadable document or a profile answer.</summary>
    public double? Confidence { get; init; }

    /// <summary>The document is the request type's document at or above <see cref="Threshold"/>. Always false from the profile.</summary>
    public bool MatchesRequestType { get; init; }

    /// <summary>The threshold the match was decided at.</summary>
    public double Threshold { get; init; }
}
