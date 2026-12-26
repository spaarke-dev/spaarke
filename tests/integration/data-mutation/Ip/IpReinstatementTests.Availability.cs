using System.Text.Json;
using FluentAssertions;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Time.Testing;
using Spaarke.Dataverse;
using Sprk.Bff.Api.Infrastructure.ExternalAccess;
using Sprk.Bff.Api.Services.Ip;
using Sprk.Bff.Api.Services.Ip.Engine;
using Sprk.Bff.Api.Services.Ip.Renewals;
using Sprk.Bff.Api.Services.RecordCreation;
using Xunit;

namespace Sprk.Bff.Api.Tests.Integration.DataMutation.Ip;

/// <summary>
/// spaarke-ip-module-r1: a right is reinstated only when the rules engine takes a reinstatement (<see cref="IpRulesEngineCapabilities.TakesReinstatement"/>). Until then
/// both routes say so after the request's shape and the caller's access, with no renewal and no Decision Record read; the stage route's refusal says it too, and the
/// correction of a closed reason keeps working.
/// </summary>
public sealed partial class IpReinstatementTests
{
    private const string NotAvailableYet = "Reinstating a right is not available yet.";

    private static void NotAvailable(IResult result) =>
        Problem(result, StatusCodes.Status409Conflict, IpErrorCodes.ReinstatementNotAvailable).ProblemDetails.Detail.Should().Be(NotAvailableYet);

    /// <summary>The right with its links and who the caller is, read as the caller, and the right's own stored status, read as the application: nothing else.</summary>
    private void OnlyTheRightWasRead()
    {
        _caller.Reads.Should().Contain(IpKeyFieldChangeTests.ApplicationRead).And.OnlyContain(r => r == IpKeyFieldChangeTests.ApplicationRead
            || r.StartsWith($"sprk_iprights({RightId:D})", StringComparison.Ordinal) || r.StartsWith("sprk_iprightlinks?", StringComparison.Ordinal)
            || r.StartsWith("WhoAmI", StringComparison.Ordinal));
        _applicationQueries.Should().BeEmpty("no renewal and no Decision Record is read");
    }

    [Theory]
    [InlineData("it says no")]
    [InlineData("none is registered")]
    [InlineData("none is wired")]
    [InlineData("it cannot be built")]
    public async Task WhileTheEngineDoesNotTakeAReinstatement_BothRoutesSayNotAvailable_AndOnlyTheRightIsRead(string gateway)
    {
        Renewal(5, pipeline: IpRenewalDecisionRules.PipelineLapsed);
        _engineTakesIt = false;
        Func<IIpRulesEngineGateway?>? resolve = gateway switch
        {
            "it says no" => () => _gateway.Object,
            "none is registered" => () => null,
            "none is wired" => null,
            _ => () => throw new InvalidOperationException("scripted"),
        };
        var access = new IpBaseDateChange.WriteAccess(_probe.Object, "caller-token");

        NotAvailable(await IpStageChange.PreviewReinstatementAsync(
            RightId, "2026-12-01", _caller, _appOnly.Object, access, Mistakes, _log, "trace-064", CancellationToken.None, new FakeTimeProvider(Now), resolve));
        OnlyTheRightWasRead();

        _caller.Reads.Clear();
        NotAvailable(await IpStageChange.ReinstateAsync(
            RightId, JsonSerializer.SerializeToElement(Body()), _caller, _appOnly.Object, access, Mistakes, _log, "trace-064", CancellationToken.None,
            new FakeTimeProvider(Now), _writer, Confirmed, resolve, _bffUsers.Keys.ToHashSet()));
        OnlyTheRightWasRead();
        NothingWrittenOrRaised();
        StoredRight["versionnumber"].Should().Be(7L);
    }

    [Fact]
    public async Task ARepeatOfARecordedReinstatement_WhileItIsNotAvailable_IsNotAvailableToo_AndItsRecordIsNotRead()
    {
        Renewal(5);
        Done(await Reinstate());
        _raises.Clear();
        _confirmedRaises = 0;
        _applicationQueries.Clear();
        _caller.Reads.Clear();
        _engineTakesIt = false;

        NotAvailable(await Reinstate());

        OnlyTheRightWasRead();
        _transactions.Should().ContainSingle("the first try's; nothing is written again");
        NoOtherWriteOrRaise();

        _engineTakesIt = true;
        Done(await Reinstate());
        _applicationQueries.Should().Contain("sprk_decisionrecord", "the control: the same repeat is answered from its record once it is available");
    }

    [Fact]
    public async Task WhileItIsNotAvailable_TheShapeAndTheCallersAccessStillComeFirst()
    {
        _engineTakesIt = false;

        Problem(await Preview("2026-12-11"), StatusCodes.Status400BadRequest, IpErrorCodes.ReinstatementInvalid);
        Problem(await Reinstate(Body(("fee", "MAYBE"))), StatusCodes.Status400BadRequest, IpErrorCodes.ReinstatementInvalid);

        Rights(AccessRights.Read);
        Problem(await Preview(), StatusCodes.Status403Forbidden, RecordCreationRefusal.DeniedCode);
        Problem(await Reinstate(), StatusCodes.Status403Forbidden, RecordCreationRefusal.DeniedCode);

        _caller.Denied.Add($"sprk_iprights({RightId:D})");
        Problem(await Preview(), StatusCodes.Status404NotFound, IpErrorCodes.RecordNotFound);
        Problem(await Reinstate(), StatusCodes.Status404NotFound, IpErrorCodes.RecordNotFound);
        NothingWrittenOrRaised();
    }

    /// <summary>The stage route keeps its refusal; only its words follow what is available.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task TheStageRoutesRefusal_TellsThePersonToReinstate_OnlyWhenThatIsAvailable(bool available)
    {
        _engineTakesIt = available;
        Renewal(5, pipeline: IpRenewalDecisionRules.PipelineLapsed);

        foreach (var refused in new[] { await ChangeStage(Granted), await ChangeStage(ClosedStage, NotFiled) })
        {
            var detail = Problem(refused, StatusCodes.Status400BadRequest, IpErrorCodes.ReinstatementRequired).ProblemDetails.Detail;
            detail.Should().StartWith("This right is closed as lapsed, so nothing was changed. ");
            detail.Should().Contain(available ? "Reinstate it first." : NotAvailableYet).And.NotContain(available ? NotAvailableYet : "Reinstate it");
        }

        NothingWrittenOrRaised();
    }

    /// <summary>NOT_FILED is the application's own write; ABANDONED is recorded, in the writer's transaction.</summary>
    [Theory]
    [InlineData("NOT_FILED")]
    [InlineData("ABANDONED")]
    public async Task WhileItIsNotAvailable_AClosedReasonIsStillCorrected_WhenTheRenewalsShowNoLapse(string reason)
    {
        _engineTakesIt = false;
        Renewal(5, IpFactCodes.OutcomePaid);

        Done(await ChangeStage(ClosedStage, reason == "ABANDONED" ? Abandoned : NotFiled));

        (_transactions.Count + _routineWrites.Count).Should().Be(1);
    }
}
