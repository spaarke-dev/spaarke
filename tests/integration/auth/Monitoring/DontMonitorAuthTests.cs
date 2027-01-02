// KEEP path classification (ADR-038 §2 + tests/CLAUDE.md):
//   - Category: `auth`
//   - Path:     `tests/integration/auth/Monitoring/**`
//   - Justification: spaarke-data-onboarding-r1 task 046 (ADR-008, ADR-028): who may set and clear Don't Monitor on a record. The caller's own
//     Read and Write, then membership of Monitoring administrators; a question that was not answered is never a missing right.
//
// Doubles are module boundaries only (ADR-038 §4): the real access check and the real team resolution over OwnershipDirectory.

using FluentAssertions;
using Spaarke.Dataverse;
using Sprk.Bff.Api.Infrastructure.ExternalAccess;
using Sprk.Bff.Api.Services.Monitoring;
using Sprk.Bff.Api.Tests.Api.Monitoring;
using Xunit;

namespace Sprk.Bff.Api.Tests.Integration.Auth.Monitoring;

public sealed class DontMonitorAuthTests
{
    private readonly DontMonitorWorld _world = new(flagged: true);

    private Task<DontMonitorAccessDecision> DecideAsync(
        string? token = DontMonitorWorld.Token, string table = DontMonitorWorld.Table, Guid? id = null, CancellationToken ct = default) =>
        _world.Access.DecideAsync(token, table, id ?? DontMonitorWorld.Record, ct);

    [Fact]
    public async Task AMemberWhoMayWriteTheRecord_IsAdmitted_AsThePersonOfTheToken()
    {
        (await DecideAsync()).Should().Be(new DontMonitorAccessDecision(DontMonitorStatus.Ok, DontMonitorWorld.Caller));
    }

    [Theory]
    [InlineData(AccessRights.None, DontMonitorStatus.RecordNotFound)]
    [InlineData(AccessRights.Write, DontMonitorStatus.RecordNotFound)]
    [InlineData(AccessRights.Read, DontMonitorStatus.WriteRequired)]
    [InlineData(AccessRights.Read | AccessRights.Append | AccessRights.AppendTo | AccessRights.Share | AccessRights.Delete, DontMonitorStatus.WriteRequired)]
    public async Task AMemberWithoutTheRights_IsRefused_AndTheTeamIsNotAsked(AccessRights rights, DontMonitorStatus expected)
    {
        _world.Rights = _ => rights;

        (await DecideAsync()).Should().Be(new DontMonitorAccessDecision(expected));
        _world.Steps.Should().NotContain("membership");
    }

    [Fact]
    public async Task APersonWithEveryRight_WhoIsNoMember_IsRefused()
    {
        _world.Rights = _ => (AccessRights)0x7F;
        _world.IsMember = false;

        (await DecideAsync()).Status.Should().Be(DontMonitorStatus.AdminRequired);
    }

    [Theory]
    [InlineData("rights")]
    [InlineData("identity")]
    [InlineData("membership")]
    public async Task AQuestionThatIsNotAnswered_IsUnavailable_AndNeverAMissingRight(string question)
    {
        switch (question)
        {
            case "rights": _world.Rights = _ => null; break;
            case "identity": _world.Identity = CallerIdentityAnswer.NotAnswered; break;
            default: _world.MembershipFault = new TimeoutException(); break;
        }

        (await DecideAsync()).Should().Be(new DontMonitorAccessDecision(DontMonitorStatus.Unavailable));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("another token")]
    public async Task ATokenOfNobody_IsARecordThatIsNotThere(string? token)
    {
        (await DecideAsync(token)).Status.Should().Be(DontMonitorStatus.RecordNotFound);
        _world.Steps.Should().BeEmpty();
    }

    [Theory]
    [InlineData("sprk_memo")]
    [InlineData("sprk_billingevent")]
    [InlineData("SPRK_MATTER")]
    [InlineData("")]
    public async Task ATableWithoutTheFlag_IsARecordThatIsNotThere_AndNothingIsAsked(string table)
    {
        (await DecideAsync(table: table)).Status.Should().Be(DontMonitorStatus.RecordNotFound);
        _world.Steps.Should().BeEmpty();
    }

    [Fact]
    public async Task AnAnswerAfterTheLimit_IsUnavailable_AndTheCallersOwnCancellationIsThrown()
    {
        _world.MembershipNeverAnswers = true;

        var asking = DecideAsync();
        asking.IsCompleted.Should().BeFalse();
        _world.Clock.Advance(DontMonitorAccess.CheckTimeout);
        (await asking).Status.Should().Be(DontMonitorStatus.Unavailable);

        using var gone = new CancellationTokenSource();
        var abandoned = DecideAsync(ct: gone.Token);
        await gone.CancelAsync();
        await FluentActions.Awaiting(() => abandoned).Should().ThrowAsync<OperationCanceledException>();
    }

    [Fact]
    public async Task Membership_IsAskedOnEveryCall()
    {
        (await DecideAsync()).Status.Should().Be(DontMonitorStatus.Ok);
        _world.IsMember = false;
        (await DecideAsync()).Status.Should().Be(DontMonitorStatus.AdminRequired);
    }

    [Fact]
    public async Task OnlyPoliciesTheCallerMayRead_AreNamed()
    {
        // The second HALF row is another policy with the same code that the caller may not read.
        _world.WithPolicy("B", readable: true).WithPolicy("A", readable: true).WithPolicy("HIDDEN", readable: false)
            .WithPolicy("HALF", readable: true).WithPolicy("HALF", readable: false).WithPolicy("NOT ASKED", readable: true);

        (await _world.Access.ReadablePoliciesAsync(DontMonitorWorld.Token, ["A", "B", "HIDDEN", "HALF", "NO ROW"], CancellationToken.None))
            .Should().Equal("A", "B");
    }
}
