using System.Reflection;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Sprk.Bff.Api.Infrastructure.Authentication;
using Sprk.Bff.Api.Infrastructure.ExternalAccess;
using Xunit;

namespace Spaarke.ArchTests;

/// <summary>
/// The portal gives an archived email without its blind-copy line (<see cref="PortalEmailFile"/>). This part of the census keeps that
/// true for every route: a method that sends a file and that a route admitting an external (CIAM) caller reaches must itself go through
/// <see cref="PortalEmailFile.OpenAsync"/>, or be listed in <see cref="SendsNoEmail"/> with the reason why it can never send an email.
/// </summary>
/// <remarks>
/// Uses the closure over the BFF's own calls (<see cref="BuildGraph"/>), so its known limits apply. "Sends a file" is a call to a file,
/// stream or byte result of the framework, or to <c>SendFileAsync</c>; a handler that writes the response body itself is not seen.
/// </remarks>
public sealed partial class ExternalFileStoreRouteCensusTests
{
    private const string EmailFilter = "Sprk.Bff.Api.Infrastructure.ExternalAccess.PortalEmailFile::OpenAsync";

    /// <summary>"{handler} => {sending method}" → why it never sends an email. This list only shrinks.</summary>
    private static readonly IReadOnlyDictionary<string, string> SendsNoEmail = new Dictionary<string, string>(StringComparer.Ordinal)
    {
        [$"{GateHandlers}::GetInvoiceFileContentAsync => {ApiFinance}.StoredFileEndpoints::StreamServableAsync"] =
            "The firm file gate serves only the invoice's own Invoice PDF (IsFirmFile), from the Finance file store, which holds no documents.",
    };

    private static bool SendsAFile(MethodBase target)
    {
        if (target.DeclaringType is not { } declaring)
            return false;
        if (declaring == typeof(Results) || declaring == typeof(TypedResults))
            return target.Name is "File" or "Stream" or "Bytes" or "PhysicalFile" or "VirtualFile";
        return (declaring.Namespace?.StartsWith("Microsoft.AspNetCore.", StringComparison.Ordinal) ?? false)
            && (target.Name == "SendFileAsync"
                || (target.IsConstructor && declaring.Name.Contains("File", StringComparison.Ordinal) && declaring.Name.EndsWith("Result", StringComparison.Ordinal)));
    }

    private static IReadOnlySet<string> FileSenders(IEnumerable<Type> types) =>
        IlCallScan.MethodReferences(types).Where(r => SendsAFile(r.Target))
            .Select(r => ExternalDocumentNarrowingGuardTests.SourceKey(r.Caller, r.CallerMethod)).ToHashSet(StringComparer.Ordinal);

    private static List<string> SenderProblems(
        IEnumerable<Ciam> ciamRoutes, CallGraph graph, IReadOnlySet<string> senders, IReadOnlyDictionary<string, string> sendsNoEmail, string filter)
    {
        var problems = new List<string>();
        var used = new HashSet<string>(StringComparer.Ordinal);
        foreach (var routes in ciamRoutes.Where(r => r.Handler?.DeclaringType is not null)
                     .GroupBy(r => ExternalDocumentNarrowingGuardTests.SourceKey(r.Handler!.DeclaringType!, r.Handler), StringComparer.Ordinal))
        {
            var seen = new HashSet<string>(StringComparer.Ordinal) { routes.Key };
            var queue = new Queue<string>(seen);
            while (queue.TryDequeue(out var node))
            {
                graph.Calls.TryGetValue(node, out var next);
                if (senders.Contains(node) && next?.Contains(filter) != true)
                {
                    var id = $"{routes.Key} => {node}";
                    if (sendsNoEmail.TryGetValue(id, out var why) && !string.IsNullOrWhiteSpace(why))
                        used.Add(id);
                    else
                        problems.Add($"A portal route sends a file that does not go through PortalEmailFile.OpenAsync: {id}\n    routes: {string.Join("; ", routes.Select(r => r.Route))}");
                }

                foreach (var target in next ?? [])
                {
                    if (seen.Add(target))
                        queue.Enqueue(target);
                }
            }
        }

        problems.AddRange(sendsNoEmail.Keys.Where(k => !used.Contains(k)).Order(StringComparer.Ordinal).Select(k => $"STALE entry (no longer reached): {k}"));
        return problems;
    }

    [Fact(DisplayName = "Every portal route that sends a document's file goes through PortalEmailFile.OpenAsync")]
    public async Task CiamRoutes_SendDocumentFilesOnlyThroughTheEmailFileFilter()
    {
        var senders = FileSenders(BffTypes.Value);
        foreach (var app in new[] { _booted.Development, _booted.Production })
        {
            using var scope = app.Services.CreateScope();
            var provider = scope.ServiceProvider.GetRequiredService<IAuthorizationPolicyProvider>();
            var ciam = new List<Ciam>();
            foreach (var endpoint in app.Endpoints.Where(e => e.Metadata.GetMetadata<IAllowAnonymous>() is null))
            {
                var policy = await RouteAuthorizationGuardTests.MiddlewarePolicyAsync(provider, endpoint);
                if (policy?.AuthenticationSchemes.Contains(AuthSchemes.Ciam) == true)
                    ciam.Add(new Ciam(endpoint.RoutePattern.RawText ?? string.Empty, endpoint.Metadata.GetMetadata<MethodInfo>()));
            }

            Assert.True(ciam.Count(c => c.Route.EndsWith("/documents/{documentId:guid}/content", StringComparison.Ordinal)) == 4,
                $"{app.Environment}: the four document content routes were not read — the scan is broken.");
            var problems = SenderProblems(ciam, BffGraph.Value, senders, SendsNoEmail, EmailFilter);
            Assert.True(problems.Count == 0, $"{app.Environment}:\n" + string.Join("\n", problems));
        }
    }

    [Fact(DisplayName = "Control: a route that sends a file past the filter, directly or two calls away, and a stale entry are found; one that uses the filter, one that sends nothing and a listed one are not")]
    public void Senders_MustFireAndMustNotFire()
    {
        var types = new[] { typeof(SenderControlUnfiltered), typeof(SenderControlFiltered), typeof(SenderControlHelper) }
            .SelectMany(IlCallScan.WithNested).ToList();
        var graph = BuildGraph(types, Census);
        var senders = FileSenders(types);
        var helper = NodeOf(typeof(SenderControlHelper), "Send");
        var none = new Dictionary<string, string>();

        List<string> Problems(Type type, string method, IReadOnlyDictionary<string, string>? listed = null) => SenderProblems(
            [new Ciam("GET /control", HandlerOf(type, method))], graph, senders, listed ?? none, $"{typeof(SenderControlHelper).FullName}::Filter");

        Assert.Contains(Problems(typeof(SenderControlUnfiltered), "Direct"), p => p.Contains("SenderControlUnfiltered::Direct"));
        Assert.Contains(Problems(typeof(SenderControlUnfiltered), "Indirect"), p => p.Contains(helper));
        Assert.Empty(Problems(typeof(SenderControlFiltered), "Handle"));
        Assert.Empty(Problems(typeof(SenderControlFiltered), "Nothing"));

        var id = $"{NodeOf(typeof(SenderControlUnfiltered), "Indirect")} => {helper}";
        Assert.Empty(Problems(typeof(SenderControlUnfiltered), "Indirect", new Dictionary<string, string> { [id] = "a control" }));
        Assert.NotEmpty(Problems(typeof(SenderControlUnfiltered), "Indirect", new Dictionary<string, string> { [id] = " " }));
        Assert.Contains($"STALE entry (no longer reached): {id}",
            Problems(typeof(SenderControlFiltered), "Nothing", new Dictionary<string, string> { [id] = "a control" }));
    }
}

internal static class SenderControlUnfiltered
{
    internal static async Task<IResult> Direct(Stream stream)
    {
        await Task.Yield();
        return Results.File(stream, "application/octet-stream");
    }

    internal static IResult Indirect(Stream stream) => SenderControlHelper.Send(stream);
}

internal static class SenderControlFiltered
{
    internal static async Task<IResult> Handle(Stream stream) => TypedResults.Stream(await SenderControlHelper.Filter(stream));

    internal static IResult Nothing() => Results.Ok();
}

internal static class SenderControlHelper
{
    internal static IResult Send(Stream stream) => Results.Stream(stream);

    internal static Task<Stream> Filter(Stream stream) => Task.FromResult(stream);
}
