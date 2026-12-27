// -----------------------------------------------------------------------------
// CustomerOwnerTeamsVerifier.cs
//
// H13 step 7e (#2429): the customer owner teams H7c set up are in place — read-only, the script's -Verify
// (scripts/Set-CustomerOwnerTeams.ps1): in the customer's top business unit each declared team exists exactly once, is an
// Owner team, not a default team, has no member and holds no other role; it holds that unit's copy of its role; the role
// (and every copy) is assigned to nothing else; and the role holds Read at Basic on exactly its file's tables. No team of a
// declared name sits in the root, Secure Record or the ontology writer's unit. The directly assigned Billing Rule Reader
// has isinherited 0 and Read at Deep on exactly its file's tables, no team holds it, its root copy is assigned to nobody,
// and every holder of the customer unit's copy holds its holder privilege and is homed in that unit or below; and the org
// setting EnableOwnershipAcrossBusinessUnits is on. And the Direct message setup, a required part of every environment: its
// business unit, team and role pass every check of H7c's, and both BFF settings name them on the production and staging slots.
//
// VERDICTS: Passed | Failed (H13 quarantines: drift, or the environment refused — the customer unit is the root, Secure
// Record, not a direct child of the root …) | Inconclusive (H13 fails Resumable: a missing input or an unreachable
// Dataverse or settings read — no verdict). Never writes: the verifier must not alter what it verifies.
//
// PLACEMENT (CLAUDE.md §11): Existing — H13's secure-isolation census (task 260) grades the Secure Record topology through
// the BFF, not these teams, and the customer-mailbox check (task 263) is the pattern copied here; Extension — reuses H7c's
// procedure (its VerifyAsync) and H7b's seam, so H13 and H7c cannot disagree on what "the teams" are; Cost of doing nothing
// — a stamp could reach Ready with a team someone added a member to, and every hard-deny write the BFF makes would refuse.
// -----------------------------------------------------------------------------

using Sprk.Provisioning.ControlPlane.Handlers.BulkAppSettings;
using Sprk.Provisioning.ControlPlane.Handlers.CustomerOwnerTeams;
using Sprk.Provisioning.ControlPlane.Handlers.SecureRecordSetup;

namespace Sprk.Provisioning.ControlPlane.Handlers.E2EAcceptance;

/// <summary>H13's customer owner teams check (#2429).</summary>
public interface ICustomerOwnerTeamsVerifier
{
    /// <summary>Read-only. MUST NOT throw for a "could not verdict" state — returns Inconclusive.</summary>
    Task<CustomerOwnerTeamsVerificationOutcome> VerifyAsync(CustomerOwnerTeamsVerificationRequest request, CancellationToken cancellationToken);
}

/// <summary>What H13 knows about the run.</summary>
/// <param name="SubscriptionId">The customer's subscription (intake).</param>
/// <param name="ResourceGroupName">The stamp's resource group (H2a).</param>
/// <param name="AppServiceName">The stamp BFF whose settings are read on both slots (H2a).</param>
/// <param name="OntologyWriterBusinessUnitId">H10's InterStepState.OntologyWriterBusinessUnitId; blank = not recorded (found by name only).</param>
public sealed record CustomerOwnerTeamsVerificationRequest(
    string TenantId,
    string DataverseUrl,
    string BffAppRegId,
    string CustomerBusinessUnitId,
    string SubscriptionId,
    string ResourceGroupName,
    string AppServiceName,
    string OntologyWriterBusinessUnitId = "");

/// <summary>Passed | Failed | Inconclusive.</summary>
public abstract record CustomerOwnerTeamsVerificationOutcome
{
    private CustomerOwnerTeamsVerificationOutcome() { }

    /// <summary>Every declared team and role, the org setting and the Direct message setup are in the declared state.</summary>
    public sealed record Passed(string Summary) : CustomerOwnerTeamsVerificationOutcome;

    /// <summary>The check ran and found drift — every finding listed.</summary>
    public sealed record Failed(IReadOnlyList<string> Problems) : CustomerOwnerTeamsVerificationOutcome;

    /// <summary>No verdict (missing input, unreachable Dataverse).</summary>
    public sealed record Inconclusive(string Diagnostic) : CustomerOwnerTeamsVerificationOutcome;
}

/// <inheritdoc cref="ICustomerOwnerTeamsVerifier"/>
public sealed class CustomerOwnerTeamsVerifier : ICustomerOwnerTeamsVerifier
{
    private readonly ISecureRecordSetupDataverse _dataverse;
    private readonly IAppServiceSettingsReader _settings;
    private readonly ILogger<CustomerOwnerTeamsVerifier> _logger;
    private readonly Func<CustomerOwnerRoleSet> _roleSet;
    private readonly Func<SecureRecordOwnerRoleSet> _secureRoleSet;

    /// <summary>Production: the embedded declared files.</summary>
    public CustomerOwnerTeamsVerifier(
        ISecureRecordSetupDataverse dataverse, IAppServiceSettingsReader settings, ILogger<CustomerOwnerTeamsVerifier> logger)
        : this(dataverse, settings, logger, () => CustomerOwnerRoleSet.Embedded, () => SecureRecordOwnerRoleSet.Embedded)
    {
    }

    /// <summary>Test seam.</summary>
    internal CustomerOwnerTeamsVerifier(
        ISecureRecordSetupDataverse dataverse,
        IAppServiceSettingsReader settings,
        ILogger<CustomerOwnerTeamsVerifier> logger,
        Func<CustomerOwnerRoleSet> roleSet,
        Func<SecureRecordOwnerRoleSet> secureRoleSet)
    {
        ArgumentNullException.ThrowIfNull(dataverse);
        ArgumentNullException.ThrowIfNull(settings);
        ArgumentNullException.ThrowIfNull(logger);
        ArgumentNullException.ThrowIfNull(roleSet);
        ArgumentNullException.ThrowIfNull(secureRoleSet);
        _dataverse = dataverse;
        _settings = settings;
        _logger = logger;
        _roleSet = roleSet;
        _secureRoleSet = secureRoleSet;
    }

    /// <inheritdoc/>
    public async Task<CustomerOwnerTeamsVerificationOutcome> VerifyAsync(
        CustomerOwnerTeamsVerificationRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        var inputs = new (string Name, string Value)[]
        {
            ("tenantId", request.TenantId), ("dataverseEnvUrl", request.DataverseUrl), ("bffAppRegId", request.BffAppRegId),
            ("customerBusinessUnitId", request.CustomerBusinessUnitId), ("subscriptionId", request.SubscriptionId),
            ("resourceGroupName", request.ResourceGroupName), ("appServiceName", request.AppServiceName),
        };
        var missing = inputs.Where(x => string.IsNullOrWhiteSpace(x.Value)).Select(x => x.Name).ToArray();
        if (missing.Length > 0)
        {
            return new CustomerOwnerTeamsVerificationOutcome.Inconclusive(
                $"Customer owner teams check has no {string.Join(", ", missing)} — cannot judge the teams.");
        }
        if (!Guid.TryParse(request.CustomerBusinessUnitId, out var customerUnitId) || customerUnitId == Guid.Empty)
        {
            return new CustomerOwnerTeamsVerificationOutcome.Inconclusive(
                $"customerBusinessUnitId '{request.CustomerBusinessUnitId}' is not a GUID — cannot judge the teams.");
        }

        // H7b's and H7c's reading: an unparseable value is "not recorded" (the procedure then finds the unit by name only).
        var writerUnitId = Guid.TryParse(request.OntologyWriterBusinessUnitId, out var parsedWriterUnit) ? parsedWriterUnit : Guid.Empty;

        CustomerOwnerTeamsVerification verification;
        AppServiceSettingsReadResult settings;
        try
        {
            var procedureRequest = new CustomerOwnerTeamsRequest(
                new SecureRecordSetupTarget(request.DataverseUrl, request.TenantId, request.BffAppRegId),
                _roleSet(), _secureRoleSet().BusinessUnitName, customerUnitId, writerUnitId);
            verification = await new CustomerOwnerTeamsProcedure(_dataverse, _logger)
                .VerifyAsync(procedureRequest, cancellationToken).ConfigureAwait(false);
            settings = await _settings.ReadAsync(
                new AppServiceSettingsReadRequest(request.SubscriptionId, request.ResourceGroupName, request.AppServiceName,
                    [DirectMessageSettings.BusinessUnitName, DirectMessageSettings.OwnerTeamName]),
                cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
        {
            // A read that fails is no verdict — never a pass.
            return new CustomerOwnerTeamsVerificationOutcome.Inconclusive(
                $"The customer owner teams read did not complete: {ex.GetType().Name}: {ex.Message}");
        }

        // The settings are read on both slots. A read that fails is no verdict, but never hides drift found in Dataverse.
        var drift = (verification as CustomerOwnerTeamsVerification.Drifted)?.Findings ?? [];
        if (settings is AppServiceSettingsReadResult.Read read)
        {
            var problems = DirectMessageSettings.Problems(read);
            if (problems.Count > 0)
            {
                verification = new CustomerOwnerTeamsVerification.Drifted(
                    [.. drift, .. problems.Select(p => p + " H9 writes both settings: start a new (upgrade) run.")]);
            }
        }
        else if (drift.Count == 0)
        {
            return new CustomerOwnerTeamsVerificationOutcome.Inconclusive(
                "The Direct message settings could not be read: " +
                ((settings as AppServiceSettingsReadResult.Failure)?.Diagnostic ?? "no result."));
        }

        switch (verification)
        {
            case CustomerOwnerTeamsVerification.Passed passed:
                _logger.LogInformation("H13 customer owner teams PASSED: unit={Unit} teams={Teams}",
                    customerUnitId, string.Join(", ", passed.Teams.Select(x => x.TeamName)));
                return new CustomerOwnerTeamsVerificationOutcome.Passed(string.Join("; ",
                    passed.Teams.Select(x => $"'{x.TeamName}' ({x.TeamId}) holds '{x.RoleName}' ({x.RoleCopyId}), {x.PrivilegeCount} privilege(s)")
                        .Concat(passed.Roles.Select(x => $"'{x.RoleName}' ({x.RoleId}) isinherited 0, {x.PrivilegeCount} privilege(s), {x.HolderCount} holder(s) of the customer unit's copy ({x.RoleCopyId})"))
                        .Append($"{CustomerOwnerRoleSet.CrossUnitOrgSetting} is on")
                        .Append($"'{passed.DirectMessage.TeamName}' ({passed.DirectMessage.TeamId}) holds '{passed.DirectMessage.RoleName}' " +
                                $"({passed.DirectMessage.RoleCopyId}), {passed.DirectMessage.PrivilegeCount} privilege(s), and both settings name it on both slots")));
            case CustomerOwnerTeamsVerification.Drifted drifted:
                _logger.LogWarning("H13 customer owner teams FAILED: unit={Unit} problems={Problems}",
                    customerUnitId, string.Join(" | ", drifted.Findings));
                return new CustomerOwnerTeamsVerificationOutcome.Failed(drifted.Findings);
            default:
                return new CustomerOwnerTeamsVerificationOutcome.Inconclusive(
                    $"The customer owner teams check returned an unhandled verdict '{verification.GetType().Name}'.");
        }
    }
}
