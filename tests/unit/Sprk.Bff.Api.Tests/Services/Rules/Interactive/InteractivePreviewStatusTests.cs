using System.Security.Claims;
using System.Text.Json;
using FluentAssertions;
using Spaarke.Rules.Evaluation;
using Sprk.Bff.Api.Services.Rules.Evaluation;
using Sprk.Bff.Api.Services.Rules.Facts;
using Sprk.Bff.Api.Services.Rules.Interactive;
using Sprk.Bff.Api.Tests.Services.Rules.Evaluation;
using Xunit;

namespace Sprk.Bff.Api.Tests.Services.Rules.Interactive;

/// <summary>spaarke-rules-engine-r1 task 408: the preview's explanation follows the caller's rights on the status columns.</summary>
public sealed class InteractivePreviewStatusTests
{
    private const string NotShown = "(value not shown)";
    private static readonly ClaimsPrincipal Caller = new(new ClaimsIdentity([new Claim("oid", "0b7d1f60-9c3a-4d21-8f5e-2a6b7c8d9e01")], "test"));

    /// <summary>Every answer that is not "may read".</summary>
    public static TheoryData<StatusRights> WithoutTheRights => new(Enum.GetValues<StatusRights>().Where(r => r != StatusRights.MayRead));

    private static async Task<InteractivePreviewResponse> PreviewAsync(StatusPreviewWorld world, InteractiveRulesService? service = null) =>
        (await (service ?? world.Service()).PreviewAsync(EvaluationRig.ActionId, new InteractivePreviewRequest(world.RightId), Caller, CancellationToken.None)).Value!;

    /// <summary>The items of the two rules that read the status facts.</summary>
    private static List<InteractiveIntentView> ReadingStatus(InteractivePreviewResponse preview) => preview.Intents.Where(i => StatusPreviewWorld.Rules.Contains(i.RuleKey)).ToList();

    private static string[] Lines(InteractiveIntentView intent) => intent.Explanation.Split('\n').Select(l => l.Trim()).ToArray();

    [Fact(DisplayName = "Status rights: a caller who may read the columns sees every value, in the facts read and in the update")]
    public async Task WithTheRights_EveryValueIsShown()
    {
        var world = await StatusPreviewWorld.CreateAsync();

        var preview = await PreviewAsync(world);

        ReadingStatus(preview).Select(i => i.Kind).Distinct().Should().BeEquivalentTo("CreateTask", "UpdateField");
        foreach (var intent in ReadingStatus(preview))
        {
            // The Task's rule is evaluated after the update, so the stage it reads is the updated one.
            Lines(intent).Should().Contain(StatusPreviewWorld.FactsRead.Select(f =>
                $"- {f} = {(intent.Kind == "CreateTask" && f == "asset.status.stageCode" ? StatusPreviewWorld.NewStage : StatusPreviewWorld.ValueOf(f))}")).And.NotContain(l => l.Contains(NotShown));
        }

        Lines(preview.Intents.Single(i => i.Kind == "UpdateField")).Should().Contain("Set asset.status.stageCode to the code " + StatusPreviewWorld.NewStage);
    }

    [Theory(DisplayName = "Status rights: a caller who may not read them, or for whom that is not answered, sees the names with one fixed text; the rest is the same, line for line")]
    [MemberData(nameof(WithoutTheRights))]
    public async Task WithoutTheRights_NoValueIsShown(StatusRights rights)
    {
        var world = await StatusPreviewWorld.CreateAsync();
        var whole = await PreviewAsync(world);
        world.Rights = rights;

        var preview = await PreviewAsync(world);

        JsonSerializer.Serialize(preview).Should().NotContain("ZZ_", "no value is anywhere in the answer");
        Lines(preview.Intents.Single(i => i.Kind == "UpdateField")).Should().Contain("Set asset.status.stageCode to " + NotShown);
        foreach (var (intent, full) in preview.Intents.Zip(whole.Intents))
        {
            Lines(intent).Should().Equal(Lines(full).Select(l => l.StartsWith("- asset.status.", StringComparison.Ordinal) || l.StartsWith("- asset.parent.", StringComparison.Ordinal)
                ? l[..(l.IndexOf('=') + 2)] + NotShown
                : l.Replace("the code " + StatusPreviewWorld.NewStage, NotShown)));
            (intent with { Explanation = full.Explanation }).Should().Be(full);
        }
    }

    [Theory(DisplayName = "Status rights: the explanation follows them for every value")]
    [MemberData(nameof(WithoutTheRights))]
    public async Task WithoutTheRights_SetAndEmptyLookTheSame(StatusRights rights)
    {
        var world = await StatusPreviewWorld.CreateAsync();
        world.Facts = _ => FactValue.Null;
        ReadingStatus(await PreviewAsync(world)).Should().NotBeEmpty().And.OnlyContain(i => i.Explanation.Contains("- asset.status.lifecycle = (does not apply)"), "the control: with the rights they differ");
        world.Rights = rights;

        var empty = await PreviewAsync(world);
        world.Facts = StatusPreviewWorld.Set;
        var set = await PreviewAsync(world);

        set.Intents.Should().Equal(empty.Intents);
        JsonSerializer.Serialize(set.Diagnostics).Should().Be(JsonSerializer.Serialize(empty.Diagnostics));
    }

    [Theory(DisplayName = "Status rights: the diagnostics follow them too")]
    [MemberData(nameof(WithoutTheRights))]
    public async Task WithoutTheRights_TheDiagnosticsAreTheSame(StatusRights rights)
    {
        var world = await StatusPreviewWorld.CreateAsync();
        world.RecordGrant();
        async Task<string> AtStageAsync(FactValue stage, StatusRights asked)
        {
            world.Rights = asked;
            world.Facts = fact => fact == "asset.status.stageCode" ? stage : FactValue.Null;
            var preview = await PreviewAsync(world);
            preview.Intents.Should().BeEmpty();
            preview.Diagnostics[0].Should().Be(InteractiveDiagnosticView.CallerScopedFacts);
            return JsonSerializer.Serialize(preview.Diagnostics);
        }

        // The control: with the rights both reasons are said.
        (await AtStageAsync(FactValue.Null, StatusRights.MayRead)).Should().Contain("MissingFact\"").And.Contain("asset.status.stageCode");
        (await AtStageAsync(FactValue.OfText("ABANDONED"), StatusRights.MayRead)).Should().Contain("NotStarted");

        var empty = await AtStageAsync(FactValue.Null, rights);
        var other = await AtStageAsync(FactValue.OfText("ABANDONED"), rights);

        empty.Should().Be(other).And.NotContain("asset.status.").And.NotContain("NotStarted");
    }

    [Fact(DisplayName = "Status rights: a service that cannot tell who the caller is shows no value")]
    public async Task WithoutAResolver_NoValueIsShown()
    {
        var world = await StatusPreviewWorld.CreateAsync();
        var service = new InteractiveRulesService(world.Rig.Rows.Service, world, world.Rig.Store.Store, world.Rig.Executor, world.Rig.Recorder, world.Rig.Time,
            Microsoft.Extensions.Logging.Abstractions.NullLogger<InteractiveRulesService>.Instance);

        JsonSerializer.Serialize(await PreviewAsync(world, service)).Should().Contain(NotShown).And.NotContain("ZZ_");
    }

    [Fact(DisplayName = "Status rights: they are asked once for a preview, whatever it holds")]
    public async Task TheRights_AreAskedOnce()
    {
        var world = await StatusPreviewWorld.CreateAsync();

        (await PreviewAsync(world)).Intents.Should().HaveCountGreaterThan(1);

        world.Asked.Should().Be(1);
    }

    [Fact(DisplayName = "Status rights: a preview can be committed with and without them")]
    public async Task ThePlanAndItsCommit_AreTheSame()
    {
        var world = await StatusPreviewWorld.CreateAsync();
        var whole = await PreviewAsync(world);
        world.Rights = StatusRights.MayNotRead;
        var preview = await PreviewAsync(world);
        world.Rig.Executor.Result = new PlanExecutionResult(PlanExecutionState.Executed, null, []);

        var commit = await world.Service().CommitAsync(
            EvaluationRig.ActionId, new InteractiveCommitRequest(world.RightId, preview.PlanHash, null, preview.AsOfDate), Caller, "corr", CancellationToken.None);

        preview.PlanHash.Should().Be(whole.PlanHash);
        commit.Refusal.Should().BeNull();
        commit.Value!.PlanHash.Should().Be(whole.PlanHash);
        var executed = world.Rig.Executor.Requests.Should().ContainSingle().Subject.Plan;
        executed.Intents.Where(i => StatusPreviewWorld.Rules.Contains(i.Rule.RuleKey)).Should().NotBeEmpty().And.OnlyContain(i => i.Trace.Facts.Any(f => f.Name == "asset.status.lifecycle" && f.Value == StatusPreviewWorld.ValueOf(f.Name)), "the plan keeps its values");
    }
}
