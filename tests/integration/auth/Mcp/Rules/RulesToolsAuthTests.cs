// AUTH — the read-only rules MCP tools: spaarke_compute_deadlines, spaarke_list_applicable_rules, spaarke_explain_deadline
// (spaarke-rules-engine-r1 task 604; FR-38; ADR-008, ADR-015, ADR-028 A10; uac-r2 no-signal rule).
// KEEP path: auth.
//
// THE CLAIM. Each tool runs the decisions of the REST route it mirrors, in the route's order, and adds none of its own: internal callers only (the
// shared filter's decision), then the record as the caller (Write on the Action for the two Action tools, as POST /api/rules/actions/{id}/preview;
// Read on the Task for explain, as GET /api/rules/tasks/{id}/provenance). A caller the route refuses gets an isError result with the route's code
// and no data, and nothing behind the gate is read; a right the caller cannot read is the same uniform not-found as an Action they cannot read.
// Nothing is ever written: no executor request, no run row, no create or update of any row.
//
// WHAT RUNS. Each case calls the tool's RunAsync directly (as the SDK handler does) with an HttpContext whose services are the REAL internal-caller
// decision over its two resolver seams, the REAL InteractiveRulesService over the committed release, the golden facts, an in-memory Action and run
// table and a recording executor (EvaluationRig), and the REAL ProvenanceService over the committed release (ProvenanceWorld). The caller's rights are
// a rights table behind the probe seam. NOT HERE: the MCP wire, tools/list and the SDK's parameter binding (RulesToolsContractTests).

using System.Security.Claims;
using System.Text.Json;
using FluentAssertions;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using ModelContextProtocol.Protocol;
using Moq;
using Spaarke.Core.Auth;
using Spaarke.Dataverse;
using Spaarke.Rules.Plans;
using Sprk.Bff.Api.Api.Filters;
using Sprk.Bff.Api.Api.Mcp.LegalOperations.Rules;
using Sprk.Bff.Api.Api.Rules;
using Sprk.Bff.Api.Infrastructure.Errors;
using Sprk.Bff.Api.Services.Ai.Context;
using Sprk.Bff.Api.Services.Identity;
using Sprk.Bff.Api.Services.Rules.Facts;
using Sprk.Bff.Api.Services.Rules.Interactive;
using Sprk.Bff.Api.Services.Rules.Provenance;
using Sprk.Bff.Api.Tests.Api.Events;
using Sprk.Bff.Api.Tests.Services.Rules.Evaluation;
using Sprk.Bff.Api.Tests.Services.Rules.Interactive;
using Sprk.Bff.Api.Tests.Services.Rules.Provenance;
using Sprk.Bff.Api.Tests.Shared.RulesFacts;
using Xunit;

namespace Sprk.Bff.Api.Tests.Auth.Mcp.Rules;

public sealed class RulesToolsAuthTests : IAsyncLifetime
{
    private const string Set = "sprk_events";
    private const string AsOf = "2026-12-09";
    private static readonly Guid ActionId = EvaluationRig.ActionId;
    private static readonly DateTime BaseDate = new(2026, 12, 9, 0, 0, 0, DateTimeKind.Utc);
    private static readonly Guid Person = Guid.Parse("6040a8e0-2d4f-4e6a-9b3c-1f0e2d3c4b5a");

    private EvaluationRig _rig = null!;
    private ProvenanceWorld _provenance = null!;
    private Guid _rightId;

    private EventEndpointsAuthorizationContractTests.RecordingProbe Probe { get; } = new();

    private List<FactRequest> FactRequests { get; } = [];

    private bool FactsUnreadable { get; set; }

    private bool ServiceBuildFails { get; set; }

    /// <summary>Who the caller is: internal, flagged external, a contact (no systemuser) or a lookup that faults.</summary>
    private string Caller { get; set; } = "internal";

    private int CallerLookups { get; set; }

    /// <summary>The world whose service answers instead of the default one.</summary>
    private StatusPreviewWorld? Status { get; set; }

    public async Task InitializeAsync()
    {
        _rig = await EvaluationRig.CreateAsync();
        var found = await _rig.FindAsync(p => p.Intents.OfType<CreateTaskIntent>().Any(t => t.DueDate is not null));
        found.Should().NotBeNull("the committed release plans a dated Task for some golden fixture");
        _rig.Rows.AddAction(ActionId, found!.Value.Trigger, BaseDate);
        _rightId = RulesFactTestSupport.RightIdOf(found.Value.Fixture);
        _provenance = await new ProvenanceWorld().ImportedAsync();
        _provenance.AddEngineTask(ProvenanceWorld.EngineTaskId);
        _provenance.AddManualTask(ProvenanceWorld.ManualTaskId);
    }

    public Task DisposeAsync() => Task.CompletedTask;

    // ---- the world ---------------------------------------------------------------------------------------------------------------------

    private HttpContext Http(bool signedIn = true)
    {
        var callers = new Mock<ICallerSystemUserResolver>(MockBehavior.Strict);
        callers.Setup(c => c.ResolveAsync(It.IsAny<ClaimsPrincipal?>(), It.IsAny<CancellationToken>()))
            .Returns(() =>
            {
                CallerLookups++;
                return Caller switch
                {
                    "contact" => Task.FromResult(CallerSystemUserResolution.Unresolved("no-matching-systemuser")),
                    "fault" => Task.FromException<CallerSystemUserResolution>(new TaskCanceledException("the lookup timed out")),
                    _ => Task.FromResult(CallerSystemUserResolution.Resolved(Person.ToString("D"))),
                };
            });
        var identities = new Mock<ISystemUserIdentityResolver>(MockBehavior.Strict);
        identities.Setup(i => i.IsExternalAsync(Person, It.IsAny<CancellationToken>())).ReturnsAsync(() => Caller == "external");

        var services = new ServiceCollection()
            .AddLogging()
            .AddSingleton(callers.Object)
            .AddSingleton(identities.Object)
            .AddScoped(_ => ServiceBuildFails
                ? throw new InvalidOperationException("the fact source is not configured")
                : Status?.Service() ?? new InteractiveRulesService(
                    _rig.Rows.Service, new CountingFacts(this), _rig.Store.Store, _rig.Executor, _rig.Recorder, _rig.Time,
                    NullLogger<InteractiveRulesService>.Instance))
            .BuildServiceProvider();

        var http = new DefaultHttpContext { RequestServices = services.CreateScope().ServiceProvider, TraceIdentifier = "corr-604" };
        if (signedIn)
        {
            http.User = new ClaimsPrincipal(new ClaimsIdentity([new Claim("oid", "6040aaaa-0000-4000-8000-000000000604")], "Test"));
            http.Request.Headers.Authorization = "Bearer caller-token";
        }

        return http;
    }

    private Dictionary<string, JsonElement> ActionArgs(Guid? action = null, Guid? right = null, string? asOf = AsOf)
    {
        var args = new Dictionary<string, object?> { ["actionId"] = (action ?? ActionId).ToString(), ["rightId"] = (right ?? _rightId).ToString() };
        if (asOf is not null)
        {
            args["asOfDate"] = asOf;
        }

        return Args(args);
    }

    private static Dictionary<string, JsonElement> Args(Dictionary<string, object?> values) =>
        values.ToDictionary(kv => kv.Key, kv => JsonSerializer.SerializeToElement(kv.Value));

    private Task<CallToolResult> ComputeAsync(Dictionary<string, JsonElement>? args, HttpContext? http = null) =>
        ComputeDeadlinesTool.RunAsync(args, http ?? Http(), Probe, NullLogger.Instance, CancellationToken.None);

    private Task<CallToolResult> ListAsync(Dictionary<string, JsonElement>? args, HttpContext? http = null) =>
        ListApplicableRulesTool.RunAsync(args, http ?? Http(), Probe, NullLogger.Instance, CancellationToken.None);

    private Task<CallToolResult> ExplainAsync(Guid taskId, HttpContext? http = null) =>
        ExplainDeadlineTool.RunAsync(Args(new() { ["taskId"] = taskId.ToString() }), http ?? Http(), Probe, _provenance.Service(), NullLogger.Instance, CancellationToken.None);

    private Task<CallToolResult> ActionToolAsync(string tool, Dictionary<string, JsonElement>? args, HttpContext? http = null) =>
        tool == ComputeDeadlinesTool.ToolName ? ComputeAsync(args, http) : ListAsync(args, http);

    public static TheoryData<string> ActionTools() => new() { ComputeDeadlinesTool.ToolName, ListApplicableRulesTool.ToolName };

    /// <summary>Nothing was written anywhere: no executor request, no run row, and the Action and run table saw reads only.</summary>
    private void NothingWritten()
    {
        _rig.Executor.Requests.Should().BeEmpty("a read-only tool never reaches the executor");
        _rig.Rows.Runs.Should().BeEmpty("no run row is recorded");
        _rig.Rows.Calls.Should().NotContain(c => !c.StartsWith("retrieve ", StringComparison.Ordinal), "the only table calls are reads");
    }

    /// <summary>Nothing behind the gate was read: no fact, no Action row.</summary>
    private void NothingReadBehindTheGate()
    {
        FactRequests.Should().BeEmpty("the facts are behind the gate");
        _rig.Rows.Calls.Should().BeEmpty("the Action row is behind the gate");
        NothingWritten();
    }

    private static JsonElement ErrorOf(CallToolResult result)
    {
        result.IsError.Should().BeTrue();
        return result.StructuredContent!.Value;
    }

    /// <summary>The error body without the per-request correlation id, so two refusals compare byte for byte.</summary>
    private static string Normalised(CallToolResult result)
    {
        var body = System.Text.Json.Nodes.JsonNode.Parse(ErrorOf(result).GetRawText())!.AsObject();
        body.Remove("correlationId");
        return body.ToJsonString() + "|" + string.Join("|", result.Content.OfType<TextContentBlock>().Select(t => t.Text));
    }

    // ---- compute: the plan, its ISO dates, the caveat, and no write --------------------------------------------------------------------

    [Fact(DisplayName = "604 AC1+AC2: compute answers the preview's plan with ISO due dates and the constant caveat, and writes nothing")]
    public async Task Compute_ReturnsThePlanWithIsoDates_AndWritesNothing()
    {
        Probe.Grant(Set, ActionId, AccessRights.Read | AccessRights.Write);

        var result = await ComputeAsync(ActionArgs());

        result.IsError.Should().NotBe(true, result.Content.OfType<TextContentBlock>().FirstOrDefault()?.Text);
        var body = result.StructuredContent!.Value;
        body.GetProperty("asOfDate").GetString().Should().Be(AsOf);
        var intents = body.GetProperty("intents").EnumerateArray().ToList();
        intents.Should().NotBeEmpty();
        body.GetProperty("count").GetInt32().Should().Be(intents.Count);
        var dueDates = intents.Where(i => i.TryGetProperty("dueDate", out _)).Select(i => i.GetProperty("dueDate").GetString()!).ToList();
        dueDates.Should().NotBeEmpty("a dated Task is planned").And.OnlyContain(d => System.Text.RegularExpressions.Regex.IsMatch(d, @"^\d{4}-\d{2}-\d{2}$"));
        body.GetProperty("caveat").GetProperty("code").GetString().Should().Be(InteractiveCodes.CallerScopedFacts);
        body.GetProperty("caveat").GetProperty("message").GetString().Should().Be(InteractiveCodes.CallerScopedFactsMessage);
        var text = result.Content.OfType<TextContentBlock>().Single().Text;
        text.Should().Contain(InteractiveCodes.CallerScopedFactsMessage).And.Contain("Nothing was created or changed");
        foreach (var due in dueDates)
        {
            text.Should().Contain("due " + due, "the text carries the same ISO dates as the structured content (task 605's echo check reads both)");
        }

        FactRequests.Should().ContainSingle().Which.Caller.Kind.Should().Be(FactCallerKind.User, "the facts are the caller's, never the background identity");
        Probe.RightsCalls.Should().OnlyContain(c => c.Set == Set && c.Id == ActionId && c.HasToken, "the rights are asked as the caller, about the Action only");
        NothingWritten();
    }

    [Fact(DisplayName = "604 AC1: compute's items and dates are the preview route's own (the service's answer, field for field)")]
    public async Task Compute_IsThePreviewServicesAnswer()
    {
        Probe.Grant(Set, ActionId, AccessRights.Read | AccessRights.Write);
        var http = Http();
        var preview = await http.RequestServices.GetRequiredService<InteractiveRulesService>()
            .PreviewAsync(ActionId, new InteractivePreviewRequest(_rightId, null, AsOf), http.User, CancellationToken.None);

        var result = await ComputeAsync(ActionArgs());

        var intents = result.StructuredContent!.Value.GetProperty("intents").EnumerateArray().ToList();
        intents.Select(i => i.GetProperty("intentId").GetString()).Should().Equal(preview.Value!.Intents.Select(i => i.IntentId));
        intents.Select(i => i.TryGetProperty("dueDate", out var d) ? d.GetString() : null).Should().Equal(preview.Value.Intents.Select(i => i.DueDate));
        preview.Value.Intents.Should().Contain(i => i.DueDate != null, "the preview view carries the due date in ISO form (task 604 addition)");
        intents.Select(i => i.GetProperty("ruleKey").GetString()).Should().Equal(preview.Value.Intents.Select(i => i.RuleKey));
    }

    [Theory(DisplayName = "408: compute's explanation follows the caller's rights on the status columns, and neither tool carries a value without them")]
    [InlineData(StatusRights.MayRead, true)]
    [InlineData(StatusRights.MayNotRead, false)]
    [InlineData(StatusRights.NoGrants, false)]
    public async Task TheTools_FollowTheRightsOnTheStatusColumns(StatusRights rights, bool shown)
    {
        Status = await StatusPreviewWorld.CreateAsync();
        Status.Rights = rights;
        Probe.Grant(Set, ActionId, AccessRights.Read | AccessRights.Write);

        var compute = await ComputeAsync(ActionArgs(right: Status.RightId));
        Status.Asked.Should().Be(1);
        var list = await ListAsync(ActionArgs(right: Status.RightId));

        compute.IsError.Should().NotBe(true);
        list.IsError.Should().NotBe(true);
        var computed = JsonSerializer.Serialize(compute);
        computed.Contains("ZZ_", StringComparison.Ordinal).Should().Be(shown);
        computed.Contains("(value not shown)", StringComparison.Ordinal).Should().Be(!shown);
        JsonSerializer.Serialize(list).Should().NotContain("ZZ_");
    }

    [Fact(DisplayName = "604 AC1: list answers the rules the preview's items came from, each with its version and item count, and the caveat")]
    public async Task List_ReturnsTheRulesOfThePlan()
    {
        Probe.Grant(Set, ActionId, AccessRights.Read | AccessRights.Write);

        var result = await ListAsync(ActionArgs());
        var compute = await ComputeAsync(ActionArgs());

        result.IsError.Should().NotBe(true);
        var rules = result.StructuredContent!.Value.GetProperty("rules").EnumerateArray().ToList();
        var planned = compute.StructuredContent!.Value.GetProperty("intents").EnumerateArray()
            .GroupBy(i => (i.GetProperty("ruleKey").GetString(), i.GetProperty("ruleVersion").GetInt32()))
            .ToDictionary(g => g.Key, g => g.Count());
        rules.Where(r => r.GetProperty("decided").GetBoolean())
            .ToDictionary(r => (r.GetProperty("ruleKey").GetString(), r.GetProperty("ruleVersion").GetInt32()), r => r.GetProperty("plannedItems").GetInt32())
            .Should().BeEquivalentTo(planned);
        result.StructuredContent!.Value.GetProperty("caveat").GetProperty("code").GetString().Should().Be(InteractiveCodes.CallerScopedFacts);
        NothingWritten();
    }

    // ---- refusals: the route's decisions, in the route's order --------------------------------------------------------------------------

    [Theory(DisplayName = "604 AC3: a contact or an external caller is refused internal_callers_only, a lookup fault system_failure, before any record is asked about")]
    [InlineData("contact", RulesEndpoints.InternalCallersOnlyReasonCode)]
    [InlineData("external", RulesEndpoints.InternalCallersOnlyReasonCode)]
    [InlineData("fault", AuthorizationResult.SystemFailureReasonCode)]
    public async Task NotAnInternalCaller_IsRefused_BeforeAnythingIsRead(string caller, string reasonCode)
    {
        Probe.Grant(Set, ActionId, AccessRights.Read | AccessRights.Write);
        Probe.Grant(Set, ProvenanceWorld.EngineTaskId, AccessRights.Read);
        Caller = caller;

        foreach (var result in new[] { await ComputeAsync(ActionArgs()), await ListAsync(ActionArgs()), await ExplainAsync(ProvenanceWorld.EngineTaskId) })
        {
            var error = ErrorOf(result);
            error.GetProperty("reasonCode").GetString().Should().Be(reasonCode);
            error.GetProperty("status").GetInt32().Should().Be(403);
            result.StructuredContent!.Value.TryGetProperty("intents", out _).Should().BeFalse();
        }

        CallerLookups.Should().Be(3, "one internal-caller decision per call, and nothing else read");
        Probe.RightsCalls.Should().BeEmpty("no record is asked about before the caller is known to be internal");
        _provenance.Reads.Should().BeEmpty("no Task is read");
        NothingReadBehindTheGate();
    }

    [Theory(DisplayName = "604 AC3 (uac-r2): no Read on the Action is the uniform not-found, byte-identical to an Action that does not exist; nothing is read")]
    [MemberData(nameof(ActionTools))]
    public async Task NoReadOnTheAction_IsTheUniformNotFound(string tool)
    {
        var denied = await ActionToolAsync(tool, ActionArgs());
        var absent = await ActionToolAsync(tool, ActionArgs(action: Guid.NewGuid()));

        ErrorOf(denied).GetProperty("reasonCode").GetString().Should().Be(ProblemDetailsHelper.RecordUnavailableReasonCode);
        ErrorOf(denied).GetProperty("status").GetInt32().Should().Be(404);
        Normalised(denied).Should().Be(Normalised(absent));
        NothingReadBehindTheGate();
    }

    [Theory(DisplayName = "604 AC3: Read without Write on the Action (the preview route's operation) is the route's 403 insufficient_rights; nothing is evaluated")]
    [MemberData(nameof(ActionTools))]
    public async Task ReadWithoutWrite_IsTheRoutes403(string tool)
    {
        Probe.Grant(Set, ActionId, AccessRights.Read);

        var result = await ActionToolAsync(tool, ActionArgs());

        ErrorOf(result).GetProperty("reasonCode").GetString().Should().Be(RecordRouteAccessAuthorizationFilter.InsufficientRightsReasonCode);
        ErrorOf(result).GetProperty("status").GetInt32().Should().Be(403);
        NothingReadBehindTheGate();
    }

    [Theory(DisplayName = "604 AC3 (uac-r2): a writable Action whose RIGHT the caller cannot read is the same uniform not-found as a denied Action; no plan, no write")]
    [MemberData(nameof(ActionTools))]
    public async Task UnreadableRight_IsTheSameUniformNotFound(string tool)
    {
        var denied = await ActionToolAsync(tool, ActionArgs(action: Guid.NewGuid()));
        Probe.Grant(Set, ActionId, AccessRights.Read | AccessRights.Write);
        FactsUnreadable = true;

        var result = await ActionToolAsync(tool, ActionArgs());

        Normalised(result).Should().Be(Normalised(denied), "no byte tells a hidden right from a hidden or absent Action");
        result.StructuredContent!.Value.TryGetProperty("intents", out _).Should().BeFalse();
        FactRequests.Should().ContainSingle("the facts were asked, as the caller, and not found");
        NothingWritten();
    }

    [Theory(DisplayName = "604 (fail closed): a rights probe that faults is the uniform not-found; nothing is evaluated")]
    [MemberData(nameof(ActionTools))]
    public async Task ProbeFault_FailsClosed(string tool)
    {
        Probe.ThrowOnEveryCall = new HttpRequestException("dataverse down");

        var result = await ActionToolAsync(tool, ActionArgs());

        ErrorOf(result).GetProperty("reasonCode").GetString().Should().Be(ProblemDetailsHelper.RecordUnavailableReasonCode);
        NothingReadBehindTheGate();
    }

    [Theory(DisplayName = "604: when the engine cannot be built here, an admitted caller gets not_configured; a denied caller still gets the not-found first")]
    [MemberData(nameof(ActionTools))]
    public async Task NotConfigured_OnlyAfterTheDecisions(string tool)
    {
        ServiceBuildFails = true;

        var denied = await ActionToolAsync(tool, ActionArgs());
        Probe.Grant(Set, ActionId, AccessRights.Read | AccessRights.Write);
        var allowed = await ActionToolAsync(tool, ActionArgs());

        ErrorOf(denied).GetProperty("reasonCode").GetString().Should().Be(ProblemDetailsHelper.RecordUnavailableReasonCode);
        ErrorOf(allowed).GetProperty("reasonCode").GetString().Should().Be(InteractiveCodes.NotConfigured);
        ErrorOf(allowed).GetProperty("status").GetInt32().Should().Be(503);
        NothingReadBehindTheGate();
    }

    [Theory(DisplayName = "604: a malformed as-of date is the route's 400 invalid_request, judged AFTER the decisions (a denied caller sees the not-found)")]
    [MemberData(nameof(ActionTools))]
    public async Task BadAsOfDate_IsJudgedAfterTheDecisions(string tool)
    {
        var denied = await ActionToolAsync(tool, ActionArgs(asOf: "09/12/2026"));
        Probe.Grant(Set, ActionId, AccessRights.Read | AccessRights.Write);
        var allowed = await ActionToolAsync(tool, ActionArgs(asOf: "09/12/2026"));

        ErrorOf(denied).GetProperty("reasonCode").GetString().Should().Be(ProblemDetailsHelper.RecordUnavailableReasonCode);
        ErrorOf(allowed).GetProperty("reasonCode").GetString().Should().Be(InteractiveCodes.InvalidRequest);
        NothingWritten();
    }

    [Theory(DisplayName = "604 (ADR-028 A10): no signed-in caller is UserContextRequired and nothing is asked or read")]
    [MemberData(nameof(ActionTools))]
    public async Task NoCaller_IsUserContextRequired(string tool)
    {
        var result = await ActionToolAsync(tool, ActionArgs(), Http(signedIn: false));

        ErrorOf(result).GetProperty("status").GetInt32().Should().Be(401);
        CallerLookups.Should().Be(0);
        Probe.RightsCalls.Should().BeEmpty();
        NothingReadBehindTheGate();
    }

    [Theory(DisplayName = "604: an invented argument, a missing id or an id that is not a GUID is refused with the fix, before anything is asked")]
    [MemberData(nameof(ActionTools))]
    public async Task BadArguments_AreRefused_BeforeAnythingIsAsked(string tool)
    {
        var invented = ActionArgs();
        invented["planHash"] = JsonSerializer.SerializeToElement("sha256:" + new string('a', 64));
        var missing = Args(new() { ["actionId"] = ActionId.ToString() });
        var notAGuid = Args(new() { ["actionId"] = "not-a-guid", ["rightId"] = _rightId.ToString() });

        ErrorOf(await ActionToolAsync(tool, invented)).GetProperty("reasonCode").GetString().Should().Be("mcp.invalid_argument", "there is no commit argument on a read tool");
        ErrorOf(await ActionToolAsync(tool, missing)).GetProperty("reasonCode").GetString().Should().Be("mcp.invalid_argument");
        var badId = ErrorOf(await ActionToolAsync(tool, notAGuid));
        badId.GetProperty("reasonCode").GetString().Should().Be("invalid_id");
        badId.GetRawText().Should().NotContain("not-a-guid", "a refusal names the argument, never echoes its value");
        CallerLookups.Should().Be(0);
        Probe.RightsCalls.Should().BeEmpty();
        NothingReadBehindTheGate();
    }

    // ---- explain: the provenance route's decisions and answer --------------------------------------------------------------------------

    [Fact(DisplayName = "604 AC1: explain answers an engine Task's stamp, its ISO effective dates and the controlled-English rule, reading the Task as the caller")]
    public async Task Explain_EngineTask_AnswersTheProvenance()
    {
        Probe.Grant(Set, ProvenanceWorld.EngineTaskId, AccessRights.Read);

        var result = await ExplainAsync(ProvenanceWorld.EngineTaskId);

        result.IsError.Should().NotBe(true);
        var body = result.StructuredContent!.Value;
        body.GetProperty("source").GetString().Should().Be("engine");
        body.GetProperty("stamp").GetProperty("ruleKey").GetString().Should().Be(_provenance.Rule.Document.RuleKey);
        body.GetProperty("stamp").GetProperty("ruleVersion").GetInt32().Should().Be(_provenance.Rule.Document.Version);
        body.GetProperty("effectiveFrom").GetString().Should().MatchRegex(@"^\d{4}-\d{2}-\d{2}$");
        body.GetProperty("explanation").GetString().Should().Contain("draft - not counsel-verified");
        body.GetProperty("assuranceLabel").GetString().Should().StartWith(Spaarke.Rules.Explanation.AssuranceText.NotVerified);
        var text = result.Content.OfType<TextContentBlock>().Single().Text;
        text.Should().Contain(body.GetProperty("effectiveFrom").GetString()!);
        Probe.RightsCalls.Should().ContainSingle().Which.Should().Be((Set, ProvenanceWorld.EngineTaskId, true));
        JsonSerializer.SerializeToUtf8Bytes(body).Length.Should().BeLessThan(64 * 1024);
    }

    [Fact(DisplayName = "604 AC1: explain answers a manual Task's origin only: no stamp, no explanation")]
    public async Task Explain_ManualTask_AnswersItsOriginOnly()
    {
        Probe.Grant(Set, ProvenanceWorld.ManualTaskId, AccessRights.Read);

        var result = await ExplainAsync(ProvenanceWorld.ManualTaskId);

        var body = result.StructuredContent!.Value;
        body.GetProperty("source").GetString().Should().Be("manual");
        body.TryGetProperty("stamp", out _).Should().BeFalse();
        body.TryGetProperty("explanation", out _).Should().BeFalse();
    }

    [Fact(DisplayName = "604 AC3 (uac-r2): explain of a Task the caller cannot read is the uniform not-found, byte-identical to an absent Task; the Task is not read")]
    public async Task Explain_NoRead_IsTheUniformNotFound()
    {
        var denied = await ExplainAsync(ProvenanceWorld.EngineTaskId);
        Probe.Grant(Set, ProvenanceWorld.AbsentTaskId, AccessRights.Read);
        var absent = await ExplainAsync(ProvenanceWorld.AbsentTaskId);

        ErrorOf(denied).GetProperty("reasonCode").GetString().Should().Be(ProblemDetailsHelper.RecordUnavailableReasonCode);
        Normalised(denied).Should().Be(Normalised(absent), "a Task the caller may not read and one that does not exist are one answer");
        _provenance.Reads.Should().ContainSingle("only the absent Task (which the caller was granted) was looked up; the denied one was never read");
    }

    [Fact(DisplayName = "604 (uac-r2 pass 1 K4): a fault reading the Task is the neutral, constant 503 'temporarily unavailable' (no release, no cause)")]
    public async Task Explain_ReadFault_IsTheNeutralUnavailable()
    {
        Probe.Grant(Set, ProvenanceWorld.EngineTaskId, AccessRights.Read);
        _provenance.Events.Setup(e => e.RetrieveMultipleAsync(It.IsAny<Microsoft.Xrm.Sdk.Query.QueryExpression>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new HttpRequestException("dataverse down: sprk_event e0419000"));

        var result = await ExplainAsync(ProvenanceWorld.EngineTaskId);

        var error = ErrorOf(result);
        error.GetProperty("reasonCode").GetString().Should().Be(ExplainDeadlineTool.UnavailableReasonCode);
        error.GetProperty("status").GetInt32().Should().Be(503);
        var all = error.GetRawText() + string.Join("|", result.Content.OfType<TextContentBlock>().Select(t => t.Text));
        all.Should().Contain(ExplainDeadlineTool.UnavailableMessage);
        all.Should().NotContainAny("release", "dataverse", "e0419000");
    }

    // ---- the constant caveat ------------------------------------------------------------------------------------------------------------

    [Theory(DisplayName = "604 (uac-r2 no-signal): the caveat is the same constant whether the plan has items or not")]
    [MemberData(nameof(ActionTools))]
    public async Task Caveat_IsConstant(string tool)
    {
        Probe.Grant(Set, ActionId, AccessRights.Read | AccessRights.Write);
        var withPlan = await ActionToolAsync(tool, ActionArgs());

        // Another Action type that the release does not trigger on: an empty plan.
        var other = Guid.NewGuid();
        _rig.Rows.AddAction(other, "NO.SUCH.TRIGGER", BaseDate);
        Probe.Grant(Set, other, AccessRights.Read | AccessRights.Write);
        var empty = await ActionToolAsync(tool, ActionArgs(action: other));

        empty.IsError.Should().NotBe(true);
        empty.StructuredContent!.Value.GetProperty("count").GetInt32().Should().Be(0);
        empty.StructuredContent!.Value.GetProperty("caveat").GetRawText()
            .Should().Be(withPlan.StructuredContent!.Value.GetProperty("caveat").GetRawText());
        NothingWritten();
    }

    // ---- bounds -------------------------------------------------------------------------------------------------------------------------

    [Fact(DisplayName = "604 (MCP result bound): the worst-case preview and provenance stay under 64 KiB; what is cut is counted")]
    public void WorstCase_StaysUnder64KiB()
    {
        var huge = new string('語', 20_000);
        var intents = Enumerable.Range(0, 500)
            .Select(i => new InteractiveIntentView($"intent-{i}-" + huge[..200], "CreateTask", "Auto", "rule." + huge[..300], i, huge[..300], huge[..300], huge, "2027-02-28", "2027-03-31"))
            .ToList();
        var diagnostics = Enumerable.Range(0, 500)
            .Select(i => new InteractiveDiagnosticView("MissingFact", "rule-" + i + huge[..300], huge[..300], Enumerable.Range(0, 100).Select(j => huge[..300] + j).ToList()))
            .Prepend(InteractiveDiagnosticView.CallerScopedFacts)
            .ToList();
        var preview = new InteractivePreviewResponse("sha256:" + new string('a', 64), AsOf, huge[..300], huge[..300], intents, diagnostics);

        var compute = ComputeDeadlinesTool.ResultOf(ActionId, _rightId, preview);
        var list = ListApplicableRulesTool.ResultOf(ActionId, _rightId, preview);
        var explain = ExplainDeadlineTool.ResultOf(new TaskProvenanceResponse(
            Guid.NewGuid(), "engine", new ProvenanceStamp(huge[..300], 1, huge[..300], huge[..300], huge[..300], huge[..300], Guid.NewGuid(), huge[..300]),
            huge[..300], huge[..300], "2026-01-01", "2027-01-01",
            Enumerable.Range(0, 200).Select(_ => new ProvenanceSource(huge[..300], huge[..300], huge[..300], huge, huge)).ToList(), huge + huge + huge));

        foreach (var (name, result) in new[] { ("compute", compute), ("list", list), ("explain", explain) })
        {
            result.IsError.Should().NotBe(true);
            var bytes = JsonSerializer.SerializeToUtf8Bytes(result.StructuredContent!.Value).Length
                        + result.Content.OfType<TextContentBlock>().Sum(t => System.Text.Encoding.UTF8.GetByteCount(t.Text));
            bytes.Should().BeLessThan(64 * 1024, name);
        }

        (compute.StructuredContent!.Value.GetProperty("count").GetInt32() + compute.StructuredContent!.Value.GetProperty("omitted").GetInt32()).Should().Be(500);
        compute.StructuredContent!.Value.GetProperty("omitted").GetInt32().Should().BePositive("the cut intents are counted, not silently dropped");
        compute.StructuredContent!.Value.GetProperty("diagnosticCount").GetInt32().Should().Be(500, "the constant notice is not a diagnostic; the cut ones are counted");
        list.StructuredContent!.Value.GetProperty("omitted").GetInt32().Should().BePositive("the cut rules are counted");
        (list.StructuredContent!.Value.GetProperty("count").GetInt32() + list.StructuredContent!.Value.GetProperty("omitted").GetInt32()).Should().Be(1000, "500 planned rules and 500 undecided ones");
        explain.StructuredContent!.Value.GetProperty("sourceCount").GetInt32().Should().Be(200);
        explain.StructuredContent!.Value.GetProperty("sources").GetArrayLength().Should().Be(ExplainDeadlineTool.MaxSources);
    }

    [Fact(DisplayName = "405c: each side of a do-not-renew period says on its own line that it is one of two possibilities; no other item does")]
    public void Compute_EachAlternative_SaysItIsOneOfTwo()
    {
        InteractiveIntentView View(string member, string? alternative) =>
            new("intent-" + member, "CreateTask", "Auto", "US-PAT-MAINT-FEE", 1, "PAT.MAINT.FEE", member, "text", "2026-12-14", null, alternative);
        var preview = PreviewWith() with { Intents = [View("period:1/do-not-pay", "DoNotPayRecord"), View("period:1/due", "OpenTasks"), View("period:2/due", null)] };

        var result = ComputeDeadlinesTool.ResultOf(ActionId, _rightId, preview);

        var lines = result.Content.OfType<TextContentBlock>().Single().Text.Split('\n').Where(l => l.StartsWith("- ", StringComparison.Ordinal)).ToList();
        lines.Should().HaveCount(3);
        lines[0].Should().EndWith(", one of two possibilities for this period (one execution creates at most one; a later one may create the other)");
        lines[1].Should().EndWith(", one of two possibilities for this period (one execution creates at most one; a later one may create the other)");
        lines[2].Should().Be("- CreateTask, PAT.MAINT.FEE, due 2026-12-14, rule US-PAT-MAINT-FEE v1, gate Auto");
    }

    private static InteractivePreviewResponse PreviewWith(params InteractiveDiagnosticView[] reasons) =>
        new("sha256:" + new string('b', 64), AsOf, "release-1", "1.0.0", [], [InteractiveDiagnosticView.CallerScopedFacts, .. reasons]);

    [Fact(DisplayName = "604 pass 2 F2: list counts a reason that names no rule (a mixed hit policy in one slot) and never says 'No rule applies' then")]
    public void List_UnattributedReason_IsCounted_NotNoRuleApplies()
    {
        var preview = PreviewWith(new InteractiveDiagnosticView("HitPolicyConflict", null, null, []));

        var list = ListApplicableRulesTool.ResultOf(ActionId, _rightId, preview);
        var compute = ComputeDeadlinesTool.ResultOf(ActionId, _rightId, preview);

        var body = list.StructuredContent!.Value;
        body.GetProperty("count").GetInt32().Should().Be(0);
        body.GetProperty("omitted").GetInt32().Should().Be(0);
        body.GetProperty("unattributedCount").GetInt32().Should().Be(1);
        compute.StructuredContent!.Value.GetProperty("diagnosticCount").GetInt32().Should().Be(1, "the two tools agree on the reasons");
        var text = list.Content.OfType<TextContentBlock>().Single().Text;
        text.Should().NotContain("No rule applies");
        text.Should().Contain("could not decide which rules apply")
            .And.Contain("1 reason(s) the engine could not decide that are not tied to one rule.")
            .And.Contain(InteractiveCodes.CallerScopedFactsMessage);
    }

    [Fact(DisplayName = "604 pass 2 F2: list with one reason tied to a rule and one that is not counts both")]
    public void List_MixedReasons_AreBothCounted()
    {
        var preview = PreviewWith(
            new InteractiveDiagnosticView("MissingFact", "rule.a", "member-1", ["right.filingDate"]),
            new InteractiveDiagnosticView("HitPolicyConflict", null, null, []));

        var list = ListApplicableRulesTool.ResultOf(ActionId, _rightId, preview);

        var body = list.StructuredContent!.Value;
        var rules = body.GetProperty("rules").EnumerateArray().ToList();
        rules.Should().ContainSingle();
        rules[0].GetProperty("ruleKey").GetString().Should().Be("rule.a");
        rules[0].GetProperty("decided").GetBoolean().Should().BeFalse();
        body.GetProperty("count").GetInt32().Should().Be(1);
        body.GetProperty("unattributedCount").GetInt32().Should().Be(1);
        var text = list.Content.OfType<TextContentBlock>().Single().Text;
        text.Should().Contain("1 rule(s) apply").And.Contain("1 reason(s) the engine could not decide that are not tied to one rule.");
        text.Should().NotContain("No rule applies");
    }

    [Fact(DisplayName = "604 pass 2 F2 (must-not-fire): a plan with no reason at all says 'No rule applies' and counts nothing unattributed")]
    public void List_NoReason_IsNoRuleApplies()
    {
        var list = ListApplicableRulesTool.ResultOf(ActionId, _rightId, PreviewWith());

        list.StructuredContent!.Value.GetProperty("unattributedCount").GetInt32().Should().Be(0);
        var text = list.Content.OfType<TextContentBlock>().Single().Text;
        text.Should().Contain("No rule applies").And.NotContain("not tied to one rule");
    }

    private sealed class CountingFacts(RulesToolsAuthTests test) : IFactResolver
    {
        public async Task<FactResolution> ResolveAsync(FactRequest request, CancellationToken cancellationToken = default)
        {
            test.FactRequests.Add(request);
            return test.FactsUnreadable ? FactResolution.NotFound : await test._rig.Facts.ResolveAsync(request, cancellationToken);
        }
    }
}
