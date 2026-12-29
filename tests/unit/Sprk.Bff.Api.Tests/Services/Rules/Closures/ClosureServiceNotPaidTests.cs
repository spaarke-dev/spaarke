using FluentAssertions;
using Microsoft.Xrm.Sdk;
using Spaarke.Dataverse;
using Spaarke.Rules.Model;
using Sprk.Bff.Api.Services.Ip;
using Sprk.Bff.Api.Services.Ip.Renewals;
using Sprk.Bff.Api.Services.Rules.Closures;
using Xunit;
using static Sprk.Bff.Api.Tests.Services.Rules.Closures.RenewalClosureTestRig;

namespace Sprk.Bff.Api.Tests.Services.Rules.Closures;

/// <summary>
/// Task 405ah: closing a due or grace Task of a period IP records as "Not paid" (<see cref="ClosureService"/>). The period has ended, so it cannot be recorded as
/// paid; any other close of its Task goes through and writes nothing at IP.
/// </summary>
public sealed class ClosureServiceNotPaidTests
{
    /// <summary>Whether IP's own list of known values has the value: the close reads the row by IP's check.</summary>
    private static readonly bool IpKnowsIt = IpFactCodes.IsKnownOutcome(IpFactCodes.OutcomeNotPaid);

    private readonly RenewalClosureTestRig _r = new();

    public ClosureServiceNotPaidTests() => _r.RenewalRow![IpRenewalDecisionRules.OutcomeColumn] = new OptionSetValue((int)IpFactCodes.OutcomeNotPaid);

    [Theory(DisplayName = "405ah must-fire: a Task of a Not paid period closed as Completed is refused, every time, before anything is written")]
    [InlineData(Due)]
    [InlineData(Grace)]
    public async Task CompletedIsRefused(string member)
    {
        ClosureService.StateOf(IpFactCodes.OutcomeNotPaid).Should().Be(ClosureService.RenewalState.Ended);

        var task = member == Due ? DueTask : GraceTask;
        for (var attempt = 0; attempt < 2; attempt++)
        {
            var refusal = (await _r.CloseAsync(task)).Refusal!;

            (refusal.Status, refusal.ErrorCode).Should().Be((409, IpKnowsIt ? ClosureCodes.RenewalEnded : ClosureCodes.RenewalUntrusted));
            refusal.Detail.Should().EndWith("Nothing was closed.");
        }

        _r.Rig.Writes.Should().BeEmpty();
        _r.Rig.Status(task).Should().Be(EventStatusCode.Open);
        _r.IpWrites.Should().Be(0);
        _r.Rig.Claims.Rows.Should().BeEmpty();
        _r.Rig.Submitted.Should().BeEmpty();
        _r.Rig.ConfirmRuns.Should().BeEmpty();
    }

    [Theory(DisplayName = "405ah must-not-fire: a Task of a Not paid period closed as Not applicable goes through, and nothing is written at IP")]
    [InlineData(Due)]
    [InlineData(Grace)]
    public async Task NotApplicableGoesThrough(string member)
    {
        var task = member == Due ? DueTask : GraceTask;

        var result = await _r.CloseAsync(task, nameof(ContentCompletionOutcome.NotApplicable));

        result.Refusal.Should().BeNull();
        result.Value!.RenewalAlreadyPaid.Should().BeFalse("the period has no payment");
        result.Value.RenewalRecordNeedsCorrection.Should().Be(!IpKnowsIt, "a row whose value IP's list has is in order");
        _r.Rig.Status(task).Should().Be(EventStatusCode.Closed);
        _r.IpWrites.Should().Be(0);
    }
}
