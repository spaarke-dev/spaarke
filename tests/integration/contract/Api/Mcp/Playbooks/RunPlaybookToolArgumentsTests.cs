// CONTRACT — spaarke_run_playbook typed run arguments (spaarke-ai-platform-consolidation-r1 task 061; spec FR-24a, #3659; mcp-r2 agreement
// 2026-12-10, required change A). The real IPlaybookRunAi (DetachedPlaybookRunner) over task 007's real authorization stack
// (PlaybookRunWorld): a start whose parameters do not match the JPS playbook's declared arguments (its Start node's "arguments") is an
// isError result with reasonCode playbook.arguments.invalid and status 400, naming the argument and the expected type and never the value;
// nothing is created (no analysis, no run, no run row). The model-visible input schema and description are unchanged (no routing re-run).

using System.Text.Json;
using FluentAssertions;
using Microsoft.AspNetCore.Http;
using ModelContextProtocol.Protocol;
using Microsoft.Extensions.DependencyInjection;
using Moq;
using Sprk.Bff.Api.Api.Filters;
using Sprk.Bff.Api.Api.Mcp.LegalOperations.Playbooks;
using Sprk.Bff.Api.Services.Ai;
using Sprk.Bff.Api.Services.Ai.Nodes;
using Sprk.Bff.Api.Services.Ai.PublicContracts;
using Xunit;

namespace Sprk.Bff.Api.Tests.Api.Mcp.Playbooks;

public sealed class RunPlaybookToolArgumentsTests
{
    /// <summary>A value that must never reach a tool result, a log or a run row.</summary>
    private const string ValueSentinel = "VALUE-SENTINEL-061-7f3a";

    /// <summary>The Start node declaration the declared playbook carries (agreed with mcp-r2: the Start node's ConfigJson).</summary>
    private const string Declaration = """
        {"arguments":[
          {"name":"timeWindowHours","type":"integer","required":true},
          {"name":"focus","type":"text","maxLength":200},
          {"name":"currentGrade","type":"integer"}
        ]}
        """;

    private static JsonElement Body(CallToolResult result) => result.StructuredContent!.Value;

    private static string Text(CallToolResult result) => ((TextContentBlock)result.Content.Single()).Text;

    private static Guid DeclaredPlaybook(PlaybookRunWorld world)
    {
        var id = Guid.NewGuid();
        world.Host.PublicPlaybook(id);
        world.Host.NodesWithConfig(id, (ExecutorType.Start, Declaration), (ExecutorType.AiAnalysis, "{}"));
        return id;
    }

    // ---- mcp-r2 required change A: the ErrorOf case ---------------------------------------------------------------------------------

    [Theory(DisplayName = "061 ErrorOf: playbook.arguments.invalid is a 400 (not the default 403) that names the argument and the expected type, never the value")]
    [InlineData(RunArgumentProblem.WrongType, RunArgumentType.Integer, "must be an Integer")]
    [InlineData(RunArgumentProblem.Missing, RunArgumentType.Integer, "is required")]
    [InlineData(RunArgumentProblem.Undeclared, null, "is not one this JPS playbook takes")]
    [InlineData(RunArgumentProblem.TooLong, RunArgumentType.Text, "is too long")]
    [InlineData(RunArgumentProblem.Reserved, null, "set by the server")]
    public void ErrorOf_ArgumentsInvalid_Is400_NamesTheArgument(RunArgumentProblem problem, RunArgumentType? expected, string text)
    {
        var check = new RunArgumentValidation(false, "timeWindowHours", problem, expected, null);

        var error = RunPlaybookTool.ErrorOf(PlaybookRunAuthorization.ArgumentsInvalid(check));

        error.ReasonCode.Should().Be("playbook.arguments.invalid");
        error.Status.Should().Be(StatusCodes.Status400BadRequest);
        error.Message.Should().Contain("'timeWindowHours'").And.Contain(text).And.NotContain("\n");
    }

    [Fact(DisplayName = "061 ErrorOf: a long or multi-line argument name is cut to one line of 64 characters")]
    public void ErrorOf_ArgumentsInvalid_CutsTheName()
    {
        var name = new string('a', 100) + "\nsecond line";
        var error = RunPlaybookTool.ErrorOf(PlaybookRunAuthorization.ArgumentsInvalid(
            new RunArgumentValidation(false, name, RunArgumentProblem.Undeclared, null, null)));

        error.Message.Should().Contain("'" + new string('a', 64) + "'").And.NotContain("second line").And.NotContain("\n");
    }

    // ---- end to end: refused before anything is created ----------------------------------------------------------------------------

    [Theory(DisplayName = "061 start: a missing, wrongly typed or undeclared argument is isError playbook.arguments.invalid (400); no analysis, no run, no run row")]
    [InlineData("must be an Integer", "wrong")]
    [InlineData("is required", "missing")]
    [InlineData("is not one this JPS playbook takes", "undeclared")]
    public async Task Start_ArgumentMismatch_IsRefusedBeforeAnything(string expectedText, string scenario)
    {
        await using var world = await PlaybookRunWorld.StartAsync();
        var playbookId = DeclaredPlaybook(world);
        var documentId = world.Host.ReadableDocument();
        var parameters = scenario switch
        {
            // currentGrade is a global TEXT key (step 0 passes it) that this playbook narrows to an Integer (step 1b refuses it).
            "wrong" => new Dictionary<string, string> { ["timeWindowHours"] = "24", ["currentGrade"] = ValueSentinel },
            "missing" => new Dictionary<string, string> { ["focus"] = "indemnity" },
            _ => new Dictionary<string, string> { ["timeWindowHours"] = "24", ["matterDescription"] = ValueSentinel },
        };

        var refused = await world.RunToolAsync(world.CallerContext(), new
        {
            playbookId,
            documentIds = new[] { documentId },
            parameters,
            idempotencyKey = "args-" + scenario,
        });

        refused.IsError.Should().BeTrue();
        Body(refused).GetProperty("reasonCode").GetString().Should().Be(RunArgumentReasonCodes.Invalid);
        Body(refused).GetProperty("status").GetInt32().Should().Be(400);
        Text(refused).Should().Contain(expectedText);
        refused.StructuredContent!.Value.GetRawText().Should().NotContain(ValueSentinel);
        Text(refused).Should().NotContain(ValueSentinel);

        world.VerifyNothingStarted();
        world.Analyses.Verify(
            a => a.StartAsCallerAsync(It.IsAny<HttpContext?>(), It.IsAny<string?>(), It.IsAny<Guid>(), It.IsAny<Guid?>(), It.IsAny<CancellationToken>()),
            Times.Never(), "no analysis is created for a refused start");
        world.RunRecords.Verify(r => r.UpsertAsync(It.IsAny<Microsoft.Xrm.Sdk.Entity>(), It.IsAny<CancellationToken>()), Times.Never(), "no run row");
        world.Logs.Entries.Should().NotContain(e => e.Contains(ValueSentinel), "argument values are never logged (ADR-015)");
    }

    [Theory(DisplayName = "061 FR-24a negative: a caller-supplied 'on behalf of' is refused and nothing starts; it never becomes the run's identity")]
    [InlineData("onBehalfOf")]
    [InlineData("OnBehalfOfUserId")]
    [InlineData("userId")]
    public async Task Start_OnBehalfOfArgument_IsRefused(string name)
    {
        await using var world = await PlaybookRunWorld.StartAsync();
        var playbookId = DeclaredPlaybook(world);
        var documentId = world.Host.ReadableDocument();

        var refused = await world.RunToolAsync(world.CallerContext(), new
        {
            playbookId,
            documentIds = new[] { documentId },
            parameters = new Dictionary<string, string> { ["timeWindowHours"] = "24", [name] = Guid.NewGuid().ToString() },
            idempotencyKey = "obo-" + name,
        });

        refused.IsError.Should().BeTrue();
        // The global allow-list (step 0, unchanged) refuses it first: a server-owned or undeclared key (playbook.parameter-rejected).
        Body(refused).GetProperty("reasonCode").GetString().Should().Be(PlaybookAuthorizationFilter.ParameterRejectedErrorCode);
        world.VerifyNothingStarted();
    }

    // ---- accepted: typed arguments reach the run -------------------------------------------------------------------------------------

    [Fact(DisplayName = "061 start: matching arguments start the run; the engine gets the same parameters instance, and the request carries them typed (declaredBy start-node)")]
    public async Task Start_MatchingArguments_StartTyped()
    {
        await using var world = await PlaybookRunWorld.StartAsync();
        var playbookId = DeclaredPlaybook(world);
        var documentId = world.Host.ReadableDocument();

        var started = await world.RunToolAsync(world.CallerContext(), new
        {
            playbookId,
            documentIds = new[] { documentId },
            parameters = new Dictionary<string, string> { ["timeWindowHours"] = "24", ["focus"] = ValueSentinel },
            idempotencyKey = "typed-1",
        });

        started.IsError.Should().NotBe(true, started.StructuredContent?.ToString());
        var request = world.Calls.Single().Request;
        request.Parameters.Should().ContainKey("timeWindowHours").WhoseValue.Should().Be("24");
        request.Arguments.Should().NotBeNull();
        request.Arguments!.IsTyped.Should().BeTrue();
        request.Arguments.DeclaredBy.Should().Be(RunArgumentSources.StartNode);
        request.Arguments.Values["timeWindowHours"].Type.Should().Be(RunArgumentType.Integer);
        request.Arguments.Values["focus"].Type.Should().Be(RunArgumentType.Text);
        request.Arguments.StringMap.Should().BeSameAs(request.Parameters, "the engine substitutes exactly what was validated");
        request.RunUserId.Should().Be(world.Host.Probe.SystemUserId, "the run's identity is the caller, server-set");
    }

    [Fact(DisplayName = "061 back-compat: a playbook with no declaration keeps the global allow-list only (an undeclared key the policy allows still runs)")]
    public async Task Start_UndeclaredPlaybook_Unchanged()
    {
        await using var world = await PlaybookRunWorld.StartAsync();
        var (playbookId, documentId) = world.AllowedRun();

        var started = await world.RunToolAsync(world.CallerContext(), new
        {
            playbookId,
            documentIds = new[] { documentId },
            parameters = new Dictionary<string, string> { ["timeWindowHours"] = "24", ["focus"] = "x" },
            idempotencyKey = "undeclared-1",
        });

        started.IsError.Should().NotBe(true, started.StructuredContent?.ToString());
        var request = world.Calls.Single().Request;
        request.Arguments!.IsTyped.Should().BeFalse();
        request.Arguments.DeclaredBy.Should().Be(RunArgumentSources.None);
    }

    [Fact(DisplayName = "061 idempotency: two calls with the same idempotencyKey and the same arguments start one run (the fingerprint is unchanged)")]
    public async Task Start_SameKeySameArguments_StartsOneRun()
    {
        await using var world = await PlaybookRunWorld.StartAsync();
        var playbookId = DeclaredPlaybook(world);
        var documentId = world.Host.ReadableDocument();
        var arguments = new
        {
            playbookId,
            documentIds = new[] { documentId },
            parameters = new Dictionary<string, string> { ["timeWindowHours"] = "24" },
            idempotencyKey = "same-key-061",
        };

        var first = await world.RunToolAsync(world.CallerContext(), arguments);
        var second = await world.RunToolAsync(world.CallerContext(), arguments);

        first.IsError.Should().NotBe(true, first.StructuredContent?.ToString());
        second.IsError.Should().NotBe(true, second.StructuredContent?.ToString());
        Body(second).GetProperty("runId").GetString().Should().Be(Body(first).GetProperty("runId").GetString());
        world.Calls.Should().HaveCount(1);
    }

    [Fact(DisplayName = "061 idempotency (mcp-r2 Q3): the fingerprint is the pre-061 one over the raw parameters, so '07' and '7' under one key are refused, not replayed")]
    public void Fingerprint_IsOverTheRawParameters()
    {
        var playbook = Guid.NewGuid();
        var document = Guid.NewGuid();
        var seven = new RunPlaybookTool.RunInput(playbook, [document], new Dictionary<string, string> { ["n"] = "7" }, null, "k");
        var oh7 = new RunPlaybookTool.RunInput(playbook, [document], new Dictionary<string, string> { ["n"] = "07" }, null, "k");

        RunPlaybookTool.FingerprintOf(seven).Should().NotBe(RunPlaybookTool.FingerprintOf(oh7));
        RunPlaybookTool.FingerprintOf(seven).Should().Be(RunPlaybookTool.FingerprintOf(seven with { IdempotencyKey = "other" }));
    }

    // ---- never model-visible ----------------------------------------------------------------------------------------------------------

    [Fact(DisplayName = "061 ADR-015: argument values never appear in the start, get_playbook_run or get_playbook_run_results text or structured content, nor in a log")]
    public async Task ArgumentValues_NeverReachTheModel()
    {
        await using var world = await PlaybookRunWorld.StartAsync();
        var playbookId = DeclaredPlaybook(world);
        var documentId = world.Host.ReadableDocument();
        var http = world.CallerContext();

        var started = await world.RunToolAsync(http, new
        {
            playbookId,
            documentIds = new[] { documentId },
            parameters = new Dictionary<string, string> { ["timeWindowHours"] = "24", ["focus"] = ValueSentinel },
            idempotencyKey = "sentinel-061",
        });
        started.IsError.Should().NotBe(true, started.StructuredContent?.ToString());
        var runId = Guid.Parse(Body(started).GetProperty("runId").GetString()!);

        var status = await world.GetToolAsync(http, runId);
        var results = await world.ResultsToolAsync(http, runId);
        world.Gate.TrySetResult();

        foreach (var result in new[] { started, status, results })
        {
            var visible = string.Join("\n", result.Content.OfType<TextContentBlock>().Select(t => t.Text))
                          + (result.StructuredContent?.GetRawText() ?? string.Empty);
            visible.Should().NotContain(ValueSentinel);
        }

        world.Logs.Entries.Should().NotContain(e => e.Contains(ValueSentinel));
    }

    // ---- the model-visible surface is unchanged (no routing re-run) -------------------------------------------------------------------

    [Fact(DisplayName = "061 routing impact none: the description and the input schema are unchanged (1,003 of 1,024 characters; same five properties)")]
    public void Descriptor_IsUnchanged()
    {
        RunPlaybookTool.Description.Length.Should().Be(1003);
        var tool = new RunPlaybookTool().Create(new ServiceCollection().BuildServiceProvider()).ProtocolTool;
        tool.InputSchema.GetProperty("properties").EnumerateObject().Select(p => p.Name)
            .Should().Equal("playbookId", "documentIds", "parameters", "instructions", "idempotencyKey");
        tool.InputSchema.GetProperty("properties").GetProperty("parameters").GetProperty("additionalProperties")
            .GetProperty("type").GetString().Should().Be("string");
    }
}
