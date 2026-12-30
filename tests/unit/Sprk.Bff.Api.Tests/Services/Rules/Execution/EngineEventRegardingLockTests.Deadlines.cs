using System.Text.Json;
using FluentAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Xrm.Sdk;
using Sprk.Bff.Api.Services.Dataverse;
using Sprk.Bff.Api.Services.Ip.Engine;
using Sprk.Bff.Api.Services.Rules.Execution;
using Sprk.Bff.Api.Tests.TestInfrastructure;
using Xunit;

namespace Sprk.Bff.Api.Tests.Services.Rules.Execution;

/// <summary>
/// spaarke-rules-engine-r1 task 405ag slice 1, rules 1 to 3: the right, family and type of an Action deadlines were made from. A real change is refused
/// once an engine row names the Action, or its evaluation run is recorded; the one change allowed is the way back to the right those rows are sealed to.
/// IP's own Actions keep the right they were made for.
/// </summary>
public partial class EngineEventRegardingLockTests
{
    private const string RightKey = "sprk_regardingipright";
    private const string FamilyKey = "sprk_regardingipfamily";
    private const string CodeKey = "sprk_eventtypecode";
    private const string TypeKey = "sprk_eventtype_ref";

    private const string DeadlinesText =
        "Deadlines were already made from this Action, so its right, family and type can't be changed. Record a new Action on the right it belongs to.";

    private const string RunText =
        "The rules were already run for this Action, so its right, family and type can't be changed. Record a new Action on the right it belongs to. "
        + "If this one was recorded by mistake, have it deleted.";

    private static readonly Guid Old = Guid.Parse("405a9000-0000-4000-8000-000000000001");
    private static readonly Guid Moved = Guid.Parse("405a9000-0000-4000-8000-000000000002");
    private static readonly Guid Third = Guid.Parse("405a9000-0000-4000-8000-000000000003");
    private static readonly Guid OldFamily = Guid.Parse("405a9000-0000-4000-8000-0000000000f1");
    private static readonly Guid MovedFamily = Guid.Parse("405a9000-0000-4000-8000-0000000000f2");
    private static readonly Guid TypeId = Guid.Parse("405a9000-0000-4000-8000-0000000000e1");
    private static readonly Guid RowOne = Guid.Parse("405a9000-0000-4000-8000-000000000011");
    private static readonly Guid RowTwo = Guid.Parse("405a9000-0000-4000-8000-000000000012");

    private readonly EngineEventWayBack _wayBack = new();

    private static KeyValuePair<string, object?> Set(string column, object? value) => KeyValuePair.Create(column, value);

    private Task<RecordOwnerResolution?> Change(params KeyValuePair<string, object?>[] fields) => Change(Row, fields);

    private Task<RecordOwnerResolution?> Change(Guid action, params KeyValuePair<string, object?>[] fields) =>
        EngineEventRegardingLock.RefuseUpdateAsync(_app.Object, Event, action, fields, null, NullLogger.Instance, CancellationToken.None, _wayBack);

    /// <summary>A person's Action on the old right, with that right's family, a code and a type, all rights known.</summary>
    private Entity APersonsAction(Guid? right = null, Guid? family = null)
    {
        TheRights();
        return _stored.AnAction(Row, right ?? Old, family ?? OldFamily, "US-PAT-OA", TypeId);
    }

    private void TheRights()
    {
        _stored.Rights[Old] = OldFamily;
        _stored.Rights[Moved] = MovedFamily;
        _stored.Rights[Third] = null;
    }

    private static KeyValuePair<string, object?> ARealChangeOf(string column) => column switch
    {
        RightKey => Set(RightKey, new EntityReference("sprk_ipright", Moved)),
        FamilyKey => Set(FamilyKey, new EntityReference("sprk_ipfamily", MovedFamily)),
        CodeKey => Set(CodeKey, "US-PAT-OTHER"),
        _ => Set(TypeKey, new EntityReference("sprk_eventtype_ref", Third)),
    };

    private void ShouldHaveDeadlines(RecordOwnerResolution? refusal)
    {
        refusal.Should().NotBeNull();
        (refusal!.RefusalCode, refusal.Reason + ".").Should().Be(("record_update.regarding_locked.has_deadlines", DeadlinesText));
        _wayBack.Version.Should().BeNull();
    }

    private static void ShouldBeTryAgain(RecordOwnerResolution? refusal) => refusal!.RefusalCode.Should().Be(EngineEventRegardingLock.CheckUnavailable);

    public static TheoryData<string> Columns() => new() { RightKey, FamilyKey, CodeKey, TypeKey };

    // ── Rule 1: a person's Action ──

    [Theory(DisplayName = "405ag must not fire: a person's Action with no engine row and no run may change its right, family and type")]
    [MemberData(nameof(Columns))]
    public async Task APersonsAction_WithoutEngineRows_MayChange(string column)
    {
        APersonsAction();
        _stored.AnEngineRow(Third, Old); // another Action's row
        _stored.ARun(Row, Moved); // a run for a right the Action does not name now

        (await Change(ARealChangeOf(column))).Should().BeNull();

        _stored.Asked.Should().Equal("action", "any row", "run");
        _wayBack.Version.Should().BeNull("an ordinary change needs no row version");
    }

    public static TheoryData<string, string> RowsAndColumns()
    {
        var data = new TheoryData<string, string>();
        foreach (var row in new[] { "open task", "closed task", "inactive task", "renewal", "held item", "unverified" })
        {
            foreach (var column in new[] { RightKey, FamilyKey, CodeKey, TypeKey })
                data.Add(row, column);
        }

        return data;
    }

    [Theory(DisplayName = "405ag must fire: one engine row of any state or kind, verified or not, keeps the right, family and type of the Action it was made from")]
    [MemberData(nameof(RowsAndColumns))]
    public async Task APersonsAction_WithAnEngineRow_IsRefused(string kind, string column)
    {
        APersonsAction();
        var row = _stored.AnEngineRow(Row, Old, RowOne, memberKey: kind == "renewal" ? "period:3/due" : "response", state: kind is "closed task" or "inactive task" ? 1 : 0);
        row["statuscode"] = new OptionSetValue(kind switch { "closed task" => 659490002, "held item" => 659490004, _ => 1 });
        if (kind == "unverified")
            row.Attributes.Remove(EngineEventColumns.EngineSeal);

        ShouldHaveDeadlines(await Change(ARealChangeOf(column)));
    }

    [Theory(DisplayName = "405ag must fire: an evaluation run for the stored right keeps them too, with words of its own")]
    [MemberData(nameof(Columns))]
    public async Task APersonsAction_WithARunAndNoRow_IsRefused(string column)
    {
        APersonsAction();
        _stored.ARun(Row, Old);

        var refusal = await Change(ARealChangeOf(column));

        (refusal!.RefusalCode, refusal.Reason + ".").Should().Be((EngineEventRegardingLock.HasDeadlinesReasonCode, RunText));
    }

    public static TheoryData<string, string> SameValues()
    {
        var data = new TheoryData<string, string>();
        foreach (var column in new[] { RightKey, FamilyKey, TypeKey })
        {
            foreach (var form in new[] { "reference", "id", "id text", "bind", "bind, other casing", "value key", "json" })
                data.Add(column, form);
        }

        foreach (var form in new[] { "text", "json", "other casing" })
            data.Add(CodeKey, form);
        return data;
    }

    private static KeyValuePair<string, object?> TheStored(string column, string form)
    {
        var id = column switch { RightKey => Old, FamilyKey => OldFamily, _ => TypeId };
        return (column, form) switch
        {
            (CodeKey, "json") => Set(CodeKey, JsonSerializer.SerializeToElement("US-PAT-OA")),
            (CodeKey, "other casing") => Set("SPRK_EventTypeCode", "US-PAT-OA"),
            (CodeKey, _) => Set(CodeKey, "US-PAT-OA"),
            (_, "reference") => Set(column, new EntityReference(column, id)),
            (_, "id") => Set(column, id),
            (_, "id text") => Set(column, id.ToString("B").ToUpperInvariant()),
            (_, "bind") => Set($"{column}@odata.bind", $"/things({id:D})"),
            (_, "bind, other casing") => Set($"{column.ToUpperInvariant()}@odata.bind", $"things({id:D})"),
            (_, "value key") => Set($"_{column}_value", id.ToString("D")),
            _ => Set($"{column}@odata.bind", JsonSerializer.SerializeToElement($"/things({id:D})")),
        };
    }

    [Theory(DisplayName = "405ag must not fire: the stored value sent again, in any key form, is written on an Action with engine rows")]
    [MemberData(nameof(SameValues))]
    public async Task TheSameValue_IsAllowed(string column, string form)
    {
        APersonsAction();
        _stored.AnEngineRow(Row, Old);

        (await Change(TheStored(column, form), Set("sprk_description", "client called"))).Should().BeNull();

        _stored.Asked.Should().Equal(["action"], "nothing changes, so nothing more is read");
    }

    [Fact(DisplayName = "405ag must not fire: an empty value for an empty column is no change")]
    public async Task AnEmptyValue_ForAnEmptyColumn_IsAllowed()
    {
        _stored.AnAction(Row);
        _stored.AnEngineRow(Row, Old);

        (await Change(Set(RightKey, null), Set($"{FamilyKey}@odata.bind", JsonSerializer.SerializeToElement<string?>(null)), Set(CodeKey, ""), Set(TypeKey, "")))
            .Should().BeNull();
    }

    [Theory(DisplayName = "405ag must fire: a clear of a filled column is a real change")]
    [MemberData(nameof(Columns))]
    public async Task AClear_IsARealChange(string column)
    {
        APersonsAction();
        _stored.AnEngineRow(Row, Old);

        ShouldHaveDeadlines(await Change(Set(column, null)));
        ShouldHaveDeadlines(await Change(Set(column, JsonSerializer.SerializeToElement<string?>(null))));
        ShouldHaveDeadlines(await Change(Set(column, "")));
    }

    [Theory(DisplayName = "405ag must fire: a value for an empty column is a real change")]
    [MemberData(nameof(Columns))]
    public async Task AFilledEmptyColumn_IsARealChange(string column)
    {
        TheRights();
        _stored.AnAction(Row);
        _stored.AnEngineRow(Row, Old);

        ShouldHaveDeadlines(await Change(ARealChangeOf(column)));
    }

    [Fact(DisplayName = "405ag fail closed: a value of a form no writer sends counts as a change")]
    public async Task AValueThatCannotBeRead_IsARealChange()
    {
        APersonsAction();
        _stored.AnEngineRow(Row, Old);

        ShouldHaveDeadlines(await Change(Set(RightKey, "not an id")));
        ShouldHaveDeadlines(await Change(Set(FamilyKey, new object())));
        ShouldHaveDeadlines(await Change(Set(TypeKey, 5)));
        ShouldHaveDeadlines(await Change(Set(CodeKey, 5)));
        ShouldHaveDeadlines(await Change(Set(RightKey, Old), Set($"{RightKey}@odata.bind", $"/sprk_iprights({Third:D})")));
    }

    [Fact(DisplayName = "405ag fail closed: an Action that cannot be read is try again, never allowed")]
    public async Task AnUnreadableAction_IsTryAgain()
    {
        APersonsAction();
        _stored.ActionFault = new TimeoutException("Test: down.");

        ShouldBeTryAgain(await Change(ARealChangeOf(RightKey)));
        ShouldBeTryAgain(await Change(TheStored(RightKey, "bind")));
    }

    [Fact(DisplayName = "405ag fail closed: a stored value of another type is try again")]
    public async Task AStoredValueOfAnotherType_IsTryAgain()
    {
        APersonsAction()[RightKey] = "text";

        ShouldBeTryAgain(await Change(ARealChangeOf(RightKey)));
    }

    [Fact(DisplayName = "405ag fail closed: engine rows that cannot be read are try again")]
    public async Task UnreadableEngineRows_AreTryAgain()
    {
        APersonsAction();
        _stored.AnyRowFault = new TimeoutException("Test: down.");

        ShouldBeTryAgain(await Change(ARealChangeOf(CodeKey)));
    }

    [Fact(DisplayName = "405ag fail closed: a run that cannot be read is try again")]
    public async Task AnUnreadableRun_IsTryAgain()
    {
        APersonsAction();
        _stored.RunFault = new TimeoutException("Test: down.");

        ShouldBeTryAgain(await Change(ARealChangeOf(CodeKey)));
    }

    [Fact(DisplayName = "405ag fail closed: when the application does not know its own identity, whose Action it is cannot be told: try again")]
    public async Task AnUnknownIdentity_IsTryAgain()
    {
        APersonsAction();
        _stored.Identity = Guid.Empty;

        ShouldBeTryAgain(await Change(ARealChangeOf(CodeKey)));
    }

    [Theory(DisplayName = "405ag: an engine or system event, or a row with a seal, answers as before, also for the stored value sent again")]
    [InlineData(1, false)]
    [InlineData(5, false)]
    [InlineData(0, true)]
    public async Task AnEngineOrSystemEvent_WithTheSameValue_IsStillRefused(int origin, bool isSealed)
    {
        TheRights();
        var row = _stored.AnAction(Row, Old, OldFamily, "US-PAT-OA", TypeId, origin);
        if (isSealed)
            row[EngineEventColumns.EngineSeal] = "v1:sha256:x";

        foreach (var column in new[] { RightKey, FamilyKey, CodeKey, TypeKey })
        {
            var refusal = await Change(column == CodeKey ? TheStored(CodeKey, "text") : TheStored(column, "bind"));

            (refusal!.RefusalCode, refusal.Reason).Should().Be(
                (EngineEventRegardingLock.LockedReasonCode, $"{column} of an engine or system event is set when it is created and cannot be changed"));
        }

        _stored.Asked.Should().OnlyContain(read => read == "action");
    }

    [Theory(DisplayName = "405ag must not fire: the right's own family as it is now is a restamp, whether the stored one is empty or out of date, with rows or a run")]
    [InlineData(true, true)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(false, false)]
    public async Task TheRightsOwnFamily_IsARestamp(bool storedEmpty, bool withRow)
    {
        var action = APersonsAction(family: MovedFamily);
        if (storedEmpty)
            action.Attributes.Remove(FamilyKey);
        if (withRow)
            _stored.AnEngineRow(Row, Old);
        else
            _stored.ARun(Row, Old);

        (await Change(Set($"{FamilyKey}@odata.bind", $"/sprk_ipfamilies({OldFamily:D})"))).Should().BeNull();
        (await Change(Set(FamilyKey, OldFamily), Set(RightKey, Old))).Should().BeNull("the right is sent again as it is stored");
        _wayBack.Version.Should().BeNull();
    }

    [Fact(DisplayName = "405ag must fire: another family is refused, and so is the right's own when the type changes with it")]
    public async Task AnotherFamily_IsRefused()
    {
        APersonsAction(family: Third);
        _stored.AnEngineRow(Row, Old);

        ShouldHaveDeadlines(await Change(ARealChangeOf(FamilyKey)));
        ShouldHaveDeadlines(await Change(Set(FamilyKey, OldFamily), ARealChangeOf(CodeKey)));

        _stored.Rights[Old] = null;
        ShouldHaveDeadlines(await Change(Set(FamilyKey, OldFamily)));
        ShouldHaveDeadlines(await Change(Set(FamilyKey, null)));
        _stored.Rights.Remove(Old);
        ShouldHaveDeadlines(await Change(Set(FamilyKey, OldFamily)));
    }

    [Fact(DisplayName = "405ag fail closed: a restamp or a way back whose right cannot be read is try again")]
    public async Task AnUnreadableRight_IsTryAgain()
    {
        APersonsAction(family: MovedFamily);
        _stored.AnEngineRow(Row, Old);
        _stored.RightFault = new TimeoutException("Test: down.");

        ShouldBeTryAgain(await Change(Set(FamilyKey, OldFamily)));
        ShouldBeTryAgain(await Change(ARealChangeOf(RightKey)));
        ShouldHaveDeadlines(await Change(ARealChangeOf(CodeKey)));
    }

    [Fact(DisplayName = "405ag: an update that names none of the columns reads nothing")]
    public async Task AnotherColumn_ReadsNothing()
    {
        APersonsAction();
        _stored.AnEngineRow(Row, Old);

        (await Change(Set("sprk_description", "client called"), Set("sprk_regardingrecordid", "x"))).Should().BeNull();

        _stored.Asked.Should().BeEmpty();
    }

    [Fact(DisplayName = "405ag: what is read, and when: the rows and the right only for a change that could be allowed")]
    public async Task TheReads()
    {
        APersonsAction(right: Moved, family: MovedFamily);
        _stored.AnEngineRow(Row, Old);

        await Change(ARealChangeOf(CodeKey));
        _stored.Asked.Should().Equal("action", "any row");
        _stored.Asked.Clear();
        await Change(ARealChangeOf(CodeKey), Set(RightKey, Old));
        _stored.Asked.Should().Equal("action", "any row");
        _stored.Asked.Clear();
        await Change(Set(RightKey, Old));
        _stored.Asked.Should().Equal("action", "any row", "right", "all rows");
    }

    [Fact(DisplayName = "405ag: the text names no task, no right and no way back")]
    public async Task TheText_NamesNoTaskAndNoRight()
    {
        APersonsAction(right: Moved, family: MovedFamily);
        _stored.AnEngineRow(Row, Old, RowOne);

        var reason = (await Change(Set(RightKey, Third)))!.Reason!;

        (reason + ".").Should().Be(DeadlinesText);
        foreach (var id in new[] { Row, RowOne, Old, Moved, Third })
            reason.Should().NotContain(id.ToString("D")).And.NotContain(id.ToString("N"));
    }

    [Fact(DisplayName = "405ag: the text for a run alone names a delete")]
    public async Task TheTextForARunAlone_NamesADelete()
    {
        APersonsAction();
        _stored.ARun(Row, Old);

        (await Change(ARealChangeOf(RightKey)))!.Reason.Should().Contain("have it deleted").And.NotContain("Deadlines");
    }

    // ── The person's own access comes first ──

    [Theory(DisplayName = "405ag: a person who cannot read the Action gets no answer about deadlines, whatever was made from it or could not be read; a read that fails is try again")]
    [InlineData("rows")]
    [InlineData("run")]
    [InlineData("unreadable rows")]
    public async Task APersonWhoMayNotRead_GetsNoAnswerHere(string stored)
    {
        APersonsAction();
        if (stored == "rows")
            _stored.AnEngineRow(Row, Old);
        else if (stored == "run")
            _stored.ARun(Row, Old);
        else
            _stored.AnyRowFault = new TimeoutException("Test: down.");

        Task<RecordOwnerResolution?> AskAs(Func<CancellationToken, Task<bool>> read) =>
            EngineEventRegardingLock.RefuseUpdateAsync(_app.Object, Event, Row, [ARealChangeOf(RightKey)], read, NullLogger.Instance, CancellationToken.None);

        (await AskAs(_ => Task.FromResult(false))).Should().BeNull();
        (await AskAs(_ => Task.FromResult(true))).Should().NotBeNull();
        ShouldBeTryAgain(await AskAs(_ => throw new TimeoutException("Test: down.")));
    }

    // ── Rule 1a: the way back ──

    /// <summary>An Action moved to another right, with two engine rows sealed to the old one.</summary>
    private Entity AMovedAction()
    {
        var action = APersonsAction(right: Moved, family: MovedFamily);
        _stored.AnEngineRow(Row, Old, RowOne);
        _stored.AnEngineRow(Row, Old, RowTwo, state: 1);
        return action;
    }

    [Theory(DisplayName = "405ag must not fire: back to the right every engine row is sealed to is allowed on the version read: the right alone, with its family now, and for an emptied right")]
    [InlineData("right alone")]
    [InlineData("right and its family now")]
    [InlineData("an emptied right")]
    [InlineData("with the resolver fields")]
    [InlineData("across pages")]
    public async Task BackToTheRowsRight_IsAllowed(string shape)
    {
        var action = AMovedAction();
        if (shape == "an emptied right")
            action.Attributes.Remove(RightKey);
        if (shape == "across pages")
            _stored.RowsPerPage = 1;
        KeyValuePair<string, object?>[] fields = shape switch
        {
            "right and its family now" => [Set($"{RightKey}@odata.bind", $"/sprk_iprights({Old:D})"), Set(FamilyKey, OldFamily)],
            "with the resolver fields" => [Set(RightKey, Old), Set("sprk_regardingrecordid", Old.ToString("D")), Set("sprk_regardingrecordname", "x")],
            _ => [Set(RightKey, Old)],
        };

        (await Change(fields)).Should().BeNull();

        _wayBack.Version.Should().Be(ActionLockReads.Version);
        _stored.Asked.Count(read => read == "all rows").Should().Be(shape == "across pages" ? 2 : 1);
    }

    [Fact(DisplayName = "405ag: to a right with no family, the way back may clear the family")]
    public async Task BackToARightWithoutAFamily_MayClearTheFamily()
    {
        AMovedAction();
        _stored.Rights[Old] = null;

        (await Change(Set(RightKey, Old), Set(FamilyKey, null))).Should().BeNull();
        _wayBack.Version.Should().Be(ActionLockReads.Version);
    }

    [Theory(DisplayName = "405ag must fire: the way back is refused, with the same words, when one condition does not hold")]
    [InlineData("OneRowNotVerified")]
    [InlineData("OneRowSealedToAnotherRight")]
    [InlineData("ThatRowOnTheSecondPage")]
    [InlineData("WithTheType")]
    [InlineData("WithTheTypeLookup")]
    [InlineData("WithTheSameTypeSentAgain")]
    [InlineData("WithAnotherFamily")]
    [InlineData("WithTheFamilyItHas")]
    [InlineData("WithTheFamilyCleared")]
    [InlineData("TheRightIsGone")]
    [InlineData("AnotherRight")]
    [InlineData("AClearOfTheRight")]
    [InlineData("TwoRights")]
    [InlineData("AWriterWithoutAWayBack")]
    public async Task TheWayBack_IsRefused(string condition)
    {
        AMovedAction();
        List<KeyValuePair<string, object?>> fields = [Set(RightKey, Old)];
        switch (condition)
        {
            case "OneRowNotVerified": _stored.Events[RowTwo].Attributes.Remove(EngineEventColumns.EngineSeal); break;
            case "OneRowSealedToAnotherRight": _stored.AnEngineRow(Row, Moved, RowTwo); break;
            case "ThatRowOnTheSecondPage":
                _stored.AnEngineRow(Row, Moved, RowTwo);
                _stored.RowsPerPage = 1;
                break;
            case "WithTheType": fields.Add(ARealChangeOf(CodeKey)); break;
            case "WithTheTypeLookup": fields.Add(ARealChangeOf(TypeKey)); break;
            case "WithTheSameTypeSentAgain": fields.Add(TheStored(CodeKey, "text")); break;
            case "WithAnotherFamily": fields.Add(Set(FamilyKey, Third)); break;
            case "WithTheFamilyItHas": fields.Add(Set(FamilyKey, MovedFamily)); break;
            case "WithTheFamilyCleared": fields.Add(Set(FamilyKey, null)); break;
            case "TheRightIsGone": _stored.Rights.Remove(Old); break;
            case "AnotherRight": fields = [Set(RightKey, Third)]; break;
            case "AClearOfTheRight": fields = [Set(RightKey, null)]; break;
            case "TwoRights": fields.Add(Set($"{RightKey}@odata.bind", $"/sprk_iprights({Third:D})")); break;
        }

        ShouldHaveDeadlines(condition == "AWriterWithoutAWayBack"
            ? await EngineEventRegardingLock.RefuseUpdateAsync(_app.Object, Event, Row, fields, null, NullLogger.Instance, CancellationToken.None)
            : await Change([.. fields]));
    }

    [Theory(DisplayName = "405ag fail closed: a way back whose rows cannot all be read, or whose row version is not known, is try again")]
    [InlineData("OneRowUnreadable")]
    [InlineData("NoRowVersion")]
    public async Task TheWayBack_ThatCannotBeChecked_IsTryAgain(string condition)
    {
        var action = AMovedAction();
        if (condition == "OneRowUnreadable")
            _stored.AllRowsFault = new TimeoutException("Test: down.");
        else
            action.Attributes.Remove("versionnumber");

        ShouldBeTryAgain(await Change(Set(RightKey, Old)));
        ShouldBeTryAgain(await Change(Set(RightKey, Third)));
        _wayBack.Version.Should().BeNull();
    }

    [Fact(DisplayName = "405ag: another right gets the normal refusal, the same as when no right would be accepted")]
    public async Task AnotherRight_GetsTheNormalRefusal_WithoutAHint()
    {
        AMovedAction();
        var withARightToGoBackTo = await Change(Set(RightKey, Third));
        _stored.AnEngineRow(Row, Moved, RowTwo);
        var withNone = await Change(Set(RightKey, Third));

        ShouldHaveDeadlines(withARightToGoBackTo);
        (withARightToGoBackTo!.RefusalCode, withARightToGoBackTo.Reason).Should().Be((withNone!.RefusalCode, withNone.Reason));
    }

    // ── Rule 3: IP's own Actions ──

    private static readonly Guid CreatedOfOld = IpCreatingActionWriter.ActionIdOf(Old, IpCreatingTrigger.Created, IpCreatingActionRaiser.FilingCode);
    private static readonly Guid ConfirmedOfOld = IpCreatingActionWriter.ActionIdOf(Old, IpCreatingTrigger.Confirmed, IpCreatingActionRaiser.FilingCode);

    private Entity AnIpAction(Guid id, Guid? right)
    {
        TheRights();
        return _stored.AnAction(id, right, right is { } r ? _stored.Rights[r] : null, "IP-CREATED", origin: null, createdBy: ActionLockReads.App);
    }

    private void ShouldBeLocked(RecordOwnerResolution? refusal, string columns = RightKey)
    {
        (refusal!.RefusalCode, refusal.Reason).Should().Be(
            ("record_update.regarding_locked", $"{columns} of an engine or system event is set when it is created and cannot be changed"));
        _wayBack.Version.Should().BeNull();
    }

    [Theory(DisplayName = "405ag must not fire: IP's own Action without a right is filled with the right it was made for, with and without engine rows")]
    [InlineData(false)]
    [InlineData(true)]
    public async Task AnEmptiedOne_IsFilledWithItsOwnRight(bool withRow)
    {
        AnIpAction(CreatedOfOld, null);
        if (withRow)
            _stored.AnEngineRow(CreatedOfOld, Old);

        (await Change(CreatedOfOld, Set(RightKey, Old), Set(FamilyKey, OldFamily))).Should().BeNull();
        _wayBack.Version.Should().Be(ActionLockReads.Version);
    }

    [Theory(DisplayName = "405ag must fire: IP's own Action that names another right stays IP's: a third right is refused, also when its rows are sealed to it")]
    [InlineData(false)]
    [InlineData(true)]
    public async Task AMovedOne_StaysIps_AndIsRefusedAnyOtherRight(bool withRow)
    {
        AnIpAction(CreatedOfOld, Moved);
        if (withRow)
            _stored.AnEngineRow(CreatedOfOld, Third);

        ShouldBeLocked(await Change(CreatedOfOld, Set(RightKey, Third)));
    }

    [Theory(DisplayName = "405ag must not fire: IP's own Action is corrected to the right it was made for, created or confirmed, whatever right its rows are sealed to")]
    [InlineData("created", false)]
    [InlineData("confirmed", false)]
    [InlineData("created", true)]
    [InlineData("confirmed", true)]
    public async Task AMovedOne_IsCorrectedToItsOwnRight(string trigger, bool rowsOfAnotherRight)
    {
        var id = trigger == "created" ? CreatedOfOld : ConfirmedOfOld;
        AnIpAction(id, Moved);
        if (rowsOfAnotherRight)
            _stored.AnEngineRow(id, Moved);

        (await Change(id, Set(RightKey, Old))).Should().BeNull();

        _wayBack.Version.Should().Be(ActionLockReads.Version);
        _stored.Asked.Should().NotContain("all rows").And.NotContain("any row");
    }

    [Theory(DisplayName = "405ag must fire: any other right for IP's own Action is refused with the same words, with and without engine rows")]
    [InlineData(false)]
    [InlineData(true)]
    public async Task AnyOtherRight_IsRefused_WithoutAHint(bool withRow)
    {
        AnIpAction(CreatedOfOld, Old);
        if (withRow)
            _stored.AnEngineRow(CreatedOfOld, Old);

        ShouldBeLocked(await Change(CreatedOfOld, Set(RightKey, Moved)));
        ShouldBeLocked(await Change(CreatedOfOld, Set(RightKey, Third)));
        ShouldBeLocked(await Change(CreatedOfOld, Set(RightKey, null)));
    }

    [Theory(DisplayName = "405ag must fire: IP's own correction holds to the conditions of the way back")]
    [InlineData("another family")]
    [InlineData("the type")]
    [InlineData("the right is gone")]
    [InlineData("a writer without a way back")]
    public async Task ItsOwnRight_UnderTheConditionsOfTheWayBack(string condition)
    {
        AnIpAction(CreatedOfOld, Moved);
        List<KeyValuePair<string, object?>> fields = [Set(RightKey, Old)];
        var columns = RightKey;
        if (condition == "another family")
        {
            fields.Add(Set(FamilyKey, Third));
            columns = $"{RightKey},{FamilyKey}";
        }

        if (condition == "the type")
        {
            fields.Add(ARealChangeOf(CodeKey));
            columns = $"{RightKey},{CodeKey}";
        }

        if (condition == "the right is gone")
            _stored.Rights.Remove(Old);

        ShouldBeLocked(condition == "a writer without a way back"
            ? await EngineEventRegardingLock.RefuseUpdateAsync(_app.Object, Event, CreatedOfOld, fields, null, NullLogger.Instance, CancellationToken.None)
            : await Change(CreatedOfOld, [.. fields]), columns);
    }

    [Fact(DisplayName = "405ag must not fire: IP's own Action takes its stored values again, and its right's own family")]
    public async Task ItsStoredValues_AndItsRightsFamily_AreAllowed()
    {
        AnIpAction(CreatedOfOld, Old)[FamilyKey] = new EntityReference("sprk_ipfamily", MovedFamily);

        (await Change(CreatedOfOld, Set(RightKey, Old), Set(CodeKey, "IP-CREATED"))).Should().BeNull();
        (await Change(CreatedOfOld, Set(FamilyKey, OldFamily))).Should().BeNull();
        ShouldBeLocked(await Change(CreatedOfOld, Set(FamilyKey, Third)), FamilyKey);
    }

    [Fact(DisplayName = "405ag must not fire: the base date of IP's own Action and of a person's Action changes, also after deadlines were made")]
    public async Task ABaseDate_IsNoColumnOfThisRule()
    {
        AnIpAction(CreatedOfOld, Old);
        _stored.AnEngineRow(CreatedOfOld, Old);
        APersonsAction();
        _stored.AnEngineRow(Row, Old);

        (await Change(CreatedOfOld, Set(EngineEventColumns.BaseDate, "2027-03-01"))).Should().BeNull();
        (await Change(Set(EngineEventColumns.BaseDate, "2027-03-01"))).Should().BeNull();
        _stored.Asked.Should().Equal("action", "action");
        ShouldHaveDeadlines(await Change(Set(EngineEventColumns.BaseDate, "2027-03-01"), ARealChangeOf(CodeKey)));
    }

    [Theory(DisplayName = "405ag must fire: the type of IP's own Action is refused, with and without engine rows")]
    [InlineData(CodeKey, false)]
    [InlineData(TypeKey, true)]
    public async Task ItsType_IsRefused(string column, bool withRow)
    {
        AnIpAction(CreatedOfOld, Old);
        if (withRow)
            _stored.AnEngineRow(CreatedOfOld, Old);

        ShouldBeLocked(await Change(CreatedOfOld, ARealChangeOf(column)), column);
    }

    [Fact(DisplayName = "405ag must not fire: a person's event with a version 8 id is no IP Action")]
    public async Task APersonsEvent_WithAVersion8Id_IsNoIpAction()
    {
        AnIpAction(CreatedOfOld, Old)["createdby"] = new EntityReference("systemuser", Third);

        await ShouldBeAPersons(CreatedOfOld);
    }

    [Fact(DisplayName = "405ag must not fire: an event the application created with an id of another version is no IP Action")]
    public async Task AnApplicationEvent_WithAnotherIdVersion_IsNoIpAction()
    {
        AnIpAction(Row, Old);

        await ShouldBeAPersons(Row);
    }

    [Fact(DisplayName = "405ag must not fire: an event the application created on behalf of a person is no IP Action")]
    public async Task AnApplicationEvent_OnBehalfOfAPerson_IsNoIpAction()
    {
        AnIpAction(CreatedOfOld, Old)["createdonbehalfby"] = new EntityReference("systemuser", Third);

        await ShouldBeAPersons(CreatedOfOld);
    }

    /// <summary>Rule 1 holds for the Action: it changes freely until an engine row names it, and then with the words of a person's Action.</summary>
    private async Task ShouldBeAPersons(Guid id)
    {
        (await Change(id, Set(RightKey, Moved))).Should().BeNull();
        _stored.AnEngineRow(id, Old);
        ShouldHaveDeadlines(await Change(id, Set(RightKey, Moved)));
    }
}
