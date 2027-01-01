// REGRESSION - issue #3615: spaarke_get_playbook_run (and the run status read) gave a failed run no failure category, so Copilot could not tell
// a configuration fault (a retry always fails) from a transient one and suggested a retry for both.
//
// FIX: a failed run carries one word of a closed set (configuration, transient, access, input, unknown), derived from the failing node's
// NodeErrorCodes value (carried on the run row's sprk_errorcode as "playbook_node_failed:CODE": the node row has no code column, and no
// Dataverse column was added). The MCP tool returns it in structuredContent and its one text line says to retry only for transient. The
// REST run status gains the same word as a purely additive field, absent unless the run failed.
//
// WHAT RUNS: the REAL PlaybookOrchestrationService and PlaybookRunRecordStore over an in-memory Dataverse row store (REST read, in memory and
// after a restart); the REAL DetachedPlaybookRunner and tool in PlaybookRunWorld over a scripted engine (MCP read).
// KEEP path: regression (ADR-038): one file per past production bug.

using System.Text.Json;
using FluentAssertions;
using ModelContextProtocol.Protocol;
using Sprk.Bff.Api.Api.Mcp.LegalOperations.Playbooks;
using Sprk.Bff.Api.Services.Ai;
using Sprk.Bff.Api.Services.Ai.PublicContracts;
using Sprk.Bff.Api.Services.Intake;
using Sprk.Bff.Api.Tests.Api.Mcp.Playbooks;
using Xunit;

namespace Sprk.Bff.Api.Tests.Integration.Regression;

public sealed class Issue3615_PlaybookRunFailureCategoryTests
{
    private const string RawErrorSecret = "SECRET-RAW-ERROR-TEXT-3615 for client Contoso";

    // ---- the map ---------------------------------------------------------------------------------------------------------------

    [Theory(DisplayName = "3615 map: each node, run-record and run reason code reads as its one category; an unknown or empty code reads unknown")]
    [InlineData(NodeErrorCodes.InvalidConfiguration, PlaybookFailureCategories.Configuration)]
    [InlineData(NodeErrorCodes.ValidationFailed, PlaybookFailureCategories.Configuration)]
    [InlineData(NodeErrorCodes.MissingTool, PlaybookFailureCategories.Configuration)]
    [InlineData(NodeErrorCodes.ToolHandlerNotFound, PlaybookFailureCategories.Configuration)]
    [InlineData(NodeErrorCodes.ConditionError, PlaybookFailureCategories.Configuration)]
    [InlineData(NodeErrorCodes.TemplateError, PlaybookFailureCategories.Configuration)]
    [InlineData(NodeErrorCodes.AgentFeatureDisabled, PlaybookFailureCategories.Configuration)]
    [InlineData("ai.playbook.orchestration.disabled", PlaybookFailureCategories.Configuration)]
    [InlineData("playbook_has_no_nodes", PlaybookFailureCategories.Configuration)]
    [InlineData(PlaybookFailureCategories.RemovedStepCode, PlaybookFailureCategories.Configuration)]
    [InlineData("legacy_requires_http_context", PlaybookFailureCategories.Configuration)]
    [InlineData(PlaybookRunReasonCodes.Unavailable, PlaybookFailureCategories.Configuration)]
    [InlineData(NodeErrorCodes.Timeout, PlaybookFailureCategories.Transient)]
    [InlineData(NodeErrorCodes.Cancelled, PlaybookFailureCategories.Transient)]
    [InlineData(NodeErrorCodes.AgentConcurrencyExceeded, PlaybookFailureCategories.Transient)]
    [InlineData(PlaybookRunReasonCodes.HostStopping, PlaybookFailureCategories.Transient)]
    [InlineData(PlaybookRunReasonCodes.NotAccepted, PlaybookFailureCategories.Transient)]
    [InlineData(PlaybookRunReasonCodes.RunLimit, PlaybookFailureCategories.Transient)]
    [InlineData(PlaybookRunReasonCodes.AuthUnavailable, PlaybookFailureCategories.Access)]
    [InlineData(PlaybookRunReasonCodes.AuthExpired, PlaybookFailureCategories.Access)]
    [InlineData(NodeErrorCodes.QueryNoRunUser, PlaybookFailureCategories.Access)]          // #4179
    [InlineData(NodeErrorCodes.QueryNoReadAccess, PlaybookFailureCategories.Access)]
    [InlineData(NodeErrorCodes.QueryIdentityRefused, PlaybookFailureCategories.Access)]
    [InlineData(NodeErrorCodes.MembershipNoRunUser, PlaybookFailureCategories.Access)]
    [InlineData("playbook_node_failed:query_dataverse.no_read_access", PlaybookFailureCategories.Access)]
    [InlineData("query_dataverse.query_failed", PlaybookFailureCategories.Unknown)]
    [InlineData("EVIDENCE_REQUIRED", PlaybookFailureCategories.Input)]
    [InlineData(ToolErrorCodes.RateLimitExceeded, PlaybookFailureCategories.Transient)]
    [InlineData(ToolErrorCodes.DependencyUnavailable, PlaybookFailureCategories.Transient)]
    [InlineData(ToolErrorCodes.InvalidContent, PlaybookFailureCategories.Input)]
    [InlineData(ToolErrorCodes.InvalidConfiguration, PlaybookFailureCategories.Configuration)]
    [InlineData(ToolErrorCodes.ValidationFailed, PlaybookFailureCategories.Configuration)]
    [InlineData(IntakeRunCodes.HarnessDisabled, PlaybookFailureCategories.Configuration)]
    [InlineData(IntakeRunCodes.AiDisabled, PlaybookFailureCategories.Configuration)]
    [InlineData(IntakeRunCodes.HarnessContract, PlaybookFailureCategories.Configuration)]
    [InlineData(IntakeRunCodes.Exhausted, PlaybookFailureCategories.Transient)]
    [InlineData(IntakeRunCodes.ProcessingFailed, PlaybookFailureCategories.Transient)]
    [InlineData(IntakeRunCodes.EnqueueFailed, PlaybookFailureCategories.Transient)]
    [InlineData(IntakeRunCodes.TriageTriggerNotQueued, PlaybookFailureCategories.Transient)]
    [InlineData(IntakeRunCodes.ApprovalTriggerNotQueued, PlaybookFailureCategories.Transient)]
    [InlineData(IntakeRunCodes.ContentInvalid, PlaybookFailureCategories.Input)]
    [InlineData(IntakeRunCodes.NotAnIntakeRequest, PlaybookFailureCategories.Input)]
    [InlineData(NodeErrorCodes.ModelError, PlaybookFailureCategories.Unknown)]
    [InlineData(ToolErrorCodes.InternalError, PlaybookFailureCategories.Unknown)]
    [InlineData(PlaybookRunReasonCodes.TimeLimit, PlaybookFailureCategories.Unknown)]
    [InlineData("playbook_node_failed:MODEL_ERROR", PlaybookFailureCategories.Unknown)]
    [InlineData(NodeErrorCodes.DependencyFailed, PlaybookFailureCategories.Unknown)]
    [InlineData("playbook_node_failed", PlaybookFailureCategories.Unknown)]
    [InlineData("playbook_run_exception", PlaybookFailureCategories.Unknown)]
    [InlineData(PlaybookFailureCategories.DocumentUnreadableCode, PlaybookFailureCategories.Input)]          // #5051
    [InlineData(PlaybookFailureCategories.DocumentReadFailedCode, PlaybookFailureCategories.Unknown)]
    [InlineData("legacy_run_error", PlaybookFailureCategories.Unknown)]
    [InlineData(PlaybookRunReasonCodes.Failed, PlaybookFailureCategories.Unknown)]
    [InlineData("SOME_FUTURE_CODE", PlaybookFailureCategories.Unknown)]
    [InlineData("", PlaybookFailureCategories.Unknown)]
    [InlineData(null, PlaybookFailureCategories.Unknown)]
    [InlineData("playbook_node_failed:INVALID_NODE_CONFIGURATION", PlaybookFailureCategories.Configuration)]
    [InlineData("playbook_node_failed:TIMEOUT", PlaybookFailureCategories.Transient)]
    [InlineData("playbook_node_failed:SOME_FUTURE_CODE", PlaybookFailureCategories.Unknown)]
    public void FromCode_MapsEachCodeToOneCategoryOfTheClosedSet(string? code, string expected)
    {
        PlaybookFailureCategories.FromCode(code).Should().Be(expected);
        PlaybookFailureCategories.All.Should().Contain(PlaybookFailureCategories.FromCode(code));
    }

    [Theory(DisplayName = "3615 map: only a plain code rides on the run row after playbook_node_failed; free text, spaces and long strings are dropped")]
    [InlineData("INVALID_NODE_CONFIGURATION", "playbook_node_failed:INVALID_NODE_CONFIGURATION")]
    [InlineData("tool.error-code_1", "playbook_node_failed:tool.error-code_1")]
    [InlineData(null, "playbook_node_failed")]
    [InlineData("", "playbook_node_failed")]
    [InlineData("the model said: contoso payroll", "playbook_node_failed")]
    [InlineData("a:b", "playbook_node_failed")]
    public void NodeFailedCode_KeepsOnlyAPlainCode(string? nodeCode, string expected) =>
        PlaybookFailureCategories.NodeFailedCode(nodeCode).Should().Be(expected);

    [Fact(DisplayName = "3615 map: a node code over 64 characters is dropped")]
    public void NodeFailedCode_DropsAnOverlongCode() =>
        PlaybookFailureCategories.NodeFailedCode(new string('A', 65)).Should().Be("playbook_node_failed");

    // ---- MCP: the tool's text and structuredContent ------------------------------------------------------------------------------

    private static readonly DateTimeOffset Start = new(2026, 12, 6, 9, 0, 0, TimeSpan.Zero);

    private static PlaybookRunView Failed(string? category, string? reason = PlaybookRunReasonCodes.Failed) =>
        new(Guid.NewGuid(), Guid.NewGuid(), PlaybookRunPhase.Failed, null, 1, 1, 0, reason, Start, Start.AddMinutes(1), FromDurableRecord: false, FailureCategory: category);

    private static string Text(CallToolResult result) => ((TextContentBlock)result.Content.Single()).Text;

    [Theory(DisplayName = "3615 tool: a failed run's structuredContent names its category; the text offers a retry for transient only")]
    [InlineData(PlaybookFailureCategories.Transient, true)]
    [InlineData(PlaybookFailureCategories.Configuration, false)]
    [InlineData(PlaybookFailureCategories.Access, false)]
    [InlineData(PlaybookFailureCategories.Input, false)]
    [InlineData(PlaybookFailureCategories.Unknown, false)]
    public void StatusResult_FailedRun_CarriesTheCategoryAndSuggestsARetryForTransientOnly(string category, bool suggestsRetry)
    {
        var result = GetPlaybookRunTool.StatusResult(Failed(category), Start.AddMinutes(2));

        var body = result.StructuredContent!.Value;
        body.GetProperty("status").GetString().Should().Be("failed");
        body.GetProperty("result").GetProperty("failureCategory").GetString().Should().Be(category);
        Text(result).Should().Contain($"category: {category}");
        if (suggestsRetry)
        {
            Text(result).Should().Contain("starting it again may work");
        }
        else
        {
            Text(result).Should().NotContain("again may work").And.NotContain("start it again").And.Contain("Do not");
        }
    }

    [Fact(DisplayName = "3615 tool: a configuration fault's text says an administrator must fix the playbook and does not suggest a retry")]
    public void StatusResult_ConfigurationFault_SaysAnAdministratorMustFixIt()
    {
        var text = Text(GetPlaybookRunTool.StatusResult(Failed(PlaybookFailureCategories.Configuration), Start.AddMinutes(2)));

        text.Should().Contain("administrator must fix the playbook").And.Contain("Do not retry");
        text.ToLowerInvariant().Should().NotContain("try again").And.NotContain("start it again").And.NotContain("may work");
    }

    [Fact(DisplayName = "3615 tool: a failed run with no recorded category, and runs that did not fail, carry no failureCategory and the old text")]
    public void StatusResult_NoCategory_IsUnchanged()
    {
        var failed = GetPlaybookRunTool.StatusResult(Failed(null), Start.AddMinutes(2));
        var completed = GetPlaybookRunTool.StatusResult(Failed(null) with { Phase = PlaybookRunPhase.Completed }, Start.AddMinutes(2));
        var cancelled = GetPlaybookRunTool.StatusResult(
            Failed(PlaybookFailureCategories.Transient) with { Phase = PlaybookRunPhase.Cancelled }, Start.AddMinutes(2));

        Text(failed).Should().Contain("The run failed. Nodes:");
        foreach (var result in new[] { failed, completed, cancelled })
        {
            result.StructuredContent!.Value.GetProperty("result").TryGetProperty("failureCategory", out _).Should().BeFalse();
        }
    }

    [Fact(DisplayName = "3615 tool: a category outside the closed set (free text from elsewhere) is reported as unknown, never echoed")]
    public void StatusResult_ForeignCategory_IsUnknownNotEchoed()
    {
        var result = GetPlaybookRunTool.StatusResult(Failed(RawErrorSecret), Start.AddMinutes(2));

        result.StructuredContent!.Value.GetProperty("result").GetProperty("failureCategory").GetString().Should().Be("unknown");
        JsonSerializer.Serialize(result).Should().NotContain("SECRET-RAW-ERROR-TEXT").And.NotContain("Contoso");
    }

    [Fact(DisplayName = "3615 tool: the descriptor still fits (description at most 1,024 characters) and names the retry rule")]
    public void Description_FitsAndNamesTheRetryRule()
    {
        GetPlaybookRunTool.Description.Length.Should().BeLessThanOrEqualTo(1_024);
        GetPlaybookRunTool.Description.Should().Contain("failureCategory").And.Contain("only for transient").And.Contain("administrator must fix the playbook");
    }

    // ---- MCP end to end: a detached run whose node fails ---------------------------------------------------------------------------

    [Theory(DisplayName = "3615 detached run: a failed node reads failed with its category through the status tool, with no raw error text anywhere")]
    [InlineData(NodeErrorCodes.InvalidConfiguration, PlaybookFailureCategories.Configuration, false)]
    [InlineData(NodeErrorCodes.Timeout, PlaybookFailureCategories.Transient, true)]
    public async Task DetachedRun_FailedNode_ReadsItsCategoryThroughTheTool(string nodeCode, string category, bool suggestsRetry)
    {
        await using var world = await PlaybookRunWorld.StartAsync();
        var (playbookId, documentId) = world.AllowedRun();
        var runKey = Guid.NewGuid();
        var nodeId = Guid.NewGuid();
        world.Script = (request, _) => new[]
        {
            PlaybookStreamEvent.RunStarted(runKey, request.PlaybookId, 1),
            PlaybookStreamEvent.NodeFailed(runKey, request.PlaybookId, nodeId, "Extract", RawErrorSecret),
            PlaybookStreamEvent.RunFailed(
                runKey, request.PlaybookId, $"Node 'Extract' failed: {RawErrorSecret}",
                new PlaybookRunMetrics { TotalNodes = 1, FailedNodes = 1 },
                failureCode: PlaybookFailureCategories.NodeFailedCode(nodeCode)),
        }.ToAsyncEnumerable();

        var started = await world.Runs.StartAsCallerAsync(world.CallerContext(), playbookId, [documentId], null, null, CancellationToken.None);
        await world.ReadFinishedAsync(started.Run!.RunId);
        var result = await world.GetToolAsync(world.CallerContext(), started.Run!.RunId);

        result.IsError.Should().NotBe(true);
        var body = result.StructuredContent!.Value;
        body.GetProperty("status").GetString().Should().Be("failed");
        body.GetProperty("result").GetProperty("outcome").GetString().Should().Be("failed");
        body.GetProperty("result").GetProperty("reasonCode").GetString().Should().Be(PlaybookRunReasonCodes.Failed);
        body.GetProperty("result").GetProperty("failureCategory").GetString().Should().Be(category);
        (Text(result).Contains("starting it again may work", StringComparison.Ordinal)).Should().Be(suggestsRetry);
        JsonSerializer.Serialize(result).Should().NotContain("SECRET-RAW-ERROR-TEXT").And.NotContain("Contoso");
        string.Join("\n", world.Logs.Entries).Should().NotContain("SECRET-RAW-ERROR-TEXT");
    }

    // ---- REST: the run status, in memory and after a restart -------------------------------------------------------------------------

    [Fact(DisplayName = "3615 REST: a failed node's category is on the run status in memory and after a restart; the stored code is the node's own")]
    public async Task RestStatus_FailedNode_CarriesTheCategoryInMemoryAndAfterARestart()
    {
        var harness = new PlaybookRunReadHarness();
        var original = harness.NewService();
        var runId = await harness.RunOneNodeAsync(
            (id, variable) => NodeOutput.Error(id, variable, RawErrorSecret, NodeErrorCodes.InvalidConfiguration), original);

        var inMemory = PlaybookRunReadHarness.Body((await original.GetRunStatusAsync(runId, CancellationToken.None))!);
        var restarted = PlaybookRunReadHarness.Body((await harness.NewService().GetRunStatusAsync(runId, CancellationToken.None))!);

        harness.Dataverse.Row("sprk_playbookrun", runId).GetAttributeValue<string>("sprk_errorcode")
            .Should().Be("playbook_node_failed:INVALID_NODE_CONFIGURATION");
        foreach (var body in new[] { inMemory, restarted })
        {
            body.GetProperty("state").GetInt32().Should().Be((int)PlaybookRunState.Failed);
            body.GetProperty("failureCategory").GetString().Should().Be("configuration");
            body.TryGetProperty("failureCode", out _).Should().BeFalse("the code is never part of a response body");
        }
    }

    [Fact(DisplayName = "3615 REST additive: the failed status body is the old body plus failureCategory; a completed run's body has no failureCategory")]
    public async Task RestStatus_IsPurelyAdditive()
    {
        var harness = new PlaybookRunReadHarness();
        var service = harness.NewService();
        var failedId = await harness.RunOneNodeAsync((id, variable) => NodeOutput.Error(id, variable, "x", NodeErrorCodes.Timeout), service);
        var completedId = await harness.RunOneNodeAsync(
            (id, variable) => NodeOutput.Ok(id, variable, data: null, confidence: 0.5, metrics: NodeExecutionMetrics.Timed(DateTimeOffset.UtcNow, DateTimeOffset.UtcNow)), service);

        var failed = PlaybookRunReadHarness.Body((await service.GetRunStatusAsync(failedId, CancellationToken.None))!);
        var completed = PlaybookRunReadHarness.Body((await service.GetRunStatusAsync(completedId, CancellationToken.None))!);

        completed.TryGetProperty("failureCategory", out _).Should().BeFalse("absent unless the run failed: a completed run's body is the old body");
        failed.EnumerateObject().Select(p => p.Name).Where(n => n != "failureCategory")
            .Should().BeEquivalentTo(completed.EnumerateObject().Select(p => p.Name), "every old field is still there, nothing is renamed or dropped");
        failed.GetProperty("failureCategory").GetString().Should().Be("transient");
    }
}
