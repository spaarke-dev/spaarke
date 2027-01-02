using System.Text.Json;
using FluentAssertions;
using Sprk.Bff.Api.Services.Jobs;
using Sprk.Bff.Api.Services.Rules.Evaluation;
using Sprk.Bff.Api.Services.Rules.Interactive;
using Sprk.Bff.Api.Services.Rules.Sweeps.RenewalCheck;
using Sprk.Bff.Api.Tests.Shared.RulesFacts;
using Xunit;

namespace Sprk.Bff.Api.Tests.Services.Rules.Evaluation;

/// <summary>
/// Issue #4402: the evaluate job refuses the pass key reserved for the interactive commit, so a job never shares the commit's run id and
/// run row (the run lease of #4382 assumes they never do), and (task 408b-2) the one of the row that keeps the Tasks a person left out. The refusal is final (poisoned), and no run row is written.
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

    [Theory(DisplayName = "#4402 must-fire: a job carrying a reserved pass key is poisoned with the reserved code, and no run row is written")]
    [InlineData(InteractiveRulesService.PassKey)]
    [InlineData(RunRecorder.TaskChoicePassKey)]
    public async Task Reserved_pass_key_is_refused_finally(string passKey)
    {
        var rig = await EvaluationRig.CreateAsync();
        rig.Rows.AddAction(EvaluationRig.ActionId, "ZZ.NO.SUCH.TRIGGER", BaseDate);

        var outcome = await rig.Handler().ProcessAsync(JobWithPassKey(rig, passKey), CancellationToken.None);

        outcome.Status.Should().Be(JobStatus.Poisoned);
        outcome.ErrorMessage.Should().Be(EvaluateActionJobHandler.PassKeyReservedCode);
        rig.Rows.Runs.Should().BeEmpty("a refused job never opens or shares a run row");
    }

    [Theory(DisplayName = "#4402 must-not-fire: the default key, a recalculation id and a key that only differs in case are not reserved")]
    [InlineData(EvaluateActionJobHandler.DefaultPassKey)]
    [InlineData("recalc:7f3c2a10-0000-4000-8000-000000000001")]
    [InlineData("Interactive")]
    [InlineData("Task-choice")]
    public async Task Other_pass_keys_are_not_refused(string passKey)
    {
        var rig = await EvaluationRig.CreateAsync();
        rig.Rows.AddAction(EvaluationRig.ActionId, "ZZ.NO.SUCH.TRIGGER", BaseDate);

        var outcome = await rig.Handler().ProcessAsync(JobWithPassKey(rig, passKey), CancellationToken.None);

        outcome.ErrorMessage.Should().NotBe(EvaluateActionJobHandler.PassKeyReservedCode);
        rig.Rows.Runs.Should().NotBeEmpty("an accepted job opens its own run row");
    }

    [Theory(DisplayName = "#4402 producer side: CreateJob refuses a reserved pass key and accepts the default")]
    [InlineData(InteractiveRulesService.PassKey)]
    [InlineData(RunRecorder.TaskChoicePassKey)]
    public void CreateJob_refuses_a_reserved_pass_key(string passKey)
    {
        var right = RulesFactTestSupport.RightIdOf("patent-us-continuation");

        var refused = () => EvaluateActionJobHandler.CreateJob(new EvaluateActionPayload(EvaluationRig.ActionId, right, PassKey: passKey), "corr");
        var accepted = () => EvaluateActionJobHandler.CreateJob(new EvaluateActionPayload(EvaluationRig.ActionId, right), "corr");

        refused.Should().Throw<ArgumentException>();
        accepted.Should().NotThrow();
    }

    private const string CheckKey = "rnwchk8:p001:0123456789abcdef0123456789abcdef:1";

    [Theory(DisplayName = "405o producer side: CreateJob refuses every key that starts as one of the renewal check, readable or not")]
    [InlineData(CheckKey)]
    [InlineData("rnwchk")]
    [InlineData("rnwchk-something-else")]
    public void CreateJob_refuses_a_key_of_the_renewal_check(string passKey)
    {
        var refused = () => EvaluateActionJobHandler.CreateJob(new EvaluateActionPayload(EvaluationRig.ActionId, Guid.NewGuid(), PassKey: passKey), "corr");

        refused.Should().Throw<ArgumentException>();
    }

    [Fact(DisplayName = "405o producer side: the renewal check's own factory writes the key, and the job is that of the key's run")]
    public void CreateCheckPassJob_writes_the_key()
    {
        var (right, family) = (Guid.NewGuid(), Guid.NewGuid());

        var job = EvaluateActionJobHandler.CreateCheckPassJob(EvaluationRig.ActionId, right, family, RenewalCheckPassKey.TryParse(CheckKey)!, "corr");

        job.Payload!.Deserialize<EvaluateActionPayload>(new JsonSerializerOptions(JsonSerializerDefaults.Web)).Should().Be(new EvaluateActionPayload(EvaluationRig.ActionId, right, family, CheckKey));
        (job.JobType, job.CorrelationId, job.MaxAttempts).Should().Be((EvaluateActionJobHandler.JobTypeName, "corr", JobContract.MaxDeliveryCount));
        job.IdempotencyKey.Should().Be(RunRecorder.KeyFor(RunRecorder.RunIdFor(EvaluationRig.ActionId, right, CheckKey)));
    }

    [Theory(DisplayName = "405o must-fire: a delivered job whose key starts as one of the renewal check and is none is poisoned with the reserved code, and no run row is written")]
    [InlineData("rnwchk")]
    [InlineData("rnwchk:p001:0123456789abcdef0123456789abcdef:1")]
    [InlineData("rnwchk8:p001:0123456789ABCDEF0123456789ABCDEF:1")]
    [InlineData("rnwchk8:p001:0123456789abcdef0123456789abcdef:0")]
    [InlineData("rnwchk100:p001:0123456789abcdef0123456789abcdef:1")]
    [InlineData("rnwchk8 p001")]
    public async Task Unreadable_check_keys_are_refused_finally(string passKey)
    {
        var rig = await EvaluationRig.CreateAsync();
        rig.Rows.AddAction(EvaluationRig.ActionId, "ZZ.NO.SUCH.TRIGGER", BaseDate);

        var outcome = await rig.Handler().ProcessAsync(JobWithPassKey(rig, passKey), CancellationToken.None);

        (outcome.Status, outcome.ErrorMessage).Should().Be((JobStatus.Poisoned, EvaluateActionJobHandler.PassKeyReservedCode));
        rig.Rows.Runs.Should().BeEmpty("a refused job never opens or shares a run row");
    }
}
