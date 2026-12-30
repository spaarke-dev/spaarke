using Sprk.Bff.Api.Services.Signals.Billing;

namespace Sprk.Bff.Api.Services.Finance.Resolution;

/// <summary>The Published status of <c>sprk_ratecard</c> (task 017 notes section 4).</summary>
public static class RateCardStatus
{
    /// <summary>statuscode "Published" (statecode 0). Draft is 1, Inactive is 2.</summary>
    public const int Published = 659490000;
}

/// <summary>One <c>sprk_ratecardrate</c> row with the facts of its card that decide whether it applies.</summary>
/// <param name="CardFirmId">The card's firm.</param>
/// <param name="CardPublished">The card's status is Published and the card is active.</param>
/// <param name="ProcedureVersionId">The card's Procedure Version (<c>sprk_ratecard.sprk_procedureversion</c>); <c>null</c> = the card belongs to no version and is never used.</param>
/// <param name="RateActive">The rate row is active (<c>statecode = 0</c>).</param>
/// <param name="TimekeeperId">The timekeeper the rate is for; <c>null</c> = the rate is for a classification.</param>
/// <param name="Classification">The <c>sprk_timekeeperrole</c> option value of a classification rate.</param>
public sealed record RateRow(
    Guid RateId,
    Guid CardId,
    Guid? CardFirmId,
    bool CardPublished,
    Guid? ProcedureVersionId,
    DateOnly? CardEffectiveFrom,
    DateOnly? CardEffectiveTo,
    bool RateActive,
    DateOnly? RateEffectiveFrom,
    DateOnly? RateEffectiveTo,
    Guid? TimekeeperId,
    int? Classification,
    decimal? ApprovedRate,
    decimal? RackRate);

/// <summary>A timekeeper or classification whose Published rates disagree, and the first day they do.</summary>
/// <param name="RateId">One of its rates in force that day, whose name says who or what the rate is for.</param>
/// <param name="CardIds">The cards holding its rates in force that day.</param>
public sealed record RateConflict(Guid? TimekeeperId, int? Classification, DateOnly From, Guid RateId, IReadOnlyList<Guid> CardIds);

/// <summary>The answer of <see cref="RateCardResolver.CheckVersion"/>.</summary>
/// <param name="AnyRate">At least one rate applies on some day of the window.</param>
public sealed record VersionRateCheck(bool AnyRate, IReadOnlyList<RateConflict> Conflicts);

/// <summary>
/// The rate in force for a fee line (FR-23, FR-08; ebilling-r1 085, model 7.1 and 7.3): the approved rate of the Published rate card of the
/// Procedure Version that Procedure resolution (082) chose for the line's work date. Pure and deterministic; the rows come from one read per
/// invoice and the chosen versions from one <see cref="ProcedureResolution"/> per invoice.
/// </summary>
/// <remarks>
/// <para><b>A row applies</b> when its rate is active, its card is Published and active, the card's Procedure Version is one of
/// <c>chosenVersions</c> (the versions 082 chose for THIS line's work date, or the version a record is pinned to), the card is of the
/// invoice's firm, the line date is within both the card's and the rate's effective dates (both ends inclusive; an empty end is open),
/// and the rate is for the matched timekeeper, or for the timekeeper's classification when it names no timekeeper. A card of a version that
/// was not chosen never applies, whatever its dates.</para>
/// <para><b>Precedence.</b> The card's rank decides first, by the resolver's key (Level, -Distance, FirmSpecific): Manual d0 &gt; Manual d1
/// &gt; Firm &gt; All records. The basis decides second (timekeeper before classification). The first tier that has any rate decides; lower
/// tiers are not consulted.</para>
/// <para><b>Disagreement is not resolved by guessing.</b> If the deciding tier holds rates of different amounts (two Published cards of
/// equal rank in force on the same date), the result is <see cref="RateResolutionStatus.Ambiguous"/> and no rate is used. Equal amounts are
/// one rate.</para>
/// <para><b>No rate is not an error.</b> An unmatched timekeeper (no classification to look up), a line without a date, or no card in
/// force gives <see cref="RateResolutionStatus.NotFound"/>, which the caller turns into a reference-missing signal.</para>
/// </remarks>
public static class RateCardResolver
{
    public static RateResolution Resolve(
        IReadOnlyList<RateRow> rows,
        Guid firmId,
        IReadOnlyDictionary<Guid, ProcedureRank> chosenVersions,
        TimekeeperResolution timekeeper,
        DateOnly? lineDate)
    {
        ArgumentNullException.ThrowIfNull(rows);
        ArgumentNullException.ThrowIfNull(chosenVersions);
        ArgumentNullException.ThrowIfNull(timekeeper);

        if (timekeeper.TimekeeperId is not { } timekeeperId)
        {
            return NotFound(RateNotFoundReason.TimekeeperUnmatched);
        }

        if (lineDate is not { } date)
        {
            return NotFound(RateNotFoundReason.LineDateMissing);
        }

        var candidates = new List<(RateRow Row, ProcedureRank Rank, RateBasis Basis)>();
        foreach (var row in rows)
        {
            if (!Applies(row, firmId, chosenVersions, date, out var rank)
                || !TryBasis(row, timekeeperId, timekeeper.Classification, out var basis))
            {
                continue;
            }

            candidates.Add((row, rank, basis));
        }

        if (candidates.Count == 0)
        {
            return NotFound(RateNotFoundReason.NoRateInForce);
        }

        // Tier order: the higher-ranked card first, then timekeeper before classification.
        var best = candidates.OrderByDescending(c => c.Rank).ThenBy(c => c.Basis).First();
        var winners = candidates.Where(c => c.Rank == best.Rank && c.Basis == best.Basis).ToList();

        if (winners.Select(w => w.Row.ApprovedRate).Distinct().Count() > 1)
        {
            return new RateResolution { Status = RateResolutionStatus.Ambiguous };
        }

        var pick = winners.OrderBy(w => w.Row.CardId).ThenBy(w => w.Row.RateId).First();
        return new RateResolution
        {
            Status = RateResolutionStatus.Found,
            ApprovedRate = pick.Row.ApprovedRate,
            RackRate = pick.Row.RackRate,
            RateCardId = pick.Row.CardId,
            RateId = pick.Row.RateId,
            Rank = pick.Rank,
            Basis = pick.Basis,
        };
    }

    /// <summary>
    /// What <see cref="Resolve"/> would answer for the rates of ONE Procedure Version over [<paramref name="firstDay"/>, <paramref name="lastDay"/>]
    /// (both inclusive): whether any line could get a rate, and every timekeeper or classification for which it would answer Ambiguous (ISS-083).
    /// </summary>
    /// <remarks>Asked per timekeeper and per classification, on the first day and on each day a card or rate starts. Those days are enough: two rates
    /// that are both in force on some day are both in force on the later of their starts (or on the first day).</remarks>
    /// <param name="ofCard">Only the conflicts this card has a part in: a rate of it applies on that day and differs from another in force. The
    /// conflict then names that card's rate and the cards in force that day.</param>
    public static VersionRateCheck CheckVersion(
        IReadOnlyList<RateRow> rows, Guid firmId, Guid versionId, DateOnly firstDay, DateOnly lastDay, Guid? ofCard = null)
    {
        ArgumentNullException.ThrowIfNull(rows);
        var chosen = new Dictionary<Guid, ProcedureRank> { [versionId] = default };
        var anyRate = false;
        var conflicts = new List<RateConflict>();
        foreach (var group in rows.GroupBy(r => (r.TimekeeperId, Classification: r.TimekeeperId is null ? r.Classification : null)))
        {
            var ofKey = group.ToList();
            // A classification's rates are asked for a timekeeper who has none of their own (Guid.Empty is nobody's id).
            var timekeeper = new TimekeeperResolution { TimekeeperId = group.Key.TimekeeperId ?? Guid.Empty, Classification = group.Key.Classification };
            var days = ofKey.SelectMany(r => new[] { r.CardEffectiveFrom, r.RateEffectiveFrom })
                .OfType<DateOnly>().Where(d => d > firstDay && d <= lastDay).Append(firstDay).Distinct().Order();
            foreach (var day in days)
            {
                var status = Resolve(ofKey, firmId, chosen, timekeeper, day).Status;
                anyRate |= status != RateResolutionStatus.NotFound;
                if (status == RateResolutionStatus.Ambiguous)
                {
                    var inForce = ofKey.Where(r => Applies(r, firmId, chosen, day, out _)).ToList();
                    var named = ofCard is null ? inForce[0] : inForce.FirstOrDefault(r => r.CardId == ofCard);
                    if (named is null)
                    {
                        continue; // a disagreement among other cards; a later day may bring this card in
                    }

                    conflicts.Add(new RateConflict(
                        group.Key.TimekeeperId, group.Key.Classification, day, named.RateId, inForce.Select(r => r.CardId).Distinct().ToArray()));
                    break; // the first day is enough to name it
                }
            }
        }

        return new VersionRateCheck(anyRate, conflicts);
    }

    private static RateResolution NotFound(RateNotFoundReason reason) =>
        new() { Status = RateResolutionStatus.NotFound, Reason = reason };

    private static bool Applies(
        RateRow row, Guid firmId, IReadOnlyDictionary<Guid, ProcedureRank> chosenVersions, DateOnly date, out ProcedureRank rank)
    {
        rank = default;

        if (!row.RateActive
            || !row.CardPublished
            || row.CardFirmId != firmId
            || row.ApprovedRate is null
            || row.ProcedureVersionId is not { } versionId
            || !chosenVersions.TryGetValue(versionId, out rank)
            || !InForce(date, row.CardEffectiveFrom, row.CardEffectiveTo)
            || !InForce(date, row.RateEffectiveFrom, row.RateEffectiveTo))
        {
            return false;
        }

        return true;
    }

    private static bool TryBasis(RateRow row, Guid timekeeperId, int? classification, out RateBasis basis)
    {
        if (row.TimekeeperId is { } rowTimekeeper)
        {
            basis = RateBasis.Timekeeper;
            return rowTimekeeper == timekeeperId;
        }

        basis = RateBasis.Classification;
        return row.Classification is { } rowClassification && classification == rowClassification;
    }

    private static bool InForce(DateOnly date, DateOnly? from, DateOnly? to) =>
        (from is null || from <= date) && (to is null || date <= to);
}
