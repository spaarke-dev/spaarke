using System.Text.Json;
using FluentAssertions;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.Xrm.Sdk;
using Spaarke.Dataverse;
using Sprk.Bff.Api.Infrastructure.ExternalAccess;
using Sprk.Bff.Api.Services.Ip;
using Sprk.Bff.Api.Services.Ip.Renewals;
using Sprk.Bff.Api.Services.Rules.Execution.Outcomes.Ip;
using Xunit;

namespace Sprk.Bff.Api.Tests.Integration.DataMutation.Ip;

/// <summary>
/// spaarke-ip-module-r1: the renewal routes follow the caller's rights on the renewal rows. Read on the table, on each row and on each column that is used; Write
/// on the row where the route changes it.
/// </summary>
public sealed partial class IpRenewalDecisionWriterTests
{
    private const string ClosePreview = "close preview", Close = "close", MistakePreview = "mistake preview", Statement = "statement",
        TrueOutcome = "true outcome", AdministratorsOutcome = "administrator's true outcome";

    private static readonly string[] ByHandRoutes = [ClosePreview, Close, MistakePreview, Statement, TrueOutcome, AdministratorsOutcome];
    private static readonly string[] Withheld =
        ["the table", "an answer about the table", "a row", "an answer about a row", "a field-secured column", "an answer about the columns"];

    /// <summary>The period as <paramref name="route"/> needs it to succeed, and the request.</summary>
    private async Task<Func<Task<IResult>>> ReadyFor(string route)
    {
        switch (route)
        {
            case ClosePreview:
                ByHand();
                return Preview;
            case Close:
                ByHand();
                return () => ByHand().CloseAsync(Renewal, Body(new { outcome = OtherChannel, reason = Why, rowVersion = Row.RowVersion }), "caller-token", "t", default);
            case MistakePreview:
                await AStatedMistake();
                return () => ByHand().PreviewMistakeAsync(Renewal, "caller-token", "t", default);
            case Statement:
                await AClosedPeriod();
                return () => SendStatement();
            case TrueOutcome:
                var stated = await AStatedMistake();
                return () => SendTrueOutcome(stated, NotPayable);
            default:
                var changed = await AStatedMistake();
                SomebodyChanged(changed);
                return () => SendAdministratorsOutcome(changed, NotPayable);
        }
    }

    /// <summary>The whole answer: the status, the type and every member of the body.</summary>
    private static string Whole(IResult result)
    {
        var problem = result.Should().BeOfType<ProblemHttpResult>().Subject;
        return $"{problem.StatusCode} {problem.ContentType} {JsonSerializer.Serialize(problem.ProblemDetails)}";
    }

    /// <summary>The answer for a right that the caller may not use at all.</summary>
    private async Task<string> OfAnUnknownRight(Func<Task<IResult>> send)
    {
        var held = _caller.Rights;
        _caller.Rights = AccessRights.None;
        var answer = Whole(await send());
        _caller.Rights = held;
        return answer;
    }

    public static TheoryData<string, string> EachRouteWithout()
    {
        var data = new TheoryData<string, string>();
        foreach (var route in ByHandRoutes)
        {
            foreach (var what in Withheld)
                data.Add(route, what);
        }

        return data;
    }

    [Theory]
    [MemberData(nameof(EachRouteWithout))]
    public async Task WithoutTheRightsOnTheRenewalRows_TheAnswerIsTheOneForAnUnknownRight_AndNothingOfARowIsRead(string route, string what)
    {
        var another = APeriodAfterIt().Id;
        var send = await ReadyFor(route);
        var unknown = await OfAnUnknownRight(send);
        _caller.OnRenewals.Without(what, another);
        _caller.OnRenewals.Asked.Clear();
        _rowReads.Clear();
        _steps.Clear();
        var (records, sent, raises) = (_recordStore.Created.Count, _transactions.Count, _engine.Raises.Count);

        Whole(await send()).Should().Be(unknown).And.StartWith("404 ");

        (_recordStore.Created.Count, _transactions.Count, _engine.Raises.Count).Should().Be((records, sent, raises));
        _rowReads.Should().OnlyContain(columns => columns.SequenceEqual(new[] { IpRenewalPeriodWriter.RightColumn }));
        _steps.Should().NotContain("read sprk_decisionrecord").And.NotContain("in progress");
        _caller.OnRenewals.Asked.Should().NotBeEmpty().And.OnlyContain(a => a.Person == Ann);
        if (what.Contains("the table", StringComparison.Ordinal))
            _caller.OnRenewals.Asked.Should().Equal((Ann, RenewalRowRights.Privilege));
    }

    [Theory]
    [InlineData(ClosePreview, true)]
    [InlineData(Close, true)]
    [InlineData(MistakePreview, true)]
    [InlineData(Statement, false)]
    [InlineData(TrueOutcome, true)]
    [InlineData(AdministratorsOutcome, true)]
    public async Task WriteOnTheRow_IsNeededWhereTheRouteChangesIt(string route, bool needed)
    {
        APeriodAfterIt();
        var send = await ReadyFor(route);
        var unknown = await OfAnUnknownRight(send);
        _caller.OnRenewals.Rows[Renewal] = AccessRights.Read;
        var (sent, records) = (_transactions.Count, _recordStore.Created.Count);

        var answer = await send();

        if (needed)
            Whole(answer).Should().Be(unknown);
        else
            Answered<IpRenewalByHand.MistakeStated>(answer).AlreadyRecorded.Should().BeFalse("the statement writes no renewal row");
        _transactions.Count.Should().Be(sent);
        _recordStore.Created.Count.Should().Be(needed ? records : records + 1);
    }

    [Theory]
    [InlineData(Close, true)]
    [InlineData(TrueOutcome, true)]
    [InlineData(AdministratorsOutcome, true)]
    [InlineData(Close, false)]
    [InlineData(TrueOutcome, false)]
    [InlineData(AdministratorsOutcome, false)]
    public async Task WriteOnTheRow_LostBeforeTheWrite_ChangesNoRow_AndTheAnswerIsTheSame(string route, bool answered)
    {
        var send = await ReadyFor(route);
        var unknown = await OfAnUnknownRight(send);
        var before = Copy(Row);
        var (sent, raises) = (_transactions.Count, _engine.Raises.Count);
        _caller.OnRenewals.Asked.Clear();
        _caller.OnRenewals.AfterARow = _ => _caller.OnRenewals.Rows[Renewal] = answered ? AccessRights.Read : null;

        Whole(await send()).Should().Be(unknown);

        _caller.OnRenewals.Asked.Should().Equal((Ann, RenewalRowRights.Privilege), (Ann, Renewal.ToString("D")), (Ann, Renewal.ToString("D")));
        (_transactions.Count, _engine.Raises.Count).Should().Be((sent, raises));
        (Row.RowVersion, Option(Row, "sprk_outcome")).Should().Be((before.RowVersion, Option(before, "sprk_outcome")));

        // With Write again, the same request finishes it.
        (_caller.OnRenewals.AfterARow, _caller.OnRenewals.Rows[Renewal]) = (null, AccessRights.Read | AccessRights.Write);
        (await send()).Should().NotBeOfType<ProblemHttpResult>();
        _transactions.Should().HaveCount(sent + 1);
    }

    [Theory]
    [InlineData(ClosePreview)]
    [InlineData(Close)]
    [InlineData(MistakePreview)]
    [InlineData(Statement)]
    [InlineData(TrueOutcome)]
    [InlineData(AdministratorsOutcome)]
    public async Task WhileItIsSwitchedOff_ThatIsTheAnswer_AndNoRightOnARowIsAsked(string route)
    {
        var send = await ReadyFor(route);
        _engine.Capabilities = default;
        if (route is ClosePreview or Close or MistakePreview or TrueOutcome or AdministratorsOutcome)
            _configuration[IpRenewalsOptions.EnabledKey] = "false";
        _caller.OnRenewals.Without("the table", Renewal);
        _caller.OnRenewals.Asked.Clear();

        var refusal = RefusalIn(await send());

        (refusal.Status, refusal.Code).Should().Be((503, IpErrorCodes.RenewalCloseNotAvailable));
        _caller.OnRenewals.Asked.Should().BeEmpty();
    }

    [Theory]
    [InlineData(ClosePreview, 0)]
    [InlineData(Close, 1)]
    [InlineData(MistakePreview, 0)]
    [InlineData(Statement, 0)]
    [InlineData(TrueOutcome, 1)]
    [InlineData(AdministratorsOutcome, 1)]
    public async Task WithTheRights_TheRouteAnswers_AndEachQuestionIsAskedOnce(string route, int againUnderTheLease)
    {
        var another = APeriodAfterIt().Id;
        var send = await ReadyFor(route);
        _caller.OnRenewals.Asked.Clear();

        (await send()).Should().NotBeOfType<ProblemHttpResult>();

        _caller.OnRenewals.Asked.Should().HaveCount(3 + againUnderTheLease).And.OnlyContain(a => a.Person == Ann);
        _caller.OnRenewals.Asked[0].What.Should().Be(RenewalRowRights.Privilege);
        _caller.OnRenewals.Asked.Count(a => a.What == another.ToString("D")).Should().Be(1);
        _caller.OnRenewals.Asked.Count(a => a.What == Renewal.ToString("D")).Should().Be(1 + againUnderTheLease);
    }
}
