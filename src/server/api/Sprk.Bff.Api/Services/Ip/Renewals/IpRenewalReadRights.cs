using Spaarke.Dataverse;
using Sprk.Bff.Api.Infrastructure.ExternalAccess;

namespace Sprk.Bff.Api.Services.Ip.Renewals;

/// <summary>
/// spaarke-ip-module-r1: one person's rights on the renewal rows. THE questions that are asked before anything of a renewal row is given to a person: Read on
/// the table (asked first, whether or not there are rows), on every row, and on every field-secured column that is used. The fact document
/// (<see cref="IpFactSource"/>) and the routes about a renewal ask here.
/// </summary>
/// <remarks>
/// <para><b>Asked about the person</b>, whom the caller has identified: the named-principal questions of <see cref="CallerRecordAccessProbe"/>, and
/// <c>MayReadColumnsAsync</c>. For one request or one read: the answers about the table and the columns are kept.</para>
/// <para><b>No answer.</b> The parts throw <see cref="IpFactAccessUnansweredException"/>, as every question of the fact document does. For a route
/// (<see cref="HeldAsync"/>, <see cref="MayWriteAsync"/>) no answer is no.</para>
/// <para><b>Component justification (CLAUDE.md section 11).</b> Existing: the questions were private to <see cref="IpFactSource"/>. Extension: that type reads a
/// whole document, and a route is about one renewal, so they are here for both. Cost of doing nothing: a second copy of them. No registration.</para>
/// <para>Enforced by: <c>IpRenewalReadRightsGuardTests</c>.</para>
/// </remarks>
internal sealed class IpRenewalReadRights
{
    /// <summary>The rows' entity set, for the question whether a person holds Read on one of them.</summary>
    internal const string EntitySet = "sprk_iprenewals";

    /// <summary>The right to read the table, as Dataverse spells it (it compares the case).</summary>
    internal const string ReadPrivilege = "prvRead" + IpRenewalPeriodWriter.Table;

    /// <summary>Whether <paramref name="person"/> may read every one of <paramref name="columns"/> of the renewal rows. No answer throws: it is not "no".</summary>
    internal static Task<bool> MayReadColumnsAsync(
        IGenericEntityService entities, Guid person, IReadOnlyCollection<string> columns, CancellationToken ct) =>
        MayReadColumnsAsync(entities, person, IpRenewalPeriodWriter.Table, columns, ct);

    /// <summary>
    /// The same for <paramref name="table"/>: each column that the table's metadata does not say is open has to be proven (<see cref="ColumnReadProof"/>).
    /// </summary>
    internal static async Task<bool> MayReadColumnsAsync(
        IGenericEntityService entities, Guid person, string table, IReadOnlyCollection<string> columns, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(entities);
        ArgumentNullException.ThrowIfNull(columns);
        var metadata = await entities.GetColumnMetadataAsync(table, ct).ConfigureAwait(false);
        if (metadata is not { Count: > 0 })
            throw new InvalidOperationException("The columns of the table were not answered.");
        var secured = columns.Where(c => metadata.GetValueOrDefault(c)?.IsSecured != false).ToList();
        var proven = await ColumnReadProof.ProvenAsync(
            new SdkColumnReadPermissionSource(entities), person, table, secured, orAdministrator: true, ct).ConfigureAwait(false);
        return secured.All(proven.Contains);
    }

    private readonly CallerRecordAccessProbe _probe;
    private readonly IGenericEntityService _entities;
    private readonly ILogger _logger;
    private readonly string _tag;

    /// <param name="person">The person's <c>systemuserid</c>.</param>
    /// <param name="probe">Asks about the person.</param>
    /// <param name="entities">Reads as the application.</param>
    /// <param name="columns">Every renewal column that is used.</param>
    /// <param name="logger">Takes the Warning of a question about columns that got no answer.</param>
    /// <param name="tag">Names the reader in that Warning.</param>
    internal IpRenewalReadRights(
        Guid person, CallerRecordAccessProbe probe, IGenericEntityService entities, IReadOnlyCollection<string> columns, ILogger logger, string tag)
    {
        ArgumentNullException.ThrowIfNull(columns);
        Person = person;
        _probe = probe ?? throw new ArgumentNullException(nameof(probe));
        _entities = entities ?? throw new ArgumentNullException(nameof(entities));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
        _tag = tag;
        Table = new IpFactSource.OneAnswer(EntitySet,
            ct => _probe.PrincipalHoldsPrivilegeAppOnlyOrUnknownAsync(person, ReadPrivilege, ct));
        Columns = OrNoAnswer(EntitySet, ct => MayReadColumnsAsync(_entities, person, columns, ct));
    }

    internal Guid Person { get; }

    /// <summary>Whether they hold Read on the renewal table.</summary>
    internal IpFactSource.OneAnswer Table { get; }

    /// <summary>Whether they may read every renewal column that is used.</summary>
    internal IpFactSource.OneAnswer Columns { get; }

    /// <summary>Whether they may read every one of <paramref name="columns"/> of <paramref name="table"/>. A fault is no answer.</summary>
    internal IpFactSource.OneAnswer ColumnsOf(string entitySet, string table, IReadOnlyCollection<string> columns) =>
        OrNoAnswer(entitySet, ct => MayReadColumnsAsync(_entities, Person, table, columns, ct));

    private IpFactSource.OneAnswer OrNoAnswer(string entitySet, Func<CancellationToken, Task<bool>> mayRead) => new(entitySet, async ct =>
    {
        try
        {
            return await mayRead(ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            _logger.LogWarning("{Tag}: no answer about the columns | EntitySet: {EntitySet} | ExceptionType: {ExceptionType}", _tag, entitySet, ex.GetType().Name);
            return null;
        }
    });

    /// <summary>The keys of <paramref name="recordsOf"/> whose every record the person may read, in their order. No answer about any of them throws.</summary>
    internal async Task<List<Guid>> WithReadOnAllAsync(
        string entitySet, IReadOnlyList<Guid> owners, IReadOnlyDictionary<Guid, IReadOnlyList<Guid>> recordsOf, CancellationToken ct)
    {
        var answers = await AnswersAsync(entitySet, owners.SelectMany(o => recordsOf[o]).Distinct().ToList(), ct).ConfigureAwait(false);
        return owners.Where(o => recordsOf[o].All(record => answers[record].HasFlag(AccessRights.Read))).ToList();
    }

    /// <summary>
    /// Whether a route may go on for this person: Read on the table, on every renewal row of <paramref name="rightId"/> and on the columns, and Write on the row
    /// <paramref name="changes"/> when the route changes one. Only the ids of the rows are read for this. No answer to a question is no.
    /// </summary>
    /// <exception cref="InvalidOperationException">The rows could not be read, or not all of them; only for a person with Read on the table.</exception>
    internal async Task<bool> HeldAsync(Guid rightId, Guid? changes, CancellationToken ct)
    {
        try
        {
            if (!await Table.GetAsync(ct).ConfigureAwait(false))
                return false;
            var rows = (await IpRenewalHistorySource.ReadRowsAsync(_entities, [rightId], [IpRenewalPeriodWriter.RightColumn], ct).ConfigureAwait(false))
                .Select(row => row.Id).ToHashSet();
            if (changes is { } changed)
                rows.Add(changed);
            var answers = await AnswersAsync(EntitySet, [.. rows], ct).ConfigureAwait(false);
            return answers.Values.All(rights => rights.HasFlag(AccessRights.Read))
                   && (changes is not { } written || answers[written].HasFlag(AccessRights.Write))
                   && await Columns.GetAsync(ct).ConfigureAwait(false);
        }
        catch (IpFactAccessUnansweredException)
        {
            return false;
        }
    }

    /// <summary>Whether the person holds Write on the renewal row now. No answer is no.</summary>
    internal async Task<bool> MayWriteAsync(Guid renewalId, CancellationToken ct) =>
        await _probe.GetPrincipalRightsAppOnlyOrUnknownAsync(Person, EntitySet, renewalId, ct).ConfigureAwait(false) is { } rights
        && rights.HasFlag(AccessRights.Write);

    /// <summary>The person's rights on each of <paramref name="records"/>. Each is asked once, a few at a time, and all are answered before anything is decided, so
    /// the order of the answers changes nothing. No answer about any of them throws.</summary>
    private async Task<IReadOnlyDictionary<Guid, AccessRights>> AnswersAsync(string entitySet, IReadOnlyList<Guid> records, CancellationToken ct)
    {
        var answers = new AccessRights?[records.Count];
        await Parallel.ForEachAsync(Enumerable.Range(0, records.Count),
            new ParallelOptions { MaxDegreeOfParallelism = CallerRecordAccessProbe.MaxConcurrentRecordLookups, CancellationToken = ct },
            async (i, token) => answers[i] = await _probe.GetPrincipalRightsAppOnlyOrUnknownAsync(Person, entitySet, records[i], token).ConfigureAwait(false))
            .ConfigureAwait(false);
        if (Array.IndexOf(answers, null) is var unanswered and >= 0)
            throw new IpFactAccessUnansweredException(entitySet, records[unanswered]);
        return Enumerable.Range(0, records.Count).ToDictionary(i => records[i], i => answers[i]!.Value);
    }
}
