using System.Globalization;
using System.Text.Json;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Query;
using Spaarke.Dataverse;
using Sprk.Bff.Api.Services.Ip.Renewals;
using Sprk.Bff.Api.Services.Signals;
using Sprk.Bff.Api.Services.Signals.Actions;

namespace Sprk.Bff.Api.Services.Ip;

/// <summary>What the person states when a right is reinstated: the request's answers, and what a repeat is compared with.</summary>
/// <param name="StageId">The active stage the right goes to.</param>
/// <param name="ReinstatedOn">The date of the office's decision.</param>
/// <param name="Fee">One of <see cref="Paid"/>, <see cref="NotPaid"/>, <see cref="NotApplicable"/>.</param>
/// <param name="FeeDate">The paid date (<see cref="Paid"/>), or the pay-by or follow-up date (<see cref="NotPaid"/>); null otherwise.</param>
/// <param name="FeeDateKind"><see cref="PayBy"/> or <see cref="FollowUp"/> with <see cref="NotPaid"/>; null otherwise.</param>
/// <param name="LapsedPeriod">The lapsed period the person was shown; null: none was found. It is the one recorded, because a request that shows
/// another than the server finds is refused.</param>
internal sealed record IpReinstatementAnswers(
    Guid StageId, DateOnly ReinstatedOn, string Fee, DateOnly? FeeDate, string? FeeDateKind, int? LapsedPeriod)
{
    internal const string Paid = "PAID";
    internal const string NotPaid = "NOT_PAID";
    internal const string NotApplicable = "NOT_APPLICABLE";
    internal const string PayBy = "PAY_BY";
    internal const string FollowUp = "FOLLOW_UP";

    /// <summary>What is wrong with the answers as a set, in words for the person; null when they fit together. Dates are not compared with today here.</summary>
    internal string? Problem() => this switch
    {
        { StageId: var stage } when stage == Guid.Empty => "'stageId' must be the id of a stage.",
        { Fee: Paid, FeeDate: null } => "'feeDate' is required: the date the fee was paid.",
        { Fee: Paid, FeeDateKind: not null } => "'feeDateKind' is not sent with a fee that was paid.",
        { Fee: NotPaid, FeeDate: null } => "'feeDate' is required: the date to pay by, or to follow up.",
        { Fee: NotPaid, FeeDateKind: not (PayBy or FollowUp) } => "'feeDateKind' must be PAY_BY or FOLLOW_UP.",
        { Fee: NotApplicable } when FeeDate is not null || FeeDateKind is not null => "'feeDate' and 'feeDateKind' are not sent when no fee applies.",
        { Fee: Paid or NotPaid or NotApplicable } => null,
        _ => "'fee' must be PAID, NOT_PAID or NOT_APPLICABLE.",
    };
}

/// <summary>
/// The facts of one reinstatement, as its Decision Record keeps them in <c>sprk_factsnapshot</c>. Written by <see cref="ToFactValues"/> and read by
/// <see cref="Parse"/>, side by side so the two agree. Codes, ids, dates and numbers only (ADR-015).
/// </summary>
/// <param name="RightId">The right reinstated.</param>
/// <param name="RowVersion">Its row version when it was still lapsed; with the right, the record's id (<see cref="IpReinstateDecisionKey"/>).</param>
/// <param name="ClosedReasonBefore">The closed reason it had: always <see cref="IpRenewalDecisionWriter.LapsedClosedReasonCode"/>.</param>
/// <param name="StageCode">The code of the stage it went to.</param>
/// <param name="Answers">What the person stated.</param>
/// <param name="LapsedPeriodOpen">Whether the lapsed period's row was still open; null when none was found.</param>
/// <param name="HasDesignItemRows">Whether the right had renewal rows for design items.</param>
internal sealed record IpReinstatementFacts(
    Guid RightId, string RowVersion, string ClosedReasonBefore, string StageCode, IpReinstatementAnswers Answers, bool? LapsedPeriodOpen,
    bool HasDesignItemRows)
{
    private const string ReinstatedOnFact = "reinstatedOn";

    /// <summary>Whether every fact is there and they fit together.</summary>
    internal bool IsComplete() =>
        RightId != Guid.Empty && !string.IsNullOrWhiteSpace(RowVersion) && !string.IsNullOrWhiteSpace(StageCode)
        && ClosedReasonBefore == IpRenewalDecisionWriter.LapsedClosedReasonCode
        && Answers.Problem() is null && (Answers.LapsedPeriod is null) == (LapsedPeriodOpen is null);

    internal static string Text(DateOnly date) => date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

    internal IReadOnlyDictionary<string, object?> ToFactValues() => new Dictionary<string, object?>(StringComparer.Ordinal)
    {
        ["rightId"] = RightId.ToString("D", CultureInfo.InvariantCulture),
        ["rowVersion"] = RowVersion,
        ["closedReasonBefore"] = ClosedReasonBefore,
        ["stage"] = StageCode,
        ["stageId"] = Answers.StageId.ToString("D", CultureInfo.InvariantCulture),
        [ReinstatedOnFact] = Text(Answers.ReinstatedOn),
        ["fee"] = Answers.Fee,
        ["feeDate"] = Answers.FeeDate is { } date ? Text(date) : null,
        ["feeDateKind"] = Answers.FeeDateKind,
        ["lapsedPeriod"] = Answers.LapsedPeriod,
        ["lapsedPeriodOpen"] = LapsedPeriodOpen,
        ["hasDesignItemRows"] = HasDesignItemRows,
    };

    /// <summary>Whether a Decision Record is, or says it is, a reinstatement: its action code, or a snapshot that names the fact <c>reinstatedOn</c>, which no
    /// other decision's snapshot does. The name is matched with its quotes: a quote inside a value is stored escaped, so the word in free text, quoted or
    /// not, is not the fact. Read as text, so a snapshot that <see cref="Parse"/> cannot read still counts. It says nothing about trust:
    /// <see cref="IpReinstatementRecord.CheckAsync"/> judges every candidate. A record with neither is another decision.</summary>
    internal static bool IsCandidate(string? actionCode, string? snapshot) =>
        string.Equals(actionCode, DecisionActionCatalog.IpReinstateCode, StringComparison.Ordinal)
        || snapshot?.Contains($"\"{ReinstatedOnFact}\"", StringComparison.Ordinal) == true;

    /// <summary>The facts in a stored snapshot; null when it is not one this module writes (a fact left out, of another shape, or not fitting).</summary>
    internal static IpReinstatementFacts? Parse(string? snapshot)
    {
        if (string.IsNullOrWhiteSpace(snapshot))
            return null;
        try
        {
            using var document = JsonDocument.Parse(snapshot);
            var facts = document.RootElement.GetProperty("facts");

            string? Str(string name) => facts.GetProperty(name).GetString();
            DateOnly? Date(string name) => Str(name) is { } text ? DateOnly.ParseExact(text, "yyyy-MM-dd", CultureInfo.InvariantCulture) : null;
            bool? Flag(string name) => facts.GetProperty(name) is { ValueKind: not JsonValueKind.Null } value ? value.GetBoolean() : null;

            var read = new IpReinstatementFacts(
                Guid.ParseExact(Str("rightId") ?? string.Empty, "D"),
                Str("rowVersion") ?? string.Empty,
                Str("closedReasonBefore") ?? string.Empty,
                Str("stage") ?? string.Empty,
                new IpReinstatementAnswers(
                    Guid.ParseExact(Str("stageId") ?? string.Empty, "D"),
                    Date(ReinstatedOnFact) ?? throw new FormatException("no reinstatedOn"),
                    Str("fee") ?? string.Empty,
                    Date("feeDate"),
                    Str("feeDateKind"),
                    facts.GetProperty("lapsedPeriod") is { ValueKind: not JsonValueKind.Null } period ? period.GetInt32() : null),
                Flag("lapsedPeriodOpen"),
                Flag("hasDesignItemRows") ?? throw new FormatException("no hasDesignItemRows"));
            return read.IsComplete() ? read : null;
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException or KeyNotFoundException or FormatException)
        {
            return null;
        }
    }
}

/// <summary>What <see cref="IpReinstatementRecord.ReadAsync"/> found.</summary>
internal abstract record IpReinstatementTrust
{
    private IpReinstatementTrust()
    {
    }

    /// <summary>The record is this module's own and unchanged: its facts, and the person who confirmed it.</summary>
    internal sealed record Trusted(IpReinstatementFacts Facts, Guid ConfirmedBy) : IpReinstatementTrust;

    /// <summary>The record is not to be used, and why (one of the codes of <see cref="IpReinstatementRecord"/>).</summary>
    internal sealed record NotTrusted(string Code) : IpReinstatementTrust;

    /// <summary>The record could not be read or checked now: not used.</summary>
    /// <param name="LogCode">What the reader logs when the reason is the server's configuration (<see cref="ApplicationDecisionRecord.NoBffIdentityCode"/>);
    /// null for a read or a look-up that failed.</param>
    internal sealed record Unavailable(string? LogCode = null) : IpReinstatementTrust;
}

/// <summary>
/// spaarke-ip-module-r1 task 064 slice R1a: THE check of a reinstatement's Decision Record before anyone uses it, for the route's repeat and for the
/// rules engine alike. Trusted only when the record has the reinstatement code, sits at the id computed from the right and the version it states, is
/// about the right asked for, and passes the shared check of a record the application wrote (<see cref="ApplicationDecisionRecord"/>): created by the
/// Ontology writer on behalf of nobody, and changed last by the application. When that cannot be decided now, the answer is
/// <see cref="IpReinstatementTrust.Unavailable"/>: not used, and a retry may answer.
/// </summary>
/// <remarks>
/// <para><b>Read as the application.</b> The caller has decided who may ask. Nothing is logged here; the answer is a code (ADR-015).</para>
/// <para><b>Component justification (CLAUDE.md section 11).</b> Existing: <see cref="IpRenewalDecisionWriter"/>'s check of a renewal record and
/// <see cref="ApplicationDecisionRecord"/>. Extension: the first is about another record's facts and transition; the second holds what every such
/// record shares, and this type adds only its code, right, facts and id. Cost of doing nothing: the route and the engine would each decide what
/// makes this record genuine.</para>
/// </remarks>
internal static class IpReinstatementRecord
{
    internal const string NotFoundCode = "ip_reinstate_record.not_found";
    internal const string OtherActionCode = "ip_reinstate_record.other_action";
    internal const string OtherRightCode = "ip_reinstate_record.other_right";
    internal const string UnreadableFactsCode = "ip_reinstate_record.unreadable_facts";
    internal const string OtherIdCode = "ip_reinstate_record.other_id";
    internal const string NotTheWriterCode = "ip_reinstate_record.not_the_writer";
    internal const string OnBehalfCode = "ip_reinstate_record.on_behalf";
    internal const string ChangedCode = "ip_reinstate_record.changed";

    internal const string Table = "sprk_decisionrecord";
    private const string IdColumn = "sprk_decisionrecordid";
    private const string ActionColumn = "sprk_actioncode";
    internal const string RightColumn = "sprk_regardingipright";
    private const string ConfirmedByColumn = "sprk_confirmedby";
    private const string SnapshotColumn = "sprk_factsnapshot";

    /// <summary>The columns <see cref="CheckAsync"/> reads.</summary>
    internal static readonly string[] Columns =
    [
        ActionColumn, RightColumn, ConfirmedByColumn, SnapshotColumn, .. ApplicationDecisionRecord.Columns,
    ];

    /// <summary>Reads and checks the record at <paramref name="recordId"/> as one of right <paramref name="rightId"/>. Throws only for the caller's own
    /// cancellation.</summary>
    /// <param name="writerIdentity">The <c>systemuserid</c> of the configured Ontology writer (<see cref="DecisionRecordWriter.WriterUserIdAsync"/>).</param>
    /// <param name="bffApplicationIds">The BFF's application ids from the server's configuration (<see cref="ApplicationDecisionRecord.CheckAsync"/>).</param>
    internal static async Task<IpReinstatementTrust> ReadAsync(
        IGenericEntityService entities, Func<CancellationToken, Task<Guid>> writerIdentity, IReadOnlySet<Guid> bffApplicationIds, Guid recordId,
        Guid rightId, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(entities);
        Entity? row;
        try
        {
            var query = new QueryExpression(Table) { ColumnSet = new ColumnSet(Columns), TopCount = 1 };
            query.Criteria.AddCondition(IdColumn, ConditionOperator.Equal, recordId);
            if (await entities.RetrieveMultipleAsync(query, ct).ConfigureAwait(false) is not { } answer)
                return new IpReinstatementTrust.Unavailable();
            row = answer.Entities.FirstOrDefault();
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            return new IpReinstatementTrust.Unavailable();
        }

        if (row is null)
            return new IpReinstatementTrust.NotTrusted(NotFoundCode);

        return await CheckAsync(row, recordId, rightId, new ApplicationRecordIdentities(entities, writerIdentity, bffApplicationIds), ct).ConfigureAwait(false);
    }

    /// <summary>The check of a record that was already read with <see cref="Columns"/>, as the one at <paramref name="recordId"/> and of right
    /// <paramref name="rightId"/>. The one check: <see cref="ReadAsync"/> ends here too. Throws only for the caller's own cancellation.</summary>
    /// <param name="identities">The identities it compares with, looked up once for all the records of one read.</param>
    internal static async Task<IpReinstatementTrust> CheckAsync(
        Entity row, Guid recordId, Guid rightId, ApplicationRecordIdentities identities, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(row);

        // This record's own code, right, facts and id; then the check every application-written record shares.
        var own = Judge(row, recordId, rightId);
        if (own is not IpReinstatementTrust.Trusted)
            return own;
        return await ApplicationDecisionRecord.CheckAsync(row, identities, ct).ConfigureAwait(false) switch
        {
            ApplicationDecisionRecordAnswer.Trusted => own,
            ApplicationDecisionRecordAnswer.OtherCreator => new IpReinstatementTrust.NotTrusted(NotTheWriterCode),
            ApplicationDecisionRecordAnswer.CreatedOnBehalf => new IpReinstatementTrust.NotTrusted(OnBehalfCode),
            ApplicationDecisionRecordAnswer.ChangedByAnother => new IpReinstatementTrust.NotTrusted(ChangedCode),
            ApplicationDecisionRecordAnswer.NoBffIdentity => new IpReinstatementTrust.Unavailable(ApplicationDecisionRecord.NoBffIdentityCode),
            _ => new IpReinstatementTrust.Unavailable(),
        };
    }

    /// <summary><see cref="IpReinstatementFacts.IsCandidate"/> for a record that was read with <see cref="Columns"/>.</summary>
    internal static bool IsCandidate(Entity row)
    {
        ArgumentNullException.ThrowIfNull(row);
        return IpReinstatementFacts.IsCandidate(row.GetAttributeValue<string>(ActionColumn), row.GetAttributeValue<string>(SnapshotColumn));
    }

    /// <summary>The date a record's own facts state, trusted or not; null when they cannot be read.</summary>
    internal static DateOnly? StatedDateOf(Entity row)
    {
        ArgumentNullException.ThrowIfNull(row);
        return IpReinstatementFacts.Parse(row.GetAttributeValue<string>(SnapshotColumn))?.Answers.ReinstatedOn;
    }

    /// <summary>What makes the row as read the reinstatement of <paramref name="rightId"/>: Trusted here means only that. Who wrote it is decided by
    /// <see cref="ApplicationDecisionRecord"/>. Pure.</summary>
    private static IpReinstatementTrust Judge(Entity row, Guid recordId, Guid rightId)
    {
        Guid? Reference(string column) => row.GetAttributeValue<EntityReference>(column)?.Id;
        IpReinstatementTrust No(string code) => new IpReinstatementTrust.NotTrusted(code);

        if (!string.Equals(row.GetAttributeValue<string>(ActionColumn), DecisionActionCatalog.IpReinstateCode, StringComparison.Ordinal))
            return No(OtherActionCode);
        if (rightId == Guid.Empty || Reference(RightColumn) != rightId)
            return No(OtherRightCode);
        if (IpReinstatementFacts.Parse(row.GetAttributeValue<string>(SnapshotColumn)) is not { } facts
            || Reference(ConfirmedByColumn) is not { } confirmedBy || confirmedBy == Guid.Empty)
        {
            return No(UnreadableFactsCode);
        }

        if (facts.RightId != rightId)
            return No(OtherRightCode);
        return row.Id == recordId && recordId == IpReinstateDecisionKey.RecordIdOf(facts.RightId, facts.RowVersion)
            ? new IpReinstatementTrust.Trusted(facts, confirmedBy)
            : No(OtherIdCode);
    }
}
