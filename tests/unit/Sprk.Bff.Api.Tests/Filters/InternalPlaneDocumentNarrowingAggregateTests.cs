using FluentAssertions;
using Spaarke.Core.Auth;
using Sprk.Bff.Api.Api.Filters;
using Xunit;

namespace Sprk.Bff.Api.Tests.Filters;

/// <summary>
/// The batch aggregate of <see cref="InternalPlaneDocumentNarrowing.AuthorizeDocumentsAsync"/>
/// (<see cref="InternalPlaneDocumentNarrowing.FirstDenyElseFirstAllow"/>, #3730): one answer for a batch of root-grant
/// results, the same the per-id loop gives. Mutation alert #1821: the partial-batch denial was unreachable from any test
/// while it sat inline, so its two lines were "NoCoverage".
/// </summary>
public class InternalPlaneDocumentNarrowingAggregateTests
{
    private static AuthorizationResult Allow(string rule) =>
        new() { IsAllowed = true, ReasonCode = "sdap.access.allow.test", RuleName = rule };

    private static AuthorizationResult Deny(string rule) =>
        new() { IsAllowed = false, ReasonCode = "sdap.access.deny.test", RuleName = rule };

    [Fact]
    public void A_batch_shorter_than_the_ids_it_was_asked_for_is_denied_as_a_system_failure()
    {
        var decision = InternalPlaneDocumentNarrowing.FirstDenyElseFirstAllow([Allow("first")], expectedCount: 2);

        decision.Should().NotBeNull();
        decision!.IsAllowed.Should().BeFalse("a partial answer is never an allow");
        decision.ReasonCode.Should().Be(AuthorizationResult.SystemFailureReasonCode);
        decision.RuleName.Should().Be("SystemError");
    }

    [Fact]
    public void A_batch_longer_than_the_ids_it_was_asked_for_is_denied_as_a_system_failure()
    {
        var decision = InternalPlaneDocumentNarrowing.FirstDenyElseFirstAllow(
            [Allow("first"), Allow("second")], expectedCount: 1);

        decision!.IsAllowed.Should().BeFalse();
        decision.ReasonCode.Should().Be(AuthorizationResult.SystemFailureReasonCode);
        decision.RuleName.Should().Be("SystemError");
    }

    [Fact]
    public void An_empty_batch_when_results_were_expected_is_denied_not_treated_as_no_documents()
    {
        var decision = InternalPlaneDocumentNarrowing.FirstDenyElseFirstAllow([], expectedCount: 1);

        decision!.IsAllowed.Should().BeFalse();
        decision.RuleName.Should().Be("SystemError");
    }

    [Fact]
    public void A_complete_batch_answers_with_the_first_deny_in_input_order()
    {
        var firstDeny = Deny("first-deny");

        var decision = InternalPlaneDocumentNarrowing.FirstDenyElseFirstAllow(
            [Allow("allow"), firstDeny, Deny("second-deny")], expectedCount: 3);

        decision.Should().BeSameAs(firstDeny);
    }

    [Fact]
    public void A_complete_batch_with_no_deny_answers_with_the_first_allow()
    {
        var firstAllow = Allow("first");

        var decision = InternalPlaneDocumentNarrowing.FirstDenyElseFirstAllow(
            [firstAllow, Allow("second")], expectedCount: 2);

        decision.Should().BeSameAs(firstAllow);
    }

    [Fact]
    public void A_null_batch_is_refused_with_ArgumentNullException()
    {
        var aggregate = () => InternalPlaneDocumentNarrowing.FirstDenyElseFirstAllow(null!, expectedCount: 0);

        aggregate.Should().Throw<ArgumentNullException>().WithParameterName("results");
    }

    [Fact]
    public void No_results_and_none_expected_is_no_answer()
    {
        InternalPlaneDocumentNarrowing.FirstDenyElseFirstAllow([], expectedCount: 0).Should().BeNull();
    }
}
