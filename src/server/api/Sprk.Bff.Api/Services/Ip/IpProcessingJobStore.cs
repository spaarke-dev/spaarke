using System.Data;
using System.Globalization;
using System.Runtime.ExceptionServices;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Messages;
using Microsoft.Xrm.Sdk.Query;
using Spaarke.Dataverse;
using Sprk.Bff.Api.Infrastructure.Dataverse;
using Sprk.Bff.Api.Models;
using Sprk.Bff.Api.Services.Access;
using Sprk.Bff.Api.Services.Notifications;
using Sprk.Bff.Api.Services.Rules.Evaluation;
using Sprk.Bff.Api.Services.Signals;

namespace Sprk.Bff.Api.Services.Ip;

/// <summary>The outcome of <see cref="IpProcessingJobStore"/>'s create or read. The default is a refusal.</summary>
public enum IpJobRowOutcome
{
    /// <summary>Nothing was written, or the row found can't be used. The code says why.</summary>
    Refused,

    /// <summary>The row was created by this call.</summary>
    Created,

    /// <summary>The row is there, of the asked job type, created and last modified by this application.</summary>
    Found,

    /// <summary>There is no such row (a read only).</summary>
    Missing,
}

/// <summary>Whether a change landed, by its change request (<see cref="IpProcessingJobStore.ChangeLandedAsync"/>). The default is that it is not known.</summary>
internal enum IpChangeLanding
{
    /// <summary>The row was not read, or can't be used: nothing is known.</summary>
    Unknown,

    /// <summary>The row is there, so the change it was committed with is stored.</summary>
    Landed,

    /// <summary>The row was not there when it was read. That the change will not be stored later follows only where nothing of it can still be on its way.</summary>
    Absent,
}

/// <summary>A usable row: its id, status, row version (the guard of every later write) and content.</summary>
public sealed record IpJobRow(Guid Id, ProcessingJobStatus Status, string RowVersion, string? Content);

/// <summary>One row of the list of open rows: its id, when it was created, whether this application alone wrote it, and only then its content.</summary>
public sealed record IpOpenJobRow(Guid Id, DateTime CreatedOn, bool Trusted, string? Content = null);

/// <summary>One row of the administrators' list (<see cref="IpProcessingJobStore.UnfinishedRowsAsync"/>).</summary>
/// <param name="Usable">Whether this application alone wrote the row and it says that it is open, or closed with a refused right. The content of any other row
/// is not used.</param>
public sealed record IpUnfinishedJobRow(Guid Id, DateTime CreatedOn, ProcessingJobStatus? Status, bool Usable, string? Content);

/// <summary>An answer of <see cref="IpProcessingJobStore"/>.</summary>
/// <param name="Outcome">What happened.</param>
/// <param name="Row">The row, for <see cref="IpJobRowOutcome.Found"/> only.</param>
/// <param name="Code">Why, for <see cref="IpJobRowOutcome.Refused"/> only: a code of <see cref="IpProcessingJobStore"/>.</param>
public sealed record IpJobRowAnswer(IpJobRowOutcome Outcome, IpJobRow? Row = null, string? Code = null);

/// <summary>
/// The IP module's rows in <c>sprk_processingjob</c>: the one place that creates, reads and updates them. Today the change requests of a right's
/// dates, parent or filing type (<see cref="ProcessingJobType.IpFactsChanged"/>, content <see cref="IpFactsChange"/>).
/// </summary>
/// <remarks>
/// <para><b>Owner.</b> The Secure Record owner team, set in the create itself. <see cref="KeepBeforeChangeAsync"/> asks for it; the caller of
/// <see cref="RowForTransaction"/> asks for it and hands it in. No team or several: refused, nothing is written. There is no other source for
/// the owner and no default. Enforced by <c>RecordOwnerAssignmentCensusTests</c> (<c>SecureTeamRunRow</c>).</para>
/// <para><b>Id.</b> Made by the server once per request, before anything is written, and handed in: this class never makes one.</para>
/// <para><b>Trust.</b> A row is used only when this application created it and last modified it (<see cref="RunRecorder.IntegrityOf"/>), and
/// only as the job type it was asked for. Any other row is answered with <see cref="NotTrusted"/> and left as it is.</para>
/// <para><b>Two ways to create.</b> <see cref="RowForTransaction"/> gives the create to a caller that commits it together with the change.
/// <see cref="KeepBeforeChangeAsync"/> writes the row on its own, where there is no such transaction: before the change it is about, or once more after a change
/// whose owner was not settled (<see cref="IpKeyFieldChange"/>).</para>
/// <para><b>Afterwards</b> only the follow-up lists the open rows (<see cref="OpenRowsAsync"/>) and updates one (<see cref="MoveOnAsync"/>: its content and
/// status only, from Pending to Pending, Completed or Failed, conditional on the version read, never its owner). The administrators' list reads what is not finished (<see cref="UnfinishedRowsAsync"/>).</para>
/// <para>Neither the initiator nor an idempotency key is set, so no reader of the other job types can select the row by them.</para>
/// <para>A static class that takes its dependencies, as the other IP writes (ADR-010). A fault is thrown, never answered, but by <see cref="ChangeLandedAsync"/>, which
/// says whether a change landed; <see cref="EnsureLandedAsync"/> judges a write's own fault by it.</para>
/// <para><b>Component justification.</b> <i>Existing</i>: <c>RunRecorder</c>, <c>IntakeRunStore</c> and <c>OnboardingStageRunCreator</c> each
/// write their own job type with their own content and owner. <i>Extension</i>: each belongs to its module and none takes this owner;
/// <c>RecordCreationService</c> refuses the table and takes no owner. <i>Cost of doing nothing</i>: a change of a right's filing date, parent
/// or filing type leaves nothing the follow-up can start from.</para>
/// </remarks>
public static class IpProcessingJobStore
{
    /// <summary>No Secure Record owner team was found. Nothing was written.</summary>
    public const string NoOwnerTeam = "ip_job_row.no_owner_team";

    /// <summary>More than one team or business unit answers to the configured Secure Record names. Nothing was written.</summary>
    public const string SeveralOwnerTeams = "ip_job_row.several_owner_teams";

    /// <summary>A row with the id exists that can't be used: another job type, not written by this application alone, or not readable.</summary>
    public const string NotTrusted = "ip_job_row.not_trusted";

    private const string Table = "sprk_processingjob";
    private const string JobTypeColumn = "sprk_jobtype";
    private const string StatusColumn = "sprk_status";
    private const string ContentColumn = "sprk_payload";
    private const string OwnerColumn = "ownerid";
    private const string CreatedOnColumn = "createdon";
    private const int OpenRowsPage = 5000;

    private static readonly string[] ReadColumns =
    [
        JobTypeColumn, StatusColumn, ContentColumn, "createdby", "modifiedby", "createdonbehalfby", "modifiedonbehalfby", "versionnumber",
    ];

    /// <summary>
    /// Creates a row on its own. A caller that makes the change after it makes it only on <see cref="IpJobRowOutcome.Created"/>, or on
    /// <see cref="IpJobRowOutcome.Found"/> when that row is its own and still open.
    /// </summary>
    /// <remarks>
    /// The one method that creates a row of this store outside a transaction. Why it creates the row itself, instead of through
    /// <c>RecordCreationService</c>: a row of the application's own store, about a change of another record.
    /// </remarks>
    /// <param name="jobType">One of the job types of this store.</param>
    /// <param name="rowId">The row's id, made by the server. The same id is never created twice: an existing row is read and judged.</param>
    /// <param name="content">The row's content (<see cref="IpFactsChange.ToContent"/>).</param>
    /// <exception cref="ArgumentOutOfRangeException">The job type is not one of this store.</exception>
    public static async Task<IpJobRowAnswer> KeepBeforeChangeAsync(
        IGenericEntityService entities, IConfiguration configuration, ProcessingJobType jobType, Guid rowId, string content, CancellationToken ct)
    {
        EnsureOwnRow(jobType, rowId, content);

        var (teamId, refusal) = await SecureChildShareSynchronizer.ResolveSecureOwnerTeamAsync(entities, configuration, ct).ConfigureAwait(false);
        if (teamId is not { } team)
        {
            return new(IpJobRowOutcome.Refused, Code: NoTeamCode(refusal));
        }

        var row = new Entity("sprk_processingjob", rowId)
        {
            [OwnerColumn] = new EntityReference("team", team),
            [JobTypeColumn] = new OptionSetValue((int)jobType),
            ["sprk_name"] = RowName(jobType, rowId),
            [StatusColumn] = new OptionSetValue((int)ProcessingJobStatus.Pending),
            [ContentColumn] = content,
        };
        try
        {
            await entities.CreateAsync(row, ct).ConfigureAwait(false);
            return new(IpJobRowOutcome.Created);
        }
        catch (Exception ex) when (OutboxService.IsDuplicateRow(ex))
        {
            // The id is taken, by an earlier try or by a request at the same moment: what is stored decides.
            var stored = await ReadAsync(entities, jobType, rowId, ct).ConfigureAwait(false);
            if (stored.Outcome == IpJobRowOutcome.Missing)
            {
                throw;
            }

            return stored;
        }
    }

    /// <summary>
    /// The create of a row that the caller commits in one transaction with the change it is about, so both are stored or neither is.
    /// Reads and writes nothing.
    /// </summary>
    /// <param name="rowId">The row's id, made by the server.</param>
    /// <param name="content">The row's content (<see cref="IpFactsChange.ToContent"/>).</param>
    /// <param name="ownerTeam">The Secure Record owner team, as the caller was answered in the same method (<see cref="NoTeamCode"/> without one).</param>
    public static CreateRequest RowForTransaction(Guid rowId, string content, Guid ownerTeam)
    {
        EnsureOwnRow(ProcessingJobType.IpFactsChanged, rowId, content);
        ArgumentOutOfRangeException.ThrowIfEqual(ownerTeam, Guid.Empty);

        return new CreateRequest
        {
            Target = new Entity("sprk_processingjob", rowId)
            {
                [OwnerColumn] = new EntityReference("team", ownerTeam),
                [JobTypeColumn] = new OptionSetValue((int)ProcessingJobType.IpFactsChanged),
                ["sprk_name"] = RowName(ProcessingJobType.IpFactsChanged, rowId),
                [StatusColumn] = new OptionSetValue((int)ProcessingJobStatus.Pending),
                [ContentColumn] = content,
            },
        };
    }

    /// <summary>The code of a refusal without exactly one owner team, from the resolver's own words: it gives none when there is no team.</summary>
    public static string NoTeamCode(string? refusal) => refusal is null ? NoOwnerTeam : SeveralOwnerTeams;

    /// <summary>Reads one row. Found only when it can be used (see the class remarks); a row that can't is refused with <see cref="NotTrusted"/>.</summary>
    /// <exception cref="ArgumentOutOfRangeException">The job type is not one of this store.</exception>
    public static async Task<IpJobRowAnswer> ReadAsync(IGenericEntityService entities, ProcessingJobType jobType, Guid rowId, CancellationToken ct)
    {
        EnsureOwnType(jobType);

        Entity? row;
        try
        {
            row = await entities.RetrieveAsync(Table, rowId, ReadColumns, ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (RecordContainerResolver.IsRecordNotFoundInChain(ex))
        {
            row = null;
        }

        if (row is null)
        {
            return new(IpJobRowOutcome.Missing);
        }

        var app = await entities.GetCurrentIdentityIdAsync(ct).ConfigureAwait(false);
        var status = row.GetAttributeValue<OptionSetValue>(StatusColumn)?.Value;
        var version = row.RowVersion ?? row.GetAttributeValue<long?>("versionnumber")?.ToString(CultureInfo.InvariantCulture);
        if (RunRecorder.IntegrityOf(row, app) != RunIntegrity.Intact
            || row.GetAttributeValue<OptionSetValue>(JobTypeColumn)?.Value != (int)jobType
            || status is not { } known || !Enum.IsDefined((ProcessingJobStatus)known)
            || string.IsNullOrEmpty(version))
        {
            return new(IpJobRowOutcome.Refused, Code: NotTrusted);
        }

        return new(IpJobRowOutcome.Found, new IpJobRow(rowId, (ProcessingJobStatus)known, version, row.GetAttributeValue<string>(ContentColumn)));
    }

    /// <summary>How long <see cref="ChangeLandedAsync"/> waits for its answer.</summary>
    internal static readonly TimeSpan MaxLandingRead = TimeSpan.FromSeconds(30);

    /// <summary>
    /// Whether the change of right <paramref name="rightId"/> that was sent in one transaction with the row <paramref name="changeId"/> (<see cref="RowForTransaction"/>)
    /// is stored: a change of any kind, of the parent or the family too. The row's id is made for one request before it is sent, and the row is created in no other way, so a
    /// row with it is the proof. It is judged as every read of this store judges one, and names the right.
    /// </summary>
    /// <remarks>Asked as the application, with a time limit of its own (<see cref="MaxLandingRead"/>) and with nobody's token: there is none to give. Never throws; what was
    /// not answered is <see cref="IpChangeLanding.Unknown"/>, never <see cref="IpChangeLanding.Absent"/>.</remarks>
    /// <param name="changeId">The id of the change request as it was sent, never one that was looked up.</param>
    internal static async Task<IpChangeLanding> ChangeLandedAsync(
        IGenericEntityService entities, Guid changeId, Guid rightId, TimeProvider clock, ILogger logger)
    {
        string? why;
        try
        {
            using var time = new CancellationTokenSource(MaxLandingRead, clock);
            // The wait ends at the limit, also where the read itself does not end with its token.
            var answer = await ReadAsync(entities, ProcessingJobType.IpFactsChanged, changeId, time.Token).WaitAsync(time.Token).ConfigureAwait(false);
            if (answer.Outcome == IpJobRowOutcome.Missing)
                return IpChangeLanding.Absent;
            if (answer is { Outcome: IpJobRowOutcome.Found, Row: { } row } && IpFactsChange.TryRead(row.Content, out var change) && change!.RightId == rightId)
                return IpChangeLanding.Landed;
            why = answer.Code ?? NotTrusted;
        }
        catch (Exception ex)
        {
            why = ex.GetType().Name;
        }

        logger.LogWarning("[IP-JOB-ROW] {RightId}: whether the change landed is not known, its request was not read | ChangeId: {ChangeId} | Reason: {Reason}",
            rightId, changeId, why);
        return IpChangeLanding.Unknown;
    }

    /// <summary>
    /// After a transaction with the change request <paramref name="changeId"/> was sent and ended in <paramref name="failure"/>, whatever the fault says: returns when the
    /// change is stored all the same (<see cref="ChangeLandedAsync"/>), and the caller goes on as after any other write. Else it throws: <paramref name="failure"/> as it
    /// came, or, for a refusal (<see cref="SaysRefused"/>) whose request could not be read, a fault without a known outcome, so that nobody is told that nothing was
    /// changed. Not for a write that was not sent. For the key-field and the base-date change.
    /// </summary>
    /// <remarks>The Dataverse client sends a transaction once more by itself after a 502 or a 503 (<c>ServiceClient</c>, up to its retry count), and the fault is the one of its last
    /// send. Where an earlier send was stored, the last one can meet the version that one made, or be refused for what somebody else wrote since. So no fault alone says that
    /// nothing was changed. A request that is not there says that the change was not stored when it was read. After a refusal that is taken as
    /// the answer. A version conflict and a taken number (the alternate key) also meet an earlier send that is still on its way, for as long as their cause is there; this is said
    /// of these two only, not of a refusal with a passing cause. After a fault without a known outcome it says nothing.</remarks>
    internal static async Task EnsureLandedAsync(
        Exception failure, Guid changeId, Guid rightId, IGenericEntityService entities, TimeProvider clock, ILogger logger, string logTag, string traceId)
    {
        var landing = await ChangeLandedAsync(entities, changeId, rightId, clock, logger).ConfigureAwait(false);
        if (landing == IpChangeLanding.Landed)
        {
            logger.LogWarning("{Tag} {Id}: the write ended in a fault ({ExceptionType}) and is stored: its change request is there | Code: {Code} | ChangeId: {ChangeId} (traceId={TraceId})",
                logTag, rightId, failure.GetType().Name, LandedAfterFaultCode, changeId, traceId);
            return;
        }

        if (landing == IpChangeLanding.Unknown && SaysRefused(failure))
            throw NotKnownWhetherStored();
        ExceptionDispatchInfo.Throw(failure);
    }

    /// <summary>
    /// After <paramref name="conflict"/>, a refusal of a write that this call sent, of a kind that this write itself can cause (a version conflict, its own row already
    /// there): whether row <paramref name="id"/> holds everything the write gives it. The Dataverse client sends a write once more by itself. <c>true</c>: it is saved,
    /// and the caller goes on as after any other write. <c>false</c>: it is not; a row that is not there holds nothing. <c>null</c>: a row could not be read within
    /// <see cref="MaxLandingRead"/>. Read as the application, the columns written only, with nobody's token. Never throws. For the stage change, the filing-type change
    /// and the close with a Decision Record.
    /// </summary>
    /// <param name="written">The columns as they were sent; <see cref="DBNull.Value"/> is an empty column.</param>
    /// <param name="andAlso">A second row of the same transaction that has to hold its columns too.</param>
    internal static async Task<bool?> HeldAfterConflictAsync(
        Exception conflict, IGenericEntityService entities, string table, Guid id, IReadOnlyDictionary<string, object> written, TimeProvider clock, ILogger logger,
        string logTag, string traceId, (string Table, Guid Id, IReadOnlyDictionary<string, object> Written)? andAlso = null)
    {
        bool held;
        try
        {
            using var time = new CancellationTokenSource(MaxLandingRead, clock);
            held = await RowHoldsAsync(table, id, written, time.Token).ConfigureAwait(false)
                   && (andAlso is not { } also || await RowHoldsAsync(also.Table, also.Id, also.Written, time.Token).ConfigureAwait(false));
        }
        catch (Exception ex)
        {
            logger.LogWarning("{Tag} {Id}: whether the change is stored is not known, the row was not read ({ExceptionType}) (traceId={TraceId})",
                logTag, id, ex.GetType().Name, traceId);
            return null;
        }

        if (held)
        {
            logger.LogWarning("{Tag} {Id}: the write ended in a fault ({ExceptionType}) and the row holds what it gives | Code: {Code} (traceId={TraceId})",
                logTag, id, conflict.GetType().Name, LandedAfterFaultCode, traceId);
        }

        return held;

        async Task<bool> RowHoldsAsync(string rowTable, Guid rowId, IReadOnlyDictionary<string, object> sent, CancellationToken token)
        {
            Entity row;
            try
            {
                // The wait ends at the limit, also where the read itself does not end with its token.
                row = await entities.RetrieveAsync(rowTable, rowId, [.. sent.Keys], token).WaitAsync(token).ConfigureAwait(false)
                      ?? throw new InvalidOperationException("The row was not answered.");
            }
            catch (Exception ex) when (RecordContainerResolver.IsRecordNotFoundInChain(ex))
            {
                return false;
            }

            return sent.All(s => Holds(row.GetAttributeValue<object>(s.Key), s.Value));
        }

        // By meaning: a lookup as read carries a name that the one written does not have, and an empty text can be read as none.
        static bool Holds(object? stored, object sent) => sent switch
        {
            DBNull => stored is null or "",
            EntityReference reference => stored is EntityReference other && other.Id == reference.Id && other.LogicalName == reference.LogicalName,
            OptionSetValue option => stored is OptionSetValue other && other.Value == option.Value,
            string text => string.Equals(stored as string ?? string.Empty, text, StringComparison.Ordinal),
            _ => sent.Equals(stored),
        };
    }

    /// <summary>Whether <paramref name="failure"/> says that a write was refused: a version conflict, a taken key, or a fault that names the refused request.</summary>
    internal static bool SaysRefused(Exception failure) =>
        failure is DBConcurrencyException || SignalWriter.IsConcurrencyVersionMismatch(failure)
        || DataverseServiceClientImpl.IsAlternateKeyDuplicate(failure) || IpKeyFieldChange.TransactionRefused(failure);

    /// <summary>In place of a refusal, where whether the write is stored could not be read. The refusal is not its cause: it would be answered as one.</summary>
    internal static DataverseTransactionException NotKnownWhetherStored() =>
        new("The write was refused, and whether it is stored could not be read.", failedRequestIndex: null, outcomeUnknown: true, inner: null);

    /// <summary>The log code of a write that ended in a fault and is stored.</summary>
    internal const string LandedAfterFaultCode = "ip_key_change.landed_after_fault";

    /// <summary>
    /// The open rows of <paramref name="jobType"/>, oldest first. A row that this application did not create and last modify, or that
    /// does not say when it was created, is listed as not trusted and without its content. For the follow-up only: it reads as the application.
    /// </summary>
    /// <exception cref="ArgumentOutOfRangeException">The job type is not one of this store.</exception>
    public static async Task<IReadOnlyList<IpOpenJobRow>> OpenRowsAsync(IGenericEntityService entities, ProcessingJobType jobType, CancellationToken ct)
    {
        EnsureOwnType(jobType);

        var app = await entities.GetCurrentIdentityIdAsync(ct).ConfigureAwait(false);
        var query = new QueryExpression(Table)
        {
            ColumnSet = new ColumnSet(CreatedOnColumn, ContentColumn, "createdby", "modifiedby", "createdonbehalfby", "modifiedonbehalfby"),
            PageInfo = new PagingInfo { Count = OpenRowsPage, PageNumber = 1 },
        };
        query.Criteria.AddCondition(JobTypeColumn, ConditionOperator.Equal, (int)jobType);
        query.Criteria.AddCondition(StatusColumn, ConditionOperator.Equal, (int)ProcessingJobStatus.Pending);
        query.AddOrder(CreatedOnColumn, OrderType.Ascending);
        query.AddOrder(Table + "id", OrderType.Ascending);

        var open = new List<IpOpenJobRow>();
        while (true)
        {
            var page = await entities.RetrieveMultipleAsync(query, ct).ConfigureAwait(false);
            foreach (var row in page.Entities)
            {
                var createdOn = row.GetAttributeValue<DateTime?>(CreatedOnColumn);
                var trusted = createdOn is not null && RunRecorder.IntegrityOf(row, app) == RunIntegrity.Intact;
                open.Add(new(row.Id, createdOn ?? DateTime.MaxValue, trusted, trusted ? row.GetAttributeValue<string>(ContentColumn) : null));
            }

            if (!page.MoreRecords)
            {
                return open;
            }

            query.PageInfo.PageNumber++;
            query.PageInfo.PagingCookie = page.PagingCookie;
        }
    }

    /// <summary>
    /// What is not finished among the rows of <paramref name="jobType"/>, for the administrators' list: every row that is not closed or that someone else wrote,
    /// oldest first, and the rows closed with a refused right, newest first. Two queries of at most <paramref name="limit"/> rows each; <c>More</c> when there are
    /// more. It reads as the application and writes nothing.
    /// </summary>
    /// <exception cref="ArgumentOutOfRangeException">The job type is not one of this store.</exception>
    public static async Task<(IReadOnlyList<IpUnfinishedJobRow> Rows, bool More)> UnfinishedRowsAsync(
        IGenericEntityService entities, ProcessingJobType jobType, int limit, CancellationToken ct)
    {
        EnsureOwnType(jobType);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(limit);

        var app = await entities.GetCurrentIdentityIdAsync(ct).ConfigureAwait(false);
        if (app == Guid.Empty)
        {
            throw new InvalidOperationException("The application's identity is not known, so no row can be judged.");
        }

        var open = Query(OrderType.Ascending);
        var either = new FilterExpression(LogicalOperator.Or);
        either.AddCondition(StatusColumn, ConditionOperator.NotIn, (int)ProcessingJobStatus.Completed, (int)ProcessingJobStatus.Failed);
        either.AddCondition(StatusColumn, ConditionOperator.Null);
        either.AddCondition("createdby", ConditionOperator.NotEqual, app);
        either.AddCondition("modifiedby", ConditionOperator.NotEqual, app);
        either.AddCondition("createdonbehalfby", ConditionOperator.NotNull);
        either.AddCondition("modifiedonbehalfby", ConditionOperator.NotNull);
        open.Criteria.AddFilter(either);

        var failed = Query(OrderType.Descending);
        failed.Criteria.AddCondition(StatusColumn, ConditionOperator.Equal, (int)ProcessingJobStatus.Failed);

        var rows = new Dictionary<Guid, IpUnfinishedJobRow>();
        var more = false;
        foreach (var query in (QueryExpression[])[open, failed])
        {
            var found = (await entities.RetrieveMultipleAsync(query, ct).ConfigureAwait(false)
                         ?? throw new InvalidOperationException("The rows were not answered.")).Entities;
            more |= found.Count > limit;
            foreach (var row in found.Take(limit))
            {
                var createdOn = row.GetAttributeValue<DateTime?>(CreatedOnColumn);
                var status = (ProcessingJobStatus?)row.GetAttributeValue<OptionSetValue>(StatusColumn)?.Value;
                rows.TryAdd(row.Id, new(row.Id, createdOn ?? DateTime.MaxValue, status,
                    createdOn is not null && status is ProcessingJobStatus.Pending or ProcessingJobStatus.Failed
                        && RunRecorder.IntegrityOf(row, app) == RunIntegrity.Intact,
                    row.GetAttributeValue<string>(ContentColumn)));
            }
        }

        return ([.. rows.Values], more);

        QueryExpression Query(OrderType order)
        {
            var query = new QueryExpression(Table) { ColumnSet = new ColumnSet([.. ReadColumns, CreatedOnColumn]), TopCount = limit + 1 };
            query.Criteria.AddCondition(JobTypeColumn, ConditionOperator.Equal, (int)jobType);
            query.AddOrder(CreatedOnColumn, order);
            query.AddOrder(Table + "id", OrderType.Ascending);
            return query;
        }
    }

    /// <summary>
    /// Gives an open row its new content and status, conditional on the version of <paramref name="row"/>. The row as it is stored now, or <c>null</c> when the
    /// row does not hold what was sent; who changed it is not said. A row that can't be used (see the class remarks) counts as one that does not.
    /// </summary>
    /// <remarks>The Dataverse client sends a write once more by itself, so a version conflict can come from this write itself, where an earlier send of it was
    /// stored. After a conflict the row is read once: with exactly the content and the status that were sent, it is stored. A fault of that read is thrown.</remarks>
    /// <param name="row">The row as read: its status is Pending.</param>
    /// <param name="status">Pending, Completed or Failed.</param>
    /// <exception cref="ArgumentException">The row is not open, the status is another one, or the job type is not one of this store. Nothing was asked or written.</exception>
    public static async Task<IpJobRow?> MoveOnAsync(
        IGenericEntityService entities, ProcessingJobType jobType, IpJobRow row, string content, ProcessingJobStatus status, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(row);
        EnsureOwnRow(jobType, row.Id, content);
        if (row.Status != ProcessingJobStatus.Pending)
            throw new ArgumentException("Only an open row moves on.", nameof(row));
        if (status is not (ProcessingJobStatus.Pending or ProcessingJobStatus.Completed or ProcessingJobStatus.Failed))
            throw new ArgumentOutOfRangeException(nameof(status), status, "A row stays open, or is closed as completed or failed.");

        var fields = new Dictionary<string, object>(StringComparer.Ordinal) { [ContentColumn] = content, [StatusColumn] = new OptionSetValue((int)status) };
        try
        {
            await entities.UpdateIfRowVersionMatchesAsync(Table, row.Id, row.RowVersion, fields, ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is DBConcurrencyException || SignalWriter.IsConcurrencyVersionMismatch(ex))
        {
            var stored = (await ReadAsync(entities, jobType, row.Id, ct).ConfigureAwait(false)).Row;
            return stored is not null && stored.Status == status && string.Equals(stored.Content, content, StringComparison.Ordinal) ? stored : null;
        }

        return (await ReadAsync(entities, jobType, row.Id, ct).ConfigureAwait(false)).Row;
    }

    /// <summary>The row's name: its kind and its id only.</summary>
    private static string RowName(ProcessingJobType jobType, Guid rowId) => string.Create(CultureInfo.InvariantCulture, $"{NameOf(jobType)} {rowId:D}");

    private static void EnsureOwnRow(ProcessingJobType jobType, Guid rowId, string content)
    {
        EnsureOwnType(jobType);
        ArgumentOutOfRangeException.ThrowIfEqual(rowId, Guid.Empty);
        ArgumentException.ThrowIfNullOrWhiteSpace(content);
    }

    private static void EnsureOwnType(ProcessingJobType jobType) => _ = NameOf(jobType);

    /// <summary>The job types of this store, a closed list, and how their rows are named.</summary>
    private static string NameOf(ProcessingJobType jobType) => jobType switch
    {
        ProcessingJobType.IpFactsChanged => "IP facts changed",
        _ => throw new ArgumentOutOfRangeException(nameof(jobType), jobType, "Not a job type of the IP store."),
    };
}
