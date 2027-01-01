using System.Text.Json;
using FluentAssertions;
using Sprk.Bff.Api.Services.Ai;
using Sprk.Bff.Api.Services.Ai.DurableWorkflows.Runner;
using Sprk.Bff.Api.Services.Ai.PublicContracts;
using Xunit;

namespace Sprk.Bff.Api.Tests.Domain.Ai.DurableRuns;

/// <summary>A workflow run's stored state, the references it accepts, and the workflows the runner takes (task 063h).</summary>
public sealed class DurableRunStateTests
{
    private static readonly Guid RunId = Guid.Parse("1a5e063f-0000-4000-8000-000000000001");
    private static readonly Guid Starter = Guid.Parse("5a5e063f-0000-4000-8000-0000000000b0");
    private static readonly Guid Document = Guid.Parse("7a5e063f-0000-4000-8000-0000000000aa");
    private static readonly DateTimeOffset Now = new(2027, 1, 1, 9, 0, 0, TimeSpan.Zero);

    [Fact(DisplayName = "063h state: a state with everything set has exactly these members, and reads back as it was")]
    public void Serialize_EverythingSet_HasExactlyTheseMembers()
    {
        var state = new DurableRunState(RunId, Starter, [Document]) { CancelRequestedOn = Now };
        state.BindArguments("aa11");
        state.RecordResult("read", new("file", $"durable-runs/{RunId:N}/read.json"));
        state.BeginExternalStep("engine", Now);
        state.Hold(new DurableRunHold("engine", "durable.step_contract", Now));
        ((IDurableRunState)state).Claim = new DurableRunClaim("owner", Now);
        ((IDurableRunState)state).Markers["next"] = "x";

        var json = state.Serialize(RunId);

        json.Should().Be((
            "{'version':1,'startedBy':'5a5e063f-0000-4000-8000-0000000000b0','documentIds':['7a5e063f-0000-4000-8000-0000000000aa'],'argumentsHash':'aa11',"
            + "'cancelRequestedOn':'2027-01-01T09:00:00+00:00','claim':{'owner':'owner','at':'2027-01-01T09:00:00+00:00'},"
            + "'held':{'stage':'engine','code':'durable.step_contract','at':'2027-01-01T09:00:00+00:00'},"
            + "'awaiting':{'step':'engine','since':'2027-01-01T09:00:00+00:00','dispatched':false},'completed':['read'],"
            + "'results':{'read':{'kind':'file','reference':'durable-runs/1a5e063f000040008000000000000001/read.json'}},"
            + "'attempts':{'engine':1},'markers':{'next':'x'}}").Replace('\'', '"'));
        DurableRunState.Parse(json, RunId).Serialize(RunId).Should().Be(json);
        DurableRunState.Parse(json, RunId).IsSound.Should().BeTrue();
    }

    [Theory(DisplayName = "063h state: blank, malformed, another shape or another version reads as unreadable, and is never written back")]
    [InlineData(null)]
    [InlineData("{")]
    [InlineData("{}")]
    [InlineData("""{"version":2,"startedBy":"5a5e063f-0000-4000-8000-0000000000b0"}""")]
    [InlineData("""{"version":1,"documentIds":"x"}""")]
    [InlineData("""{"version":1,"results":{"read":null}}""")]
    public void Parse_AnotherShape_IsUnreadable(string? json)
    {
        var state = DurableRunState.Parse(json, RunId);

        state.IsUnreadable.Should().BeTrue();
        state.IsSound.Should().BeFalse();
        FluentActions.Invoking(() => state.Serialize(RunId)).Should().Throw<InvalidOperationException>();
    }

    [Fact(DisplayName = "063h state: a state over the size limit is not written; another run's state is not written under this run")]
    public void Serialize_TooLongOrAnotherRun_Throws()
    {
        var state = new DurableRunState(RunId, Starter, [Document]);
        FluentActions.Invoking(() => state.Serialize(Guid.NewGuid())).Should().Throw<InvalidOperationException>();

        ((IDurableRunState)state).Markers["m"] = new string('x', DurableRunState.MaxLength);
        FluentActions.Invoking(() => DurableRunState.Codec.Serialize(state, RunId)).Should().Throw<Exception>();
    }

    [Theory(DisplayName = "063h reference: only a record id, or a file of this run named by its step or an id, is accepted, in one spelling")]
    [InlineData("record", "0a5e063f-0000-4000-8000-000000000009", true)]
    [InlineData("file", "durable-runs/{run}/read", true)]
    [InlineData("file", "durable-runs/{run}/read.json", true)]
    [InlineData("file", "durable-runs/{run}/0a5e063f000040008000000000000009.json", true)]
    [InlineData("record", "00000000-0000-0000-0000-000000000000", false)]
    [InlineData("record", "0a5e063f000040008000000000000009", false)]
    [InlineData("record", "durable-runs/{run}/read.json", false)]
    [InlineData("record", " 0a5e063f-0000-4000-8000-000000000009", false)]
    [InlineData("record", "0A5E063F-0000-4000-8000-000000000009", false)]
    [InlineData("file", "durable-runs/{run}/ 0a5e063f000040008000000000000009.json", false)]
    [InlineData("file", "0a5e063f-0000-4000-8000-000000000009", false)]
    [InlineData("Record", "0a5e063f-0000-4000-8000-000000000009", false)]
    [InlineData("text", "0a5e063f-0000-4000-8000-000000000009", false)]
    [InlineData("file", "durable-runs/0a5e063f000040008000000000000009/read.json", false)]
    [InlineData("file", "durable-runs/{run}/../0a5e063f000040008000000000000009/read.json", false)]
    [InlineData("file", "durable-runs/{run}/..", false)]
    [InlineData("file", "durable-runs/{run}/./read.json", false)]
    [InlineData("file", "durable-runs/{run}//read.json", false)]
    [InlineData("file", "durable-runs/{run}/", false)]
    [InlineData("file", "durable-runs/{run}/out/read.json", false)]
    [InlineData("file", "durable-runs\\{run}\\read.json", false)]
    [InlineData("file", "durable-runs/{run}/%2e%2e%2fread.json", false)]
    [InlineData("file", "durable-runs/{run}/read.json?sv=1", false)]
    [InlineData("file", "durable-runs/{run}/read.json#x", false)]
    [InlineData("file", "/durable-runs/{run}/read.json", false)]
    [InlineData("file", "https://x/durable-runs/{run}/read.json", false)]
    [InlineData("file", "DURABLE-RUNS/{run}/read.json", false)]
    [InlineData("file", "durable-runs/{run}/compare.json", false)]
    [InlineData("file", "durable-runs/{run}/Share Purchase Agreement.docx", false)]
    [InlineData("file", "durable-runs/{run}/{document}.json", false)]
    [InlineData("file", "", false)]
    public void Accepts_OneSpelling(string kind, string reference, bool accepted)
    {
        var value = reference.Replace("{run}", RunId.ToString("N"), StringComparison.Ordinal).Replace("{document}", Document.ToString("D"), StringComparison.Ordinal);

        DurableRunResultPointer.Accepts(RunId, "read", new(kind, value), [Document]).Should().Be(accepted);
    }

    [Fact(DisplayName = "063h registry: it holds the workflows of the BFF runner, found by their exact harness key")]
    public void Registry_FindsByHarnessKey()
    {
        var bff = new BffWorkflow("compare");
        var registry = new DurableWorkflowRegistry([bff, new OtherHostWorkflow("rules")]);

        registry.Find("wf:compare").Should().BeSameAs(bff);
        foreach (var key in new[] { null, "", "compare", "wf:Compare", "wf:", "wf:rules", "wf:compare " })
        {
            registry.Find(key).Should().BeNull(key);
        }
    }

    [Theory(DisplayName = "063h registry: two workflows of one key, and a workflow that declares a text or a record id, are refused at construction; the other argument types are taken")]
    [InlineData("duplicate", false)]
    [InlineData("duplicate-in-another-case", false)]
    [InlineData("key", false)]
    [InlineData("text", false)]
    [InlineData("record-id", false)]
    [InlineData("others", true)]
    public void Registry_Construction(string kind, bool accepted)
    {
        IDurableWorkflow[] workflows = kind switch
        {
            "duplicate" => [new BffWorkflow("compare"), new BffWorkflow("compare")],
            "duplicate-in-another-case" => [new BffWorkflow("compare"), new BffWorkflow("Compare")],
            "key" => [new BffWorkflow("a|b")],
            "text" => [new BffWorkflow("compare", new RunArgumentDeclaration("note", RunArgumentType.Text))],
            "record-id" => [new BffWorkflow("compare", new RunArgumentDeclaration("matter", RunArgumentType.RecordId) { EntityLogicalName = "sprk_matter" })],
            _ => [new BffWorkflow(
                "compare",
                new RunArgumentDeclaration("a", RunArgumentType.Token), new RunArgumentDeclaration("b", RunArgumentType.Integer),
                new RunArgumentDeclaration("c", RunArgumentType.Boolean), new RunArgumentDeclaration("d", RunArgumentType.IsoDateTime))],
        };

        var construct = () => new DurableWorkflowRegistry(workflows);

        if (accepted)
        {
            construct.Should().NotThrow();
        }
        else
        {
            construct.Should().Throw<InvalidOperationException>();
        }
    }

    [Theory(DisplayName = "063h codes: every code a run row can carry has its category")]
    [InlineData(DurableRunCodes.AccessRefused, PlaybookFailureCategories.Access)]
    [InlineData(DurableRunCodes.AccessNotChecked, PlaybookFailureCategories.Transient)]
    [InlineData(DurableRunCodes.ArgumentsNotReadable, PlaybookFailureCategories.Transient)]
    [InlineData(DurableRunCodes.ProcessingFailed, PlaybookFailureCategories.Transient)]
    [InlineData(DurableRunCodes.WorkflowDisabled, PlaybookFailureCategories.Configuration)]
    [InlineData(DurableRunCodes.StepContract, PlaybookFailureCategories.Configuration)]
    [InlineData(DurableRunCodes.ResultNotAccepted, PlaybookFailureCategories.Configuration)]
    [InlineData(DurableRunCodes.StateNotSound, PlaybookFailureCategories.Configuration)]
    [InlineData(DurableRunCodes.ArgumentsChanged, PlaybookFailureCategories.Configuration)]
    [InlineData(DurableRunCodes.RecordMismatch, PlaybookFailureCategories.Configuration)]
    public void FromCode_RunnerCodes(string code, string category) =>
        PlaybookFailureCategories.FromCode(code).Should().Be(category);

    [WorkflowHost(WorkflowHost.BffRunner)]
    private sealed class BffWorkflow(string key, params RunArgumentDeclaration[] arguments) : IDurableWorkflow
    {
        public DurableWorkflowDefinition Definition { get; } =
            new(typeof(BffWorkflow), key, [new("read")], new RunArgumentSchema("test", arguments));

        public Task<DurableStepOutcome> RunStepAsync(DurableStepDefinition step, DurableStepContext context, CancellationToken cancellationToken) =>
            throw new NotSupportedException();
    }

    [WorkflowHost(WorkflowHost.DurableTask)]
    private sealed class OtherHostWorkflow(string key) : IDurableWorkflow
    {
        public DurableWorkflowDefinition Definition { get; } = new(typeof(OtherHostWorkflow), key, [new("read")], RunArgumentSchema.Undeclared);

        public Task<DurableStepOutcome> RunStepAsync(DurableStepDefinition step, DurableStepContext context, CancellationToken cancellationToken) =>
            throw new NotSupportedException();
    }
}
