using System.Text.Json;
using FluentAssertions;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Xrm.Sdk;
using Spaarke.Dataverse;
using Spaarke.Scheduling;
using Sprk.Bff.Api.Infrastructure.Dataverse;
using Sprk.Bff.Api.Services.Access;
using Sprk.Bff.Api.Tests.AccessControl;
using Sprk.Bff.Api.Tests.DataMutation.ExternalAccess;
using Sprk.Bff.Api.Tests.Services.Communication;
using Xunit;
using Job = Sprk.Bff.Api.Services.Access.SecureChildReconciliationJob;

namespace Sprk.Bff.Api.Tests.Integration.Regression;

/// <summary>
/// #4398 (spaarke-ip-module-r1 DEF-31): an IP family flagged <c>sprk_issecure</c> by a direct write was listed as a secure root,
/// its pass threw ("Not a secure root": <c>AssignCascadeChildOwners.TablesFor</c>), and nothing caught it per root, so the whole
/// sweep run aborted before the secure matters and projects (which sort after <c>sprk_ipfamily</c>) were reconciled, and no
/// cursor moved. Two halves are pinned here: the listing leaves a root table with no described Assign cascade out, with one
/// coded Warning per run per table (also when a changed related record leads to it); and a root whose pass throws ends Failed
/// in the run report while the run goes on (the secure pass and, uac-r2 pass 1, the ordinary-parent-move pass).
/// <para>Over the in-memory Dataverse (<see cref="SecureChildShareWorld"/>) with the REAL job, reconciler and synchronizer,
/// and a stub Web API client for the matter's and project's Assign-cascade rows (it answers none). The arrange is a secure
/// matter and project, each with a user-owned to-do the pass moves into isolation, and the flagged family: an inherent
/// multi-record setup at a KEEP integration path.</para>
/// </summary>
public class Issue4398_SecureChildWalledIpFamilyTests
{
    private const string Family = "sprk_ipfamily";

    private static readonly DataversePrincipalRef Isolated = DataversePrincipalRef.Team(SecureChildShareWorld.SecureTeam);

    private readonly SecureChildShareWorld _world = SecureChildShareWorld.Standard();
    private readonly Guid _matter = Guid.NewGuid();
    private readonly Guid _project = Guid.NewGuid();
    private readonly Guid _family = Guid.NewGuid();
    private readonly Guid _matterTodo = Guid.NewGuid();
    private readonly Guid _projectTodo = Guid.NewGuid();
    private readonly CapturingLogger<Job> _jobLog = new();
    private readonly CapturingLogger<SecureChildReconciler> _reconcilerLog = new();
    private Job? _job;

    public Issue4398_SecureChildWalledIpFamilyTests()
    {
        _world.SecureRoot("sprk_matter", _matter)
            .UserOwnedChild("sprk_todo", _matterTodo, ("sprk_regardingmatter", "sprk_matter", _matter))
            .SecureRoot("sprk_project", _project)
            .UserOwnedChild("sprk_todo", _projectTodo, ("sprk_regardingproject", "sprk_project", _project));
    }

    [Fact(DisplayName = "#4398: a flagged IP family is left out of the listing with one coded Warning, and the matter and project after it reconcile")]
    public async Task AFlaggedIpFamily_IsSkippedWithAWarning_AndTheLaterRootsReconcile()
    {
        // uac-r2 pass 1 (F3): the family's own modifiedon is in the window, as a direct write of the flag leaves it, so the
        // "record itself changed" route would take it too if the listing kept it.
        _world.SecureRoot(Family, _family).Modified(Family, _family, DateTime.UtcNow);

        var (result, report) = await RunAsync();

        result.Success.Should().BeTrue("a root the reconciler cannot describe is left out, not failed: {0}", result.ErrorMessage);
        report.GetProperty("rootsTotal").GetInt32().Should().Be(2, "the matter and the project; the family is not listed");
        report.GetProperty("incompleteRoots").GetArrayLength().Should().Be(0);
        _world.OwnerOf("sprk_todo", _matterTodo).Should().Be(Isolated, "the secure matter after the family is reconciled");
        _world.OwnerOf("sprk_todo", _projectTodo).Should().Be(Isolated, "the secure project after the family is reconciled");

        var warning = _jobLog.Entries.Should().ContainSingle(e => e.Message.Contains(Job.RootNotDescribedCode)).Subject;
        warning.Level.Should().Be(LogLevel.Warning);
        warning.Message.Should().Contain($"table={Family}").And.Contain("count=1")
            .And.EndWith("records of this table are flagged secure, but its Assign cascade is not described, so they are not reconciled.");
        _reconcilerLog.Entries.Should().NotContain(e => e.Message.Contains(SecureChildReconciler.PassFaultedCode),
            "the family never reaches the reconciler");
    }

    /// <summary>The IP family is the only such table today, so the grouping is asked directly, with two more tables.</summary>
    [Fact(DisplayName = "#4398: records left out are grouped by table in ordinal order, each once, whichever route found them")]
    public void NotDescribedRoots_JoinsTheListingAndTheChangedRecords()
    {
        var (listedOnly, inBoth, recentOnly, first, last) = (Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid());

        var leftOut = Job.NotDescribedRoots(
            new Dictionary<string, IReadOnlyCollection<Guid>> { [Family] = [listedOnly, inBoth] },
            [("sprk_zz_new", last), (Family, inBoth), ("sprk_matter", _matter), (Family, recentOnly), ("sprk_aa_new", first)]);

        leftOut.Select(t => t.Key).Should().Equal("sprk_aa_new", Family, "sprk_zz_new");
        leftOut[0].Value.Should().Equal(first);
        leftOut[1].Value.Should().BeEquivalentTo([listedOnly, inBoth, recentOnly]);
        leftOut[2].Value.Should().Equal(last);
    }

    [Fact(DisplayName = "#4398 must not fire: an IP family that is not flagged gives no Warning, and the healthy roots reconcile as before")]
    public async Task AnUnflaggedIpFamily_GivesNoWarning()
    {
        _world.OrdinaryRoot(Family, _family);

        var (result, report) = await RunAsync();

        result.Success.Should().BeTrue(result.ErrorMessage);
        report.GetProperty("rootsTotal").GetInt32().Should().Be(2);
        _world.OwnerOf("sprk_todo", _matterTodo).Should().Be(Isolated);
        _world.OwnerOf("sprk_todo", _projectTodo).Should().Be(Isolated);
        _jobLog.Entries.Should().NotContain(e => e.Message.Contains(Job.RootNotDescribedCode));
    }

    /// <summary>
    /// uac-r2 pass 1 (F1): the recent-changes pass reaches a flagged family through a changed row filed under it
    /// (<c>SecureRootsAboveAsync</c> answers it as a secure root). That route leaves it out too, counted in the same Warning
    /// (the family is counted once, though both routes found it); no pass runs for it and the run succeeds.
    /// </summary>
    [Fact(DisplayName = "#4398: a flagged IP family reached through a changed related row is left out with the Warning, and the run succeeds")]
    public async Task AFlaggedIpFamily_ReachedThroughAChangedRow_IsSkippedWithTheWarning_AndTheRunSucceeds()
    {
        var familyTodo = Guid.NewGuid();
        _world.SecureRoot(Family, _family)
            .UserOwnedChild("sprk_todo", familyTodo, ("sprk_regardingipfamily", Family, _family))
            .Modified("sprk_todo", familyTodo, DateTime.UtcNow);

        var (result, report) = await RunAsync();

        result.Success.Should().BeTrue("the family is left out, not failed: {0}", result.ErrorMessage);
        report.GetProperty("incompleteRoots").GetArrayLength().Should().Be(0);
        _world.OwnerOf("sprk_todo", _matterTodo).Should().Be(Isolated);
        _world.OwnerOf("sprk_todo", _projectTodo).Should().Be(Isolated);
        _world.OwnerOf("sprk_todo", familyTodo).Should().NotBe(Isolated, "nothing reconciles the family until task 031");

        var warning = _jobLog.Entries.Should().ContainSingle(e => e.Message.Contains(Job.RootNotDescribedCode)).Subject;
        warning.Level.Should().Be(LogLevel.Warning);
        warning.Message.Should().Contain($"table={Family}").And.Contain("count=1");
        _reconcilerLog.Entries.Should().NotContain(e => e.Message.Contains(SecureChildReconciler.PassFaultedCode),
            "the family never reaches the reconciler");
    }

    /// <summary>
    /// A root whose pass throws (here the matter's, at its first move into isolation and before the write: the reconciler's
    /// capturing logger throws, standing in for a fault nothing in the pass wraps) ends Failed in the report, with the
    /// exception in the log and a neutral detail; the project root after it still reconciles.
    /// </summary>
    [Fact(DisplayName = "#4398: a root whose pass throws is reported Failed, and the project root after it still reconciles")]
    public async Task ARootWhosePassThrows_IsReportedFailed_AndTheRunGoesOn()
    {
        var thrown = 0;
        _reconcilerLog.Intercept = (_, message) =>
        {
            if (message.Contains("reassign:") && message.Contains(_matterTodo.ToString()) && thrown++ == 0)
                throw new InvalidOperationException("injected fault in the matter's pass");
        };

        var (result, report) = await RunAsync();

        var failed = report.GetProperty("incompleteRoots").EnumerateArray().Select(e => e.GetString()!).ToList();
        failed.Should().ContainSingle("only the matter's pass threw").Which.Should()
            .StartWith($"sprk_matter:{_matter:D}: {SecureChildReconcileStatus.Failed}")
            .And.Contain(SecureChildReconciler.PassFaultedDetail)
            .And.NotContain(nameof(InvalidOperationException), "the exception type is in the log only");
        result.Success.Should().BeFalse("a Failed root makes the run unsuccessful, so it is revisited");
        _world.OwnerOf("sprk_todo", _matterTodo).Should().NotBe(Isolated, "the matter's pass threw before its write");
        _world.OwnerOf("sprk_todo", _projectTodo).Should().Be(Isolated, "the run went on to the project");

        var fault = _reconcilerLog.Entries.Should().ContainSingle(e => e.Message.Contains(SecureChildReconciler.PassFaultedCode)).Subject;
        fault.Level.Should().Be(LogLevel.Error);
        fault.Message.Should().Contain(_matter.ToString()).And.Contain(nameof(InvalidOperationException));
        fault.Exception.Should().NotBeNull("logged with the exception, as the reconciler's other catches are (uac-r2 F2)")
            .And.BeOfType<InvalidOperationException>();
    }

    /// <summary>
    /// uac-r2 pass 1, item 6: the ORDINARY-parent-move pass runs before the job saves the secure pass's cursor and carried
    /// roots. A root whose ordinary pass throws (the logger, at its first planned move) is reported Failed; the ordinary root
    /// after it is still walked; and the secure sweep cursor the run reached is saved, so the next run goes on from it.
    /// </summary>
    [Fact(DisplayName = "#4398: an ordinary root whose move pass throws is reported Failed; the next ordinary root is walked and the secure cursor is saved")]
    public async Task AnOrdinaryRootWhosePassThrows_IsReportedFailed_AndTheSecureCursorIsSaved()
    {
        // A third secure root that sorts last: with two roots a run, the first run's sweep stops before it.
        var lastProject = Guid.Parse("ffffffff-0000-4000-8000-000000004398");
        var lastTodo = Guid.NewGuid();
        _world.SecureRoot("sprk_project", lastProject)
            .UserOwnedChild("sprk_todo", lastTodo, ("sprk_regardingproject", "sprk_project", lastProject));

        // Two ordinary matters reassigned to business unit B; each has an event still with the general unit's default team, so
        // the (report-only, by default) ordinary pass plans a move for it. The first one changed first, so it is walked first.
        var (bu, team) = (Guid.NewGuid(), Guid.NewGuid());
        _world.Add("businessunit", bu, ("name", "Litigation")).Team(team, bu, "Litigation", isDefault: true, teamType: 0);
        var (firstMatter, firstEvent, secondMatter, secondEvent) = (Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid());
        foreach (var (matter, @event, at) in new[]
                 {
                     (firstMatter, firstEvent, DateTime.UtcNow.AddMinutes(-2)), (secondMatter, secondEvent, DateTime.UtcNow.AddMinutes(-1)),
                 })
        {
            _world.Add("sprk_matter", matter, ("owningteam", new EntityReference("team", team)), ("sprk_issecure", false))
                .Modified("sprk_matter", matter, at)
                .OrdinaryChild("sprk_event", @event, ("sprk_regardingmatter", "sprk_matter", matter));
        }

        var thrown = 0;
        _reconcilerLog.Intercept = (_, message) =>
        {
            if (message.Contains("(ordinary parent move") && message.Contains(firstEvent.ToString()) && thrown++ == 0)
                throw new InvalidOperationException("injected fault in the ordinary pass");
        };

        var (_, report) = await RunAsync(maxRootsPerRun: 2);

        var ordinary = report.GetProperty("ordinaryMoves");
        ordinary.GetProperty("incompleteRoots").EnumerateArray().Select(e => e.GetString()!).Should()
            .ContainSingle("only the first ordinary root's pass threw").Which.Should()
            .StartWith($"sprk_matter:{firstMatter:D}: {SecureChildReconcileStatus.Failed}")
            .And.NotContain(nameof(InvalidOperationException));
        _reconcilerLog.Entries.Should().Contain(e => e.Message.Contains("(ordinary parent move") && e.Message.Contains(secondEvent.ToString()),
            "the ordinary root after the faulted one is still walked");
        var fault = _reconcilerLog.Entries.Should().ContainSingle(e => e.Message.Contains(SecureChildReconciler.OrdinaryRootFaultedCode)).Subject;
        fault.Level.Should().Be(LogLevel.Error);
        fault.Message.Should().Contain(firstMatter.ToString());
        fault.Exception.Should().BeOfType<InvalidOperationException>();
        _world.OwnerOf("sprk_todo", _matterTodo).Should().Be(Isolated);
        _world.OwnerOf("sprk_todo", _projectTodo).Should().Be(Isolated);
        _world.OwnerOf("sprk_todo", lastTodo).Should().NotBe(Isolated, "two roots a run: the first run's sweep stops before it");

        var (second, _) = await RunAsync(maxRootsPerRun: 2);

        second.Success.Should().BeTrue(second.ErrorMessage);
        _world.OwnerOf("sprk_todo", lastTodo).Should().Be(Isolated,
            "the first run saved its sweep cursor, so the second goes on after the project it reached");
    }

    /// <summary>
    /// uac-r2 pass 1 (F2), the ratchet: the secure roots whose Assign cascade <see cref="AssignCascadeChildOwners"/> does not
    /// describe are exactly the IP family. The job leaves such a root's flagged records out with only a Warning, so a NEW
    /// root added to <see cref="SecureChildLineage.Roots"/> without its cascade described fails here. Task 031 describes the
    /// family's cascade: it then empties this list (and this test is updated to an empty baseline).
    /// </summary>
    [Fact(DisplayName = "#4398 ratchet: the only secure root whose Assign cascade is not described is the IP family (task 031 empties it)")]
    public void TheOnlyUndescribedSecureRoot_IsTheIpFamily()
    {
        UndescribedRoots(SecureChildLineage.Roots).Should().Equal(Family);

        // Must fire: a new root whose cascade is not described breaks the baseline.
        UndescribedRoots(SecureChildLineage.Roots.Append("sprk_newsecureroot")).Should().NotEqual(new[] { Family });
    }

    private static List<string> UndescribedRoots(IEnumerable<string> roots) =>
        roots.Where(r => !AssignCascadeChildOwners.Describes(r)).OrderBy(r => r, StringComparer.Ordinal).ToList();

    [Fact(DisplayName = "#4398: cancellation during a root's pass still stops the run (it is not reported as that root's failure)")]
    public async Task CancellationDuringAPass_StillStopsTheRun()
    {
        using var cancellation = new CancellationTokenSource();
        // The second read of sprk_matter is the reconciler reading the matter root (the first is the listing). From then on
        // the run is cancelled and every read the matter's pass makes of the matter (its children's ownership questions) is
        // cancelled too, as an HttpClient read is.
        _world.AfterQueriesOf("sprk_matter", 2, w =>
        {
            cancellation.Cancel();
            w.QueryFault = () => new OperationCanceledException(cancellation.Token);
            w.FailingQueriesOf("sprk_matter");
        });

        var run = () => RunAsync(cancellation.Token);

        await run.Should().ThrowAsync<OperationCanceledException>();
        _world.OwnerOf("sprk_todo", _projectTodo).Should().NotBe(Isolated, "the run stopped before the project");
        _reconcilerLog.Entries.Should().NotContain(e => e.Message.Contains(SecureChildReconciler.PassFaultedCode),
            "a cancelled pass is not a faulted root");
    }

    // ── The harness: one job instance over the world, its sweep writing, on a scheduled tick ──

    /// <summary>One run of the job; the job instance (with its per-instance cursors) is kept across runs of a test.</summary>
    private async Task<(JobRunResult Result, JsonElement Report)> RunAsync(
        CancellationToken ct = default, int? maxRootsPerRun = null)
    {
        _job ??= NewJob(maxRootsPerRun);
        var result = await _job.ExecuteAsync(
            new JobRunContext(Guid.NewGuid(), "test", JobRunTrigger.Scheduled, new Dictionary<string, object>()), ct);
        using var doc = JsonDocument.Parse(result.ResultJson!);
        return (result, doc.RootElement.Clone());
    }

    private Job NewJob(int? maxRootsPerRun)
    {
        var configuration = new ConfigurationBuilder().AddInMemoryCollection().Build();
        foreach (var (key, value) in SecureChildShareWorld.Configuration().AsEnumerable())
            configuration[key] = value;
        configuration[Job.WritesEnabledConfigKey] = "true";
        if (maxRootsPerRun is { } max)
            configuration[Job.MaxRootsPerRunConfigKey] = max.ToString(System.Globalization.CultureInfo.InvariantCulture);

        var shares = new FakeRecordShareTable();
        var webApi = new Sprk.Bff.Api.Tests.Api.ExternalAccess.StubDataverseWebApiClient();
        var services = new ServiceCollection();
        services.AddSingleton(SecureChildShareWorld.EntitiesOver(() => _world).Object);
        services.AddScoped(_ => SecureChildShareWorld.ReconcilerOver(() => _world, shares, webApi, logger: _reconcilerLog));
        services.AddScoped(_ => SecureChildShareWorld.SynchronizerOver(() => _world, shares));
        services.AddSingleton(_ => SecureChildShareWorld.CoreAncestorsOver(() => _world));
        return new Job(
            services.BuildServiceProvider().GetRequiredService<IServiceScopeFactory>(), TimeProvider.System, configuration, _jobLog);
    }
}
