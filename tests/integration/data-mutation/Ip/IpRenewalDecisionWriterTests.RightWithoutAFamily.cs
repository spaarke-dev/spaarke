using FluentAssertions;
using Microsoft.AspNetCore.Http;
using Microsoft.Xrm.Sdk;
using Moq;
using Spaarke.Dataverse;
using Spaarke.Dataverse.Ip;
using Sprk.Bff.Api.Services.Ip;
using Sprk.Bff.Api.Services.Ip.Renewals;
using Xunit;

namespace Sprk.Bff.Api.Tests.Integration.DataMutation.Ip;

/// <summary>
/// spaarke-ip-module-r1: a right that is not under exactly one family. No Decision Record about it can be filed, so no renewal of it is changed by hand: the form
/// says so, and the change is refused for good. A family that could not be read is a retry.
/// </summary>
public sealed partial class IpRenewalDecisionWriterTests
{
    private const string FamilyText = "The family of this right could not be read or is missing.";
    private const string NoFamily = "no family", TwoFamilies = "two families", RightGone = "the right is gone";

    /// <summary>What the record writer reads of the right from now on.</summary>
    private void FiledUnder(string how)
    {
        _recordStore.RowReadFault = null;
        var right = new Entity("sprk_ipright", Right);
        if (how is "one family" or TwoFamilies)
        {
            right["sprk_familyid"] = new EntityReference("sprk_ipfamily", Family);
            right["sprk_regardingipfamily"] = new EntityReference("sprk_ipfamily", how == TwoFamilies ? Guid.NewGuid() : Family);
        }

        _recordStore.Rows[("sprk_ipright", Right)] = right;
        if (how == RightGone)
        {
            _recordStore.RowReadFault = new System.ServiceModel.FaultException<OrganizationServiceFault>(
                new OrganizationServiceFault { ErrorCode = unchecked((int)0x80040217) }, "scripted");
        }
    }

    public static TheoryData<string, string> EachRouteWithoutOneFamily()
    {
        var data = new TheoryData<string, string>();
        foreach (var route in new[] { ClosePreview, Close, DecisionPreview, DecisionChange })
        {
            foreach (var how in new[] { NoFamily, TwoFamilies, RightGone })
                data.Add(route, how);
        }

        return data;
    }

    [Theory]
    [MemberData(nameof(EachRouteWithoutOneFamily))]
    public async Task ARightThatIsNotUnderOneFamily_IsRefusedForGood_ByTheFormAndByTheChange(string route, string how)
    {
        var send = await ReadyFor(route);
        FiledUnder(how);

        if (route is Close or DecisionChange)
            (await IsRefusedWithNothingWritten(send, 409, "ip_family_missing")).Should().Be(FamilyText);
        else
        {
            var answer = await send();
            var refusal = route == ClosePreview ? Answered<IpRenewalByHand.PeriodClosePreview>(answer).Refusal : Answered<IpRenewalByHand.PeriodDecisionPreview>(answer).Refusal;
            refusal.Should().Be(new IpRenewalByHand.PreviewRefusal("ip_family_missing", FamilyText));
            if (route == DecisionPreview)
                Answered<IpRenewalByHand.PeriodDecisionPreview>(answer).Answers.Should().HaveCount(3).And.OnlyContain(a => a.Refusal == refusal);
        }

        FiledUnder("one family");
        (await send()).Should().NotBeOfType<Microsoft.AspNetCore.Http.HttpResults.ProblemHttpResult>();
    }

    [Theory]
    [InlineData(ClosePreview)]
    [InlineData(Close)]
    [InlineData(DecisionPreview)]
    [InlineData(DecisionChange)]
    public async Task AFamilyThatCouldNotBeRead_IsARetry(string route)
    {
        var send = await ReadyFor(route);
        _recordStore.RowReadFault = new TimeoutException("scripted");

        await IsRefusedWithNothingWritten(send, 500, IpErrorCodes.CheckFailed);

        _recordStore.RowReadFault = null;
        (await send()).Should().NotBeOfType<Microsoft.AspNetCore.Http.HttpResults.ProblemHttpResult>();
    }

    /// <summary>The family is asked for only after the rights on the right and on its renewals.</summary>
    [Theory]
    [InlineData(ClosePreview)]
    [InlineData(Close)]
    [InlineData(DecisionPreview)]
    [InlineData(DecisionChange)]
    public async Task WithoutTheRights_TheFamilyIsNotAskedFor_AndTheAnswerIsTheSame(string route)
    {
        var send = await ReadyFor(route);
        FiledUnder(NoFamily);
        var unknown = await OfAnUnknownRight(send);

        _caller.OnRenewals.Rows[Renewal] = route == ClosePreview ? AccessRights.Write : AccessRights.Read;
        Whole(await send()).Should().Be(unknown).And.StartWith("404 ");
        _recordStore.Entities.Verify(e => e.RetrieveAsync(It.IsAny<string>(), It.IsAny<Guid>(), It.IsAny<string[]>(), It.IsAny<CancellationToken>()), Times.Never);

        // The control: with them it is.
        _caller.OnRenewals.Rows.Clear();
        (await send()).Should().NotBeNull();
        _recordStore.Entities.Verify(e => e.RetrieveAsync("sprk_ipright", Right, It.IsAny<string[]>(), It.IsAny<CancellationToken>()), Times.Once);
    }

    /// <summary>The family is there when the request asks, and is not when the Decision Record is written.</summary>
    [Theory]
    [InlineData(Close, NoFamily)]
    [InlineData(Close, TwoFamilies)]
    [InlineData(DecisionChange, NoFamily)]
    [InlineData(DecisionChange, RightGone)]
    public async Task AFamilyLostBeforeTheRecord_IsTheSameRefusal(string route, string how)
    {
        var send = await ReadyFor(route);
        void Lost() => FiledUnder(how);
        if (route == Close)
            _closing.OnAsked = Lost;
        else
            _lease.OnAcquire = _ => Lost();

        (await IsRefusedWithNothingWritten(send, 409, "ip_family_missing")).Should().Be(FamilyText);
    }

    [Theory]
    [InlineData(Close)]
    [InlineData(DecisionChange)]
    public async Task AFamilyThatCouldNotBeReadForTheRecord_IsARetry(string route)
    {
        var send = await ReadyFor(route);
        void Faults() => _recordStore.RowReadFault = new TimeoutException("scripted");
        if (route == Close)
            _closing.OnAsked = Faults;
        else
            _lease.OnAcquire = _ => Faults();

        await IsRefusedWithNothingWritten(send, 500, IpErrorCodes.CheckFailed);

        (_closing.OnAsked, _lease.OnAcquire, _recordStore.RowReadFault) = (null, null, null);
        (await send()).Should().NotBeOfType<Microsoft.AspNetCore.Http.HttpResults.ProblemHttpResult>();
    }

    /// <summary>A change that is there already is answered from its record.</summary>
    [Theory]
    [InlineData(Close)]
    [InlineData(DecisionChange)]
    public async Task ARepeat_IsAnsweredWithoutTheFamily(string route)
    {
        ByHand();
        var seen = Row.RowVersion;
        Task<IResult> Send() => route == Close ? SendPeriodClose(seen: seen) : SendDecision(IpRenewalDecisionKey.Hold, seen: seen);
        (await Send()).Should().NotBeOfType<Microsoft.AspNetCore.Http.HttpResults.ProblemHttpResult>();
        FiledUnder(NoFamily);

        var again = await Send();

        (route == Close ? Answered<IpRenewalByHand.PeriodClosed>(again).AlreadyRecorded : Answered<IpRenewalByHand.DecisionChanged>(again).AlreadyRecorded).Should().BeTrue();
        _recordStore.Created.Should().ContainSingle();
    }

    /// <summary>The statement of a mistake and its true outcome are filed the same way.</summary>
    [Theory]
    [InlineData(Statement)]
    [InlineData(TrueOutcome)]
    public async Task ACorrection_OfARightThatIsNotUnderOneFamily_IsTheSameRefusal(string route)
    {
        var send = await ReadyFor(route);
        FiledUnder(NoFamily);

        (await IsRefusedWithNothingWritten(send, 409, "ip_family_missing")).Should().Be(FamilyText);
    }
}
