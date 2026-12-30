using System.Text;
using NodaTime;
using Spaarke.Rules.Evaluation;
using Spaarke.Rules.Model;
using Spaarke.Rules.Plans;
using Sprk.Bff.Api.Services.Rules.Intake.Gate;
using Sprk.Bff.Api.Tests.Services.Rules.Intake.Gate;

namespace Sprk.Bff.Api.Tests.Services.Rules.DualPath;

/// <summary>Builders for the dual-path tests: candidates from each path, and real, valid plans (so the plan reader is exercised, not faked).</summary>
internal static class Dp
{
    internal static readonly DateOnly Dec1 = new(2026, 12, 1);
    internal static readonly DateOnly Dec2 = new(2026, 12, 2);
    internal static readonly DateOnly Date3 = new(2026, 12, 3);

    /// <summary>The block an earlier Action opened and that is still open: a remedy of the rule goes to it, so its id is the same in every plan aimed at it.</summary>
    internal static readonly string OpenBlockB1 = BlockKeys.BlockId("51000000-0000-4000-8000-0000000000b1", "US-PAT-OA-NONFINAL", 7);

    /// <summary>A second open block of the same rule version, opened by another earlier Action.</summary>
    internal static readonly string OpenBlockB2 = BlockKeys.BlockId("51000000-0000-4000-8000-0000000000b2", "US-PAT-OA-NONFINAL", 7);

    private static readonly PlanRuleReference Rule = new() { RuleKey = "US-PAT-OA-NONFINAL", Version = 7, ContentHash = "sha256:" + new string('a', 64) };

    /// <summary>The authenticated feed's reading: a structured code, trusted (yellow).</summary>
    internal static DocketCandidate Feed(DateOnly? date = null, string code = Cand.Code, Guid? right = null, IReadOnlyList<ExtractedFact>? facts = null,
        ProposedPlan? plan = null, Guid? id = null, string signalRef = "feed-1") =>
        Cand.Candidate(Cand.Signal(CandidateChannel.OfficeFeed, signalRef, ResolutionMethod.Code, SignalMapTrust.Green, right, code, date, facts: facts, plan: plan), id);

    /// <summary>The email's reading: a standard title, trusted (yellow).</summary>
    internal static DocketCandidate Email(DateOnly? date = null, string code = Cand.Code, Guid? right = null, IReadOnlyList<ExtractedFact>? facts = null,
        ProposedPlan? plan = null, Guid? id = null, string signalRef = "mail-1", SignalMapTrust? trust = SignalMapTrust.Yellow,
        RightMatch match = RightMatch.Exact, IReadOnlyList<string>? failedChecks = null) =>
        Cand.Candidate(Cand.Signal(CandidateChannel.Email, signalRef, ResolutionMethod.Title, trust, right, code, date, facts: facts, plan: plan, match: match, failedChecks: failedChecks), id);

    /// <summary>The AI interpreter's reading of the same email: above its threshold (yellow).</summary>
    internal static DocketCandidate Ai(DateOnly? date = null, string code = Cand.Code, Guid? right = null, string signalRef = "mail-1", double confidence = 0.97, Guid? id = null) =>
        Cand.Candidate(Cand.Signal(CandidateChannel.Email, signalRef, ResolutionMethod.Ai, null, right, code, date, confidence: confidence, threshold: 0.9), id);

    internal static ExtractedFact Fact(string name, string value) => new(name, value);

    /// <summary>
    /// A valid plan for <paramref name="actionId"/> with one trigger member, as the evaluator would write it. <paramref name="remedy"/> adds a remedy
    /// to an OPEN block of an earlier Action (<paramref name="openBlock"/>, default <see cref="OpenBlockB1"/>): its member key is prefixed with that
    /// block's id, which is the same in every plan aimed at it. <paramref name="ownBlockMember"/> adds a member prefixed with the block this
    /// plan's own Action opens, which differs per Action id.
    /// </summary>
    internal static ProposedPlan Plan(Guid actionId, LocalDate due, LocalDate? finalDue = null, bool remedy = false, LocalDate? remedyDue = null, string release = "2027.Q1",
        string? openBlock = null, bool ownBlockMember = false)
    {
        var action = actionId.ToString("D");
        var block = BlockKeys.BlockId(action, Rule.RuleKey, Rule.Version);
        var intents = new List<PlanIntent> { Task(action, "ssp", block, due, finalDue) };
        if (remedy)
        {
            var open = openBlock ?? OpenBlockB1;
            intents.Add(Task(action, BlockKeys.Remedy(open, "ext1"), open, remedyDue ?? due.PlusMonths(1), finalDue));
        }

        if (ownBlockMember)
            intents.Add(Task(action, BlockKeys.Remedy(block, "ext2"), block, due.PlusMonths(2), finalDue));

        var plan = new OutcomePlan
        {
            SchemaVersion = OutcomePlan.SupportedSchemaVersion,
            Source = new PlanSource { ActionId = action, ActionTypeCode = Cand.Code },
            AsOf = new LocalDate(2026, 12, 2),
            Release = release,
            EngineVersion = "engine-1",
            CalendarVersions = ["USPTO 2027.1"],
            Intents = intents,
            Diagnostics = [],
        };
        plan.Validate();
        return new ProposedPlan(Encoding.UTF8.GetString(PlanJson.Serialize(plan)), PlanJson.Hash(plan), release);
    }

    private static CreateTaskIntent Task(string action, string member, string block, LocalDate due, LocalDate? finalDue) => new()
    {
        IntentId = IntentId.Compute(action, Rule, IntentKind.CreateTask, member),
        MemberKey = member,
        Gate = ContentGate.Auto,
        Trace = new DerivationTrace { Rule = Rule, EffectiveDate = new LocalDate(2026, 12, 1), Steps = [], Facts = [new TraceFact { Name = "action.baseDate", Value = "2026-12-01" }], Authorities = [] },
        EventKind = PlanEventKind.Task,
        TypeCode = "PAT.RESP.OA",
        BlockId = block,
        ComputedDate = due,
        DueDate = due,
        FinalDueDate = finalDue,
    };
}
