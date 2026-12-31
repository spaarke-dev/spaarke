using System.Globalization;
using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Spaarke.Dataverse;
using Sprk.Bff.Api.Configuration;
using Sprk.Bff.Api.Infrastructure.Auth;
using Sprk.Bff.Api.Infrastructure.Dataverse;
using Sprk.Bff.Api.Infrastructure.ExternalAccess;
using Sprk.Bff.Api.Services.Signals.Actions;

namespace Sprk.Bff.Api.Tests.Integration.DataMutation.Signals;

/// <summary>
/// ISS-010 (#3184): every Dataverse call one decision commit makes, counted at the module boundaries the harness fakes
/// (<c>IGenericEntityService</c>, <c>IFieldMappingDataverseService</c>, the share service, the ontology writer's
/// <c>IOrganizationServiceAsync2</c>, the caller's <c>IDataverseUserClient</c> and the caller-access probe's wire), with the
/// production method that made each call, the decision step it ran in, and an optional fixed latency per call.
/// </summary>
/// <remarks>
/// The counting mechanism is the route-agnostic <see cref="RouteCallProfile"/> (bff-performance-r1 task 002). This type adds only what is
/// particular to a decision commit: the per-step executor wrapper, the caller-access probe's wire and the decision summary.
/// </remarks>
internal sealed class DecisionCommitCallProfile : RouteCallProfile
{
    /// <summary>An executor wrapper that names the step (its code, preflight or execute) every call below it ran in.</summary>
    public IDecisionActionExecutor Staged(IDecisionActionExecutor inner) =>
        WrapStaged(inner, "executor", (executor, method) =>
            $"{executor.Code} {(method.Name.StartsWith("Preflight", StringComparison.Ordinal) ? "preflight" : "execute")}");

    /// <summary>Counts by kind of call, and every metadata path read more than once with the sites that read it.</summary>
    public string Summary()
    {
        var calls = Calls;
        bool Sdk(Call c) => c.Seam.Contains("IGenericEntityService", StringComparison.Ordinal) || c.Seam.Contains("IOrganizationServiceAsync2", StringComparison.Ordinal)
            || c.Seam.Contains("IFieldMappingDataverseService", StringComparison.Ordinal) || c.Seam.Contains("IDataverseRecordShareService", StringComparison.Ordinal);
        var metadata = MetadataReads;
        var sb = new StringBuilder();
        sb.AppendLine(CultureInfo.InvariantCulture, $"metadata reads (EntityDefinitions): {metadata.Count}, distinct paths {metadata.Select(c => c.Key).Distinct().Count()}");
        sb.AppendLine(CultureInfo.InvariantCulture, $"sprk_recordtype_refs(id) reads: {calls.Count(c => c.Target.StartsWith("sprk_recordtype_refs({id})", StringComparison.Ordinal))}");
        sb.AppendLine(CultureInfo.InvariantCulture, $"RetrievePrincipalAccess: {calls.Count(c => c.Target.Contains("RetrievePrincipalAccess", StringComparison.Ordinal))}");
        sb.AppendLine(CultureInfo.InvariantCulture, $"RetrieveUserSetOfPrivilegesByNames: {calls.Count(c => c.Target.Contains("RetrieveUserSetOfPrivilegesByNames", StringComparison.Ordinal))}");
        sb.AppendLine(CultureInfo.InvariantCulture, $"WhoAmI: {calls.Count(c => c.Target.StartsWith("WhoAmI", StringComparison.Ordinal))}");
        sb.AppendLine(CultureInfo.InvariantCulture, $"SDK-side (app-only and writer) calls: {calls.Count(Sdk)} (writes {calls.Count(c => Sdk(c) && c.IsWrite)})");
        sb.AppendLine(CultureInfo.InvariantCulture, $"all calls: {calls.Count}");
        foreach (var repeat in DuplicateMetadataReads)
            sb.AppendLine(CultureInfo.InvariantCulture, $"  repeated x{repeat.Count}: {repeat}");
        return sb.ToString();
    }

    /// <summary>
    /// The SHIPPED probe with only its wire answered in memory and counted (the OBO exchange, <c>WhoAmI</c>,
    /// <c>RetrievePrincipalAccess</c>, <c>RetrieveUserSetOfPrivilegesByNames</c>), as T170's probe does, plus the privilege
    /// question (an HTTP call the probe makes itself). Every right and privilege is granted unless a test takes it away; a
    /// fault answer can be scripted for a privilege.
    /// </summary>
    public sealed class ProfiledProbe : CallerRecordAccessProbe
    {
        private readonly DecisionCommitCallProfile _profile;
        private readonly Guid _caller;

        public ProfiledProbe(DecisionCommitCallProfile profile, Guid caller)
            : this(profile, caller, new PrivilegeWire())
        {
        }

        private ProfiledProbe(DecisionCommitCallProfile profile, Guid caller, PrivilegeWire wire)
            : base(
                new HttpClient(wire),
                new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
                {
                    ["AzureAd:TenantId"] = "00000000-0000-0000-0000-0000000000aa",
                    ["AzureAd:ClientId"] = "00000000-0000-0000-0000-0000000000bb",
                    ["Dataverse:ServiceUrl"] = "https://test.crm.dynamics.com",
                }).Build(),
                NullLogger<CallerRecordAccessProbe>.Instance,
                new OrderedCredentialClientProvider(
                    Options.Create(new CredentialSelectionOptions { Order = new List<string> { "ManagedIdentityFederated" } }),
                    new ConfigurationBuilder().Build(),
                    NullLogger<OrderedCredentialClientProvider>.Instance))
        {
            _profile = profile;
            _caller = caller;
            wire.Owner = this;
        }

        /// <summary>Privileges the caller does not hold.</summary>
        public HashSet<string> NotHeld { get; } = new(StringComparer.OrdinalIgnoreCase);

        /// <summary>Privileges whose question faults (a 503).</summary>
        public HashSet<string> Faults { get; } = new(StringComparer.OrdinalIgnoreCase);

        /// <summary>Records the caller is denied every right on.</summary>
        public HashSet<Guid> NoRights { get; } = new();

        /// <summary>ISS-010 C (A3): called at the probe's <c>RetrievePrincipalAccess</c> wire, with the entity set and record, before it
        /// is answered (a test observes the wire order and the asking stack; it changes nothing).</summary>
        public Action<string, Guid>? OnPrincipalAccess { get; set; }

        public override Task<AccessRights> GetCallerRightsAsync(string? callerBearerToken, string entitySet, Guid recordId, CancellationToken ct = default)
        {
            EnterProbe();
            return base.GetCallerRightsAsync(callerBearerToken, entitySet, recordId, ct);
        }

        public override Task<IReadOnlyList<AccessRights>> GetCallerRightsForRecordsAsync(
            string? callerBearerToken, IReadOnlyList<(string EntitySet, Guid RecordId)> targets, CancellationToken ct = default)
        {
            EnterProbe();
            return base.GetCallerRightsForRecordsAsync(callerBearerToken, targets, ct);
        }

        public override Task<AccessRights?> GetCallerRightsForAuthorizationGateOrUnknownAsync(
            string? callerBearerToken, string entitySet, Guid recordId, CancellationToken ct = default)
        {
            EnterProbe();
            return base.GetCallerRightsForAuthorizationGateOrUnknownAsync(callerBearerToken, entitySet, recordId, ct);
        }

        public override Task<Guid?> GetCallerSystemUserIdAsync(string? callerBearerToken, CancellationToken ct = default)
        {
            EnterProbe();
            return base.GetCallerSystemUserIdAsync(callerBearerToken, ct);
        }

        public override Task<CallerIdentityAnswer> GetCallerIdentityAsync(string? callerBearerToken, CancellationToken ct = default)
        {
            EnterProbe();
            return base.GetCallerIdentityAsync(callerBearerToken, ct);
        }

        public override Task<CallerPrivilegeAnswer> CallerPrivilegeAnswerAsync(string? callerBearerToken, string privilegeName, CancellationToken ct = default)
        {
            EnterProbe();
            return base.CallerPrivilegeAnswerAsync(callerBearerToken, privilegeName, ct);
        }

        protected override Task<string?> ExchangeForDataverseTokenAsync(string callerBearerToken, string context, CancellationToken ct) =>
            Task.FromResult<string?>($"{callerBearerToken}-dv"); // the OBO exchange is token-cached live; not a Dataverse call

        protected override async Task<(HttpStatusCode Status, string Body)> SendWhoAmIRequestAsync(string dataverseToken, CancellationToken ct)
        {
            await _profile.RecordAsync("caller access (probe)", "GET", "WhoAmI", "WhoAmI").ConfigureAwait(false);
            return (HttpStatusCode.OK, JsonSerializer.Serialize(new { UserId = _caller.ToString("D") }));
        }

        protected override async Task<(HttpStatusCode Status, string Body)> SendPrincipalAccessRequestAsync(string url, string dataverseToken, CancellationToken ct)
        {
            var set = Regex.Match(Uri.UnescapeDataString(url), "\"@odata.id\":\"(\\w+)\\(").Groups[1].Value;
            await _profile.RecordAsync("caller access (probe)", "GET", $"RetrievePrincipalAccess {set}",
                "RetrievePrincipalAccess " + GuidPattern.Replace(Uri.UnescapeDataString(url), "{id}")).ConfigureAwait(false);
            var record = GuidPattern.Matches(Uri.UnescapeDataString(url)).Select(m => Guid.Parse(m.Value)).LastOrDefault();
            OnPrincipalAccess?.Invoke(set, record);
            return (HttpStatusCode.OK, NoRights.Contains(record)
                ? "{\"AccessRights\":\"None\"}"
                : "{\"AccessRights\":\"ReadAccess, WriteAccess, AppendAccess, AppendToAccess, CreateAccess, DeleteAccess, ShareAccess, AssignAccess\"}");
        }

        private sealed class PrivilegeWire : HttpMessageHandler
        {
            public ProfiledProbe Owner { get; set; } = null!;

            protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
            {
                var url = Uri.UnescapeDataString(request.RequestUri!.ToString());
                var name = Regex.Match(url, "\\[\"([^\"]+)\"\\]").Groups[1].Value;
                await Owner._profile.RecordAsync("caller access (probe)", "GET", $"RetrieveUserSetOfPrivilegesByNames {name}",
                    $"RetrieveUserSetOfPrivilegesByNames {name}").ConfigureAwait(false);
                if (Owner.Faults.Contains(name))
                    return new HttpResponseMessage(HttpStatusCode.ServiceUnavailable);
                var body = Owner.NotHeld.Contains(name)
                    ? "{\"RolePrivileges\":[]}"
                    : JsonSerializer.Serialize(new { RolePrivileges = new[] { new { Depth = "Global", PrivilegeName = name } } });
                return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(body) };
            }
        }
    }
}
