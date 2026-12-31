using Spaarke.Dataverse.Invariants;
using Spaarke.Dataverse.Bulk;
using Spaarke.Dataverse.Ip;
using Spaarke.Dataverse.Onboarding;
using Sprk.Bff.Api.Api.Onboarding;
using Sprk.Bff.Api.Services.Onboarding;
using Sprk.Bff.Api.Services.RecordCreation;
using Sprk.Bff.Api.Services.Signals;
using Xunit;
using BffIpStatusRules = Sprk.Bff.Api.Services.Ip.IpStatusRules;

namespace Spaarke.ArchTests;

/// <summary>
/// spaarke-ip-module-r1 task 029d (uac-r2 ruling 2026-12-10, design-4043 §7 (c) and (d)): onboarding's landing columns on the IP record
/// tables (<see cref="IpLanding.Columns"/>) are the import writer's alone, and never a permission on the user path.
/// </summary>
/// <remarks>
/// <para><b>(d) No BFF route accepts them from a user body.</b> Every IP record table the BFF creates declares every landing column
/// <see cref="RecordTableRule.WriterOnlyColumns"/> (refused to every generic writer, whoever it writes as; the writers that ask the
/// refusal are pinned by <c>BillingExportClaimWriterOnlyGuardTests</c>) and <see cref="RecordTableRule.MappingProtectedColumns"/>. The IP
/// typed routes parse an allow-list of their own columns, none of which is a landing column: the scan below finds no type of theirs naming
/// one.</para>
/// <para><b>(c) The user path never reads them.</b> The BFF types that name a landing column (an IL string load, so an inlined constant
/// is found, in any form a writer sends it) or reference <see cref="IpLanding"/> are <see cref="RecordTableRules"/>, which only
/// declares them writer-only, and the onboarding types the fact names, which are on no user path and touch no IP record. In <c>Spaarke.Dataverse</c> they are exactly <see cref="IpLanding"/> and <see cref="IpStatusDerivation"/>,
/// whose closed-on-landing rule keys on the Migration principal first (the person must-fire is <c>IpStatusCoreTests</c>).</para>
/// <para><b>Not covered</b>: a column name built at run time. (The renewal table, unregistered until task 063b, is registered now.) Enforced by: this guard (CI and the Stop hook), with
/// must-fire and must-not-fire controls.</para>
/// </remarks>
public sealed class IpLandingColumnGuardTests
{
    /// <summary>The IP record tables the BFF's create registry holds; each must declare every landing column writer-only.</summary>
    private static readonly string[] RegisteredTables =
        [
            "sprk_ipfamily", "sprk_ipright", "sprk_iprightlink", "sprk_ipinventor", "sprk_ipinventorlink", "sprk_ipownership",
            // Task 051: the trademark class rows and design items entered the create registry (the class and design rules).
            "sprk_iptrademarkclass", "sprk_ipdesignitem",
            // Task 063b: the renewal entered the create registry (its user update allow-list; generic create and delete refused).
            "sprk_iprenewal",
        ];

    /// <summary>Landing tables with no create-registry entry, each with why.</summary>
    private static readonly IReadOnlyDictionary<string, string> Unregistered = new Dictionary<string, string>(StringComparer.Ordinal)
    {
    };

    [Fact(DisplayName = "Task 029d: every IP record table declares every landing column writer-only and mapping-protected")]
    public void EveryIpRecordTable_RefusesTheLandingColumnsToAUserBody()
    {
        Assert.Equal(
            IpLanding.Tables.Order(StringComparer.Ordinal),
            RegisteredTables.Concat(Unregistered.Keys).Order(StringComparer.Ordinal));

        foreach (var table in RegisteredTables)
        {
            var rule = RecordTableRules.Find(table);
            Assert.True(rule is not null, $"{table} has no create-registry entry");
            foreach (var column in IpLanding.Columns)
            {
                Assert.True(rule!.WriterOnlyColumns.Contains(column), $"{table}.{column} is not writer-only");
                Assert.True(rule.MappingProtectedColumns.Contains(column), $"{table}.{column} is not mapping-protected");
                Assert.NotNull(RecordTableRules.RefuseWriterOnlyColumns(table, [column]));
            }
        }

        foreach (var table in Unregistered.Keys)
            Assert.Null(RecordTableRules.Find(table));
    }

    [Fact(DisplayName = "Task 029d: only the create registry names a landing column in the BFF, and only the landing and status cores and the load in Spaarke.Dataverse")]
    public void NothingOnTheUserPath_ReadsALandingColumn()
    {
        // The import batch has a source system of its own (sprk_importbatch.sprk_sourcesystem), which its create sets: no landed row is read.
        // The person-answers route (data-onboarding task 035) is no user path: only the load's application user may call it. It reads the batch's
        // own source system, and finds CONTACTS by their source key; it reads no IP record.
        // The Signal evaluation's probe (data-onboarding task 041) runs as the application, on no user path: it orders the import batches by their
        // own id, which is spelled like the lookup, to read which are Released. It reads no landed row.
        Assert.Equal(
            [typeof(PersonAnswersEndpoints), typeof(OnboardingBatchCreateService), typeof(PersonAnswersService), typeof(RecordTableRules), typeof(SignalEvaluationProbe)],
            Namers(typeof(Program).Assembly.GetTypes()));
        Assert.Equal(
            // The load itself (spaarke-data-onboarding-r1): its column names, the writer that sets them, and the guard that reads a row's batch.
            // LandedRecord holds the writer's rule for a batch's own record, which the validation of a batch asks as well.
            // RecordInvariants reads the list of tables only, to close them to a load.
            new[] { typeof(BulkRecordWriter), typeof(IpLanding), typeof(IpStatusDerivation), typeof(LandedRecord), typeof(LandingColumns), typeof(MigrationGuard), typeof(RecordInvariants) }.OrderBy(t => t.FullName, StringComparer.Ordinal),
            Namers(typeof(IpLanding).Assembly.GetTypes()));
        // The library reads IP rows for the BFF; it names no landing column.
        Assert.Contains(typeof(IpRenewalHistorySource), RulesDataLibrary.Types);
        Assert.Empty(Namers(RulesDataLibrary.Types));
    }

    [Fact(DisplayName = "Task 029d: the landing-column scan fires on a type naming one in any written form (must-fire) and not on a neighbour (must-not-fire)")]
    public void TheLandingScanFires_AndAllowsNeighbours()
    {
        foreach (var fixture in new[] { typeof(IpLandingNamesTheColumn), typeof(IpLandingNamesTheBind), typeof(IpLandingReadsTheList) })
            Assert.Equal([fixture], Namers(IlCallScan.WithNested(fixture)));

        Assert.Empty(Namers(IlCallScan.WithNested(typeof(IpLandingNamesNeighbours))));
    }

    [Fact(DisplayName = "Task 029d: the BFF's status rules run the shared status core and keep no decision of their own")]
    public void TheBffStatusRules_RunTheSharedCore()
    {
        var references = IlCallScan.MethodReferences(IlCallScan.WithNested(typeof(BffIpStatusRules))).ToList();
        Assert.Contains(references, r => r.Target.DeclaringType == typeof(IpStatus) && r.Target.Name == nameof(IpStatus.Plan));
        Assert.DoesNotContain(IlCallScan.DeclaredBodies(typeof(BffIpStatusRules)), m => m.Name == "Evaluate");
    }

    /// <summary>The outermost types that name a landing column (any written form) or reference <see cref="IpLanding"/>.</summary>
    private static IReadOnlyList<Type> Namers(IEnumerable<Type> types)
    {
        var all = types as IReadOnlyCollection<Type> ?? types.ToList();
        var columns = IpLanding.Columns.ToHashSet(StringComparer.OrdinalIgnoreCase);
        var naming = IlCallScan.StringLoads(all)
            .Where(s => s.Value is { } value && columns.Contains(Sprk.Bff.Api.Services.Access.SecureRootInheritance.NormalizeColumn(value)))
            .Select(s => IlCallScan.Outermost(s.Caller));
        var referencing = IlCallScan.MethodReferences(all)
            .Where(r => r.Target.DeclaringType == typeof(IpLanding))
            .Select(r => IlCallScan.Outermost(r.Caller));
        return naming.Concat(referencing).Distinct().OrderBy(t => t.FullName, StringComparer.Ordinal).ToList();
    }
}

// Compiled control fixtures for IpLandingColumnGuardTests. Top-level types (the scan attributes nested types to their outermost one).
// Never run; only their IL is read.

/// <summary>MUST FIRE: names a landing column.</summary>
internal static class IpLandingNamesTheColumn
{
    internal static string Read(IReadOnlyDictionary<string, object?> body) => body.ContainsKey("sprk_sourcesystem") ? "import" : "user";
}

/// <summary>MUST FIRE: names the import batch as a bind key.</summary>
internal static class IpLandingNamesTheBind
{
    internal static string Key() => "sprk_importbatchid@odata.bind";
}

/// <summary>MUST FIRE: reads the landing list.</summary>
internal static class IpLandingReadsTheList
{
    internal static int Count() => IpLanding.Columns.Count;
}

/// <summary>MUST NOT FIRE: neighbouring names.</summary>
internal static class IpLandingNamesNeighbours
{
    internal static string[] Names() => ["sprk_sourcesystemname", "sprk_source", "sprk_importbatchstatus", "sprk_sourcenote"];
}
