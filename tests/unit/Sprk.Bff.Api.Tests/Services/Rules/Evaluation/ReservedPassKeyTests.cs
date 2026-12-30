using System.Text.Json;
using FluentAssertions;
using Sprk.Bff.Api.Services.Jobs;
using Sprk.Bff.Api.Services.Rules.Evaluation;
using Sprk.Bff.Api.Services.Rules.Interactive;
using Sprk.Bff.Api.Tests.Shared.RulesFacts;
using Xunit;

namespace Sprk.Bff.Api.Tests.Services.Rules.Evaluation;

/// <summary>
/// Issue #4402: the evaluate job refuses the pass key reserved for the interactive commit, so a job never shares the commit's run id and
/// run row (the run lease of #4382 assumes they never do). The refusal is final (poisoned), and no run row is written.
/// </summary>
public class ReservedPassKeyTests
{
    private static readonly DateTime BaseDate = new(2026, 12, 1, 0, 0, 0, DateTimeKind.Utc);

    private static JobContract JobWithPassKey(EvaluationRig rig, string passKey)
    {
        var right = RulesFactTestSupport.RightIdOf("patent-us-continuation");
        var job = rig.JobFor(new EvaluateActionPayload(EvaluationRig.ActionId, right));
        job.Payload = JsonDocument.Parse(JsonSerializer.Serialize(new { actionEventId = EvaluationRig.ActionId, rightId = right, passKey }));
        return job;
    }

    [Fact(DisplayName = "#4402 must-fire: a job carrying the pass key 'interactive' is poisoned with the reserved code, and no run row is written")]
    public async Task Interactive_pass_key_is_refused_finally()
    {
        var rig = await EvaluationRig.CreateAsync();
        rig.Rows.AddAction(EvaluationRig.ActionId, "ZZ.NO.SUCH.TRIGGER", BaseDate);

        var outcome = await rig.Handler().ProcessAsync(JobWithPassKey(rig, InteractiveRulesService.PassKey), CancellationToken.None);

        outcome.Status.Should().Be(JobStatus.Poisoned);
        outcome.ErrorMessage.Should().Be(EvaluateActionJobHandler.PassKeyReservedCode);
        rig.Rows.Runs.Should().BeEmpty("a refused job never opens or shares a run row");
    }

    [Theory(DisplayName = "#4402 must-not-fire: the default key, a recalculation id and a key that only differs in case are not reserved")]
    [InlineData(EvaluateActionJobHandler.DefaultPassKey)]
    [InlineData("recalc:7f3c2a10-0000-4000-8000-000000000001")]
    [InlineData("Interactive")]
    public async Task Other_pass_keys_are_not_refused(string passKey)
    {
        var rig = await EvaluationRig.CreateAsync();
        rig.Rows.AddAction(EvaluationRig.ActionId, "ZZ.NO.SUCH.TRIGGER", BaseDate);

        var outcome = await rig.Handler().ProcessAsync(JobWithPassKey(rig, passKey), CancellationToken.None);

        outcome.ErrorMessage.Should().NotBe(EvaluateActionJobHandler.PassKeyReservedCode);
        rig.Rows.Runs.Should().NotBeEmpty("an accepted job opens its own run row");
    }

    [Fact(DisplayName = "#4402 producer side: CreateJob refuses the reserved pass key and accepts the default")]
    public void CreateJob_refuses_the_reserved_pass_key()
    {
        var right = RulesFactTestSupport.RightIdOf("patent-us-continuation");

        var refused = () => EvaluateActionJobHandler.CreateJob(new EvaluateActionPayload(EvaluationRig.ActionId, right, PassKey: InteractiveRulesService.PassKey), "corr");
        var accepted = () => EvaluateActionJobHandler.CreateJob(new EvaluateActionPayload(EvaluationRig.ActionId, right), "corr");

        refused.Should().Throw<ArgumentException>();
        accepted.Should().NotThrow();
    }
}
