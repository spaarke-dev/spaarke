// spaarke-ai-platform-consolidation-r1 task 063g: who reads an intake run's record, and what a run whose record was left Running reads as.
//
// WHAT IS REAL: PlaybookRunRecordStore (the read decision and the liveness rule), PlaybookOrchestrationService (the REST status read),
// DetachedPlaybookRunner and the MCP tools spaarke_get_playbook_run / spaarke_get_playbook_run_results, as in RunReadAccessWorld.
// SUBSTITUTED at the boundaries only: the app-only Dataverse seam, the caller's access data source, the clock.
// KEEP path: auth (who may read a run row, and what the answer may carry).

using System.Text.Json;
using FluentAssertions;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Xrm.Sdk;
using ModelContextProtocol.Protocol;
using Moq;
using Sprk.Bff.Api.Api.Mcp.LegalOperations.Documents;
using Sprk.Bff.Api.Models;
using Sprk.Bff.Api.Services.Ai;
using Sprk.Bff.Api.Services.Ai.DurableWorkflows;
using Sprk.Bff.Api.Services.Ai.DurableWorkflows.Runner;
using Sprk.Bff.Api.Services.Ai.PlaybookRuns;
using Sprk.Bff.Api.Services.Ai.PublicContracts;
using Xunit;
using Store = Sprk.Bff.Api.Services.Ai.PlaybookRuns.PlaybookRunRecordStore;

namespace Sprk.Bff.Api.Tests.Integration.Auth.Ai;

public sealed class PlaybookRunIntakeReadTests
{
    private const string RequestTable = "sprk_servicerequest";
    private const string RequestSet = "sprk_servicerequests";
    private const string JobTable = "sprk_processingjob";
    private const string Secret = "SECRET-063g held for approver Falcon";
    private static readonly Guid Request = Guid.Parse("7a5e063a-0000-4000-8000-0000000000e1");

    // ---- Who reads an intake run ---------------------------------------------------------------------------------------------------------

    [Fact(DisplayName = "063g subject: a caller who can read the request reads the intake run's status; its results are the unknown-run answer")]
    public async Task RequestReader_ReadsTheStatusOnly()
    {
        await using var world = RunReadAccessWorld.Create();
        world.GrantRecord(RunReadAccessWorld.ReaderOid, RequestSet, Request);
        var runId = SeedIntake(world, PlaybookRunState.Failed, (RequestTable, Request.ToString("D")), code: "intake.content_invalid");

        var http = world.Request(RunReadAccessWorld.ReaderOid);
        var result = ResultOf(await world.GetToolAsync(http, runId));
        result.GetProperty("outcome").GetString().Should().Be("failed");
        result.GetProperty("failureCategory").GetString().Should().Be(PlaybookFailureCategories.Input);
        ReasonOf(await world.ResultsToolAsync(http, runId)).Should().Be(DocumentToolSupport.NotFound.ReasonCode);
        world.AccessCalls.Select(c => c.Resource).Distinct().Should().Equal($"{RequestSet}({Request:D})");
    }

    [Theory(DisplayName = "063g subject (must fire): an intake run is never decided on a document, also when its regarding is empty, unreadable or another table; a caller who can read all of those gets the unknown-run answer and no access question is asked")]
    [InlineData(null, null)]
    [InlineData(RequestTable, "not an id")]
    [InlineData(RequestTable, "")]
    [InlineData("sprk_matter", "8a5e0031-0000-4000-8000-00000000000c")]
    [InlineData("sprk_document", "7a5e0031-0000-4000-8000-00000000000a")]
    public async Task IntakeRun_WithoutItsRequest_IsReadByNobody(string? regardingType, string? regardingId)
    {
        await using var world = RunReadAccessWorld.Create();
        world.Grant(RunReadAccessWorld.ReaderOid, RunReadAccessWorld.DocumentA);
        world.GrantRecord(RunReadAccessWorld.ReaderOid, "sprk_matters", RunReadAccessWorld.MatterM);
        world.GrantRecord(RunReadAccessWorld.ReaderOid, RequestSet, Request);
        var runId = SeedIntake(world, PlaybookRunState.Completed, regardingType is null ? null : (regardingType, regardingId!));
        var unknown = Guid.NewGuid();

        var http = world.Request(RunReadAccessWorld.ReaderOid);
        Serialized(await world.GetToolAsync(http, runId)).Replace(runId.ToString("D"), unknown.ToString("D"))
            .Should().Be(Serialized(await world.GetToolAsync(http, unknown)));
        world.AccessCalls.Should().BeEmpty();
    }

    [Fact(DisplayName = "063g subject: a caller who can read a document of the run and not its request gets the unknown-run answer, byte for byte")]
    public async Task DocumentReader_GetsTheUnknownRunAnswer()
    {
        await using var world = RunReadAccessWorld.Create();
        world.Grant(RunReadAccessWorld.ReaderOid, RunReadAccessWorld.DocumentA);
        var runId = SeedIntake(world, PlaybookRunState.Completed, (RequestTable, Request.ToString("D")));
        var unknown = Guid.NewGuid();

        var http = world.Request(RunReadAccessWorld.ReaderOid);
        Serialized(await world.GetToolAsync(http, runId)).Replace(runId.ToString("D"), unknown.ToString("D"))
            .Should().Be(Serialized(await world.GetToolAsync(http, unknown)));
        world.AccessCalls.Select(c => c.Resource).Distinct().Should().Equal($"{RequestSet}({Request:D})");
    }

    [Theory(DisplayName = "063g subject (must fire): a service request decides an intake run only; a schedule, app-only or system run regarding one stays unread by the request's reader")]
    [InlineData(PlaybookRunTriggerSource.Schedule)]
    [InlineData(PlaybookRunTriggerSource.AppOnly)]
    [InlineData(PlaybookRunTriggerSource.System)]
    public async Task OtherSources_AreNotDecidedOnARequest(PlaybookRunTriggerSource source)
    {
        await using var world = RunReadAccessWorld.Create();
        world.GrantRecord(RunReadAccessWorld.ReaderOid, RequestSet, Request);
        var runId = world.SeedSystemRun(PlaybookRunState.Completed, source, regarding: (RequestTable, Request));

        var http = world.Request(RunReadAccessWorld.ReaderOid);
        (await world.Engine().GetRunStatusAsync(runId, CancellationToken.None)).Should().BeNull();
        ReasonOf(await world.GetToolAsync(http, runId)).Should().Be(DocumentToolSupport.NotFound.ReasonCode);
        world.AccessCalls.Should().BeEmpty();
    }

    [Theory(DisplayName = "063g coded read: without a Binding only a coded run whose stored source is Intake is read, also by an administrator; any other, an empty or an unknown source is not")]
    [InlineData((int)PlaybookRunTriggerSource.Intake, true)]
    [InlineData((int)PlaybookRunTriggerSource.Person, false)]
    [InlineData((int)PlaybookRunTriggerSource.Schedule, false)]
    [InlineData((int)PlaybookRunTriggerSource.AppOnly, false)]
    [InlineData((int)PlaybookRunTriggerSource.System, false)]
    [InlineData(100000099, false)]
    [InlineData(null, false)]
    public async Task CodedRun_WithoutABinding(int? source, bool read)
    {
        await using var world = RunReadAccessWorld.Create();
        var runId = SeedIntake(world, PlaybookRunState.Completed, (RequestTable, Request.ToString("D")), source: source);

        var http = world.Request(RunReadAccessWorld.AdminOid, role: "SystemAdmin");
        ReasonOf(await world.GetToolAsync(http, runId)).Should().Be(read ? null : DocumentToolSupport.NotFound.ReasonCode);
        var stored = await http.RequestServices.GetRequiredService<Store>().GetOwnedCodedRunAsync(runId, http.User, PlaybookRunReadScope.Full, CancellationToken.None);
        (stored is not null).Should().Be(read);
        stored?.BindingId.Should().BeNull("no Binding is null, never an empty id");
    }

    [Fact(DisplayName = "063g cancel (must fire): an intake run has no starter, so nobody cancels it, an administrator who reads it in full included")]
    public async Task Cancel_IsNobodys()
    {
        await using var world = RunReadAccessWorld.Create();
        var runId = SeedIntake(world, PlaybookRunState.Running, (RequestTable, Request.ToString("D")));

        var http = world.Request(RunReadAccessWorld.AdminOid, role: "SystemAdmin");
        ReasonOf(await world.ResultsToolAsync(http, runId)).Should().BeNull("the administrator reads it");
        (await world.Runs.CancelAsCallerAsync(http, runId, CancellationToken.None)).Should().BeNull();
    }

    [Fact(DisplayName = "063g results: a run with no Binding looks none up; once completed it has no results, never ones that could not be saved")]
    public async Task NoBinding_Results()
    {
        var routing = new Mock<IConsumerRoutingService>(MockBehavior.Strict);
        var http = new DefaultHttpContext { RequestServices = new ServiceCollection().AddSingleton(routing.Object).BuildServiceProvider() };

        async Task<PlaybookRunResultsState> Read(PlaybookRunPhase phase) =>
            (await PlaybookRunResultsReader.ReadRecordSubjectAsync(
                http, new PlaybookRunView(Guid.NewGuid(), Guid.Empty, phase, null, 0, 0, 0, null, DateTimeOffset.UtcNow, null, true),
                null, RequestTable, Request, Mock.Of<IPlaybookRunAi>(), CancellationToken.None))!.State;

        (await Read(PlaybookRunPhase.Completed)).Should().Be(PlaybookRunResultsState.None);
        (await Read(PlaybookRunPhase.Failed)).Should().Be(PlaybookRunResultsState.None);
        (await Read(PlaybookRunPhase.Running)).Should().Be(PlaybookRunResultsState.Pending);
    }

    // ---- A record left Running --------------------------------------------------------------------------------------------------------------

    [Theory(DisplayName = "063g liveness: a record left Running reads as its durable row says: still going (also between two attempts, or held), or ended as Completed, Failed with its fixed code, or Cancelled; REST and both MCP tools agree")]
    [InlineData(ProcessingJobStatus.InProgress, null, "running", null, null, "pending")]
    [InlineData(ProcessingJobStatus.Pending, "intake.enqueue_failed", "running", null, null, "pending")]
    [InlineData(ProcessingJobStatus.Completed, null, "completed", null, null, "none")]
    [InlineData(ProcessingJobStatus.Failed, "intake.content_invalid", "failed", "intake.content_invalid", PlaybookFailureCategories.Input, "none")]
    [InlineData(ProcessingJobStatus.Failed, null, "failed", PlaybookRunReasonCodes.Failed, PlaybookFailureCategories.Unknown, "none")]
    [InlineData(ProcessingJobStatus.Failed, Secret, "failed", PlaybookRunReasonCodes.Failed, PlaybookFailureCategories.Unknown, "none")]
    [InlineData(ProcessingJobStatus.Cancelled, "intake.content_invalid", "cancelled", null, null, "none")]
    public async Task StaleRunning_ReadsAsItsDurableRowSays(
        ProcessingJobStatus job, string? jobCode, string outcome, string? code, string? category, string results)
    {
        await using var world = RunReadAccessWorld.Create();
        world.GrantRecord(RunReadAccessWorld.ReaderOid, RequestSet, Request);
        var (coded, playbook) = SeedStaleRunning(world);
        SeedJob(world, coded, job, jobCode);
        SeedJob(world, playbook, job, jobCode);

        // The request's reader: the coded run (MCP) and the same facts on a playbook run (REST).
        var tool = await world.GetToolAsync(world.Request(RunReadAccessWorld.ReaderOid), coded);
        var body = ResultOf(tool);
        body.GetProperty("outcome").GetString().Should().Be(outcome);
        Text(body, "reasonCode").Should().Be(code);
        Text(body, "failureCategory").Should().Be(category);
        Serialized(tool).Should().NotContain("SECRET").And.NotContain("Falcon");

        world.Request(RunReadAccessWorld.ReaderOid);
        var rest = (await world.Engine().GetRunStatusAsync(playbook, CancellationToken.None))!;
        rest.State.Should().Be(job switch
        {
            ProcessingJobStatus.Completed => PlaybookRunState.Completed,
            ProcessingJobStatus.Failed => PlaybookRunState.Failed,
            ProcessingJobStatus.Cancelled => PlaybookRunState.Cancelled,
            _ => PlaybookRunState.Running,
        });
        rest.FailureCode.Should().Be(code);
        rest.FailureCategory.Should().Be(category);
        rest.ErrorMessage.Should().BeNull();
        JsonSerializer.Serialize(rest).Should().NotContain("SECRET").And.NotContain("Falcon");

        // An administrator reads the results tool too: the same outcome, and no results to wait for once the run ended.
        var resultsTool = await world.ResultsToolAsync(world.Request(RunReadAccessWorld.AdminOid, role: "SystemAdmin"), coded);
        resultsTool.StructuredContent!.Value.GetProperty("outcome").GetString().Should().Be(outcome);
        resultsTool.StructuredContent!.Value.GetProperty("results").GetString().Should().Be(results);
        Serialized(resultsTool).Should().NotContain("SECRET").And.NotContain("Falcon");
        ResultOf(await world.GetToolAsync(world.Accessor.HttpContext!, coded)).GetProperty("outcome").GetString().Should().Be(outcome);

        world.Rows.Writes.Should().BeEmpty("a read does not write");
    }

    [Theory(DisplayName = "063g liveness: no durable row with this run's id, another run's row, or a row that is not a durable run: the run reads timed out, as without one")]
    [InlineData("none")]
    [InlineData("another-run")]
    [InlineData("another-job-type")]
    [InlineData("unknown-status")]
    public async Task StaleRunning_NoUsableDurableRow_IsTimedOut(string kind)
    {
        await using var world = RunReadAccessWorld.Create();
        world.GrantRecord(RunReadAccessWorld.ReaderOid, RequestSet, Request);
        var (coded, playbook) = SeedStaleRunning(world);
        switch (kind)
        {
            case "another-run":
                SeedJob(world, Guid.NewGuid(), ProcessingJobStatus.Completed);
                break;
            case "another-job-type":
                SeedJob(world, coded, ProcessingJobStatus.Completed, jobType: 1);
                SeedJob(world, playbook, ProcessingJobStatus.Completed, jobType: 1);
                break;
            case "unknown-status":
                SeedJob(world, coded, (ProcessingJobStatus)99);
                SeedJob(world, playbook, (ProcessingJobStatus)99);
                break;
        }

        await ShouldReadTimedOut(world, coded, playbook);
    }

    [Theory(DisplayName = "063g liveness: a durable row read that throws, or never answers and ignores its token, is no answer after 3 s: the run reads timed out, and the log has the outcome and error type only")]
    [InlineData(false)]
    [InlineData(true)]
    public async Task StaleRunning_DurableRowReadFault_IsTimedOut(bool hang)
    {
        await using var world = RunReadAccessWorld.Create();
        world.GrantRecord(RunReadAccessWorld.ReaderOid, RequestSet, Request);
        var (coded, _) = SeedStaleRunning(world);
        SeedJob(world, coded, ProcessingJobStatus.Completed);
        world.Rows.OnQuery = query => query.EntityName != JobTable
            ? null
            : hang ? new TaskCompletionSource<EntityCollection>().Task : Task.FromException<EntityCollection>(new InvalidOperationException(Secret));

        var read = world.GetToolAsync(world.Request(RunReadAccessWorld.ReaderOid), coded);
        if (hang)
        {
            await Task.Delay(50);
            read.IsCompleted.Should().BeFalse();
            world.Advance(DurableRunLiveness.ReadBudget);
        }

        var body = ResultOf(await read.WaitAsync(TimeSpan.FromSeconds(15)));
        Text(body, "reasonCode").Should().Be(PlaybookRunReasonCodes.TimedOut);
        var log = string.Join("\n", world.Logs.Entries);
        log.Should().Contain(DurableRunLiveness.ReadFailedOutcome).And.Contain(hang ? nameof(TimeoutException) : nameof(InvalidOperationException))
            .And.NotContain("SECRET");
    }

    [Theory(DisplayName = "063g liveness: the record wins once it says how the run ended, and a run that is not stale, or a person's run, never asks the durable row")]
    [InlineData("ended")]
    [InlineData("fresh")]
    [InlineData("person")]
    public async Task DurableRow_IsNotAsked(string kind)
    {
        await using var world = RunReadAccessWorld.Create();
        world.GrantRecord(RunReadAccessWorld.ReaderOid, RequestSet, Request);
        var runId = kind == "person"
            ? world.SeedPersonRun(RunReadAccessWorld.StarterOid, PlaybookRunState.Running, RunReadAccessWorld.DocumentA)
            : SeedIntake(world, kind == "ended" ? PlaybookRunState.Completed : PlaybookRunState.Running, (RequestTable, Request.ToString("D")));
        SeedJob(world, runId, ProcessingJobStatus.Cancelled);
        world.Advance(kind == "fresh" ? TimeSpan.FromHours(23) : TimeSpan.FromHours(25));

        var tool = await world.GetToolAsync(world.Request(kind == "person" ? RunReadAccessWorld.StarterOid : RunReadAccessWorld.ReaderOid), runId);

        ResultOf(tool).GetProperty("outcome").GetString().Should().Be(kind switch { "ended" => "completed", "fresh" => "running", _ => "timed_out" });
        world.Rows.QueriedEntities.Should().NotContain(JobTable);
    }

    [Fact(DisplayName = "063g liveness (must fire): a caller who may not read the run gets the unknown-run answer, and the durable row is not asked")]
    public async Task NoRight_NoDurableRowRead()
    {
        await using var world = RunReadAccessWorld.Create();
        world.Grant(RunReadAccessWorld.StrangerOid, RunReadAccessWorld.DocumentA);
        var (coded, playbook) = SeedStaleRunning(world);
        SeedJob(world, coded, ProcessingJobStatus.Completed);
        SeedJob(world, playbook, ProcessingJobStatus.Completed);

        var http = world.Request(RunReadAccessWorld.StrangerOid);
        ReasonOf(await world.GetToolAsync(http, coded)).Should().Be(DocumentToolSupport.NotFound.ReasonCode);
        ReasonOf(await world.ResultsToolAsync(http, coded)).Should().Be(DocumentToolSupport.NotFound.ReasonCode);
        (await world.Engine().GetRunStatusAsync(playbook, CancellationToken.None)).Should().BeNull();
        world.Rows.QueriedEntities.Should().NotContain(JobTable);
    }

    // ---- helpers --------------------------------------------------------------------------------------------------------------------------------

    /// <summary>The same facts twice: an intake run as it is recorded (coded, no playbook; MCP reads it) and a playbook run (REST reads it too).</summary>
    private static (Guid Coded, Guid Playbook) SeedStaleRunning(RunReadAccessWorld world)
    {
        var coded = SeedIntake(world, PlaybookRunState.Running, (RequestTable, Request.ToString("D")));
        var playbook = world.SeedSystemRun(PlaybookRunState.Running, PlaybookRunTriggerSource.Intake, regarding: (RequestTable, Request));
        world.Advance(TimeSpan.FromHours(25));
        return (coded, playbook);
    }

    private static async Task ShouldReadTimedOut(RunReadAccessWorld world, Guid coded, Guid playbook)
    {
        var body = ResultOf(await world.GetToolAsync(world.Request(RunReadAccessWorld.ReaderOid), coded));
        body.GetProperty("outcome").GetString().Should().Be("timed_out");
        world.Request(RunReadAccessWorld.ReaderOid);
        var rest = (await world.Engine().GetRunStatusAsync(playbook, CancellationToken.None))!;
        rest.State.Should().Be(PlaybookRunState.Failed);
        rest.FailureCode.Should().Be(PlaybookRunReasonCodes.TimedOut);
    }

    private static Guid SeedIntake(
        RunReadAccessWorld world, PlaybookRunState state, (string Type, string Id)? regarding, string? code = null,
        int? source = (int)PlaybookRunTriggerSource.Intake)
    {
        var now = new DateTime(2026, 12, 10, 8, 50, 0, DateTimeKind.Utc);
        var row = new Entity(Store.RunEntity, Guid.NewGuid())
        {
            [Store.RunKindColumn] = new OptionSetValue((int)PlaybookRunKind.Coded),
            [Store.StatusColumn] = new OptionSetValue(Store.ToRunOption(state)),
            [Store.StartedOnColumn] = now,
            [Store.ModifiedOnColumn] = now,
            [Store.InputContextColumn] = RunInputContext.Serialize([RunReadAccessWorld.DocumentA], null, onBehalfOfScope: RunOnBehalfOfScope.Status),
        };
        if (regarding is { } r)
        {
            row[Store.RegardingEntityTypeColumn] = r.Type;
            row[Store.RegardingRecordIdColumn] = r.Id;
        }

        if (source is { } value)
        {
            row[Store.TriggerSourceColumn] = new OptionSetValue(value);
        }

        if (code is not null)
        {
            row[Store.ErrorCodeColumn] = code;
        }

        world.Rows.Seed(row);
        return row.Id;
    }

    /// <summary>A durable run row with texts on it that no run status may carry.</summary>
    private static void SeedJob(RunReadAccessWorld world, Guid id, ProcessingJobStatus status, string? code = null, int jobType = 7)
    {
        var row = new Entity(JobTable, id)
        {
            ["sprk_jobtype"] = new OptionSetValue(jobType),
            ["sprk_status"] = new OptionSetValue((int)status),
            ["sprk_completeddate"] = new DateTime(2026, 12, 10, 8, 55, 0, DateTimeKind.Utc),
            ["sprk_errormessage"] = Secret,
            ["sprk_stagestatus"] = "{\"hold\":{\"reason\":\"" + Secret + "\",\"approver\":\"" + Secret + "\"},\"attention\":\"" + Secret + "\"}",
            ["sprk_currentstage"] = Secret,
        };
        if (code is not null)
        {
            row["sprk_errorcode"] = code;
        }

        world.Rows.Seed(row);
    }

    private static JsonElement ResultOf(CallToolResult tool)
    {
        ReasonOf(tool).Should().BeNull();
        return tool.StructuredContent!.Value.GetProperty("result");
    }

    private static string? Text(JsonElement body, string name) =>
        body.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;

    private static string Serialized(CallToolResult result) => JsonSerializer.Serialize(result, ModelContextProtocol.McpJsonUtilities.DefaultOptions);

    private static string? ReasonOf(CallToolResult result) =>
        result.IsError == true ? result.StructuredContent!.Value.GetProperty("reasonCode").GetString() : null;
}
