using System.Collections.Concurrent;
using System.Data;
using System.Globalization;
using System.Net;
using System.ServiceModel;
using Microsoft.Extensions.Options;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Query;
using Spaarke.Dataverse;
using Sprk.Bff.Api.Configuration;
using Sprk.Bff.Api.Infrastructure.Dataverse;
using Sprk.Bff.Api.Infrastructure.Exceptions;
using Sprk.Bff.Api.Services.Communication;
using Sprk.Bff.Api.Services.Communication.Models;
using Sprk.Bff.Api.Services.Notifications;
using Sprk.Bff.Api.Services.Signals.Actions;

namespace Sprk.Bff.Api.Services.SystemAlerts;

/// <summary>
/// The only writer of <c>sprk_systemalert</c> (admin-monitoring-list-r1 FR-02 to FR-07, FR-11, FR-12, FR-20, FR-25): raises and resolves the one
/// row of a problem, and sends the bell of an opening, with an e-mail when the alert is Critical. The rules are
/// <see cref="SystemAlertState"/>; this class reads the row, asks the rules and writes the answer.
/// </summary>
/// <remarks>
/// <para><b>Several servers.</b> The row id is calculated from the key, so of two first raises one create wins; the other finds the id
/// taken, reads that row and counts as a repeat. Every update is conditional on the version read. When the row changed in between, the
/// service reads again and asks the rules again, so an administrator's edit is kept.</para>
/// <para><b>The caller's work is never touched (FR-07, NFR-02).</b> Both calls return normally for every fault, for the caller's own
/// cancellation, and after <see cref="RowTimeLimit"/> also when Dataverse never answers. The log then holds the alert key. The bells and
/// e-mails have <see cref="BellTimeLimit"/> together after that.</para>
/// <para><b>The bell.</b> It follows a confirmed write only, so of several servers one sends it. Who gets it is
/// <see cref="SystemAlertRecipients"/>. A bell that could not be sent is not sent again in the same opening; the row stays (FR-15).</para>
/// <para><b>The e-mail (FR-25).</b> At the same moment and to the same people as the bell, one mail per person, for Critical only. A
/// person's mail starts after that person's bell and outside the places of the bells, so a slow or failed mail holds up no bell.</para>
/// <para><b>No cycle at start.</b> This class takes nothing from the job scheduler: the scheduler's registrations create jobs that use
/// this service. <see cref="CommunicationService"/> is taken from a scope when a mail is due, for the same reason.</para>
/// </remarks>
public sealed class SystemAlertService
{
    /// <summary>The table.</summary>
    public const string EntityLogicalName = "sprk_systemalert";

    /// <summary>The time the reads and writes of one call have together (NFR-02).</summary>
    public static readonly TimeSpan RowTimeLimit = TimeSpan.FromSeconds(10);

    /// <summary>The time all bells and e-mails of one call have together, after the row work (NFR-02).</summary>
    public static readonly TimeSpan BellTimeLimit = TimeSpan.FromSeconds(30);

    /// <summary>How many writes one call tries in all when others change the row at the same time (FR-05).</summary>
    private const int MaxAttempts = 3;

    /// <summary>How many e-mails are sent at the same time: Microsoft Graph takes no more than four requests at once for one mailbox.</summary>
    private const int MaxMailsAtOnce = 4;

    private const string RowVersionColumn = "versionnumber";

    /// <summary>The text of the link to the row, in the bell and in the e-mail.</summary>
    private const string LinkText = "Open the alert";

    /// <summary>The most rows Dataverse returns in one page.</summary>
    private const int PageSize = 5000;

    private static readonly string[] ReadColumns = [SystemAlertColumns.Status, SystemAlertColumns.TimesSeen, RowVersionColumn];

    private readonly IGenericEntityService _entities;
    private readonly IOptionsMonitor<SystemAlertOptions> _options;
    private readonly SystemAlertRecipients _recipients;
    private readonly NotificationService _notifications;
    private readonly IServiceScopeFactory _scopes;
    private readonly IOptions<DataverseOptions> _dataverse;
    private readonly TimeProvider _time;
    private readonly ILogger<SystemAlertService> _logger;

    public SystemAlertService(
        IGenericEntityService entities,
        IOptionsMonitor<SystemAlertOptions> options,
        SystemAlertRecipients recipients,
        NotificationService notifications,
        IServiceScopeFactory scopes,
        IOptions<DataverseOptions> dataverse,
        TimeProvider time,
        ILogger<SystemAlertService> logger)
    {
        _entities = entities;
        _options = options;
        _recipients = recipients;
        _notifications = notifications;
        _scopes = scopes;
        _dataverse = dataverse;
        _time = time;
        _logger = logger;
    }

    /// <summary>
    /// The problem occurred: opens its row, or counts one more on it, and sends the bell, and the e-mail of a Critical alert, when they are due.
    /// Never throws.
    /// </summary>
    /// <param name="subject">What the code asks for. Null for a code without a subject, and for a subject that was refused: then no row is written.</param>
    /// <param name="affected">A total, or null when the alert has no number.</param>
    /// <param name="correlationId">A technical id that leads to the log entry or run.</param>
    /// <param name="firstSeen">When the problem began, for a source that knows it. Null for now.</param>
    public async Task RaiseAsync(
        SystemAlertCode code,
        AlertSubject? subject = null,
        int? affected = null,
        SystemAlertReason? reason = null,
        string? correlationId = null,
        DateTimeOffset? firstSeen = null,
        CancellationToken ct = default)
    {
        var written = await ApplyAsync(
            "raised", code, subject,
            (problem, row) => SystemAlertState.Raise(problem, row, _time.GetUtcNow(), affected, reason, correlationId, firstSeen, _dataverse.Value.EnvironmentUrl),
            ct).ConfigureAwait(false);

        if (written is var (problem, change))
        {
            _logger.LogInformation(
                "System alert {AlertKey} raised, occurrence {TimesSeen} of this opening", problem.Key, change.Columns[SystemAlertColumns.TimesSeen]);

            if (change.BellDue)
            {
                await TellAsync(problem, ct).ConfigureAwait(false);
            }
        }
    }

    /// <summary>The cause is gone: closes the row when it is Open or Acknowledged. Otherwise one read and no write. Never throws.</summary>
    /// <param name="subject">As in <see cref="RaiseAsync"/>.</param>
    public async Task ResolveAsync(SystemAlertCode code, AlertSubject? subject = null, CancellationToken ct = default)
    {
        var written = await ApplyAsync("resolved", code, subject, (_, row) => SystemAlertState.Resolve(row), ct).ConfigureAwait(false);

        if (written is var (problem, _))
        {
            _logger.LogInformation("System alert {AlertKey} resolved", problem.Key);
        }
    }

    /// <summary>
    /// The open and acknowledged rows of <see cref="SystemAlertCode.CommunicationsHeldEmail"/>, by row id (FR-27). Only to decide which of these
    /// same rows to write: nothing about an e-mail is decided from them (FR-19). Unlike the other calls it throws when it cannot read them all.
    /// </summary>
    public async Task<IReadOnlyDictionary<Guid, OpenHeldEmailRow>> ReadOpenHeldEmailRowsAsync(CancellationToken ct = default)
    {
        var query = new QueryExpression(EntityLogicalName)
        {
            ColumnSet = new ColumnSet(
                SystemAlertColumns.Key, SystemAlertColumns.ReasonCode, SystemAlertColumns.CorrelationId, SystemAlertColumns.Affected),
            PageInfo = new PagingInfo { Count = PageSize, PageNumber = 1 },
        };
        query.Criteria.AddCondition(
            SystemAlertColumns.Status, ConditionOperator.In, (int)SystemAlertStatus.Open, (int)SystemAlertStatus.Acknowledged);
        query.Criteria.AddCondition(SystemAlertColumns.Key, ConditionOperator.BeginsWith, AlertSubject.HeldEmailKeyStart);
        query.AddOrder(EntityLogicalName + "id", OrderType.Ascending); // the pages need a fixed order

        var rows = new Dictionary<Guid, OpenHeldEmailRow>();
        while (true)
        {
            using var limit = new CancellationTokenSource(RowTimeLimit, _time);
            using var stop = CancellationTokenSource.CreateLinkedTokenSource(limit.Token, ct);
            var page = await RunUntilAsync(token => _entities.RetrieveMultipleAsync(query, token), stop.Token).ConfigureAwait(false);
            foreach (var row in page.Entities)
            {
                rows[row.Id] = new OpenHeldEmailRow(
                    AlertSubject.HeldEmailOfRow(row.Id, row.GetAttributeValue<string>(SystemAlertColumns.Key)),
                    row.GetAttributeValue<string>(SystemAlertColumns.ReasonCode),
                    row.GetAttributeValue<string>(SystemAlertColumns.CorrelationId),
                    row.GetAttributeValue<int?>(SystemAlertColumns.Affected));
            }

            if (!page.MoreRecords)
            {
                return rows;
            }

            query.PageInfo.PageNumber++;
            query.PageInfo.PagingCookie = page.PagingCookie;
        }
    }

    /// <summary>
    /// One raise or resolve within the time limit. Returns what was written once Dataverse has confirmed it, and null when nothing was:
    /// writing is off, the subject was refused, there was nothing to change, or a fault, which is logged here.
    /// </summary>
    private async Task<(SystemAlertProblem Problem, SystemAlertChange Change)?> ApplyAsync(
        string action,
        SystemAlertCode code,
        AlertSubject? subject,
        Func<SystemAlertProblem, SystemAlertRow?, SystemAlertChange?> decide,
        CancellationToken ct)
    {
        var key = code.Name;
        using var limit = new CancellationTokenSource(RowTimeLimit, _time);
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(limit.Token, ct);
        try
        {
            if (!_options.CurrentValue.Enabled)
            {
                return null;
            }

            if (SystemAlertProblem.For(code, subject) is not { } problem)
            {
                _logger.LogWarning("System alert {AlertCode} not {Action}: its subject was refused", code.Name, action);
                return null;
            }

            key = problem.Key;

            return await RunUntilAsync(token => WriteRowAsync(action, problem, row => decide(problem, row), token), stop.Token)
                .ConfigureAwait(false) is { } change ? (problem, change) : null;
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            _logger.LogWarning("System alert {AlertKey} not {Action}: the caller was cancelled", key, action);
        }
        catch (OperationCanceledException) when (limit.IsCancellationRequested)
        {
            _logger.LogWarning("System alert {AlertKey} not {Action} within {LimitSeconds} s: given up", key, action, RowTimeLimit.TotalSeconds);
        }
        catch (Exception ex)
        {
            _logger.LogWarning("System alert {AlertKey} not {Action}: the row could not be read or written, fault {Fault}", key, action, FaultOf(ex));
        }

        return null;
    }

    /// <summary>
    /// Sends the bell of this opening, and the e-mail when the alert is Critical, to each allowed recipient within <see cref="BellTimeLimit"/>.
    /// The texts are the fixed ones of the alert code, and nothing is read from the row, so what an administrator writes there never reaches a
    /// message (NFR-01). Never throws.
    /// </summary>
    private async Task TellAsync(SystemAlertProblem problem, CancellationToken ct)
    {
        var withMail = problem.Code.Severity == SystemAlertSeverity.Critical;
        var messages = withMail ? "bells and e-mails" : "bells";
        using var limit = new CancellationTokenSource(BellTimeLimit, _time);
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(limit.Token, ct);
        try
        {
            var (bells, mails) = await RunUntilAsync(token => SendAllAsync(problem, withMail, token), stop.Token).ConfigureAwait(false);
            _logger.LogInformation("System alert {AlertKey}: bell sent to {Told} people", problem.Key, bells);
            if (withMail)
            {
                _logger.LogInformation("System alert {AlertKey}: e-mail sent to {Told} people", problem.Key, mails);
            }
        }
        catch (Exception) when (ct.IsCancellationRequested)
        {
            // Any type: NotificationService wraps the cancellation of a bell it was sending.
            _logger.LogWarning("System alert {AlertKey}: not all {Messages} sent, the caller was cancelled", problem.Key, messages);
        }
        catch (Exception) when (limit.IsCancellationRequested)
        {
            _logger.LogWarning(
                "System alert {AlertKey}: not all {Messages} sent within {LimitSeconds} s: given up",
                problem.Key, messages, BellTimeLimit.TotalSeconds);
        }
        catch (Exception ex)
        {
            _logger.LogWarning("System alert {AlertKey}: {Messages} not sent, fault {FaultType}", problem.Key, messages, ex.GetType().Name);
        }
    }

    /// <summary>The bells, and the mails beside them. The people are those <see cref="SystemAlertRecipients.TellEachAsync"/> allows in this one call.</summary>
    private async Task<(int Bells, int Mails)> SendAllAsync(SystemAlertProblem problem, bool withMail, CancellationToken ct)
    {
        var mails = new ConcurrentBag<Task<bool>>();
        var places = new SemaphoreSlim(MaxMailsAtOnce);

        // Read once, by the first mail that is due, so it holds up no bell.
        var receiving = new Lazy<Task<IReadOnlySet<string>?>>(() => _recipients.ReceivingMailboxesAsync(problem.Key, ct));
        var bells = await _recipients.TellEachAsync(
            problem.Key,
            async (userId, sending) =>
            {
                try
                {
                    await SendBellAsync(problem, userId, sending).ConfigureAwait(false);
                }
                finally
                {
                    // Also after a failed bell: the person was allowed. Not awaited here, so it takes no bell's place; for the same reason it
                    // has the token of the whole call and not "sending", which ends with the bells.
                    if (withMail)
                    {
                        mails.Add(Task.Run(() => SendMailAsync(problem, userId, places, receiving, ct), CancellationToken.None));
                    }
                }
            },
            ct).ConfigureAwait(false);

        return (bells, (await Task.WhenAll(mails).ConfigureAwait(false)).Count(sent => sent));
    }

    private Task SendBellAsync(SystemAlertProblem problem, Guid userId, CancellationToken ct) =>
        _notifications.CreateNotificationAsync(
            userId,
            problem.Title,
            problem.Code.WhatToDo,
            category: "error",
            priority: problem.Code.Severity == SystemAlertSeverity.Critical
                ? AppNotificationOptions.Priority.High
                : AppNotificationOptions.Priority.Normal,
            actionUrl: $"/main.aspx?etn={EntityLogicalName}&id={problem.RowId:D}&pagetype=entityrecord",
            actionTitle: LinkText,
            cancellationToken: ct);

    /// <summary>One mail to one allowed person. A fault is logged here and goes no further. True when it was sent.</summary>
    private async Task<bool> SendMailAsync(
        SystemAlertProblem problem, Guid userId, SemaphoreSlim places, Lazy<Task<IReadOnlySet<string>?>> receiving, CancellationToken ct)
    {
        // The id the communication service uses in its own log lines and on its record.
        var correlationId = $"system-alert-{Guid.NewGuid():N}";
        try
        {
            await places.WaitAsync(ct).ConfigureAwait(false);
            try
            {
                if (await receiving.Value.ConfigureAwait(false) is not { } mailboxes
                    || await _recipients.MailAddressOfAsync(problem.Key, userId, mailboxes, ct).ConfigureAwait(false) is not { } address)
                {
                    return false;
                }

                // As for a bell: an answer that came after the time limit must not lead to a message.
                ct.ThrowIfCancellationRequested();
                await using var scope = _scopes.CreateAsyncScope();
                await scope.ServiceProvider.GetRequiredService<CommunicationService>()
                    .SendAsync(MailTo(address, problem, correlationId), cancellationToken: ct).ConfigureAwait(false);
                return true;
            }
            finally
            {
                places.Release();
            }
        }
        catch (Exception) when (ct.IsCancellationRequested)
        {
            // The whole call ended, which TellAsync logs once.
            return false;
        }
        catch (Exception ex)
        {
            _logger.LogWarning(
                "System alert {AlertKey}: e-mail to user {UserId} not sent, fault {Fault}, correlation id {CorrelationId}",
                problem.Key, userId, FaultOf(ex), correlationId);
            return false;
        }
    }

    /// <summary>The mail: from the default sender mailbox to one person, with the texts and the link of the bell.</summary>
    private SendCommunicationRequest MailTo(string address, SystemAlertProblem problem, string correlationId)
    {
        var body = $"<p>{WebUtility.HtmlEncode(problem.Title)}</p><p>{WebUtility.HtmlEncode(problem.Code.WhatToDo)}</p>";
        if (InquiryRecordFacts.AppLink(_dataverse.Value.EnvironmentUrl, EntityLogicalName, problem.RowId) is { } link)
        {
            body += $"<p><a href=\"{WebUtility.HtmlEncode(link)}\">{LinkText}</a></p>";
        }

        body += "<p>Do not reply to this e-mail.</p>";

        return new SendCommunicationRequest
        {
            To = [address],
            Subject = problem.Title,
            Body = body,
            BodyFormat = BodyFormat.HTML,
            SendMode = SendMode.SharedMailbox,
            CorrelationId = correlationId,

            // No copy anywhere: no communication record, whose readers are not those of the list, no Sent Items, no AI indexing or triage.
            SystemMail = new SystemMailOptions { StoredBody = null },
        };
    }

    /// <summary>What the log says about a fault: the Dataverse error code or the code of a refused send, else the exception's type. Never its message (NFR-01).</summary>
    private static string FaultOf(Exception ex)
    {
        for (var e = ex; e is not null; e = e.InnerException)
        {
            if (e is FaultException<OrganizationServiceFault> { Detail: { } detail })
            {
                return $"0x{detail.ErrorCode:X8}";
            }

            if (e is SdapProblemException refused)
            {
                return refused.Code;
            }
        }

        return ex.GetBaseException().GetType().Name;
    }

    /// <summary>
    /// The result of <paramref name="work"/>, or an <see cref="OperationCanceledException"/> as soon as <paramref name="ct"/> ends. Task.Run
    /// and WaitAsync, not the token alone: the call must also come back when a Dataverse call ignores the token or blocks before its first
    /// await.
    /// </summary>
    private static async Task<T> RunUntilAsync<T>(Func<CancellationToken, Task<T>> work, CancellationToken ct)
    {
        var running = Task.Run(() => work(ct), CancellationToken.None);

        // After the limit nobody waits for the work any more; its later fault is observed here.
        _ = running.ContinueWith(
            static finished => _ = finished.Exception,
            CancellationToken.None,
            TaskContinuationOptions.OnlyOnFaulted | TaskContinuationOptions.ExecuteSynchronously,
            TaskScheduler.Default);

        return await running.WaitAsync(ct).ConfigureAwait(false);
    }

    /// <summary>Reads the row, asks <paramref name="decide"/> and writes, again from the read when another writer was first. Null when nothing was written.</summary>
    private async Task<SystemAlertChange?> WriteRowAsync(
        string action, SystemAlertProblem problem, Func<SystemAlertRow?, SystemAlertChange?> decide, CancellationToken ct)
    {
        for (var attempt = 1; attempt <= MaxAttempts; attempt++)
        {
            ct.ThrowIfCancellationRequested();
            var stored = await RetrieveOrNullAsync(problem.RowId, ct).ConfigureAwait(false);
            if (decide(stored is null ? null : ToRow(stored)) is not { } change)
            {
                return null;
            }

            // An answer that came after the time limit must not lead to a write: nobody waits for it, and the problem may be gone by then.
            ct.ThrowIfCancellationRequested();
            try
            {
                if (stored is null)
                {
                    await _entities.CreateAsync(ToNewRow(problem.RowId, change.Columns), ct).ConfigureAwait(false);
                }
                else
                {
                    await _entities.UpdateIfRowVersionMatchesAsync(EntityLogicalName, problem.RowId, RowVersionOf(stored), change.Columns, ct)
                        .ConfigureAwait(false);
                }

                return change;
            }
            catch (DBConcurrencyException)
            {
                // Changed since the read, by an administrator or another server: decide again on the new row.
            }
            catch (Exception ex) when (stored is null && OutboxService.IsDuplicateRow(ex))
            {
                // Another server created the row first: read it and go on as a repeat.
            }
        }

        _logger.LogWarning("System alert {AlertKey} not {Action}: others changed the row {Attempts} times in a row", problem.Key, action, MaxAttempts);
        return null;
    }

    private async Task<Entity?> RetrieveOrNullAsync(Guid rowId, CancellationToken ct)
    {
        try
        {
            return await _entities.RetrieveAsync(EntityLogicalName, rowId, ReadColumns, ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (RecordContainerResolver.IsRecordNotFoundInChain(ex))
        {
            return null;
        }
    }

    private static SystemAlertRow ToRow(Entity stored) => new(
        (SystemAlertStatus?)stored.GetAttributeValue<OptionSetValue>(SystemAlertColumns.Status)?.Value,
        stored.GetAttributeValue<int?>(SystemAlertColumns.TimesSeen) ?? 0);

    /// <summary>The version the update is conditional on. Without one there is no safe write, so this throws and the call is logged.</summary>
    private static string RowVersionOf(Entity stored) =>
        stored.RowVersion
        ?? (stored.Contains(RowVersionColumn) ? Convert.ToString(stored[RowVersionColumn], CultureInfo.InvariantCulture) : null)
        ?? throw new InvalidOperationException("The alert row was read without a row version.");

    private static Entity ToNewRow(Guid rowId, Dictionary<string, object> columns)
    {
        var row = new Entity(EntityLogicalName, rowId);
        foreach (var (column, value) in columns)
        {
            row[column] = value;
        }

        return row;
    }
}

/// <summary>An open row of a held e-mail, as read.</summary>
/// <param name="Subject">The e-mail the row stands for. Null when the row's id is not the one calculated from its key: such a row is never closed.</param>
public sealed record OpenHeldEmailRow(AlertSubject? Subject, string? ReasonCode, string? CorrelationId, int? Affected);
