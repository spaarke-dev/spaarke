using System.Reflection;
using Microsoft.Xrm.Sdk.Query;
using Spaarke.Dataverse;
using Sprk.Bff.Api.Services.Ai.Nodes;
using Sprk.Bff.Api.Services.Communication;
using Xunit;

namespace Spaarke.ArchTests;

/// <summary>
/// #4179: the playbook QueryDataverse node evaluates its FetchXML as the run's user. Its only row read is the shared
/// impersonated read (<see cref="IImpersonatedCommunicationQuery.QueryAsync"/>, <c>MSCRMCallerID</c> = the run's user); it never
/// calls <see cref="IGenericEntityService.RetrieveMultipleAsync(FetchExpression, CancellationToken)"/> or any other app-only
/// Dataverse read.
/// </summary>
/// <remarks>
/// <para><b>How.</b> The compiled IL of <see cref="QueryDataverseNodeExecutor"/> and its nested types (closures, async state
/// machines), via <see cref="IlCallScan"/>. Every referenced method declared in a Dataverse client namespace
/// (<c>Spaarke.Dataverse</c>, <c>Microsoft.Xrm.Sdk</c>, <c>Microsoft.PowerPlatform.Dataverse.Client</c>) or on an HTTP client must
/// be on <see cref="Allowed"/>: the impersonated read, the entity-set metadata lookup, the run user's own time zone, the date
/// formatter and parser, and the 403's error code and no-read-access test. Column metadata comes through the BFF's
/// <c>MetadataService</c> (entity definitions, never rows), outside these namespaces. Anything else, such as <c>RetrieveMultipleAsync</c>, <c>RetrieveAsync</c> or
/// <c>RetrieveMultipleAppOnlyAsync</c>, fails the guard.</para>
/// <para><b>Enforced by this test</b>, with a must-fire control (an app-only FetchXML read and an app-only Web API read) and a
/// must-not-fire control (the impersonated read and the metadata lookup), and a pin that the executor's impersonated read is seen.</para>
/// <para><b>Not covered:</b> a call through reflection or a delegate built at run time, and what the allowed helpers do
/// themselves (<see cref="DataverseUserTimeZone"/> reads the run user's own <c>usersettings</c> row).</para>
/// </remarks>
public sealed class QueryDataverseNodeImpersonationGuardTests
{
    private static readonly string[] DataverseNamespaces =
        ["Spaarke.Dataverse", "Microsoft.Xrm.Sdk", "Microsoft.PowerPlatform.Dataverse.Client"];

    private static readonly Type[] HttpClients =
        [typeof(HttpClient), typeof(HttpMessageInvoker), typeof(IHttpClientFactory)];

    /// <summary>The Dataverse members the executor may reference: none of them reads the node's rows app-only.</summary>
    private static readonly (Type Type, string Member)[] Allowed =
    [
        (typeof(IImpersonatedCommunicationQuery), nameof(IImpersonatedCommunicationQuery.QueryAsync)),
        (typeof(IGenericEntityService), nameof(IGenericEntityService.GetEntitySetNameAsync)),
        (typeof(DataverseUserTimeZone), nameof(DataverseUserTimeZone.TodayForUserAsync)),
        (typeof(DataverseDateOnly), nameof(DataverseDateOnly.Format)),
        (typeof(DataverseDateOnly), nameof(DataverseDateOnly.TryParse)),
        (typeof(DataverseForbiddenException), "get_" + nameof(DataverseForbiddenException.ErrorCode)),
        (typeof(DataverseForbiddenException), nameof(DataverseForbiddenException.IsMissingReadPrivilegeOn)),
    ];

    private static List<(MethodBase Caller, MethodBase Target)> References(Type type) =>
        IlCallScan.MethodReferences(IlCallScan.WithNested(type)).Select(r => (r.CallerMethod, r.Target)).ToList();

    private static List<string> Violations(Type type) =>
        References(type)
            .Where(r => IsDataverseOrHttp(r.Target) && !IsAllowed(r.Target))
            .Select(r => $"{IlCallScan.Outermost(r.Caller.DeclaringType!).Name}::{r.Caller.Name} calls {IlCallScan.Describe(r.Target)}")
            .Distinct(StringComparer.Ordinal)
            .Order(StringComparer.Ordinal)
            .ToList();

    private static bool IsDataverseOrHttp(MethodBase target)
    {
        var declaring = target.DeclaringType;
        if (declaring is null)
            return false;
        if (HttpClients.Any(h => h.IsAssignableFrom(declaring)))
            return true;
        var ns = declaring.Namespace ?? string.Empty;
        return DataverseNamespaces.Any(d => ns == d || ns.StartsWith(d + ".", StringComparison.Ordinal))
            || declaring == typeof(IImpersonatedCommunicationQuery);
    }

    private static bool IsAllowed(MethodBase target) =>
        Allowed.Any(a => a.Type == target.DeclaringType && a.Member == target.Name);

    [Fact(DisplayName = "#4179: QueryDataverseNodeExecutor reaches Dataverse only through the impersonated read, never an app-only read")]
    public void TheExecutor_NeverCallsAnAppOnlyRead()
    {
        var violations = Violations(typeof(QueryDataverseNodeExecutor));

        Assert.True(violations.Count == 0,
            "QueryDataverseNodeExecutor must evaluate its query as the run's user (IImpersonatedCommunicationQuery.QueryAsync). "
            + "It references a Dataverse member that is not allowed:\n" + string.Join("\n", violations));
    }

    [Fact(DisplayName = "#4179 guard (pin): the executor's impersonated read is seen by the scan")]
    public void TheExecutorsImpersonatedRead_IsSeen()
    {
        var targets = References(typeof(QueryDataverseNodeExecutor)).Select(r => r.Target).ToList();

        Assert.Contains(targets, t => t.DeclaringType == typeof(IImpersonatedCommunicationQuery)
                                      && t.Name == nameof(IImpersonatedCommunicationQuery.QueryAsync));
    }

    [Fact(DisplayName = "#4179 guard (must-fire): an app-only FetchXML read or an app-only Web API read fails the guard")]
    public void AnAppOnlyRead_Fails()
    {
        var violations = Violations(typeof(QueryNodeThatReadsAppOnly));

        Assert.Contains(violations, v => v.Contains("IGenericEntityService.RetrieveMultipleAsync", StringComparison.Ordinal));
        Assert.Contains(violations, v => v.Contains("DataverseWebApiService.RetrieveMultipleAppOnlyAsync", StringComparison.Ordinal));
    }

    [Fact(DisplayName = "#4179 guard (must-not-fire): the impersonated read and the entity-set lookup pass")]
    public void TheImpersonatedRead_Passes()
    {
        Assert.Empty(Violations(typeof(QueryNodeThatReadsAsTheUser)));
    }
}

/// <summary>Must-fire fixture for <see cref="QueryDataverseNodeImpersonationGuardTests"/>: never called.</summary>
internal sealed class QueryNodeThatReadsAppOnly(IGenericEntityService entities, DataverseWebApiService webApi)
{
    internal Task<Microsoft.Xrm.Sdk.EntityCollection> ViaTheSdk(string fetchXml) =>
        entities.RetrieveMultipleAsync(new FetchExpression(fetchXml), CancellationToken.None);

    internal async Task<int> ViaTheWebApi(string fetchXml) =>
        (await webApi.RetrieveMultipleAppOnlyAsync("sprk_events", "fetchXml=" + Uri.EscapeDataString(fetchXml))).Count;
}

/// <summary>Must-not-fire fixture for <see cref="QueryDataverseNodeImpersonationGuardTests"/>: never called.</summary>
internal sealed class QueryNodeThatReadsAsTheUser(IGenericEntityService entities, IImpersonatedCommunicationQuery query)
{
    internal async Task<int> Read(string fetchXml, Guid runUser)
    {
        var set = await entities.GetEntitySetNameAsync("sprk_event");
        return (await query.QueryAsync(set, "fetchXml=" + Uri.EscapeDataString(fetchXml), runUser, CancellationToken.None)).Count;
    }
}
