// CONTRACT — spaarke_get_matter_summary on POST /mcp/legal-operations (spaarkeai-mcp-bff-api-r2 task 032a, the read half; spec FR-10, NFR-05, NFR-07;
// ADR-013, ADR-015, ADR-028 A10). KEEP path: endpoint-contract.
//
// WHAT RUNS: the REAL BFF host (Program, through McpProgramHostFactory: production AddMcpModule, the A10 route filter, the per-tool policy) with
// the PRODUCTION tool and the PRODUCTION RecordTopicReader (the read, the envelope parse, the freshness rule) behind IInsightsAi, over
// module-boundary doubles only (MatterSummaryWorld): the caller's Dataverse (IDataverseUserClient), the caller's rights probe, the registry TTL
// source and the clock. NOT HERE: the reader's own states and rights questions (RecordTopicReaderTests), the envelope parse (RecordTopicParseTests),
// the MCP protocol suite (the mcp-conformance CI job), the detached run itself (DetachedBindingRunTests). Task 032c: the start branch over a
// scripted IPlaybookRunAi (MatterSummaryWorld.ScriptedRuns), NFR-06 (idempotencyKey, the reversible-write hints) and the replay.

using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using FluentAssertions;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging.Abstractions;
using Spaarke.Dataverse;
using Sprk.Bff.Api.Infrastructure.Dataverse;
using Sprk.Bff.Api.Api.Mcp.LegalOperations.MatterSummary;
using Sprk.Bff.Api.Services.Ai.PublicContracts;
using Sprk.Bff.Api.Tests.Api.Mcp.Portfolio;
using Xunit;

namespace Sprk.Bff.Api.Tests.Api.Mcp.MatterSummary;

public sealed class GetMatterSummaryToolTests : IClassFixture<MatterSummaryProgramHostFactory>
{
    private static readonly Guid Oid = Guid.Parse("0320aaaa-0000-4000-8000-000000000032");

    private readonly MatterSummaryProgramHostFactory _factory;

    public GetMatterSummaryToolTests(MatterSummaryProgramHostFactory factory) => _factory = factory;

    private MatterSummaryWorld World => _factory.World;

    /// <summary>Calls the tool; a call that names no <c>idempotencyKey</c> gets a fresh one (NFR-06: every call carries one).</summary>
    private Task<JsonElement> CallAsync(object? arguments, HttpClient client)
    {
        var withKey = JsonSerializer.SerializeToNode(arguments) as JsonObject;
        if (withKey is not null && !withKey.ContainsKey(GetMatterSummaryTool.IdempotencyKeyArgument))
        {
            withKey[GetMatterSummaryTool.IdempotencyKeyArgument] = Guid.NewGuid().ToString();
        }

        return McpCall.CallAsync(client, GetMatterSummaryTool.ToolName, withKey ?? arguments, McpProgramHostFactory.MintToken(Oid));
    }

    private static string Text(JsonElement result) =>
        result.GetProperty("content").EnumerateArray().Single().GetProperty("text").GetString()!;

    /// <summary>The result as bytes with the per-request correlation id blanked (the one thing two requests differ in).</summary>
    private static string WithoutCorrelation(JsonElement result) =>
        Regex.Replace(result.GetRawText(), "\"correlationId\":\"[^\"]*\"", "\"correlationId\":\"-\"");

    // ---- tools/list -------------------------------------------------------------------------------------------------------------------

    [Fact]
    public async Task ToolsList_GetMatterSummary_IsAModelVisibleReversibleWrite_WithNoWidget_AndAClosedSchemaRequiringMatterIdAndKey()
    {
        using var client = _factory.CreateClient();

        var tools = await McpCall.ListToolsAsync(client, McpProgramHostFactory.MintToken(Oid));

        var tool = tools[GetMatterSummaryTool.ToolName];
        tool.GetProperty("title").GetString().Should().Be("Summarise a matter (Spaarke AI summary)");
        var description = tool.GetProperty("description").GetString()!;
        description.Length.Should().BeLessThanOrEqualTo(1024);
        description.Should().Contain("Use for:").And.Contain("Not for:").And.Contain("summarising one Spaarke matter").And.Contain("matter's AI summary");
        description.Should().Contain("spaarke_get_matter_finance", "it says where finance goes, and it is not finance or health");
        var annotations = tool.GetProperty("annotations");

        // 032c (NFR-06): a call can start the run that writes the summary, so readOnlyHint is false; it is a reversible write, named in
        // McpToolAuthorization.ModelCallableWrites, idempotent and not destructive, with a required idempotencyKey.
        annotations.GetProperty("readOnlyHint").GetBoolean().Should().BeFalse();
        annotations.GetProperty("destructiveHint").GetBoolean().Should().BeFalse();
        annotations.GetProperty("idempotentHint").GetBoolean().Should().BeTrue();
        Sprk.Bff.Api.Api.Mcp.McpToolAuthorization.ModelCallableWrites.Should().Contain(GetMatterSummaryTool.ToolName);
        (tool.TryGetProperty("_meta", out var meta) && meta.TryGetProperty("ui", out _)).Should().BeFalse("no widget: model-visible by default");

        var schema = tool.GetProperty("inputSchema");
        schema.GetProperty("additionalProperties").GetBoolean().Should().BeFalse();
        schema.GetProperty("properties").EnumerateObject().Select(p => p.Name).Should().Equal("matterId", "idempotencyKey");
        schema.GetProperty("properties").GetProperty("idempotencyKey").GetProperty("type").GetString().Should().Be("string");
        schema.GetProperty("required").EnumerateArray().Select(r => r.GetString()).Should().Equal("matterId", "idempotencyKey");
    }

    // ---- fresh: the summary, no start -------------------------------------------------------------------------------------------------

    [Fact]
    public async Task Fresh_ReturnsSummaryTldrAndDate_AsTheCaller_AndNeverAsksForRightsOrStartsAnything()
    {
        using var client = _factory.CreateClient();
        var matterId = Guid.NewGuid();
        World.Dataverse.Matter(matterId, MatterSummaryWorld.Envelope(MatterSummaryWorld.Now.AddMinutes(-10), "The matter is on track.", "Settled in principle", "Hearing in March"));

        var result = await CallAsync(new { matterId }, client);

        result.TryGetProperty("isError", out var isError).Should().BeFalse("a success result carries no isError (got " + isError + ")");
        var body = result.GetProperty("structuredContent");
        body.GetProperty("summary").GetString().Should().Be("The matter is on track.");
        body.GetProperty("tldr").EnumerateArray().Select(t => t.GetString()).Should().Equal("Settled in principle", "Hearing in March");
        body.GetProperty("generatedOn").GetString().Should().Be("2026-11-30T11:50:00Z");
        body.EnumerateObject().Select(p => p.Name).Should().BeEquivalentTo(["summary", "tldr", "generatedOn"], "fresh is exactly { summary, tldr, generatedOn }");
        Text(result).Should().Contain("generated 2026-11-30").And.Contain("- Settled in principle").And.Contain("The matter is on track.");

        World.Probe.Questions.Should().NotContain(q => q.RecordId == matterId, "a fresh summary starts nothing, so Write is never asked");
        World.Dataverse.Paths.Should().OnlyContain(
            p => p.StartsWith("EntityDefinitions", StringComparison.Ordinal) || p.StartsWith("sprk_aitopicregistries?", StringComparison.Ordinal) || p.StartsWith("sprk_matters(", StringComparison.Ordinal),
            "only reads, all through the caller's own Dataverse client");
    }

    // ---- unreadable and missing: one answer -------------------------------------------------------------------------------------------

    [Fact]
    public async Task UnreadableAndMissingMatters_AreByteIdenticalNotFound_AndNeverReachTheRightsQuestion()
    {
        using var client = _factory.CreateClient();
        var forbidden = Guid.NewGuid();
        var refusedAs404 = Guid.NewGuid();
        var missing = Guid.NewGuid(); // never scripted: the scripted client answers 404
        World.Dataverse.MatterAnswers(forbidden, 403);
        World.Dataverse.MatterAnswers(refusedAs404, 404);

        var a = await CallAsync(new { matterId = forbidden }, client);
        var b = await CallAsync(new { matterId = refusedAs404 }, client);
        var c = await CallAsync(new { matterId = missing }, client);

        a.GetProperty("isError").GetBoolean().Should().BeTrue();
        a.GetProperty("structuredContent").GetProperty("reasonCode").GetString().Should().Be("matter-summary.not_found");
        a.GetProperty("structuredContent").GetProperty("status").GetInt32().Should().Be(404);
        WithoutCorrelation(b).Should().Be(WithoutCorrelation(a), "a refused read and a missing matter are one answer (no existence oracle)");
        WithoutCorrelation(c).Should().Be(WithoutCorrelation(a));
        a.GetRawText().Should().NotContain(forbidden.ToString()).And.NotContain("SECRET", "ADR-015: no id and no Dataverse text");
        World.Probe.Questions.Should().NotContain(q => q.RecordId == forbidden || q.RecordId == refusedAs404 || q.RecordId == missing);
    }

    [Fact]
    public async Task NotGuidAndEmptyGuid_AreRefusedWithoutAReadOrAreTheSameNotFound()
    {
        using var client = _factory.CreateClient();
        var before = World.Dataverse.Paths.Count;

        var notGuid = await CallAsync(new { matterId = "not-a-guid" }, client);
        var empty = await CallAsync(new { matterId = Guid.Empty }, client);
        var unknownArgument = await CallAsync(new { matterId = Guid.NewGuid(), extra = 1 }, client);

        notGuid.GetProperty("isError").GetBoolean().Should().BeTrue();
        notGuid.GetProperty("structuredContent").GetProperty("reasonCode").GetString().Should().Be("invalid_id");
        World.Dataverse.Paths.Count.Should().Be(before, "a value that is not a GUID reads nothing");
        empty.GetProperty("structuredContent").GetProperty("reasonCode").GetString().Should().Be("matter-summary.not_found");
        unknownArgument.GetProperty("structuredContent").GetProperty("reasonCode").GetString().Should().Be("mcp.invalid_argument");
    }

    // ---- no caller --------------------------------------------------------------------------------------------------------------------

    [Fact]
    public async Task NoCaller_IsUserContextRequired_AndReadsNothing()
    {
        var matterId = Guid.NewGuid();
        var before = World.Dataverse.Paths.Count;
        var args = new Dictionary<string, JsonElement>
        {
            ["matterId"] = JsonSerializer.SerializeToElement(matterId.ToString()),
            ["idempotencyKey"] = JsonSerializer.SerializeToElement("key-1"),
        };
        var cache = new Sprk.Bff.Api.Tests.Infrastructure.Cache.InMemoryTenantCache();

        var noContext = await GetMatterSummaryTool.RunAsync(args, null, cache, World.Insights, World.Runs, NullLogger.Instance, CancellationToken.None);
        var unauthenticated = await GetMatterSummaryTool.RunAsync(
            args, new DefaultHttpContext(), cache, World.Insights, World.Runs, NullLogger.Instance, CancellationToken.None);
        World.Runs.StartsOf(matterId).Should().Be(0, "no caller, no run");

        foreach (var run in new[] { noContext, unauthenticated })
        {
            run.Result.IsError.Should().BeTrue();
            run.Result.StructuredContent!.Value.GetProperty("reasonCode").GetString().Should().Be(DataverseUserClientErrorCodes.UserContextRequired);
            run.Outcome.Should().Be(DataverseUserClientErrorCodes.UserContextRequired);
        }

        World.Dataverse.Paths.Count.Should().Be(before, "no caller, no read, and no app-only fallback");
    }

    // ---- legacy and malformed values --------------------------------------------------------------------------------------------------

    [Fact]
    public async Task PlainTextLegacyValue_IsReturnedAsText_Stale_WithNoDate()
    {
        using var client = _factory.CreateClient();
        var matterId = Guid.NewGuid();
        World.Dataverse.Matter(matterId, "A plain legacy summary written before the envelope existed.");
        World.Probe.Grant(matterId, AccessRights.Read | AccessRights.Write);

        var result = await CallAsync(new { matterId }, client);

        result.TryGetProperty("isError", out _).Should().BeFalse();
        var body = result.GetProperty("structuredContent");
        body.GetProperty("summary").GetString().Should().Be("A plain legacy summary written before the envelope existed.");
        body.GetProperty("stale").GetBoolean().Should().BeTrue();
        body.TryGetProperty("generatedOn", out _).Should().BeFalse("a plain-text value has no date");
        body.GetProperty("tldr").GetArrayLength().Should().Be(0);
        Text(result).Should().Contain("A plain legacy summary").And.Contain("date is unknown");
    }

    [Fact]
    public async Task MalformedJson_IsReturnedAsText_NotAsAnError()
    {
        using var client = _factory.CreateClient();
        var matterId = Guid.NewGuid();
        const string broken = "{\"schemaVersion\":\"1.0\",\"payload\":{\"summary\":\"cut off here";
        World.Dataverse.Matter(matterId, broken);

        var result = await CallAsync(new { matterId }, client);

        result.TryGetProperty("isError", out _).Should().BeFalse("malformed JSON is text, never a failure");
        var body = result.GetProperty("structuredContent");
        body.GetProperty("summary").GetString().Should().Be(broken);
        body.GetProperty("stale").GetBoolean().Should().BeTrue();
        body.TryGetProperty("generatedOn", out _).Should().BeFalse();
    }

    [Fact]
    public async Task LongSummary_IsCappedAt2000Characters_InStructuredContentAndText()
    {
        using var client = _factory.CreateClient();
        var inEnvelope = Guid.NewGuid();
        var asText = Guid.NewGuid();
        World.Dataverse.Matter(inEnvelope, MatterSummaryWorld.Envelope(MatterSummaryWorld.Now.AddMinutes(-1), new string('e', 5000), new string('t', 900)));
        World.Dataverse.Matter(asText, new string('p', 5000));

        var envelope = await CallAsync(new { matterId = inEnvelope }, client);
        var plain = await CallAsync(new { matterId = asText }, client);

        envelope.GetProperty("structuredContent").GetProperty("summary").GetString()!.Length.Should().BeLessThanOrEqualTo(2000);
        envelope.GetProperty("structuredContent").GetProperty("tldr")[0].GetString()!.Length.Should().BeLessThanOrEqualTo(500);
        plain.GetProperty("structuredContent").GetProperty("summary").GetString()!.Length.Should().BeLessThanOrEqualTo(2000);
        Text(envelope).Length.Should().BeLessThan(4000);
        Text(plain).Length.Should().BeLessThan(2200);
    }

    // ---- stale, missing, and Write ----------------------------------------------------------------------------------------------------

    [Fact(DisplayName = "032c stale with Write: the stale summary flagged stale, plus a started run (runId, running, consoleLink); one start of the matter-summary Binding")]
    public async Task Stale_WithWrite_StartsTheRun_AndReturnsTheStaleSummaryAlongside()
    {
        using var client = _factory.CreateClient();
        var matterId = Guid.NewGuid();
        World.Dataverse.Matter(matterId, MatterSummaryWorld.Envelope(MatterSummaryWorld.Now.AddHours(-2), "Older summary", "Old point"));
        World.Probe.Grant(matterId, AccessRights.Read | AccessRights.Write);

        var result = await CallAsync(new { matterId }, client);

        result.TryGetProperty("isError", out _).Should().BeFalse();
        var body = result.GetProperty("structuredContent");
        body.GetProperty("summary").GetString().Should().Be("Older summary");
        body.GetProperty("tldr")[0].GetString().Should().Be("Old point");
        body.GetProperty("generatedOn").GetString().Should().Be("2026-11-30T10:00:00Z");
        body.GetProperty("stale").GetBoolean().Should().BeTrue();
        body.GetProperty("status").GetString().Should().Be("running");
        body.GetProperty("consoleLink").GetString().Should().Be(MatterSummaryWorld.ScriptedRuns.ConsoleLink);
        Guid.TryParse(body.GetProperty("runId").GetString(), out _).Should().BeTrue();
        body.TryGetProperty("reason", out _).Should().BeFalse("a started run is not a not-generated answer");
        Text(result).Should().Contain("out of date").And.Contain("Older summary").And.Contain("spaarke_get_playbook_run");
        World.Runs.Starts.Where(s => s.RecordId == matterId).Should().Equal([("chat-summarize", "matter-summary", "sprk_matter", matterId)]);
    }

    [Fact(DisplayName = "032c missing with Write: exactly one start; the answer is the started run, with no summary")]
    public async Task Missing_WithWrite_StartsExactlyOneRun()
    {
        using var client = _factory.CreateClient();
        var matterId = Guid.NewGuid();
        World.Dataverse.Matter(matterId, null);
        World.Probe.Grant(matterId, AccessRights.Read | AccessRights.Write);

        var result = await CallAsync(new { matterId }, client);

        result.TryGetProperty("isError", out _).Should().BeFalse();
        var body = result.GetProperty("structuredContent");
        body.EnumerateObject().Select(p => p.Name).Should().BeEquivalentTo(["runId", "status", "consoleLink"]);
        body.GetProperty("status").GetString().Should().Be("running");
        World.Runs.StartsOf(matterId).Should().Be(1);
    }

    [Fact(DisplayName = "032c in flight: a second call with a new key while the run runs answers its status with the SAME runId; nothing new is started")]
    public async Task SecondCall_WhileRunning_IsTheSameRunId()
    {
        using var client = _factory.CreateClient();
        var matterId = Guid.NewGuid();
        World.Dataverse.Matter(matterId, null);
        World.Probe.Grant(matterId, AccessRights.Read | AccessRights.Write);

        var first = await CallAsync(new { matterId }, client);
        var second = await CallAsync(new { matterId }, client);

        var runId = first.GetProperty("structuredContent").GetProperty("runId").GetString();
        var body = second.GetProperty("structuredContent");
        body.GetProperty("runId").GetString().Should().Be(runId);
        body.GetProperty("status").GetString().Should().Be("running");
        body.TryGetProperty("consoleLink", out _).Should().BeFalse("a run already running is answered with its status");
        Text(second).Should().Contain("already being generated").And.Contain("Nothing new was started");
    }

    [Fact(DisplayName = "032c NFR-06: the same idempotencyKey and matter replay the run it started without starting again")]
    public async Task SameKey_ReplaysTheRun_WithoutAnotherStart()
    {
        using var client = _factory.CreateClient();
        var matterId = Guid.NewGuid();
        World.Dataverse.Matter(matterId, null);
        World.Probe.Grant(matterId, AccessRights.Read | AccessRights.Write);
        var key = "retry-" + Guid.NewGuid();

        var first = await CallAsync(new { matterId, idempotencyKey = key }, client);
        var retry = await CallAsync(new { matterId, idempotencyKey = key }, client);

        retry.GetProperty("structuredContent").GetProperty("runId").GetString()
            .Should().Be(first.GetProperty("structuredContent").GetProperty("runId").GetString());
        World.Runs.StartsOf(matterId).Should().Be(1, "the retry replays; the run seam is not called again");
    }

    [Fact(DisplayName = "032c NFR-06: an idempotencyKey over 200 characters is refused before anything is read")]
    public async Task OverlongKey_IsRefused()
    {
        using var client = _factory.CreateClient();
        var before = World.Dataverse.Paths.Count;

        var result = await CallAsync(new { matterId = Guid.NewGuid(), idempotencyKey = new string('k', 201) }, client);

        result.GetProperty("structuredContent").GetProperty("reasonCode").GetString().Should().Be("mcp.invalid_argument");
        World.Dataverse.Paths.Count.Should().Be(before);
    }

    public static TheoryData<string, string> StartsThatDoNotStart() => new()
    {
        { "run-limit", PlaybookRunReasonCodes.RunLimit },
        { "ai-off", PlaybookRunReasonCodes.Unavailable },
        { "auth-unavailable", PlaybookRunReasonCodes.AuthUnavailable },
        { "record-access-denied", "matter-summary.write-required" },
        { "binding-unavailable", "matter-summary.generation-unavailable" },
        { "run-user-unresolved", "matter-summary.no-spaarke-user" },
        { "not-accepted", "matter-summary.start-failed" },
    };

    [Theory(DisplayName = "032c a start that does not start: the not-generated answer with the start's own reason (not isError); no run")]
    [MemberData(nameof(StartsThatDoNotStart))]
    public async Task AStartThatDoesNotStart_IsNotGenerated_WithItsReason(string shape, string reason)
    {
        using var client = _factory.CreateClient();
        var matterId = Guid.NewGuid();
        World.Dataverse.Matter(matterId, null);
        World.Probe.Grant(matterId, AccessRights.Read | AccessRights.Write);
        World.Runs.Script(matterId, shape switch
        {
            "run-limit" => new PlaybookRunStartResult(PlaybookRunStartOutcome.RunLimit, null, null),
            "ai-off" => new PlaybookRunStartResult(PlaybookRunStartOutcome.Unavailable, null, null),
            "auth-unavailable" => new PlaybookRunStartResult(PlaybookRunStartOutcome.AuthUnavailable, null, null),
            "record-access-denied" => new PlaybookRunStartResult(PlaybookRunStartOutcome.Refused, Sprk.Bff.Api.Api.Filters.PlaybookRunAuthorization.RecordAccessDenied, null),
            "binding-unavailable" => new PlaybookRunStartResult(PlaybookRunStartOutcome.Refused, Sprk.Bff.Api.Api.Filters.PlaybookRunAuthorization.PlaybookUnavailable, null),
            "run-user-unresolved" => new PlaybookRunStartResult(PlaybookRunStartOutcome.Refused, Sprk.Bff.Api.Api.Filters.PlaybookRunAuthorization.RunUserUnresolved, null),
            _ => new PlaybookRunStartResult(PlaybookRunStartOutcome.NotAccepted, null, null),
        });

        var result = await CallAsync(new { matterId }, client);

        result.TryGetProperty("isError", out _).Should().BeFalse("not-generated is an answer, not a failure");
        var body = result.GetProperty("structuredContent");
        body.GetProperty("state").GetString().Should().Be("not-generated");
        body.GetProperty("reason").GetString().Should().Be(reason);
        body.TryGetProperty("runId", out _).Should().BeFalse();
    }

    [Fact(DisplayName = "032 review: a caller with no Spaarke user in the environment is told so and to contact the administrator, never to try again")]
    public async Task AStartForACallerWithNoSpaarkeUser_SaysContactTheAdministrator_NotTryAgain()
    {
        using var client = _factory.CreateClient();
        var matterId = Guid.NewGuid();
        World.Dataverse.Matter(matterId, null);
        World.Probe.Grant(matterId, AccessRights.Read | AccessRights.Write);
        World.Runs.Script(matterId, new PlaybookRunStartResult(
            PlaybookRunStartOutcome.Refused, Sprk.Bff.Api.Api.Filters.PlaybookRunAuthorization.RunUserUnresolved, null));

        var result = await CallAsync(new { matterId }, client);

        var message = result.GetProperty("structuredContent").GetProperty("message").GetString();
        message.Should().Contain("no Spaarke user in this environment").And.Contain("administrator");
        message.Should().NotContainEquivalentOf("try again");
    }

    [Fact]
    public async Task ReadWithoutWrite_IsNotGenerated_WriteRequired_WithTheStaleSummaryWhenThereIsOne_AndNoRun()
    {
        using var client = _factory.CreateClient();
        var stale = Guid.NewGuid();
        var missing = Guid.NewGuid();
        World.Dataverse.Matter(stale, MatterSummaryWorld.Envelope(MatterSummaryWorld.Now.AddHours(-3), "Stale but useful"));
        World.Dataverse.Matter(missing, null);
        World.Probe.Grant(stale, AccessRights.Read);
        World.Probe.Grant(missing, AccessRights.Read);

        var withSummary = await CallAsync(new { matterId = stale }, client);
        var without = await CallAsync(new { matterId = missing }, client);

        var a = withSummary.GetProperty("structuredContent");
        a.GetProperty("reason").GetString().Should().Be("matter-summary.write-required");
        a.GetProperty("state").GetString().Should().Be("not-generated");
        a.GetProperty("stale").GetBoolean().Should().BeTrue();
        a.GetProperty("summary").GetString().Should().Be("Stale but useful");

        var b = without.GetProperty("structuredContent");
        b.GetProperty("reason").GetString().Should().Be("matter-summary.write-required");
        b.GetProperty("state").GetString().Should().Be("not-generated");
        b.TryGetProperty("summary", out _).Should().BeFalse("nothing is generated and there is no stale text");
        b.TryGetProperty("stale", out _).Should().BeFalse();
        without.TryGetProperty("isError", out _).Should().BeFalse("not-generated is an answer, not a failure");
        World.Runs.StartsOf(stale).Should().Be(0, "Read without Write never starts a run");
        World.Runs.StartsOf(missing).Should().Be(0);
    }

    // ---- as the caller ----------------------------------------------------------------------------------------------------------------

    [Fact]
    public async Task TheRightsQuestion_IsAskedWithTheCallersOwnBearer_OnTheMattersEntitySet()
    {
        using var client = _factory.CreateClient();
        var matterId = Guid.NewGuid();
        var token = McpProgramHostFactory.MintToken(Oid);
        World.Dataverse.Matter(matterId, null);

        await McpCall.CallAsync(client, GetMatterSummaryTool.ToolName, new { matterId, idempotencyKey = "key-rights" }, token);

        var question = World.Probe.Questions.Single(q => q.RecordId == matterId);
        question.Token.Should().Be(token, "ADR-028 A10: the rights are the caller's, asked with the caller's own bearer");
        question.EntitySet.Should().Be("sprk_matters");
    }

    // ---- faults -----------------------------------------------------------------------------------------------------------------------

    [Fact]
    public async Task ADataverseFault_IsUnavailable_WithFixedText_NotNotFound()
    {
        using var client = _factory.CreateClient();
        var matterId = Guid.NewGuid();
        World.Dataverse.MatterAnswers(matterId, 500);

        var result = await CallAsync(new { matterId }, client);

        result.GetProperty("isError").GetBoolean().Should().BeTrue();
        result.GetProperty("structuredContent").GetProperty("reasonCode").GetString().Should().Be("matter-summary.unavailable");
        result.GetRawText().Should().NotContain("SECRET", "ADR-015: nothing of the Dataverse message reaches the model");
    }
}

/// <summary>The real BFF host with the facade's read behind the production <see cref="Sprk.Bff.Api.Services.Ai.Insights.RecordTopicReader"/>.</summary>
public sealed class MatterSummaryProgramHostFactory : McpProgramHostFactory
{
    internal MatterSummaryWorld World { get; } = new();

    protected override void ConfigureSeededServices(IServiceCollection services)
    {
        services.RemoveAll<IInsightsAi>();
        services.AddSingleton(World.Insights);
        services.RemoveAll<IPlaybookRunAi>();
        services.AddSingleton<IPlaybookRunAi>(World.Runs);
    }
}
