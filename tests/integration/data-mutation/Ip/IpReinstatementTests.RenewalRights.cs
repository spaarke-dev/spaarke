using System.Text.Json;
using FluentAssertions;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.Xrm.Sdk.Query;
using Spaarke.Dataverse;
using Sprk.Bff.Api.Infrastructure.ExternalAccess;
using Sprk.Bff.Api.Services.Ip;
using Sprk.Bff.Api.Services.Ip.Renewals;
using Xunit;

namespace Sprk.Bff.Api.Tests.Integration.DataMutation.Ip;

/// <summary>
/// spaarke-ip-module-r1: the reinstatement routes, and the stage route's rule for a right that is closed as lapsed, follow the caller's rights on the renewal rows.
/// </summary>
public sealed partial class IpReinstatementTests
{
    private const string PreviewRoute = "preview", ReinstateRoute = "reinstate", StageRoute = "stage";

    private Task<IResult> Send(string route) => route switch
    {
        PreviewRoute => Preview(),
        ReinstateRoute => Reinstate(Body(("shownLapsedPeriod", _renewals.Count > 0 ? 5 : null))),
        _ => ChangeStage(ClosedStage, NotFiled),
    };

    private static string Whole(IResult result)
    {
        var problem = result.Should().BeOfType<ProblemHttpResult>().Subject;
        return $"{problem.StatusCode} {problem.ContentType} {JsonSerializer.Serialize(problem.ProblemDetails)}";
    }

    /// <summary>The answer for a right that the caller cannot read.</summary>
    private async Task<string> OfAnUnknownRight(string route)
    {
        var right = $"sprk_iprights({RightId:D})";
        _caller.Denied.Add(right);
        var answer = Whole(await Send(route));
        _caller.Denied.Remove(right);
        return answer;
    }

    public static TheoryData<string, string, bool> EachRouteWithout()
    {
        var data = new TheoryData<string, string, bool>();
        foreach (var route in new[] { PreviewRoute, ReinstateRoute, StageRoute })
        {
            foreach (var what in new[] { "the table", "an answer about the table", "a field-secured column", "an answer about the columns" })
            {
                data.Add(route, what, true);
                data.Add(route, what, false);
            }

            data.Add(route, "a row", true);
            data.Add(route, "an answer about a row", true);
        }

        return data;
    }

    [Theory]
    [MemberData(nameof(EachRouteWithout))]
    public async Task WithoutTheRightsOnTheRenewalRows_TheAnswerIsTheOneForAnUnknownRight_WithAndWithoutRows(string route, string what, bool withRows)
    {
        if (withRows)
        {
            Renewal(4, IpFactCodes.OutcomePaid, due: "2025-03-31");
            Renewal(5, pipeline: IpRenewalDecisionRules.PipelineLapsed);
        }

        var unknown = await OfAnUnknownRight(route);
        _onRenewals.Without(what, withRows ? _renewals[0].Id : Guid.Empty);
        _appOnly.Invocations.Clear();

        Whole(await Send(route)).Should().Be(unknown).And.StartWith("404 ");

        NothingWrittenOrRaised();
        var queries = _appOnly.Invocations.SelectMany(i => i.Arguments).OfType<QueryExpression>().ToList();
        queries.Should().NotContain(q => q.EntityName == "sprk_decisionrecord");
        queries.Should().NotContain(q => q.EntityName == IpRenewalPeriodWriter.Table && !RenewalRowRights.IsWhichRows(q));
        _onRenewals.Asked.Should().NotBeEmpty().And.OnlyContain(a => a.Person == ActingUser);
        if (what.Contains("the table", StringComparison.Ordinal))
            queries.Should().NotContain(q => q.EntityName == IpRenewalPeriodWriter.Table, "the table is asked first, whether or not there are rows");
    }

    [Theory]
    [InlineData(PreviewRoute)]
    [InlineData(ReinstateRoute)]
    [InlineData(StageRoute)]
    public async Task ReadOnTheRenewalRows_IsEnough_BecauseNoneIsChanged(string route)
    {
        Renewal(5, route == StageRoute ? IpFactCodes.OutcomePaid : null, pipeline: route == StageRoute ? null : IpRenewalDecisionRules.PipelineLapsed);
        _onRenewals.EachRow = AccessRights.Read;

        (await Send(route)).Should().NotBeOfType<ProblemHttpResult>();

        _onRenewals.Asked.Should().Equal((ActingUser, RenewalRowRights.Privilege), (ActingUser, _renewals[0].Id.ToString("D")));
    }

    [Fact]
    public async Task ARepeat_NeedsTheRightsToo()
    {
        Renewal(5);
        Done(await Reinstate());
        var unknown = await OfAnUnknownRight(ReinstateRoute);
        _onRenewals.Table = false;

        Whole(await Reinstate()).Should().Be(unknown);

        _raises.Should().ContainSingle("the first try's");
    }

    [Theory]
    [InlineData(PreviewRoute)]
    [InlineData(ReinstateRoute)]
    public async Task WhileItIsNotAvailable_ThatIsTheAnswer_AndNoRightOnARowIsAsked(string route)
    {
        Renewal(5);
        _engineTakesIt = false;
        _onRenewals.Table = false;

        NotAvailable(await Send(route));

        _onRenewals.Asked.Should().BeEmpty();
    }

    [Theory]
    [InlineData("the same reason again")]
    [InlineData("an active stage")]
    [InlineData("a right closed for another reason")]
    public async Task AStageChangeThatUsesNoRenewalRow_AsksNoRightOnOne(string change)
    {
        Renewal(5);
        _onRenewals.Table = false;
        if (change == "a right closed for another reason")
            StoreRight(ClosedStage, Closed, Abandoned, version: 7);

        await ChangeStage(change == "an active stage" ? Granted : ClosedStage, change switch
        {
            "the same reason again" => Lapsed,
            "an active stage" => null,
            _ => NotFiled,
        });

        _onRenewals.Asked.Should().BeEmpty();
        _applicationQueries.Should().NotContain(IpRenewalPeriodWriter.Table);
    }
}
