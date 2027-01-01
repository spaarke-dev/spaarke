using System.Reflection;
using FluentAssertions;
using Sprk.Bff.Api.Services.Ip.Renewals;
using Sprk.Bff.Api.Services.Rules.Evaluation;
using Sprk.Bff.Api.Services.Rules.Execution;
using Sprk.Bff.Api.Services.Rules.Execution.Core;
using Sprk.Bff.Api.Services.Rules.Execution.Outcomes.Events;
using Sprk.Bff.Api.Services.Rules.Execution.Outcomes.Ip;
using Sprk.Bff.Api.Services.Rules.Store;
using Sprk.Bff.Api.Services.Rules.Sweeps.RenewalCheck;
using Xunit;

namespace Sprk.Bff.Api.Tests.Services.Rules.Sweeps.RenewalCheck;

/// <summary>Task 405o: when a refused renewal period is attempted again, by its code, and how the attempts are counted.</summary>
public class RenewalAttemptRulesTests
{
    private static readonly Guid Action = Guid.Parse("405a0000-0000-4000-8000-000000000001");
    private static readonly Guid Right = Guid.Parse("405a0000-0000-4000-8000-000000000002");
    private static readonly RenewalCheckPassKey Key = RenewalCheckPassKey.Of(8, 1, "0123456789abcdef0123456789abcdef", 1)!;

    /// <summary>Every code of a refusal that passes. Closed.</summary>
    private static readonly string[] Passing =
    [
        IpRenewalPeriodRules.BusyCode,
        IpRenewalPeriodRules.LeaseLostCode,
        IpRenewalPeriodRules.ChangedCode,
        IpRenewalPeriodRules.StandingPendingCode,
        IpRenewalPeriodRules.UnavailableCode,
        IpRenewalPeriodRules.FamilyUnknownCode,
        IpRenewalPeriodRules.ReinstatementUnavailableCode,
        ExecutorCodes.RenewalLeaseUnavailable,
        ExecutorCodes.RenewalInputsUnavailable,
        ExecutorCodes.PeriodTasksUnread,
        ExecutorCodes.TaskChoiceUnavailable,
        ExecutorCodes.ClaimFault,
        EvaluateActionJobHandler.FamilyUnreadableCode,
        PlanExecutor.OfficeZoneCalendarsUnavailableCode,
        RaiseRenewalHandler.Codes.RowUnavailable,
        RaiseRenewalHandler.Codes.MistakeUnavailable,

        // What the evaluation job ends a run with after a fault that it tries again itself.
        EvaluateActionJobHandler.RunFaultCode,
        EvaluateActionJobHandler.FactsFaultCode,
        EvaluateActionJobHandler.SettingsUnavailableCode,
        EvaluateActionJobHandler.SubjectStateUnavailableCode,
        EvaluateActionJobHandler.BaseDateUnavailableCode,
        EvaluateActionJobHandler.CandidateUnavailableCode,
        EvaluateActionJobHandler.ReleaseNoneCode,
        EvaluateActionJobHandler.ReleasePendingCode,
        EvaluateActionJobHandler.ReleaseUnavailableCode,
        ReleaseImportErrors.UnknownMarker,
        TaskMissedRegardingCodes.Unavailable,
        CompletionRegardingCodes.Unavailable,
        EngineOpenBlockCodes.Unavailable,
        EvaluateActionJobHandler.ExecutorFaultCode,
        EvaluateActionJobHandler.ExecutorFailedCode,
        EngineEventCreator.EventTypeReadFailedCode,
    ];

    /// <summary>Every code the evaluation job ends a run with and does not try again.</summary>
    private static readonly string[] Final =
    [
        EvaluateActionJobHandler.CandidateMismatchCode,
        EvaluateActionJobHandler.ActionIncompleteCode,
        EvaluateActionJobHandler.BaseDateMismatchCode,
        EvaluateActionJobHandler.FactsNotConfiguredCode,
        EvaluateActionJobHandler.FactsContractVersionCode,
        EvaluateActionJobHandler.EngineFaultCode,
        EvaluateActionJobHandler.PlanLostCode,
        EvaluateActionJobHandler.PlanTooLargeCode,
        .. CodesOf(typeof(TaskMissedRegardingCodes)).Except([TaskMissedRegardingCodes.Unavailable]),
        .. CodesOf(typeof(CompletionRegardingCodes)).Except([CompletionRegardingCodes.Unavailable]),
        .. CodesOf(typeof(EngineOpenBlockCodes)).Except([EngineOpenBlockCodes.Unavailable]),
    ];

    private static IEnumerable<string> CodesOf(Type codes) =>
        codes.GetFields(BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public).Where(f => f.IsLiteral).Select(f => (string)f.GetRawConstantValue()!);

    public static IEnumerable<object[]> PassingCodes => Passing.Select(c => new object[] { c });

    public static IEnumerable<object[]> FinalCodes => Final.Select(c => new object[] { c });

    [Fact(DisplayName = "405o: the refusals that are attempted again on a later day are these and no other")]
    public void ThePassingRefusals() =>
        RenewalAttemptRules.ByCode.Where(c => c.Value == RenewalNextAttempt.OnceADay).Select(c => c.Key).Should().BeEquivalentTo(Passing);

    [Theory(DisplayName = "405o: a run that ended with a code its job does not try again is for a person")]
    [MemberData(nameof(FinalCodes))]
    public void AFinalFailure(string code)
    {
        RenewalAttemptRules.NextOf(code).Should().Be(RenewalNextAttempt.ByAPerson);
        RenewalAttemptRules.MayRepeat(code, 1).Should().BeFalse();
    }

    [Theory(DisplayName = "405o: a passing refusal is attempted again on a later day, three real attempts at most, and is shown from its first repeat")]
    [MemberData(nameof(PassingCodes))]
    public void APassingRefusal(string code)
    {
        RenewalAttemptRules.NextOf(code).Should().Be(RenewalNextAttempt.OnceADay);
        if (RenewalAttemptRules.IsOfTheFamily(code))
            return;
        Enumerable.Range(1, 4).Select(real => RenewalAttemptRules.MayRepeat(code, real)).Should().Equal(true, true, false, false);
        Enumerable.Range(1, 4).Select(real => RenewalAttemptRules.IsShown(code, real)).Should().Equal(false, true, true, true);
    }

    [Fact(DisplayName = "405o: a refusal for the right's family is attempted again once a day however often it came, and shows nobody the period; only its two codes are of that kind")]
    public void ARefusalForTheFamily()
    {
        string[] codes = [IpRenewalPeriodRules.FamilyUnknownCode, EvaluateActionJobHandler.FamilyUnreadableCode];

        RenewalAttemptRules.ByCode.Keys.Where(RenewalAttemptRules.IsOfTheFamily).Should().BeEquivalentTo(codes);
        RenewalAttemptRules.IsOfTheFamily(null).Should().BeFalse();
        foreach (var code in codes)
        {
            RenewalAttemptRules.NextOf(code).Should().Be(RenewalNextAttempt.OnceADay);
            new[] { 1, 3, 50 }.Should().OnlyContain(real => RenewalAttemptRules.MayRepeat(code, real) && !RenewalAttemptRules.IsShown(code, real));
        }
    }

    [Theory(DisplayName = "405o: a check pass ended for the right's family only when its own trusted run failed with one of the two codes; everything else is a real attempt")]
    [InlineData("as it ends", true)]
    [InlineData("while it was read", true)]
    [InlineData("only its execution has the code", true)]
    [InlineData("another code", false)]
    [InlineData("not failed", false)]
    [InlineData("a person changed the row", false)]
    [InlineData("a run of another attempt", false)]
    public void APassThatEndedForTheFamily(string what, bool isOfTheFamily)
    {
        var passKey = (what == "a run of another attempt" ? RenewalCheckPassKey.Of(Key.Planner, Key.Period, Key.Fingerprint, 2)! : Key).ToString();
        var status = what == "not failed" ? RulesRunStatus.InProgress : RulesRunStatus.Failed;
        var state = new RulesRunState
        {
            RunId = RunRecorder.RunIdFor(Action, Right, passKey),
            ActionEventId = Action,
            RightId = Right,
            PassKey = passKey,
            Status = status,
            ErrorCode = what switch
            {
                "only its execution has the code" => null,
                "while it was read" => EvaluateActionJobHandler.FamilyUnreadableCode,
                "another code" => IpRenewalPeriodRules.UnavailableCode,
                _ => IpRenewalPeriodRules.FamilyUnknownCode,
            },
            Execution = what == "only its execution has the code" ? new RunExecution(nameof(PlanExecutionState.Executed), IpRenewalPeriodRules.FamilyUnknownCode) : null,
        };

        RenewalAttemptRules.EndedForTheFamily(
            new StoredRun(status, state, "1", what == "a person changed the row" ? RunIntegrity.Unverified : RunIntegrity.Intact), Action, Right, Key).Should().Be(isOfTheFamily);
    }

    [Theory(DisplayName = "405o: a refusal that waits for something is not repeated for the same fingerprint")]
    [InlineData(IpRenewalPeriodRules.RightClosedCode, nameof(RenewalNextAttempt.WhenTheRightIsOpen), false)]
    [InlineData(EvaluateActionJobHandler.SubjectInactiveCode, nameof(RenewalNextAttempt.WhenTheRightIsOpen), false)]
    [InlineData(IpRenewalPeriodRules.PeriodNotOpenCode, nameof(RenewalNextAttempt.WhenTheInputsChange), false)]
    [InlineData(IpRenewalPeriodRules.ScopeOffCode, nameof(RenewalNextAttempt.WhenTheScopeChanges), false)]
    [InlineData(IpRenewalPeriodRules.OwnerUnresolvedCode, nameof(RenewalNextAttempt.WhenTheFindingIsCompleted), true)]
    public void ARefusalThatWaits(string code, string next, bool shown)
    {
        RenewalAttemptRules.NextOf(code).ToString().Should().Be(next);
        RenewalAttemptRules.MayRepeat(code, 1).Should().BeFalse();
        RenewalAttemptRules.IsShown(code, 1).Should().Be(shown);
    }

    [Theory(DisplayName = "405o: a refusal that stays is for a person, and so is a code the table does not name, a warning, and no code")]
    [InlineData(IpRenewalPeriodRules.RightUnavailableCode, true)]
    [InlineData(IpRenewalPeriodRules.PeriodRecordedCode, true)]
    [InlineData(IpRenewalPeriodRules.AfterAbandonCode, true)]
    [InlineData(IpRenewalPeriodRules.IdForeignCode, true)]
    [InlineData(IpRenewalPeriodRules.PayloadInvalidCode, true)]
    [InlineData(IpRenewalPeriodRules.DesignItemUnsupportedCode, true)]
    [InlineData(ExecutorCodes.ClaimHolderUnverified, true)]
    [InlineData(ExecutorCodes.HandlerFault, false)]
    [InlineData(ExecutorCodes.CompensationFault, false)]
    [InlineData(ExecutorCodes.UnknownKind, false)]
    [InlineData(ExecutorCodes.AlternativeMissing, false)]
    [InlineData(ExecutorCodes.PeriodDecisionMomentMissing, false)]
    [InlineData(IpRenewalPeriodRules.ClosedPeriodReplannedCode, false)]
    [InlineData("ip_renewal.a_code_of_a_later_version", false)]
    [InlineData("IP_RENEWAL.BUSY", false)]
    [InlineData(null, false)]
    public void ARefusalForAPerson(string? code, bool named)
    {
        RenewalAttemptRules.NextOf(code).Should().Be(RenewalNextAttempt.ByAPerson);
        (code is not null && RenewalAttemptRules.ByCode.ContainsKey(code)).Should().Be(named);
        RenewalAttemptRules.MayRepeat(code, 1).Should().BeFalse();
        RenewalAttemptRules.IsShown(code, 1).Should().BeTrue();
    }

    [Fact(DisplayName = "405o: passes that applied nothing use a number and are no real attempts; the next number is one above the highest, and after the ninth there is none")]
    public void TheCount()
    {
        RenewalAttemptRules.Count([]).Should().Be(new RenewalAttemptCount(0, 0));
        RenewalAttemptRules.Count([]).Next.Should().Be(1);

        var afterThreeOfNothing = RenewalAttemptRules.Count([(1, true), (2, true), (3, true), (4, false)]);
        (afterThreeOfNothing.Real, afterThreeOfNothing.Next).Should().Be((1, 5), "the refusal of the fourth pass is real attempt 1");
        RenewalAttemptRules.MayRepeat(IpRenewalPeriodRules.BusyCode, afterThreeOfNothing.Real).Should().BeTrue();

        RenewalAttemptRules.Count([(5, false), (2, true)]).Should().Be(new RenewalAttemptCount(5, 1), "a number is not used again when a lower one has no run");
        RenewalAttemptRules.Count([(8, true)]).Next.Should().Be(9);
        RenewalAttemptRules.Count([(9, true)]).Next.Should().BeNull();
    }

    [Theory(DisplayName = "405o: a pass applied nothing only when its own trusted, finished run says so with the code of that; everything else is a real attempt")]
    [InlineData("as it ends", true)]
    [InlineData("no code", false)]
    [InlineData("another code", false)]
    [InlineData("another state", false)]
    [InlineData("nothing executed", false)]
    [InlineData("not finished", false)]
    [InlineData("a person changed the row", false)]
    [InlineData("a run of another attempt", false)]
    [InlineData("a run of another Action", false)]
    [InlineData("a run of another right", false)]
    public void APassThatAppliedNothing(string run, bool nothing)
    {
        const string State = EvaluateActionJobHandler.NothingToExecute;
        const string Code = EvaluateActionJobHandler.CheckPassNotCurrentCode;
        var passKey = Key.ToString();
        var (action, right) = (run == "a run of another Action" ? Guid.NewGuid() : Action, run == "a run of another right" ? Guid.NewGuid() : Right);
        if (run == "a run of another attempt")
            passKey = RenewalCheckPassKey.Of(Key.Planner, Key.Period, Key.Fingerprint, 2)!.ToString();
        var status = run == "not finished" ? RulesRunStatus.InProgress : RulesRunStatus.CompletedWithDiagnostics;
        var state = new RulesRunState
        {
            RunId = RunRecorder.RunIdFor(action, right, passKey),
            ActionEventId = action,
            RightId = right,
            PassKey = passKey,
            Status = status,
            Execution = run switch
            {
                "no code" => new RunExecution(State),
                "another code" => new RunExecution(State, "rules.run.another"),
                "another state" => new RunExecution(nameof(PlanExecutionState.Executed), Code),
                "nothing executed" => null,
                _ => new RunExecution(State, Code),
            },
        };

        RenewalAttemptRules.AppliedNothing(
            new StoredRun(status, state, "1", run == "a person changed the row" ? RunIntegrity.Unverified : RunIntegrity.Intact), Action, Right, Key).Should().Be(nothing);
    }

    [Fact(DisplayName = "405o: the code of a pass that is not current is its own, and fits the run's column")]
    public void TheCode() => EvaluateActionJobHandler.CheckPassNotCurrentCode.Should().Be("rules.run.check_pass_not_current").And.Match(c => c.Length <= 50);
}
