using FluentAssertions;
using Spaarke.Rules.Model;
using Sprk.Bff.Api.Services.Rules.Execution.Outcomes.Events;
using Xunit;

namespace Sprk.Bff.Api.Tests.Services.Rules.Execution.Outcomes.Events;

/// <summary>
/// spaarke-rules-engine-r1 task 403: which members a close closes by its closure group (design 6.2), the completion-outcome choice values
/// (task 300) and the catalog check on a close's outcome.
/// </summary>
public sealed class ClosureGroupDecisionTests
{
    private static readonly Guid T3 = Guid.Parse("40300000-0000-4000-8000-000000000003");
    private static readonly Guid T4 = Guid.Parse("40300000-0000-4000-8000-000000000004");
    private static readonly Guid T5 = Guid.Parse("40300000-0000-4000-8000-000000000005");
    private static readonly Guid T6 = Guid.Parse("40300000-0000-4000-8000-000000000006");
    private static readonly Guid Report = Guid.Parse("40300000-0000-4000-8000-000000000007");
    private static readonly Guid OtherBlock = Guid.Parse("40300000-0000-4000-8000-000000000008");

    private static readonly StoredBlockMember[] Members =
    [
        new(T3, "block-1", "response", Open: true),
        new(T4, "block-1", "response", Open: true),
        new(T5, "block-1", "response", Open: false),
        new(T6, "block-1", "response", Open: true),
        new(Report, "block-1", "report", Open: true),
        new(OtherBlock, "block-2", "response", Open: true),
    ];

    [Fact]
    public void ClosingOneMemberOfAFirstCompletesGroup_ClosesItsOpenSiblings_AsClosedByBlock()
    {
        var siblings = ClosureGroupDecision.SiblingsClosedBy(RuleClosurePolicy.FirstCompletes, ContentCompletionOutcome.Completed, Members[0], Members);

        siblings.Should().Equal([T4, T6], "the open members of the same block and group; never the closed one, another group or another block");
        CompletionOutcomeChoice.ClosedByBlock.Should().Be(100000005, "task 300: Closed by block is the sixth option");
    }

    [Fact]
    public void AnEachGroup_LeavesItsSiblingsOpen()
    {
        ClosureGroupDecision.SiblingsClosedBy(RuleClosurePolicy.Each, ContentCompletionOutcome.Completed, Members[0], Members).Should().BeEmpty();
    }

    [Theory]
    [InlineData(RuleClosurePolicy.ClosedByAction, ContentCompletionOutcome.Completed)]
    [InlineData(RuleClosurePolicy.FirstCompletes, ContentCompletionOutcome.Extended)]
    [InlineData(RuleClosurePolicy.FirstCompletes, ContentCompletionOutcome.Waived)]
    [InlineData(RuleClosurePolicy.FirstCompletes, ContentCompletionOutcome.NotApplicable)]
    public void OnlyACompletedFirstCompletesMember_Cascades(RuleClosurePolicy policy, ContentCompletionOutcome outcome)
    {
        ClosureGroupDecision.SiblingsClosedBy(policy, outcome, Members[0], Members).Should().BeEmpty();
    }

    [Fact]
    public void AMemberWithNoClosureGroup_ClosesNothingElse()
    {
        var alone = new StoredBlockMember(T3, "block-1", null, Open: true);

        ClosureGroupDecision.SiblingsClosedBy(RuleClosurePolicy.FirstCompletes, ContentCompletionOutcome.Completed, alone,
            [alone, new StoredBlockMember(T4, "block-1", null, Open: true)]).Should().BeEmpty();
    }

    [Theory]
    [InlineData(ContentCompletionOutcome.Completed, 100000000)]
    [InlineData(ContentCompletionOutcome.Extended, 100000001)]
    [InlineData(ContentCompletionOutcome.Waived, 100000002)]
    [InlineData(ContentCompletionOutcome.Abandoned, 100000003)]
    [InlineData(ContentCompletionOutcome.Missed, 100000004)]
    [InlineData(ContentCompletionOutcome.NotApplicable, 100000006)]
    public void TheOutcomeChoice_IsTheTask300Value_NeverACast(ContentCompletionOutcome outcome, int value)
    {
        CompletionOutcomeChoice.Of(outcome).Should().Be(value);
    }

    [Fact]
    public void AnOutcomeTheCatalogDoesNotDeclareForTheTaskType_IsRefused()
    {
        var catalog = EventOutcomeTestData.Catalog();

        ClosureGroupDecision.OutcomeRefusal(catalog, EventOutcomeTestData.RenewalTaskType, ContentCompletionOutcome.Completed).Should().BeNull();
        ClosureGroupDecision.OutcomeRefusal(catalog, EventOutcomeTestData.RenewalTaskType, ContentCompletionOutcome.Waived)
            .Should().Be(CloseCodes.OutcomeNotInCatalog);
        ClosureGroupDecision.OutcomeRefusal(catalog, "NOT.A.TYPE", ContentCompletionOutcome.Completed).Should().Be(CloseCodes.TaskTypeNotInCatalog);
        ClosureGroupDecision.OutcomeRefusal(catalog, null, ContentCompletionOutcome.Completed).Should().Be(CloseCodes.TaskTypeNotInCatalog);
    }

    [Fact]
    public void EveryCode_FitsTheErrorCodeColumn()
    {
        CloseCodes.All.Concat(CompletionCodes.All).Concat(UndoCodes.All).Should().OnlyContain(c => c.Length <= 50);
        CompletionCodes.All.Should().OnlyHaveUniqueItems();
    }
}
