using Microsoft.Extensions.Logging;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Query;
using Spaarke.Dataverse;

namespace Sprk.Bff.Api.Services.Ip;

/// <summary>Which of a right's office numbers a printed number is (task 033, FR-18).</summary>
public enum IpNumberKind
{
    /// <summary>The application (filing or serial) number.</summary>
    Application,

    /// <summary>The registration or patent (grant) number, without its kind code.</summary>
    Registration,

    /// <summary>The international number (PCT, Madrid or Hague).</summary>
    International,
}

/// <summary>How an office number matched the rights (task 033).</summary>
public enum IpRightMatchOutcome
{
    /// <summary>No right at the office holds the number.</summary>
    None,

    /// <summary>Exactly one right holds it.</summary>
    Matched,

    /// <summary>Two or more rights hold it (for example an EP application and its Unitary Patent, which differ only by identity discriminator). Never resolved by guessing.</summary>
    Ambiguous,
}

/// <summary>The answer of <see cref="IpRightNumberMatcher.MatchAsync"/>: an outcome, the right ids behind it and an outcome code for logs.</summary>
/// <param name="Outcome">The outcome.</param>
/// <param name="RightIds">One id for <see cref="IpRightMatchOutcome.Matched"/>, every candidate (at most <see cref="IpRightNumberMatcher.MaxCandidates"/>) for <see cref="IpRightMatchOutcome.Ambiguous"/>, none for <see cref="IpRightMatchOutcome.None"/>.</param>
/// <param name="Code">A stable outcome code (<see cref="IpRightNumberMatcher.MatchedCode"/> and the others); logs carry this, never the number.</param>
public sealed record IpRightMatch(IpRightMatchOutcome Outcome, IReadOnlyList<Guid> RightIds, string Code)
{
    /// <summary>The matched right; null unless <see cref="Outcome"/> is <see cref="IpRightMatchOutcome.Matched"/>.</summary>
    public Guid? RightId => Outcome == IpRightMatchOutcome.Matched ? RightIds[0] : null;
}

/// <summary>
/// spaarke-ip-module-r1 task 033 (FR-18, FR-31; design 5.3, 10.1; notes/ownership-split-rules-engine-2026-12.md 3): the ONE office
/// number to right match. The inbound office-mail rung (<c>IpOfficeNumberRung</c>) is a thin adapter over it, and the rules engine's
/// office-notice detector calls the same service. It normalises through <see cref="IpNumberNormalizer"/> (never a second
/// normaliser) and returns <see cref="IpRightMatchOutcome.Matched"/> (one right), <see cref="IpRightMatchOutcome.Ambiguous"/>
/// (candidates) or <see cref="IpRightMatchOutcome.None"/>.
/// </summary>
/// <remarks>
/// <para><b>Office-aware comparison (task 020 notes; task 033 criterion 7).</b> The normaliser does not know the office, so the
/// stored form is whichever the office prints (<c>EP25000100.7</c> is stored <c>EP250001007</c>, a US number as plain digits). The match
/// asks for every form <see cref="IpNumberNormalizer.NormaliseForOffice"/> returns, so both printed forms reach the same right.</para>
/// <para><b>What is read.</b> Active rights only, one query: the office (a lookup, indexed) and an equality on the normalised number
/// columns of the asked kind (<c>sprk_applicationnumbernorm</c>, <c>sprk_registrationnumbernorm</c>, <c>sprk_internationalnumbernorm</c>;
/// with no kind the identity number, which is the application number else the international number, plus the other two). The identity
/// alternate key needs the IP type and discriminator, which a mail does not state, so a key retrieve cannot be used; two rights that
/// differ only by discriminator therefore both come back, which is what makes the answer ambiguous. With no office the query is not
/// bounded by it: pass the office whenever it is known.</para>
/// <para><b>Reads app-only.</b> The caller is the inbound engine (no user) or the rules engine's background detector. The answer is an
/// id, never a title; whether the caller may see the right is decided where the id is used.</para>
/// <para><b>ADR-015.</b> Nothing here logs a number, a title or an email: only the outcome code and counts. <b>ADR-010.</b> A concrete
/// Singleton. The office list is read once per <see cref="OfficeCacheLifetime"/> and shared with callers that need the known codes.</para>
/// <para><b>Component justification (CLAUDE.md 11).</b> Existing: <c>IdentifierReverseLookupRung</c> matches a token against each core
/// type's number column from the record-type catalog; it takes no office, no normalisation and no ambiguity by discriminator. Extension: not
/// possible without a catalog change for a type whose identity is office plus number. Cost of doing nothing: two callers (mail rung,
/// FR-31 detector) would each write a number matcher.</para>
/// </remarks>
public sealed class IpRightNumberMatcher
{
    /// <summary>The outcome code of a unique match.</summary>
    public const string MatchedCode = "ip_number_matched";

    /// <summary>The outcome code of two or more candidates.</summary>
    public const string AmbiguousCode = "ip_number_ambiguous";

    /// <summary>The outcome code of no right holding the number.</summary>
    public const string NoMatchCode = "ip_number_no_match";

    /// <summary>The outcome code of an office code that no office row carries.</summary>
    public const string OfficeUnknownCode = "ip_number_office_unknown";

    /// <summary>The outcome code of an office list that could not be read (the office table or its ST.3 column is missing or Dataverse failed).</summary>
    public const string OfficesUnreadableCode = "ip_number_offices_unreadable";

    /// <summary>The outcome code of a number that normalises to nothing.</summary>
    public const string UnusableNumberCode = "ip_number_unusable";

    /// <summary>The most candidates one match returns (one more than enough to see an ambiguity).</summary>
    public const int MaxCandidates = 10;

    /// <summary>How long the office list is kept before it is read again.</summary>
    public static readonly TimeSpan OfficeCacheLifetime = TimeSpan.FromMinutes(15);

    /// <summary>How long a failed office read is remembered, so a BFF deployed ahead of the IP schema does not query on every email.</summary>
    public static readonly TimeSpan OfficeFailureLifetime = TimeSpan.FromMinutes(2);

    private const string RightTable = "sprk_ipright";
    private const string OfficeTable = "sprk_countryregion_ref";
    private const string OfficeCodeColumn = "sprk_st3code";
    private const string OfficeLookupColumn = "sprk_officeid";

    private sealed record OfficeList(IReadOnlyDictionary<string, Guid> ByCode, long ExpiresAtTicks, bool Unreadable = false);

    private readonly IGenericEntityService _entities;
    private readonly ILogger<IpRightNumberMatcher> _logger;
    private readonly TimeProvider _time;
    private OfficeList? _offices;

    public IpRightNumberMatcher(IGenericEntityService entities, ILogger<IpRightNumberMatcher> logger, TimeProvider? time = null)
    {
        _entities = entities ?? throw new ArgumentNullException(nameof(entities));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
        _time = time ?? TimeProvider.System;
    }

    /// <summary>
    /// The ST.3 codes of every office row that has one (upper case). Cached for <see cref="OfficeCacheLifetime"/>. Empty when the list cannot
    /// be read (a Warning is logged, and the read is not repeated for <see cref="OfficeFailureLifetime"/>): no office, so no number is found.
    /// </summary>
    /// <param name="ct">Cancellation.</param>
    /// <param name="reportFailedLookup">Told when the list could not be read, a remembered failure included.</param>
    public async Task<IReadOnlySet<string>> KnownOfficeCodesAsync(CancellationToken ct, Action? reportFailedLookup = null)
    {
        var offices = await OfficesAsync(ct, reportFailedLookup).ConfigureAwait(false);
        return new HashSet<string>(offices.ByCode.Keys, StringComparer.Ordinal);
    }

    /// <summary>
    /// Matches a printed office number to the right that holds it.
    /// </summary>
    /// <param name="officeSt3Code">The office (<c>US</c>, <c>EP</c>, <c>WO</c>); null searches every office.</param>
    /// <param name="printedNumber">The number as printed (<c>17/123,456</c>, <c>EP23123456.7</c>).</param>
    /// <param name="numberKind">Which number it is; null looks at the identity, registration and international numbers.</param>
    /// <param name="ct">Cancellation.</param>
    /// <param name="reportFailedLookup">Told when the office list could not be read, or more than <see cref="MaxCandidates"/> rights hold the
    /// number.</param>
    public async Task<IpRightMatch> MatchAsync(
        string? officeSt3Code, string? printedNumber, IpNumberKind? numberKind, CancellationToken ct, Action? reportFailedLookup = null)
    {
        var forms = IpNumberNormalizer.NormaliseForOffice(officeSt3Code, printedNumber);
        if (forms.Count == 0)
        {
            return Outcome(IpRightMatchOutcome.None, [], UnusableNumberCode);
        }

        Guid? officeId = null;
        if (!string.IsNullOrWhiteSpace(officeSt3Code))
        {
            var offices = await OfficesAsync(ct, reportFailedLookup).ConfigureAwait(false);
            if (offices.Unreadable)
            {
                return Outcome(IpRightMatchOutcome.None, [], OfficesUnreadableCode);
            }

            if (!offices.ByCode.TryGetValue(officeSt3Code.Trim().ToUpperInvariant(), out var id))
            {
                return Outcome(IpRightMatchOutcome.None, [], OfficeUnknownCode);
            }

            officeId = id;
        }

        // A registration number is stored without its kind code, so the kind code of a printed one is split off first.
        var registrationForms = IpNumberNormalizer.Split(printedNumber) is { } parts
            ? IpNumberNormalizer.NormaliseForOffice(officeSt3Code, parts.Number)
            : forms;

        var result = await _entities.RetrieveMultipleAsync(BuildQuery(officeId, forms, registrationForms, numberKind), ct)
            .ConfigureAwait(false);
        var found = result.Entities.Select(e => e.Id).Distinct().ToList();
        if (found.Count > MaxCandidates)
        {
            reportFailedLookup?.Invoke();
        }

        var ids = found.Take(MaxCandidates).ToList();

        return ids.Count switch
        {
            0 => Outcome(IpRightMatchOutcome.None, ids, NoMatchCode),
            1 => Outcome(IpRightMatchOutcome.Matched, ids, MatchedCode),
            _ => Outcome(IpRightMatchOutcome.Ambiguous, ids, AmbiguousCode),
        };
    }

    private IpRightMatch Outcome(IpRightMatchOutcome outcome, IReadOnlyList<Guid> ids, string code)
    {
        _logger.LogDebug("IP office number match: {OutcomeCode}, {CandidateCount} candidate(s)", code, ids.Count);
        return new IpRightMatch(outcome, ids, code);
    }

    private static QueryExpression BuildQuery(
        Guid? officeId, IReadOnlyList<string> forms, IReadOnlyList<string> registrationForms, IpNumberKind? kind)
    {
        var query = new QueryExpression(RightTable)
        {
            ColumnSet = new ColumnSet(false),
            TopCount = MaxCandidates + 1, // one more than is returned, to see that rights were left out
        };
        query.Criteria.AddCondition("statecode", ConditionOperator.Equal, 0);
        if (officeId is { } office)
        {
            query.Criteria.AddCondition(OfficeLookupColumn, ConditionOperator.Equal, office);
        }

        var numbers = new FilterExpression(LogicalOperator.Or);
        void AddNumber(string column, IReadOnlyList<string> values) =>
            numbers.AddCondition(column, ConditionOperator.In, values.Cast<object>().ToArray());

        switch (kind)
        {
            case IpNumberKind.Application:
                AddNumber("sprk_applicationnumbernorm", forms);
                break;
            case IpNumberKind.International:
                AddNumber("sprk_internationalnumbernorm", forms);
                break;
            case IpNumberKind.Registration:
                AddNumber("sprk_registrationnumbernorm", registrationForms);
                break;
            default:
                AddNumber("sprk_identitynumbernorm", forms);
                AddNumber("sprk_internationalnumbernorm", forms);
                AddNumber("sprk_registrationnumbernorm", registrationForms);
                break;
        }

        query.Criteria.AddFilter(numbers);
        return query;
    }

    private async Task<OfficeList> OfficesAsync(CancellationToken ct, Action? reportFailedLookup)
    {
        var offices = await ReadOfficesAsync(ct).ConfigureAwait(false);
        if (offices.Unreadable)
        {
            reportFailedLookup?.Invoke();
        }

        return offices;
    }

    private async Task<OfficeList> ReadOfficesAsync(CancellationToken ct)
    {
        var now = _time.GetTimestamp();
        if (_offices is { } cached && now < cached.ExpiresAtTicks)
        {
            return cached;
        }

        var query = new QueryExpression(OfficeTable) { ColumnSet = new ColumnSet(OfficeCodeColumn) };
        query.Criteria.AddCondition(OfficeCodeColumn, ConditionOperator.NotNull);
        EntityCollection rows;
        try
        {
            rows = await _entities.RetrieveMultipleAsync(query, ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            // The office column is task 011's schema. Until it is deployed (or while Dataverse is failing) no office is known, so no
            // number is matched: the same safe answer as "no match", remembered briefly so the read is not repeated per email.
            _logger.LogWarning(ex, "IP office list could not be read: {OutcomeCode}", OfficesUnreadableCode);
            var failed = new OfficeList(
                new Dictionary<string, Guid>(), now + (long)(OfficeFailureLifetime.TotalSeconds * _time.TimestampFrequency), Unreadable: true);
            _offices = failed;
            return failed;
        }

        var byCode = new Dictionary<string, Guid>(StringComparer.Ordinal);
        foreach (var row in rows.Entities)
        {
            if (row.GetAttributeValue<string>(OfficeCodeColumn) is { Length: > 0 } code)
            {
                byCode[code.Trim().ToUpperInvariant()] = row.Id;
            }
        }

        var fresh = new OfficeList(byCode, now + (long)(OfficeCacheLifetime.TotalSeconds * _time.TimestampFrequency));
        _offices = fresh;
        return fresh;
    }
}
