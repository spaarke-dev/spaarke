using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Query;
using Spaarke.Dataverse;
using Sprk.Bff.Api.Services.Ip.Renewals;
using Sprk.Bff.Api.Services.Signals;

namespace Sprk.Bff.Api.Services.Ip;

/// <summary>The rights that <see cref="IpClosedByMistakeReader.RightsWithRecordsAsync"/> found.</summary>
/// <param name="Rights">Each once, the right of the newest record first.</param>
/// <param name="More">There are more records or rights than it goes through.</param>
/// <param name="ChangedNotRead">The records whose action code was changed could not be looked for.</param>
internal sealed record IpRightsWithMistakes(IReadOnlyList<Guid> Rights, bool More, bool ChangedNotRead);

/// <summary>
/// spaarke-ip-module-r1, close a renewal period by hand (slice S2): THE reader of the statements "this period was closed by mistake" that are in force, for
/// everyone who must know that a closed period counts as not settled. When it cannot tell, it throws: an answer is always complete, and "none" always means
/// that there is none.
/// </summary>
/// <remarks>
/// <para><b>How it answers.</b> One query for the records of all the rights (<see cref="IpPeriodCloseRecords.QueryOf"/>) and one for their renewal rows. Then,
/// each only when something needs it: one query for the records at the statement ids computed from the closed rows
/// (<see cref="IpRenewalDecisionRules.StatementIdOf"/>) that the first did not return, whoever wrote them and whatever right they name; one for the statements
/// that a true outcome names and that neither returned; one for a row that a
/// statement names and that is not among the rights' rows; and one for the reinstatements of the rights with a statement in force
/// (<see cref="IpReinstatementReader"/>). Each record is judged by the one trust check. The rule itself is <see cref="IpClosedByMistakeRules"/>.</para>
/// <para><b>A record at the id computed from a closed row</b> is the statement about that row and is judged as one of the row's right, whatever it says it is:
/// trusted, or in force with the code of why it is not.</para>
/// <para><b>A record that a true outcome names</b> is a statement of that true outcome's right, whatever it says it is: once the row was written, its data no longer
/// give the statement's id. A trusted true outcome whose statement's record is not there is listed among <see cref="IpMistakeStatements.SettledNotTrusted"/>
/// (<see cref="StatementNotFoundCode"/>). One that is not trusted settles nothing: it only leads to the statement, which is judged like any other.</para>
/// <para><b>Not trusted.</b> A statement that is not trusted is returned with its code, never left out; one whose facts still give its record's own id and name an
/// earlier row is returned among <see cref="IpMistakeStatements.OfEarlierRows"/>, as a trusted one is. An answer that is not trusted ends nothing. Each is
/// one Warning. A statement that ended is settled only when both its records are trusted; else it is listed apart, with the code.</para>
/// <para><b>What it throws for</b>, each with one Error that carries its code: the Ontology writer's identity is not known; a query fails or fills its page;
/// a record cannot be checked now; the right's reinstatement cannot be read. A reinstatement that is not trusted skips nothing, as for every reader of
/// it.</para>
/// <para><b>Which rights to ask about</b> (<see cref="RightsWithRecordsAsync"/>), for a caller that has no right yet: the administrators' list.</para>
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

    /// <summary>Not a fault of the read: a trusted statement whose row no longer holds the mistake and has no answer, while the right has a true
    /// outcome whose facts cannot be read, so that it cannot be told whether that one answers it.</summary>
    internal const string AnswerNotReadCode = "ip_mistake_read.answer_not_read";

    /// <summary>Not a fault of the read: as <see cref="AnswerNotReadCode"/>, while every true outcome of the right can be read. No route ends a statement this
    /// way: the row was changed directly, or changed after an answer that was recorded and never written on it.</summary>
    internal const string EndedWithoutAnswerCode = "ip_mistake_read.ended_without_answer";

    /// <summary>Not a fault of the read: a trusted true outcome names a statement whose record is not there.</summary>
    internal const string StatementNotFoundCode = "ip_mistake_read.statement_not_found";

    /// <summary>Not a fault of the read: the trusted true outcomes of one statement do not agree (<see cref="IpMistakeAnswerClash"/>). For the administrators' list.</summary>
    internal const string AnswersDifferCode = "ip_mistake_read.answers_differ";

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

    /// <summary>The most records each of the two queries of <see cref="RightsWithRecordsAsync"/> goes through.</summary>
    internal const int MaxRecordsLookedAt = 1000;

    /// <summary>
    /// The rights that a statement "closed by mistake" or a true outcome is about, at most <paramref name="limit"/>: by the record's lookup and by its own facts,
    /// which differ when one of them was changed. Two queries. It judges nothing: <see cref="ReadAsync"/> does. A record whose action code and facts were both
    /// changed is not found.
    /// </summary>
    /// <exception cref="InvalidOperationException">The records, or the Ontology writer's identity, could not be read.</exception>
    /// <exception cref="OperationCanceledException">The caller cancelled.</exception>
    internal async Task<IpRightsWithMistakes> RightsWithRecordsAsync(int limit, CancellationToken ct)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(limit);
        if (await _reinstatements.NewIdentities().OntologyWriterAsync(ct).ConfigureAwait(false) is not { } writer)
            throw NotRead([], WriterUnknownCode);
        var records = (await RecordsAsync([], IpPeriodCloseRecords.QueryOfMistakes(MaxRecordsLookedAt + 1), ct).ConfigureAwait(false)).ToList();
        var more = records.Count > MaxRecordsLookedAt;
        var changedNotRead = false;
        try
        {
            var changed = await RecordsAsync([], IpPeriodCloseRecords.QueryOfMistakesUnderAnotherCode(writer, MaxRecordsLookedAt + 1), ct).ConfigureAwait(false);
            more |= changed.Count > MaxRecordsLookedAt;
            // First: such a record is one that is not trusted.
            records.InsertRange(0, changed);
        }
        catch (NotReadException)
        {
            changedNotRead = true;
        }

        var rights = records
            .SelectMany(r => (Guid?[])[r.GetAttributeValue<EntityReference>(IpReinstatementRecord.RightColumn)?.Id, IpPeriodCloseRecords.StatedFactsOf(r)?.RightId])
            .Where(r => r is { } right && right != Guid.Empty).Select(r => r!.Value).Distinct().ToList();
        return new([.. rights.Take(limit)], more || rights.Count > limit, changedNotRead);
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
        var rows = await RowsAsync(rights, () => IpRenewalHistorySource.ReadRowsAsync(_entities, rights, IpRenewalDecisionWriter.PersonCloseRowColumns, ct), ct)
            .ConfigureAwait(false);
        var rightAtId = RightsByStatementId(rows.Values, rights);
        var others = await RecordsAtAsync(rights, rightAtId.Keys.Except(records.Select(r => r.Id)).ToList(), ct).ConfigureAwait(false);

        static Guid RightOf(Entity record) => record.GetAttributeValue<EntityReference>(IpReinstatementRecord.RightColumn)?.Id ?? Guid.Empty;
        var judgedAnswers = await JudgedAsync(
            records.Where(r => !rightAtId.ContainsKey(r.Id) && IpPeriodCloseRecords.KindOf(r) == IpPeriodRecordKind.TrueOutcome),
            RightOf, rights, identities, ct).ConfigureAwait(false);
        var answers = judgedAnswers.Where(a => a.Code is null && a.Facts is IpTrueOutcomeFacts).Select(a => (a.Row.Id, Facts: (IpTrueOutcomeFacts)a.Facts!)).ToList();

        // The right of each statement that a true outcome names; one that names another right than its own record is about leads nowhere.
        var rightNamed = new Dictionary<Guid, Guid>();
        foreach (var (_, right, facts, _) in judgedAnswers.OrderBy(a => a.Code is not null))
        {
            if (facts is IpTrueOutcomeFacts named && named.RightId == right)
                rightNamed.TryAdd(named.StatementId, right);
        }

        var known = records.Concat(others).ToList();
        known.AddRange(await RecordsAtAsync(rights, rightNamed.Keys.Except(rightAtId.Keys).Except(known.Select(r => r.Id)).ToList(), ct).ConfigureAwait(false));
        Guid RightOfStatement(Entity record) =>
            rightAtId.TryGetValue(record.Id, out var ofRow) ? ofRow : rightNamed.TryGetValue(record.Id, out var named) ? named : RightOf(record);
        var statements = (await JudgedAsync(
                known.Where(r => rightAtId.ContainsKey(r.Id) || rightNamed.ContainsKey(r.Id) || IpPeriodCloseRecords.KindOf(r) == IpPeriodRecordKind.Mistake),
                RightOfStatement, rights, identities, ct).ConfigureAwait(false))
            // A trusted record of another kind is no statement.
            .Select(s => s is { Code: null, Facts: not IpMistakeStatementFacts } ? s with { Facts = null, Code = IpPeriodCloseRecords.OtherActionCode } : s).ToList();
        foreach (var missing in answers.Select(a => a.Facts.StatementId).Except(known.Select(r => r.Id)).ToList())
        {
            _logger.LogWarning("[IP-MISTAKE] statement of a true outcome not found | RightId: {RightId} | RecordId: {RecordId} | Code: {Code}",
                rightNamed[missing], missing, StatementNotFoundCode);
            statements.Add((new Entity(IpReinstatementRecord.Table, missing), rightNamed[missing], null, StatementNotFoundCode));
        }

        if (statements.Count == 0)
            return new IpMistakeStatements([], []);

        var elsewhere = statements.Select(s => s.Facts?.RenewalId).OfType<Guid>().Concat(answers.Select(a => a.Facts.RenewalId))
            .Distinct().Where(renewal => !rows.ContainsKey(renewal)).ToList();
        foreach (var (id, row) in await RowsAsync(
                     rights, () => IpRenewalHistorySource.ReadRowsAtAsync(_entities, elsewhere, IpRenewalDecisionWriter.PersonCloseRowColumns, ct), ct).ConfigureAwait(false))
        {
            rows[id] = row;
        }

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

            // Without its record a statement is not in force. The row was not written with its answer, so only the period is known.
            if (statement.Code == StatementNotFoundCode && written.Count == 0)
            {
                settled.Add(SettledOf(statement, answers.First(a => a.Facts.StatementId == statement.Row.Id).Facts) with
                {
                    NotTrustedCode = statement.Code,
                    NotTrustedId = statement.Row.Id,
                });
            }
            else if (IpClosedByMistakeRules.IsInForce(TrustedFactsOf(statement), row, written))
                inForce.Add(statement);
            else if (IpClosedByMistakeRules.Clash(written, DecidedOnOf) is { Count: > 0 } clash)
                clashes.Add(new IpMistakeAnswerClash(statement.RightId, written[0].Facts.RenewalId, statement.Row.Id, clash));
            else if (written.Count > 0)
                settled.Add(SettledOf(statement, written, DecidedOnOf));
            else if (row is not null && judgedAnswers.FirstOrDefault(a => a.Code is not null && a.RightId == statement.RightId
                         && a.Facts is IpTrueOutcomeFacts facts && facts.StatementId == statement.Row.Id && facts.RenewalId == row.Id) is { Code: { } code } notTrusted)
                settled.Add(SettledOf(statement, notTrusted.Facts!) with { NotTrustedCode = code, NotTrustedId = notTrusted.Row.Id });
            else if (row is not null && TrustedFactsOf(statement) is { } ended)
            {
                var why = judgedAnswers.Any(a => a.RightId == statement.RightId && a.Facts is not IpTrueOutcomeFacts) ? AnswerNotReadCode : EndedWithoutAnswerCode;
                _logger.LogWarning("[IP-MISTAKE] statement ended without an answer to it | RightId: {RightId} | RecordId: {RecordId} | Code: {Code}",
                    statement.RightId, statement.Row.Id, why);
                settled.Add(SettledOf(statement, ended) with { NotTrustedCode = why });
            }
        }

        settled = settled.OrderBy(s => s.SettledOn is null).ThenBy(s => s.SettledOn).ThenBy(s => s.StatementId).ToList();

        // Every right that what is said of a statement comes from: its own record, the true outcomes of its right that name it, and the rows of both.
        IReadOnlyList<Guid> OtherRightsOf((Entity Row, Guid RightId, IpPeriodRecordFacts? Facts, string? Code) statement)
        {
            var from = judgedAnswers.Where(a => a.RightId == statement.RightId && a.Facts is IpTrueOutcomeFacts named && named.StatementId == statement.Row.Id)
                .Append(statement).ToList();
            return from.SelectMany(r => new[]
                {
                    RightOf(r.Row), IpPeriodCloseRecords.StatedFactsOf(r.Row)?.RightId, r.Facts is { } facts ? rows.GetValueOrDefault(facts.RenewalId)?.RightId : null,
                })
                .OfType<Guid>().Where(r => r != Guid.Empty && r != statement.RightId).Distinct().ToList();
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
            OtherRights = statements.DistinctBy(s => s.Row.Id).Select(s => (s.Row.Id, Rights: OtherRightsOf(s))).Where(s => s.Rights.Count > 0)
                .ToDictionary(s => s.Id, s => s.Rights),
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
            SettledOn = answer?.Facts.DecidedOnToWrite ?? written.Max(a => a.Facts.DecidedOnToWrite),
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
        return await RecordsAsync(rights, IpPeriodCloseRecords.QueryOf(rights, writer), ct).ConfigureAwait(false);
    }

    /// <summary>The records at <paramref name="recordIds"/>, whoever wrote them, in one query; none for no id.</summary>
    private async Task<IReadOnlyList<Entity>> RecordsAtAsync(IReadOnlyList<Guid> rights, IReadOnlyCollection<Guid> recordIds, CancellationToken ct) =>
        recordIds.Count == 0 ? [] : await RecordsAsync(rights, IpPeriodCloseRecords.QueryOfRecords(recordIds), ct).ConfigureAwait(false);

    private async Task<IReadOnlyList<Entity>> RecordsAsync(IReadOnlyList<Guid> rights, QueryExpression query, CancellationToken ct)
    {
        try
        {
            return await _entities.RetrieveMultipleAsync(query, ct).ConfigureAwait(false) switch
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

    /// <summary>For each row of <paramref name="rights"/> that a person can have closed: the id of a statement about it as it is now, and the row's right.</summary>
    private static IReadOnlyDictionary<Guid, Guid> RightsByStatementId(IEnumerable<IpRenewalDecisionRow> rows, IReadOnlyList<Guid> rights)
    {
        var ids = new Dictionary<Guid, Guid>();
        foreach (var row in rows)
        {
            if (row is { RightId: { } right, PeriodNumber: { } period } && rights.Contains(right) && IpRenewalDecisionRules.StatementIdOf(row, right, period) is { } id)
                ids[id] = right;
        }

        return ids;
    }

    /// <summary>The records, each with its right (<paramref name="rightOf"/>), what it states (null: cannot be read) and why it is not trusted (null: it
    /// is).</summary>
    private async Task<IReadOnlyList<(Entity Row, Guid RightId, IpPeriodRecordFacts? Facts, string? Code)>> JudgedAsync(
        IEnumerable<Entity> records, Func<Entity, Guid> rightOf, IReadOnlyList<Guid> rights, ApplicationRecordIdentities identities, CancellationToken ct)
    {
        var judged = new List<(Entity Row, Guid RightId, IpPeriodRecordFacts? Facts, string? Code)>();
        foreach (var row in records)
        {
            var right = rightOf(row);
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

    /// <summary>The renewal rows that <paramref name="read"/> answers, by id.</summary>
    private async Task<Dictionary<Guid, IpRenewalDecisionRow>> RowsAsync(IReadOnlyList<Guid> rights, Func<Task<IReadOnlyList<Entity>>> read, CancellationToken ct)
    {
        try
        {
            return (await read().ConfigureAwait(false)).ToDictionary(r => r.Id, IpRenewalDecisionWriter.RowOf);
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            throw NotRead(rights, RowsNotReadCode, ex);
        }
    }

    /// <summary>The skip limit of each of <paramref name="rights"/> (<see cref="IpLastingReinstatement.SkippedThroughPeriod"/>), and nothing of a record.</summary>
    /// <exception cref="InvalidOperationException">A right's reinstatement could not be read.</exception>
    internal Task<IReadOnlyDictionary<Guid, int?>> SkippedThroughAsync(IReadOnlyList<Guid> rights, CancellationToken ct) =>
        SkipLimitsAsync(rights, _reinstatements.NewIdentities(), ct);

    /// <summary>The skip limit of each right (<see cref="IpLastingReinstatement.SkippedThroughPeriod"/>).</summary>
    private async Task<IReadOnlyDictionary<Guid, int?>> SkipLimitsAsync(IReadOnlyList<Guid> rights, ApplicationRecordIdentities identities, CancellationToken ct)
    {
        var limits = new Dictionary<Guid, int?>();
        if (rights.Count == 0)
            return limits;
        foreach (var (right, reinstatement) in await _reinstatements.ReadAsync(rights, identities, IpReinstatementReader.EveryRecord, ct).ConfigureAwait(false))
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
