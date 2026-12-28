using FluentAssertions;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Messages;
using Microsoft.Xrm.Sdk.Query;
using Moq;
using Sprk.Bff.Api.Models;
using Sprk.Bff.Api.Services.Ip;
using Sprk.Bff.Api.Services.Ip.Engine;
using Xunit;

namespace Sprk.Bff.Api.Tests.Integration.DataMutation.Ip;

/// <summary>
/// spaarke-ip-module-r1 (filing date of a European patent): the follow-up copies a corrected date level by level, from a PCT application to its phase rights and
/// from a European patent to its validations and its unitary patent, and closes the row when every level is done.
/// </summary>
public sealed partial class IpFactsChangedJobTests
{
    private const string FilingAction = "ASSET.FILING.RECORDED";
    private static readonly Guid EuropeanType = Guid.Parse("0b440000-0000-4000-8000-0000000000f4");
    private static readonly Guid EuroPctType = Guid.Parse("0b440000-0000-4000-8000-0000000000f5");
    private static readonly Guid DivisionalType = Guid.Parse("0b440000-0000-4000-8000-0000000000f6");
    private static readonly Guid ValidationType = Guid.Parse("0b440000-0000-4000-8000-0000000000f7");
    private static readonly Guid UnitaryType = Guid.Parse("0b440000-0000-4000-8000-0000000000f8");

    private static readonly Dictionary<Guid, (string Code, int Route, string? Creating)> EuropeanTypes = new()
    {
        [EuropeanType] = ("EP-PAT-APP", 659490000, FilingAction),
        [EuroPctType] = ("EP-PAT-EPCT", 659490004, "ASSET.NATIONAL_PHASE_ENTRY.RECORDED"),
        [DivisionalType] = ("EP-PAT-DIV", 659490000, FilingAction),
        [ValidationType] = ("XX-PAT-VAL", 659490006, FilingAction),
        [UnitaryType] = ("EP-PAT-UP", 659490005, "NONE"),
    };

    private readonly Dictionary<Guid, Entity> _actions = [];
    private readonly List<IReadOnlyList<UpdateRequest>> _transactions = [];

    /// <summary>The creating Actions, and the transaction that writes a right with its Action.</summary>
    private void WithActions()
    {
        _app.Setup(a => a.RetrieveMultipleAsync(It.Is<QueryExpression>(q => q.EntityName == "sprk_event"), It.IsAny<CancellationToken>()))
            .Returns((QueryExpression query, CancellationToken _) =>
            {
                var asked = IpCreatingActionRaiseTests.EventIdsAsked(query).ToList();
                return Task.FromResult(new EntityCollection([.. _actions.Values.Where(a => asked.Contains(a.Id))]));
            });
        _app.Setup(a => a.ExecuteTransactionAsync(It.IsAny<IReadOnlyList<OrganizationRequest>>(), It.IsAny<CancellationToken>()))
            .Returns((IReadOnlyList<OrganizationRequest> requests, CancellationToken _) =>
            {
                var updates = requests.Cast<UpdateRequest>().ToList();
                Entity RowOf(UpdateRequest r) => r.Target.LogicalName == "sprk_ipright" ? _rights[r.Target.Id] : _actions[r.Target.Id];
                if (updates.Any(r => r.ConcurrencyBehavior != ConcurrencyBehavior.IfRowVersionMatches || r.Target.RowVersion != RowOf(r)["versionnumber"].ToString()))
                    throw new System.Data.DBConcurrencyException("ConcurrencyVersionMismatch");
                foreach (var update in updates)
                {
                    foreach (var (column, value) in update.Target.Attributes)
                        RowOf(update)[column] = value;
                    RowOf(update)["modifiedon"] = _time.GetUtcNow().UtcDateTime;
                    RowOf(update)["versionnumber"] = (long)RowOf(update)["versionnumber"] + 1;
                }

                _transactions.Add(updates);
                return Task.CompletedTask;
            });
    }

    private Entity ActionOf(Guid right, DateOnly? date, IpCreatingTrigger trigger = IpCreatingTrigger.Created)
    {
        var id = IpCreatingActionWriter.ActionIdOf(right, trigger, FilingAction);
        return _actions[id] = new Entity("sprk_event", id)
        {
            ["createdby"] = new EntityReference("systemuser", Application),
            ["sprk_regardingipright"] = new EntityReference("sprk_ipright", right),
            ["sprk_eventtypecode"] = FilingAction,
            ["sprk_basedate"] = date?.ToDateTime(TimeOnly.MinValue),
            ["versionnumber"] = 30L,
        };
    }

    /// <summary>A right that others take their date from, last changed <paramref name="ago"/> before now.</summary>
    private void Between(Guid id, Guid? parent, Guid type, DateOnly? date, TimeSpan ago) =>
        Right(id, parent, type, date)["modifiedon"] = (_time.GetUtcNow() - ago).UtcDateTime;

    private static DateOnly? BaseDateOf(Entity action) => action.GetAttributeValue<DateTime?>("sprk_basedate") is { } date ? DateOnly.FromDateTime(date) : null;

    [Fact]
    public async Task ACorrectionOfAPctApplication_GoesThroughTheEuropeanPatent_ToItsParts_InOneRun_AndClosesWhenEveryLevelIsDone()
    {
        WithActions();
        Right(N(5), Pct, EuroPctType, Old);
        Right(N(2), N(5), ValidationType, Old);
        Right(N(3), N(5), UnitaryType, null);
        Right(N(4), N(5), ValidationType, Old); // with no Action
        Right(N(6), N(5), NationalType, Old); // takes its date from a PCT application, not from this right
        Right(N(7), N(2), ValidationType, Old); // below a right that gives its date to no other
        Right(N(1), Pct, ValidationType, Old); // directly below the PCT application
        var (action, entryAction) = (ActionOf(N(2), Old), ActionOf(N(5), Old));
        Changed();
        _time.Advance(IpFactsChangedJob.LateAfter);

        Count(await Run(), "copied").Should().Be(4);

        new[] { N(5), N(2), N(3), N(4) }.Select(DateOf).Should().OnlyContain(d => d == New);
        new[] { N(1), N(6), N(7) }.Select(DateOf).Should().OnlyContain(d => d == Old);
        BaseDateOf(action).Should().Be(New);
        BaseDateOf(entryAction).Should().Be(Old, "a phase right's Action does not follow the filing date");
        _writes.Select(w => w.Id).Should().Equal(N(5), N(3), N(4));
        _writes.Should().OnlyContain(w => w.Fields.Count == 2 && ((EntityReference)w.Fields["sprk_keychangebyid"]).Id == Person);
        var together = _transactions.Should().ContainSingle().Subject;
        together.Select(r => r.Target.Id).Should().Equal(N(2), action.Id);
        together[0].Target.Attributes.Should().BeEquivalentTo(new Dictionary<string, object>
        {
            ["sprk_filingdate"] = new DateTime(2026, 4, 1),
            ["sprk_keychangebyid"] = new EntityReference("systemuser", Person),
        });
        together[1].Target.Attributes.Should().BeEquivalentTo(new Dictionary<string, object> { ["sprk_basedate"] = new DateTime(2026, 4, 1) });
        Told().Should().Equal(Pct, N(1), N(2), N(3), N(4), N(5), N(6), N(7));
        StatusOf().Should().Be(ProcessingJobStatus.Pending, "a right below the European patent may still be on its way with the date it had before");

        _time.Advance(IpFactsChangedJob.SettlesAfter - TimeSpan.FromSeconds(1));
        await Run();
        StatusOf().Should().Be(ProcessingJobStatus.Pending);
        _time.Advance(TimeSpan.FromSeconds(1));
        await Run();
        StatusOf().Should().Be(ProcessingJobStatus.Completed);
        (_writes.Count, _transactions.Count).Should().Be((3, 1), "nothing was written twice");
    }

    [Theory]
    [InlineData("application")]
    [InlineData("phase right")]
    [InlineData("divisional")]
    public async Task ACorrectionOfAEuropeanPatent_IsCopiedToItsParts_AndTheRowClosesLikeThatOfAPctApplication(string which)
    {
        WithActions();
        var type = which == "application" ? EuropeanType : which == "divisional" ? DivisionalType : EuroPctType;
        Right(N(1), null, type, New);
        Right(N(2), N(1), ValidationType, Old);
        Right(N(3), N(1), UnitaryType, Old);
        Right(N(4), N(1), ValidationType, Newer);
        Right(N(5), N(1), DivisionalType, Old); // has a date of its own
        Right(N(6), N(5), ValidationType, Old); // comes from that one
        var action = ActionOf(N(2), Old, IpCreatingTrigger.Confirmed);
        Changed(right: N(1));
        _time.Advance(IpFactsChangedJob.LateAfter);

        var result = await Run();

        (Count(result, "copied"), Count(result, "otherDate"), Count(result, "closed")).Should().Be((2, 1, 1));
        new[] { N(2), N(3) }.Select(DateOf).Should().OnlyContain(d => d == New);
        (DateOf(N(4)), DateOf(N(5)), DateOf(N(6))).Should().Be((Newer, Old, Old));
        BaseDateOf(action).Should().Be(New);
        StatusOf().Should().Be(ProcessingJobStatus.Completed, "no right that others take the date from was written");
    }

    /// <summary>The copy goes on only below a right that holds the corrected date now.</summary>
    [Theory]
    [InlineData("another date")]
    [InlineData("not written")]
    [InlineData("no date to give")]
    public async Task BelowARightThatDoesNotHaveTheNewDate_NothingIsWritten(string what)
    {
        WithActions();
        Right(N(1), Pct, EuroPctType, what == "another date" ? Newer : what == "not written" ? Old : null);
        Right(N(2), N(1), ValidationType, Old);
        Right(N(3), N(1), UnitaryType, null);
        var action = ActionOf(N(2), Old);
        if (what == "no date to give")
            Right(Pct, null, PctType, null);
        if (what == "not written")
            _beforeRightWrite = id => _rights[id]["versionnumber"] = 99L;
        Changed();
        _time.Advance(IpFactsChangedJob.LateAfter);

        await Run();

        (DateOf(N(2)), DateOf(N(3)), BaseDateOf(action)).Should().Be((Old, null, Old));
        _writes.Should().BeEmpty();
        _transactions.Should().BeEmpty();
        StatusOf().Should().Be(what == "not written" ? ProcessingJobStatus.Pending : ProcessingJobStatus.Completed, "a right with its own date is no work left");

        if (what != "not written")
            return;
        Content().NotCopied.Should().Equal(new IpRefusedRight(N(1), "ip_date_copy.version_moved"));
        _beforeRightWrite = null;
        await Run();
        (DateOf(N(1)), DateOf(N(2)), DateOf(N(3)), BaseDateOf(action)).Should().Be((New, New, New, New));
        Content().NotCopied.Should().BeNull();
    }

    /// <summary>A stop between two levels: the next run finds the European patent with the new date and goes on below it.</summary>
    [Fact]
    public async Task ARunThatEndsBetweenTheLevels_IsFollowedByOneThatGoesOnBelow()
    {
        WithActions();
        Right(N(1), Pct, EuroPctType, Old);
        Right(N(2), N(1), ValidationType, Old);
        var action = ActionOf(N(2), Old);
        Changed();
        _time.Advance(IpFactsChangedJob.LateAfter);
        _beforeRightWrite = _ => _time.Advance(IpFactsChangedJob.CopyTimeLimit);

        await Run();
        (DateOf(N(1)), DateOf(N(2))).Should().Be((New, Old));
        StatusOf().Should().Be(ProcessingJobStatus.Pending);

        await Run();
        (DateOf(N(2)), BaseDateOf(action)).Should().Be((New, New));
        StatusOf().Should().Be(ProcessingJobStatus.Pending, "the European patent got its date just now");

        _time.Advance(IpFactsChangedJob.SettlesAfter);
        await Run();
        StatusOf().Should().Be(ProcessingJobStatus.Completed);
    }

    /// <summary>
    /// The levels in a row. The copy can give the European patent its date long after the row was created, when <see cref="IpFactsChangedJob.LateAfter"/> is over. A
    /// validation that was checked against its earlier date just before may be stored for <see cref="IpFactsChangedJob.LongestWrite"/> after that; the pass that
    /// closes the row starts later and gives it the date.
    /// </summary>
    [Fact]
    public async Task ARightThatIsStoredWithTheEarlierDate_AfterTheEuropeanPatentGotTheNewOne_StillGetsIt()
    {
        WithActions();
        Between(N(1), Pct, EuroPctType, Old, TimeSpan.FromDays(300));
        Changed();
        _beforeRightWrite = id => _rights[id]["versionnumber"] = (long)_rights[id]["versionnumber"] + 1;
        _time.Advance(3 * IpFactsChangedJob.LateAfter);
        await Run();
        _beforeRightWrite = null;
        await Run();
        DateOf(N(1)).Should().Be(New);

        _time.Advance(IpFactsChangedJob.LongestWrite);
        await Run();
        StatusOf().Should().Be(ProcessingJobStatus.Pending, "the last one may just be on its way");
        Right(N(2), N(1), ValidationType, Old);
        var action = ActionOf(N(2), Old);

        _time.Advance(IpFactsChangedJob.ClockMargin);
        await Run();
        (DateOf(N(2)), BaseDateOf(action)).Should().Be((New, New));
        StatusOf().Should().Be(ProcessingJobStatus.Completed);
        IpFactsChangedJob.SettlesAfter.Should().Be(IpFactsChangedJob.LongestWrite + IpFactsChangedJob.ClockMargin);
    }

    /// <summary>A part that can't get the date: the reason is in its row, passes start with every run for a day and then once a day, and the row stays open.</summary>
    [Fact]
    public async Task APartWhoseActionRunsFromAnotherDate_StaysAsItIs_WithTheReasonInTheRow_AndPassesGetRare()
    {
        WithActions();
        Right(N(1), null, EuropeanType, New);
        Right(N(2), N(1), ValidationType, Old);
        Right(N(3), N(1), ValidationType, Old);
        var (action, second) = (ActionOf(N(2), Newer), ActionOf(N(3), Old));
        Changed(right: N(1));

        await Run();
        (DateOf(N(2)), BaseDateOf(action)).Should().Be((Old, Newer), "an earlier difference is not settled here");
        (DateOf(N(3)), BaseDateOf(second)).Should().Be((New, New));
        Content().NotCopied.Should().Equal(new IpRefusedRight(N(2), "ip_date_copy.action_other_date"));

        _time.Advance(IpFactsChangedJob.RareAfter);
        (await PassesIn(2 * IpFactsChangedJob.RareInterval)).Should().Be(2);
        StatusOf().Should().Be(ProcessingJobStatus.Pending);

        // A person settles it: the next pass finds nothing left over.
        Right(N(2), N(1), ValidationType, New);
        _time.Advance(IpFactsChangedJob.RareInterval);
        await Run();
        StatusOf().Should().Be(ProcessingJobStatus.Completed);
        Content().Should().BeEquivalentTo(new IpFactsChange(N(1), [IpFactsChangeKind.FilingDate], Person));
        _log.Messages.Should().NotContain(m => m.Contains("2026-0", StringComparison.Ordinal), "ids and codes only");
    }

    [Fact]
    public async Task TheRightsWithoutTheDate_HaveALimitInTheRow()
    {
        WithActions();
        Right(N(1), null, EuropeanType, New);
        foreach (var n in Enumerable.Range(2, IpFactsChange.MaxNotCopied + 5))
        {
            Right(N(n), N(1), ValidationType, Old);
            ActionOf(N(n), Newer);
        }

        Changed(right: N(1));
        await Run();

        Content().NotCopied!.Select(r => r.RightId).Should().Equal(Enumerable.Range(2, IpFactsChange.MaxNotCopied).Select(N));
        _rows.Updates.Should().OnlyContain(u => ((string)u.Fields["sprk_payload"]).Length < 50_000);
    }

    /// <summary>The run's limit of copies holds for all levels together, and the next run goes on where the levels are not done.</summary>
    [Fact]
    public async Task TheLimitOfCopies_HoldsForAllLevelsTogether()
    {
        WithActions();
        Right(N(1), Pct, EuroPctType, Old);
        var parts = Enumerable.Range(2, IpFactsChangedJob.MaxCopiesPerRun).Select(N).ToList();
        parts.ForEach(id => Right(id, N(1), UnitaryType, Old));
        Changed();

        await Run();
        _writes.Should().HaveCount(IpFactsChangedJob.MaxCopiesPerRun);
        _engine.FactsCalls.Should().BeEmpty();

        await Run();
        parts.Should().OnlyContain(id => DateOf(id) == New);
        _writes.Should().HaveCount(IpFactsChangedJob.MaxCopiesPerRun + 1);
    }

    /// <summary>Rights below each other in a circle are gone through once.</summary>
    [Fact]
    public async Task ACircleOfRights_EndsTheCopy()
    {
        WithActions();
        Between(N(1), Pct, EuroPctType, New, TimeSpan.FromDays(1));
        Right(N(2), N(1), UnitaryType, Old);
        _rights[Pct]["sprk_parentrightid"] = new EntityReference("sprk_ipright", N(1));
        Changed();
        _time.Advance(IpFactsChangedJob.LateAfter);

        await Run();

        DateOf(N(2)).Should().Be(New);
        StatusOf().Should().Be(ProcessingJobStatus.Completed);
    }
}
