using Microsoft.Xrm.Sdk;
using Spaarke.Dataverse;
using Sprk.Bff.Api.Services.Ip.Renewals;
using Sprk.Bff.Api.Services.Signals;

namespace Sprk.Bff.Api.Services.Ip;

/// <summary>
/// spaarke-ip-module-r1, close a renewal period by hand (slice S2): THE reader of the statements "this period was closed by mistake" that are in force, for
/// everyone who must know that a closed period counts as not settled. When it cannot tell, it throws: an answer is always complete, and "none" always means
/// that there is none.
/// </summary>
/// <remarks>
/// <para><b>How it answers.</b> One query for the records of all the rights (<see cref="IpPeriodCloseRecords.QueryOf"/>), each judged by the one trust check;
/// one for the renewal rows they name; one for the reinstatements of the rights with a statement in force (<see cref="IpReinstatementReader"/>). The last two
/// are left out when no statement needs them. The rule itself is <see cref="IpClosedByMistakeRules"/>.</para>
/// <para><b>Not trusted.</b> A statement that is not trusted is returned with its code, never left out; one whose facts still give its record's own id and name an
/// earlier row is returned among <see cref="IpMistakeStatements.OfEarlierRows"/>, as a trusted one is. An answer that is not trusted ends nothing. Each is
/// one Warning. A statement that ended is settled only when both its records are trusted; else it is listed apart, with the code.</para>
/// <para><b>What it throws for</b>, each with one Error that carries its code: the Ontology writer's identity is not known; a query fails or fills its page;
/// a record cannot be checked now; the right's reinstatement cannot be read. A reinstatement that is not trusted skips nothing, as for every reader of
/// it.</para>
/// <para><b>Whatever the right's state is</b>, its statements are returned: a closed right's as well.</para>
/// <para><b>Read as the application</b>, for a caller that has decided who may ask. Logs ids, codes and the name of an exception's type only (ADR-015).</para>
/// <para><b>Component justification (CLAUDE.md section 11).</b> Existing: <see cref="IpReinstatementReader"/> and <see cref="IpRenewalHistorySource"/>.
/// Extension: the first answers "the latest" and a skip limit, and says "not read" as an answer; this one reads another record with another rule, and uses the
/// first for its skip limit and its identities. Cost of doing nothing: the fact document, the action list and the completion would each decide for themselves
/// whether a closed period is settled, and could disagree.</para>
/// </remarks>
internal sealed class IpClosedByMistakeReader
{
    internal const string WriterUnknownCode = "ip_mistake_read.writer_unknown";
    internal const string QueryFailedCode = "ip_mistake_read.query_failed";
    internal const string PageFullCode = "ip_mistake_read.page_full";

    /// <summary>A record could not be checked now.</summary>
    internal const string NotCheckedCode = "ip_mistake_read.not_checked";

    /// <summary>The renewal rows could not be read, or not all of them.</summary>
    internal const string RowsNotReadCode = "ip_mistake_read.rows_not_read";

    /// <summary>The reinstatement of a right with a statement in force could not be read or checked.</summary>
    internal const string ReinstatementUnavailableCode = "ip_mistake_read.reinstatement_unavailable";

    private readonly IGenericEntityService _entities;
    private readonly IpReinstatementReader _reinstatements;
    private readonly ILogger<IpClosedByMistakeReader> _logger;

    /// <param name="entities">Reads as the application.</param>
    /// <param name="reinstatements">The skip limit of a right, and the identities the trust check compares with.</param>
    /// <param name="logger">Takes the one Error of a read that failed, and a Warning for a record that is not trusted.</param>
    public IpClosedByMistakeReader(IGenericEntityService entities, IpReinstatementReader reinstatements, ILogger<IpClosedByMistakeReader> logger)
    {
        _entities = entities ?? throw new ArgumentNullException(nameof(entities));
        _reinstatements = reinstatements ?? throw new ArgumentNullException(nameof(reinstatements));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
    }

    /// <summary>The statements in force of <paramref name="rightIds"/>, oldest first. Empty means that there is none.</summary>
    /// <exception cref="InvalidOperationException">It could not be told (remarks).</exception>
    /// <exception cref="OperationCanceledException">The caller cancelled.</exception>
    internal async Task<IReadOnlyList<IpClosedByMistake>> ReadInForceAsync(IReadOnlyCollection<Guid> rightIds, CancellationToken ct) =>
        (await ReadAsync(rightIds, ct).ConfigureAwait(false)).InForce;

    /// <summary><see cref="ReadInForceAsync"/>, with the statements that ended: with a true outcome, or with answers that do not agree.</summary>
    /// <exception cref="InvalidOperationException">It could not be told (remarks).</exception>
    /// <exception cref="OperationCanceledException">The caller cancelled.</exception>
    internal async Task<IpMistakeStatements> ReadAsync(IReadOnlyCollection<Guid> rightIds, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(rightIds);
        var rights = rightIds.Where(r => r != Guid.Empty).Distinct().ToList();
        if (rights.Count == 0)
            return new IpMistakeStatements([], []);

        var identities = _reinstatements.NewIdentities();
        var records = await RecordsAsync(rights, identities, ct).ConfigureAwait(false);
        var statements = await JudgedAsync(records, IpPeriodRecordKind.Mistake, rights, identities, ct).ConfigureAwait(false);
        if (statements.Count == 0)
            return new IpMistakeStatements([], []);
        var judgedAnswers = await JudgedAsync(records, IpPeriodRecordKind.TrueOutcome, rights, identities, ct).ConfigureAwait(false);
        var answers = judgedAnswers.Where(a => a.Code is null && a.Facts is IpTrueOutcomeFacts).Select(a => (a.Row.Id, Facts: (IpTrueOutcomeFacts)a.Facts!)).ToList();

        var rows = await RowsAsync(rights, statements.Select(s => s.Facts?.RenewalId).OfType<Guid>().Concat(answers.Select(a => a.Facts.RenewalId)), ct)
            .ConfigureAwait(false);
        DateTime? DecidedOnOf(Guid renewal) => rows.GetValueOrDefault(renewal)?.DecidedOn;

        var inForce = new List<(Entity Row, Guid RightId, IpPeriodRecordFacts? Facts, string? Code)>();
        var clashes = new List<IpMistakeAnswerClash>();
        var ofEarlierRows = new List<Guid>();
        var settled = new List<IpSettledMistake>();
        foreach (var statement in statements)
        {
            var written = IpClosedByMistakeRules.AnswersWritten(
                statement.Row.Id, statement.Facts?.RenewalId, answers.Where(a => a.Facts.RightId == statement.RightId), DecidedOnOf);
            var row = statement.Facts is { } stated ? rows.GetValueOrDefault(stated.RenewalId) : null;
            // A statement of an earlier row says nothing about the row that is there now: neither in force on it, nor a clash of it. That holds for one
            // that is not trusted as well, while its facts still give its record's own id (JudgedAsync): when the row was created is part of that id.
            if (row is not null && statement.Facts is IpMistakeStatementFacts about && !IpRenewalDecisionRules.IsOfThisRow(about.RowCreatedOn, row))
            {
                ofEarlierRows.Add(statement.Row.Id);
                continue;
            }

            if (IpClosedByMistakeRules.IsInForce(TrustedFactsOf(statement), row, written))
                inForce.Add(statement);
            else if (IpClosedByMistakeRules.Clash(written, DecidedOnOf) is { Count: > 0 } clash)
                clashes.Add(new IpMistakeAnswerClash(statement.RightId, written[0].Facts.RenewalId, statement.Row.Id, clash));
            else if (written.Count > 0)
                settled.Add(SettledOf(statement, written, DecidedOnOf));
            else if (row is not null && judgedAnswers.FirstOrDefault(a => a.Code is not null && a.RightId == statement.RightId
                         && a.Facts is IpTrueOutcomeFacts facts && facts.StatementId == statement.Row.Id && facts.RenewalId == row.Id) is { Code: { } code } notTrusted)
                settled.Add(SettledOf(statement, notTrusted.Facts!) with { NotTrustedCode = code, NotTrustedId = notTrusted.Row.Id });
        }

        var limits = await SkipLimitsAsync(inForce.Select(s => s.RightId).Distinct().ToList(), identities, ct).ConfigureAwait(false);
        return new IpMistakeStatements(
            inForce.Select(s => AnswerOf(s, s.Facts is { } facts ? rows.GetValueOrDefault(facts.RenewalId) : null, limits[s.RightId]))
                .OrderBy(s => s.StatedOn).ThenBy(s => s.StatementId).ToList(),
            clashes)
        {
            OfEarlierRows = ofEarlierRows,
            Settled = settled.Where(s => s.NotTrustedCode is null).ToList(),
            SettledNotTrusted = settled.Where(s => s.NotTrustedCode is not null).ToList(),
        };
    }

    /// <summary>A statement that ended with <paramref name="written"/>, which is not empty and not a clash. For a record that is not trusted the period comes from
    /// the trusted answers alone.</summary>
    private static IpSettledMistake SettledOf(
        (Entity Row, Guid RightId, IpPeriodRecordFacts? Facts, string? Code) statement,
        IReadOnlyList<(Guid RecordId, IpTrueOutcomeFacts Facts)> written, Func<Guid, DateTime?> decidedOnOf)
    {
        var answer = IpClosedByMistakeRules.SettledWith(written, decidedOnOf);
        return SettledOf(statement, written[0].Facts) with
        {
            TrueOutcome = answer?.Facts.TrueOutcome,
            AnswerId = answer?.RecordId,
            NotTrustedCode = statement.Code,
            NotTrustedId = statement.Code is null ? null : statement.Row.Id,
        };
    }

    private static IpSettledMistake SettledOf((Entity Row, Guid RightId, IpPeriodRecordFacts? Facts, string? Code) statement, IpPeriodRecordFacts period) =>
        new(statement.RightId, statement.Row.Id, period.RenewalId, period.DesignItemId, period.PeriodNumber) { MistakenOutcome = TrustedFactsOf(statement)?.MistakenOutcome };

    private static IpMistakeStatementFacts? TrustedFactsOf((Entity Row, Guid RightId, IpPeriodRecordFacts? Facts, string? Code) statement) =>
        statement.Code is null ? (IpMistakeStatementFacts)statement.Facts! : null;

    private static IpClosedByMistake AnswerOf(
        (Entity Row, Guid RightId, IpPeriodRecordFacts? Facts, string? Code) statement, IpRenewalDecisionRow? renewal, int? skippedThroughPeriod) =>
        new(statement.RightId, statement.Row.Id, statement.Row.GetAttributeValue<DateTime?>(IpPeriodCloseRecords.CreatedOnColumn))
        {
            RenewalId = statement.Facts?.RenewalId,
            DesignItemId = statement.Facts?.DesignItemId,
            PeriodNumber = statement.Facts?.PeriodNumber,
            RowCreatedOn = TrustedFactsOf(statement)?.RowCreatedOn,
            MistakenOutcome = TrustedFactsOf(statement)?.MistakenOutcome,
            MistakenDecidedOn = TrustedFactsOf(statement)?.MistakenDecidedOn,
            DueDate = renewal?.DueDate,
            LastPayableDate = renewal?.GraceEnd ?? renewal?.DueDate,
            SkippedByReinstatement = renewal is null ? null : IpRenewalHistory.IsSkipped(renewal, skippedThroughPeriod),
            NotTrustedCode = statement.Code,
        };

    /// <summary>The Ontology writer's records about the rights, their other decisions included.</summary>
    private async Task<IReadOnlyList<Entity>> RecordsAsync(IReadOnlyList<Guid> rights, ApplicationRecordIdentities identities, CancellationToken ct)
    {
        if (await identities.OntologyWriterAsync(ct).ConfigureAwait(false) is not { } writer)
            throw NotRead(rights, WriterUnknownCode);
        try
        {
            return await _entities.RetrieveMultipleAsync(IpPeriodCloseRecords.QueryOf(rights, writer), ct).ConfigureAwait(false) switch
            {
                null => throw NotRead(rights, QueryFailedCode),
                { MoreRecords: true } => throw NotRead(rights, PageFullCode),
                var answer => answer.Entities,
            };
        }
        catch (Exception ex) when (ex is not NotReadException && (ex is not OperationCanceledException || !ct.IsCancellationRequested))
        {
            throw NotRead(rights, QueryFailedCode, ex);
        }
    }

    /// <summary>The records of one kind, each with its right, what it states (null: cannot be read) and why it is not trusted (null: it is).</summary>
    private async Task<IReadOnlyList<(Entity Row, Guid RightId, IpPeriodRecordFacts? Facts, string? Code)>> JudgedAsync(
        IReadOnlyList<Entity> records, IpPeriodRecordKind kind, IReadOnlyList<Guid> rights, ApplicationRecordIdentities identities, CancellationToken ct)
    {
        var judged = new List<(Entity Row, Guid RightId, IpPeriodRecordFacts? Facts, string? Code)>();
        foreach (var row in records.Where(r => IpPeriodCloseRecords.KindOf(r) == kind))
        {
            var right = row.GetAttributeValue<EntityReference>(IpReinstatementRecord.RightColumn)?.Id ?? Guid.Empty;
            switch (await IpPeriodCloseRecords.CheckAsync(row, right, identities, ct).ConfigureAwait(false))
            {
                case IpPeriodRecordTrust.Trusted trusted:
                    judged.Add((row, right, trusted.Facts, null));
                    break;
                case IpPeriodRecordTrust.NotTrusted notTrusted:
                    _logger.LogWarning("[IP-MISTAKE] record not trusted | RightId: {RightId} | RecordId: {RecordId} | Code: {Code}", right, row.Id, notTrusted.Code);
                    // Its facts name a period only while the record's id is still the one they give: changed facts would show it on another period.
                    var stated = IpPeriodCloseRecords.StatedFactsOf(row);
                    judged.Add((row, right, stated?.RecordId == row.Id ? stated : null, notTrusted.Code));
                    break;
                case var unavailable:
                    throw NotRead(rights, (unavailable as IpPeriodRecordTrust.Unavailable)?.LogCode ?? NotCheckedCode);
            }
        }

        return judged;
    }

    /// <summary>The renewal rows of <paramref name="renewals"/> by id, as the application; one that is not there is left out.</summary>
    private async Task<IReadOnlyDictionary<Guid, IpRenewalDecisionRow>> RowsAsync(IReadOnlyList<Guid> rights, IEnumerable<Guid> renewals, CancellationToken ct)
    {
        try
        {
            return (await IpRenewalHistorySource.ReadRowsAtAsync(_entities, renewals.Distinct().ToList(), IpRenewalDecisionWriter.PersonCloseRowColumns, ct)
                    .ConfigureAwait(false))
                .ToDictionary(r => r.Id, IpRenewalDecisionWriter.RowOf);
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            throw NotRead(rights, RowsNotReadCode, ex);
        }
    }

    /// <summary>The skip limit of each right (<see cref="IpLastingReinstatement.SkippedThroughPeriod"/>).</summary>
    private async Task<IReadOnlyDictionary<Guid, int?>> SkipLimitsAsync(IReadOnlyList<Guid> rights, ApplicationRecordIdentities identities, CancellationToken ct)
    {
        var limits = new Dictionary<Guid, int?>();
        if (rights.Count == 0)
            return limits;
        foreach (var (right, reinstatement) in await _reinstatements.ReadAsync(rights, identities, ct).ConfigureAwait(false))
        {
            IpReinstatementReader.LogNotUsed(_logger, right, reinstatement);
            limits[right] = reinstatement is IpLastingReinstatement.Unavailable
                ? throw NotRead([right], ReinstatementUnavailableCode)
                : reinstatement.SkippedThroughPeriod;
        }

        return limits;
    }

    /// <summary>The one Error of a read that cannot answer, and the exception for the caller; the fault itself is in neither (ADR-015).</summary>
    private NotReadException NotRead(IReadOnlyList<Guid> rights, string code, Exception? fault = null)
    {
        _logger.LogError("[IP-MISTAKE] statements not read | RightIds: {RightIds} | Code: {Code} | ExceptionType: {ExceptionType}",
            string.Join(", ", rights), code, fault?.GetType().Name ?? "none");
        return new NotReadException(code);
    }

    private sealed class NotReadException(string code)
        : InvalidOperationException($"Whether a renewal period is stated as closed by mistake could not be read ({code}).");
}
