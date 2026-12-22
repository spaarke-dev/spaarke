// =====================================================================================
//  Docketing perf harness (spaarke-rules-engine-r1 task 016: M2, M3, M6, M8; task 017 reuses load-assets).
//  A measurement tool: not part of Spaarke.sln, src/ or any KEEP-path test. Synthetic data only.
//  Authentication: Azure.Identity AzureCliCredential (run `az login` first; ADR-028: no client secret). There is deliberately no default
//  environment: --env https://<org>.crm.dynamics.com is required on every command. Results CSVs go to ./results (every row records
//  env URL, UTC time, run tag, org id, org version and the environment label).
//
//  Commands (all take --env and --run <tag>, 2 to 16 lower-case letters or digits; every row written is named "PERF-DK-{run}-..."):
//    selftest                                   offline checks of the harness's own logic; no environment, no login
//    probe     --env                            READ-ONLY: WhoAmI, version, DOP hints, and the columns the row builders write
//    load-assets --profile small|mid --scenario base|stress [--synthetic] [--source <dir>] [--limit N] [--groups default|all|rights,actions,
//                closedtasks,opentasks,olddocket] [--asof yyyy-MM-dd] [--size 500] [--dop 8] [--plan-only] [--confirm-rows N]
//    m2        --profile --scenario [--limit] [--sets rights,actions] [--dops 1,2,4,8,16] [--page 5000] [--repeat 1]      (read-only)
//    m3        [--paths single,executemultiple,createmultiple,upsertmultiple] [--sizes 100,500,1000] [--dops 1,2,4,8,16,32]
//              [--rows-per-cell 1000] [--max-cell-rows 4000] [--plan-only] [--confirm-rows N]
//    m6        [--asof yyyy-MM-dd] [--extrapolate 100000,221250,...] [--repeat 2] [--no-count-table]                      (read-only)
//    m8        [--rows 20000] [--path createmultiple] [--size 1000] [--dop 8] [--partition none|day] [--ttl-rows 1000] [--ttl-seconds 900]
//              [--ttl-observe-minutes 0] [--plan-only] [--confirm-rows N]
//  Task 017 prototype commands (the real docket build 415 and impact preview 414 do not exist yet; every result is "prototype, DEV, provisional"):
//    m4        --run --build <buildTag> --profile small|mid [--scenario base|stress] [--limit N] [--asof yyyy-MM-dd] [--chunk-size 5000] [--size 500] [--dop 8]
//              [--chunk-dop 1] [--tasks-per-right base|stress] [--eval-path index|all] [--us-share 100] [--kill-at 0.5] [--resume] [--plan-only] [--confirm-rows N]
//              a chunked docket build over the tagged Active and In-force rights; ledger results/m4-ledger-{buildTag}.jsonl; rows PERF-DK-{run}-B{buildTag}-{right}-{intent}
//    m4-verify --run --build <buildTag> (same plan arguments as m4)   READ-ONLY: duplicates (must be 0), missing vs the plan, chunks re-done
//    m5        --run --duration S --rate R [--label baseline|with-m4] [--baseline-csv file] [--plan-only] [--confirm-rows N]   interference probe (single-row update + retrieve)
//    m7        --run --change us-patent-rules --profile small|mid [--scenario] [--limit] [--mode shift|disable|both] [--chunk-size 5000] [--plan-only]   impact preview, NO writes
//    dry-eval  [--profile small] [--count 1000] [--tasks-per-right base]   OFFLINE m4 and m7 compute over synthetic in-memory rights (no environment)
//    cleanup   [--plan-only] [--confirm-rows N]   deletes every row carrying the tag (events, rights, families), after the untagged-reference check
//  Write commands refuse to run unless --confirm-rows equals the planned total that --plan-only printed.
//  --env-label is required for any environment but DEV (DEV rows are labelled "DEV, not representative / provisional").
//
//  Exit codes: 0 ok, 1 selftest failed, 2 usage or failure, 3 stopped on sustained throttling (429s), 4 cleanup refused (untagged rows reference
//  tagged rows), 5 cleanup left tagged rows, 6 a throwaway M8 table was not dropped.
// =====================================================================================

using Spaarke.Docketing.PerfHarness;

if (args.Length == 0 || args[0] is "-h" or "--help" or "help")
{
    Console.WriteLine("Commands: selftest | probe | load-assets | m2 | m3 | m6 | m8 | m4 | m4-verify | m5 | m7 | dry-eval | cleanup. See the header of Program.cs.");
    return 2;
}

try
{
    var parsed = new Args(args);
    switch (parsed.Command)
    {
        case "selftest": return SelfTest.Run();
        case "probe": return await Probe.RunAsync(parsed);
        case "load-assets": return await LoadAssets.RunAsync(parsed);
        case "m3": return await M3.RunAsync(parsed);
        case "m8": return await M8.RunAsync(parsed);
        case "m2": return await M2.RunAsync(parsed);
        case "m6": return await M6.RunAsync(parsed);
        case "m4": return await M4.RunAsync(parsed);
        case "m4-verify": return await M4Verify.RunAsync(parsed);
        case "m5": return await M5.RunAsync(parsed);
        case "m7": return await M7.RunAsync(parsed);
        case "dry-eval": return DryEval.Run(parsed);
        case "cleanup":
            {
                HarnessContext.RequireEnv(parsed);
                using var ctx = HarnessContext.Connect(parsed);
                return await Cleanup.RunAsync(ctx, parsed);
            }
        default:
            Console.Error.WriteLine($"Unknown command '{parsed.Command}'.");
            return 2;
    }
}
catch (Exception ex)
{
    Console.Error.WriteLine($"ERROR: {ex.Message}");
    return 2;
}
