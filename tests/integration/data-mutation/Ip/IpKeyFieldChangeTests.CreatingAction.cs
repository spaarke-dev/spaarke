using System.Globalization;
using System.Text.Json;
using FluentAssertions;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Query;
using Moq;
using Spaarke.Dataverse;
using Sprk.Bff.Api.Infrastructure.Dataverse;
using Sprk.Bff.Api.Infrastructure.ExternalAccess;
using Sprk.Bff.Api.Services.Ip;
using Sprk.Bff.Api.Services.Ip.Engine;
using Sprk.Bff.Api.Services.RecordCreation;
using Sprk.Bff.Api.Tests.TestInfrastructure;
using Xunit;
using static Sprk.Bff.Api.Tests.Integration.DataMutation.Ip.IpLogLines;

namespace Sprk.Bff.Api.Tests.Integration.DataMutation.Ip;

/// <summary>
/// spaarke-ip-module-r1: a filing type change to a type with another creating Action code. An Action of the earlier type stays, nothing new is
/// written beside it, and the answer says so; an active right without an Action gets the new type's once, after the write; what can't be read
/// changes nothing. The key-field change and the real raiser and writer run over one set of Action rows.
/// </summary>
public partial class IpKeyFieldChangeTests
{
    private const string ActionToken = "key-field-caller-token";
    private const string Left = "The Action and Tasks of the earlier filing type are still there and aren't recalculated. " +
        "No Action was created for the new filing type, so its Tasks are missing. Please check them.";
    private const string LeftNoneNeeded = "The Action and Tasks of the earlier filing type are still there and aren't recalculated. Please check them.";
    private const string DeletedEarlier = "The Action for this filing type was deleted earlier. Please record it by hand.";
    private const string OtherDate = "The Action of this filing type runs from another date than the one on this record. " +
        "Please set the date again, so that its Tasks can be checked.";
    private const long PlannedLifecycle = 659490000, ActiveLifecycle = 659490001, ClosedLifecycle = 659490003;

    private static readonly Guid EntryType = Guid.Parse("a0260000-0000-4000-8000-0000000000e1");
    private static readonly Guid NoneType = Guid.Parse("a0260000-0000-4000-8000-0000000000e2");
    private static readonly Guid SecondFilingCodeType = Guid.Parse("a0260000-0000-4000-8000-0000000000e3");

    private readonly Dictionary<Guid, Entity> _actions = [];
    private readonly StubRulesEngine _actionEngine = new();
    private readonly IpCreatingActionRaiseTests.ListLogger<IpKeyFieldChangeTests> _changeLog = new();
    private int _writesAtTheCreate = -1;

    /// <summary>What the caller holds on the right when the raise asks.</summary>
    private Func<AccessRights> _rightsAtTheRaise = () => AccessRights.Read | AccessRights.Write | AccessRights.AppendTo;

    /// <summary>The right on <paramref name="type"/> with both dates, and types of each creating code.</summary>
    private void ActionWorld(Guid type, long lifecycle = ActiveLifecycle)
    {
        foreach (var (id, code) in new[] { (FilingType, FilingActionCode), (EntryType, EntryActionCode), (NoneType, "NONE"), (SecondFilingCodeType, FilingActionCode) })
        {
            _caller.Rows[TypeRow(id)] = FilingTypeRow("TT-PAT-ONE", requiredFacts: null);
            _caller.Rows[TypeRow(id)]["sprk_creatingactioncode"] = code;
        }

        StoredRightRow["_sprk_stageid_value"] = Stage.ToString("D");
        StoredRightRow["sprk_lifecycle"] = lifecycle;
        StoredRightRow["_sprk_closedreasonid_value"] = null;
        _caller.Rows[$"sprk_ipstage_refs({Stage:D})"]["sprk_lifecycle"] = lifecycle;
        if (lifecycle == ClosedLifecycle)
            StoredNonRoutineClose();
        StoredRightRow["_sprk_filingtypeid_value"] = type.ToString("D");
        StoredRightRow["sprk_filingdate"] = "2024-06-01";
        StoredRightRow["sprk_nationalphaseentrydate"] = "2025-01-10";
        _appOnly.Setup(e => e.RetrieveMultipleAsync(It.Is<QueryExpression>(q => q.EntityName == "sprk_event"), It.IsAny<CancellationToken>()))
            .ReturnsAsync((QueryExpression query, CancellationToken _) => ActionRows(query));
    }

    private EntityCollection ActionRows(QueryExpression query) =>
        new([.. IpCreatingActionRaiseTests.EventIdsAsked(query).Select(id => _actions.GetValueOrDefault(id)).OfType<Entity>()]);

    private DateTime StoredDate(string column) => DateTime.Parse((string)StoredRightRow[column]!, CultureInfo.InvariantCulture);

    /// <summary>The raiser over the same rows: the right as stored now, its filing type's code, and the Actions.</summary>
    private IpCreatingActionRaiser ActionRaiser()
    {
        var entities = new Mock<IGenericEntityService>(MockBehavior.Strict);
        entities.Setup(e => e.GetCurrentIdentityIdAsync(It.IsAny<CancellationToken>())).ReturnsAsync(Application);
        entities.Setup(e => e.RetrieveMultipleAsync(It.IsAny<QueryExpression>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((QueryExpression q, CancellationToken _) =>
            {
                if (q.EntityName == "sprk_event")
                    return ActionRows(q);
                if (q.EntityName == "sprk_ipright")
                {
                    return new EntityCollection([new Entity("sprk_ipright", RightId)
                    {
                        ["sprk_familyid"] = new EntityReference("sprk_ipfamily", Family),
                        ["sprk_filingtypeid"] = new EntityReference("sprk_ipfilingtype_ref", Guid.Parse((string)StoredRightRow["_sprk_filingtypeid_value"]!)),
                        ["sprk_filingdate"] = StoredDate("sprk_filingdate"),
                        ["sprk_nationalphaseentrydate"] = StoredDate("sprk_nationalphaseentrydate"),
                        ["sprk_lifecycle"] = new OptionSetValue(Convert.ToInt32(StoredRightRow["sprk_lifecycle"], CultureInfo.InvariantCulture)),
                    }]);
                }

                var id = (Guid)q.Criteria.Conditions.Single().Values.Single();
                return new EntityCollection([new Entity("sprk_ipfilingtype_ref", id) { ["sprk_creatingactioncode"] = _caller.Rows[TypeRow(id)]["sprk_creatingactioncode"] }]);
            });
        entities.Setup(e => e.CreateAsync(It.IsAny<Entity>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((Entity row, CancellationToken _) =>
            {
                _writesAtTheCreate = _transactions.Count;
                row["createdby"] = new EntityReference("systemuser", Application);
                _actions.Add(row.Id, row);
                return row.Id;
            });
        var probe = new Mock<CallerRecordAccessProbe>(MockBehavior.Loose, new HttpClient(), new ConfigurationBuilder().Build(),
            NullLogger<CallerRecordAccessProbe>.Instance, null!, null!);
        probe.Setup(p => p.GetCallerRightsAsync(ActionToken, "sprk_iprights", RightId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(() => _rightsAtTheRaise());
        probe.Setup(p => p.GetCallerSystemUserIdAsync(ActionToken, It.IsAny<CancellationToken>())).ReturnsAsync(Caller);
        _actionEngine.Assets[RightId] = new StubAsset(new DateOnly(2024, 6, 1), 20, "PAT.ANNUITY", "PAT.ANNUITY.PAID");
        return new IpCreatingActionRaiser(entities.Object, probe.Object,
            new IpCreatingActionWriter(entities.Object, new RecordOwnershipResolverDouble(), new CoreAncestorStamping.StampWorld().AfterWriteRestamp,
                NullLogger<IpCreatingActionWriter>.Instance),
            _actionEngine, NullLogger<IpCreatingActionRaiser>.Instance);
    }

    /// <summary>The route's change to <paramref name="type"/>; a saved one is stored, as Dataverse does.</summary>
    private async Task<IResult> ChangeType(Guid type, bool refuses = IpKeyFieldChange.RefusesTypeChangeBesideAction, IpDeletedActionMark? mark = null,
        CancellationToken ct = default)
    {
        _caller.OnPatch = () =>
        {
            if (_caller.PatchStatus == StatusCodes.Status204NoContent)
                StoredRightRow["_sprk_filingtypeid_value"] = type.ToString("D");
        };
        return await IpKeyFieldChange.ApplyAsync("sprk_ipright", RightId, JsonSerializer.SerializeToElement(new { sprk_filingtypeid = type.ToString("D") }),
            _caller, _appOnly.Object, IpJobRows.Configuration, _changeLog, "trace-type", ct,
            creatingAction: new IpKeyFieldChange.CreatingActionStep(new IpStageChange.ConfirmedRaise(ActionRaiser, ActionToken))
            {
                RefusesBesideAction = refuses,
                DeletedMark = mark ?? IpCreatingActionWriter.NoDeletedMark,
            });
    }

    /// <summary>The raise a reopen of the right makes (the stage change's own hook).</summary>
    private Task Reopen() =>
        IpCreatingActionRaiser.AfterStageMoveHookAsync(ActionRaiser, RightId, Caller, _caller, ActionToken, NullLogger.Instance);

    private async Task<Guid> HeldAction(IpCreatingTrigger trigger, string code = FilingActionCode)
    {
        await (trigger == IpCreatingTrigger.Created
            ? ActionRaiser().AfterCreateAsync(RightId, ActionToken, Caller, CancellationToken.None)
            : ActionRaiser().AfterConfirmAsync(RightId, Caller, ActionToken, CancellationToken.None));
        var id = _actions.Keys.Should().ContainSingle().Subject;
        id.Should().Be(IpCreatingActionWriter.ActionIdOf(RightId, trigger, code));
        return id;
    }

    private static void Says(IResult result, params (string Code, string Message)[] notices) =>
        result.Should().BeOfType<Ok<IpKeyFieldChange.KeyChangeNotices>>().Subject.Value!.Notices.Select(n => (n.Code, n.Message)).Should().Equal(notices);

    private List<string> Counted() =>
        [.. _changeLog.Entries.Where(e => e.Message.Contains("ip_filing_type.left_", StringComparison.Ordinal)).Select(e => $"{e.Level}: {e.Message}")];

    // ── An Action of the earlier type ───────────────────────────────────────────────────────────────────────────────────────

    [Theory]
    [InlineData(IpCreatingTrigger.Created, ActiveLifecycle)]
    [InlineData(IpCreatingTrigger.Confirmed, ActiveLifecycle)]
    [InlineData(IpCreatingTrigger.Confirmed, PlannedLifecycle)]
    [InlineData(IpCreatingTrigger.Created, ClosedLifecycle)]
    internal async Task AnotherType_BesideAnAction_IsSaved_SaysSo_AndAReopenWritesNoSecond(IpCreatingTrigger trigger, long lifecycle)
    {
        ActionWorld(FilingType);
        var id = await HeldAction(trigger);
        ActionWorld(FilingType, lifecycle);

        Says(await ChangeType(EntryType), ("ip_filing_type.action_left", Left));

        WrittenByTheApplication();
        Counted().Should().ContainSingle().Which.Should().StartWith("Information:").And.Contain("ip_filing_type.left_action_missing")
            .And.Contain(RightId.ToString()).And.Contain(EntryActionCode).And.NotContain(id.ToString());

        ActionWorld(EntryType);
        await Reopen();
        _actions.Keys.Should().Equal(id);
        _actionEngine.Calls.Should().ContainSingle("the earlier type's Action is not raised again, and there is no other");
    }

    [Theory]
    [InlineData(IpCreatingTrigger.Created)]
    [InlineData(IpCreatingTrigger.Confirmed)]
    internal async Task TheTypeChangedThereAndBack_KeepsTheOneAction(IpCreatingTrigger trigger)
    {
        ActionWorld(FilingType);
        var id = await HeldAction(trigger);
        Says(await ChangeType(EntryType), ("ip_filing_type.action_left", Left));

        (await ChangeType(FilingType)).Should().BeOfType<NoContent>("the Action is the right's own type's again");
        await Reopen();

        _actions.Keys.Should().Equal(id);
        _actionEngine.Calls.Should().OnlyContain(c => c.ActionEventId == id);
        Counted().Should().ContainSingle();
    }

    [Theory]
    [InlineData(IpCreatingTrigger.Created, "2024-06-02", ActiveLifecycle)]
    [InlineData(IpCreatingTrigger.Confirmed, "2024-06-02", ActiveLifecycle)]
    [InlineData(IpCreatingTrigger.Created, "2024-06-02", ClosedLifecycle)]
    [InlineData(IpCreatingTrigger.Created, null, PlannedLifecycle)]
    internal async Task TheTypeChangedBack_AfterItsDateWasChanged_SaysTheActionRunsFromAnotherDate(IpCreatingTrigger trigger, string? date, long lifecycle)
    {
        ActionWorld(FilingType);
        var id = await HeldAction(trigger);
        await ChangeType(EntryType);
        ActionWorld(EntryType, lifecycle);
        StoredRightRow["sprk_filingdate"] = date;

        Says(await ChangeType(FilingType, refuses: true), ("ip_filing_type.action_other_date", OtherDate));

        _actions.Keys.Should().Equal(id);
        _actions[id]["sprk_basedate"].Should().Be(new DateTime(2024, 6, 1), "nothing else is written");
        _actionEngine.Calls.Should().ContainSingle();
        var line = _changeLog.Entries.Single(e => e.Message.Contains("ip_filing_type.own_action_other_date", StringComparison.Ordinal));
        line.Level.Should().Be(Microsoft.Extensions.Logging.LogLevel.Information);
        line.Message.Should().Contain(RightId.ToString()).And.Contain(id.ToString());
        NamesYear(line.Message, "2024").Should().BeFalse("ids and codes only");
    }

    [Theory]
    [InlineData(null, true)]
    [InlineData(23, false)] // a time of the same day
    public async Task AnOwnAction_IsComparedByDay_AndOneWithoutADate_IsOnAnother(int? hour, bool said)
    {
        ActionWorld(FilingType);
        var id = await HeldAction(IpCreatingTrigger.Created);
        await ChangeType(EntryType);
        _actions[id]["sprk_basedate"] = hour is { } h ? new DateTime(2024, 6, 1, h, 0, 0) : null;

        var result = await ChangeType(FilingType);

        if (said)
            Says(result, ("ip_filing_type.action_other_date", OtherDate));
        else
            result.Should().BeOfType<NoContent>();
    }

    [Fact]
    public async Task ATypeThatCreatesNoAction_AfterTheDateWasChanged_SaysNothingOfADate()
    {
        ActionWorld(FilingType);
        await HeldAction(IpCreatingTrigger.Created);
        StoredRightRow["sprk_filingdate"] = "2024-06-02";

        Says(await ChangeType(NoneType), ("ip_filing_type.action_left", LeftNoneNeeded));
        Says(await ChangeType(EntryType), ("ip_filing_type.action_left", Left));
    }

    [Fact]
    public async Task ATypeWhoseActionRunsFromTheEntryDate_WithTheFilingDateMovingInTheSameChange_SaysNothingOfADate()
    {
        PhaseWorld(onPhase: false, PctOne, "2025-01-09", active: true);
        var id = IpCreatingActionWriter.ActionIdOf(RightId, IpCreatingTrigger.Created, EntryActionCode);
        _actions[id] = new Entity("sprk_event", id)
        {
            ["createdby"] = new EntityReference("systemuser", Application),
            ["sprk_regardingipright"] = new EntityReference("sprk_ipright", RightId),
            ["sprk_eventtypecode"] = EntryActionCode,
            ["sprk_basedate"] = new DateTime(2025, 1, 10),
        };
        _appOnly.Setup(e => e.RetrieveMultipleAsync(It.Is<QueryExpression>(q => q.EntityName == "sprk_event"), It.IsAny<CancellationToken>()))
            .ReturnsAsync((QueryExpression query, CancellationToken _) => ActionRows(query));

        (await ChangeType(PhaseType)).Should().BeOfType<NoContent>();
        WrittenFilingDate().Should().Be("2023-06-01", "the filing date moved in the same change");

        // The same change beside an Action on another entry date.
        _caller.Patches.Clear();
        StoredRightRow["_sprk_filingtypeid_value"] = FilingType.ToString("D");
        _actions[id]["sprk_basedate"] = new DateTime(2025, 1, 11);
        Says(await ChangeType(PhaseType), ("ip_filing_type.action_other_date", OtherDate));
    }

    [Fact]
    public async Task ATypeThatCreatesNoAction_LeavesTheEarlierOne_AndBackAgainNothingIsWritten()
    {
        ActionWorld(FilingType);
        var id = await HeldAction(IpCreatingTrigger.Created);

        Says(await ChangeType(NoneType), ("ip_filing_type.action_left", LeftNoneNeeded));
        Counted().Should().ContainSingle().Which.Should().StartWith("Information:").And.Contain("ip_filing_type.left_none_needed").And.Contain(RightId.ToString());

        (await ChangeType(FilingType)).Should().BeOfType<NoContent>();
        await Reopen();
        _actions.Keys.Should().Equal(id);
    }

    [Fact]
    public async Task AnotherTypeOfTheSameCreatingCode_SaysNothing()
    {
        ActionWorld(FilingType);
        await HeldAction(IpCreatingTrigger.Created);

        (await ChangeType(SecondFilingCodeType, refuses: true)).Should().BeOfType<NoContent>();
        _actionEngine.Calls.Should().ContainSingle();
    }

    [Fact]
    public async Task ARowThatIsNotTheApplicationsAction_IsNeverSpokenOf()
    {
        ActionWorld(FilingType);
        var id = await HeldAction(IpCreatingTrigger.Created);
        _actions[id]["createdby"] = new EntityReference("systemuser", Caller);

        (await ChangeType(EntryType, refuses: true)).Should().BeOfType<NoContent>();
        _actions.Should().HaveCount(2, "the right has no creating Action of its own, so the new type's is written");
    }

    // ── The refusal, off until an Action can be deleted ─────────────────────────────────────────────────────────────────────

    [Theory]
    [InlineData(ActiveLifecycle)]
    [InlineData(PlannedLifecycle)]
    [InlineData(ClosedLifecycle)]
    public async Task WithTheRefusalOn_NothingIsSaved(long lifecycle)
    {
        ActionWorld(FilingType);
        await HeldAction(IpCreatingTrigger.Created);
        ActionWorld(FilingType, lifecycle);

        foreach (var type in new[] { EntryType, NoneType })
        {
            var problem = Problem(await ChangeType(type, refuses: true), StatusCodes.Status409Conflict, "ip_filing_type_has_action");
            problem.ProblemDetails.Detail.Should().Be("Delete the Action of the earlier filing type first. Its Tasks are deleted with it, after a warning. " +
                "If you can't open or delete it, ask your administrator.");
        }

        _caller.Patches.Should().BeEmpty();
        _actions.Should().ContainSingle();
        _actionEngine.Calls.Should().ContainSingle();
        Counted().Should().BeEmpty();
    }

    [Fact]
    public void TheRefusal_IsOff() => new IpKeyFieldChange.CreatingActionStep(null).RefusesBesideAction.Should().BeFalse("no route deletes an Action yet");

    // ── No Action yet ───────────────────────────────────────────────────────────────────────────────────────────────────────

    [Fact]
    public async Task AnActiveRightWithoutAnAction_GetsTheNewTypesOnce_AfterTheWrite()
    {
        ActionWorld(NoneType);

        (await ChangeType(EntryType)).Should().BeOfType<NoContent>();

        var id = IpCreatingActionWriter.ActionIdOf(RightId, IpCreatingTrigger.Confirmed, EntryActionCode);
        var action = _actions.Should().ContainSingle().Subject.Value;
        action.Id.Should().Be(id);
        action["sprk_eventtypecode"].Should().Be(EntryActionCode);
        action["sprk_basedate"].Should().Be(new DateTime(2025, 1, 10));
        _writesAtTheCreate.Should().Be(1, "the Action is written after the change is saved");
        var call = _actionEngine.Calls.Should().ContainSingle().Subject;
        call.ActionEventId.Should().Be(id);
        call.Trigger.Should().Be(IpCreatingTrigger.Confirmed);
        Counted().Should().BeEmpty();
    }

    /// <summary>The write asks no AppendTo on the right; the raise does. Where it is refused for the caller, the saved answer says that the Action is missing.</summary>
    [Fact]
    public async Task AnActiveRightWithoutAnAction_WhoseRaiseIsRefusedForTheCaller_IsSaved_AndSaysSo()
    {
        ActionWorld(FilingType);
        _rightsAtTheRaise = () => AccessRights.Read | AccessRights.Write;

        Says(await ChangeType(EntryType), ("ip_filing_type.action_not_created", NoActionCreatedText));

        _actions.Should().BeEmpty();
    }

    /// <summary>The raise's own question who the caller is, after the write, gets no answer: the change is saved, and the answer says that the Action is missing.</summary>
    [Theory]
    [InlineData(StatusCodes.Status503ServiceUnavailable)]
    [InlineData(null)]
    public async Task AnActiveRightWithoutAnAction_WhoseRaiseGetsNoAnswerWhoTheCallerIs_IsSaved_AndSaysSo(int? status)
    {
        ActionWorld(FilingType);
        var asked = 0;
        _caller.OnGet = path => path != "WhoAmI()" || ++asked == 1 ? null
            : status is { } answered ? DataverseUserResponse.Fail(answered, DataverseUserClientErrorCodes.ServiceError, "Scripted.")
            : throw new TimeoutException("scripted");

        Says(await ChangeType(EntryType), ("ip_filing_type.action_not_created", NoActionCreatedText));

        asked.Should().Be(2);
        _actions.Should().BeEmpty();
    }

    [Theory]
    [InlineData(PlannedLifecycle)]
    [InlineData(ClosedLifecycle)]
    public async Task ARightThatIsNotActive_WithoutAnAction_GetsNone(long lifecycle)
    {
        ActionWorld(FilingType, lifecycle);

        (await ChangeType(EntryType)).Should().BeOfType<NoContent>();

        _actions.Should().BeEmpty();
        _actionEngine.Calls.Should().BeEmpty();
    }

    [Fact]
    public async Task AnActiveRight_ChangedToATypeThatCreatesNone_GetsNone()
    {
        ActionWorld(FilingType);
        (await ChangeType(NoneType)).Should().BeOfType<NoContent>();
        _actions.Should().BeEmpty();
    }

    [Theory]
    [InlineData(StatusCodes.Status412PreconditionFailed)]
    [InlineData(StatusCodes.Status503ServiceUnavailable)]
    public async Task AWriteThatFails_RaisesNothing_AndCountsNothing(int status)
    {
        ActionWorld(NoneType);
        _caller.PatchStatus = status;
        (await ChangeType(EntryType)).Should().BeOfType<ProblemHttpResult>();
        _actions.Should().BeEmpty();

        ActionWorld(FilingType);
        await HeldAction(IpCreatingTrigger.Created);
        (await ChangeType(EntryType)).Should().BeOfType<ProblemHttpResult>();
        Counted().Should().BeEmpty();
    }

    // ── A write without a known outcome ─────────────────────────────────────────────────────────────────────────────────────

    /// <summary>The write to a type gets no answer that says what became of it; <paramref name="lands"/> is what became of it.</summary>
    private void TheWriteGetsNoAnswer(string how, Action? lands = null)
    {
        _caller.PatchStatus = StatusCodes.Status503ServiceUnavailable; // only what lands says is stored
        _caller.OnSend = _ =>
        {
            lands?.Invoke();
            return how switch
            {
                "timeout" => throw new TaskCanceledException("scripted"),
                "fault" => throw new HttpRequestException("scripted"),
                _ => Task.FromResult(DataverseUserResponse.Fail(int.Parse(how, CultureInfo.InvariantCulture), DataverseUserClientErrorCodes.ServiceError, "Scripted.")),
            };
        };
    }

    private void StoresTheType(Guid type)
    {
        StoredRightRow["_sprk_filingtypeid_value"] = type.ToString("D");
        StoredRightRow["versionnumber"] = Version + 1;
    }

    private List<string> RaiseLines() => [.. _changeLog.Entries.Where(e => e.Message.Contains("calls for a creating action", StringComparison.Ordinal)).Select(e => e.Message)];

    /// <summary>The change is stored though its write got no answer: the right gets its Action, once, and the answer to the person stays the same.</summary>
    [Theory]
    [InlineData("0")]
    [InlineData("408")]
    [InlineData("503")]
    [InlineData("timeout")]
    [InlineData("fault")]
    public async Task AWriteWithoutAnAnswer_ThatIsStored_RaisesTheAction_AndTheAnswerStays(string how)
    {
        ActionWorld(NoneType);
        TheWriteGetsNoAnswer(how, () => StoresTheType(EntryType));

        Problem(await ChangeType(EntryType), StatusCodes.Status503ServiceUnavailable, IpErrorCodes.SaveNotConfirmed)
            .ProblemDetails.Detail.Should().Be(OutcomeUnknown);

        _actions.Keys.Should().Equal(IpCreatingActionWriter.ActionIdOf(RightId, IpCreatingTrigger.Confirmed, EntryActionCode));
        _actionEngine.Calls.Should().ContainSingle();
        RaiseLines().Should().ContainSingle().Which.Should().Contain("ip_key_change.may_be_saved_raised").And.Contain("trace-type");
    }

    /// <summary>The right is still at the version the change was made on: it was not stored, and nothing is raised.</summary>
    [Fact]
    public async Task AWriteWithoutAnAnswer_ThatIsNotStored_RaisesNothing()
    {
        ActionWorld(FilingType);
        TheWriteGetsNoAnswer("503");

        Problem(await ChangeType(EntryType), StatusCodes.Status503ServiceUnavailable, IpErrorCodes.SaveNotConfirmed)
            .ProblemDetails.Detail.Should().Be(OutcomeUnknown);

        _actions.Should().BeEmpty();
        _actionEngine.Calls.Should().BeEmpty();
        RaiseLines().Should().ContainSingle().Which.Should().Contain("ip_key_change.not_saved_not_raised");
    }

    /// <summary>The right can't be read after the write: the raise is made, and what it reads decides.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task AWriteWithoutAnAnswer_WhoseRightCanNotBeReadAfterwards_LeavesItToTheRaise(bool stored)
    {
        ActionWorld(NoneType);
        TheWriteGetsNoAnswer("503", () =>
        {
            if (stored)
                StoresTheType(EntryType);
            _appOnly.Setup(e => e.RetrieveAsync("sprk_ipright", RightId, It.IsAny<string[]>(), It.IsAny<CancellationToken>())).ThrowsAsync(new TimeoutException("scripted"));
        });

        Problem(await ChangeType(EntryType), StatusCodes.Status503ServiceUnavailable, IpErrorCodes.SaveNotConfirmed);

        _actions.Should().HaveCount(stored ? 1 : 0, "the raise reads the filing type the right has");
        RaiseLines().Should().ContainSingle().Which.Should().Contain("ip_key_change.may_be_saved_raised").And.Contain(nameof(TimeoutException));
    }

    /// <summary>Somebody else moved the version: the raise reads the right as it is, which has no type that calls for an Action.</summary>
    [Fact]
    public async Task AWriteWithoutAnAnswer_OnARightSomebodyElseChanged_RaisesWhatTheRightHas()
    {
        ActionWorld(NoneType);
        TheWriteGetsNoAnswer("503", () => StoredRightRow["versionnumber"] = Version + 1);

        Problem(await ChangeType(EntryType), StatusCodes.Status503ServiceUnavailable, IpErrorCodes.SaveNotConfirmed);

        _actions.Should().BeEmpty();
    }

    /// <summary>A write that was refused is known: the right is not read again, and nothing is raised.</summary>
    [Theory]
    [InlineData("403")]
    [InlineData("404")]
    [InlineData("412")]
    public async Task AWriteThatWasRefused_IsNotReadAgain_AndRaisesNothing(string status)
    {
        ActionWorld(FilingType);
        TheWriteGetsNoAnswer(status, () => StoresTheType(EntryType));

        (await ChangeType(EntryType)).Should().BeOfType<ProblemHttpResult>();

        _actions.Should().BeEmpty();
        RaiseLines().Should().BeEmpty();
    }

    /// <summary>A change that calls for no Action is not read again either.</summary>
    [Fact]
    public async Task AWriteWithoutAnAnswer_ThatCallsForNoAction_IsNotReadAgain()
    {
        ActionWorld(FilingType);
        TheWriteGetsNoAnswer("503", () => StoresTheType(NoneType));

        Problem(await ChangeType(NoneType), StatusCodes.Status503ServiceUnavailable, IpErrorCodes.SaveNotConfirmed);

        _actions.Should().BeEmpty();
        RaiseLines().Should().BeEmpty();
    }

    /// <summary>The request ends while the write is out, and the write gets no answer in its own time: the raise is made all the same.</summary>
    [Fact]
    public async Task AWriteWithoutAnAnswer_OfARequestThatEnded_StillRaisesTheAction()
    {
        ActionWorld(NoneType);
        using var request = new CancellationTokenSource();
        TheWriteGetsNoAnswer("timeout", () =>
        {
            StoresTheType(EntryType);
            request.Cancel();
        });

        Problem(await ChangeType(EntryType, ct: request.Token), StatusCodes.Status503ServiceUnavailable, IpErrorCodes.SaveNotConfirmed);

        _actions.Should().ContainSingle();
    }

    // ── An Action a person deleted ──────────────────────────────────────────────────────────────────────────────────────────

    [Theory]
    [InlineData(IpCreatingTrigger.Created)]
    [InlineData(IpCreatingTrigger.Confirmed)]
    internal async Task AnActionAPersonDeleted_IsNotWrittenAgain_AndTheAnswerSaysSo(IpCreatingTrigger deleted)
    {
        ActionWorld(NoneType);
        var marked = IpCreatingActionWriter.ActionIdOf(RightId, deleted, EntryActionCode);
        IpDeletedActionMark mark = (_, id, _) => Task.FromResult(id == marked);

        Says(await ChangeType(EntryType, mark: mark), ("ip_filing_type.action_deleted_earlier", DeletedEarlier));
        WrittenByTheApplication();
        _actions.Should().BeEmpty();

        // The mark is of its own code, and the Action of the other code stays spoken of.
        ActionWorld(NoneType);
        (await ChangeType(FilingType, mark: mark)).Should().BeOfType<NoContent>();
        _actions.Should().ContainSingle();
        Says(await ChangeType(EntryType, mark: mark), ("ip_filing_type.action_left", Left), ("ip_filing_type.action_deleted_earlier", DeletedEarlier));
    }

    // ── What can't be read ──────────────────────────────────────────────────────────────────────────────────────────────────

    [Theory]
    [InlineData("actions")]
    [InlineData("identity")]
    [InlineData("no_identity")]
    [InlineData("mark")]
    public async Task AReadThatFaults_IsCheckFailed_AndTheTypeStays(string which)
    {
        ActionWorld(FilingType);
        if (which != "mark")
            await HeldAction(IpCreatingTrigger.Created);
        IpDeletedActionMark? mark = null;
        switch (which)
        {
            case "actions":
                _appOnly.Setup(e => e.RetrieveMultipleAsync(It.Is<QueryExpression>(q => q.EntityName == "sprk_event"), It.IsAny<CancellationToken>()))
                    .ThrowsAsync(new TimeoutException("down"));
                break;
            case "identity":
                _appOnly.Setup(e => e.GetCurrentIdentityIdAsync(It.IsAny<CancellationToken>())).ThrowsAsync(new TimeoutException("down"));
                break;
            case "no_identity":
                _appOnly.Setup(e => e.GetCurrentIdentityIdAsync(It.IsAny<CancellationToken>())).ReturnsAsync(Guid.Empty);
                break;
            default:
                mark = (_, _, _) => throw new TimeoutException("down");
                break;
        }

        Problem(await ChangeType(EntryType, mark: mark), StatusCodes.Status500InternalServerError, IpErrorCodes.CheckFailed);

        _caller.Patches.Should().BeEmpty();
        StoredRightRow["_sprk_filingtypeid_value"].Should().Be(FilingType.ToString("D"));
        _actions.Should().HaveCount(which == "mark" ? 0 : 1);
    }

    // ── The answer ──────────────────────────────────────────────────────────────────────────────────────────────────────────

    [Fact]
    public async Task APersonWithoutWrite_GetsTheSameAnswer_WithAndWithoutAnAction()
    {
        ActionWorld(FilingType);
        _caller.NoAppendTo.Add(RightId); // the caller holds Read only on the right
        var none = await Denied();
        await HeldAction(IpCreatingTrigger.Created);
        var held = await Denied();

        held.Should().Be(none);
        none.Should().NotContain("ip_filing_type", "the answer names no Action");
        _caller.Patches.Should().BeEmpty();
        _appOnly.Verify(e => e.RetrieveMultipleAsync(It.Is<QueryExpression>(q => q.EntityName == "sprk_event"), It.IsAny<CancellationToken>()), Times.Never);

        async Task<string> Denied() => JsonSerializer.Serialize(
            Problem(await ChangeType(EntryType, refuses: true), StatusCodes.Status403Forbidden, RecordCreationRefusal.DeniedCode).ProblemDetails);
    }

    [Fact]
    public async Task TheAnswer_OnTheWire_IsTheNoticesAndNothingElse()
    {
        ActionWorld(FilingType);
        await HeldAction(IpCreatingTrigger.Created);
        var answer = (await ChangeType(EntryType)).Should().BeOfType<Ok<IpKeyFieldChange.KeyChangeNotices>>().Subject.Value;

        using var wire = JsonDocument.Parse(JsonSerializer.Serialize(answer, new JsonSerializerOptions(JsonSerializerDefaults.Web)));

        wire.RootElement.EnumerateObject().Select(p => p.Name).Should().Equal("notices");
        var notice = wire.RootElement.GetProperty("notices").EnumerateArray().Should().ContainSingle().Subject;
        notice.EnumerateObject().Select(p => (p.Name, p.Value.GetString())).Should().Equal(("code", "ip_filing_type.action_left"), ("message", Left));
    }

    [Fact]
    public void TwoHeldActions_AreSpokenOfWithoutAMissingOne()
    {
        var decided = IpKeyFieldChange.DecideAction(FilingActionCode, EntryActionCode, [FilingActionCode, EntryActionCode], [], true, false, false)!;
        decided.Notices.Select(n => n.Message).Should().Equal(LeftNoneNeeded);
        (decided.LeftCode, decided.Raises).Should().Be((IpKeyFieldChange.LeftNoneNeededCode, false));
    }
}
