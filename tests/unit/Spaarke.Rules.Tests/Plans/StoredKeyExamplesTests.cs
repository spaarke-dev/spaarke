using System.Text.Json;
using System.Text.Json.Nodes;
using Spaarke.Rules.Evaluation;
using Spaarke.Rules.Plans;
using Spaarke.Rules.Tests.Evaluation.Cycles;
using Spaarke.Rules.Tests.Evaluation.Fixtures;
using Xunit;

namespace Spaarke.Rules.Tests.Plans;

/// <summary>
/// Task 405ah (D1, D-1): the member keys and the intent ids of a renewal period as they are stored, written out. A right without a closing keeps every one of them
/// byte for byte: stored rows are found by them. If a value here changes, stored rows are no longer found; never change the value to fit the code. The ids were
/// computed outside this code, from the canonical text of <see cref="IntentId"/>. The keys the server adds are in <c>Sprk.Bff.Api.Tests</c>, <c>StoredServerKeyExamplesTests</c>.
/// </summary>
public sealed class StoredKeyExamplesTests
{
    private const string Action = "40900000-0000-4000-8000-000000000001";

    private static readonly InstructionLevelCases.Period Fourth = new(4, "2026-06-02", new("ASK", "DEFAULT", null, InstructionLevelCases.Undecided));

    /// <summary>One line for each member kind: the claim of the period, its three Tasks and its do-not-pay record.</summary>
    private const string Claim = "RaiseRenewal period:4 sha256:ef54fc6c15386ed3a6c3dd3e7ac201f0ad39aa364026ed260b3b1f0a1885ead0";
    private const string Instruction = "CreateTask period:4/instruction sha256:1b35c624761ffb30aa367698c5b14c764e4378cc78c064ecbb20f2f9cc0d4616";
    private const string Due = "CreateTask period:4/due sha256:473d9b2c1db5308d83d5a82522da46c89f35d81a1064e7c01be0343b61b63e8c";
    private const string Grace = "CreateTask period:4/grace sha256:1a37cc6f4526fc23e9b44f9741ea23d301d0555fce463f5cc351c40a9f4313a6";
    private const string DoNotPay = "CreateTask period:4/do-not-pay sha256:a426903af80756833da9c685d6620104ce5dc0a8d8e6d6f8394c127f3a1de148";

    [Theory(DisplayName = "405ah: a right without a closing keeps every member key and intent id, byte for byte")]
    [InlineData("ASK", new[] { Claim, Instruction, Due, Grace })]
    [InlineData("DO_NOT_RENEW", new[] { Claim, DoNotPay, Due, Grace })]
    public void ARightWithoutAClosing_KeepsEveryKey(string instruction, string[] stored) =>
        Assert.Equal(stored, Plan(instruction).Intents.Select(i => $"{i.Kind} {i.MemberKey} {i.IntentId}"));

    [Fact(DisplayName = "405ah: the seal of a period's Task is over the member key as it is stored")]
    public void TheSealOfAPeriodsTask_IsTheStoredOne()
    {
        var due = Plan("ASK").Intents.Single(i => i.MemberKey == "period:4/due");

        var seal = EventSeal.Compute(new EventSealValues
        {
            EventId = Guid.Parse("11111111-1111-4111-8111-1111111111ab"),
            Source = 5,
            IntentKey = due.IntentId,
            RuleKey = due.Rule.RuleKey,
            RuleVersion = "1",
            ReleaseId = "2027.Q1",
            ContentHash = "sha256:content",
            EngineRight = Guid.Parse("22222222-2222-4222-8222-222222222222"),
            SourceAction = Guid.Parse(Action),
            MemberKey = due.MemberKey,
            BlockId = null,
            ClosureGroup = null,
            TypeCode = "PAT.MAINT.FEE",
            BaseDate = null,
            RegardingRight = Guid.Parse("22222222-2222-4222-8222-222222222222"),
            OfficeTimeZone = "America/New_York",
        });

        Assert.Equal("v1:sha256:88f6b8ad4e9e9a3aeb977e6e5748fa26a2349d8f718dd0b4ee106b707ee11910", seal);
    }

    /// <summary>The plan of period 4 of a yearly fee with an instruction Task and a grace period of its own, under one standing instruction.</summary>
    private static OutcomePlan Plan(string instruction)
    {
        var rule = InstructionLevelCases.Rule(Fourth);
        rule["cycle"]!["grace"] = new JsonObject { ["period"] = "P6M", ["asTier"] = true };
        var level = new JsonObject
        {
            ["code"] = instruction,
            ["source"] = "RIGHT",
            ["fromPeriod"] = null,
            ["serviceStartDate"] = null,
            ["belowFromPeriod"] = null,
        };
        var context = InstructionLevelCases.Context(rule, InstructionLevelCases.Facts(JsonSerializer.SerializeToElement(level), Fourth), Fourth);
        return Evaluator.Evaluate(EvaluationFixtures.Context(
            EvaluationFixtures.Action(context.Action.TypeCode, context.Action.BaseDate, Action), context.Facts, context.Rules));
    }
}
