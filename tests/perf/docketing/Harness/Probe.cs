// =====================================================================================
//  Docketing perf harness. probe: READ-ONLY. WhoAmI, version, DOP hints, and a check that every column the row builders write exists on its
//  table, is valid for create, and that no required column is left unset. Run it before the first write.
// =====================================================================================

using System.Text.Json;
using Microsoft.Xrm.Sdk;

namespace Spaarke.Docketing.PerfHarness;

internal static class Probe
{
    public static async Task<int> RunAsync(Args args)
    {
        using var ctx = HarnessContext.Connect(args);
        await ctx.LoadFactsAsync();
        Console.WriteLine($"env {ctx.EnvUrl}\n  label: {ctx.EnvLabel}\n  org id: {ctx.OrgId}\n  version: {ctx.OrgVersion}");
        Console.WriteLine($"  sdk RecommendedDegreesOfParallelism: {ctx.SdkHint}; web api x-ms-dop-hint: {await ctx.WebApiHintAsync()}");

        var plan = new LoadPlan("probe", Profile.Get("small"), Scenario.Get("base"), null, Groups.All, DateTime.UtcNow.Date);
        var samples = new (string Table, Entity[] Rows)[]
        {
            (Names.Family, new[] { Rows.Family(plan, 0) }),
            (Names.Right, new[] { Rows.Right(plan, 0), Rows.Right(plan, 7000) }),
            (Names.Event, new[] { Rows.Event(plan, 'A', 0), Rows.Event(plan, 'T', 0), Rows.Event(plan, 'C', 0), Rows.Event(plan, 'D', 0), Rows.M3Task("probe", "x", 0, plan.AsOf) }),
        };
        var bad = 0;
        foreach (var (table, rows) in samples)
        {
            var set = rows.SelectMany(r => r.Attributes.Keys).ToHashSet();
            using var attrs = await ctx.GetJsonAsync($"EntityDefinitions(LogicalName='{table}')/Attributes?$select=LogicalName,AttributeType,RequiredLevel,IsValidForCreate,IsSecured")
                              ?? throw new InvalidOperationException($"{table} not found.");
            var byName = attrs.RootElement.GetProperty("value").EnumerateArray().ToDictionary(a => a.GetProperty("LogicalName").GetString()!);
            Console.WriteLine($"\n{table}: {byName.Count} columns; the builders write {set.Count}");
            foreach (var c in set.OrderBy(x => x))
            {
                if (!byName.TryGetValue(c, out var a)) { Console.WriteLine($"  MISSING   {c}"); bad++; continue; }
                var create = a.GetProperty("IsValidForCreate").GetBoolean();
                var secured = a.TryGetProperty("IsSecured", out var s) && s.GetBoolean();
                if (!create || secured) { Console.WriteLine($"  PROBLEM   {c}: validForCreate={create} secured={secured}"); bad++; }
            }
            foreach (var (name, a) in byName.OrderBy(k => k.Key))
            {
                var level = a.GetProperty("RequiredLevel").GetProperty("Value").GetString();
                if (level is "ApplicationRequired" or "SystemRequired" && a.GetProperty("IsValidForCreate").GetBoolean() && !set.Contains(name) && name is not ("ownerid" or "owneridtype"))
                    if (!name.EndsWith("id", StringComparison.Ordinal) || name != $"{table}id") { Console.WriteLine($"  REQUIRED and not written: {name} ({level})"); bad++; }
            }
            using var keys = await ctx.GetJsonAsync($"EntityDefinitions(LogicalName='{table}')/Keys?$select=SchemaName,KeyAttributes,EntityKeyIndexStatus");
            foreach (var k in keys!.RootElement.GetProperty("value").EnumerateArray())
                Console.WriteLine($"  key {k.GetProperty("SchemaName").GetString()} [{string.Join(',', k.GetProperty("KeyAttributes").EnumerateArray().Select(x => x.GetString()))}] {k.GetProperty("EntityKeyIndexStatus").GetString()}");
        }
        Console.WriteLine(bad == 0 ? "\nprobe: every column the builders write exists and is valid for create; no required column is left unset." : $"\nprobe: {bad} problem(s) above.");
        return bad == 0 ? 0 : 2;
    }
}
