using FluentAssertions;
using Microsoft.Xrm.Sdk;
using Spaarke.Rules.Plans;
using Sprk.Bff.Api.Services.Rules.Evaluation;
using Sprk.Bff.Api.Services.Rules.Execution;
using Sprk.Bff.Api.Services.Rules.Execution.Outcomes.Events;
using Sprk.Bff.Api.Services.Rules.Execution.Outcomes.Notify;
using Sprk.Bff.Api.Tests.TestInfrastructure;
using Xunit;

namespace Sprk.Bff.Api.Tests.Services.Rules.Execution;

/// <summary>
/// spaarke-rules-engine-r1 task 405ah (D1, D-1): the ids and keys the server makes for a renewal period as they are stored, written out. A right without a closing
/// keeps every one of them byte for byte: stored rows are found by them. If a value here changes, stored rows are no longer found; never change the value to fit the
/// code. The values were computed outside this code. The member keys and intent ids of a plan are in <c>Spaarke.Rules.Tests</c>, <c>StoredKeyExamplesTests</c>, and
/// the two here are among them.
/// </summary>
public sealed class StoredServerKeyExamplesTests
{
    private const string Rule = "US-PAT-MAINTENANCE";
    private const string ClaimId = "sha256:ef54fc6c15386ed3a6c3dd3e7ac201f0ad39aa364026ed260b3b1f0a1885ead0";
    private const string DueId = "sha256:473d9b2c1db5308d83d5a82522da46c89f35d81a1064e7c01be0343b61b63e8c";
    private const string FeePaid = "US.PAT.MAINT.FEE.PAID";
    private const string CompletionKey = "sha256:82c80cbaacd1507ab422f8b7acecc9afaa27c447d3bef80551969579de127c6e";

    private static readonly Guid Action = Guid.Parse("40900000-0000-4000-8000-000000000001");
    private static readonly Guid Right = Guid.Parse("22222222-2222-4222-8222-222222222222");
    private static readonly Guid Task = Guid.Parse("11111111-1111-4111-8111-1111111111ab");
    private static readonly Guid Person = Guid.Parse("44444444-4444-4444-8444-444444444444");
    private static readonly Guid App = Guid.Parse("55555555-5555-4555-8555-555555555555");

    [Fact(DisplayName = "405ah: the key of a period's completion Action is the stored one, and it is read as a period's")]
    public void TheCompletionActionKey_IsTheStoredOne()
    {
        CompletionActionKey.For(Right, FeePaid, 4).Should().Be(CompletionKey);
        CompletionRegarding.IsPeriodKey(CompletionKey, Right, FeePaid).Should().BeTrue();
    }

    [Fact(DisplayName = "405ah: the run ids are the stored ones: the evaluation of an Action, and the recorder of a completion Action")]
    public void TheRunIds_AreTheStoredOnes()
    {
        RunRecorder.RunIdFor(Action, Right, EvaluateActionJobHandler.DefaultPassKey).Should().Be(Guid.Parse("fc2062c9-14b9-5fd5-a21e-d4ffe7908a17"));
        CompletionActionKey.RunIdFor(CompletionKey, Task.ToString("D")).Should().Be(Guid.Parse("bcb478b1-aaec-e6a4-80a5-b30369dd200d"));
    }

    [Fact(DisplayName = "405ah: the id of a notice about a period's Task is the stored one")]
    public void TheNoticeId_IsTheStoredOne() =>
        NotifyHandler.OutboxRowIdFor(DueId, Person).Should().Be(Guid.Parse("6883cdde-22df-52a6-a648-03ee9e8836ab"));

    [Fact(DisplayName = "405ah: a stored due Task is verified under its stored seal and bound to its Action, rule and member")]
    public void AStoredTask_IsVerified()
    {
        var row = StoredRow(DueId, "period:4/due", "v1:sha256:88f6b8ad4e9e9a3aeb977e6e5748fa26a2349d8f718dd0b4ee106b707ee11910");
        row[CreateTaskHandler.TypeCodeColumn] = "PAT.MAINT.FEE";
        row[EngineEventRegardingLock.RightColumn] = new EntityReference("sprk_ipright", Right);
        row[EngineEventColumns.OfficeTimeZone] = "America/New_York";

        var verified = EngineRowSeal.Verify(row, App).Verified;

        verified.Should().NotBeNull();
        EngineTaskRow.CreatingVersionOf(verified!, Action).Should().Be(1);
        RenewalTaskMember.DueOrGracePeriodOf(verified!.MemberKey).Should().Be(4);
    }

    [Fact(DisplayName = "405ah: a stored claim of a period is bound to its Action, rule and member")]
    public void AStoredClaim_IsBound()
    {
        var verified = StoredRow(ClaimId, "period:4", null).Sealed().Verified(App);

        EngineTaskRow.CreatingVersionOf(verified, Action, IntentKind.RaiseRenewal).Should().Be(1);
        RenewalTaskMember.ClaimPeriodOf(verified.MemberKey).Should().Be(4);
    }

    private static Entity StoredRow(string intentKey, string memberKey, string? seal) => new(EngineEventColumns.Table, Task)
    {
        [EngineEventColumns.Source] = new OptionSetValue(5),
        [EngineEventColumns.IntentKey] = intentKey,
        [EngineEventColumns.RuleKey] = Rule,
        [EngineEventColumns.RuleVersion] = "1",
        [EngineEventColumns.ReleaseId] = "2027.Q1",
        [EngineEventColumns.ContentHash] = "sha256:content",
        [EngineEventColumns.EngineRight] = new EntityReference(EngineEventColumns.EngineRightTable, Right),
        [EngineEventColumns.SourceAction] = new EntityReference(EngineEventColumns.Table, Action),
        [EngineEventColumns.MemberKey] = memberKey,
        [EngineEventColumns.EngineSeal] = seal,
        ["createdby"] = new EntityReference("systemuser", App),
    };
}
