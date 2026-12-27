using Microsoft.Xrm.Sdk;
using Spaarke.Dataverse;
using Sprk.Bff.Api.Services.Communication.Models;
using Sprk.Bff.Api.Services.Ip;

namespace Sprk.Bff.Api.Services.Communication.Engine.Rungs;

/// <summary>
/// Inbound office-mail rung (spaarke-ip-module-r1 task 033, FR-18; design 5.3, 10.1): finds office numbers in an inbound email
/// (application, registration or international), matches each to a right with <see cref="IpRightNumberMatcher"/> and proposes the
/// <c>sprk_regardingipright</c> lookup. A thin adapter: the extraction is <see cref="IpOfficeNumberExtractor"/>, the match and the
/// normalisation are <see cref="IpRightNumberMatcher"/> over <see cref="IpNumberNormalizer"/> (the rules engine's FR-31 detector calls
/// the same matcher).
/// </summary>
/// <remarks>
/// <para><b>Position.</b> Order 1: after the rung-0 explicit references, before participant correlation and the name matches (order 2, 3).
/// The engine runs every deterministic rung, so the order is the telemetry and reading order; the ladder decides.</para>
/// <para><b>Ladder.</b> <see cref="RungKind.IpOfficeNumber"/> is an explicit-reference-tier signal (the mapper lists it as auto-file
/// eligible): an exact office plus number on an existing right. A unique right is proposed at <see cref="MatchConfidence"/>. When the
/// email names two or more distinct rights, or one number matches two rights (an EP application and its Unitary Patent, which differ
/// only by identity discriminator), every candidate is proposed at <see cref="AmbiguousConfidence"/> so the ladder's conflict rule
/// (2+ targets on one field at or above the threshold) holds for any tenant threshold: the status is Ambiguous, nothing is written and
/// the candidates stay in the provenance for the reviewer. Only <c>sprk_ipright</c> in
/// <see cref="Sprk.Bff.Api.Configuration.AutoFileOptions.CoreWritableEntities"/> is written; otherwise it is a Suggested candidate.</para>
/// <para><b>Secure families.</b> An IP secure family has no container yet (task 032c: <c>container_ip_secure_family_not_supported</c>),
/// and the inbound processor skips a message permanently when its filing is refused for that. So an email naming a right that, or whose
/// family, is secure gets no proposal from this rung at all (the email is captured unfiled, for a person), instead of being lost; and a
/// candidate set that holds one secure right proposes none, so the ambiguity is never decided by hiding a candidate. What is not proposed
/// is reported (<see cref="AssociationContext.ReportFailedLookup"/>), as are offices that could not be read and numbers or rights past a cap.</para>
/// <para><b>Fail closed.</b> A failed read propagates to the engine, which treats the rung as a non-match and logs it. ADR-015: the logs
/// carry outcome codes and counts only; neither the numbers, nor the subject, nor the body are logged or put in the provenance.</para>
/// </remarks>
public sealed class IpOfficeNumberRung : IAssociationRung
{
    /// <summary>Confidence of a unique right: an explicit identifier at or above the default auto-file threshold (0.85), as an explicit subject reference (0.9).</summary>
    public const double MatchConfidence = 0.90;

    /// <summary>Confidence of every candidate of an ambiguous match (see the type remarks).</summary>
    public const double AmbiguousConfidence = 1.0;

    /// <summary>The outcome code of an email that names a secure family's right (nothing is proposed).</summary>
    public const string SecureCode = "ip_number_secure_family_not_supported";

    private const string RightTable = "sprk_ipright";
    private const string FamilyTable = "sprk_ipfamily";
    private const string RegardingField = "sprk_regardingipright";

    private readonly IpRightNumberMatcher _matcher;
    private readonly IGenericEntityService _entities;
    private readonly ILogger<IpOfficeNumberRung> _logger;

    public IpOfficeNumberRung(IpRightNumberMatcher matcher, IGenericEntityService entities, ILogger<IpOfficeNumberRung> logger)
    {
        _matcher = matcher;
        _entities = entities;
        _logger = logger;
    }

    public RungKind Kind => RungKind.IpOfficeNumber;

    public int Order => 1;

    public async Task<IReadOnlyList<RungMatch>> EvaluateAsync(
        NormalizedMessage message, AssociationContext context, CancellationToken ct)
    {
        var text = string.Join('\n', new[] { message.Subject, message.BodyText ?? message.BodyHtml, message.AttachmentText }
            .Where(t => !string.IsNullOrWhiteSpace(t)));
        if (text.Length == 0)
        {
            return [];
        }

        var candidates = IpOfficeNumberExtractor.Extract(
            text, message.From, await _matcher.KnownOfficeCodesAsync(ct, context.ReportFailedLookup).ConfigureAwait(false),
            context.ReportFailedLookup);
        if (candidates.Count == 0)
        {
            return [];
        }

        // Right id -> the office it was named at. One number can name several rights (ambiguous) and several numbers one right.
        var rights = new Dictionary<Guid, string>();
        var ambiguous = false;
        foreach (var candidate in candidates)
        {
            var match = await _matcher.MatchAsync(
                candidate.OfficeSt3Code, candidate.PrintedNumber, candidate.Kind, ct, context.ReportFailedLookup).ConfigureAwait(false);
            ambiguous |= match.Outcome == IpRightMatchOutcome.Ambiguous;
            foreach (var id in match.RightIds)
            {
                rights.TryAdd(id, candidate.OfficeSt3Code);
            }
        }

        if (rights.Count == 0)
        {
            _logger.LogDebug("IP office number rung: {OutcomeCode}, {CandidateCount} number(s)", IpRightNumberMatcher.NoMatchCode, candidates.Count);
            return [];
        }

        foreach (var id in rights.Keys)
        {
            if (await IsSecureAsync(id, ct).ConfigureAwait(false))
            {
                _logger.LogInformation(
                    "IP office number rung: {OutcomeCode}, {RightCount} right(s) named; nothing proposed", SecureCode, rights.Count);
                context.ReportFailedLookup?.Invoke();
                return [];
            }
        }

        ambiguous |= rights.Count > 1;
        var outcome = ambiguous ? IpRightNumberMatcher.AmbiguousCode : IpRightNumberMatcher.MatchedCode;
        _logger.LogInformation(
            "IP office number rung: {OutcomeCode}, {RightCount} right(s) from {CandidateCount} number(s)",
            outcome, rights.Count, candidates.Count);

        return rights
            .Select(r => new RungMatch
            {
                RegardingFieldName = RegardingField,
                Target = new EntityReference(RightTable, r.Key),
                Confidence = ambiguous ? AmbiguousConfidence : MatchConfidence,
                Provenance = $"ip-office-number:{outcome}:{r.Value}",
                Rung = RungKind.IpOfficeNumber,
            })
            .ToList();
    }

    /// <summary>
    /// True unless the right AND its family are explicitly not secure. A flag that comes back absent (a masked column) counts as secure,
    /// as does a right without a family (it cannot be placed): the storage resolver refuses both (<c>secure_flag_unreadable</c>), and a
    /// proposal that storage then refuses would lose the mail. A failed read propagates.
    /// </summary>
    private async Task<bool> IsSecureAsync(Guid rightId, CancellationToken ct)
    {
        var right = await _entities.RetrieveAsync(RightTable, rightId, ["sprk_issecure", "sprk_familyid"], ct).ConfigureAwait(false);
        if (right.GetAttributeValue<bool?>("sprk_issecure") != false)
        {
            return true;
        }

        if (right.GetAttributeValue<EntityReference>("sprk_familyid") is not { } family)
        {
            return true;
        }

        var familyRow = await _entities.RetrieveAsync(FamilyTable, family.Id, ["sprk_issecure"], ct).ConfigureAwait(false);
        return familyRow.GetAttributeValue<bool?>("sprk_issecure") != false;
    }
}
