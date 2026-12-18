using System.Reflection;
using Microsoft.Xrm.Sdk.Query;
using Spaarke.Dataverse;
using Sprk.Bff.Api.Services.Ai;
using Sprk.Bff.Api.Services.Ai.Membership;
using Sprk.Bff.Api.Services.Ai.Nodes;
using Sprk.Bff.Api.Services.Communication;
using Sprk.Bff.Api.Services.Dataverse;
using Sprk.Bff.Api.Services.Dataverse.Models;
using Xunit;

namespace Spaarke.ArchTests;

/// <summary>
/// #4179: the playbook QueryDataverse node evaluates its FetchXML as the run's user. Its only row read is the shared
/// impersonated read (<see cref="IImpersonatedCommunicationQuery.QueryAsync"/>, <c>MSCRMCallerID</c> = the run's user); it never
/// calls <see cref="IGenericEntityService.RetrieveMultipleAsync(FetchExpression, CancellationToken)"/> or any other app-only
/// Dataverse read, directly or through a helper type.
/// </summary>
/// <remarks>
/// <para><b>How (an allow-list).</b> The compiled IL of <see cref="QueryDataverseNodeExecutor"/> and its nested types
/// (closures, async state machines), via <see cref="IlCallScan"/>, and of every helper type it calls: a class in the
/// executor's own assembly and namespace (<c>Sprk.Bff.Api.Services.Ai.Nodes</c>), such as <see cref="FetchTables"/>, whose
/// bodies are scanned the same way, transitively. Every other method those bodies reference that is declared in a watched
/// assembly (<c>Sprk.Bff.Api</c>, <c>Spaarke.Dataverse</c>, <c>Microsoft.Xrm.Sdk</c>,
/// <c>Microsoft.PowerPlatform.Dataverse.Client</c>), or on an HTTP client, must be on <see cref="AllowedTypes"/> or
/// <see cref="AllowedMembers"/> (or be a compiler-built anonymous type): the node's own contracts and DTOs, the FetchXML shape validator, the column metadata
/// (<see cref="MetadataService.GetMetadataAsync"/> and its DTOs: entity definitions, never rows), the impersonated read, the
/// entity-set lookup, the run user's own time zone, the date formatter and parser, and the 403's error code and
/// no-read-access test. Anything else in those assemblies fails, whatever namespace it is in.</para>
/// <para><b>Enforced by this test</b>, with must-fire controls (an app-only FetchXML read and an app-only Web API read; app-only
/// reads through BFF services; an app-only read through a helper type), a must-not-fire control (the impersonated read and
/// the entity-set lookup), and pins that the executor's impersonated read is seen and that <see cref="FetchTables"/> is
/// scanned.</para>
/// <para><b>Not covered:</b> a call through reflection or a delegate built at run time, and what the allowed members do
/// themselves (<see cref="DataverseUserTimeZone"/> reads the run user's own <c>usersettings</c> row).</para>
/// </remarks>
public sealed class QueryDataverseNodeImpersonationGuardTests
{
    /// <summary>The assemblies whose members must be allowed: the BFF itself and the Dataverse clients.</summary>
    private static readonly string[] WatchedAssemblies =
        ["Sprk.Bff.Api", "Spaarke.Dataverse", "Microsoft.Xrm.Sdk", "Microsoft.PowerPlatform.Dataverse.Client"];

    private static readonly Type[] HttpClients =
        [typeof(HttpClient), typeof(HttpMessageInvoker), typeof(IHttpClientFactory)];

    /// <summary>
    /// Types whose every member is allowed: the node's contracts and DTOs, the FetchXML shape validator (XML only), and the
    /// column-metadata DTOs. None of them reads Dataverse.
    /// </summary>
    private static readonly Type[] AllowedTypes =
    [
        typeof(NodeExecutionContext), typeof(NodeOutput), typeof(NodeExecutionMetrics), typeof(INodeExecutor),
        typeof(Sprk.Bff.Api.Models.Ai.NodeValidationResult), typeof(Sprk.Bff.Api.Models.Ai.PlaybookNodeDto),
        typeof(FetchXmlShapeValidator), typeof(ITemplateEngine),
        typeof(EntityMetadataDto), typeof(AttributeDto), typeof(OptionSetDto),
    ];

    /// <summary>The single members the executor may reference: none of them reads the node's rows app-only.</summary>
    private static readonly (Type Type, string Member)[] AllowedMembers =
    [
        (typeof(IImpersonatedCommunicationQuery), nameof(IImpersonatedCommunicationQuery.QueryAsync)),
        (typeof(IGenericEntityService), nameof(IGenericEntityService.GetEntitySetNameAsync)),
        (typeof(DataverseUserTimeZone), nameof(DataverseUserTimeZone.TodayForUserAsync)),
        (typeof(DataverseDateOnly), nameof(DataverseDateOnly.Format)),
        (typeof(DataverseDateOnly), nameof(DataverseDateOnly.TryParse)),
        (typeof(DataverseForbiddenException), "get_" + nameof(DataverseForbiddenException.ErrorCode)),
        (typeof(DataverseForbiddenException), nameof(DataverseForbiddenException.IsMissingReadPrivilegeOn)),
        // Column metadata (entity definitions, cached), never rows.
        (typeof(MetadataService), nameof(MetadataService.GetMetadataAsync)),
    ];

    private sealed record ScanResult(IReadOnlyCollection<Type> Scanned, IReadOnlyList<(MethodBase Caller, MethodBase Target)> References);

    private static Type Normalize(Type type)
    {
        var outer = IlCallScan.Outermost(type);
        return outer.IsGenericType ? outer.GetGenericTypeDefinition() : outer;
    }

    /// <summary>A class in the root's own assembly and namespace: its bodies are scanned like the root's, not judged at the call.</summary>
    private static bool IsHelperOf(Type root, Type type) =>
        type.Assembly == root.Assembly
        && type.Namespace == root.Namespace
        && type.IsClass
        && !IsAllowedType(type);

    private static bool IsAllowedType(Type type) => AllowedTypes.Contains(Normalize(type));

    private static ScanResult Scan(Type root)
    {
        var scanned = new HashSet<Type>();
        var queue = new Queue<Type>();
        var references = new List<(MethodBase Caller, MethodBase Target)>();
        void Enqueue(Type type)
        {
            if (scanned.Add(Normalize(type)))
                queue.Enqueue(Normalize(type));
        }

        Enqueue(root);
        while (queue.Count > 0)
        {
            foreach (var reference in IlCallScan.MethodReferences(IlCallScan.WithNested(queue.Dequeue())))
            {
                references.Add((reference.CallerMethod, reference.Target));
                if (reference.Target.DeclaringType is { } declaring && IsHelperOf(root, Normalize(declaring)))
                    Enqueue(declaring);
            }
        }

        return new ScanResult(scanned, references);
    }

    private static List<string> Violations(Type root)
    {
        var scan = Scan(root);
        return scan.References
            .Where(r => r.Target.DeclaringType is { } declaring
                        && !scan.Scanned.Contains(Normalize(declaring))
                        && IsWatchedOrHttp(declaring)
                        && !IsAllowed(r.Target))
            .Select(r => $"{IlCallScan.Outermost(r.Caller.DeclaringType!).Name}::{r.Caller.Name} calls {IlCallScan.Describe(r.Target)}")
            .Distinct(StringComparer.Ordinal)
            .Order(StringComparer.Ordinal)
            .ToList();
    }

    private static bool IsWatchedOrHttp(Type declaring) =>
        HttpClients.Any(h => h.IsAssignableFrom(declaring))
        || WatchedAssemblies.Contains(declaring.Assembly.GetName().Name, StringComparer.Ordinal);

    /// <summary>A compiler-built shape (an anonymous type): data only, emitted into whichever assembly uses it.</summary>
    private static bool IsCompilerGenerated(Type type) =>
        Normalize(type).IsDefined(typeof(System.Runtime.CompilerServices.CompilerGeneratedAttribute), inherit: false);

    private static bool IsAllowed(MethodBase target) =>
        IsAllowedType(target.DeclaringType!)
        || IsCompilerGenerated(target.DeclaringType!)
        || AllowedMembers.Any(a => a.Type == Normalize(target.DeclaringType!) && a.Member == target.Name);

    [Fact(DisplayName = "#4179: QueryDataverseNodeExecutor and its helpers reach Dataverse only through the impersonated read")]
    public void TheExecutor_NeverCallsAnAppOnlyRead()
    {
        var violations = Violations(typeof(QueryDataverseNodeExecutor));

        Assert.True(violations.Count == 0,
            "QueryDataverseNodeExecutor must evaluate its query as the run's user (IImpersonatedCommunicationQuery.QueryAsync). "
            + "It, or a helper type it calls, references a BFF or Dataverse member that is not on the allow-list:\n"
            + string.Join("\n", violations));
    }

    [Fact(DisplayName = "#4179 guard (pin): the executor's impersonated read is seen, and FetchTables' bodies are scanned")]
    public void TheExecutorsImpersonatedRead_IsSeen_AndItsHelpersAreScanned()
    {
        var scan = Scan(typeof(QueryDataverseNodeExecutor));

        Assert.Contains(scan.References, r => r.Target.DeclaringType == typeof(IImpersonatedCommunicationQuery)
                                              && r.Target.Name == nameof(IImpersonatedCommunicationQuery.QueryAsync));
        Assert.Contains(typeof(FetchTables), scan.Scanned);
        Assert.Contains(scan.References, r => IlCallScan.Outermost(r.Caller.DeclaringType!) == typeof(FetchTables));
    }

    [Fact(DisplayName = "#4179 guard (must-fire): an app-only FetchXML read or an app-only Web API read fails the guard")]
    public void AnAppOnlyRead_Fails()
    {
        var violations = Violations(typeof(QueryNodeThatReadsAppOnly));

        Assert.Contains(violations, v => v.Contains("IGenericEntityService.RetrieveMultipleAsync", StringComparison.Ordinal));
        Assert.Contains(violations, v => v.Contains("DataverseWebApiService.RetrieveMultipleAppOnlyAsync", StringComparison.Ordinal));
    }

    [Fact(DisplayName = "#4179 guard (must-fire): a read through any BFF service off the allow-list fails the guard")]
    public void ABffServiceRead_Fails()
    {
        var violations = Violations(typeof(QueryNodeThatReadsThroughABffService));

        Assert.Contains(violations, v => v.Contains("IRecordOwnershipResolver.ResolveOwningTeamAsync", StringComparison.Ordinal));
        Assert.Contains(violations, v => v.Contains("IMembershipResolverService.ResolveAsync", StringComparison.Ordinal));
        Assert.Contains(violations, v => v.Contains("IPlaybookService.GetPlaybookAsync", StringComparison.Ordinal));
        Assert.DoesNotContain(violations, v => v.Contains("GetMetadataAsync", StringComparison.Ordinal));
    }

    [Fact(DisplayName = "#4179 guard (must-fire): an app-only read through a helper type in the node's namespace fails the guard")]
    public void AnAppOnlyReadThroughAHelper_Fails()
    {
        var violations = Violations(typeof(QueryNodeThatReadsThroughAHelper));

        Assert.Contains(violations, v => v.StartsWith(nameof(QueryNodeReadHelper) + "::", StringComparison.Ordinal)
                                         && v.Contains("IGenericEntityService.RetrieveMultipleAsync", StringComparison.Ordinal));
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

/// <summary>Must-fire fixture for <see cref="QueryDataverseNodeImpersonationGuardTests"/>: reads through BFF services. Never called.</summary>
internal sealed class QueryNodeThatReadsThroughABffService(
    IRecordOwnershipResolver owners, IMembershipResolverService memberships, IPlaybookService playbooks, MetadataService metadata)
{
    internal async Task<object?> Read(Guid user)
    {
        var columns = await metadata.GetMetadataAsync("sprk_event", CancellationToken.None);
        var team = await owners.ResolveOwningTeamAsync(null!, CancellationToken.None);
        var matters = await memberships.ResolveAsync(user, "sprk_matter", null, CancellationToken.None);
        var playbook = await playbooks.GetPlaybookAsync(user, CancellationToken.None);
        return (columns, team, matters, playbook);
    }
}

/// <summary>
/// Must-fire fixture for <see cref="QueryDataverseNodeImpersonationGuardTests"/>: the read sits in a helper class of the
/// fixture's own assembly and namespace, as <see cref="FetchTables"/> sits beside the executor. Never called.
/// </summary>
internal sealed class QueryNodeThatReadsThroughAHelper(IGenericEntityService entities)
{
    internal Task<int> Read(string fetchXml) => QueryNodeReadHelper.CountAppOnly(entities, fetchXml);
}

/// <summary>The helper of <see cref="QueryNodeThatReadsThroughAHelper"/>: an app-only read. Never called.</summary>
internal static class QueryNodeReadHelper
{
    internal static async Task<int> CountAppOnly(IGenericEntityService entities, string fetchXml) =>
        (await entities.RetrieveMultipleAsync(new FetchExpression(fetchXml), CancellationToken.None)).Entities.Count;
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
