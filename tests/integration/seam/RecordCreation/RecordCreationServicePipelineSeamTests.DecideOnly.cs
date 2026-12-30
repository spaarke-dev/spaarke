using FluentAssertions;
using Microsoft.AspNetCore.Http;
using Sprk.Bff.Api.Services.Dataverse;
using Sprk.Bff.Api.Services.RecordCreation;
using Sprk.Bff.Api.Services.Signals;
using Sprk.Bff.Api.Telemetry;
using Sprk.Bff.Api.Tests.Telemetry;
using Xunit;

namespace Sprk.Bff.Api.Tests.Seam.RecordCreation;

/// <summary>
/// DI-010 (#2484): <see cref="RecordCreationService.DecideOnlyAsync"/> — the create's own argument checks, table refusal and steps
/// 1 to 10, with nothing written. Over the pipeline seam's REAL service and doubles (see the class remarks): for each representative
/// refusal it answers exactly what <see cref="RecordCreationService.CreateAsync"/> answers, it answers <see langword="null"/> where
/// the create creates, it writes nothing anywhere, a faulting check refuses (fail closed), and it leaves the route's access window
/// open for the real create.
/// </summary>
public sealed partial class RecordCreationServicePipelineSeamTests
{
    /// <summary>A refusal scenario: what it sets up in the world, and the request (built fresh for each run).</summary>
    private (Action Arrange, Func<Task<RecordCreationRequest>> Request) DecideOnlyScenario(string scenario) => scenario switch
    {
        // Step 2: a column the server owns, in the caller's payload.
        "step2-server-owned-column" => (() => { }, () => Task.FromResult(
            WebApiRequest("sprk_event", new { sprk_eventname = "Hearing", createdon = "2020-01-01T00:00:00Z" }))),
        // Step 5: the caller may not Create on the table.
        "step5-no-create" => (() => _scripted.Held.Remove("prvCreatesprk_event"), () => Task.FromResult(EventRequest(OrdinaryMatter))),
        // Step 5: the caller may not AppendTo the record the row is filed under (the uniform not-found).
        "step5-no-appendto" => (() => _scripted.NoAppendTo.Add(OrdinaryMatter), () => Task.FromResult(EventRequest(OrdinaryMatter))),
        // Step 5½: a pre-write rule refuses the row as it will be written.
        "step5half-pre-write-rule" => (() => WithTestRule(_ => PreWriteRefusal.Refused("test.prewrite_refused", "The test rule refuses this row.")),
            () => Task.FromResult(EventRequest(OrdinaryMatter))),
        // Step 7: no owner (an unfiled communication keeps its creator, which an application create cannot honour).
        "step7-owner-unresolved" => (() => { }, () => MappedRequest("sprk_communication", new { sprk_subject = "Hello" })),
        // Step 7: a table that is no reparentable child, filed under a secure record.
        "step7-secure-parent-non-child" => (() => { },
            () => MappedRequest("task", new { subject = "Deadline risk", regardingobjectid = Lookup("sprk_matter", SecureMatter) })),
        // Steps 6-7 (a secure-root plan path): a work assignment the plan found nothing secure for, which the owner finds secure —
        // the G5 core's refusal (never a root owned by the Secure team outside isolation).
        "step6-secure-root-plan-vs-owner" => (() => { },
            () => MappedRequest("sprk_workassignment", new { sprk_name = "Review", sprk_regardingmatter = Lookup("sprk_matter", SecureMatter) })),
        // Step 7: the owner decision faults (503, OwnerUnavailable).
        "step7-owner-fault" => (() => _resolverFault = new TimeoutException("Dataverse timed out reading teams"),
            () => Task.FromResult(EventRequest(OrdinaryMatter))),
        // A table the service does not create (before any step).
        "table-unsupported" => (() => { }, () => Task.FromResult(WebApiRequest("sprk_signal", new { sprk_name = "S" }))),
        _ => throw new ArgumentOutOfRangeException(nameof(scenario), scenario, null),
    };

    [Theory]
    [InlineData("step2-server-owned-column")]
    [InlineData("step5-no-create")]
    [InlineData("step5-no-appendto")]
    [InlineData("step5half-pre-write-rule")]
    [InlineData("step7-owner-unresolved")]
    [InlineData("step7-secure-parent-non-child")]
    [InlineData("step6-secure-root-plan-vs-owner")]
    [InlineData("step7-owner-fault")]
    [InlineData("table-unsupported")]
    public async Task DecideOnlyAsync_RefusesExactlyAsCreateAsync_AndWritesNothing_Di010(string scenario)
    {
        var (arrange, request) = DecideOnlyScenario(scenario);
        arrange();

        var decided = await Service().DecideOnlyAsync(await request(), AsCaller(), CancellationToken.None);

        decided.Should().NotBeNull($"the create refuses '{scenario}'");
        AssertDecideWroteNothing();

        var created = await Service().CreateAsync(await request(), AsCaller(), CancellationToken.None);

        created.Refusal.Should().NotBeNull(created.CreatedId?.ToString());
        decided!.Kind.Should().Be(created.Refusal!.Kind);
        decided.Code.Should().Be(created.Refusal.Code);
        decided.Detail.Should().Be(created.Refusal.Detail);
        var table = (await request()).Table;
        var decidedProblem = RecordCreationProblemMap.ToProblemDetails(decided, table, FixedCorrelation);
        var createdProblem = Problem(created, table);
        decidedProblem.Status.Should().Be(createdProblem.Status);
        decidedProblem.Detail.Should().Be(createdProblem.Detail);
        _creates.Should().BeEmpty();
    }

    [Fact]
    public async Task DecideOnlyAsync_WhereTheCreateWouldCreate_IsNull_AndWritesNothing_ThenTheCreateCreates_Di010()
    {
        var decided = await Service().DecideOnlyAsync(EventRequest(OrdinaryMatter), AsCaller(), CancellationToken.None);

        decided.Should().BeNull("every step 1 to 10 passes");
        AssertDecideWroteNothing();
        Journal().Should().Equal("user:whoami", "user:map", "user:check", "owner");

        var created = await Service().CreateAsync(EventRequest(OrdinaryMatter), AsCaller(), CancellationToken.None);
        created.Succeeded.Should().BeTrue(created.Refusal?.Detail);
        _creates.Should().ContainSingle();
    }

    [Fact]
    public async Task DecideOnlyAsync_AMatterWithItsAssignedAccessAndNumber_WritesNothing_Di010()
    {
        // A root: the create's step 12 would read the number back, open the "Assigned *" scope and publish the membership event.
        var decided = await Service().DecideOnlyAsync(
            await MappedRequest("sprk_matter", new { sprk_mattername = "Acme v. Widget" }), AsCaller(), CancellationToken.None);

        decided.Should().BeNull();
        AssertDecideWroteNothing();
    }

    [Fact]
    public async Task DecideOnlyAsync_WhenACallerCheckThrows_IsUnavailableCheckFailed_AsTheCreate_AndWritesNothing_Di010()
    {
        _user.ThrowOn = path => path.Contains("RetrieveUserSetOfPrivilegesByNames", StringComparison.Ordinal)
            ? new TimeoutException("privilege read timed out at 10.0.0.7")
            : null;

        var decided = await Service().DecideOnlyAsync(EventRequest(OrdinaryMatter), AsCaller(), CancellationToken.None);

        decided!.Kind.Should().Be(RecordCreationRefusalKind.Unavailable);
        decided.Code.Should().Be(RecordCreationRefusal.CheckFailedCode);
        RecordCreationProblemMap.ToProblemDetails(decided, "sprk_event", FixedCorrelation).Detail
            .Should().NotContain("10.0.0.7").And.NotContain("timed out");
        AssertDecideWroteNothing();

        var created = await Service().CreateAsync(EventRequest(OrdinaryMatter), AsCaller(), CancellationToken.None);
        created.Refusal!.Code.Should().Be(decided.Code);
        created.Refusal.Detail.Should().Be(decided.Detail);
    }

    [Fact]
    public async Task DecideOnlyAsync_LeavesTheRoutesAccessWindowOpen_WhichTheCreateThenCloses_Di010()
    {
        var http = new DefaultHttpContext();
        using var window = DecisionAccessWindow.OpenForCreate(http, Caller);
        window.Should().NotBeNull();
        var request = EventRequest(OrdinaryMatter) with { AccessWindowClosedAtWrite = window };

        (await Service().DecideOnlyAsync(request, AsCaller(), CancellationToken.None)).Should().BeNull();

        DecisionAccessWindow.Of(http).Should().BeSameAs(window, "the window is the real create's to close, before its write");

        // Control: the create closes it.
        (await Service().CreateAsync(request, AsCaller(), CancellationToken.None)).Succeeded.Should().BeTrue();
        DecisionAccessWindow.Of(http).Should().BeNull();
    }

    [Fact]
    public async Task DecideOnlyAsync_TimesItsStepsUnderTheDecideRoute_NeverAsACreate_Di010()
    {
        using var telemetry = new CommunicationTelemetry();
        _telemetry = telemetry;
        using var capture = new StepTimingCapture(telemetry);

        (await Service().DecideOnlyAsync(EventRequest(OrdinaryMatter), AsCaller(), CancellationToken.None)).Should().BeNull();

        capture.Steps.Should().NotBeEmpty();
        capture.Steps.Should().OnlyContain(s => s.Route == "sprk_event-decide");
    }

    [Theory]
    [InlineData("step5-no-create")]
    [InlineData("step7-owner-fault")]
    public async Task DecideOnlyAsync_LogsItsRefusalAsADecideOnlyCheck_NeverAsACreate_WhileTheCreatesLineIsUnchanged_Di010(string scenario)
    {
        var (arrange, request) = DecideOnlyScenario(scenario);
        arrange();

        (await Service().DecideOnlyAsync(await request(), AsCaller(), CancellationToken.None)).Should().NotBeNull();

        _logger.Entries.Should().Contain(e => e.Message.Contains("[RECORD-CREATE] decide-only check of sprk_event refused", StringComparison.Ordinal));
        _logger.Entries.Should().NotContain(e => e.Message.Contains("create of sprk_event refused", StringComparison.Ordinal),
            "nothing was about to be created");

        // Control: the create's own line keeps its words.
        _logger.Entries.Clear();
        (await Service().CreateAsync(await request(), AsCaller(), CancellationToken.None)).Refusal.Should().NotBeNull();
        _logger.Entries.Should().Contain(e => e.Message.Contains("[RECORD-CREATE] create of sprk_event refused", StringComparison.Ordinal));
        _logger.Entries.Should().NotContain(e => e.Message.Contains("decide-only", StringComparison.Ordinal));
    }

    /// <summary>No write of any kind: no app-only create, no caller write, no restamp or I-16 write, no share, no event, no scope.</summary>
    private void AssertDecideWroteNothing()
    {
        _createAttempts.Should().BeEmpty("no app-only create");
        _appOnly.Invocations.Should().BeEmpty("the app-only writer is never asked");
        _readBack.Invocations.Where(i => !i.Method.Name.StartsWith("Retrieve", StringComparison.Ordinal))
            .Should().BeEmpty("the app-only service is at most read");
        _scripted.Posts.Should().BeEmpty("no write as the caller");
        _scripted.Patches.Should().BeEmpty();
        _stamps.Patches.Should().BeEmpty("no restamp and no I-16 write");
        _publisher.Published.Should().BeEmpty("no membership event");
        _journal.Should().NotContain(["create", "user:post", "user:patch", "user:delete", "mirror", "assigned-access", "membership", "readback"]);
    }
}
