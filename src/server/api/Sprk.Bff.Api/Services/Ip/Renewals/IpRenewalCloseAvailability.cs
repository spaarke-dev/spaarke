using Spaarke.Dataverse;
using Sprk.Bff.Api.Infrastructure.ExternalAccess;
using Sprk.Bff.Api.Services.Access;
using Sprk.Bff.Api.Services.Ip.Engine;
using Sprk.Bff.Api.Services.Rules.Execution.Outcomes.Ip;

namespace Sprk.Bff.Api.Services.Ip.Renewals;

/// <summary>What a person wants to do with a renewal period by hand.</summary>
internal enum IpRenewalCloseRoute
{
    /// <summary>Close the period.</summary>
    Close,

    /// <summary>State that it was closed by mistake.</summary>
    StateMistake,

    /// <summary>Record the true outcome of a period stated as closed by mistake.</summary>
    TrueOutcome,

    /// <summary>Change the decision on it. Nothing is raised, so none of the other conditions of the engine is asked.</summary>
    ChangeDecision,
}

/// <summary>
/// spaarke-ip-module-r1, close a renewal period by hand (slice S4): whether a route that closes a period, states a mistake or records the true outcome may do
/// its work in this environment. Every such route asks it first, and only a clear yes is a yes.
/// </summary>
/// <remarks>
/// <para><b>What is asked.</b></para>
/// <list type="number">
/// <item>The engine takes the raises (<see cref="IpRulesEngineCapabilities.TakesClosedByMistake"/>), for every route but the change of a decision. That one raises
/// nothing and asks <see cref="IpRulesEngineCapabilities.TakesDecisionChange"/> instead.</item>
/// <item>The renewals switch is on (<see cref="IpRenewalsOptions"/>), read from the configuration each time, for closing a period, stating a mistake and changing a decision. NOT for
/// the true outcome: a statement stays in force while the switch is off, and only its true outcome ends it.</item>
/// <item>For the outcome Not payable: the engine takes it (<see cref="IpRulesEngineCapabilities.TakesNotPayable"/>) and the fact document is at version
/// <see cref="NotPayableContract"/> or later.</item>
/// <item>Each of the eight columns W5 writes (<see cref="IpRenewalDecisionRules.W5Columns"/>) has exactly one definition and is field-secured
/// (<see cref="SecureRootInheritance.ColumnFieldSecurityAsync"/>), and the application can read all of them (<see cref="SecuredColumnReadProof"/>). Which people
/// hold a profile is <c>Set-IpFieldSecurity.ps1 -Verify</c>'s to show. Asked once per instance, and an instance lives for one request.</item>
/// </list>
/// <para><b>The answer is yes or no.</b> The condition that was missing is in the log only, as a code.</para>
/// <para><b>Component justification (CLAUDE.md section 11).</b> Existing: the metadata read of the secure-root code and the read proof. Extension: this uses
/// both and adds the capabilities, the switch and the contract version, which are no concern of access. Cost of doing nothing: a route opens before the engine
/// takes its raise, or while the outcome of a period can be edited around it.</para>
/// </remarks>
internal sealed class IpRenewalCloseAvailability
{
    /// <summary>The first version of the fact document that carries the last Not payable period.</summary>
    internal static readonly Version NotPayableContract = new(1, 10, 0);

    internal const string EngineCode = "ip_renewal_close.engine_does_not_take_it";
    internal const string SwitchCode = "ip_renewal_close.renewals_switched_off";
    internal const string NotPayableCode = "ip_renewal_close.engine_does_not_take_not_payable";
    internal const string ContractCode = "ip_renewal_close.contract_version";
    internal const string ColumnNotSecuredCode = "ip_renewal_close.column_not_secured";
    internal const string ColumnUnreadableCode = "ip_renewal_close.column_not_readable";
    internal const string FaultCode = "ip_renewal_close.check_faulted";

    private readonly IIpRulesEngineGateway _gateway;
    private readonly IConfiguration _configuration;
    private readonly DataverseWebApiClient _webApi;
    private readonly IGenericEntityService _entities;
    private readonly ILogger<IpRenewalCloseAvailability> _logger;
    private string? _columns;
    private bool _columnsAsked;

    public IpRenewalCloseAvailability(
        IIpRulesEngineGateway gateway, IConfiguration configuration, DataverseWebApiClient webApi, IGenericEntityService entities,
        ILogger<IpRenewalCloseAvailability> logger)
    {
        _gateway = gateway ?? throw new ArgumentNullException(nameof(gateway));
        _configuration = configuration ?? throw new ArgumentNullException(nameof(configuration));
        _webApi = webApi ?? throw new ArgumentNullException(nameof(webApi));
        _entities = entities ?? throw new ArgumentNullException(nameof(entities));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
    }

    /// <summary>
    /// Whether <paramref name="route"/> may do its work now, with <paramref name="outcome"/> when the person has chosen one (null for a stated mistake and for a changed decision).
    /// Throws only for the caller's own cancellation.
    /// </summary>
    internal async Task<bool> IsAvailableAsync(IpRenewalCloseRoute route, string? outcome, CancellationToken ct)
    {
        string? missing;
        try
        {
            missing = MissingOf(
                          route, outcome, _gateway.Capabilities, IpRenewalsOptions.IsOn(_configuration[IpRenewalsOptions.EnabledKey]), IpFactReadModel.ContractVersion)
                      ?? await ColumnsAsync(ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception)
        {
            missing = FaultCode;
        }

        if (missing is null)
            return true;
        _logger.LogWarning("[IP-RENEWAL-CLOSE] not available | Route: {Route} | Condition: {Condition}", route, missing);
        return false;
    }

    /// <summary>The first condition that is missing apart from the columns, as a code; null when none is.</summary>
    internal static string? MissingOf(IpRenewalCloseRoute route, string? outcome, IpRulesEngineCapabilities engine, bool switchedOn, string contractVersion)
    {
        if (route == IpRenewalCloseRoute.ChangeDecision)
            return !engine.TakesDecisionChange ? EngineCode : switchedOn ? null : SwitchCode;
        if (!engine.TakesClosedByMistake)
            return EngineCode;
        if (route != IpRenewalCloseRoute.TrueOutcome && !switchedOn)
            return SwitchCode;
        if (outcome != IpRenewalDecisionKey.OutcomeNotPayable)
            return null;
        if (!engine.TakesNotPayable)
            return NotPayableCode;
        return Version.TryParse(contractVersion, out var version) && version >= NotPayableContract ? null : ContractCode;
    }

    /// <summary>The condition of the eight columns, kept for this instance once it was answered.</summary>
    private async Task<string?> ColumnsAsync(CancellationToken ct)
    {
        if (_columnsAsked)
            return _columns;

        var secured = await Task.WhenAll(IpRenewalDecisionRules.W5Columns.Select(column =>
            SecureRootInheritance.ColumnFieldSecurityAsync(_webApi, IpRenewalPeriodWriter.Table, column, ct))).ConfigureAwait(false);
        if (secured.Any(s => !s.Secured || s.Definitions != 1))
            _columns = ColumnNotSecuredCode;
        else if (!await new SecuredColumnReadProof(
                         new SdkColumnReadPermissionSource(_entities), IpRenewalPeriodWriter.Table, IpRenewalDecisionRules.W5Columns, _logger)
                     .IsProvenAsync(ct).ConfigureAwait(false))
            _columns = ColumnUnreadableCode;
        _columnsAsked = true;
        return _columns;
    }
}
