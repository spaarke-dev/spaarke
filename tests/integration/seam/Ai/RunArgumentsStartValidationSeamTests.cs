// SEAM — typed run arguments and the durable workflow contract (spaarke-ai-platform-consolidation-r1 task 061; spec FR-24, FR-24a, FR-26;
// #3659; notes/task-061-design.md). Covers, below the MCP tool (RunPlaybookToolArgumentsTests covers the tool):
//   - the validator (missing, undeclared, wrong type, too long, reserved, too many), refused before anything is created;
//   - the declarations (a Start node's "arguments", a Binding Action's input schema), which only narrow the global allow-list;
//   - sprk_inputcontextjson v1: references and small values only; v0 rows read as before; contracts-r2's review keys kept at the top
//     level with their names and casing, read back for v0 and v1;
//   - the REST execute entry: the same 400 playbook.arguments.invalid as MCP, nothing run;
//   - the Binding in-request run: a declared Action's arguments reach the coded workflow as ArgumentsJson; a mismatch is refused;
//   - the contract can express intake's NDA steps (BffRunner, Sequential, ExternalJob and PersonDecision waits, Approve after Persist).

using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Runtime.CompilerServices;
using System.Text.Json;
using System.Text.Json.Nodes;
using FluentAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using Sprk.Bff.Api.Api.Filters;
using Sprk.Bff.Api.Models.Ai;
using Sprk.Bff.Api.Services.Ai;
using Sprk.Bff.Api.Services.Ai.DurableWorkflows;
using Sprk.Bff.Api.Services.Ai.Nodes;
using Sprk.Bff.Api.Services.Ai.PlaybookRuns;
using Sprk.Bff.Api.Services.Ai.PublicContracts;
using Sprk.Bff.Api.Services.Intake.Harnesses.Nda;
using Sprk.Bff.Api.Tests.Api.Ai;
using Sprk.Bff.Api.Tests.Api.Mcp.Playbooks;
using Sprk.Bff.Api.Tests.Integration.Auth.Ai;
using Xunit;

namespace Sprk.Bff.Api.Tests.Seam.Ai;

public sealed class RunArgumentsStartValidationSeamTests
{
    private const string ValueSentinel = "VALUE-SENTINEL-061-seam";

    private static readonly RunArgumentSchema Schema = new(RunArgumentSources.Workflow,
    [
        new RunArgumentDeclaration("matterId", RunArgumentType.RecordId, Required: true) { EntityLogicalName = "sprk_matter" },
        new RunArgumentDeclaration("requestType", RunArgumentType.Integer) { Min = 0, Max = 99 },
        new RunArgumentDeclaration("urgent", RunArgumentType.Boolean),
        new RunArgumentDeclaration("dueBy", RunArgumentType.IsoDateTime),
        new RunArgumentDeclaration("focus", RunArgumentType.Text) { MaxLength = 20 },
    ]);

    private static RunArgumentValidation Check(RunArgumentSchema schema, Dictionary<string, string> map) =>
        RunArgumentValidator.Validate(schema, RunArguments.FromStringMap(map));

    // ---- the validator ------------------------------------------------------------------------------------------------------------------

    [Fact(DisplayName = "061 validate: declared, well-typed arguments are valid and typed (record id with its entity, integer, boolean, date, text)")]
    public void Validate_Matching_IsTyped()
    {
        var matter = Guid.NewGuid();
        var check = Check(Schema, new()
        {
            ["matterId"] = matter.ToString(),
            ["requestType"] = "3",
            ["urgent"] = "true",
            ["dueBy"] = "2026-12-31",
            ["focus"] = "indemnity",
        });

        check.IsValid.Should().BeTrue();
        var values = check.Arguments!.Values;
        values["matterId"].Should().Be(new RunArgumentValue(RunArgumentType.RecordId, matter.ToString(), "sprk_matter"));
        values["requestType"].Type.Should().Be(RunArgumentType.Integer);
        values["urgent"].Type.Should().Be(RunArgumentType.Boolean);
        values["dueBy"].Type.Should().Be(RunArgumentType.IsoDateTime);
        values["focus"].Type.Should().Be(RunArgumentType.Text);
        check.Arguments.DeclaredBy.Should().Be(RunArgumentSources.Workflow);
        check.Arguments.ToString().Should().NotContain("indemnity", "a value never reaches a log through ToString");
    }

    [Theory(DisplayName = "061 validate: each mismatch names the argument, the problem and the expected type, never the value")]
    [InlineData("requestType", "abc", RunArgumentProblem.WrongType, RunArgumentType.Integer)]
    [InlineData("requestType", "100", RunArgumentProblem.WrongType, RunArgumentType.Integer)]
    [InlineData("urgent", "yes", RunArgumentProblem.WrongType, RunArgumentType.Boolean)]
    [InlineData("dueBy", "tomorrow", RunArgumentProblem.WrongType, RunArgumentType.IsoDateTime)]
    [InlineData("matterId", "not-a-guid", RunArgumentProblem.WrongType, RunArgumentType.RecordId)]
    [InlineData("focus", "a value much longer than twenty", RunArgumentProblem.TooLong, RunArgumentType.Text)]
    [InlineData("practiceAreaHint", "x", RunArgumentProblem.Undeclared, null)]
    [InlineData("onBehalfOf", "someone", RunArgumentProblem.Reserved, null)]
    [InlineData("OnBehalfOfUserId", "someone", RunArgumentProblem.Reserved, null)]
    [InlineData("userId", "someone", RunArgumentProblem.Reserved, null)]
    [InlineData("run.user", "someone", RunArgumentProblem.Reserved, null)]
    public void Validate_Mismatch_IsRefused(string name, string value, RunArgumentProblem problem, RunArgumentType? expected)
    {
        var map = new Dictionary<string, string> { ["matterId"] = Guid.NewGuid().ToString(), [name] = value };

        var check = Check(Schema, map);

        check.IsValid.Should().BeFalse();
        check.ArgumentName.Should().Be(name);
        check.Problem.Should().Be(problem);
        check.ExpectedType.Should().Be(expected);
        check.Arguments.Should().BeNull();
        RunArgumentMessages.Describe(check.ArgumentName, check.Problem, check.ExpectedType).Should().Contain($"'{name}'").And.NotContain(value);
    }

    [Fact(DisplayName = "061 validate: a required argument that is absent or blank is Missing")]
    public void Validate_RequiredMissing()
    {
        Check(Schema, new()).Problem.Should().Be(RunArgumentProblem.Missing);
        var blank = Check(Schema, new() { ["matterId"] = "  " });
        blank.Problem.Should().Be(RunArgumentProblem.Missing);
        blank.ArgumentName.Should().Be("matterId");
    }

    [Fact(DisplayName = "061 validate: more than 32 arguments is TooMany; an undeclared schema checks only reserved names and length")]
    public void Validate_TooMany_AndUndeclared()
    {
        var many = Enumerable.Range(0, 33).ToDictionary(i => $"a{i}", _ => "x");
        Check(RunArgumentSchema.Undeclared, many).Problem.Should().Be(RunArgumentProblem.TooMany);

        var undeclared = Check(RunArgumentSchema.Undeclared, new() { ["anything"] = "x" });
        undeclared.IsValid.Should().BeTrue();
        undeclared.Arguments!.IsTyped.Should().BeFalse();
        Check(RunArgumentSchema.Undeclared, new() { ["onBehalfOf"] = "x" }).Problem.Should().Be(RunArgumentProblem.Reserved);
    }

    [Theory(DisplayName = "061 declaration: a reserved, malformed or duplicate name, a record id without an entity, or more than 32 arguments is refused at declaration")]
    [InlineData("onBehalfOf")]
    [InlineData("userId")]
    [InlineData("version")]
    [InlineData("1st")]
    [InlineData("has space")]
    [InlineData("dup")]
    [InlineData("record")]
    [InlineData("many")]
    public void Schema_RefusedAtDeclaration(string kind)
    {
        IEnumerable<RunArgumentDeclaration> arguments = kind switch
        {
            "dup" => [new("a", RunArgumentType.Text), new("A", RunArgumentType.Text)],
            "record" => [new("matterId", RunArgumentType.RecordId)],
            "many" => Enumerable.Range(0, 33).Select(i => new RunArgumentDeclaration($"a{i}", RunArgumentType.Text)),
            _ => [new(kind, RunArgumentType.Text)],
        };

        var declare = () => new RunArgumentSchema(RunArgumentSources.Workflow, arguments);

        declare.Should().Throw<ArgumentException>();
    }

    // ---- declarations: Start node and Action input schema -------------------------------------------------------------------------------

    [Fact(DisplayName = "061 Start node: 'arguments' declares names on the global allow-list; a text key may narrow; a name off the list is refused, never widened")]
    public void StartNode_Declares_OnlyNarrowing()
    {
        var nodes = new[]
        {
            new PlaybookNodeDto
            {
                Id = Guid.NewGuid(), SprkExecutortype = ExecutorType.Start, IsActive = true,
                ConfigJson = """{"arguments":[{"name":"matterId","required":true},{"name":"timeWindowHours","type":"integer"},{"name":"currentGrade","type":"integer"},{"name":"notOnTheList","type":"text"}]}""",
            },
            new PlaybookNodeDto { Id = Guid.NewGuid(), SprkExecutortype = ExecutorType.AiAnalysis, IsActive = true },
        };

        var schema = RunArgumentDeclarations.FromStartNode(nodes, out var refused);

        schema.IsDeclared.Should().BeTrue();
        schema.DeclaredBy.Should().Be(RunArgumentSources.StartNode);
        schema.TryGet("matterId", out var matter).Should().BeTrue();
        matter.Type.Should().Be(RunArgumentType.RecordId);
        matter.EntityLogicalName.Should().Be("sprk_matter", "the entity comes from the global policy, not the node");
        matter.Required.Should().BeTrue();
        schema.TryGet("timeWindowHours", out var window).Should().BeTrue();
        window.Max.Should().Be(8760, "a typed key keeps the global policy's range");
        schema.TryGet("currentGrade", out var grade).Should().BeTrue();
        grade.Type.Should().Be(RunArgumentType.Integer, "a global text key may narrow to an integer");
        schema.TryGet("notOnTheList", out _).Should().BeFalse();
        refused.Should().Contain("notOnTheList");
    }

    [Fact(DisplayName = "061 Start node: a playbook with no Start node, or a Start node without 'arguments', is undeclared (unchanged behaviour)")]
    public void StartNode_Absent_IsUndeclared()
    {
        RunArgumentDeclarations.FromStartNode(
            [new PlaybookNodeDto { Id = Guid.NewGuid(), SprkExecutortype = ExecutorType.AiAnalysis, IsActive = true }], out _)
            .IsDeclared.Should().BeFalse();
        RunArgumentDeclarations.FromStartNode(
            [new PlaybookNodeDto { Id = Guid.NewGuid(), SprkExecutortype = ExecutorType.Start, IsActive = true, ConfigJson = "{}" }], out _)
            .IsDeclared.Should().BeFalse();
    }

    [Fact(DisplayName = "061 Action input schema: JSON-schema properties map to typed arguments; no 'properties' is undeclared; empty 'properties' declares none")]
    public void ActionSchema_Maps()
    {
        var schema = RunArgumentDeclarations.FromActionInputSchema(
            """{"type":"object","required":["matterId"],"properties":{"matterId":{"type":"string","format":"uuid","x-entity":"sprk_matter"},"count":{"type":"integer"},"flag":{"type":"boolean"},"due":{"type":"string","format":"date"},"code":{"type":"string","format":"uuid"},"note":{"type":"string","maxLength":40}}}""",
            out _);

        schema.DeclaredBy.Should().Be(RunArgumentSources.ActionSchema);
        schema.Arguments.Select(a => (a.Name, a.Type)).Should().BeEquivalentTo(new[]
        {
            ("matterId", RunArgumentType.RecordId), ("count", RunArgumentType.Integer), ("flag", RunArgumentType.Boolean),
            ("due", RunArgumentType.IsoDateTime), ("code", RunArgumentType.Token), ("note", RunArgumentType.Text),
        });
        schema.TryGet("matterId", out var matter).Should().BeTrue();
        matter.Required.Should().BeTrue();

        RunArgumentDeclarations.FromActionInputSchema(null, out _).IsDeclared.Should().BeFalse();
        RunArgumentDeclarations.FromActionInputSchema("""{"type":"object"}""", out _).IsDeclared.Should().BeFalse();
        var none = RunArgumentDeclarations.FromActionInputSchema("""{"type":"object","properties":{}}""", out _);
        none.IsDeclared.Should().BeTrue();
        none.Arguments.Should().BeEmpty();
    }

    // ---- sprk_inputcontextjson v1 -------------------------------------------------------------------------------------------------------

    [Fact(DisplayName = "061 v1: stores references and small values only; text is a length, never the value; reserved names never stored")]
    public void InputContext_V1_ReferencesOnly()
    {
        var matter = Guid.NewGuid();
        var document = Guid.NewGuid();
        var check = Check(Schema, new() { ["matterId"] = matter.ToString(), ["requestType"] = "7", ["urgent"] = "false", ["focus"] = ValueSentinel[..20] });

        var json = RunInputContext.Serialize([document], check.Arguments);

        json.Should().NotContain(ValueSentinel[..20]);
        var read = RunInputContext.Read(json);
        read.Version.Should().Be(1);
        read.DocumentIds.Should().Equal(document);
        read.DeclaredBy.Should().Be(RunArgumentSources.Workflow);
        read.Arguments["matterId"].Should().Be(new StoredRunArgument("recordId", "sprk_matter", matter.ToString("D"), null, null, null));
        read.Arguments["requestType"].Value.Should().Be("7");
        read.Arguments["urgent"].Value.Should().Be("false");
        read.Arguments["focus"].Should().Be(new StoredRunArgument("text", null, null, null, 20, null));

        var untyped = RunInputContext.Serialize([document], RunArguments.FromStringMap(new Dictionary<string, string>
        {
            ["userId"] = "x",
            ["onBehalfOf"] = "y",
            ["matterDescription"] = ValueSentinel,
        }));
        untyped.Should().NotContain("userId").And.NotContain("onBehalfOf").And.NotContain(ValueSentinel);
        RunInputContext.Read(untyped).Arguments["matterDescription"].Length.Should().Be(ValueSentinel.Length);
    }

    [Fact(DisplayName = "061 v0: a row from before 061 reads its documentIds, no arguments; blank or malformed reads empty (no backfill)")]
    public void InputContext_V0_ReadsAsBefore()
    {
        var document = Guid.NewGuid();

        var v0 = RunInputContext.Read(JsonSerializer.Serialize(new { documentIds = new[] { document } }));
        v0.Version.Should().Be(0);
        v0.DocumentIds.Should().Equal(document);
        v0.Arguments.Should().BeEmpty();
        v0.Review.Should().BeNull();

        RunInputContext.Read(null).Should().Be(StoredRunInput.Empty);
        RunInputContext.Read("{not json").DocumentIds.Should().BeEmpty();
        RunInputContext.Read("""{"documentIds":["not-a-guid"]}""").DocumentIds.Should().BeEmpty();
    }

    [Fact(DisplayName = "061 v1: past 16 KiB the arguments are left out (argumentsOmitted) and the document ids kept")]
    public void InputContext_TooLarge_OmitsArguments()
    {
        var documents = Enumerable.Range(0, 30).Select(_ => Guid.NewGuid()).ToArray();
        var map = Enumerable.Range(0, 32).ToDictionary(i => $"{new string('n', 60)}{i:00}", _ => "x");
        var big = Enumerable.Range(0, 400).Select(_ => Guid.NewGuid()).ToArray();

        RunInputContext.Read(RunInputContext.Serialize(documents, RunArguments.FromStringMap(map))).Arguments.Should().HaveCount(32);
        var omitted = RunInputContext.Serialize(big, RunArguments.FromStringMap(map));
        omitted.Should().Contain("\"argumentsOmitted\":true");
        RunInputContext.Read(omitted).DocumentIds.Should().Equal(big);
    }

    // ---- contracts-r2 review keys (coordinator 2026-12-10) ------------------------------------------------------------------------------

    /// <summary>contracts-r2's reader, as on its branch (PlaybookRunRecordStore.InputContext, read with JsonSerializerDefaults.Web).</summary>
    private sealed record ContractsR2InputContext(
        IReadOnlyList<Guid> DocumentIds, string? ReviewType = null, string? ReviewSide = null, string? ReviewOperation = null);

    [Fact(DisplayName = "061 review keys: a v1 row keeps reviewType/reviewSide/reviewOperation at the top level, same names and casing; both readers read them")]
    public void ReviewKeys_V1_ReadBack()
    {
        var document = Guid.NewGuid();
        var json = RunInputContext.Serialize(
            [document], RunArguments.FromStringMap(new Dictionary<string, string> { ["timeWindowHours"] = "24" }),
            new StoredReviewKeys("nda", "recipient", "markup"));

        var root = JsonNode.Parse(json)!.AsObject();
        root["reviewType"]!.GetValue<string>().Should().Be("nda");
        root["reviewSide"]!.GetValue<string>().Should().Be("recipient");
        root["reviewOperation"]!.GetValue<string>().Should().Be("markup");

        var read = RunInputContext.Read(json);
        read.Version.Should().Be(1);
        read.Review.Should().Be(new StoredReviewKeys("nda", "recipient", "markup"));
        read.Arguments["timeWindowHours"].Value.Should().Be("24");

        // contracts-r2's own reader (unknown members ignored) reads the v1 row unchanged.
        var theirs = JsonSerializer.Deserialize<ContractsR2InputContext>(json, new JsonSerializerOptions(JsonSerializerDefaults.Web))!;
        theirs.DocumentIds.Should().Equal(document);
        theirs.ReviewOperation.Should().Be("markup");
        theirs.ReviewType.Should().Be("nda");
        theirs.ReviewSide.Should().Be("recipient");
    }

    [Fact(DisplayName = "061 review keys: a current review-shaped (v0) row still reads all three; an unset key is not written")]
    public void ReviewKeys_V0_ReadBack()
    {
        var document = Guid.NewGuid();
        var v0 = JsonSerializer.Serialize(
            new ContractsR2InputContext([document], "msa", "customer", "markup"), new JsonSerializerOptions(JsonSerializerDefaults.Web));

        var read = RunInputContext.Read(v0);

        read.Version.Should().Be(0);
        read.DocumentIds.Should().Equal(document);
        read.Review.Should().Be(new StoredReviewKeys("msa", "customer", "markup"));

        var partial = RunInputContext.Serialize([document], null, new StoredReviewKeys("nda", null, null));
        partial.Should().Contain("\"reviewType\":\"nda\"").And.NotContain("reviewSide").And.NotContain("reviewOperation");
        RunInputContext.Serialize([document], null).Should().NotContain("review");
    }

    // ---- onBehalfOfScope (task 063f; mcp-r2's binding, 2026-12-11) ----------------------------------------------------------------------

    [Fact(DisplayName = "063f v1: onBehalfOfScope is a top-level member written only when the writer passes it (\"status\" or \"full\", last), kept past the size fallback; unset, the bytes are 061's; only the exact text reads back")]
    public void OnBehalfOfScope_V1_Pinned()
    {
        var document = Guid.NewGuid();
        var args = RunArguments.FromStringMap(new Dictionary<string, string> { ["timeWindowHours"] = "24" });
        var plain = RunInputContext.Serialize([document], args);

        plain.Should().NotContain(RunInputContext.OnBehalfOfScopeMember, "unset writes nothing: a person's run and every pre-063f caller");
        RunInputContext.Read(plain).OnBehalfOfScope.Should().BeNull();
        RunInputContext.Serialize([document], args, review: null, onBehalfOfScope: null).Should().Be(plain);

        var full = RunInputContext.Serialize([document], args, onBehalfOfScope: RunOnBehalfOfScope.Full);
        full.Should().Be(plain[..^1] + ",\"onBehalfOfScope\":\"full\"}");
        RunInputContext.Read(full).OnBehalfOfScope.Should().Be(RunOnBehalfOfScope.Full);
        RunInputContext.Read(full).Arguments["timeWindowHours"].Value.Should().Be("24");
        var status = RunInputContext.Serialize([document], args, onBehalfOfScope: RunOnBehalfOfScope.Status);
        status.Should().Be(plain[..^1] + ",\"onBehalfOfScope\":\"status\"}");
        RunInputContext.Read(status).OnBehalfOfScope.Should().Be(RunOnBehalfOfScope.Status);

        var big = Enumerable.Range(0, 400).Select(_ => Guid.NewGuid()).ToArray();
        var map = Enumerable.Range(0, 32).ToDictionary(i => $"{new string('n', 60)}{i:00}", _ => "x");
        var omitted = RunInputContext.Serialize(big, RunArguments.FromStringMap(map), onBehalfOfScope: RunOnBehalfOfScope.Full);
        omitted.Should().Contain("\"argumentsOmitted\":true");
        RunInputContext.Read(omitted).OnBehalfOfScope.Should().Be(RunOnBehalfOfScope.Full);

        foreach (var garbled in new[] { "\"FULL\"", "\" full\"", "\"yes\"", "1", "true", "null", "{\"v\":\"full\"}" })
        {
            RunInputContext.Read(plain[..^1] + $",\"onBehalfOfScope\":{garbled}}}").OnBehalfOfScope.Should().BeNull(garbled);
        }

        RunInputContext.Read(JsonSerializer.Serialize(new { documentIds = new[] { document } })).OnBehalfOfScope.Should().BeNull("a v0 row has none");
        RunArgumentNames.IsReserved("onBehalfOfScope").Should().BeTrue("a caller can never name an argument like the key");
    }

    // ---- REST execute: the same refusal as MCP ------------------------------------------------------------------------------------------

    [Fact(DisplayName = "061 REST: POST /execute with an argument the playbook declares as an Integer is 400 playbook.arguments.invalid; the value is not in the body; nothing runs")]
    public async Task Rest_Execute_ArgumentMismatch_Is400()
    {
        await using var host = await PlaybookRouteAuthorizationContractTests.PlaybookAuthHost.StartAsync();
        var playbookId = Guid.NewGuid();
        host.PublicPlaybook(playbookId);
        host.NodesWithConfig(playbookId,
            (ExecutorType.Start, """{"arguments":[{"name":"currentGrade","type":"integer","required":true}]}"""),
            (ExecutorType.AiAnalysis, "{}"));
        var documentId = host.ReadableDocument();

        var request = new HttpRequestMessage(HttpMethod.Post, $"/api/ai/playbooks/{playbookId}/execute")
        {
            Content = JsonContent.Create(new { documentIds = new[] { documentId }, parameters = new Dictionary<string, string> { ["currentGrade"] = ValueSentinel } }),
        };
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", "caller-token");
        request.Headers.Add(PlaybookAuthzTestAuthHandler.CallerHeader, PlaybookRunWorld.CallerOid);

        var response = await host.SendAsync(request);

        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        var body = await response.Content.ReadAsStringAsync();
        JsonNode.Parse(body)!["errorCode"]!.GetValue<string>().Should().Be(RunArgumentReasonCodes.Invalid);
        body.Should().Contain("currentGrade").And.NotContain(ValueSentinel);
        host.VerifyNothingRan();
    }

    // ---- Binding in-request run ---------------------------------------------------------------------------------------------------------

    private static Binding WithSchema(Binding binding) => binding with
    {
        InputSchemaJson = """{"type":"object","properties":{"windowDays":{"type":"integer"}}}""",
    };

    [Fact(DisplayName = "061 Binding: a declared Action's arguments reach the coded workflow as ArgumentsJson (typed)")]
    public async Task Binding_DeclaredArguments_ReachTheWorkflow()
    {
        await using var world = new BindingRunWorld();
        world.BindingAnswer = WithSchema(world.Binding);
        var matterId = world.WritableMatter();

        var started = await world.Runs.StartBindingRunAsCallerAsync(world.CallerContext(), "chat-summarize", "matter-summary", "sprk_matter", matterId,
            RunArguments.FromStringMap(new Dictionary<string, string> { ["windowDays"] = "30" }), CancellationToken.None);
        started.Outcome.Should().Be(PlaybookRunStartOutcome.Started);
        world.Workflow.Gate.SetResult();
        await world.RunFinished();

        world.Workflow.Calls.Single().Context.ArgumentsJson.Should().Be("""{"windowDays":30}""");
    }

    [Fact(DisplayName = "061 Binding: an argument that does not match the Action's schema is refused (ArgumentsInvalid); the workflow never runs")]
    public async Task Binding_Mismatch_IsRefused()
    {
        await using var world = new BindingRunWorld();
        world.BindingAnswer = WithSchema(world.Binding);
        var matterId = world.WritableMatter();

        var refused = await world.Runs.StartBindingRunAsCallerAsync(world.CallerContext(), "chat-summarize", "matter-summary", "sprk_matter", matterId,
            RunArguments.FromStringMap(new Dictionary<string, string> { ["windowDays"] = ValueSentinel }), CancellationToken.None);

        refused.Outcome.Should().Be(PlaybookRunStartOutcome.Refused);
        refused.Authorization!.Outcome.Should().Be(PlaybookRunAuthorizationOutcome.ArgumentsInvalid);
        refused.Authorization.ArgumentCheck!.ArgumentName.Should().Be("windowDays");
        world.Workflow.Calls.Should().BeEmpty();
    }

    // ---- the contract expresses intake's NDA steps (intake-r1 answers 2026-12-10) ------------------------------------------------------

    [WorkflowHost(WorkflowHost.BffRunner)]
    private sealed class NdaShapeProbe;

    [Fact(DisplayName = "061 contract: the NDA harness's steps, then Persist, Approve (PersonDecision, skippable) and Return, are a valid BffRunner Sequential definition")]
    public void NdaSteps_AreExpressible()
    {
        var harness = new NdaIntakeHarness(
            Uninitialized<Sprk.Bff.Api.Services.Intake.IntakeContentTextReader>(), Uninitialized<Sprk.Bff.Api.Infrastructure.Dataverse.RecordContainerResolver>(),
            Mock.Of<Sprk.Bff.Api.Infrastructure.Graph.ISpeFileOperations>(), Uninitialized<Sprk.Bff.Api.Services.Intake.Engine.IntakeEngineDispatcher>(),
            Uninitialized<Sprk.Bff.Api.Services.Intake.Engine.IntakeEngineStaging>(), Mock.Of<IAgreementAi>(),
            Mock.Of<Spaarke.Dataverse.IDocumentDataverseService>(), Mock.Of<Spaarke.Dataverse.IAnalysisDataverseService>(),
            Mock.Of<Spaarke.Dataverse.IGenericEntityService>(), Mock.Of<Sprk.Bff.Api.Services.Dataverse.IRecordOwnershipResolver>(),
            TimeProvider.System, NullLogger<NdaIntakeHarness>.Instance);

        var steps = harness.Steps
            .Select(s => new DurableStepDefinition(s.Name, s.External ? DurableStepKind.ExternalJob : DurableStepKind.Inline, s.Stage.ToString()))
            .Concat([
                new DurableStepDefinition("persist"),
                new DurableStepDefinition("approve", DurableStepKind.PersonDecision),
                new DurableStepDefinition("return"),
            ])
            .ToList();
        var arguments = new RunArgumentSchema(RunArgumentSources.Workflow, [new RunArgumentDeclaration("requestType", RunArgumentType.Integer)]);

        var definition = new DurableWorkflowDefinition(typeof(NdaShapeProbe), NdaIntakeHarness.HarnessKey, steps, arguments);

        definition.Host.Should().Be(WorkflowHost.BffRunner);
        definition.Shape.Should().Be(WorkflowShape.Sequential);
        definition.Waits.Should().BeEquivalentTo([DurableWaitKind.ExternalJob, DurableWaitKind.PersonDecision]);
        definition.Steps.Select(s => s.Name).Should().ContainInOrder("redline.repair", "outputs", "persist", "approve", "return");
        definition.Steps.Count(s => s.Kind == DurableStepKind.ExternalJob).Should().Be(3);

        // The approve step is skippable (ApprovalRequired = false): it completes with no wait; when it waits, the external id is the run.
        DurableStepOutcome.Completed().Kind.Should().Be(DurableStepOutcomeKind.Completed);
        var waiting = DurableStepOutcome.Waiting(DurableWaitKind.PersonDecision, Guid.NewGuid().ToString("D"));
        waiting.Kind.Should().Be(DurableStepOutcomeKind.Waiting);
        waiting.WaitKind.Should().Be(DurableWaitKind.PersonDecision);
    }

    [WorkflowHost(WorkflowHost.BffRunner, Shape = WorkflowShape.FanOut)]
    private sealed class BffFanOutProbe;

    private sealed class UndeclaredProbe;

    [Fact(DisplayName = "061 FR-26: a BFF-runner definition with fan-out, or a workflow with no [WorkflowHost], is refused at declaration")]
    public void Definition_RefusesWrongHost()
    {
        var steps = new[] { new DurableStepDefinition("one") };

        ((Action)(() => _ = new DurableWorkflowDefinition(typeof(BffFanOutProbe), "k", steps, RunArgumentSchema.Undeclared)))
            .Should().Throw<ArgumentException>().WithMessage("*Durable Task*");
        ((Action)(() => _ = new DurableWorkflowDefinition(typeof(UndeclaredProbe), "k", steps, RunArgumentSchema.Undeclared)))
            .Should().Throw<ArgumentException>().WithMessage("*[WorkflowHost]*");
        ((Action)(() => DurableStepOutcome.FanOut(["a", "b"]))).Should().NotThrow("the outcome exists for Durable Task workflows; the guard keeps it off the BFF runner");
    }

    private static T Uninitialized<T>() where T : class => (T)RuntimeHelpers.GetUninitializedObject(typeof(T));
}
