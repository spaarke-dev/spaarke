using System.Globalization;
using System.Text.Json;
using Microsoft.Xrm.Sdk;
using Spaarke.Dataverse.Ip;
using Sprk.Bff.Api.Services.Signals.Actions;

namespace Sprk.Bff.Api.Services.Ip.Renewals;

/// <summary>
/// The facts of the record that a right lapsed by a renewal period that was not paid, as the record keeps them in <c>sprk_factsnapshot</c>. A closed list,
/// written by <see cref="ToFactValues"/> and read by <see cref="Parse"/>, side by side so the two agree. Ids, codes, dates and numbers only (ADR-015).
/// </summary>
/// <param name="RenewalId">The period's row.</param>
/// <param name="RowCreatedOn">When that row was created: a row that is deleted and created again for the same period has the same id.</param>
/// <param name="Period">The period's number.</param>
/// <param name="FinalDate">The last day the period could be paid.</param>
/// <param name="RollStated">Whether the rule itself says what a closed day does to that date.</param>
/// <param name="ReleaseId">The release the date was worked out under.</param>
/// <param name="RuleKey">The rule that plans the period.</param>
/// <param name="RuleVersion">That rule's version.</param>
/// <param name="ContentHash">That version's content hash.</param>
internal sealed record IpLapseRecordFacts(
    Guid RenewalId, DateTime RowCreatedOn, int Period, DateOnly FinalDate, bool RollStated, string ReleaseId, string RuleKey, int RuleVersion, string ContentHash)
{
    private const string RenewalIdFact = "renewalId";
    private const string RowCreatedOnFact = "rowCreatedOn";
    private const string PeriodFact = "period";
    private const string FinalDateFact = "finalDate";
    private const string RollStatedFact = "rollStated";
    private const string ReleaseIdFact = "releaseId";
    private const string RuleKeyFact = "ruleKey";
    private const string RuleVersionFact = "ruleVersion";
    private const string ContentHashFact = "contentHash";

    /// <summary>Every fact of the record: which row, then what was worked out for it. A snapshot with another fact, or without one of these, is not read.</summary>
    internal static readonly IReadOnlyList<string> Names =
        [RenewalIdFact, RowCreatedOnFact, PeriodFact, FinalDateFact, RollStatedFact, ReleaseIdFact, RuleKeyFact, RuleVersionFact, ContentHashFact];

    /// <summary>Whether every fact is there and has a value.</summary>
    internal bool IsComplete() =>
        RenewalId != Guid.Empty && RowCreatedOn != default && RowCreatedOn == IpRenewalDecisionKey.ToStoredSecond(RowCreatedOn)
        && Period is >= 1 and <= IpRenewalRowId.MaxPeriod && FinalDate != default && RuleVersion >= 1
        && !string.IsNullOrWhiteSpace(ReleaseId) && !string.IsNullOrWhiteSpace(RuleKey) && !string.IsNullOrWhiteSpace(ContentHash);

    internal IReadOnlyDictionary<string, object?> ToFactValues() => new Dictionary<string, object?>(StringComparer.Ordinal)
    {
        [RenewalIdFact] = RenewalId.ToString("D", CultureInfo.InvariantCulture),
        [RowCreatedOnFact] = IpRenewalDecisionKey.PriorDecidedOnFact(RowCreatedOn),
        [PeriodFact] = Period,
        [FinalDateFact] = FinalDate.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
        [RollStatedFact] = RollStated,
        [ReleaseIdFact] = ReleaseId,
        [RuleKeyFact] = RuleKey,
        [RuleVersionFact] = RuleVersion,
        [ContentHashFact] = ContentHash,
    };

    /// <summary>The facts in a stored snapshot; null when it is not one of this record (a fact more or less, one of another shape, or one without a value).</summary>
    internal static IpLapseRecordFacts? Parse(string? snapshot)
    {
        if (string.IsNullOrWhiteSpace(snapshot))
            return null;
        try
        {
            using var document = JsonDocument.Parse(snapshot);
            var facts = document.RootElement.GetProperty("facts");
            if (!facts.EnumerateObject().Select(f => f.Name).Order(StringComparer.Ordinal).SequenceEqual(Names.Order(StringComparer.Ordinal)))
                return null;

            string Str(string name) => facts.GetProperty(name).GetString() ?? throw new FormatException($"no {name}");

            var read = new IpLapseRecordFacts(
                Guid.ParseExact(Str(RenewalIdFact), "D"),
                IpRenewalDecisionKey.DecidedOnOfFact(Str(RowCreatedOnFact)) ?? throw new FormatException($"{RowCreatedOnFact} is not a date-time"),
                facts.GetProperty(PeriodFact).GetInt32(),
                DateOnly.ParseExact(Str(FinalDateFact), "yyyy-MM-dd", CultureInfo.InvariantCulture),
                facts.GetProperty(RollStatedFact).GetBoolean(),
                Str(ReleaseIdFact),
                Str(RuleKeyFact),
                facts.GetProperty(RuleVersionFact).GetInt32(),
                Str(ContentHashFact));
            return read.IsComplete() ? read : null;
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException or KeyNotFoundException or FormatException)
        {
            return null;
        }
    }
}

/// <summary>What <see cref="IpLapseRecord.CheckAsync"/> says of a record: <see cref="Trusted"/> or <see cref="NotKnown"/>, and no other.</summary>
internal abstract record IpLapseRecordTrust
{
    private IpLapseRecordTrust()
    {
    }

    /// <summary>The record is the application's own, unchanged, and agrees with the right and the row: its facts.</summary>
    internal sealed record Trusted(IpLapseRecordFacts Facts) : IpLapseRecordTrust;

    /// <summary>Nothing is known from the record: neither that the right lapsed nor that it did not.</summary>
    /// <param name="Code">Why, for a log: one of the codes of <see cref="IpLapseRecord"/>.</param>
    internal sealed record NotKnown(string Code) : IpLapseRecordTrust;
}

/// <summary>
/// spaarke-ip-module-r1: THE check of the record that a right lapsed by a renewal period that was not paid, before anyone uses it. It is trusted only when all
/// of this holds: it has the code <see cref="DecisionActionCatalog.IpRenewalLapsedCode"/>; it is about the right asked for and names no person; its facts are
/// the closed list (<see cref="IpLapseRecordFacts"/>); it is about exactly this row (its id and when it was created) and agrees with it on the period and the
/// last payable date; and it passes the shared check of a record the application wrote (<see cref="ApplicationDecisionRecord"/>).
/// </summary>
/// <remarks>
/// <para><b>Read as the application.</b> The caller has decided who may ask. Nothing is logged here; the answer is a code (ADR-015). Nothing writes such a
/// record yet, and nothing calls this check: enforced by <c>IpLapseGuardTests</c>.</para>
/// <para><b>Component justification (CLAUDE.md section 11).</b> Existing: <see cref="ApplicationDecisionRecord"/>, <see cref="IpPeriodCloseRecords"/> and
/// <see cref="IpReinstatementRecord"/>. Extension: the first holds what every such record shares and is used here; the other two are about records that a person
/// confirms, with their own facts. Cost of doing nothing: the check that the fact contract (1.15.0) requires of a lapse record has no place.</para>
/// </remarks>
internal static class IpLapseRecord
{
    internal const string OtherActionCode = "ip_lapse_record.other_action";
    internal const string OtherRightCode = "ip_lapse_record.other_right";
    internal const string UnreadableFactsCode = "ip_lapse_record.unreadable_facts";
    internal const string NamesAPersonCode = "ip_lapse_record.names_a_person";
    internal const string OtherRowCode = "ip_lapse_record.other_row";
    internal const string OtherPeriodCode = "ip_lapse_record.other_period";
    internal const string OtherDateCode = "ip_lapse_record.other_date";
    internal const string NotTheWriterCode = "ip_lapse_record.not_the_writer";
    internal const string OnBehalfCode = "ip_lapse_record.on_behalf";
    internal const string ChangedCode = "ip_lapse_record.changed";
    internal const string UnavailableCode = "ip_lapse_record.unavailable";

    private const string ActionColumn = "sprk_actioncode";
    private const string ConfirmedByColumn = "sprk_confirmedby";
    private const string SnapshotColumn = "sprk_factsnapshot";

    /// <summary>The columns <see cref="CheckAsync"/> reads.</summary>
    internal static readonly string[] Columns =
        [ActionColumn, IpReinstatementRecord.RightColumn, ConfirmedByColumn, SnapshotColumn, .. ApplicationDecisionRecord.Columns];

    /// <summary>The check of <paramref name="record"/>, read with <see cref="Columns"/>, as the lapse of right <paramref name="rightId"/> by
    /// <paramref name="row"/>, read with its <c>createdon</c>. Throws only for the caller's own cancellation.</summary>
    /// <param name="identities">The identities it compares with, looked up once for all the records of one read.</param>
    internal static async Task<IpLapseRecordTrust> CheckAsync(
        Entity record, Guid rightId, IpRenewalDecisionRow row, ApplicationRecordIdentities identities, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(record);
        ArgumentNullException.ThrowIfNull(row);
        var own = Judge(record, rightId, row);
        if (own is not IpLapseRecordTrust.Trusted)
            return own;
        return await ApplicationDecisionRecord.CheckAsync(record, identities, ct).ConfigureAwait(false) switch
        {
            ApplicationDecisionRecordAnswer.Trusted => own,
            ApplicationDecisionRecordAnswer.OtherCreator => new IpLapseRecordTrust.NotKnown(NotTheWriterCode),
            ApplicationDecisionRecordAnswer.CreatedOnBehalf => new IpLapseRecordTrust.NotKnown(OnBehalfCode),
            ApplicationDecisionRecordAnswer.ChangedByAnother => new IpLapseRecordTrust.NotKnown(ChangedCode),
            ApplicationDecisionRecordAnswer.NoBffIdentity => new IpLapseRecordTrust.NotKnown(ApplicationDecisionRecord.NoBffIdentityCode),
            _ => new IpLapseRecordTrust.NotKnown(UnavailableCode),
        };
    }

    /// <summary>What makes the record as read the lapse of <paramref name="rightId"/> by <paramref name="row"/>: Trusted here means only that. Who wrote it is
    /// decided by <see cref="ApplicationDecisionRecord"/>. Pure.</summary>
    private static IpLapseRecordTrust Judge(Entity record, Guid rightId, IpRenewalDecisionRow row)
    {
        IpLapseRecordTrust No(string code) => new IpLapseRecordTrust.NotKnown(code);

        if (!string.Equals(record.GetAttributeValue<string>(ActionColumn), DecisionActionCatalog.IpRenewalLapsedCode, StringComparison.Ordinal))
            return No(OtherActionCode);
        if (rightId == Guid.Empty || record.GetAttributeValue<EntityReference>(IpReinstatementRecord.RightColumn)?.Id != rightId)
            return No(OtherRightCode);
        if (record.GetAttributeValue<EntityReference>(ConfirmedByColumn) is not null)
            return No(NamesAPersonCode);
        if (IpLapseRecordFacts.Parse(record.GetAttributeValue<string>(SnapshotColumn)) is not { } facts)
            return No(UnreadableFactsCode);
        if (row.RightId != rightId || facts.RenewalId != row.Id || !IpRenewalDecisionRules.IsOfThisRow(facts.RowCreatedOn, row))
            return No(OtherRowCode);
        if (facts.Period != row.PeriodNumber)
            return No(OtherPeriodCode);
        return facts.FinalDate == (row.GraceEnd ?? row.DueDate) ? new IpLapseRecordTrust.Trusted(facts) : No(OtherDateCode);
    }
}
