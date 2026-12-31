using Microsoft.Extensions.Logging;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Query;
using Spaarke.Dataverse;

namespace Spaarke.Rules.Data;

/// <summary>What <see cref="IpReinstatementReader"/> says of a right's lasting reinstatement.</summary>
internal abstract record IpLastingReinstatement
{
    private IpLastingReinstatement()
    {
    }

    /// <summary>
    /// The skip limit: the period up to which an open renewal row no longer counts as open (<see cref="IpRenewalHistory.Judge{T}"/>). It is the highest
    /// lapsed period of all the right's trusted reinstatements, so a period that one of them skipped stays skipped after the next. Null when none states a
    /// period, and for <see cref="NotTrusted"/>. Throws for <see cref="Unavailable"/>: "not read" is not "none", so the caller decides first.
    /// </summary>
    internal abstract int? SkippedThroughPeriod { get; }

    /// <summary>
    /// Every reinstatement record of the right that the read judged, the latest included, newest created first: its id, and its code when it is not trusted
    /// (null: trusted). Empty for <see cref="None"/>. Throws for <see cref="Unavailable"/>, as <see cref="SkippedThroughPeriod"/> does.
    /// </summary>
    internal virtual IReadOnlyList<(Guid RecordId, string? Code)> Records { get; init; } = [];

    /// <summary>The right was never reinstated.</summary>
    internal sealed record None : IpLastingReinstatement
    {
        internal override int? SkippedThroughPeriod => null;
    }

    /// <summary>The latest reinstatement, trusted: its Decision Record's id and its facts.</summary>
    /// <param name="RecordId">The latest record.</param>
    /// <param name="Facts">What that record states.</param>
    /// <param name="Limit">The skip limit, from all the trusted records (<see cref="SkippedThroughPeriod"/>).</param>
    internal sealed record Found(Guid RecordId, IpReinstatementFacts Facts, int? Limit) : IpLastingReinstatement
    {
        internal override int? SkippedThroughPeriod => Limit;

        internal override IReadOnlyList<(Guid RecordId, string? Code)> Records { get; init; } = [(RecordId, null)];

        /// <summary>The older records that are not trusted, each with its code: they add nothing to the limit.</summary>
        internal IReadOnlyList<(Guid RecordId, string Code)> OlderNotTrusted { get; init; } = [];
    }

    /// <summary>The latest reinstatement is not to be used, and why. An older one is never used in its place.</summary>
    /// <param name="RecordId">The Decision Record <paramref name="Code"/> is about: of several, the one created last.</param>
    /// <param name="Code">A code of <see cref="IpReinstatementRecord"/>.</param>
    internal sealed record NotTrusted(Guid RecordId, string Code) : IpLastingReinstatement
    {
        internal override int? SkippedThroughPeriod => null;

        internal override IReadOnlyList<(Guid RecordId, string? Code)> Records { get; init; } = [(RecordId, Code)];
    }

    /// <summary>It could not be read or checked now: not used.</summary>
    /// <param name="LogCode">What is logged beside the general code when the reason is the server's configuration
    /// (<see cref="IpReinstatementTrust.Unavailable"/>); null for a read or a look-up that failed.</param>
    internal sealed record Unavailable(string? LogCode = null) : IpLastingReinstatement
    {
        internal override int? SkippedThroughPeriod =>
            throw new InvalidOperationException("The right's reinstatement was not read; the renewal history cannot be judged.");

        internal override IReadOnlyList<(Guid RecordId, string? Code)> Records =>
            throw new InvalidOperationException("The right's reinstatement was not read; its records are not known.");
    }
}

/// <summary>
/// spaarke-ip-module-r1 task 064 slice R1b: THE reader of a right's lasting reinstatement, for the fact document (<c>IpFactSource</c>) and W3
/// (<c>IpRenewalPeriodWriter</c>) alike. It finds the right's reinstatement records, has each judged by the one trust check
/// (<see cref="IpReinstatementRecord.CheckAsync"/>), and answers with the latest and the skip limit of them all.
/// </summary>
/// <remarks>
/// <para><b>Which records.</b> Of those about the right that the Ontology writer created on behalf of nobody (<see cref="WriterCreatedRecord"/>), the ones
/// that are, or say they are, a reinstatement (<see cref="IpReinstatementFacts.IsCandidate"/>). The query does not select by a column that can be changed
/// afterwards, so a record whose code was changed is still judged, and is not trusted. The right's other decisions are ignored. Accepted limit: a record
/// moved to another right is not found from the first; only administrators and the service role can change these records.</para>
/// <para><b>The latest</b> has the latest date of the office's decision (<c>reinstatedOn</c>); of two with the same date, the one created last. What a
/// record that is not trusted says of its own date proves nothing, so such a record is older than the trusted one only when its date is earlier or the same
/// AND it was created earlier; one whose date cannot be read is never older. When it is not older, the answer is
/// <see cref="IpLastingReinstatement.NotTrusted"/>.</para>
/// <para><b>The skip limit</b> (<see cref="IpLastingReinstatement.SkippedThroughPeriod"/>) comes from every trusted record. An older record that is not
/// trusted adds nothing to it, is logged with its code, and stands in nobody's way.</para>
/// <para><b>Not read</b> (<see cref="IpLastingReinstatement.Unavailable"/>): the writer's identity is not known, the query fails or fills its page, or the
/// check of any of the right's records cannot be decided now. The first three are one Error for each read, whatever the number of rights, with a code of
/// their own (<see cref="WriterUnknownCode"/>, <see cref="QueryFailedCode"/>, <see cref="PageFullCode"/>).</para>
/// <para><b>Read as the application</b>, for a caller that has decided who may ask. Logs ids, codes and the name of an exception's type only (ADR-015).</para>
/// <para><b>Component justification (CLAUDE.md section 11).</b> Existing: <see cref="IpReinstatementRecord"/> (one record at a known id) and
/// <see cref="IpRenewalHistorySource"/> (renewal rows). Extension: the first has no query by right and no "latest"; the second reads another table and is
/// static, and this read needs the server's identities. Cost of doing nothing: the fact document and W3 would each find the reinstatement themselves, and
/// the engine could plan a period that W3 refuses.</para>
/// </remarks>
internal sealed class IpReinstatementReader
{
    /// <summary>Logged when the Ontology writer's identity is not known, so no record can be asked for.</summary>
    internal const string WriterUnknownCode = "ip_reinstate_read.writer_unknown";

    /// <summary>Logged when the query for the records failed or was not answered.</summary>
    internal const string QueryFailedCode = "ip_reinstate_read.query_failed";

    /// <summary>Logged when the records do not fit in one page.</summary>
    internal const string PageFullCode = "ip_reinstate_read.page_full";

    private const string CreatedOnColumn = "createdon";

    private readonly IGenericEntityService _entities;
    private readonly Func<CancellationToken, Task<Guid>> _writerIdentity;
    private readonly IReadOnlySet<Guid> _bffApplicationIds;
    private readonly ILogger<IpReinstatementReader> _logger;

    /// <param name="entities">Reads as the application.</param>
    /// <param name="writerIdentity">The <c>systemuserid</c> of the configured Ontology writer (<c>DecisionRecordWriter.WriterUserIdAsync</c>).</param>
    /// <param name="bffApplicationIds">The BFF's application ids from the server's configuration.</param>
    /// <param name="logger">Takes the one Error of a read that failed.</param>
    public IpReinstatementReader(
        IGenericEntityService entities, Func<CancellationToken, Task<Guid>> writerIdentity, IReadOnlySet<Guid> bffApplicationIds,
        ILogger<IpReinstatementReader> logger)
    {
        _entities = entities ?? throw new ArgumentNullException(nameof(entities));
        _writerIdentity = writerIdentity ?? throw new ArgumentNullException(nameof(writerIdentity));
        _bffApplicationIds = bffApplicationIds ?? throw new ArgumentNullException(nameof(bffApplicationIds));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
    }

    /// <summary>Whether this reader sends its queries over <paramref name="entities"/>, the same object: a run that proved one connection reads over no other.</summary>
    /// <remarks>A check for the construction of what uses this reader. It says nothing about who may read.</remarks>
    internal bool ReadsOver(IGenericEntityService entities) => ReferenceEquals(_entities, entities);

    /// <summary>The identities the trust check compares with, for one read or one batch of reads (<see cref="ReadAsync"/>).</summary>
    internal ApplicationRecordIdentities NewIdentities() => new(_entities, _writerIdentity, _bffApplicationIds);

    /// <summary>The choice of <see cref="ReadAsync"/> that leaves no right out: every right's records are checked. It says nothing about the
    /// trust in a record, which is judged as always.</summary>
    internal static Task<IReadOnlyList<Guid>> EveryRecord(IReadOnlyDictionary<Guid, IReadOnlyList<Guid>> recordsOf) =>
        Task.FromResult<IReadOnlyList<Guid>>(recordsOf.Keys.ToList());

    /// <summary>The lasting reinstatement of each of <paramref name="rightIds"/>, from one query. Every right asked for has an answer, but see <paramref name="mayCheck"/>. Throws only for the
    /// caller's own cancellation, and what <paramref name="mayCheck"/> throws.</summary>
    /// <param name="identities">From <see cref="NewIdentities"/>; a batch passes one to all its reads.</param>
    /// <param name="mayCheck">Given each right's candidate records, the rights whose records may be checked. No record of another right is checked, and that
    /// right has no answer. It is not asked when the records could not be read. This library asks nothing for a person: a read for one passes the BFF's
    /// answer to that question, and a read that leaves no right out says so with <see cref="EveryRecord"/>.</param>
    internal async Task<IReadOnlyDictionary<Guid, IpLastingReinstatement>> ReadAsync(
        IReadOnlyCollection<Guid> rightIds, ApplicationRecordIdentities identities,
        Func<IReadOnlyDictionary<Guid, IReadOnlyList<Guid>>, Task<IReadOnlyList<Guid>>> mayCheck, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(rightIds);
        ArgumentNullException.ThrowIfNull(identities);
        ArgumentNullException.ThrowIfNull(mayCheck);
        var rights = rightIds.Distinct().ToList();
        var answers = new Dictionary<Guid, IpLastingReinstatement>();
        var rows = await RowsAsync(rights, identities, ct).ConfigureAwait(false);
        var candidates = rights.ToDictionary(right => right, right => (rows ?? [])
            .Where(r => r.GetAttributeValue<EntityReference>(IpReinstatementRecord.RightColumn)?.Id == right && IpReinstatementRecord.IsCandidate(r)).ToList());
        if (rows is not null)
        {
            var allowed = await mayCheck(candidates.ToDictionary(c => c.Key, c => (IReadOnlyList<Guid>)c.Value.Select(r => r.Id).ToList())).ConfigureAwait(false);
            rights = rights.Where(allowed.Contains).ToList();
        }

        foreach (var right in rights)
        {
            var records = new List<(Entity Row, IpReinstatementTrust Trust)>();
            foreach (var row in candidates[right])
                records.Add((row, await IpReinstatementRecord.CheckAsync(row, row.Id, right, identities, ct).ConfigureAwait(false)));
            answers[right] = rows is null ? new IpLastingReinstatement.Unavailable() : LatestOf(records);
        }

        return answers;
    }

    /// <summary>One Warning for a reinstatement that is not used, and for each older record that is not: ids and a code; nothing for the other answers.
    /// When the reason is the server's configuration, one Error with that code as well; a read that failed was logged by the reader itself.</summary>
    internal static void LogNotUsed(ILogger logger, Guid rightId, IpLastingReinstatement reinstatement)
    {
        foreach (var (recordId, older) in (reinstatement as IpLastingReinstatement.Found)?.OlderNotTrusted ?? [])
            logger.LogWarning("[IP-REINSTATE] older record not used | RightId: {RightId} | RecordId: {RecordId} | Code: {Code}", rightId, recordId, older);

        if (reinstatement is IpLastingReinstatement.Unavailable { LogCode: { } configuration })
            logger.LogError("[IP-REINSTATE] record not checked | RightId: {RightId} | Code: {Code}", rightId, configuration);

        var code = reinstatement switch
        {
            IpLastingReinstatement.NotTrusted notTrusted => notTrusted.Code,
            IpLastingReinstatement.Unavailable => IpRenewalCodes.ReinstatementUnavailableCode,
            _ => null,
        };
        if (code is not null)
            logger.LogWarning("[IP-REINSTATE] record not used | RightId: {RightId} | Code: {Code}", rightId, code);
    }

    /// <summary>The Ontology writer's records about the rights, each right's other decisions included; null, and one Error that says why, when they cannot
    /// be read now.</summary>
    private async Task<IReadOnlyList<Entity>?> RowsAsync(IReadOnlyList<Guid> rights, ApplicationRecordIdentities identities, CancellationToken ct)
    {
        if (await identities.OntologyWriterAsync(ct).ConfigureAwait(false) is not { } writer)
            return NotRead(rights, WriterUnknownCode);
        try
        {
            var query = new QueryExpression(IpReinstatementRecord.Table) { ColumnSet = new ColumnSet([.. IpReinstatementRecord.Columns, CreatedOnColumn]) };
            query.Criteria.AddCondition(IpReinstatementRecord.RightColumn, ConditionOperator.In, rights.Cast<object>().ToArray());
            WriterCreatedRecord.AddConditions(query.Criteria, writer);
            return await _entities.RetrieveMultipleAsync(query, ct).ConfigureAwait(false) switch
            {
                null => NotRead(rights, QueryFailedCode),
                { MoreRecords: true } => NotRead(rights, PageFullCode),
                var answer => answer.Entities,
            };
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            return NotRead(rights, QueryFailedCode, ex.GetType().Name);
        }
    }

    /// <summary>The one Error of a read that failed. No rows.</summary>
    private IReadOnlyList<Entity>? NotRead(IReadOnlyList<Guid> rights, string code, string exceptionType = "none")
    {
        _logger.LogError("[IP-REINSTATE] records not read | RightIds: {RightIds} | Code: {Code} | ExceptionType: {ExceptionType}",
            string.Join(", ", rights), code, exceptionType);
        return null;
    }

    /// <summary>The answer for one right's judged records (remarks, "The latest"). Pure.</summary>
    private static IpLastingReinstatement LatestOf(IReadOnlyList<(Entity Row, IpReinstatementTrust Trust)> records)
    {
        if (records.Count == 0)
            return new IpLastingReinstatement.None();
        if (records.Any(r => r.Trust is IpReinstatementTrust.Unavailable))
        {
            return new IpLastingReinstatement.Unavailable(
                records.Select(r => (r.Trust as IpReinstatementTrust.Unavailable)?.LogCode).FirstOrDefault(code => code is not null));
        }

        static DateTime? CreatedOn(Entity row) => row.GetAttributeValue<DateTime?>(CreatedOnColumn);
        var latest = records.Where(r => r.Trust is IpReinstatementTrust.Trusted)
            .Select(r => (r.Row.Id, CreatedOn: CreatedOn(r.Row), ((IpReinstatementTrust.Trusted)r.Trust).Facts))
            .OrderByDescending(r => r.Facts.Answers.ReinstatedOn).ThenByDescending(r => r.CreatedOn).ThenByDescending(r => r.Id)
            .Select(r => ((Guid Id, DateTime? CreatedOn, IpReinstatementFacts Facts)?)r).FirstOrDefault();

        // A comparison with a value that is not there is false, so a record that cannot be placed is not older.
        bool IsOlder(Entity row) => latest is { } trusted
            && IpReinstatementRecord.StatedDateOf(row) <= trusted.Facts.Answers.ReinstatedOn && CreatedOn(row) < trusted.CreatedOn;
        var notTrusted = records.Where(r => r.Trust is IpReinstatementTrust.NotTrusted && !IsOlder(r.Row))
            .OrderByDescending(r => CreatedOn(r.Row))
            .Select(r => new IpLastingReinstatement.NotTrusted(r.Row.Id, ((IpReinstatementTrust.NotTrusted)r.Trust).Code)).FirstOrDefault();
        var all = records.OrderByDescending(r => CreatedOn(r.Row)).ThenByDescending(r => r.Row.Id)
            .Select(r => (r.Row.Id, (r.Trust as IpReinstatementTrust.NotTrusted)?.Code)).ToList();
        if (notTrusted is not null)
            return notTrusted with { Records = all };

        // Max of no value is null: a record that found no lapsed period neither adds to the limit nor takes from it.
        return new IpLastingReinstatement.Found(latest!.Value.Id, latest.Value.Facts,
            records.Max(r => (r.Trust as IpReinstatementTrust.Trusted)?.Facts.Answers.LapsedPeriod))
        {
            OlderNotTrusted = records.Where(r => r.Trust is IpReinstatementTrust.NotTrusted)
                .Select(r => (r.Row.Id, ((IpReinstatementTrust.NotTrusted)r.Trust).Code)).ToList(),
            Records = all,
        };
    }
}
