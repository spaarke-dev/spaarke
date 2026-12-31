using System.Text.Json;
using FluentAssertions;
using Sprk.Bff.Api.Tests.Integration.DataMutation.Signals;

namespace Sprk.Bff.Api.Tests.Integration.DataMutation.RouteBudgets;

/// <summary>
/// One route's call budget: the most external calls one request may make, per boundary, and the table-metadata reads it may repeat.
/// </summary>
/// <param name="Dataverse">Calls that reach Dataverse (the SDK interfaces, the caller's Web API client, the caller-access probe).</param>
/// <param name="Graph">Calls that reach Microsoft Graph (including the SharePoint Embedded file facade and the mail send).</param>
/// <param name="ServiceBus">Jobs put on a Service Bus queue.</param>
/// <param name="MetadataReads">Table-metadata reads (<c>EntityDefinitions(...)</c>, sub-paths included) that reach Dataverse.</param>
/// <param name="DuplicateMetadataReads">Metadata reads beyond the first of the same path: a path read three times counts two.</param>
internal sealed record RouteBudget(int Dataverse, int Graph, int ServiceBus, int MetadataReads, int DuplicateMetadataReads);

/// <summary>
/// bff-performance-r1 task 003 (spec FR-08, P8): the ratchet baseline of per-route call counts and the check a budget test makes
/// against it. The baseline is <c>route-call-budgets.json</c> (copied next to the test assembly): today's counts, so a change
/// that makes a route call more, or read one table's metadata twice, fails its route's test. A change may LOWER a number;
/// RAISING one is a reviewed edit of that file in the same PR, which is the whole point of the ratchet; an entry's <c>_reason</c>
/// says what its number is made of.
/// </summary>
internal static class RouteCallBudgets
{
    public const string FileName = "route-call-budgets.json";

    private static readonly JsonSerializerOptions Json = new() { PropertyNameCaseInsensitive = true };

    /// <summary>The route's baseline from the checked-in file. A route with no entry is a failure, never a free pass.</summary>
    public static RouteBudget Baseline(string route)
    {
        var path = Path.Combine(AppContext.BaseDirectory, "RouteBudgets", FileName);
        File.Exists(path).Should().BeTrue($"the ratchet baseline {FileName} is copied next to the test assembly");
        using var document = JsonDocument.Parse(File.ReadAllText(path));
        var routes = document.RootElement.GetProperty("routes");
        routes.TryGetProperty(route, out var entry).Should().BeTrue($"{FileName} must name the route '{route}'");
        return entry.Deserialize<RouteBudget>(Json)!;
    }

    /// <summary>What one request actually made, as the numbers a budget holds.</summary>
    public static RouteBudget Observed(RouteCallProfile profile)
    {
        var counts = profile.Counts();
        return new RouteBudget(
            counts.Dataverse, counts.Graph, counts.ServiceBus, profile.MetadataReads.Count,
            counts.DuplicateMetadataReads.Sum(d => d.Count - 1));
    }

    /// <summary>Every number of <paramref name="observed"/> that is above <paramref name="budget"/>, each as a sentence naming the raise it would need.</summary>
    public static IReadOnlyList<string> Violations(string route, RouteBudget observed, RouteBudget budget)
    {
        var violations = new List<string>();
        Check("Dataverse calls", observed.Dataverse, budget.Dataverse);
        Check("Graph calls", observed.Graph, budget.Graph);
        Check("Service Bus jobs", observed.ServiceBus, budget.ServiceBus);
        Check("table-metadata reads", observed.MetadataReads, budget.MetadataReads);
        Check("duplicate table-metadata reads", observed.DuplicateMetadataReads, budget.DuplicateMetadataReads);
        return violations;

        void Check(string what, int actual, int allowed)
        {
            if (actual > allowed)
                violations.Add($"{route}: {actual} {what}, the baseline allows {allowed}");
        }
    }

    /// <summary>The route's request stayed within its baseline; otherwise the failure lists the profile's per-site table.</summary>
    public static void AssertWithinBaseline(string route, RouteCallProfile profile)
    {
        var violations = Violations(route, Observed(profile), Baseline(route));
        violations.Should().BeEmpty(
            $"a route may make fewer calls than its baseline but never more. Lower the number in {FileName} when a change removes calls; "
            + $"raise it only in a PR that says why (the reviewer sees the edit).{Environment.NewLine}"
            + $"{profile.Table()}{string.Join(Environment.NewLine, profile.DuplicateMetadataReads)}");
    }
}
