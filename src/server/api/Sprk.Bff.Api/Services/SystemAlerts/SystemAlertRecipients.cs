using System.Net.Mail;
using Microsoft.Extensions.Options;
using Spaarke.Dataverse;
using Sprk.Bff.Api.Infrastructure.ExternalAccess;
using Sprk.Bff.Api.Services.Communication;
using Sprk.Bff.Api.Services.Finance;
using Sprk.Bff.Api.Services.Identity;
using Sprk.Bff.Api.Services.Rules.Execution.Outcomes.Notify;

namespace Sprk.Bff.Api.Services.SystemAlerts;

/// <summary>
/// Who is told about a system alert (admin-monitoring-list-r1 FR-13 to FR-15): the members of the administrator group
/// (<see cref="SystemAlertOptions.AdministratorTeamId"/>) who, asked right before they are told, are enabled, internal and hold Read on
/// <c>sprk_systemalert</c>.
/// </summary>
/// <remarks>
/// <para><b>Nobody else.</b> A group that cannot be used, or none in the settings, means that nobody is told; there is no fallback. For one
/// person "no", "no answer" and a fault all mean: not told. No answer is kept for a later call.</para>
/// <para><b>The group is only read.</b> <see cref="NoticeGroups"/> has the rules for the group and its size limit. Being a member gives no
/// access to the list, which is why Read is asked for each person.</para>
/// <para><b>E-mail (FR-25).</b> <see cref="MailAddressOfAsync"/> gives the address of a person who was allowed. It makes no choice of people.</para>
/// <para><b>Logs</b> hold the alert key, codes, user ids and totals. Of a fault only the type is logged.</para>
/// </remarks>
public sealed class SystemAlertRecipients
{
    /// <summary>The right to read the list, as Dataverse spells it (it compares the case).</summary>
    public const string ReadPrivilege = "prvRead" + SystemAlertService.EntityLogicalName;

    /// <summary>How many people are handled at the same time, so that one slow answer does not use up the time of the others.</summary>
    private const int MaxAtOnce = 8;

    private readonly IGenericEntityService _entities;
    private readonly IConfiguration _configuration;
    private readonly IOptionsMonitor<SystemAlertOptions> _options;
    private readonly ISystemUserIdentityResolver _identities;
    private readonly IServiceScopeFactory _scopes;
    private readonly ILogger<SystemAlertRecipients> _logger;

    public SystemAlertRecipients(
        IGenericEntityService entities,
        IConfiguration configuration,
        IOptionsMonitor<SystemAlertOptions> options,
        ISystemUserIdentityResolver identities,
        IServiceScopeFactory scopes,
        ILogger<SystemAlertRecipients> logger)
    {
        _entities = entities;
        _configuration = configuration;
        _options = options;
        _identities = identities;
        _scopes = scopes;
        _logger = logger;
    }

    /// <summary>
    /// Calls <paramref name="tell"/> once for each allowed recipient. A fault for one person is logged and does not stop the others; only
    /// the end of <paramref name="ct"/> does, and then this throws.
    /// </summary>
    /// <returns>How many people were told.</returns>
    public async Task<int> TellEachAsync(string alertKey, Func<Guid, CancellationToken, Task> tell, CancellationToken ct)
    {
        var told = 0;
        await Parallel.ForEachAsync(
            await MembersAsync(alertKey, ct).ConfigureAwait(false),
            new ParallelOptions { MaxDegreeOfParallelism = MaxAtOnce, CancellationToken = ct },
            async (member, token) =>
            {
                try
                {
                    if (await RefusalAsync(member, token).ConfigureAwait(false) is { } refusal)
                    {
                        _logger.LogWarning("System alert {AlertKey}: user {UserId} not told ({Reason})", alertKey, member.SystemUserId, refusal);
                        return;
                    }

                    // An answer that came after the time limit must not lead to a message: the caller has logged it as given up.
                    token.ThrowIfCancellationRequested();
                    await tell(member.SystemUserId, token).ConfigureAwait(false);
                    Interlocked.Increment(ref told);
                }
                catch (Exception ex) when (!token.IsCancellationRequested)
                {
                    _logger.LogWarning(
                        "System alert {AlertKey}: user {UserId} not told, fault {FaultType}", alertKey, member.SystemUserId, ex.GetType().Name);
                }
            }).ConfigureAwait(false);
        return told;
    }

    /// <summary>
    /// The mailboxes Spaarke reads, as <see cref="ApExportDeliveryService.MailboxKey"/> spells them, or null when they could not be read, with
    /// one log line: then no mail may be sent.
    /// </summary>
    public async Task<IReadOnlySet<string>?> ReceivingMailboxesAsync(string alertKey, CancellationToken ct)
    {
        try
        {
            await using var scope = _scopes.CreateAsyncScope();
            var accounts = await scope.ServiceProvider.GetRequiredService<CommunicationAccountService>()
                .QueryReceiveEnabledAccountsStrictAsync(ct).ConfigureAwait(false);
            return accounts.Select(account => ApExportDeliveryService.MailboxKey(account.EmailAddress))
                .OfType<string>().ToHashSet(StringComparer.Ordinal);
        }
        catch (Exception ex) when (!ct.IsCancellationRequested)
        {
            _logger.LogWarning(
                "System alert {AlertKey}: no e-mail to anybody, the communication accounts could not be read, fault {FaultType}",
                alertKey, ex.GetType().Name);
            return null;
        }
    }

    /// <summary>
    /// The e-mail address in the user record of a person <see cref="TellEachAsync"/> allowed in this call, or null for no mail, with one log
    /// line. The address must be in the same domain as the person's sign-in name (for a guest: the name at home), so an alert never goes to a
    /// mailbox elsewhere, and it must not be one of <paramref name="receivingMailboxes"/>.
    /// </summary>
    public async Task<string?> MailAddressOfAsync(
        string alertKey, Guid userId, IReadOnlySet<string> receivingMailboxes, CancellationToken ct)
    {
        var user = await _entities.RetrieveAsync("systemuser", userId, ["internalemailaddress", "domainname"], ct).ConfigureAwait(false);
        var address = user.GetAttributeValue<string>("internalemailaddress")?.Trim();

        // One plain address: the parser also takes "Name <address>", which is refused here.
        string refusal;
        if (!MailAddress.TryCreate(address, out var mailbox) || mailbox.Address != address)
        {
            refusal = "no-address";
        }
        else if (!MailAddress.TryCreate(
                     SpaarkeGuestTokenValidator.HomeUpnOf(user.GetAttributeValue<string>("domainname")?.Trim() ?? string.Empty), out var signIn)
                 || !string.Equals(mailbox.Host, signIn.Host, StringComparison.OrdinalIgnoreCase))
        {
            refusal = "other-domain";
        }
        else if (receivingMailboxes.Contains(ApExportDeliveryService.MailboxKey(address)!))
        {
            refusal = "read-by-spaarke";
        }
        else
        {
            return address;
        }

        _logger.LogWarning("System alert {AlertKey}: user {UserId} gets no e-mail ({Reason})", alertKey, userId, refusal);
        return null;
    }

    private async Task<IReadOnlyList<NoticeGroupMember>> MembersAsync(string alertKey, CancellationToken ct)
    {
        if (_options.CurrentValue.AdministratorTeamId is not { } teamId || teamId == Guid.Empty)
        {
            return NobodyTold(NoticeGroups.Outcomes.Unconfigured, fault: null);
        }

        var group = await NoticeGroups.ResolveAsync(_entities, _configuration, teamId, NoticeGroups.DefaultMaxMembers, ct).ConfigureAwait(false);
        return group.Status == NoticeGroupStatus.Resolved ? group.Members : NobodyTold(group.Outcome, group.Fault);

        IReadOnlyList<NoticeGroupMember> NobodyTold(string? outcome, Exception? fault)
        {
            _logger.LogWarning(
                "System alert {AlertKey}: nobody told, the administrator group is not usable ({Outcome}, fault {FaultType})",
                alertKey, outcome, fault?.GetType().Name ?? "none");
            return [];
        }
    }

    /// <summary>Why this person may not be told, or null when all three checks pass.</summary>
    private async Task<string?> RefusalAsync(NoticeGroupMember member, CancellationToken ct)
    {
        if (!member.IsEnabledPerson)
        {
            return "not-enabled";
        }

        if (await _identities.IsExternalAsync(member.SystemUserId, ct).ConfigureAwait(false))
        {
            return "external";
        }

        // The probe is a typed HTTP client: it is taken per question and never held by this singleton.
        await using var scope = _scopes.CreateAsyncScope();
        var canRead = await scope.ServiceProvider.GetRequiredService<CallerRecordAccessProbe>()
            .PrincipalHoldsPrivilegeAppOnlyOrUnknownAsync(member.SystemUserId, ReadPrivilege, ct).ConfigureAwait(false);
        return canRead switch
        {
            true => null,
            false => "no-read",
            null => "read-unanswered",
        };
    }
}
