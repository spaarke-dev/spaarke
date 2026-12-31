using FluentAssertions;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.Extensions.Logging;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Messages;
using Microsoft.Xrm.Sdk.Query;
using Moq;
using Sprk.Bff.Api.Services.Ip;
using Sprk.Bff.Api.Services.Ip.Engine;
using Xunit;
using static Sprk.Bff.Api.Tests.Integration.DataMutation.Ip.IpLogLines;

namespace Sprk.Bff.Api.Tests.Integration.DataMutation.Ip;

/// <summary>
/// spaarke-ip-module-r1 (filing date of a European patent): another filing date of a European patent through the typed base-date change. The validations and
/// the unitary patent below it that the caller can read get the date; a validation's creating Action runs from that date, so both are written in one
/// transaction or neither is.
/// </summary>
public sealed partial class IpBaseDateChangeTests
{
    private const string UnitaryCode = "NONE";
    private static readonly Guid ValidationType = Guid.Parse("0b400000-0000-4000-8000-0000000000f4");
    private static readonly Guid UnitaryType = Guid.Parse("0b400000-0000-4000-8000-0000000000f5");
    private static readonly DateTime CorrectedDate = new(2026, 4, 1, 0, 0, 0, DateTimeKind.Unspecified);

    /// <summary>The right is a European patent filed on 2026-03-14; validations and unitary patents can be below it.</summary>
    private void EuropeanWorld(string code = "EP-PAT-APP")
    {
        PctWorld();
        _caller.Rows[$"sprk_ipfilingtype_refs({FilingType:D})"]["sprk_code"] = code;
        _caller.Rows[$"sprk_ipfilingtype_refs({ValidationType:D})"] = new() { ["sprk_route"] = 659490006L, ["sprk_creatingactioncode"] = FilingCode };
        _caller.Rows[$"sprk_ipfilingtype_refs({UnitaryType:D})"] = new() { ["sprk_route"] = 659490005L, ["sprk_creatingactioncode"] = UnitaryCode };
    }

    /// <summary>The creating Action of a right below, as the application wrote it.</summary>
    private Entity ActionOf(Guid right, IpCreatingTrigger trigger = IpCreatingTrigger.Created, string code = FilingCode)
    {
        var row = new Entity("sprk_event", IpCreatingActionWriter.ActionIdOf(right, trigger, code))
        {
            ["createdby"] = new EntityReference("systemuser", AppIdentity),
            ["sprk_regardingipright"] = new EntityReference("sprk_ipright", right),
            ["sprk_eventtypecode"] = code,
            ["sprk_basedate"] = StoredActionDate,
            ["versionnumber"] = ActionVersion,
        };
        return _actionRows[row.Id] = row;
    }

    private string? FilingDateOf(Guid right) => (string?)_caller.Rows[$"sprk_iprights({right:D})"]["sprk_filingdate"];

    /// <summary>Neither the right nor any of its Actions was written.</summary>
    private void NotCopied(Guid right, params Entity[] actions)
    {
        FilingDateOf(right).Should().Be("2026-03-14");
        _phaseWrites.Should().NotContain(w => w.Id == right);
        _committed.Should().NotContain(c => c.OfType<UpdateRequest>().Any(r => r.Target.Id == right));
        actions.Should().OnlyContain(a => (long)a["versionnumber"] == ActionVersion);
    }

    [Theory]
    [InlineData("EP-PAT-APP")]
    [InlineData("EP-PAT-EPCT")]
    [InlineData("EP-PAT-DIV")]
    public async Task PartCorrection_TheReadablePartsBelow_GetTheDate_AndNoOtherRight(string code)
    {
        EuropeanWorld(code);
        Below(Phase(1), type: UnitaryType);
        Below(Phase(2), type: ValidationType);
        Below(Phase(3), date: null, type: ValidationType);
        Below(Phase(4), date: "2025-01-01", type: ValidationType);
        Below(Phase(5), type: NationalType);
        Below(Phase(6), type: DirectType);

        Saved(await Correct()).Rights.Should().Equal(
            Row(Phase(1), "FOLLOWED"), Row(Phase(2), "FOLLOWED"), Row(Phase(3), "FOLLOWED"), Row(Phase(4), "OTHER_DATE"));

        _phaseWrites.Select(w => w.Id).Should().Equal([Phase(1), Phase(2), Phase(3)], "with no Action there only the right is written");
        _phaseWrites.Should().AllSatisfy(w => w.Fields.Should().BeEquivalentTo(new Dictionary<string, object>
        {
            ["sprk_filingdate"] = CorrectedDate,
            [IpKeyChangePerson.Column] = new EntityReference("systemuser", ActingUser),
        }));
        _actionRows.Should().BeEmpty("the copy makes no Action");
        _jobs.Single().Change.ReplacedDate.Should().Be(new DateOnly(2026, 3, 14));
    }

    /// <summary>Under each id the Action can have, whatever state it is in: the right and the Action in one transaction, each on the version read.</summary>
    [Theory]
    [InlineData(Created, 0)]
    [InlineData(Confirmed, 0)]
    [InlineData(Created, 1)]
    public async Task PartCorrection_AValidationWithItsAction_IsWrittenWithIt_InOneTransaction(bool created, int state)
    {
        EuropeanWorld();
        Below(Phase(1), type: ValidationType);
        var action = ActionOf(Phase(1), created ? IpCreatingTrigger.Created : IpCreatingTrigger.Confirmed);
        action["statecode"] = new OptionSetValue(state);
        action["statuscode"] = new OptionSetValue(state == 0 ? 1 : 5);
        ActionOf(Phase(1), IpCreatingTrigger.Created, NpeCode); // another code's Action does not run from this date

        Saved(await Correct()).Rights.Should().Equal(Row(Phase(1), "FOLLOWED"));

        var requests = _committed.Should().ContainSingle("the right and its Action are one transaction").Subject.Cast<UpdateRequest>().ToList();
        requests.Should().OnlyContain(r => r.ConcurrencyBehavior == ConcurrencyBehavior.IfRowVersionMatches);
        requests.Select(r => (r.Target.LogicalName, r.Target.Id, r.Target.RowVersion)).Should().Equal(
            ("sprk_ipright", Phase(1), "40"), ("sprk_event", action.Id, "3"));
        requests[0].Target.Attributes.Should().BeEquivalentTo(new Dictionary<string, object>
        {
            ["sprk_filingdate"] = CorrectedDate,
            [IpKeyChangePerson.Column] = new EntityReference("systemuser", ActingUser),
        });
        requests[1].Target.Attributes.Should().BeEquivalentTo(new Dictionary<string, object> { ["sprk_basedate"] = CorrectedDate });
        _phaseWrites.Should().BeEmpty("the right is not written on its own");
        _log.Lines.Should().NotContain(l => l.Level >= LogLevel.Warning);
    }

    /// <summary>A right and an Action that both have no date yet agree.</summary>
    [Fact]
    public async Task PartCorrection_AValidationAndItsActionWithoutADate_BothGetIt()
    {
        EuropeanWorld();
        Below(Phase(1), date: null, type: ValidationType);
        var action = ActionOf(Phase(1));
        action["sprk_basedate"] = null;

        Saved(await Correct()).Rights.Should().Equal(Row(Phase(1), "FOLLOWED"));

        FilingDateOf(Phase(1)).Should().Be("2026-04-01");
        action["sprk_basedate"].Should().Be(CorrectedDate);
    }

    /// <summary>Neither the right nor the Action is written, the answer says only that the right is not there yet, and the other rights go on. The reason is in
    /// the log, as a code.</summary>
    [Theory]
    [InlineData("two", "two_actions")]
    [InlineData("another_creator", "action_not_ours")]
    [InlineData("on_behalf_of_a_user", "action_not_ours")]
    [InlineData("another_right", "action_not_ours")]
    [InlineData("another_code", "action_not_ours")]
    [InlineData("another_date", "action_other_date")]
    [InlineData("no_date", "action_other_date")]
    [InlineData("no_version", "action_not_read")]
    [InlineData("actions_not_read", "action_not_read")]
    [InlineData("no_identity", "action_not_read")]
    [InlineData("no_creating_code", "action_not_read")]
    [InlineData("unknown_creating_code", "action_not_read")]
    public async Task PartCorrection_AnActionThatIsNotAsItShouldBe_LeavesBothAsTheyAre(string shape, string reason)
    {
        EuropeanWorld();
        Below(Phase(1), type: ValidationType);
        Below(Phase(2), type: UnitaryType);
        var action = ActionOf(Phase(1));
        Entity[] actions = [action];
        switch (shape)
        {
            case "two": actions = [action, ActionOf(Phase(1), IpCreatingTrigger.Confirmed)]; break;
            case "another_creator": action["createdby"] = new EntityReference("systemuser", Guid.NewGuid()); break;
            case "on_behalf_of_a_user": action["createdonbehalfby"] = new EntityReference("systemuser", Guid.NewGuid()); break;
            case "another_right": action["sprk_regardingipright"] = new EntityReference("sprk_ipright", OtherRight); break;
            case "another_code": action["sprk_eventtypecode"] = NpeCode; break;
            case "another_date": action["sprk_basedate"] = new DateTime(2026, 3, 13); break;
            case "no_date": action["sprk_basedate"] = null; break;
            case "no_version": action.Attributes.Remove("versionnumber"); break;
            // The right's own change reads its Action and asks for the application's identity first; the copy does so after it.
            case "actions_not_read":
                _beforeTransaction = () => _app.Setup(a => a.RetrieveMultipleAsync(
                        It.Is<QueryExpression>(q => q.EntityName == "sprk_event" && IpCreatingActionRaiseTests.EventIdsAsked(q).Contains(action.Id)), It.IsAny<CancellationToken>()))
                    .ThrowsAsync(new TimeoutException("down"));
                break;
            case "no_identity":
                _beforeTransaction = () => _app.Setup(a => a.GetCurrentIdentityIdAsync(It.IsAny<CancellationToken>())).ReturnsAsync(Guid.Empty);
                break;
            default:
                _caller.Rows[$"sprk_ipfilingtype_refs({ValidationType:D})"]["sprk_creatingactioncode"] = shape == "no_creating_code" ? null : "SOMETHING.ELSE";
                break;
        }

        var baseDates = actions.Select(a => a["sprk_basedate"]).ToList();

        Saved(await Correct()).Rights.Should().Equal(Row(Phase(1), "NOT_YET"), Row(Phase(2), "FOLLOWED"));

        FilingDateOf(Phase(1)).Should().Be("2026-03-14");
        _phaseWrites.Select(w => w.Id).Should().Equal(Phase(2));
        _committed.Should().BeEmpty();
        actions.Select(a => a["sprk_basedate"]).Should().Equal(baseDates);
        Warnings($"Code: ip_date_copy.{reason} ").Should().ContainSingle().Which.Should().Contain(Phase(1).ToString("D"));
        _log.Lines.Should().NotContain(l => NamesYear(l.Message, "2026"), "ids and codes only");
    }

    /// <summary>The right or its Action changes between the read and the write: the transaction stores neither.</summary>
    [Theory]
    [InlineData("right")]
    [InlineData("action")]
    [InlineData("fault")]
    public async Task PartCorrection_AChangeInBetween_StoresNeither(string what)
    {
        EuropeanWorld();
        Below(Phase(1), type: ValidationType);
        var action = ActionOf(Phase(1));
        var transactions = 0;
        _beforeTransaction = () =>
        {
            if (++transactions != 2)
                return; // the correction itself comes first
            if (what == "fault")
                throw new TimeoutException("down");
            if (what == "right")
                _caller.Rows[$"sprk_iprights({Phase(1):D})"]["versionnumber"] = 41L;
            else
                action["versionnumber"] = 9L;
        };

        Saved(await Correct()).Rights.Should().Equal(Row(Phase(1), "NOT_YET"));

        transactions.Should().Be(2);
        FilingDateOf(Phase(1)).Should().Be("2026-03-14");
        action["sprk_basedate"].Should().Be(StoredActionDate);
        Warnings($"Code: ip_date_copy.{(what == "fault" ? "fault" : "version_moved")} ").Should().ContainSingle();
    }

    /// <summary>A right that already has the date is there; its Action follows when it still runs from the replaced date. Another difference is an older matter
    /// and stays as it is.</summary>
    [Theory]
    [InlineData(14, true)]
    [InlineData(13, false)]
    public async Task PartCorrection_AValidationThatHasTheDateAlready_GetsItsActionFromTheReplacedDateOnly(int day, bool moved)
    {
        EuropeanWorld();
        Below(Phase(1), date: "2026-04-01", type: ValidationType);
        var action = ActionOf(Phase(1));
        action["sprk_basedate"] = new DateTime(2026, 3, day);

        Saved(await Correct()).Rights.Should().Equal(Row(Phase(1), "FOLLOWED"));

        action["sprk_basedate"].Should().Be(moved ? CorrectedDate : new DateTime(2026, 3, day));
        _phaseWrites.Should().BeEmpty();
    }

    [Fact]
    public async Task PartCorrection_BelowAPctApplication_APartIsNotNamedAndNotWritten()
    {
        EuropeanWorld("WO-PAT-PCT");
        Below(Phase(1), type: ValidationType);
        ActionOf(Phase(1));

        Saved(await Correct()).Rights.Should().BeEmpty();
        NotCopied(Phase(1), [.. _actionRows.Values]);
    }

    /// <summary>The answer is the same with parts the caller can't open, whatever becomes of them.</summary>
    [Fact]
    public async Task PartCorrection_TheAnswerIsByteEqual_WithAndWithoutPartsTheCallerCannotRead()
    {
        EuropeanWorld();
        var without = await BytesOf(await Correct());
        StoredRight["sprk_filingdate"] = "2026-03-14";
        _jobs.Stored.Clear();
        foreach (var n in new[] { 1, 2 })
        {
            Below(Phase(n), type: ValidationType);
            _caller.Denied.Add($"sprk_iprights({Phase(n):D})");
        }

        var action = ActionOf(Phase(1));
        List();
        var with = await BytesOf(await Correct());

        with.Should().Be(without).And.StartWith("200|");
        NotCopied(Phase(1), action);
    }
}
