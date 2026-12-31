using FluentAssertions;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.Extensions.Logging;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Messages;
using Moq;
using Sprk.Bff.Api.Services.Ip;
using Sprk.Bff.Api.Services.Ip.Engine;
using Xunit;
using static Sprk.Bff.Api.Tests.Integration.DataMutation.Ip.IpLogLines;

namespace Sprk.Bff.Api.Tests.Integration.DataMutation.Ip;

/// <summary>
/// spaarke-ip-module-r1: a creating Action that was created between the read of the right's Actions and the write of its date runs from the replaced date. After
/// the save it is moved once, in a transaction of its own with a change request of its own, while the right holds the date that was saved. The right is saved
/// whatever comes of it, so the answer never says that nothing was changed.
/// </summary>
public sealed partial class IpBaseDateChangeTests
{
    private int _transactionsSent;

    /// <summary>At the write of the right's date the row holds <paramref name="then"/> and, unless said, its Action is there; <paramref name="atTheMove"/> runs at the
    /// second transaction.</summary>
    private void CreatedInBetween(string? then = "2026-04-01", string column = "sprk_filingdate", bool withAction = true, string code = FilingCode, Action? atTheMove = null) =>
        _beforeTransaction = () =>
        {
            if (++_transactionsSent == 2)
                atTheMove?.Invoke();
            if (_transactionsSent != 1)
                return;
            StoredRight[column] = then;
            if (withAction)
                AddAction(IpCreatingTrigger.Created, code: code);
        };

    private void SavedWithTheNotice(IResult result) =>
        result.Should().BeOfType<Ok<IpPctFilingDateCorrection.CorrectionAnswer>>().Subject.Value!
            .Notices.Should().ContainSingle().Which.Code.Should().Be("ip_filing_type.action_other_date");

    [Theory]
    [InlineData("sprk_filingdate", FilingCode)]
    [InlineData("sprk_nationalphaseentrydate", NpeCode)]
    public async Task LateAction_CreatedInBetween_IsMovedOnce_WithARequestOfItsOwn(string column, string code)
    {
        Code(code);
        StoredRight[column] = "2026-03-14";
        CreatedInBetween(column: column, code: code);

        (await ChangeLogged($$"""{"{{column}}":"2026-04-01"}""")).Should().BeOfType<NoContent>();

        _transactionsSent.Should().Be(2);
        _writes.Should().ContainSingle("the right is written once");
        var requests = _committed.Should().ContainSingle().Subject;
        var move = requests[0].Should().BeOfType<UpdateRequest>().Subject;
        move.ConcurrencyBehavior.Should().Be(ConcurrencyBehavior.IfRowVersionMatches);
        (move.Target.Id, move.Target.RowVersion).Should().Be((ActionId(IpCreatingTrigger.Created, code), "3"));
        move.Target.Attributes.Should().BeEquivalentTo(new Dictionary<string, object> { ["sprk_basedate"] = CorrectedDate });
        IpFactsChange.TryRead((string)requests[1].Should().BeOfType<CreateRequest>().Subject.Target["sprk_payload"], out var change).Should().BeTrue();
        change.Should().BeEquivalentTo(new IpFactsChange(RightId, [IpFactsChangeKind.ActionDate], ActingUser));
        requests.Should().HaveCount(2);
        _jobs.Stored.Should().HaveCount(2);
        _log.Lines.Should().ContainSingle(l => l.Message.Contains("ip_date_copy.late_action_moved", StringComparison.Ordinal))
            .Which.Level.Should().Be(LogLevel.Information);
        _log.Lines.Should().NotContain(l => NamesYear(l.Message, "2026"), "ids and codes only");
    }

    [Fact]
    public async Task LateAction_NothingFound_WritesNothingMore()
    {
        CreatedInBetween(withAction: false);

        (await ChangeLogged(Corrected)).Should().BeOfType<NoContent>();

        _transactionsSent.Should().Be(1);
        _jobs.Stored.Should().ContainSingle();
    }

    /// <summary>A cleared date leaves none to move to: the Action that was created in between is only spoken of.</summary>
    [Theory]
    [InlineData("the replaced date", true)]
    [InlineData("another date", false)]
    [InlineData("none", false)]
    [InlineData("a fault", true)]
    public async Task LateAction_AfterAClearedDate_IsSpokenOf_AndStaysAsItIs(string what, bool said)
    {
        StoredRight["sprk_lifecycle"] = Planned;
        CreatedInBetween(then: null, withAction: what is not ("none" or "a fault"));
        var first = _beforeTransaction!;
        _beforeTransaction = () =>
        {
            first();
            if (what == "another date")
                _actionRows.Values.Single()["sprk_basedate"] = CorrectedDate;
            if (what == "a fault")
                _app.Setup(a => a.RetrieveMultipleAsync(It.Is<Microsoft.Xrm.Sdk.Query.QueryExpression>(q => q.EntityName == "sprk_event"), It.IsAny<CancellationToken>()))
                    .ThrowsAsync(new TimeoutException("down"));
        };

        var result = await ChangeLogged("""{"sprk_filingdate":null}""");

        if (said)
            SavedWithTheNotice(result);
        else
            result.Should().BeOfType<NoContent>();
        _transactionsSent.Should().Be(1, "nothing is moved");
        _writes.Should().ContainSingle();
        _jobs.Stored.Should().ContainSingle("the right's own change request");
        _log.Lines.Should().NotContain(l => NamesYear(l.Message, "2026"), "ids and codes only");
    }

    /// <summary>The first date of a right replaced none, so the Actions are not read once more.</summary>
    [Fact]
    public async Task LateAction_AfterAFirstDate_IsNotLookedFor()
    {
        StoredRight["sprk_filingdate"] = null;
        CreatedInBetween();

        (await ChangeLogged(Corrected)).Should().BeOfType<NoContent>();

        _transactionsSent.Should().Be(1);
    }

    /// <summary>The right was set back in between: the Action runs from the date it has, and stays.</summary>
    [Fact]
    public async Task LateAction_WhenTheRightHoldsTheReplacedDateAgain_StaysAsItIs()
    {
        CreatedInBetween(then: "2026-03-14");

        (await ChangeLogged(Corrected)).Should().BeOfType<NoContent>();

        _transactionsSent.Should().Be(1);
        _actionRows.Values.Single()["sprk_basedate"].Should().Be(StoredActionDate);
    }

    /// <summary>The right is saved; the Action could not follow: the answer says so, and the log has the ids and a code.</summary>
    [Theory]
    [InlineData("the Action changed", "version_moved")]
    [InlineData("a fault", "fault")]
    [InlineData("no owner team", "not_recorded")]
    [InlineData("a third date", "version_moved")]
    [InlineData("two Actions", "two_actions")]
    [InlineData("someone else's", "action_not_ours")]
    public async Task LateAction_ThatCantFollow_IsSavedWithTheNotice(string what, string reason)
    {
        CreatedInBetween(then: what == "a third date" ? "2026-05-05" : "2026-04-01", atTheMove: () =>
        {
            if (what == "a fault")
                throw new TimeoutException("down");
            _actionRows.Values.Single()["versionnumber"] = 9L;
        });
        var first = _beforeTransaction!;
        _beforeTransaction = () =>
        {
            first();
            if (_transactionsSent != 1)
                return;
            if (what == "no owner team")
                _jobs.Teams.Clear();
            if (what == "two Actions")
                AddAction(IpCreatingTrigger.Confirmed);
            if (what == "someone else's")
                AddAction(IpCreatingTrigger.Created, "another_creator");
        };

        SavedWithTheNotice(await ChangeLogged(Corrected));

        _writes.Should().ContainSingle();
        _committed.Should().BeEmpty();
        _actionRows.Values.Should().OnlyContain(a => (DateTime)a["sprk_basedate"] == StoredActionDate);
        _jobs.Stored.Should().ContainSingle("the right's own change request");
        Warnings($"Code: ip_date_copy.{reason} ").Should().ContainSingle().Which.Should().Contain(RightId.ToString("D"));
        _log.Lines.Should().NotContain(l => NamesYear(l.Message, "2026"), "ids and codes only");
    }

    // ── The copy to a validation in the request ─────────────────────────────────────────────────────────────────────────

    [Fact]
    public async Task LateAction_OfAValidationBelow_IsMovedOnce_AfterItsRightWasWritten()
    {
        EuropeanWorld();
        Below(Phase(1), type: ValidationType);
        _beforePhaseWrite = id => ActionOf(id);

        Saved(await Correct()).Rights.Should().Equal(Row(Phase(1), "FOLLOWED"));

        FilingDateOf(Phase(1)).Should().Be("2026-04-01");
        var requests = _committed.Should().ContainSingle().Subject;
        requests.Select(r => r.GetType()).Should().Equal(typeof(UpdateRequest), typeof(CreateRequest));
        _actionRows.Values.Single()["sprk_basedate"].Should().Be(CorrectedDate);
    }

    /// <summary>The right has the date; the Action follows with the job.</summary>
    [Fact]
    public async Task LateAction_OfAValidationBelow_ThatCantFollowYet_IsNotYet()
    {
        EuropeanWorld();
        Below(Phase(1), type: ValidationType);
        _beforePhaseWrite = id =>
        {
            var action = ActionOf(id);
            _beforeTransaction = () => action["versionnumber"] = 9L;
        };

        Saved(await Correct()).Rights.Should().Equal(Row(Phase(1), "NOT_YET"));

        FilingDateOf(Phase(1)).Should().Be("2026-04-01", "the right is saved");
        _committed.Should().BeEmpty();
        _actionRows.Values.Single()["sprk_basedate"].Should().Be(StoredActionDate);
        Warnings("Code: ip_date_copy.version_moved ").Should().NotBeEmpty();
    }

    [Fact]
    public async Task LateAction_OfAValidationBelow_ThatWasSetBackInBetween_StaysAsItIs()
    {
        EuropeanWorld();
        Below(Phase(1), type: ValidationType);
        _beforePhaseWrite = id =>
        {
            ActionOf(id);
            // The application's read of the right after the write finds the replaced date again.
            _app.Setup(a => a.RetrieveAsync("sprk_ipright", id, It.IsAny<string[]>(), It.IsAny<CancellationToken>()))
                .ReturnsAsync(new Entity("sprk_ipright", id) { ["sprk_filingdate"] = StoredActionDate, ["versionnumber"] = 42L });
        };

        await Correct();

        _committed.Should().BeEmpty();
        _actionRows.Values.Single()["sprk_basedate"].Should().Be(StoredActionDate);
    }
}
