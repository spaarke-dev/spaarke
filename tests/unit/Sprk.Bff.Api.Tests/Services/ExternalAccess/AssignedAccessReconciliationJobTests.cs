// unified-access-control-r2 task 142, criterion 16 — the Assigned-To safety net (every 5 minutes; writes ON for create,
// convert and renew; revoke-on-change behind its own switch — owner R3/(g) as amended by round 3 R3/R4). The PRODUCTION
// job and materializer run; the doubles are AssignedAccessTestDoubles' module boundaries.

using System.Text.Json;
using FluentAssertions;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Spaarke.Dataverse;
using Spaarke.Scheduling;
using Sprk.Bff.Api.Infrastructure.ExternalAccess;
using Sprk.Bff.Api.Services.ExternalAccess;
using Xunit;
using static Sprk.Bff.Api.Tests.AccessControl.AssignedAccessTestDoubles;

namespace Sprk.Bff.Api.Tests.Services.ExternalAccess;

public class AssignedAccessReconciliationJobTests
{
    private const string Attorney1 = "sprk_assignedattorney1";
    private const string DeploymentTenant = "00000000-0000-0000-0000-0000000000dd";

    private readonly Harness _h = new();

    private async Task<JobRunResult> RunAsync(
        bool? revokeOnChange = null, string? tenant = DeploymentTenant, AssignedAccessReconciliationJob? job = null,
        Microsoft.Extensions.Logging.ILogger<AssignedAccessReconciliationJob>? logger = null)
    {
        var settings = new Dictionary<string, string?>();
        if (tenant is not null) settings["AzureAd:TenantId"] = tenant;
        if (revokeOnChange is { } on) settings[AssignedAccessReconciliationJob.RevokeOnChangeConfigKey] = on.ToString();
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(settings).Build();
        _h.Configuration = configuration;

        var services = new ServiceCollection();
        services.AddSingleton<AssignedAccessStore>(_h.Store);
        services.AddScoped(_ => _h.Materializer);
        services.AddScoped(_ => _h.RestrictedRemover);
        services.AddSingleton(_ => Sprk.Bff.Api.Tests.DataMutation.ExternalAccess.SecureChildShareWorld.EntitiesOver(() => _filing).Object);
        using var provider = services.BuildServiceProvider();

        job ??= new AssignedAccessReconciliationJob(
            provider.GetRequiredService<IServiceScopeFactory>(), _h.Time, configuration,
            logger ?? NullLogger<AssignedAccessReconciliationJob>.Instance);
        return await job.ExecuteAsync(
            new JobRunContext(Guid.NewGuid(), "corr-142", JobRunTrigger.ManualAdmin, new Dictionary<string, object>()),
            CancellationToken.None);
    }

    private static JsonElement Result(JobRunResult result)
    {
        using var doc = JsonDocument.Parse(result.ResultJson!);
        return doc.RootElement.Clone();
    }

    private Guid AssignedMatter(Guid? contact = null)
    {
        var matter = Guid.NewGuid();
        _h.Store.Assign(ExternalGrantRootType.Matter, matter, Attorney1, contact ?? _h.Contact());
        return matter;
    }

    [Fact]
    public async Task ARun_MaterializesEveryRootWithAnAssignedColumn_AWriteMadeOutsideTheProduct()
    {
        var c1 = _h.Contact();
        var c2 = _h.Contact();
        var m1 = AssignedMatter(c1);
        var project = Guid.NewGuid();
        _h.Store.Assign(ExternalGrantRootType.Project, project, Attorney1, c2);

        var result = await RunAsync();

        result.Success.Should().BeTrue(result.ErrorMessage);
        _h.Grants.ActiveRowsOf(m1, c1).Should().ContainSingle();
        _h.Grants.ActiveRowsOf(project, c2).Should().ContainSingle();
        Result(result).GetProperty("candidates").GetInt32().Should().Be(2);
    }

    /// <summary>
    /// Task 158 r1: the inherited-share provenance rows (owner round 30) live in the same ledger table but are not
    /// Assigned-To rows — a root that holds only such rows is not this job's candidate, so they never count toward its scan
    /// bound (an environment with many inherited shares would otherwise truncate, and fail, every run).
    /// </summary>
    [Fact]
    public async Task ARootHoldingOnlyInheritedShareProvenance_IsNotACandidate()
    {
        var assigned = AssignedMatter();
        var filed = Guid.NewGuid();
        await _h.Store.CreateInheritedLedgerAsync(ExternalGrantRootType.WorkAssignment, filed, "sprk_matter", Guid.NewGuid(),
            DataversePrincipalRef.User(Guid.NewGuid()), new AssignedAccessLedgerWrite(AssignedAccessState.Shared, null, GrantedLevel: 1),
            CancellationToken.None);

        var result = await RunAsync();

        result.Success.Should().BeTrue(result.ErrorMessage);
        Result(result).GetProperty("candidates").GetInt32().Should().Be(1, $"only {assigned} has an Assigned-To column or row");
    }

    [Fact]
    public async Task ASecondRun_OverUnchangedRoots_MakesZeroWrites()
    {
        AssignedMatter();
        await RunAsync();
        var after = _h.TotalWrites;

        var second = await RunAsync();

        second.Success.Should().BeTrue(second.ErrorMessage);
        _h.TotalWrites.Should().Be(after);
        Result(second).GetProperty("writes").GetInt32().Should().Be(0);
    }

    [Fact]
    public async Task AFieldClearedOutsideTheProduct_IsRevisitedThroughItsLedgerRow_AndRevokedWhenTheSwitchIsOn()
    {
        var contact = _h.Contact();
        var matter = AssignedMatter(contact);
        await RunAsync();
        _h.Store.Assign(ExternalGrantRootType.Matter, matter, Attorney1, null); // a grid edit

        var result = await RunAsync(revokeOnChange: true);

        result.Success.Should().BeTrue(result.ErrorMessage);
        _h.Grants.ActiveRowsOf(matter, contact).Should().BeEmpty();
    }

    [Fact]
    public async Task WithTheSwitchOff_TheRemovalIsReportOnly_WouldRevoke_AndTheRunIsStillClean()
    {
        var contact = _h.Contact();
        var matter = AssignedMatter(contact);
        await RunAsync();
        _h.Store.Assign(ExternalGrantRootType.Matter, matter, Attorney1, null);

        var result = await RunAsync(revokeOnChange: null);

        result.Success.Should().BeTrue(result.ErrorMessage);
        _h.Grants.ActiveRowsOf(matter, contact).Should().ContainSingle("report-only keeps the access");
        var json = Result(result);
        json.GetProperty("wouldRevoke").GetInt32().Should().Be(1);
        json.GetProperty("revokeOnChange").GetBoolean().Should().BeFalse();
    }

    [Fact]
    public async Task TheRevokeSwitch_IsReportOnlyUnlessExplicitlyTrue()
    {
        var job = new AssignedAccessReconciliationJob(
            new ServiceCollection().BuildServiceProvider().GetRequiredService<IServiceScopeFactory>(), _h.Time,
            new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
            {
                [AssignedAccessReconciliationJob.RevokeOnChangeConfigKey] = "yes",
            }).Build(),
            NullLogger<AssignedAccessReconciliationJob>.Instance);

        job.RevokeOnChangeEnabled.Should().BeFalse("an unparseable value is report-only");
    }

    [Fact]
    public void TheJobShipsEnabled_EveryFiveMinutes_PerOwnerR3R4()
    {
        AssignedAccessReconciliationJob.DefaultCronSchedule.Should().Be("*/5 * * * *");
        AssignedAccessReconciliationJob.JobIdConstant.Should().Be("assigned-access-reconciliation");
    }

    [Fact]
    public async Task ARunWhoseScanFaults_RecordsSuccessFalse_NeverNothingToReconcile()
    {
        AssignedMatter();
        _h.Store.FailScan = true;

        var result = await RunAsync();

        result.Success.Should().BeFalse();
        Result(result).GetProperty("status").GetString().Should().Be(AssignedAccessReconciliationJob.StatusError);
        result.ErrorMessage.Should().Contain("could not be read");
    }

    [Fact]
    public async Task ATruncatedScan_IsReportedTruncated_NotClean()
    {
        AssignedMatter();
        AssignedMatter();
        _h.Store.ScanCeiling = 1;

        var result = await RunAsync();

        result.Success.Should().BeFalse();
        result.ErrorMessage.Should().Contain("TRUNCATED");
        Result(result).GetProperty("truncated").GetBoolean().Should().BeTrue();
    }

    [Fact]
    public async Task MoreRootsThanOneRunTakes_Rotate_AndEveryRootIsVisitedWithinTwoRuns()
    {
        var matters = Enumerable.Range(0, AssignedAccessReconciliationJob.MaxRootsPerRun + 5).Select(_ => AssignedMatter()).ToList();
        var services = new ServiceCollection();
        services.AddSingleton<AssignedAccessStore>(_h.Store);
        services.AddScoped(_ => _h.Materializer);
        services.AddScoped(_ => _h.RestrictedRemover);
        services.AddSingleton(_ => Sprk.Bff.Api.Tests.DataMutation.ExternalAccess.SecureChildShareWorld.EntitiesOver(() => _filing).Object);
        using var provider = services.BuildServiceProvider();
        var job = new AssignedAccessReconciliationJob(
            provider.GetRequiredService<IServiceScopeFactory>(), _h.Time,
            new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?> { ["AzureAd:TenantId"] = DeploymentTenant }).Build(),
            NullLogger<AssignedAccessReconciliationJob>.Instance);

        var first = await RunAsync(job: job);
        var granted = matters.Count(m => _h.Grants.ActiveRowsOf(m).Count == 1);
        await RunAsync(job: job);

        first.ErrorMessage.Should().Contain("ROTATING");
        Result(first).GetProperty("rotating").GetBoolean().Should().BeTrue();
        granted.Should().Be(AssignedAccessReconciliationJob.MaxRootsPerRun);
        matters.Should().OnlyContain(m => _h.Grants.ActiveRowsOf(m).Count == 1, "the second run reaches the rest");
    }

    [Fact]
    public async Task ARecentlyModifiedRoot_IsTakenFirst_WhenTheRunRotates()
    {
        var old = Enumerable.Range(0, AssignedAccessReconciliationJob.MaxRootsPerRun + 5).Select(_ => AssignedMatter()).ToList();
        var recent = AssignedMatter();
        _h.Store.Modified[recent] = _h.Time.GetUtcNow().AddMinutes(-1);

        await RunAsync();

        _h.Grants.ActiveRowsOf(recent).Should().ContainSingle("a grid edit is picked up on the next tick");
    }

    /// <summary>Fix round 3 (K2): the ranking window IS the recent-change scans' window, not a separate literal.</summary>
    [Fact]
    public void TheRankingWindow_IsTheRecentScanWindow()
    {
        AssignedAccessReconciliationJob.RecentChangeWindow.Should().Be(AssignedAccessReconciliationJob.RecentScanWindow);
        AssignedAccessReconciliationJob.RecentChangeWindow.Should().Be(TimeSpan.FromMinutes(20));
    }

    /// <summary>The last root in the rotation's order (it sorts after every random id), so only the ranking can reach it.</summary>
    private static readonly Guid LastInRotation = Guid.Parse("ffffffff-ffff-4fff-bfff-ffffffffffff");

    /// <summary>
    /// Fix round 3 (K2): a root changed 18 minutes ago (inside the scan window, outside the old 15-minute ranking window) is
    /// taken first when the run rotates. It is the LAST root in the rotation's own order (each run here is a new job, so the
    /// rotation starts at the first root), so only the ranking reaches it.
    /// </summary>
    [Fact]
    public async Task ARootChangedEighteenMinutesAgo_IsTakenFirst_WhenTheRunRotates()
    {
        for (var i = 0; i < AssignedAccessReconciliationJob.MaxRootsPerRun + 5; i++)
            AssignedMatter();
        _h.Store.Assign(ExternalGrantRootType.Matter, LastInRotation, Attorney1, _h.Contact());
        _h.Store.Modified[LastInRotation] = _h.Time.GetUtcNow().AddMinutes(-18);

        await RunAsync();

        _h.Grants.ActiveRowsOf(LastInRotation).Should().ContainSingle("ranked by its change time, ahead of the rotation");
    }

    /// <summary>
    /// Fix round 3 (K2): a root known only through its LEDGER row ranks by that row's change time too. Its assignment was
    /// cleared (so no scan of the columns names it) and it is last in the rotation's order.
    /// </summary>
    [Fact]
    public async Task ALedgerOnlyRootWhoseRowChangedRecently_IsTakenFirst_WhenTheRunRotates()
    {
        var contact = _h.Contact();
        _h.Store.Assign(ExternalGrantRootType.Matter, LastInRotation, Attorney1, contact);
        await RunAsync(revokeOnChange: true); // the only root: granted, a live ledger row exists
        _h.Grants.ActiveRowsOf(LastInRotation, contact).Should().ContainSingle();
        for (var i = 0; i < AssignedAccessReconciliationJob.MaxRootsPerRun + 5; i++)
            AssignedMatter();
        _h.Store.Assign(ExternalGrantRootType.Matter, LastInRotation, Attorney1, null); // a grid edit
        _h.Store.Modified[LastInRotation] = _h.Time.GetUtcNow().AddMinutes(-3);

        await RunAsync(revokeOnChange: true);

        _h.Grants.ActiveRowsOf(LastInRotation, contact).Should().BeEmpty("its ledger row's change time ranked it into this run");
    }

    /// <summary>
    /// Task 049 (F2): a root changed within the recent window is a candidate even when the full scan's page does not reach
    /// it — the backstop for a create whose queued grant did not complete.
    /// </summary>
    [Fact]
    public async Task ARecentRootPastTheFullScansBound_IsStillACandidate_AndIsGranted()
    {
        AssignedMatter();
        var recent = AssignedMatter();
        _h.Store.Modified[recent] = _h.Time.GetUtcNow().AddMinutes(-1);
        _h.Store.PastScanBound[recent] = true;

        var result = await RunAsync();

        _h.Grants.ActiveRowsOf(recent).Should().ContainSingle("the recent-change scan names it, whatever the full scan kept");
        Result(result).GetProperty("candidates").GetInt32().Should().Be(2);
        Result(result).GetProperty("truncated").GetBoolean().Should().BeTrue("the full scan still reports its own bound");
    }

    /// <summary>Task 049 (F2): a root changed before the recent window and past the full scan's bound waits for the rotation.</summary>
    [Fact]
    public async Task ARootChangedBeforeTheRecentWindow_AndPastTheFullScansBound_IsNotACandidateThisRun()
    {
        var stale = AssignedMatter();
        _h.Store.Modified[stale] = _h.Time.GetUtcNow() - AssignedAccessReconciliationJob.RecentScanWindow - TimeSpan.FromMinutes(1);
        _h.Store.PastScanBound[stale] = true;

        var result = await RunAsync();

        _h.Grants.ActiveRowsOf(stale).Should().BeEmpty();
        Result(result).GetProperty("candidates").GetInt32().Should().Be(0);
    }

    /// <summary>Task 049 (F2): a root both scans return is ONE candidate, materialized once.</summary>
    [Fact]
    public async Task ARootBothScansReturn_IsOneCandidate_MaterializedOnce()
    {
        var matter = AssignedMatter();
        _h.Store.Modified[matter] = _h.Time.GetUtcNow().AddMinutes(-1);

        var result = await RunAsync();

        _h.Store.RecentScanCalls.Should().Be(3, "one recent-change scan per root type");
        Result(result).GetProperty("candidates").GetInt32().Should().Be(1);
        Result(result).GetProperty("materialized").GetInt32().Should().Be(1);
        _h.Grants.ActiveRowsOf(matter).Should().ContainSingle();
    }

    /// <summary>
    /// Task 049 (F2): the recent window is sized from the tick (the cron), with a margin of three more ticks, never a bare
    /// literal; the run reads back exactly that far.
    /// </summary>
    [Fact]
    public async Task TheRecentChangeScan_ReadsBackOneTickPlusThreeTicksOfMargin_AndTheTickIsTheCrons()
    {
        AssignedAccessReconciliationJob.DefaultCronSchedule.Should().StartWith(
            $"*/{AssignedAccessReconciliationJob.TickInterval.TotalMinutes:0} ", "the tick the window is sized from is the cron's");
        AssignedAccessReconciliationJob.RecentScanWindow.Should().BeGreaterThanOrEqualTo(
            AssignedAccessReconciliationJob.TickInterval * 4, "at least 3 ticks of margin beyond the tick");

        await RunAsync();

        _h.Store.RecentScanSince.Should().Be(_h.Time.GetUtcNow() - AssignedAccessReconciliationJob.RecentScanWindow);
    }

    [Fact]
    public async Task AShareWrittenByTheJob_ClearsTheUsersRootSet_UnderTheDeploymentTenant_NeverAnonymous()
    {
        var (contact, user) = _h.LinkedContact();
        var matter = AssignedMatter(contact);

        var result = await RunAsync();

        result.Success.Should().BeTrue(result.ErrorMessage);
        _h.Cache.Removed.Should().ContainSingle().Which.Should().Be(
            (DeploymentTenant, ImpersonatedRootSetSource.CacheResource, ImpersonatedRootSetSource.CacheId(user, "sprk_matter")),
            "the key ImpersonatedRootSetSource.GetAsync reads for that user");
    }

    [Fact]
    public async Task WithNoDeploymentTenant_NothingIsCleared_AndTheRunSaysSo()
    {
        var (contact, _) = _h.LinkedContact();
        AssignedMatter(contact);

        var result = await RunAsync(tenant: null);

        _h.Cache.Removed.Should().BeEmpty("never the 'anonymous' key");
        result.ErrorMessage.Should().Contain("AzureAd:TenantId");
        Result(result).GetProperty("cacheTenantConfigured").GetBoolean().Should().BeFalse();
    }

    [Fact]
    public async Task ARootTheMaterializerCouldNotComplete_FailsTheRun()
    {
        var (contact, _) = _h.LinkedContact();
        AssignedMatter(contact);
        _h.Shares.IgnoreWrites = true; // the share is never confirmed

        var result = await RunAsync();

        result.Success.Should().BeFalse();
        Result(result).GetProperty("incompleteTotal").GetInt32().Should().Be(1);
    }

    /// <summary>
    /// #3391: a root whose access flags could not be read is counted by that cause — flagsUnreadable in the heartbeat and
    /// the result, and a FLAGS-UNREADABLE problem — so it is told apart from a failed write. The run stays red (the root is
    /// incomplete) and nothing is written for it; the readable root beside it is granted as usual.
    /// </summary>
    [Fact]
    public async Task ARootWhoseFlagsCannotBeRead_IsCountedFlagsUnreadable_InTheHeartbeatAndTheResult()
    {
        var held = _h.Contact();
        var heldMatter = AssignedMatter(held);
        _h.Participations.Flags[heldMatter] = RootRecordFlags.Unreadable;
        var granted = _h.Contact();
        var grantedMatter = AssignedMatter(granted);
        var log = new Sprk.Bff.Api.Tests.Services.Communication.CapturingLogger<AssignedAccessReconciliationJob>();

        var result = await RunAsync(logger: log);

        result.Success.Should().BeFalse("an incomplete root still makes the run red");
        var json = Result(result);
        json.GetProperty("flagsUnreadable").GetInt32().Should().Be(1);
        json.GetProperty("incompleteTotal").GetInt32().Should().Be(1);
        result.ErrorMessage.Should().Contain("FLAGS-UNREADABLE");
        _h.Grants.ActiveRowsOf(heldMatter, held).Should().BeEmpty("fail closed: nothing is written for the held root");
        _h.Grants.ActiveRowsOf(grantedMatter, granted).Should().ContainSingle();
        log.Entries.Should().ContainSingle(e => e.Message.Contains("[ASSIGNED-ACCESS-RECON] heartbeat"))
            .Which.Message.Should().Contain("flagsUnreadable=1").And.Contain("incomplete=1");
    }

    /// <summary>
    /// Task 142 r3 (verifier r2 finding 4): a No Access check that THROWS is a deny-list read FAULT — the run fails and counts
    /// it by name, so a sustained outage of that read is visible to monitoring. The twin: an ENTRY on the list is the
    /// record's policy (a skip, nothing granted either way), and the run stays clean.
    /// </summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ANoAccessCheckThatThrows_FailsTheRun_CountedAsADenyListFault_WhileAnEntryOnTheListDoesNot(bool throws)
    {
        var contact = _h.Contact();
        var matter = AssignedMatter(contact);
        if (throws)
            _h.DenyList.Throws = new TaskCanceledException("Simulated HttpClient timeout (the caller did not cancel).");
        else
            _h.DenyList.DenyContactOnRecord(contact, matter);

        var result = await RunAsync();

        _h.Grants.ActiveRowsOf(matter, contact).Should().BeEmpty("fail closed either way");
        var json = Result(result);
        if (throws)
        {
            result.Success.Should().BeFalse();
            result.ErrorMessage.Should().Contain("DENY-LIST-UNREADABLE");
            json.GetProperty("denyListUnreadable").GetInt32().Should().Be(1);
            json.GetProperty("incompleteTotal").GetInt32().Should().Be(1);
        }
        else
        {
            result.Success.Should().BeTrue(result.ErrorMessage);
            json.GetProperty("denyListUnreadable").GetInt32().Should().Be(0);
        }
    }

    /// <summary>
    /// Task 142 r4 (owner round 13 items 4 and 5): the faults that never THREW now fail the run too, counted by name —
    /// the deny-veto check's Unverifiable answer (memberships unreadable, a fail-closed deny-list read: before r4 a clean
    /// run with a <c>no-access</c> skip) and task 143's wall guard answering Unverifiable on a secure record's share path
    /// (before r4 a clean run with a quiet skip). The clean twin is the "entry on the list" row of the theory above.
    /// </summary>
    [Theory]
    [InlineData("memberships-unreadable")]
    [InlineData("deny-list-fails-closed")]
    [InlineData("wall-unverifiable-on-a-secure-share")]
    public async Task AnUnverifiableNoAccessAnswer_FailsTheRun_CountedAsADenyListFault(string fault)
    {
        Guid matter;
        switch (fault)
        {
            case "memberships-unreadable":
                matter = AssignedMatter();
                _h.Participations.MembershipsUnreadable = true;
                break;
            case "deny-list-fails-closed":
                matter = AssignedMatter();
                _h.DenyList.Faults = true;
                break;
            default:
                var (contact, _) = _h.LinkedContact();
                matter = AssignedMatter(contact);
                _h.Participations.Flags[matter] = new RootRecordFlags(IsSecure: true, IsRestricted: false);
                _h.DenyList.Faults = true;
                break;
        }

        var result = await RunAsync();

        result.Success.Should().BeFalse("a No Access read fault is reported — the job goes red");
        result.ErrorMessage.Should().Contain("DENY-LIST-UNREADABLE");
        var json = Result(result);
        json.GetProperty("denyListUnreadable").GetInt32().Should().Be(1);
        json.GetProperty("incompleteTotal").GetInt32().Should().Be(1);
        _h.Grants.Rows.Should().BeEmpty("fail closed");
        _h.Shares.Writes.Should().BeEmpty("fail closed");
    }

    // ── Owner round 71: ledger rows whose record was deleted ──────────────────────────────────────────

    /// <summary>A matter is deleted after its auto grant was made: its ledger row is marked Revoked (root-deleted), and no
    /// access is touched by this job — the grant row is ExternalAccessReconciliationJob R4's.</summary>
    [Fact]
    public async Task ALedgerRowWhoseRecordWasDeleted_IsMarkedRevoked_RootDeleted_AndNoAccessIsTouched()
    {
        var contact = _h.Contact();
        var matter = AssignedMatter(contact);
        await RunAsync();
        var row = _h.Store.RowsOf(matter, contact).Single();
        var grantsBefore = _h.Grants.Rows.Count;
        _h.Store.DeleteRoot(ExternalGrantRootType.Matter, matter);

        var result = await RunAsync();

        result.Success.Should().BeTrue(result.ErrorMessage);
        var after = _h.Store.Ledger.Single(r => r.Id == row.Id);
        after.State.Should().Be(AssignedAccessState.Revoked);
        after.Reason.Should().Be(AssignedAccessReason.RootDeleted);
        _h.Grants.Rows.Count.Should().Be(grantsBefore, "the job changes no access for a deleted record");
        var rootless = Result(result).GetProperty("rootlessLedger");
        rootless.GetProperty("found").GetInt32().Should().Be(1);
        rootless.GetProperty("revoked").GetInt32().Should().Be(1);
        result.ProcessedItems.Should().Be(1);

        var again = await RunAsync();
        Result(again).GetProperty("rootlessLedger").GetProperty("found").GetInt32().Should().Be(0, "a Revoked row is not revisited");
    }

    /// <summary>The lookup is empty but the record its key names is still there: not a deletion — left exactly as it is.</summary>
    [Fact]
    public async Task ALedgerRowWithNoRecordLookup_WhoseRecordStillExists_IsLeftUnchanged()
    {
        var contact = _h.Contact();
        var matter = AssignedMatter(contact);
        await RunAsync();
        var row = _h.Store.RowsOf(matter, contact).Single();
        var state = row.State;
        _h.Store.Assign(ExternalGrantRootType.Matter, matter, Attorney1, null); // no longer a candidate root
        _h.Store.ClearRootLookup(matter);

        var result = await RunAsync();

        result.Success.Should().BeTrue(result.ErrorMessage);
        _h.Store.Ledger.Single(r => r.Id == row.Id).State.Should().Be(state);
        Result(result).GetProperty("rootlessLedger").GetProperty("recordExists").GetInt32().Should().Be(1);
    }

    /// <summary>One job over this test's doubles, so its cursors persist across the runs of a test.</summary>
    private (AssignedAccessReconciliationJob Job, ServiceProvider Provider) SharedJob()
    {
        var services = new ServiceCollection();
        services.AddSingleton<AssignedAccessStore>(_h.Store);
        services.AddScoped(_ => _h.Materializer);
        services.AddScoped(_ => _h.RestrictedRemover);
        services.AddSingleton(_ => Sprk.Bff.Api.Tests.DataMutation.ExternalAccess.SecureChildShareWorld.EntitiesOver(() => _filing).Object);
        var provider = services.BuildServiceProvider();
        return (new AssignedAccessReconciliationJob(
            provider.GetRequiredService<IServiceScopeFactory>(), _h.Time,
            new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?> { ["AzureAd:TenantId"] = DeploymentTenant }).Build(),
            NullLogger<AssignedAccessReconciliationJob>.Instance), provider);
    }

    /// <summary>A rootless live ledger row at a chosen position in id order; its record exists unless <paramref name="deleted"/>.</summary>
    private AssignedAccessLedgerRow RootlessRow(int position, bool deleted)
    {
        var matter = Guid.NewGuid();
        var contact = _h.Contact();
        var row = _h.Store.SeedRow(ExternalGrantRootType.Matter, matter, Attorney1, new AssignedSubject(AssignedSubjectKind.Contact, contact),
            AssignedAccessState.Granted);
        row.Id = new Guid(position, 0, 0, new byte[8]);
        if (deleted)
        {
            _h.Store.DeleteRoot(ExternalGrantRootType.Matter, matter);
        }
        else
        {
            _h.Store.Root(ExternalGrantRootType.Matter, matter);
            _h.Store.ClearRootLookup(matter);
        }

        return row;
    }

    /// <summary>
    /// Fix round 3 (K4): more rows the job leaves live than one page holds, with a deletable row behind them, no longer stall
    /// the scan: each run reads after the last row the previous one reached, so the deletable row is reached on the second run.
    /// </summary>
    [Fact]
    public async Task MoreStuckRootlessRowsThanOnePage_WithADeletableRowBehindThem_ReachesItOnTheSecondRun()
    {
        _h.Store.RootlessScanCap = 3;
        var stuck = Enumerable.Range(1, 4).Select(i => RootlessRow(i, deleted: false)).ToList();
        var deletable = RootlessRow(5, deleted: true);
        var (job, provider) = SharedJob();
        using var _ = provider;

        var first = await RunAsync(job: job);
        var afterFirst = _h.Store.Ledger.Single(r => r.Id == deletable.Id).State;
        var second = await RunAsync(job: job);

        afterFirst.Should().NotBe(AssignedAccessState.Revoked, "the first page held only stuck rows");
        Result(first).GetProperty("rootlessLedger").GetProperty("truncated").GetBoolean().Should().BeTrue();
        _h.Store.Ledger.Single(r => r.Id == deletable.Id).State.Should().Be(AssignedAccessState.Revoked, "the second run reads after the first page");
        _h.Store.Ledger.Single(r => r.Id == deletable.Id).Reason.Should().Be(AssignedAccessReason.RootDeleted);
        stuck.Should().OnlyContain(r => _h.Store.Ledger.Single(x => x.Id == r.Id).State == AssignedAccessState.Granted,
            "rows whose record still exists are left as they are");
        _h.Store.RootlessScanAfter.Should().Equal(new Guid?[] { null, stuck[2].Id }, "run 2 started after the last row run 1 reached");
        Result(second).GetProperty("rootlessLedger").GetProperty("revoked").GetInt32().Should().Be(1);
    }

    /// <summary>
    /// Fix round 3 (K4): more stuck rows (distinct records) than a run reads records for no longer stall either: the cursor stops
    /// before the first row deferred, so the next run starts there.
    /// </summary>
    [Fact]
    public async Task MoreStuckRootlessRecordsThanARunReads_WithADeletableRowBehindThem_ReachesItOnTheSecondRun()
    {
        var stuckCount = AssignedAccessReconciliationJob.MaxRootsPerRun + 5;
        var stuck = Enumerable.Range(1, stuckCount).Select(i => RootlessRow(i, deleted: false)).ToList();
        var deletable = RootlessRow(stuckCount + 1, deleted: true);
        var (job, provider) = SharedJob();
        using var _ = provider;

        await RunAsync(job: job);
        var afterFirst = _h.Store.Ledger.Single(r => r.Id == deletable.Id).State;
        await RunAsync(job: job);

        afterFirst.Should().NotBe(AssignedAccessState.Revoked, "the first run read records for the first MaxRootsPerRun rows only");
        _h.Store.Ledger.Single(r => r.Id == deletable.Id).State.Should().Be(AssignedAccessState.Revoked);
        _h.Store.RootlessScanAfter.Should().Equal(new Guid?[] { null, stuck[AssignedAccessReconciliationJob.MaxRootsPerRun - 1].Id });
    }

    /// <summary>Fix round 3 (K4): a scan that reaches the end starts again at the first row on the next run.</summary>
    [Fact]
    public async Task TheRootlessCursor_WrapsToTheStart_OnceTheEndIsReached()
    {
        RootlessRow(1, deleted: false);
        var (job, provider) = SharedJob();
        using var _ = provider;

        await RunAsync(job: job);
        await RunAsync(job: job);

        _h.Store.RootlessScanAfter.Should().Equal(new Guid?[] { null, null });
    }

    /// <summary>A read of the record that FAILS is never read as "deleted": nothing is written and the run is not clean.</summary>
    [Fact]
    public async Task ALedgerRowWhoseRecordCannotBeRead_IsLeftUnchanged_AndTheRunIsNotClean()
    {
        var contact = _h.Contact();
        var matter = AssignedMatter(contact);
        await RunAsync();
        var row = _h.Store.RowsOf(matter, contact).Single();
        var state = row.State;
        _h.Store.DeleteRoot(ExternalGrantRootType.Matter, matter);
        _h.Store.FailRootRead = true;

        var result = await RunAsync();

        result.Success.Should().BeFalse();
        _h.Store.Ledger.Single(r => r.Id == row.Id).State.Should().Be(state);
        Result(result).GetProperty("rootlessLedger").GetProperty("unresolved").GetInt32().Should().Be(1);
        Result(result).GetProperty("rootlessLedger").GetProperty("revoked").GetInt32().Should().Be(0);
    }

    [Fact]
    public async Task ARootlessLedgerScanThatFails_RecordsTheRunFailed_AndWritesNothing()
    {
        var contact = _h.Contact();
        var matter = AssignedMatter(contact);
        await RunAsync();
        var row = _h.Store.RowsOf(matter, contact).Single();
        var state = row.State;
        _h.Store.DeleteRoot(ExternalGrantRootType.Matter, matter);
        _h.Store.FailRootlessScan = true;

        var result = await RunAsync();

        result.Success.Should().BeFalse();
        Result(result).GetProperty("status").GetString().Should().Be(AssignedAccessReconciliationJob.StatusError);
        Result(result).GetProperty("rootlessLedger").GetProperty("scanFailed").GetBoolean().Should().BeTrue();
        _h.Store.Ledger.Single(r => r.Id == row.Id).State.Should().Be(state);
    }

    [Fact]
    public void TheLedgerKey_NamesItsRecord_SoADeletedRecordCanBeConfirmedByARead()
    {
        var matter = Guid.NewGuid();
        var key = AssignedAccessStore.LedgerKey(ExternalGrantRootType.Matter, matter, Attorney1,
            new AssignedSubject(AssignedSubjectKind.Contact, Guid.NewGuid()));

        AssignedAccessStore.RootFromLedgerKey(key).Should().Be(new AssignedRootRef(ExternalGrantRootType.Matter, matter, null));
        AssignedAccessStore.RootFromLedgerKey(null).Should().BeNull();
        AssignedAccessStore.RootFromLedgerKey("not-a-key").Should().BeNull();
        AssignedAccessStore.RootFromLedgerKey($"account:{matter:D}:x").Should().BeNull("only a project, matter or work assignment");
    }

    // ── Task 114 (owner round 67 amendment 4(b)): the backstop for a share made on a Restricted record afterwards ──

    /// <summary>
    /// A Restricted record with no Assigned column is still a candidate: an external-flagged user's share made out of band
    /// (the platform's Share dialog) is removed, and the run says so. An internal user's share stays.
    /// </summary>
    [Fact]
    public async Task ARestrictedRoot_WithAShareOfAUserFlaggedExternal_HasItRemoved_AndTheRunReportsIt()
    {
        var matter = Guid.NewGuid();
        _h.Store.RestrictedRoots[(ExternalGrantRootType.Matter, matter)] = true;
        _h.Participations.Flags[matter] = new RootRecordFlags(IsSecure: false, IsRestricted: true);
        var external = _h.SystemUser(isExternal: true);
        var internalUser = _h.SystemUser(isExternal: null);
        _h.Shares.Seed("sprk_matter", matter, DataversePrincipalRef.User(external), 1);
        _h.Shares.Seed("sprk_matter", matter, DataversePrincipalRef.User(internalUser), 1);

        var result = await RunAsync();

        result.Success.Should().BeTrue(result.ErrorMessage);
        _h.Shares.MaskOf("sprk_matter", matter, DataversePrincipalRef.User(external)).Should().BeNull();
        _h.Shares.MaskOf("sprk_matter", matter, DataversePrincipalRef.User(internalUser)).Should().Be(1);
        var json = Result(result);
        json.GetProperty("restrictedCandidates").GetInt32().Should().Be(1);
        json.GetProperty("externalSharesRemoved").GetInt32().Should().Be(1);
        json.GetProperty("materialized").GetInt32().Should().Be(0, "a Restricted root with no Assigned column is not materialized");
    }

    /// <summary>
    /// Task 049 (fix round 2): a Restricted root changed within the recent window is a candidate even when the full
    /// Restricted scan's page does not reach it, so the rule reaches it on the next tick. The run still reports the full scan's
    /// bound as truncated.
    /// </summary>
    [Fact]
    public async Task ARecentRestrictedRootPastTheFullScansBound_IsStillACandidate_AndItsExternalShareIsRemoved()
    {
        var matter = Guid.NewGuid();
        _h.Store.RestrictedRoots[(ExternalGrantRootType.Matter, matter)] = true;
        _h.Store.Modified[matter] = _h.Time.GetUtcNow().AddMinutes(-1);
        _h.Store.PastScanBound[matter] = true;
        _h.Participations.Flags[matter] = new RootRecordFlags(IsSecure: false, IsRestricted: true);
        var external = _h.SystemUser(isExternal: true);
        _h.Shares.Seed("sprk_matter", matter, DataversePrincipalRef.User(external), 1);

        var result = await RunAsync();

        _h.Shares.MaskOf("sprk_matter", matter, DataversePrincipalRef.User(external)).Should().BeNull(
            "the recent-change scan names it, whatever the full scan kept");
        Result(result).GetProperty("restrictedCandidates").GetInt32().Should().Be(1);
        Result(result).GetProperty("truncated").GetBoolean().Should().BeTrue("the full scan still reports its own bound");
    }

    /// <summary>Task 049 (fix round 2): a Restricted root changed before the window and past the full scan's bound waits for the rotation.</summary>
    [Fact]
    public async Task ARestrictedRootChangedBeforeTheRecentWindow_AndPastTheFullScansBound_IsNotACandidateThisRun()
    {
        var matter = Guid.NewGuid();
        _h.Store.RestrictedRoots[(ExternalGrantRootType.Matter, matter)] = true;
        _h.Store.Modified[matter] = _h.Time.GetUtcNow() - AssignedAccessReconciliationJob.RecentScanWindow - TimeSpan.FromMinutes(1);
        _h.Store.PastScanBound[matter] = true;

        var result = await RunAsync();

        Result(result).GetProperty("restrictedCandidates").GetInt32().Should().Be(0);
    }

    /// <summary>Task 049 (fix round 2): a Restricted root both scans return is ONE candidate; each scan runs once per root type.</summary>
    [Fact]
    public async Task ARestrictedRootBothScansReturn_IsOneCandidate_AndEachRecentScanRunsOncePerRootType()
    {
        var matter = Guid.NewGuid();
        _h.Store.RestrictedRoots[(ExternalGrantRootType.Matter, matter)] = true;
        _h.Store.Modified[matter] = _h.Time.GetUtcNow().AddMinutes(-1);
        _h.Participations.Flags[matter] = new RootRecordFlags(IsSecure: false, IsRestricted: true);

        var result = await RunAsync();

        Result(result).GetProperty("restrictedCandidates").GetInt32().Should().Be(1);
        Result(result).GetProperty("candidates").GetInt32().Should().Be(1);
        _h.Store.RecentRestrictedScanCalls.Should().Be(3, "one Restricted recent-change scan per root type");
        _h.Store.RecentLedgerScanCalls.Should().Be(1, "one ledger recent-change scan per run");
    }

    /// <summary>
    /// Task 049 (fix round 2): a root whose live ledger row changed within the recent window is a candidate even when the
    /// full ledger scan's page does not reach it, so an assignment cleared outside the product is revisited and removed (the
    /// switch on) on the next tick.
    /// </summary>
    [Fact]
    public async Task ARecentLedgerRootPastTheFullLedgerScansBound_IsStillACandidate_AndItsClearedAssignmentIsRevoked()
    {
        var contact = _h.Contact();
        var matter = AssignedMatter(contact);
        await RunAsync();
        _h.Store.Assign(ExternalGrantRootType.Matter, matter, Attorney1, null); // a grid edit
        _h.Store.Modified[matter] = _h.Time.GetUtcNow().AddMinutes(-1);
        _h.Store.PastScanBound[matter] = true;

        var result = await RunAsync(revokeOnChange: true);

        _h.Grants.ActiveRowsOf(matter, contact).Should().BeEmpty("the ledger recent-change scan names it, whatever the full scan kept");
        Result(result).GetProperty("truncated").GetBoolean().Should().BeTrue("the full ledger scan still reports its own bound");
    }

    /// <summary>Task 049 (fix round 2): a ledger root changed before the window and past the full scan's bound waits for the rotation.</summary>
    [Fact]
    public async Task ALedgerRootChangedBeforeTheRecentWindow_AndPastTheFullLedgerScansBound_IsNotACandidateThisRun()
    {
        var contact = _h.Contact();
        var matter = AssignedMatter(contact);
        await RunAsync();
        _h.Store.Assign(ExternalGrantRootType.Matter, matter, Attorney1, null);
        _h.Store.Modified[matter] = _h.Time.GetUtcNow() - AssignedAccessReconciliationJob.RecentScanWindow - TimeSpan.FromMinutes(1);
        _h.Store.PastScanBound[matter] = true;

        var result = await RunAsync(revokeOnChange: true);

        _h.Grants.ActiveRowsOf(matter, contact).Should().ContainSingle("not a candidate this run; the rotation reaches it");
        Result(result).GetProperty("candidates").GetInt32().Should().Be(0);
    }

    /// <summary>
    /// #1478 (task 175): a work assignment filed under a Restricted matter is Restricted through it before its own column
    /// catches up, so the sweep visits it too: an external-flagged user's share on it is removed.
    /// </summary>
    [Fact]
    public async Task AWorkAssignmentFiledUnderARestrictedMatter_IsSweptToo()
    {
        var (matter, workAssignment) = (Guid.NewGuid(), Guid.NewGuid());
        _h.Store.RestrictedRoots[(ExternalGrantRootType.Matter, matter)] = true;
        _h.Participations.Flags[matter] = new RootRecordFlags(IsSecure: false, IsRestricted: true);
        _h.Participations.Flags[workAssignment] = new RootRecordFlags(IsSecure: false, IsRestricted: true); // the effective read
        _filing.Add("sprk_matter", matter, ("sprk_issecure", false));
        _filing.Add("sprk_workassignment", workAssignment,
            ("sprk_regardingmatter", new Microsoft.Xrm.Sdk.EntityReference("sprk_matter", matter)));
        var external = _h.SystemUser(isExternal: true);
        _h.Shares.Seed("sprk_workassignment", workAssignment, DataversePrincipalRef.User(external), 1);

        var result = await RunAsync();

        result.Success.Should().BeTrue(result.ErrorMessage);
        _h.Shares.MaskOf("sprk_workassignment", workAssignment, DataversePrincipalRef.User(external)).Should().BeNull();
        var json = Result(result);
        json.GetProperty("restrictedCandidates").GetInt32().Should().Be(2, "the matter and the work assignment filed under it");
        json.GetProperty("externalSharesRemoved").GetInt32().Should().Be(1);
    }

    /// <summary>Task 175: the filing the sweep walks below Restricted records (empty unless a test seeds it).</summary>
    private readonly Sprk.Bff.Api.Tests.DataMutation.ExternalAccess.SecureChildShareWorld _filing =
        Sprk.Bff.Api.Tests.DataMutation.ExternalAccess.SecureChildShareWorld.Standard();

    /// <summary>
    /// Restricted wins over the last-reader rule (owner round 67 item 3): the only reader, flagged external, is removed; the
    /// record is counted noInternalReader for an administrator, and the run stays ok.
    /// </summary>
    [Fact]
    public async Task ARestrictedSecureRoot_WhoseOnlyReaderIsFlaggedExternal_LosesTheShare_IsCountedNoInternalReader_AndTheRunStaysOk()
    {
        var matter = Guid.NewGuid();
        _h.Store.RestrictedRoots[(ExternalGrantRootType.Matter, matter)] = true;
        _h.Participations.Flags[matter] = new RootRecordFlags(IsSecure: true, IsRestricted: true);
        var external = _h.SystemUser(isExternal: true);
        _h.Shares.Seed("sprk_matter", matter, DataversePrincipalRef.User(external), 1);

        var result = await RunAsync();

        result.Success.Should().BeTrue(result.ErrorMessage);
        _h.Shares.MaskOf("sprk_matter", matter, DataversePrincipalRef.User(external)).Should().BeNull();
        Result(result).GetProperty("noInternalReader").GetInt32().Should().Be(1);
        Result(result).GetProperty("externalSharesRemoved").GetInt32().Should().Be(1);
    }

    /// <summary>
    /// A Restricted record OWNED by a user flagged external: counted (ownerIsExternal) and logged by the remover for an
    /// administrator to reassign — never revoked, and it does not keep the run partial (follow-up item 2).
    /// </summary>
    [Fact]
    public async Task ARestrictedRootOwnedByAUserFlaggedExternal_IsCounted_AndTheRunStaysOk()
    {
        var matter = Guid.NewGuid();
        _h.Store.RestrictedRoots[(ExternalGrantRootType.Matter, matter)] = true;
        _h.Participations.Flags[matter] = new RootRecordFlags(IsSecure: false, IsRestricted: true);
        var owner = _h.SystemUser(isExternal: true);
        _h.Shares.Seed("sprk_matter", matter, DataversePrincipalRef.User(owner), 1);
        _h.Grants.RootOwners[matter] = owner;

        var result = await RunAsync();

        result.Success.Should().BeTrue(result.ErrorMessage);
        Result(result).GetProperty("ownerIsExternal").GetInt32().Should().Be(1);
        _h.Shares.MaskOf("sprk_matter", matter, DataversePrincipalRef.User(owner)).Should().Be(1, "ownership is never touched");
    }

    /// <summary>A Restricted record's removal that cannot be confirmed fails the run (the root is incomplete).</summary>
    [Fact]
    public async Task ARestrictedRoot_WhoseExternalShareCannotBeRemoved_FailsTheRun()
    {
        var matter = Guid.NewGuid();
        _h.Store.RestrictedRoots[(ExternalGrantRootType.Matter, matter)] = true;
        _h.Participations.Flags[matter] = new RootRecordFlags(IsSecure: false, IsRestricted: true);
        _h.Shares.Seed("sprk_matter", matter, DataversePrincipalRef.User(_h.SystemUser(isExternal: true)), 1);
        _h.Shares.IgnoreWrites = true;

        var result = await RunAsync();

        result.Success.Should().BeFalse();
        Result(result).GetProperty("incompleteTotal").GetInt32().Should().Be(1);
    }

    [Fact]
    public async Task ALinkThatAppearsBetweenRuns_ConvertsTheGrantToAShare()
    {
        var contact = _h.Contact();
        var matter = AssignedMatter(contact);
        await RunAsync();
        var user = _h.LinkLater(contact);

        await RunAsync();

        _h.Grants.ActiveRowsOf(matter, contact).Should().BeEmpty();
        _h.Shares.MaskOf("sprk_matter", matter, DataversePrincipalRef.User(user)).Should().NotBeNull();
    }
}
