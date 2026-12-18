using System.Text.Json;
using FluentAssertions;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Spaarke.Dataverse;
using Spaarke.Scheduling;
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
/// coded Warning per run per table; and a root whose pass throws ends Failed in the run report while the run goes on.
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
        _world.SecureRoot(Family, _family);

        var (result, report) = await RunAsync();

        result.Success.Should().BeTrue("a root the reconciler cannot describe is left out, not failed: {0}", result.ErrorMessage);
        report.GetProperty("rootsTotal").GetInt32().Should().Be(2, "the matter and the project; the family is not listed");
        report.GetProperty("incompleteRoots").GetArrayLength().Should().Be(0);
        _world.OwnerOf("sprk_todo", _matterTodo).Should().Be(Isolated, "the secure matter after the family is reconciled");
        _world.OwnerOf("sprk_todo", _projectTodo).Should().Be(Isolated, "the secure project after the family is reconciled");

        var warning = _jobLog.Entries.Should().ContainSingle(e => e.Message.Contains(Job.RootNotDescribedCode)).Subject;
        warning.Level.Should().Be(LogLevel.Warning);
        warning.Message.Should().Contain($"table={Family}").And.Contain("count=1");
        _reconcilerLog.Entries.Should().NotContain(e => e.Message.Contains(SecureChildReconciler.PassFaultedCode),
            "the family never reaches the reconciler");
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
    /// The recent-changes pass still reaches a flagged family through a changed row filed under it (the listing's skip does
    /// not cover that route), so its pass runs and throws. That root ends Failed in the report; the matter and project in the
    /// sweep window after it still reconcile.
    /// </summary>
    [Fact(DisplayName = "#4398: a root whose pass throws is reported Failed, and the matter and project roots after it still reconcile")]
    public async Task ARootWhosePassThrows_IsReportedFailed_AndTheRunGoesOn()
    {
        var familyTodo = Guid.NewGuid();
        _world.SecureRoot(Family, _family)
            .UserOwnedChild("sprk_todo", familyTodo, ("sprk_regardingipfamily", Family, _family))
            .Modified("sprk_todo", familyTodo, DateTime.UtcNow);

        var (result, report) = await RunAsync();

        var failed = report.GetProperty("incompleteRoots").EnumerateArray().Select(e => e.GetString()!).ToList();
        failed.Should().ContainSingle("only the family's pass threw").Which.Should()
            .StartWith($"{Family}:{_family:D}: {SecureChildReconcileStatus.Failed}");
        result.Success.Should().BeFalse("a Failed root makes the run unsuccessful, so it is revisited");
        _world.OwnerOf("sprk_todo", _matterTodo).Should().Be(Isolated, "the run went on to the matter");
        _world.OwnerOf("sprk_todo", _projectTodo).Should().Be(Isolated, "the run went on to the project");

        var fault = _reconcilerLog.Entries.Should().ContainSingle(e => e.Message.Contains(SecureChildReconciler.PassFaultedCode)).Subject;
        fault.Level.Should().Be(LogLevel.Error);
        fault.Message.Should().Contain(_family.ToString()).And.Contain(nameof(ArgumentOutOfRangeException));
        fault.Exception.Should().BeNull("ids, codes and the exception type only (ADR-015)");
    }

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

    private async Task<(JobRunResult Result, JsonElement Report)> RunAsync(CancellationToken ct = default)
    {
        var configuration = new ConfigurationBuilder().AddInMemoryCollection().Build();
        foreach (var (key, value) in SecureChildShareWorld.Configuration().AsEnumerable())
            configuration[key] = value;
        configuration[Job.WritesEnabledConfigKey] = "true";

        var shares = new FakeRecordShareTable();
        var webApi = new Sprk.Bff.Api.Tests.Api.ExternalAccess.StubDataverseWebApiClient();
        var services = new ServiceCollection();
        services.AddSingleton(SecureChildShareWorld.EntitiesOver(() => _world).Object);
        services.AddScoped(_ => SecureChildShareWorld.ReconcilerOver(() => _world, shares, webApi, logger: _reconcilerLog));
        services.AddScoped(_ => SecureChildShareWorld.SynchronizerOver(() => _world, shares));
        services.AddSingleton(_ => SecureChildShareWorld.CoreAncestorsOver(() => _world));
        var job = new Job(
            services.BuildServiceProvider().GetRequiredService<IServiceScopeFactory>(), TimeProvider.System, configuration, _jobLog);

        var result = await job.ExecuteAsync(
            new JobRunContext(Guid.NewGuid(), "test", JobRunTrigger.Scheduled, new Dictionary<string, object>()), ct);
        using var doc = JsonDocument.Parse(result.ResultJson!);
        return (result, doc.RootElement.Clone());
    }
}
