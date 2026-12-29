// =====================================================================================
//  THROWAWAY SPIKE HARNESS (spaarke-data-onboarding-r1 task 003). NOT product code.
// =====================================================================================
//  Measures Dataverse bulk-write behaviour on the temporary table sprk_onboardingspike
//  (created and removed by New-/Remove-ThroughputSpikeTable.ps1). Task 004 reruns it at
//  volume on a customer-sized environment.
//
//  Isolation: this folder is never added to Spaarke.sln, src/, tests/ or any product csproj,
//  and nothing under src/ references it. It is removed at project wrap-up (task 090).
//  Authentication: Azure.Identity AzureCliCredential (run `az login` first). ADR-028: no client
//  secret, no connection string with a secret. There is deliberately no default environment.
//  Data: synthetic generated values only (NFR-07). CSVs hold numbers, ids and fixed labels.
//
//  Scenarios (first argument), all take --env https://<org>.crm.dynamics.com
//  (or DATAVERSE_URL), --affinity on|off (default off), --row-cap N (default 50000),
//  --hint-source sdk|header (where `--dop hint` reads the hint; default sdk), --results <dir>:
//    env-facts                      DOP hint, response headers, table and key state, row count
//    bulk --tag T --message create|upsert --size 100|500|1000 --dop N|hint --rows N
//         --keys alternate|guid [--transport sdk|webapi] [--inject-dupes N] [--observe-changes]
//    matrix [--transport sdk|webapi|both] [--messages ..] [--sizes ..] [--dops ..]
//           [--key-modes ..] [--run r1] [--rows N] [--plan-only]
//    retry-probe [--burst 80] [--ramp]   (run with --affinity on for the burst)
//    reserved-chars [--extended]
//    id-order
//    delete-all [--method bulkdelete|executemultiple]
//    selftest                       offline check of the harness's own logic; needs no environment or login
//
//  Exit codes: 0 ok, 2 usage or failure, 3 stopped on sustained throttling, 4 reserved-character
//  probe says "escalate" (a result outside the expected pattern; stop and report to the owner).
// =====================================================================================

using Spaarke.Onboarding.ThroughputSpike;

if (args.Length == 0 || args[0] is "-h" or "--help" or "help")
{
    Console.WriteLine("Scenarios: selftest | env-facts | bulk | matrix | retry-probe | reserved-chars | id-order | delete-all. See the header of Program.cs.");
    return 2;
}

if (args[0] == "selftest") return SelfTest.Run();

try
{
    var parsed = new Args(args);
    using var ctx = SpikeContext.Connect(parsed);
    Console.WriteLine($"Connected. scenario={parsed.Scenario} affinity-cookie={(ctx.AffinityCookie ? "on" : "off")} " +
                      $"sdk-recommended-dop={ctx.Service.RecommendedDegreesOfParallelism} row-budget={ctx.Budget.Used}/{ctx.Budget.Cap}");
    switch (parsed.Scenario)
    {
        case "env-facts": await BulkScenarios.EnvFactsAsync(ctx); return 0;
        case "bulk": return await BulkScenarios.RunBulkAsync(ctx, parsed);
        case "matrix": return await BulkScenarios.RunMatrixAsync(ctx, parsed);
        case "retry-probe": return await BulkScenarios.RetryProbeAsync(ctx, parsed);
        case "reserved-chars": return await ReservedCharacterProbe.RunAsync(ctx, parsed);
        case "id-order": await BulkScenarios.IdOrderAsync(ctx, parsed); return 0;
        case "delete-all": await BulkScenarios.DeleteAllAsync(ctx, parsed); return 0;
        default:
            Console.Error.WriteLine($"Unknown scenario '{parsed.Scenario}'.");
            return 2;
    }
}
catch (Exception ex)
{
    Console.Error.WriteLine($"ERROR: {ex.Message}");
    return 2;
}
