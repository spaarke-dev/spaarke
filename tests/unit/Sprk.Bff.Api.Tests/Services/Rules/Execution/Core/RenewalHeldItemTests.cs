using System.Globalization;
using FluentAssertions;
using Microsoft.Xrm.Sdk;
using Moq;
using NodaTime;
using Spaarke.Dataverse;
using Spaarke.Rules.Evaluation.Cycles;
using Spaarke.Rules.Model;
using Spaarke.Rules.Plans;
using Sprk.Bff.Api.Services.Ip;
using Sprk.Bff.Api.Services.Ip.Renewals;
using Sprk.Bff.Api.Services.Rules.Closures;
using Sprk.Bff.Api.Services.Rules.Evaluation;
using Sprk.Bff.Api.Services.Rules.Execution;
using Sprk.Bff.Api.Services.Rules.Execution.Core;
using Sprk.Bff.Api.Services.Rules.Execution.Outcomes.Events;
using Sprk.Bff.Api.Services.Rules.Execution.Outcomes.Fields;
using Sprk.Bff.Api.Services.Rules.Execution.Outcomes.Ip;
using Sprk.Bff.Api.Tests.Services.Rules.Execution.Outcomes.Events;
using Sprk.Bff.Api.Tests.TestInfrastructure;
using Xunit;

namespace Sprk.Bff.Api.Tests.Services.Rules.Execution.Core;

/// <summary>
/// A renewal Task that is still held for a person when an evaluation, ordinary or a check pass, plans its period again (task 405n, slices 2e and 2g): updated in
/// place, left and shown, or (a check pass alone) no longer needed. The real executor, guards, writer and run reader over <see cref="RenewalWorld"/>; a held item is made by an ordinary run whose Tasks are Confirm gated.
/// </summary>
public sealed class RenewalHeldItemTests
{
    private const string Raise = "period:4";
    private const string Due = "period:4/due";
    private const string Grace = "period:4/grace";
    private const string Instruction = "period:4/instruction";
    private const string Record = "period:4/do-not-pay";
    private const string Lines = "The dates were updated on 1 January 2026. Due date: 1 June 2026, now 1 September 2026.";
    private static readonly RenewalCheckPeriod Four = new(Raise, [RenewalWorld.RuleKey]);

    private readonly RenewalWorld _world = new();

    // ── Updated in place ──

    [Theory(DisplayName = "405n: an evaluation, ordinary or a check pass, updates an out-of-date held item in one write: the same id, key, right, member and source Action, the evaluation's run, its plan's stamps, a seal that verifies, still held, and the text names the day and the old and new dates; so in both positions of the renewal switch and under a later release")]
    [InlineData(true, 3, false)]
    [InlineData(true, 4, false)]
    [InlineData(false, 3, false)]
    [InlineData(false, 4, false)]
    [InlineData(true, 3, true)]
    [InlineData(true, 4, true)]
    [InlineData(false, 3, true)]
    [InlineData(false, 4, true)]
    public async Task AnOutOfDateItem_IsUpdatedInPlace(bool switchedOn, int version, bool ordinary)
    {
        _world.SwitchedOn = switchedOn;
        var item = await HoldAsync();
        var before = Copy(item);
        _world.Grant = RenewalWorld.NewGrant;
        var plan = Held(_world.Make(version: version).Only(Due), "2027.Q2");
        var heldAtWrite = false;
        _world.Lease.Renewed = id => heldAtWrite |= id == RenewalRightGuard.LeaseIdOf(RenewalWorld.RightId);
        _world.Log.Clear();

        var (result, run) = await PassAsync(plan, ordinary: ordinary);

        result.State.Should().Be(PlanExecutionState.Executed);
        result.Intents!.Single().Should().Match<IntentOutcome>(i =>
            i.State == nameof(IntentState.AwaitingConfirmation) && i.Code == "rules.exec.held_item_updated" && i.EventId == item.Id);
        Changed(before, item).Should().BeEquivalentTo(version == 3
            ? [EngineEventColumns.RunId, EngineEventColumns.ReleaseId, EngineEventColumns.EngineSeal, PlanExecutor.DescriptionColumn]
            : new[] { EngineEventColumns.RunId, EngineEventColumns.ReleaseId, EngineEventColumns.RuleVersion, EngineEventColumns.ContentHash, EngineEventColumns.EngineSeal, PlanExecutor.DescriptionColumn });
        (Text(item, EngineEventColumns.RunId), Text(item, EngineEventColumns.ReleaseId), Text(item, EngineEventColumns.RuleVersion), Description(item))
            .Should().Be((run.ToString("D"), "2027.Q2", version.ToString(CultureInfo.InvariantCulture), Lines));
        EngineRowSeal.Verify(item, RenewalWorld.App).Verified.Should().NotBeNull("it is resealed in the same write");
        Items().Should().ContainSingle("there is no second item");
        _world.Members.Should().BeEmpty("it stays held");
        Writes().Should().ContainSingle().Which.Should().Be(before.RowVersion, "the version read under the lease");
        heldAtWrite.Should().BeTrue();
        WrittenColumns().Should().Equal(WholeWrite, "no other column is in the write, not even with the value that was read");
    }

    /// <summary>Every column of the write that plans an item again: the run id, the rule stamps, the description and the seal.</summary>
    private static readonly string[] WholeWrite = new[]
    {
        EngineEventColumns.RunId, EngineEventColumns.RuleVersion, EngineEventColumns.ReleaseId, EngineEventColumns.ContentHash, EngineEventColumns.EngineVersion,
        EngineEventColumns.CalendarVersion, EngineEventColumns.EngineSeal, PlanExecutor.DescriptionColumn,
    }.Order(StringComparer.Ordinal).ToArray();

    [Fact(DisplayName = "405n (uac-r2 2026-12-24): when no date changed, the description is not in the write either")]
    public async Task NoDateChanged_TheTextIsNotWritten()
    {
        var item = await HoldAsync();
        _world.Write(item, PlanExecutor.DescriptionColumn, "a note", RenewalWorld.Person);

        var (result, _) = await PassAsync(Held(_world.Make(version: 4).Only(Due))); // a later release, the same dates

        result.Intents!.Single().Code.Should().Be(ExecutorCodes.HeldItemUpdated);
        WrittenColumns().Should().Equal(WholeWrite.Where(c => c != PlanExecutor.DescriptionColumn));
        Description(item).Should().Be("a note");
    }

    [Theory(DisplayName = "405n must-fire (uac-r2 2026-12-24): an item that a person wrote last is updated like any other while its seal verifies, and what the person did stays: the owner, the assignee, the note")]
    [InlineData("reassigned")]
    [InlineData("a note")]
    public async Task ATouchedItem_IsUpdated_AndKeepsWhatThePersonDid(string kind)
    {
        var item = await HoldAsync();
        var colleague = new EntityReference("systemuser", Guid.NewGuid());
        if (kind == "reassigned")
        {
            _world.Write(item, "ownerid", colleague, RenewalWorld.Person);
            _world.Write(item, "sprk_assignedto", colleague, RenewalWorld.Person);
        }
        else
            _world.Write(item, PlanExecutor.DescriptionColumn, "Ask the client first.", RenewalWorld.Person);
        _world.Grant = RenewalWorld.NewGrant;
        var plan = Held(_world.Make().Only(Due));

        var (result, run) = await PassAsync(plan);

        result.Intents!.Single().Should().Match<IntentOutcome>(i => i.State == nameof(IntentState.AwaitingConfirmation) && i.Code == ExecutorCodes.HeldItemUpdated && i.EventId == item.Id);
        result.Reviews.Should().BeNull();
        Text(item, EngineEventColumns.RunId).Should().Be(run.ToString("D"));
        Description(item).Should().Be(kind == "a note" ? Lines + Environment.NewLine + "Ask the client first." : Lines);
        if (kind == "reassigned")
            (item["ownerid"], item["sprk_assignedto"]).Should().Be((colleague, colleague));
        EngineRowSeal.Verify(item, RenewalWorld.App).Verified.Should().NotBeNull();
        WrittenColumns().Should().Equal(WholeWrite);
    }

    [Theory(DisplayName = "405n (uac-r2 2026-12-24): the same facts again after an update of an item that a person wrote last: a second pass finds it up to date and writes nothing")]
    [InlineData(false)]
    [InlineData(true)]
    public async Task TheSameFactsTwice_WriteOnce(bool ordinary)
    {
        var item = await HoldAsync();
        _world.Write(item, PlanExecutor.DescriptionColumn, "a note", RenewalWorld.Person);
        _world.Grant = RenewalWorld.NewGrant;
        await PassAsync(Held(_world.Make().Only(Due)), ordinary: ordinary);
        _world.Write(item, "ownerid", new EntityReference("systemuser", Guid.NewGuid()), RenewalWorld.Person);
        var before = Copy(item);

        var (result, _) = await PassAsync(Held(_world.Make().Only(Due)), "check-2", ordinary: ordinary);

        result.Intents!.Single().Should().Match<IntentOutcome>(i => i.State == nameof(IntentState.AlreadyApplied) && i.Code == null && i.EventId == item.Id);
        result.Reviews.Should().BeNull();
        Untouched(before, item);
        Writes().Should().ContainSingle();
    }

    [Fact(DisplayName = "405n must-fire (uac-r2 2026-12-24): the description has no room for the new dates: nothing is cut or written and the item is shown with a code of its own; once a person shortened it, the next pass updates the item")]
    public async Task ATextWithNoRoom_IsShown_ThenUpdated()
    {
        var item = await HoldAsync();
        _world.Write(item, PlanExecutor.DescriptionColumn, new string('x', PlanExecutor.DescriptionMaxLength - Lines.Length - Environment.NewLine.Length + 1), RenewalWorld.Person);
        _world.Grant = RenewalWorld.NewGrant;
        var plan = Held(_world.Make().Only(Due));
        var before = Copy(item);

        var (result, _) = await PassAsync(plan);

        result.State.Should().Be(PlanExecutionState.Executed, "another try would say the same");
        result.Intents!.Single().Should().Match<IntentOutcome>(i => i.State == nameof(IntentState.NotChosen) && i.Code == "rules.exec.held_item_text_full" && i.EventId == item.Id);
        Shown(result).Should().Equal((ExecutorCodes.HeldItemTextFull, item.Id));
        Untouched(before, item);

        _world.Write(item, PlanExecutor.DescriptionColumn, new string('x', PlanExecutor.DescriptionMaxLength - Lines.Length - Environment.NewLine.Length), RenewalWorld.Person);
        (await PassAsync(plan, "check-2")).Result.Intents!.Single().Code.Should().Be(ExecutorCodes.HeldItemUpdated);
        Description(item).Should().HaveLength(PlanExecutor.DescriptionMaxLength).And.StartWith(Lines + Environment.NewLine + "x");
    }

    [Theory(DisplayName = "405ap must-fire: a held item that is planned again gets the sentence of an instruction that was not applied, below the new dates and above what is there, and loses it with a later plan whose walk does not end; a person's text stays to the last character")]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(true, true)]
    public async Task AnItemPlannedAgain_GetsAndLosesTheSentence(bool newDates, bool ordinary)
    {
        const string Note = "Ask the client first.\r\n  (called twice) ";
        var item = await HoldAsync();
        _world.Write(item, PlanExecutor.DescriptionColumn, Note, RenewalWorld.Person);
        if (newDates)
            _world.Grant = RenewalWorld.NewGrant;
        var dates = newDates ? Lines + Environment.NewLine : string.Empty;

        var (ended, _) = await PassAsync(Held(_world.Make(version: 4)).WhoseWalkEnded().Only(Raise, Due), ordinary: ordinary);

        ended.Intents!.Last().Should().Match<IntentOutcome>(i => i.Code == ExecutorCodes.HeldItemUpdated && i.EventId == item.Id);
        Description(item).Should().Be(dates + InstructionWalk.NotAppliedText + Environment.NewLine + Note);
        EngineRowSeal.Verify(item, RenewalWorld.App).Verified.Should().NotBeNull();
        item.GetAttributeValue<OptionSetValue>(EngineEventColumns.ConfirmationState)!.Value.Should().Be((int)EngineConfirmationState.Pending, "it stays held");

        await PassAsync(Held(_world.Make(version: 5)).WhoseWalkEnded().Only(Raise, Due), "check-2", ordinary: ordinary);
        Description(item).Should().Be(dates + InstructionWalk.NotAppliedText + Environment.NewLine + Note, "it is there once");

        await PassAsync(Held(_world.Make(version: 6)).Only(Raise, Due), "check-3", ordinary: ordinary);
        Description(item).Should().Be(dates + Note);
        EngineRowSeal.Verify(item, RenewalWorld.App).Verified.Should().NotBeNull();
    }

    [Fact(DisplayName = "405ap must-fire: the description has no room for the sentence: nothing is cut or written, and the item is shown")]
    public async Task ATextWithNoRoomForTheSentence_IsShown()
    {
        var item = await HoldAsync();
        _world.Write(item, PlanExecutor.DescriptionColumn, new string('x', PlanExecutor.DescriptionMaxLength - InstructionWalk.NotAppliedText.Length - Environment.NewLine.Length + 1), RenewalWorld.Person);
        var before = Copy(item);

        var (result, _) = await PassAsync(Held(_world.Make(version: 4)).WhoseWalkEnded().Only(Raise, Due));

        result.State.Should().Be(PlanExecutionState.Executed);
        Shown(result).Should().Equal((ExecutorCodes.HeldItemTextFull, item.Id));
        Untouched(before, item);
    }

    [Theory(DisplayName = "405n: after the update the item is confirmed from the plan of the run it names, into a Task with the new dates, also when another release gave the intent another id or a person wrote the item last; a confirmation at the version before the update writes nothing")]
    [InlineData(3, false)]
    [InlineData(4, false)]
    [InlineData(3, true)]
    public async Task AnUpdatedItem_IsConfirmedWithTheNewDates(int version, bool aPersonWroteIt)
    {
        var item = await HoldAsync();
        if (aPersonWroteIt)
            _world.Write(item, PlanExecutor.DescriptionColumn, "a note", RenewalWorld.Person);
        var seen = item.RowVersion;
        _world.Grant = RenewalWorld.NewGrant;
        var plan = Held(_world.Make(version: version).Only(Due), "2027.Q2");
        var (_, run) = await PassAsync(plan);

        var stored = await Runs().ReadPlanAsync(Text(item, EngineEventColumns.RunId), RenewalWorld.ActionId, RenewalWorld.RightId, CancellationToken.None);
        var own = EngineRowSeal.Verify(item, RenewalWorld.App).Verified!;
        var intent = EngineTaskOrigin.RenewalIntentOf(stored.Plan!, own, RenewalWorld.ActionId);
        (await EngineTaskOrigin.RefusalAsync(_world.Entities.Object, item, RenewalWorld.ActionId, RenewalWorld.App, CancellationToken.None)).Should().BeNull("its key and source Action are the same");
        intent!.IntentId.Should().Be(plan.Plan.Intents.Single().IntentId);
        (intent.IntentId == own.IntentKey).Should().Be(version == 3, "the test's premise");
        Task<EngineEventWriteResult> ConfirmAt(string rowVersion) => RenewalGuards.Events(_world.Entities.Object).ConfirmAsync(new EngineRunRoute(EngineRunKind.Confirmation, Guid.NewGuid()),
            new EngineEventConfirm(item.Id, own.Stamp, RenewalWorld.ActionId, CreateTaskHandler.EffectOf(intent), RenewalWorld.Person) { ExpectedRightId = RenewalWorld.RightId, ExpectedRowVersion = rowVersion },
            CancellationToken.None);
        (await ConfirmAt(seen)).Outcome.Should().Be(EngineEventWriteOutcome.Conflict, "the person looked at the old dates");
        _world.Members.Should().BeEmpty();

        var confirmed = await ConfirmAt(item.RowVersion);

        confirmed.Outcome.Should().Be(EngineEventWriteOutcome.Written, confirmed.ReasonCode);
        item.GetAttributeValue<DateTime>(EventStateColumns.DueDate).Should().Be(new DateTime(2026, 9, 1));
        item.GetAttributeValue<string>(CreateTaskHandler.TypeCodeColumn).Should().Be(RenewalWorld.DeadlineType);
        run.Should().NotBe(Guid.Empty);
    }

    [Theory(DisplayName = "405n must-fire (uac-r2 2026-12-24): a second update puts its lines above everything that is there and changes none of it, the lines of the first one included, edited by a person or not; the dates come from the plans, never from the text")]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ASecondUpdate_KeepsTheEarlierLines(bool edited)
    {
        var item = await HoldAsync();
        _world.Write(item, PlanExecutor.DescriptionColumn, "Unverified rule.\r\nCheck the source.");
        _world.Grant = RenewalWorld.NewGrant;
        await PassAsync(Held(_world.Make().Only(Due)));
        Description(item).Should().Be(Lines + Environment.NewLine + "Unverified rule.\r\nCheck the source.", "the test's premise");
        if (edited)
            _world.Write(item, PlanExecutor.DescriptionColumn, Description(item)!.Replace("1 September 2026", "9 September 2026 (my reading)", StringComparison.Ordinal), RenewalWorld.Person);
        var there = Description(item);
        _world.Grant = new LocalDate(2022, 10, 5);

        await PassAsync(Held(_world.Make().Only(Due)), "check-2");

        Description(item).Should().Be("The dates were updated on 1 January 2026. Due date: 1 September 2026, now 5 October 2026." + Environment.NewLine + there);
    }

    [Theory(DisplayName = "405n: a Manual item is updated too and stays to do; a gate that is Auto by now makes no Task beside a held item, and a row set inactive is not read as gone")]
    [InlineData(false)]
    [InlineData(true)]
    public async Task WhateverTheGateIsNow_TheItemStaysHeld(bool ordinary)
    {
        var item = await HoldAsync(gate: ContentGate.Manual);
        _world.Write(item, EventStateColumns.StateCode, new OptionSetValue(1));
        _world.Grant = RenewalWorld.NewGrant;

        var (result, _) = await PassAsync(_world.Make().Only(Due), ordinary: ordinary);

        result.Intents!.Single().Should().Match<IntentOutcome>(i => i.State == nameof(IntentState.ReviewItem) && i.Code == ExecutorCodes.HeldItemUpdated);
        Description(item).Should().Be(Lines);
        _world.Members.Should().BeEmpty();
        item.GetAttributeValue<OptionSetValue>(EventStateColumns.StateCode)!.Value.Should().Be(1);
    }

    [Fact(DisplayName = "405n: the pass's own redelivery finds the item it updated and writes nothing more")]
    public async Task ARedelivery_WritesNothingMore()
    {
        var item = await HoldAsync();
        _world.Grant = RenewalWorld.NewGrant;
        var plan = Held(_world.Make().Only(Due));
        await PassAsync(plan);
        var version = item.RowVersion;

        var (result, _) = await PassAsync(plan);

        result.Intents!.Single().Should().Match<IntentOutcome>(i => i.State == nameof(IntentState.AwaitingConfirmation) && i.Code == null && i.EventId == item.Id);
        item.RowVersion.Should().Be(version);
        result.Reviews.Should().BeNull();
    }

    [Fact(DisplayName = "405n must-not-fire: an item planned from the same things is already applied: nothing is written or shown")]
    public async Task AnItemThatIsNotOutOfDate_IsLeft()
    {
        var item = await HoldAsync();
        var version = item.RowVersion;

        var (result, _) = await PassAsync(Held(_world.Make().Only(Due)));

        result.Intents!.Single().Should().Match<IntentOutcome>(i => i.State == nameof(IntentState.AlreadyApplied) && i.Code == null && i.EventId == item.Id);
        result.Reviews.Should().BeNull();
        item.RowVersion.Should().Be(version);
    }

    [Theory(DisplayName = "405n: of two items of the period's Task the one of the highest version is updated, whoever wrote it last, and the other is shown")]
    [InlineData(false)]
    [InlineData(true)]
    public async Task OfTwoItems_OneIsUpdated(bool aPersonChangedTheNewer)
    {
        var older = await HoldAsync(version: 2, pass: "first");
        var newer = await HoldAsync(version: 3, pass: "second", beside: true);
        if (aPersonChangedTheNewer)
            _world.Write(newer, PlanExecutor.DescriptionColumn, "a note", RenewalWorld.Person);
        _world.Grant = RenewalWorld.NewGrant;

        var (result, _) = await PassAsync(Held(_world.Make().Only(Due)));

        result.Intents!.Single().Should().Match<IntentOutcome>(i => i.Code == ExecutorCodes.HeldItemUpdated && i.EventId == newer.Id);
        Shown(result).Should().Equal((ExecutorCodes.HeldItemNotUpdated, older.Id));
        Description(newer).Should().Be(aPersonChangedTheNewer ? Lines + Environment.NewLine + "a note" : Lines);
        Description(older).Should().BeNull();
    }

    [Theory(DisplayName = "405n must-not-fire: a held row that is no item of the pass's Tasks is none of its business: another slot's rule, another period, the period's own raise, a row with a Task type, a row that no longer waits")]
    [InlineData("another slot's rule")]
    [InlineData("another period")]
    [InlineData("the raise")]
    [InlineData("a Task type")]
    [InlineData("not held any more")]
    public async Task ARowThatIsNoItemOfThePass_IsNotShown(string kind)
    {
        var plan = kind switch
        {
            "another slot's rule" => Under("OTHER", _world.Make().Only(Due)),
            "another period" => _world.Make(period: 40).Only("period:40/due"),
            "the raise" => _world.Make().Only(Raise),
            _ => _world.Make().Only(Due),
        };
        plan = plan with { Plan = plan.Plan with { Intents = plan.Plan.Intents.Select(i => i with { Gate = ContentGate.Confirm }).ToList() } };
        (await _world.RunAsync(plan, Guid.NewGuid())).Intents!.Single().State.Should().Be(nameof(IntentState.AwaitingConfirmation), "the test's premise");
        if (kind == "a Task type")
        {
            _world.Write(Items().Single(), CreateTaskHandler.TypeCodeColumn, "RULES.CHANGE");
            Items().Single().Sealed();
        }
        else if (kind == "not held any more")
            _world.Write(Items().Single(), EngineEventColumns.ConfirmationState, new OptionSetValue((int)EngineConfirmationState.Confirmed));

        var (result, _) = await PassAsync(_world.Make().Only());

        result.State.Should().Be(PlanExecutionState.Executed);
        result.Reviews.Should().BeNull();
    }

    [Theory(DisplayName = "405n: two runs planned a period from the same things only when everything recorded about it is the same and can be compared")]
    [InlineData("nothing", true)]
    [InlineData("the planner", false)]
    [InlineData("the text format of both", false)]
    [InlineData("the Action's type", false)]
    [InlineData("the Action's date", false)]
    [InlineData("the right", false)]
    [InlineData("the recorded fact", false)]
    [InlineData("the slot", false)]
    [InlineData("the fingerprint", false)]
    [InlineData("no fingerprint in both", false)]
    [InlineData("the period", false)]
    [InlineData("no record", false)]
    public void SamePlannedFrom_AsksEverything(string different, bool same)
    {
        var one = _world.Make().Inputs!;
        RenewalInputs Entry(RenewalInputs of, Func<RenewalPeriodInput, RenewalPeriodInput> with) => of with { Periods = of.Periods.Select(with).ToList() };
        if (different == "the text format of both")
            one = one with { TextFormat = one.TextFormat + 1 };
        if (different == "no fingerprint in both")
            one = Entry(one, p => p with { Fingerprint = null });
        var other = different switch
        {
            "the planner" => one with { PlannerNumber = one.PlannerNumber + 1 },
            "the Action's type" => one with { ActionTypeCode = "OTHER" },
            "the Action's date" => one with { ActionBaseDate = "2020-01-01" },
            "the right" => one with { ActionRightId = RenewalWorld.OtherRight },
            "the recorded fact" => one with { RecordedFact = "asset.dates.other" },
            "the slot" => Entry(one, p => p with { Slot = "OTHER" }),
            "the fingerprint" => Entry(one, p => p with { Fingerprint = "other" }),
            "the period" => Entry(one, p => p with { Period = 5 }),
            "no record" => null,
            _ => one with { },
        };

        RenewalInputsReader.SamePlannedFrom(one, other, RenewalWorld.RuleKey, RenewalWorld.Period).Should().Be(same);
        RenewalInputsReader.SamePlannedFrom(other, one, RenewalWorld.RuleKey, RenewalWorld.Period).Should().Be(same);
    }

    // ── Not updated ──

    [Theory(DisplayName = "405n must-fire: an item of another Task type, or whose own plan cannot be believed, is not updated or resealed, gets no second item beside it, and is shown")]
    [InlineData("another Task type", false)]
    [InlineData("its plan was not stored", false)]
    [InlineData("its run is not trusted", false)]
    [InlineData("its run is gone", false)]
    [InlineData("another Task type", true)]
    [InlineData("its plan was not stored", true)]
    [InlineData("its run is not trusted", true)]
    [InlineData("its run is gone", true)]
    public async Task AnItemThatIsNotTheEnginesToUpdate_IsShown(string kind, bool ordinary)
    {
        var item = await HoldAsync(planStored: kind != "its plan was not stored");
        _world.Grant = RenewalWorld.NewGrant;
        var plan = Held(_world.Make(version: 4).Only(Due));
        switch (kind)
        {
            case "another Task type": plan = plan with { Plan = plan.Plan with { Intents = plan.Plan.Intents.Select(i => (PlanIntent)((CreateTaskIntent)i with { TypeCode = RenewalWorld.InstructionType })).ToList() } }; break;
            case "its run is not trusted": _world.Write(_world.Runs.Values.Single(), "sprk_name", "x", RenewalWorld.Person); break;
            case "its run is gone": _world.Runs.Clear(); break;
        }

        var before = Copy(item);

        var (result, _) = await PassAsync(plan, ordinary: ordinary);

        result.State.Should().Be(PlanExecutionState.Executed);
        result.Intents!.Single().Should().Match<IntentOutcome>(i => i.State == nameof(IntentState.NotChosen) && i.Code == "rules.exec.held_item_not_updated" && i.EventId == item.Id);
        Shown(result).Should().Equal((ExecutorCodes.HeldItemNotUpdated, item.Id));
        Untouched(before, item);
        Items().Should().ContainSingle();
        _world.Members.Should().BeEmpty();
    }

    [Theory(DisplayName = "405n must-fire: an item whose seal does not verify is never updated or resealed, whether it holds the plan's own key or an older one, and no second item is made")]
    [InlineData(3, nameof(IntentState.Refused), ExecutorCodes.ClaimHolderUnverified)]
    [InlineData(4, nameof(IntentState.NotChosen), ExecutorCodes.PeriodTaskUnproven)]
    public async Task AnItemThatIsNotVerified_IsLeft(int version, string state, string code)
    {
        var item = await HoldAsync();
        _world.Write(item, EngineEventColumns.ContentHash, "sha256:" + new string('f', 64));
        _world.Grant = RenewalWorld.NewGrant;
        var before = Copy(item);

        var (result, _) = await PassAsync(Held(_world.Make(version: version).Only(Due)));

        result.Intents!.Single().Should().Match<IntentOutcome>(i => i.State == state && i.Code == code);
        Untouched(before, item);
        Items().Should().ContainSingle();
    }

    [Theory(DisplayName = "405n must-fire: an item that changes after its version was read is not updated: retried, or still owed on the final delivery; the next try judges it again")]
    [InlineData(false)]
    [InlineData(true)]
    public async Task AnItemThatMoved_IsNotUpdated(bool finalDelivery)
    {
        var item = await HoldAsync();
        _world.Grant = RenewalWorld.NewGrant;
        var plan = Held(_world.Make().Only(Due));
        _world.Lease.Renewed = id =>
        {
            _world.Lease.Renewed = null;
            _world.Write(item, PlanExecutor.DescriptionColumn, "a note", RenewalWorld.Person);
        };

        var (first, _) = await PassAsync(plan, finalDelivery: finalDelivery);

        (first.State, first.Code).Should().Be((PlanExecutionState.Failed, ExecutorCodes.HeldItemNotUpdated));
        Description(item).Should().Be("a note");
        Writes().Should().BeEmpty();
        var (second, _) = await PassAsync(plan);
        second.Intents!.Single().Code.Should().Be(ExecutorCodes.HeldItemUpdated);
        Description(item).Should().Be(Lines + Environment.NewLine + "a note", "the next try looks again and keeps the edit");
    }

    [Fact(DisplayName = "405n: a plan whose own inputs have changed updates no held item (the comparison withholds it)")]
    public async Task ASupersededPlan_UpdatesNothing()
    {
        var item = await HoldAsync();
        _world.Grant = RenewalWorld.NewGrant;
        var plan = Held(_world.Make().Only(Due));
        _world.Grant = new LocalDate(2022, 12, 1);
        var before = Copy(item);

        var (result, _) = await PassAsync(plan);

        result.Intents!.Single().Code.Should().Be(ExecutorCodes.RenewalSuperseded);
        Untouched(before, item);
    }

    [Theory(DisplayName = "405n: the held items cannot be read: nothing is written, and the pass is retried or still owed")]
    [InlineData(false)]
    [InlineData(true)]
    public async Task AFaultedLookUp_WritesNothing(bool finalDelivery)
    {
        var item = await HoldAsync();
        _world.Grant = RenewalWorld.NewGrant;
        var plan = Held(_world.Make().Only(Due));
        var before = Copy(item);
        _world.BeforeRead = q => RenewalWorld.NameOf(q) == "tasks" ? throw new TimeoutException("dataverse") : Task.CompletedTask;

        var (result, _) = await PassAsync(plan, finalDelivery: finalDelivery);

        (result.State, result.Code).Should().Be((PlanExecutionState.Failed, ExecutorCodes.PeriodTasksUnread));
        Untouched(before, item);
    }

    [Theory(DisplayName = "405n: only the look-up of the held items faults: the Task is not made as if there were none")]
    [InlineData(false)]
    [InlineData(true)]
    public async Task AFaultedLookUpAlone_MakesNoSecondItem(bool ordinary)
    {
        var item = await HoldAsync();
        var plan = Held(_world.Make(version: 4).Only(Due));
        var before = Copy(item);
        _world.BeforeRead = q =>
        {
            if (RenewalWorld.NameOf(q) != "tasks")
                return Task.CompletedTask;
            _world.BeforeRead = null;
            throw new TimeoutException("dataverse");
        };

        var (result, _) = await PassAsync(plan, finalDelivery: true, ordinary: ordinary);

        (result.State, result.Code).Should().Be((PlanExecutionState.Failed, ExecutorCodes.PeriodTasksUnread));
        Items().Should().ContainSingle();
        Untouched(before, item);
    }

    [Theory(DisplayName = "405n must-fire (uac-r2 2026-12-24): the period has its Task under another key, one of another Task type, or one that is not verified: the out-of-date item beside it is not updated, and a person is shown the item, for an ordinary run and a check pass")]
    [InlineData("its Task", ExecutorCodes.PeriodTaskExists, "rules.renewal.period_task_exists", false)]
    [InlineData("its Task", ExecutorCodes.PeriodTaskExists, "rules.renewal.period_task_exists", true)]
    [InlineData("another Task type", ExecutorCodes.PeriodTaskOtherType, "rules.renewal.period_task_exists", true)]
    [InlineData("not verified", ExecutorCodes.PeriodTaskUnproven, "rules.renewal.period_task_unproven", true)]
    public async Task ThePeriodHasItsTask_TheItemIsLeft(string kind, string code, string shown, bool ordinary)
    {
        var item = await HoldAsync();
        _world.Events.Remove(item.Id); // Out of sight while the period's Task is made, so that both are there.
        (await _world.RunAsync(_world.Make(version: 2).Only(Due), Guid.NewGuid())).Intents!.Single().State.Should().Be(nameof(IntentState.Applied), "the test's premise");
        var task = _world.TaskRow(Due);
        if (kind == "another Task type")
        {
            _world.Write(task, CreateTaskHandler.TypeCodeColumn, "PAT.OLD.TYPE");
            task.Sealed();
        }
        else if (kind == "not verified")
            _world.Write(task, EngineEventColumns.ContentHash, "sha256:" + new string('f', 64));
        _world.Events.Add(item.Id, item);
        _world.Grant = RenewalWorld.NewGrant;
        var before = Copy(item);

        var (result, _) = await PassAsync(Held(_world.Make().Only(Due)), ordinary: ordinary);

        result.Intents!.Single().Code.Should().Be(code);
        Shown(result).Should().Equal((shown, item.Id));
        Untouched(before, item);
    }

    public static TheoryData<string, bool, bool> UpToDateBesideATask()
    {
        var data = new TheoryData<string, bool, bool>();
        foreach (var kind in new[] { "open", "completed", "another Task type", "not verified" })
        {
            foreach (var ownRun in new[] { false, true })
            {
                data.Add(kind, ownRun, false);
                data.Add(kind, ownRun, true);
            }
        }

        return data;
    }

    [Theory(DisplayName = "405n must-fire (uac-r2 2026-12-24): an item that is up to date, or is this run's own (a delivery that is repeated), beside the period's Task: the Task answers, and a person is shown the item with the code a confirmation of it answers; the item is not written, for an ordinary run and a check pass")]
    [MemberData(nameof(UpToDateBesideATask))]
    public async Task AnUpToDateItemBesideThePeriodsTask_IsShown(string kind, bool ownRun, bool ordinary)
    {
        var item = await HoldAsync();
        _world.Events.Remove(item.Id); // Out of sight while the period's Task is made, so that both are there.
        (await _world.RunAsync(_world.Make(version: 2).Only(Due), Guid.NewGuid())).Intents!.Single().State.Should().Be(nameof(IntentState.Applied), "the test's premise");
        var task = _world.TaskRow(Due);
        switch (kind)
        {
            case "completed": _world.Write(task, EventStateColumns.StatusCode, new OptionSetValue(EventStatusCode.Completed), RenewalWorld.Person); break;
            case "another Task type":
                _world.Write(task, CreateTaskHandler.TypeCodeColumn, "PAT.OLD.TYPE");
                task.Sealed();
                break;
            case "not verified": _world.Write(task, EngineEventColumns.ContentHash, "sha256:" + new string('f', 64)); break;
        }

        _world.Events.Add(item.Id, item);
        var before = Copy(item);

        var (result, run) = await PassAsync(Held(_world.Make().Only(Due)), ownRun ? "first" : "check-1", ordinary: ordinary);

        (Text(item, EngineEventColumns.RunId) == run.ToString("D")).Should().Be(ownRun, "the test's premise");
        result.State.Should().Be(PlanExecutionState.Executed);
        var outcome = result.Intents!.Single();
        (outcome.State, outcome.Code, outcome.EventId, outcome.LookalikeEventId).Should().Be(kind switch
        {
            "not verified" => (nameof(IntentState.NotChosen), ExecutorCodes.PeriodTaskUnproven, null, task.Id),
            "another Task type" => (nameof(IntentState.NotChosen), ExecutorCodes.PeriodTaskOtherType, null, task.Id),
            _ => (nameof(IntentState.AlreadyApplied), ExecutorCodes.PeriodTaskExists, (Guid?)task.Id, (Guid?)null),
        });
        var shown = kind == "not verified" ? RenewalItemCodes.PeriodTaskUnproven : RenewalItemCodes.PeriodTaskExists;
        Shown(result).Should().Equal((shown, item.Id));
        Untouched(before, item);
        (await ConfirmAsync(item)).Refusal!.ErrorCode.Should().Be(shown);
        Untouched(before, item);
    }

    [Theory(DisplayName = "405n: the period's Tasks cannot be read beside an item that is up to date, or is this run's own: nothing is written, and the evaluation is retried or still owed")]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public async Task AFaultedLookUpBesideAnUpToDateItem_IsRetried(bool ownRun, bool finalDelivery)
    {
        var item = await HoldAsync();
        var plan = Held(_world.Make().Only(Due));
        var before = Copy(item);
        var reads = 0;
        _world.BeforeRead = q => RenewalWorld.NameOf(q) == "tasks" && ++reads == 2 ? throw new TimeoutException("dataverse") : Task.CompletedTask;

        var (result, _) = await PassAsync(plan, ownRun ? "first" : "check-1", finalDelivery, ordinary: true);

        reads.Should().Be(2, "the held items, then the period's Tasks");
        (result.State, result.Code).Should().Be((PlanExecutionState.Failed, ExecutorCodes.PeriodTasksUnread));
        Untouched(before, item);
        _world.Members.Should().BeEmpty();

        _world.BeforeRead = null;
        var (again, _) = await PassAsync(plan, ownRun ? "first" : "check-1", ordinary: true);

        again.Intents!.Single().Should().Match<IntentOutcome>(i =>
            i.State == (ownRun ? nameof(IntentState.AwaitingConfirmation) : nameof(IntentState.AlreadyApplied)) && i.Code == null && i.EventId == item.Id);
        again.Reviews.Should().BeNull("the period has no Task, so there is nothing to show");
    }

    public static TheoryData<string, bool, bool> Reopened()
    {
        var data = new TheoryData<string, bool, bool>();
        foreach (var by in new[] { "a later rule version", "another Action" })
        {
            foreach (var switchedOn in new[] { true, false })
            {
                data.Add(by, switchedOn, false);
                data.Add(by, switchedOn, true);
            }
        }

        return data;
    }

    [Theory(DisplayName = "405n must-fire (uac-r2 2026-12-24): an item that was planned again under another key, closed, and opened again after that plan's Task was made: neither a confirmation nor an evaluation takes the Task for the item because it has the plan's key; the period keeps one due Task, open or completed, in both positions of the renewal switch")]
    [MemberData(nameof(Reopened))]
    public async Task AReopenedItemBesideThePlansOwnTask_IsLeft(string by, bool switchedOn, bool completed)
    {
        _world.SwitchedOn = switchedOn;
        var item = await HoldAsync(version: by == "another Action" ? 3 : 2);
        var plan = _world.Make(action: by == "another Action" ? RenewalWorld.OtherAction : null).Only(Due);
        if (by == "another Action")
        {
            _world.Grant = RenewalWorld.NewGrant;
            plan = _world.Make(action: RenewalWorld.OtherAction).Only(Due);
        }

        await LastPlannedAsync(item, Held(plan), "B");
        Close(item);
        (await _world.RunAsync(plan, Guid.NewGuid())).Intents!.Single().State.Should().Be(nameof(IntentState.Applied), "the test's premise: the plan's own key is free");
        var task = _world.TaskRow(Due);
        Text(task, EngineEventColumns.IntentKey).Should().Be(plan.Plan.Intents.Single().IntentId).And.NotBe(Text(item, EngineEventColumns.IntentKey));
        if (completed)
            _world.Write(task, EventStateColumns.StatusCode, new OptionSetValue(EventStatusCode.Completed), RenewalWorld.Person);
        _world.Write(item, EventStateColumns.StatusCode, new OptionSetValue(EventStatusCode.Draft), RenewalWorld.Person);
        var before = Copy(item);

        var confirmed = await ConfirmAsync(item);

        confirmed.Refusal!.ErrorCode.Should().Be(RenewalItemCodes.PeriodTaskExists);
        Untouched(before, item);

        // Evaluated with nothing changed (the item is up to date), then with another grant date (it is out of date).
        foreach (var grant in new[] { _world.Grant, new LocalDate(2022, 10, 5) })
        {
            _world.Grant = grant;
            plan = _world.Make(action: by == "another Action" ? RenewalWorld.OtherAction : null).Only(Due);
            var (result, _) = await PassAsync(plan, "C " + grant, ordinary: true);

            result.Intents!.Single().Should().Match<IntentOutcome>(i => i.State == nameof(IntentState.AlreadyApplied) && i.Code == ExecutorCodes.PeriodTaskExists && i.EventId == task.Id);
            Shown(result).Should().Equal((RenewalItemCodes.PeriodTaskExists, item.Id));
            Untouched(before, item);
        }

        _world.Members.Should().Equal(Due);
    }

    [Theory(DisplayName = "405n: what the pass that reads the item's version, and the last look before the write, say about the plan and the period is heard: nothing is written")]
    [InlineData("a fact changes before the pass", ExecutorCodes.RenewalSuperseded)]
    [InlineData("an outcome lands before the pass", ExecutorCodes.PeriodSettled)]
    [InlineData("an outcome lands before the write", ExecutorCodes.PeriodSettled)]
    public async Task WhatChangesDuringTheStep_IsHeard(string kind, string code)
    {
        var item = await HoldAsync(raised: true);
        _world.Grant = RenewalWorld.NewGrant;
        var plan = Held(_world.Make().Only(Due));
        var before = Copy(item);
        void Change()
        {
            if (kind == "a fact changes before the pass")
                _world.Grant = new LocalDate(2022, 12, 1);
            else
                SetOutcome(paid: true);
        }

        if (kind == "an outcome lands before the write")
            _world.Lease.Renewed = _ => Change();
        else
            _world.BeforeRead = q =>
            {
                if (RenewalWorld.NameOf(q) == "tasks")
                {
                    _world.BeforeRead = null;
                    Change();
                }

                return Task.CompletedTask;
            };

        var (result, _) = await PassAsync(plan);

        result.Intents!.Single().Should().Match<IntentOutcome>(i => i.State == nameof(IntentState.NotChosen) && i.Code == code);
        Untouched(before, item);
        Shown(result).Should().Equal(code == ExecutorCodes.PeriodSettled ? [(RenewalItemCodes.NotNeeded, item.Id)] : [(ExecutorCodes.RenewalSuperseded, item.Id)]);
    }

    [Theory(DisplayName = "Row 135: the held item of a period whose own row is cancelled is neither updated nor confirmed: nothing of the period is made or claimed, the run says that a person must look, and the item stays as it is")]
    [InlineData(false, true)]
    [InlineData(true, true)]
    [InlineData(false, false)]
    [InlineData(true, false)]
    public async Task AnItemOfACancelledPeriod_IsLeft(bool ordinary, bool switchedOn)
    {
        var item = await HoldAsync(raised: true);
        _world.SwitchedOn = switchedOn;
        _world.Write(_world.Renewal, IpRenewalDecisionRules.OutcomeColumn, new OptionSetValue((int)IpRenewalDecisionRules.OutcomeCancelled));
        _world.Grant = RenewalWorld.NewGrant; // the dates differ: the item of an open period would be updated
        var before = Copy(item);

        var (result, _) = await PassAsync(Held(_world.Make().Only(Raise, Due)), ordinary: ordinary);

        if (switchedOn)
            result.Intents![0].Should().Match<IntentOutcome>(i => i.State == nameof(IntentState.NotChosen) && i.Code == ExecutorCodes.PeriodOutcomeUnknown);
        else
            result.Intents![0].State.Should().Be(nameof(IntentState.HeldNoHandler));
        result.Intents![1].Should().Match<IntentOutcome>(i => i.State == nameof(IntentState.NotChosen) && i.Code == ExecutorCodes.PeriodOutcomeUnknown);
        Untouched(before, item);
        Items().Should().ContainSingle();
        _world.Members.Should().BeEmpty();
        if (switchedOn) // off, the comparison holds back no confirmation, whatever became of the period
        {
            (await ConfirmAsync(item)).Refusal!.ErrorCode.Should().Be(RenewalItemCodes.OutOfDate);
            Untouched(before, item);
        }

        // A check pass whose plan holds nothing of the period shows the item as not updated, never as not needed.
        Shown((await PassAsync(_world.Make().Only(), "check-2")).Result).Should().Equal((ExecutorCodes.HeldItemNotUpdated, item.Id));
    }

    [Theory(DisplayName = "Row 135: the held item of a period after a cancelled one is neither updated nor confirmed, in both positions of the renewal switch: nothing of the period is made, and the run says that a person must look")]
    [InlineData(false, true)]
    [InlineData(true, true)]
    [InlineData(false, false)]
    [InlineData(true, false)]
    public async Task AnItemAfterACancelledPeriod_IsLeft(bool ordinary, bool switchedOn)
    {
        var item = await HoldAsync(raised: true);
        _world.SwitchedOn = switchedOn;
        var four = _world.RenewalOf(4);
        var three = new Entity(four.LogicalName, Spaarke.Dataverse.Ip.IpRenewalRowId.RowIdOf(RenewalWorld.RightId, null, 3)) { RowVersion = "1" };
        foreach (var (column, value) in four.Attributes)
            three[column] = value;
        three["sprk_periodnumber"] = 3;
        three[IpRenewalDecisionRules.OutcomeColumn] = new OptionSetValue((int)IpRenewalDecisionRules.OutcomeCancelled);
        _world.Renewals[three.Id] = three;
        _world.Grant = RenewalWorld.NewGrant; // the dates differ: the item of a period that may be written would be updated
        var before = Copy(item);

        var (result, _) = await PassAsync(Held(_world.Make().Only(Raise, Due)), ordinary: ordinary);

        result.Intents![1].Should().Match<IntentOutcome>(i => i.State == nameof(IntentState.NotChosen) && i.Code == ExecutorCodes.NeighbourOutcomeUnknown);
        Shown(result).Should().Contain((ExecutorCodes.NeighbourOutcomeUnknown, three.Id));
        Untouched(before, item);
        Items().Should().ContainSingle();
        _world.Members.Should().BeEmpty();

        (await ConfirmAsync(item)).Refusal!.ErrorCode.Should().Be(RenewalItemCodes.OutOfDate);
        Untouched(before, item);
    }

    [Theory(DisplayName = "405n: the lease is lost before the write, or the write itself faults: nothing is written, and the pass is retried or still owed")]
    [InlineData("lease", ExecutorCodes.RenewalLeaseUnavailable, false)]
    [InlineData("lease", ExecutorCodes.RenewalLeaseUnavailable, true)]
    [InlineData("write", ExecutorCodes.ClaimFault, false)]
    [InlineData("write", ExecutorCodes.ClaimFault, true)]
    public async Task AFaultInTheStep_WritesNothing(string kind, string code, bool finalDelivery)
    {
        var item = await HoldAsync();
        _world.Grant = RenewalWorld.NewGrant;
        var plan = Held(_world.Make(other: true).Only(Due));
        var before = Copy(item);
        if (kind == "lease")
            _world.Lease.Fails = (what, _) => what == "renew";
        else
            _world.BeforeRead = q => q.EntityName == EngineEventColumns.Table && q.TopCount == 1 ? throw new TimeoutException("dataverse") : Task.CompletedTask;

        var (result, _) = await PassAsync(plan, finalDelivery: finalDelivery);

        (result.State, result.Code).Should().Be((PlanExecutionState.Failed, code));
        Untouched(before, item);
    }

    // ── Every evaluation, not a check pass alone (slice 2g, point 6) ──

    [Theory(DisplayName = "405n must-fire (uac-r2 2026-12-24): run A plans, the facts change, run B updates the item, then A is delivered again, or another run with A's plan: the item keeps B's dates and nothing is made, in both positions of the renewal switch, for an ordinary run and a check pass")]
    [InlineData(true, false)]
    [InlineData(true, true)]
    [InlineData(false, false)]
    [InlineData(false, true)]
    public async Task AnEarlierPlanDeliveredAgain_ChangesNothing(bool switchedOn, bool ordinary)
    {
        _world.SwitchedOn = switchedOn;
        var earlier = Held(_world.Make().Only(Due));
        var item = await HoldAsync();
        _world.Grant = RenewalWorld.NewGrant;
        (await PassAsync(Held(_world.Make().Only(Due)), "B", ordinary: ordinary)).Result.Intents!.Single().Code.Should().Be(ExecutorCodes.HeldItemUpdated, "the test's premise");
        var before = Copy(item);

        foreach (var pass in new[] { "first", "A" })
        {
            var (result, _) = await PassAsync(earlier, pass, ordinary: ordinary);

            result.State.Should().Be(PlanExecutionState.Executed, "another try would say the same");
            result.Intents!.Single().Should().Match<IntentOutcome>(i => i.State == nameof(IntentState.NotChosen) && i.Code == ExecutorCodes.RenewalSuperseded);
            Shown(result).Should().Equal(switchedOn ? [] : [(ExecutorCodes.RenewalSuperseded, item.Id)]);
            Untouched(before, item);
            (Items().Count, _world.Members.Count).Should().Be((1, 0));
        }

        Description(item).Should().Be(Lines);
    }

    [Theory(DisplayName = "405n must-fire (uac-r2 2026-12-24): a run whose plan another planner made, before or after the running one, never updates a held item although the facts are the same: delivered before and again after a run of the running planner updated the item, it leaves the newer dates, and the item is shown")]
    [InlineData(-1, true, false)]
    [InlineData(-1, true, true)]
    [InlineData(-1, false, false)]
    [InlineData(-1, false, true)]
    [InlineData(1, true, true)]
    [InlineData(1, false, false)]
    public async Task AnotherPlannersRun_UpdatesNothing(int offset, bool switchedOn, bool ordinary)
    {
        _world.SwitchedOn = switchedOn;
        var item = await HoldAsync();
        _world.Grant = RenewalWorld.NewGrant;
        var plan = Held(_world.Make().Only(Due));
        var others = plan with
        {
            Plan = plan.Plan with { Intents = [(CreateTaskIntent)plan.Plan.Intents.Single() with { DueDate = new LocalDate(2026, 8, 1) }] },
            Inputs = plan.Inputs! with { PlannerNumber = plan.Inputs.PlannerNumber + offset },
        };
        await LeavesAsync();
        (await PassAsync(plan, "B", ordinary: ordinary)).Result.Intents!.Single().Code.Should().Be(ExecutorCodes.HeldItemUpdated, "the test's premise");

        await LeavesAsync();

        Description(item).Should().Be(Lines);

        async Task LeavesAsync()
        {
            var before = Copy(item);
            var (result, _) = await PassAsync(others, "A", ordinary: ordinary);
            result.State.Should().Be(PlanExecutionState.Executed, "another try would say the same");
            result.Intents!.Single().Should().Match<IntentOutcome>(i => i.State == nameof(IntentState.NotChosen) && i.Code == ExecutorCodes.HeldItemNotUpdated && i.EventId == item.Id);
            Shown(result).Should().Equal((ExecutorCodes.HeldItemNotUpdated, item.Id));
            Untouched(before, item);
        }
    }

    [Theory(DisplayName = "405ah must-fire: a run whose plan was stored under planner 5 is another planner's: it does not update the held item")]
    [InlineData(true, false)]
    [InlineData(true, true)]
    [InlineData(false, false)]
    [InlineData(false, true)]
    public Task ARunOfPlanner5_UpdatesNothing(bool switchedOn, bool ordinary) =>
        AnotherPlannersRun_UpdatesNothing(5 - RenewalInputsFingerprint.PlannerNumber, switchedOn, ordinary);

    [Theory(DisplayName = "405am must-fire: a run whose plan was stored under planner 6 is another planner's: it does not update the held item")]
    [InlineData(true, false)]
    [InlineData(true, true)]
    [InlineData(false, false)]
    [InlineData(false, true)]
    public Task ARunOfPlanner6_UpdatesNothing(bool switchedOn, bool ordinary) =>
        AnotherPlannersRun_UpdatesNothing(6 - RenewalInputsFingerprint.PlannerNumber, switchedOn, ordinary);

    [Theory(DisplayName = "405n must-fire (uac-r2 2026-12-24): what is so now cannot be read before the update: with the renewal switch on it is retried; off, nothing is delayed: the item stays and is shown with that code. The next evaluation updates it")]
    [InlineData(true, false)]
    [InlineData(true, true)]
    [InlineData(false, false)]
    [InlineData(false, true)]
    public async Task WhenNobodyCanCompareNow_TheItemIsNotUpdated(bool switchedOn, bool ordinary)
    {
        _world.SwitchedOn = switchedOn;
        var item = await HoldAsync();
        _world.Grant = RenewalWorld.NewGrant;
        var plan = Held(_world.Make().Only(Due));
        var before = Copy(item);
        var reads = 0;
        _world.AfterInputs = () => ++reads == 2 ? throw new TimeoutException("facts") : Task.CompletedTask; // The read of the update's own pass.

        var (result, _) = await PassAsync(plan, ordinary: ordinary);

        (result.State, result.Code).Should().Be(switchedOn ? (PlanExecutionState.Failed, ExecutorCodes.RenewalInputsUnavailable) : (PlanExecutionState.Executed, null));
        result.Intents!.Single().Should().Match<IntentOutcome>(i => i.Code == ExecutorCodes.RenewalInputsUnavailable && i.State == (switchedOn ? nameof(IntentState.Failed) : nameof(IntentState.NotChosen)));
        Shown(result).Should().Equal(switchedOn ? [] : [(ExecutorCodes.RenewalInputsUnavailable, item.Id)]);
        Untouched(before, item);
        (Items().Count, _world.Members.Count).Should().Be((1, 0));

        _world.AfterInputs = null;
        (await PassAsync(plan, ordinary: ordinary)).Result.Intents!.Single().Code.Should().Be(ExecutorCodes.HeldItemUpdated);
    }

    [Theory(DisplayName = "405n must-fire (uac-r2 2026-12-24): a run that recorded no inputs updates no item and makes nothing beside it: with the renewal switch off the item is shown, on, the whole period is withheld with a code. Switched off and with no open item the Task is made as before")]
    [InlineData(true, false)]
    [InlineData(true, true)]
    [InlineData(false, false)]
    [InlineData(false, true)]
    public async Task ARunWithNoRecordedInputs_UpdatesNothing(bool switchedOn, bool ordinary)
    {
        _world.SwitchedOn = switchedOn;
        var item = await HoldAsync();
        _world.Grant = RenewalWorld.NewGrant;
        var plan = Held(_world.Make().Only(Due)) with { Inputs = null };
        var before = Copy(item);

        var (result, _) = await PassAsync(plan, ordinary: ordinary);

        var code = switchedOn ? ExecutorCodes.RenewalSuperseded : ExecutorCodes.RenewalInputsUnavailable;
        result.State.Should().Be(PlanExecutionState.Executed);
        result.Intents!.Single().Should().Match<IntentOutcome>(i => i.State == nameof(IntentState.NotChosen) && i.Code == code);
        Shown(result).Should().Equal(switchedOn ? [] : [(code, item.Id)]);
        Untouched(before, item);
        (Items().Count, _world.Members.Count).Should().Be((1, 0));

        if (switchedOn)
            return;
        _world.Events.Remove(item.Id);
        (await PassAsync(plan, "next", ordinary: ordinary)).Result.Intents!.Single().State.Should().Be(nameof(IntentState.AwaitingConfirmation));
        Items().Should().ContainSingle();
    }

    [Theory(DisplayName = "405n must-fire (uac-r2 2026-12-24): an item of Action 1 that was last planned by Action 2 of the same right is confirmed by a person: its key and source Action stay, the comparison is the one of Action 2's values, and there is one Task with the new dates, also after both Actions were evaluated again")]
    [InlineData(3, true, true)]
    [InlineData(4, true, true)]
    [InlineData(3, false, true)]
    [InlineData(3, true, false)]
    public async Task AnItemLastPlannedByAnotherAction_IsConfirmed(int version, bool switchedOn, bool ordinary)
    {
        _world.SwitchedOn = switchedOn;
        _world.ActionTypes[RenewalWorld.OtherAction] = "ASSET.RENEWAL.COMPLETED";
        var item = await HoldAsync();
        var (key, before) = (Text(item, EngineEventColumns.IntentKey)!, Copy(item));
        _world.Grant = RenewalWorld.NewGrant;

        var run = await LastPlannedAsync(item, Held(_world.Make(version: version, action: RenewalWorld.OtherAction).Only(Due)), "B");

        (Text(item, EngineEventColumns.RunId), Description(item)).Should().Be((run.ToString("D"), Lines));
        Changed(before, item).Should().NotContain([EngineEventColumns.IntentKey, EngineEventColumns.SourceAction, EngineEventColumns.EngineRight, EngineEventColumns.MemberKey]);
        EngineRowSeal.Verify(item, RenewalWorld.App).Verified!.SourceActionId.Should().Be(RenewalWorld.ActionId);

        var confirmed = await ConfirmAsync(item);

        confirmed.Refusal.Should().BeNull();
        confirmed.Value!.Note.Should().BeNull("what Action 2's run recorded is compared with Action 2's own values");
        (Text(item, EngineEventColumns.IntentKey), item.GetAttributeValue<EntityReference>(EngineEventColumns.SourceAction).Id).Should().Be((key, RenewalWorld.ActionId));
        item.GetAttributeValue<DateTime>(EventStateColumns.DueDate).Should().Be(new DateTime(2026, 9, 1));
        (await Runs().ConfirmerOfAsync(key, CancellationToken.None)).Should().Be(RenewalWorld.Person);
        foreach (var action in new[] { RenewalWorld.ActionId, RenewalWorld.OtherAction })
            (await PassAsync(_world.Make(version: version, action: action).Only(Due), "after", ordinary: ordinary)).Result.State.Should().Be(PlanExecutionState.Executed);
        _world.Members.Should().Equal(Due);
        Items().Should().BeEmpty();
    }

    [Theory(DisplayName = "405ae: the Action an item was made from plans it again in place, also when another Action of the right planned it last; the last plan is believed through its own Action, and the dates that changed are named")]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ItsOwnAction_PlansAnItemAgain_WhoeverPlannedItLast(bool ordinary)
    {
        var item = await HoldAsync();
        _world.Grant = RenewalWorld.NewGrant;
        await LastPlannedAsync(item, Held(_world.Make(action: RenewalWorld.OtherAction).Only(Due)), "B");
        _world.Grant = new LocalDate(2022, 10, 5);

        var (result, _) = await PassAsync(Held(_world.Make().Only(Due)), "C", ordinary: ordinary);

        result.Intents!.Single().Code.Should().Be(ExecutorCodes.HeldItemUpdated);
        Description(item).Should().Be("The dates were updated on 1 January 2026. Due date: 1 September 2026, now 5 October 2026." + Environment.NewLine + Lines);
        (await ConfirmAsync(item)).Refusal.Should().BeNull();
        item.GetAttributeValue<DateTime>(EventStateColumns.DueDate).Should().Be(new DateTime(2026, 10, 5));
    }

    public static TheoryData<string, bool, bool> Differences()
    {
        var data = new TheoryData<string, bool, bool>();
        foreach (var kind in new[] { "an earlier due date", "a later due date", "another final due date", "another type of Action", "another Task type" })
            foreach (var otherMadeIt in new[] { false, true })
                foreach (var ordinary in new[] { false, true })
                    data.Add(kind, otherMadeIt, ordinary);
        return data;
    }

    [Theory(DisplayName = "405ae must-fire (uac-r2 2026-12-24): two Actions of one right are in force and the plan of the one that did not make the item gives it another date, or only another type: the item is not written and no second one is made, it is shown with its own code, and a repeat of the delivery says the same; the Action that made it plans it again in place and the person confirms it. In either order of the two Actions, for an ordinary run and a check pass")]
    [MemberData(nameof(Differences))]
    public async Task APlanOfAnotherActionInForce_NeverRewritesTheItem(string kind, bool otherMadeIt, bool ordinary)
    {
        var (maker, another) = otherMadeIt ? (RenewalWorld.OtherAction, RenewalWorld.ActionId) : (RenewalWorld.ActionId, RenewalWorld.OtherAction);
        if (kind == "another type of Action")
            _world.ActionTypes[another] = "ASSET.RENEWAL.COMPLETED";
        else
            _world.BaseDates[another] = new LocalDate(2022, 6, 2); // equal inputs give an equal plan
        var item = await HoldAsync(action: maker);
        var before = Copy(item);
        var others = Differing(kind, Held(_world.Make(action: another).Only(Due)));

        foreach (var delivery in new[] { "first", "repeated" })
        {
            var (result, _) = await PassAsync(others, "another", ordinary: ordinary);

            result.State.Should().Be(PlanExecutionState.Executed, delivery);
            result.Intents!.Single().Should().Match<IntentOutcome>(i =>
                i.State == nameof(IntentState.NotChosen) && i.Code == "rules.exec.held_item_other_action" && i.EventId == item.Id, delivery);
            Shown(result).Should().Equal(("rules.exec.held_item_other_action", item.Id));
            Untouched(before, item);
        }

        var same = await PassAsync(Held(_world.Make(action: maker).Only(Due)), "again", ordinary: ordinary);
        same.Result.Intents!.Single().Should().Match<IntentOutcome>(i => i.State == nameof(IntentState.AlreadyApplied) && i.EventId == item.Id);
        same.Result.Reviews.Should().BeNull();
        _world.Grant = RenewalWorld.NewGrant;
        (await PassAsync(Held(_world.Make(action: maker).Only(Due)), "changed", ordinary: ordinary)).Result.Intents!.Single().Code.Should().Be(ExecutorCodes.HeldItemUpdated);
        Description(item).Should().Be(Lines);
        Items().Should().ContainSingle();
        (await ConfirmAsync(item)).Refusal.Should().BeNull();
        item.GetAttributeValue<DateTime>(EventStateColumns.DueDate).Should().Be(new DateTime(2026, 9, 1));
        _world.Members.Should().Equal(Due);
    }

    [Theory(DisplayName = "405ae must-not-fire (uac-r2 2026-12-24): the plans of two Actions in force give the item the same dates and types: one item, nothing written and nothing shown, in either order, however often they are evaluated in turn, also when the two Actions have different base dates or the other plan is of a later version of the rule; the item is confirmed into the period's one Task, which keeps the Action it was made from")]
    [InlineData(false, false, 3)]
    [InlineData(false, true, 3)]
    [InlineData(true, false, 3)]
    [InlineData(true, true, 3)]
    [InlineData(false, true, 4)]
    public async Task TwoActionsWithEqualDates_HaveOneItem(bool otherMadeIt, bool ordinary, int version)
    {
        var (maker, another) = otherMadeIt ? (RenewalWorld.OtherAction, RenewalWorld.ActionId) : (RenewalWorld.ActionId, RenewalWorld.OtherAction);
        var item = await HoldAsync(action: maker);
        var before = Copy(item);
        _world.BaseDates[another] = new LocalDate(2022, 6, 2);
        var others = Held(_world.Make(version: version, action: another).Only(Due));

        foreach (var turn in Enumerable.Range(1, 4))
        {
            var (result, _) = await PassAsync(turn % 2 == 1 ? others : Held(_world.Make(action: maker).Only(Due)), "turn-" + turn, ordinary: ordinary);

            result.Intents!.Single().Should().Match<IntentOutcome>(i => i.State == nameof(IntentState.AlreadyApplied) && i.Code == null && i.EventId == item.Id);
            result.Reviews.Should().BeNull();
            Untouched(before, item);
        }

        Items().Should().ContainSingle();
        _world.Members.Should().BeEmpty();

        (await ConfirmAsync(item)).Should().Match<ConfirmResult>(r => r.Refusal == null && r.Value!.Note == null);
        _world.Members.Should().Equal(Due);
        EngineRowSeal.Verify(item, RenewalWorld.App).Verified!.SourceActionId.Should().Be(maker);
    }

    public static TheoryData<string, bool, bool> NoLongerOfNow()
    {
        var data = new TheoryData<string, bool, bool>();
        foreach (var kind in new[] { "a changed fact", "another base date of its Action", "another content of the release", "another planner", "no inputs recorded" })
            foreach (var otherMadeIt in new[] { false, true })
                foreach (var ordinary in new[] { false, true })
                    data.Add(kind, otherMadeIt, ordinary);
        return data;
    }

    [Theory(DisplayName = "405ae must-fire (uac-r2 2026-12-24): the item is no longer what its own Action's evaluation would plan now, and another Action's plan of now meets it, with the same dates or others: nothing is written, no second item is made, it is shown as not updated and its confirmation is refused, in both positions of the renewal switch for the plan; its own Action's next evaluation plans it again, after which it answers for both Actions")]
    [MemberData(nameof(NoLongerOfNow))]
    public async Task AnItemOfAnotherAction_NoLongerOfNow_IsShown(string kind, bool otherMadeIt, bool ordinary)
    {
        var (maker, another) = otherMadeIt ? (RenewalWorld.OtherAction, RenewalWorld.ActionId) : (RenewalWorld.ActionId, RenewalWorld.OtherAction);
        var made = Held(_world.Make(action: maker).Only(Due));
        var item = await HoldAsync(action: maker);
        switch (kind)
        {
            case "a changed fact": _world.Grant = RenewalWorld.NewGrant; break;
            case "another base date of its Action": _world.BaseDates[maker] = new LocalDate(2022, 6, 2); break;
            case "another content of the release": _world.ReleaseHash = "sha256:" + new string('8', 64); break;
            case "another planner": _world.Store(made with { Inputs = made.Inputs! with { PlannerNumber = made.Inputs.PlannerNumber - 1 } }, "first"); break;
            default: _world.Store(made with { Inputs = null }, "first"); break;
        }

        var before = Copy(item);
        var others = Held(_world.Make(action: another).Only(Due));
        foreach (var switchedOn in new[] { true, false })
        {
            _world.SwitchedOn = switchedOn;
            foreach (var pass in new[] { "another", "another", "later" })
            {
                var (result, _) = await PassAsync(others, pass + switchedOn, ordinary: ordinary);

                result.State.Should().Be(PlanExecutionState.Executed);
                result.Intents!.Single().Should().Match<IntentOutcome>(i => i.State == nameof(IntentState.NotChosen) && i.Code == ExecutorCodes.HeldItemNotUpdated && i.EventId == item.Id);
                Shown(result).Should().Equal((ExecutorCodes.HeldItemNotUpdated, item.Id));
                Untouched(before, item);
                Items().Should().ContainSingle();
            }
        }

        _world.SwitchedOn = true;
        (await ConfirmAsync(item)).Refusal!.ErrorCode.Should().Be(RenewalItemCodes.OutOfDate);
        Untouched(before, item);

        (await PassAsync(Held(_world.Make(action: maker).Only(Due)), "own", ordinary: ordinary)).Result.Intents!.Single().Code.Should().Be(ExecutorCodes.HeldItemUpdated);
        var (after, _) = await PassAsync(others, "after", ordinary: ordinary);
        after.Intents!.Single().Should().Match<IntentOutcome>(i => i.State == nameof(IntentState.AlreadyApplied) && i.EventId == item.Id);
        after.Reviews.Should().BeNull();
        (await ConfirmAsync(item)).Refusal.Should().BeNull();
        _world.Members.Should().Equal(Due);
        EngineRowSeal.Verify(item, RenewalWorld.App).Verified!.SourceActionId.Should().Be(maker);
    }

    public static TheoryData<string, bool, bool, bool> OldPlans()
    {
        var data = new TheoryData<string, bool, bool, bool>();
        foreach (var kind in new[] { "a changed fact", "another content of the release", "another planner" })
            foreach (var renewed in new[] { false, true })
                foreach (var switchedOn in new[] { false, true })
                    foreach (var ordinary in new[] { false, true })
                        data.Add(kind, renewed, switchedOn, ordinary);
        return data;
    }

    [Theory(DisplayName = "405ae must-fire (uac-r2 2026-12-24): a plan of another Action that is not of now is delivered, before and after the item's own Action planned it again: it gets the code an update of its own item would have, whatever the dates are, and nothing is written or made; the code is the same in both positions of the renewal switch, and with it on a plan that is out of date does not get as far as the item")]
    [MemberData(nameof(OldPlans))]
    public async Task AnOldPlanOfAnotherAction_SaysThatItIsOld(string kind, bool renewed, bool switchedOn, bool ordinary)
    {
        var item = await HoldAsync();
        var old = Held(_world.Make(action: RenewalWorld.OtherAction).Only(Due));
        switch (kind)
        {
            case "a changed fact": _world.Grant = RenewalWorld.NewGrant; break;
            case "another content of the release": _world.ReleaseHash = "sha256:" + new string('8', 64); break;
            default: old = old with { Inputs = old.Inputs! with { PlannerNumber = old.Inputs.PlannerNumber - 1 } }; break;
        }

        if (renewed && kind != "another planner")
            (await PassAsync(Held(_world.Make().Only(Due)), "own", ordinary: ordinary)).Result.Intents!.Single().Code.Should().Be(ExecutorCodes.HeldItemUpdated, "the test's premise");
        _world.SwitchedOn = switchedOn;
        var before = Copy(item);
        var code = kind == "another planner" ? ExecutorCodes.HeldItemNotUpdated : ExecutorCodes.RenewalSuperseded;

        foreach (var delivery in new[] { "first", "repeated" })
        {
            var (result, _) = await PassAsync(old, "old", ordinary: ordinary);

            result.State.Should().Be(PlanExecutionState.Executed, delivery);
            result.Intents!.Single().Should().Match<IntentOutcome>(i => i.State == nameof(IntentState.NotChosen) && i.Code == code, delivery);
            Shown(result).Should().Equal(switchedOn && kind != "another planner" ? [] : [(code, item.Id)]);
            Untouched(before, item);
            Items().Should().ContainSingle();
        }
    }

    [Theory(DisplayName = "405ae (uac-r2 2026-12-24): a plan of another Action that is not of now gets its own code also when the period has its Task beside the item, as an update of its own item would; the plan of now gets the Task's")]
    [InlineData(false)]
    [InlineData(true)]
    public async Task AnOldPlanOfAnotherAction_BesideThePeriodsTask(bool ordinary)
    {
        var item = await HoldAsync();
        _world.Events.Remove(item.Id); // Out of sight while the period's Task is made, so that both are there.
        await _world.RunAsync(_world.Make(version: 2).Only(Due), Guid.NewGuid());
        _world.Events.Add(item.Id, item);
        var old = Held(_world.Make(action: RenewalWorld.OtherAction).Only(Due));
        _world.Grant = RenewalWorld.NewGrant;
        _world.SwitchedOn = false;
        var before = Copy(item);

        var (result, _) = await PassAsync(old, "old", ordinary: ordinary);
        var (now, _) = await PassAsync(Held(_world.Make(action: RenewalWorld.OtherAction).Only(Due)), "now", ordinary: ordinary);

        result.Intents!.Single().Code.Should().Be(ExecutorCodes.RenewalSuperseded);
        Shown(result).Should().Equal((ExecutorCodes.RenewalSuperseded, item.Id));
        now.Intents!.Single().Should().Match<IntentOutcome>(i => i.Code == ExecutorCodes.PeriodTaskExists && i.EventId == _world.TaskRow(Due).Id);
        Shown(now).Should().Equal((RenewalItemCodes.PeriodTaskExists, item.Id));
        Untouched(before, item);
    }

    [Theory(DisplayName = "405ae must-fire (uac-r2 2026-12-24): a plan that is not of now meets its own item and one of another Action, which is not of now either: both are shown with the code of the plan, and neither is written")]
    [InlineData(false)]
    [InlineData(true)]
    public async Task AnOldPlan_MeetsAnItemOfEachAction(bool ordinary)
    {
        var others = await HoldAsync(action: RenewalWorld.OtherAction);
        var own = await HoldAsync(beside: true);
        var old = Held(_world.Make(version: 4).Only(Due));
        _world.Grant = RenewalWorld.NewGrant;
        _world.SwitchedOn = false;
        var before = (Own: Copy(own), Others: Copy(others));

        var (result, _) = await PassAsync(old, "old", ordinary: ordinary);

        result.Intents!.Single().Should().Match<IntentOutcome>(i => i.State == nameof(IntentState.NotChosen) && i.Code == ExecutorCodes.RenewalSuperseded);
        Shown(result).Should().BeEquivalentTo([(ExecutorCodes.RenewalSuperseded, own.Id), (ExecutorCodes.RenewalSuperseded, others.Id)]);
        Untouched(before.Own, own);
        Untouched(before.Others, others);
    }

    [Theory(DisplayName = "405ae must-fire (uac-r2 2026-12-24): whether the item of another Action is still of now cannot be read: with the renewal switch on it is retried; off, nothing is delayed and the item is shown with that code. It is never taken for of now")]
    [InlineData(true, false)]
    [InlineData(true, true)]
    [InlineData(false, false)]
    [InlineData(false, true)]
    public async Task WhenAnotherActionsItemCannotBeCompared_NothingIsSaidOfIt(bool switchedOn, bool ordinary)
    {
        _world.SwitchedOn = switchedOn;
        var item = await HoldAsync(action: RenewalWorld.OtherAction);
        var plan = Held(_world.Make().Only(Due));
        var before = Copy(item);
        var reads = 0;
        _world.AfterInputs = () => ++reads == 2 ? throw new TimeoutException("facts") : Task.CompletedTask; // The read after the run's own.

        var (result, _) = await PassAsync(plan, ordinary: ordinary);

        (result.State, result.Code).Should().Be(switchedOn ? (PlanExecutionState.Failed, ExecutorCodes.RenewalInputsUnavailable) : (PlanExecutionState.Executed, null));
        result.Intents!.Single().Should().Match<IntentOutcome>(i => i.Code == ExecutorCodes.RenewalInputsUnavailable && i.State == (switchedOn ? nameof(IntentState.Failed) : nameof(IntentState.NotChosen)));
        Shown(result).Should().Equal(switchedOn ? [] : [(ExecutorCodes.RenewalInputsUnavailable, item.Id)]);
        Untouched(before, item);
        Items().Should().ContainSingle();

        (await PassAsync(plan, ordinary: ordinary)).Result.Intents!.Single().State.Should().Be(nameof(IntentState.AlreadyApplied));
    }

    [Theory(DisplayName = "405ae must-fire (uac-r2 2026-12-24): the Action an item was made from is about another right now: the other Action's evaluation makes the period's own item, and the old one is shown in every run that reads it, once a run, and never written; its confirmation is refused in both positions of the renewal switch and it is no change to accept; the new item is confirmed into the one Task")]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public async Task AnItemWhoseActionMoved_IsShownInEveryRun(bool switchedOn, bool ordinary)
    {
        var old = await HoldAsync(action: RenewalWorld.OtherAction);
        Move(RenewalWorld.OtherAction);
        _world.SwitchedOn = switchedOn;
        var before = Copy(old);
        var plan = Held(_world.Make().Only(Due));

        foreach (var (pass, state) in new[] { ("B", IntentState.AwaitingConfirmation), ("B", IntentState.AwaitingConfirmation), ("C", IntentState.AlreadyApplied), ("D", IntentState.AlreadyApplied) })
        {
            var (result, _) = await PassAsync(plan, pass, ordinary: ordinary);

            result.Intents!.Single().Should().Match<IntentOutcome>(i => i.State == state.ToString() && i.Code == null && i.EventId != old.Id && i.EventId != null, pass);
            Shown(result).Should().Equal(("rules.exec.held_item_action_moved", old.Id));
            Untouched(before, old);
            Items().Should().HaveCount(2);
        }

        (await ConfirmAsync(old)).Refusal!.ErrorCode.Should().Be(ClosureCodes.RightLinkMismatch);
        (await AcceptAsync(old)).Should().Match<FieldWriteResult>(r => r.Outcome == FieldWriteOutcome.Refused && r.Code == AcceptHeldChangeService.NotAHeldChangeCode);
        Untouched(before, old);

        var own = Items().Single(i => i.Id != old.Id);
        (await ConfirmAsync(own)).Refusal.Should().BeNull();
        _world.Members.Should().Equal(Due);
        var (after, _) = await PassAsync(plan, "after", ordinary: ordinary);
        after.Intents!.Single().EventId.Should().Be(own.Id);
        Shown(after).Should().Equal((ExecutorCodes.HeldItemActionMoved, old.Id));
        Untouched(before, old);
    }

    [Theory(DisplayName = "405ae must-fire: a check pass shows the item of a moved Action also when the period has an outcome, and when its plan holds nothing of the period, once and with the same code")]
    [InlineData("settled")]
    [InlineData("not planned")]
    public async Task AnItemWhoseActionMoved_IsShownWhateverBecameOfThePeriod(string kind)
    {
        var old = await HoldAsync(action: RenewalWorld.OtherAction, raised: true);
        Move(RenewalWorld.OtherAction);
        if (kind == "settled")
            SetOutcome(paid: true);
        var before = Copy(old);

        var (result, _) = await PassAsync(kind == "settled" ? Held(_world.Make().Only(Due)) : _world.Make().Only());

        if (kind == "settled")
            result.Intents!.Single().Code.Should().Be(ExecutorCodes.PeriodSettled);
        Shown(result).Should().Equal((ExecutorCodes.HeldItemActionMoved, old.Id));
        Untouched(before, old);
        Items().Should().ContainSingle();
    }

    [Theory(DisplayName = "405ae must-not-fire: a moved Action's item that a person closed is not shown, and one whose seal does not verify is not judged by its Action: it stands in the way as any unverified row")]
    [InlineData("closed", false)]
    [InlineData("closed", true)]
    [InlineData("not verified", false)]
    [InlineData("not verified", true)]
    public async Task AMovedActionsRow_ThatIsNoOpenVerifiedItem_IsNotShownAsMoved(string kind, bool ordinary)
    {
        var old = await HoldAsync(action: RenewalWorld.OtherAction);
        Move(RenewalWorld.OtherAction);
        if (kind == "closed")
            Close(old);
        else
            _world.Write(old, EngineEventColumns.ContentHash, "sha256:" + new string('f', 64));
        var before = Copy(old);

        var (result, _) = await PassAsync(Held(_world.Make().Only(Due)), ordinary: ordinary);

        result.Reviews.Should().BeNull();
        result.Intents!.Single().Should().Match<IntentOutcome>(i => kind == "closed"
            ? i.State == nameof(IntentState.AwaitingConfirmation) && i.EventId != old.Id
            : i.State == nameof(IntentState.NotChosen) && i.Code == ExecutorCodes.PeriodTaskUnproven && i.LookalikeEventId == old.Id);
        Untouched(before, old);
        Items().Should().HaveCount(kind == "closed" ? 2 : 1);
    }

    [Theory(DisplayName = "405ae: what a person is shown for an item of a moved Action: a reader of the Action gets the code and the way out (task 405ag); any other reader gets those of an item that was not updated, with no word of an Action")]
    [InlineData(true)]
    [InlineData(false)]
    public void WhatAReaderOfAMovedItemIsShown(bool mayReadAction)
    {
        var (code, text) = ExecutorCodes.ActionMovedShown(item: true, ipAction: false, mayReadAction);

        code.Should().Be(mayReadAction ? "rules.exec.held_item_action_moved" : ExecutorCodes.HeldItemNotUpdated);
        text.Should().NotContainEquivalentOf("delete");
        text.Contains("Move the Action back", StringComparison.Ordinal).Should().Be(mayReadAction);
        text.Contains("Action", StringComparison.OrdinalIgnoreCase).Should().Be(mayReadAction);
    }

    [Theory(DisplayName = "405ae must-fire (uac-r2 2026-12-24): the item's own Action was deleted, which empties the item's link: a plan of another Action writes nothing on the item and makes nothing beside it, the period says that a row of it is not verified, and a confirmation is refused; once the item is deleted, the next plan of the other Action makes the period's item, which is confirmed into the one Task")]
    [InlineData(false)]
    [InlineData(true)]
    public async Task AnItemWhoseOwnActionWasDeleted_IsLeft_UntilItIsDeleted(bool ordinary)
    {
        var item = await HoldAsync();
        _world.Events.Remove(RenewalWorld.ActionId);
        item[EngineEventColumns.SourceAction] = null;
        _world.Grant = RenewalWorld.NewGrant;
        var before = Copy(item);
        var others = Held(_world.Make(action: RenewalWorld.OtherAction).Only(Due));

        foreach (var pass in new[] { "B", "B", "C" })
        {
            var (result, _) = await PassAsync(others, pass, ordinary: ordinary);

            result.Intents!.Single().Should().Match<IntentOutcome>(i => i.State == nameof(IntentState.NotChosen) && i.Code == ExecutorCodes.PeriodTaskUnproven);
            Untouched(before, item);
            Items().Should().ContainSingle();
        }

        (await ConfirmAsync(item)).Refusal!.Should().Match<ClosureRefusal>(r => r.ErrorCode == ClosureCodes.NoSourceAction && r.Detail == ClosureService.NoSourceActionText);
        Untouched(before, item);
        _world.Events.Remove(item.Id);

        var (made, _) = await PassAsync(others, "D", ordinary: ordinary);

        made.Intents!.Single().State.Should().Be(nameof(IntentState.AwaitingConfirmation));
        var taken = Items().Should().ContainSingle().Subject;
        EngineRowSeal.Verify(taken, RenewalWorld.App).Verified!.SourceActionId.Should().Be(RenewalWorld.OtherAction);
        (await ConfirmAsync(taken)).Refusal.Should().BeNull();
        taken.GetAttributeValue<DateTime>(EventStateColumns.DueDate).Should().Be(new DateTime(2026, 9, 1));
        _world.Members.Should().Equal(Due);
    }

    [Theory(DisplayName = "405ae: the period has an item of each of two Actions: the Action that is evaluated updates its own, and the other's is not written; it is shown as not updated when it is no longer of now, and with the code of another Action when it is of now and has another date")]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public async Task AnItemOfEachAction_TheOwnIsUpdated(bool otherIsOfNow, bool ordinary)
    {
        var own = await HoldAsync();
        if (otherIsOfNow)
            _world.Grant = RenewalWorld.NewGrant;
        _world.Events.Remove(own.Id); // Out of sight while the other Action's item is made, so that both are there.
        var plan = Held(_world.Make(action: RenewalWorld.OtherAction).Only(Due));
        await PassAsync(otherIsOfNow ? Differing("a later due date", plan) : plan, "other", ordinary: true);
        var others = Items().Single();
        _world.Events.Add(own.Id, own);
        _world.Grant = RenewalWorld.NewGrant;
        var before = Copy(others);

        var (result, _) = await PassAsync(Held(_world.Make().Only(Due)), "again", ordinary: ordinary);

        result.Intents!.Single().Should().Match<IntentOutcome>(i => i.Code == ExecutorCodes.HeldItemUpdated && i.EventId == own.Id);
        Shown(result).Should().Equal((otherIsOfNow ? ExecutorCodes.HeldItemOtherAction : ExecutorCodes.HeldItemNotUpdated, others.Id));
        Untouched(before, others);
    }

    [Theory(DisplayName = "405ae: the period has its Task beside the item of another Action whose dates differ: the Task answers and the item is shown for that, and when the period's Tasks cannot be read it is retried; the item is not written")]
    [InlineData(false)]
    [InlineData(true)]
    public async Task AnItemOfAnotherActionBesideThePeriodsTask_IsShownForThat(bool ordinary)
    {
        var item = await HoldAsync(action: RenewalWorld.OtherAction);
        _world.Events.Remove(item.Id); // Out of sight while the period's Task is made, so that both are there.
        (await _world.RunAsync(_world.Make(version: 2).Only(Due), Guid.NewGuid())).Intents!.Single().State.Should().Be(nameof(IntentState.Applied), "the test's premise");
        _world.Events.Add(item.Id, item);
        _world.Grant = RenewalWorld.NewGrant;
        var before = Copy(item);
        var reads = 0;
        _world.BeforeRead = q => RenewalWorld.NameOf(q) == "tasks" && ++reads == 2 ? throw new TimeoutException("dataverse") : Task.CompletedTask;

        (await PassAsync(Held(_world.Make().Only(Due)), ordinary: ordinary)).Result.Code.Should().Be(ExecutorCodes.PeriodTasksUnread);
        _world.BeforeRead = null;
        var (result, _) = await PassAsync(Held(_world.Make().Only(Due)), ordinary: ordinary);

        result.Intents!.Single().Should().Match<IntentOutcome>(i => i.Code == ExecutorCodes.PeriodTaskExists && i.EventId == _world.TaskRow(Due).Id);
        Shown(result).Should().Equal((RenewalItemCodes.PeriodTaskExists, item.Id));
        Untouched(before, item);
    }

    [Theory(DisplayName = "405ae must-fire (uac-r2 2026-12-24): what a person is shown for an item of another Action: only a reader of both Actions gets the code and the words that name another Action, and only for an earlier due date the two dates; any other reader gets those of an item that was not updated, with no date and no word of an Action")]
    [InlineData(true, "2026-08-01", true)]
    [InlineData(true, "2026-10-01", false)]
    [InlineData(true, "2026-09-01", false)]
    [InlineData(true, null, false)]
    [InlineData(false, "2026-08-01", false)]
    [InlineData(false, "2026-10-01", false)]
    public void WhatAReaderIsShown(bool mayReadBoth, string? other, bool names)
    {
        var otherDue = other is null ? (DateOnly?)null : DateOnly.ParseExact(other, "yyyy-MM-dd", CultureInfo.InvariantCulture);

        var (code, text) = ExecutorCodes.OtherActionShown(mayReadBoth, new DateOnly(2026, 9, 1), otherDue);

        code.Should().Be(mayReadBoth ? ExecutorCodes.HeldItemOtherAction : ExecutorCodes.HeldItemNotUpdated);
        text.Contains("Action", StringComparison.OrdinalIgnoreCase).Should().Be(mayReadBoth);
        text.Contains("earlier due date: 1 August 2026. This item is due on 1 September 2026.", StringComparison.Ordinal).Should().Be(names);
        text.Any(char.IsDigit).Should().Be(names);
        if (!mayReadBoth)
            text.Should().Be(ExecutorCodes.HeldItemNotUpdatedText);
    }

    [Theory(DisplayName = "405n must-fire (uac-r2 2026-12-24): the plan of an item is believed only when its own source Action and its run's Action are both read as Actions of its right and the run row is that run: otherwise the item is left and shown, no second one is made, and a confirmation is refused. An item whose Action has no right any more says so (task 405ag)")]
    [InlineData("the item's Action is gone")]
    [InlineData("the item's Action names no right")]
    [InlineData("the run's Action is gone")]
    [InlineData("the run's Action names no right")]
    [InlineData("the run's Action is about another right")]
    [InlineData("the item names a run of another right")]
    public async Task AnItemWhoseActionsAreNotOfItsRight_IsLeft(string kind)
    {
        var item = await HoldAsync(action: kind.StartsWith("the item's", StringComparison.Ordinal) ? RenewalWorld.OtherAction : null);
        _world.Grant = RenewalWorld.NewGrant;
        if (kind.StartsWith("the run's", StringComparison.Ordinal))
            await LastPlannedAsync(item, Held(_world.Make(action: RenewalWorld.OtherAction).Only(Due)), "B");
        if (kind.EndsWith("is gone", StringComparison.Ordinal))
            _world.Events.Remove(RenewalWorld.OtherAction);
        else if (kind.EndsWith("names no right", StringComparison.Ordinal))
            _world.Events[RenewalWorld.OtherAction].Attributes.Remove(EngineEventRegardingLock.RightColumn);
        else if (kind == "the run's Action is about another right")
            _world.Events[RenewalWorld.OtherAction][EngineEventRegardingLock.RightColumn] = new EntityReference("sprk_ipright", RenewalWorld.OtherRight);
        else // The run's Action is about the item's right now; the run itself was made for another one.
        {
            var other = _world.Store(Held(_world.Make(action: RenewalWorld.OtherAction).Only(Due)), "B", right: RenewalWorld.OtherRight);
            _world.Write(item, EngineEventColumns.RunId, other.ToString("D")); // The plan of a run is believed for an item of the run's own right.
            EngineRowSeal.Verify(item, RenewalWorld.App).Verified.Should().NotBeNull("the test's premise");
        }

        _world.Grant = new LocalDate(2022, 10, 5);
        var before = Copy(item);

        var (result, _) = await PassAsync(Held(_world.Make(version: 4).Only(Due)), "C", ordinary: true);

        var code = kind == "the item's Action names no right" ? ExecutorCodes.ActionWithoutRight : ExecutorCodes.HeldItemNotUpdated;
        result.Intents!.Single().Should().Match<IntentOutcome>(i => i.State == nameof(IntentState.NotChosen) && i.Code == code && i.EventId == item.Id);
        Shown(result).Should().Equal((code, item.Id));
        Untouched(before, item);
        Items().Should().ContainSingle();
        if (kind.StartsWith("the item's", StringComparison.Ordinal))
            return; // The confirmation's own check of the source Action answers before the plan is read.
        (await ConfirmAsync(item)).Refusal!.ErrorCode.Should().Be(ClosureCodes.PlanUntrusted);
        Untouched(before, item);
    }

    [Theory(DisplayName = "405n (uac-r2 2026-12-24): whether the item's own Action is in force cannot be read, when the items are looked up, when the item is judged or when its own inputs are compared: that is never taken for not in force, nothing is written or made, and it is retried; for an ordinary run and a check pass")]
    [InlineData(false, 1, true)]
    [InlineData(true, 1, true)]
    [InlineData(false, 2, true)]
    [InlineData(true, 2, true)]
    [InlineData(false, 1, false)]
    [InlineData(false, 2, false)]
    [InlineData(false, 3, false, ExecutorCodes.RenewalInputsUnavailable)]
    [InlineData(false, 4, false)]
    public async Task AnOwnActionThatCannotBeRead_IsRetried(bool finalDelivery, int read, bool ordinary, string code = ExecutorCodes.PeriodTasksUnread)
    {
        var item = await HoldAsync(action: RenewalWorld.OtherAction);
        _world.Grant = RenewalWorld.NewGrant;
        var plan = Held(_world.Make().Only(Due));
        var before = Copy(item);
        var asked = 0;
        _world.BeforeRow = (table, id) => id == RenewalWorld.OtherAction && ++asked == read ? throw new TimeoutException("dataverse") : Task.CompletedTask;

        var (result, _) = await PassAsync(plan, finalDelivery: finalDelivery, ordinary: ordinary);

        asked.Should().BeGreaterThanOrEqualTo(read, "the test's premise");
        (result.State, result.Code).Should().Be((PlanExecutionState.Failed, code));
        Untouched(before, item);
        Items().Should().ContainSingle();
    }

    [Theory(DisplayName = "405n (uac-r2 2026-12-24): the slot of an ordinary run is what the run recorded about its own plan: an open item of another slot's rule, or of any other rule when nothing was recorded, is not touched and the Task is made; one of the same slot's rule is shown and nothing is made")]
    [InlineData("another slot")]
    [InlineData("not in the record")]
    [InlineData("nothing recorded")]
    [InlineData("the same slot")]
    public async Task TheSlot_IsTheOneTheRunRecorded(string kind)
    {
        _world.SwitchedOn = kind != "nothing recorded";
        var item = await HoldOtherRuleAsync();
        var before = Copy(item);
        var plan = Held(_world.Make().Only(Due));
        plan = kind switch
        {
            "nothing recorded" => plan with { Inputs = null },
            "not in the record" => plan,
            _ => plan with { Inputs = Also(plan.Inputs!, "OTHER", kind == "the same slot" ? null : "ANOTHER") },
        };

        var (result, _) = await PassAsync(plan, "second", ordinary: true);

        Untouched(before, item);
        if (kind == "the same slot")
        {
            result.Intents!.Single().Should().Match<IntentOutcome>(i => i.State == nameof(IntentState.NotChosen) && i.Code == ExecutorCodes.HeldItemNotUpdated && i.EventId == item.Id);
            Shown(result).Should().Equal((ExecutorCodes.HeldItemNotUpdated, item.Id));
            Items().Should().ContainSingle();
            return;
        }

        result.Intents!.Single().Should().Match<IntentOutcome>(i => i.State == nameof(IntentState.AwaitingConfirmation) && i.Code == null && i.EventId != item.Id);
        Shown(result).Should().BeEmpty();
        Items().Should().HaveCount(2);
    }

    [Theory(DisplayName = "405n must-not-fire: two rules of one slot plan a Task of the same member: each is held once, in the first evaluation and after it, and each item is updated by its own rule's Task")]
    [InlineData(false)]
    [InlineData(true)]
    public async Task TwoRulesOfOneSlot_HaveAnItemEach(bool ordinary)
    {
        RenewalWorld.MadePlan Both()
        {
            var one = Held(_world.Make().Only(Due));
            return one with { Plan = one.Plan with { Intents = [.. one.Plan.Intents, .. Under("OTHER", one).Plan.Intents] }, Inputs = Also(one.Inputs!, "OTHER", null) };
        }

        var both = new RenewalCheckPeriod(Raise, [RenewalWorld.RuleKey, "OTHER"]);
        foreach (var pass in new[] { "first", "second" })
        {
            var (result, _) = await PassAsync(Both(), pass, ordinary: ordinary, only: both);
            result.Intents!.Select(i => i.Code).Should().Equal(null, null);
            result.Reviews.Should().BeNull();
            Items().Select(i => Text(i, EngineEventColumns.RuleKey)).Should().Equal(RenewalWorld.RuleKey, "OTHER");
        }

        _world.Grant = RenewalWorld.NewGrant;
        (await PassAsync(Both(), "third", ordinary: ordinary, only: both)).Result.Intents!.Select(i => i.Code).Should().Equal(ExecutorCodes.HeldItemUpdated, ExecutorCodes.HeldItemUpdated);
        Items().Select(Description).Should().Equal(Lines, Lines);
    }

    [Fact(DisplayName = "405n (uac-r2 2026-12-24): an item is judged for its own member: the period's other Tasks are made, and a fault later in the plan leaves the update as it is; the retry writes the item no second time")]
    public async Task TheOtherTasksOfThePeriod_GoOn()
    {
        var item = await HoldAsync();
        _world.Grant = RenewalWorld.NewGrant;
        var plan = _world.Make().Only(Due, "period:4/grace");
        _world.BeforeCreate = _ => throw new TimeoutException("dataverse");

        var (first, run) = await PassAsync(plan, "B", ordinary: true);

        first.State.Should().Be(PlanExecutionState.Failed);
        Text(item, EngineEventColumns.RunId).Should().Be(run.ToString("D"), "the update is not taken back");
        var version = item.RowVersion;
        _world.BeforeCreate = null;
        var (second, _) = await PassAsync(plan, "B", ordinary: true);
        second.Intents!.Select(i => i.State).Should().Equal(nameof(IntentState.AwaitingConfirmation), nameof(IntentState.Applied));
        item.RowVersion.Should().Be(version);

        _world.Runs.Clear(); // The item's plan cannot be read any more.
        var (third, _) = await PassAsync(_world.Make(version: 4).Only(Due, Instruction), "C", ordinary: true);
        third.Intents!.Select(i => i.Code).Should().Equal([null, ExecutorCodes.HeldItemNotUpdated], "the instruction Task comes first in the plan");
        _world.Members.Should().BeEquivalentTo("period:4/grace", Instruction);
    }

    [Theory(DisplayName = "405n must-fire (uac-r2 2026-12-24): undoing the completion Action whose run the item names lists what that Action made and not the item, which is the first Action's; so after an ordinary run and after a check pass")]
    [InlineData(false)]
    [InlineData(true)]
    public async Task UndoingTheRunTheItemNames_LeavesTheItem(bool ordinary)
    {
        var item = await HoldAsync();
        _world.Grant = RenewalWorld.NewGrant;
        var completion = EventOutcomeTestData.EngineRow(RenewalWorld.OtherAction,
            (EngineEventColumns.SourceAction, new EntityReference(EngineEventColumns.Table, RenewalWorld.ActionId)),
            (EngineEventRegardingLock.RightColumn, new EntityReference("sprk_ipright", RenewalWorld.RightId)),
            (EngineEventColumns.EngineRight, new EntityReference("sprk_ipright", RenewalWorld.RightId)),
            ("createdby", new EntityReference("systemuser", RenewalWorld.App)), ("modifiedby", new EntityReference("systemuser", RenewalWorld.App)));
        completion.RowVersion = "50";
        _world.Events[RenewalWorld.OtherAction] = completion.Sealed();
        var plan = _world.Make(action: RenewalWorld.OtherAction).Only(Instruction, Due);
        _world.Store(plan, EvaluateActionJobHandler.DefaultPassKey);
        await LastPlannedAsync(item, plan, EvaluateActionJobHandler.DefaultPassKey);
        var (result, _) = await PassAsync(plan, ordinary ? EvaluateActionJobHandler.DefaultPassKey : "check-1", ordinary: ordinary);
        result.Intents!.Select(i => i.EventId).Should().Equal([_world.TaskRow(Instruction).Id, item.Id], "the test's premise");
        var made = _world.TaskRow(Instruction);
        made[EngineEventCreator.RegardingEventColumn] = new EntityReference(EngineEventColumns.Table, RenewalWorld.OtherAction);

        var decision = await new UndoService(_world.Entities.Object, Runs(), Microsoft.Extensions.Logging.Abstractions.NullLogger<UndoService>.Instance)
            .DecideAsync(RenewalWorld.OtherAction, RenewalWorld.RightId, CancellationToken.None);

        decision.State.Should().Be(UndoState.Ready, decision.Code);
        decision.Rows.Should().Equal(made.Id);
        decision.Touched.Should().BeEmpty();
        item.GetAttributeValue<EntityReference>(EngineEventColumns.SourceAction).Id.Should().Be(RenewalWorld.ActionId);
    }

    // ── A later version, and an item a person closed ──

    [Theory(DisplayName = "405n: an item of a later rule version than the one in force is not updated and is one lasting review item; when a person closes it, the next evaluation makes the period's item under the version in force")]
    [InlineData(false)]
    [InlineData(true)]
    public async Task AnItemOfALaterVersion_IsShown_AndClosingItIsNoOutcome(bool ordinary)
    {
        var item = await HoldAsync(version: 5);
        _world.Grant = RenewalWorld.NewGrant;
        var before = Copy(item);
        var plan = Held(_world.Make(version: 4).Only(Due));

        foreach (var pass in new[] { "check-1", "check-2" })
        {
            var (result, _) = await PassAsync(plan, pass, ordinary: ordinary);
            result.Intents!.Single().Should().Match<IntentOutcome>(i => i.State == nameof(IntentState.NotChosen) && i.Code == "rules.exec.held_item_newer_version" && i.EventId == item.Id);
            Shown(result).Should().Equal((ExecutorCodes.HeldItemNewerVersion, item.Id));
            Untouched(before, item);
            Items().Should().ContainSingle();
        }

        _world.Write(item, EventStateColumns.StatusCode, new OptionSetValue(EventStatusCode.Closed), RenewalWorld.Person);
        var (next, run) = await PassAsync(plan, "check-3", ordinary: ordinary);

        next.Intents!.Single().Should().Match<IntentOutcome>(i => i.State == nameof(IntentState.AwaitingConfirmation) && i.Code == null && i.EventId != item.Id);
        var made = Items().Single(i => i.Id != item.Id);
        (Text(made, EngineEventColumns.RuleVersion), Text(made, EngineEventColumns.RunId)).Should().Be(("4", run.ToString("D")));
        next.Reviews.Should().BeNull("a closed item is not shown again");
    }

    [Theory(DisplayName = "405n must-fire (uac-r2 2026-12-24): the period is not planned, a person closes its item, and the period is planned again under the same release, from the same facts or from others: the period is shown as blocked by the closed item, never as already applied; once the item is deleted the next evaluation, ordinary or a check pass, makes the Task, once")]
    [InlineData(false, ContentGate.Confirm, false)]
    [InlineData(false, ContentGate.Auto, false)]
    [InlineData(true, ContentGate.Confirm, false)]
    [InlineData(true, ContentGate.Auto, false)]
    [InlineData(false, ContentGate.Confirm, true)]
    [InlineData(false, ContentGate.Auto, true)]
    [InlineData(true, ContentGate.Confirm, true)]
    [InlineData(true, ContentGate.Auto, true)]
    public async Task APeriodBlockedByAClosedItem_IsShown_UntilTheItemIsDeleted(bool otherFacts, ContentGate gate, bool ordinary)
    {
        var item = await HoldAsync();
        var (off, _) = await PassAsync(_world.Make().Only(), "check-1");
        Shown(off).Should().Equal(("rules.renewal.held_item_not_planned", item.Id));
        Close(item);
        if (otherFacts)
            _world.Grant = RenewalWorld.NewGrant;
        var before = Copy(item);

        foreach (var pass in new[] { "check-2", "check-3" })
        {
            var (blocked, _) = await PassAsync(Held(_world.Make().Only(Due), gate: gate), pass, ordinary: ordinary);

            blocked.State.Should().Be(PlanExecutionState.Executed);
            blocked.Intents!.Single().Should().Match<IntentOutcome>(i => i.State == nameof(IntentState.NotChosen) && i.Code == "rules.exec.period_blocked_by_closed_item" && i.EventId == item.Id);
            Shown(blocked).Should().Equal((ExecutorCodes.PeriodBlockedByClosedItem, item.Id));
            Untouched(before, item);
            (Items().Count, _world.Members.Count).Should().Be((1, 0));
        }

        _world.Events.Remove(item.Id);
        foreach (var pass in new[] { "check-4", "check-5" })
        {
            (await PassAsync(Held(_world.Make().Only(Due), gate: gate), pass, ordinary: ordinary)).Result.Reviews.Should().BeNull();
            (Items().Count, _world.Members.Count).Should().Be(gate == ContentGate.Auto ? (0, 1) : (1, 0));
        }
    }

    [Theory(DisplayName = "405d: a held Task closed by hand while its period was at the limit; the reinstatement is then no longer there: nothing is created and the closed item is shown in every evaluation, until it is deleted; the next evaluation then plans the period. A plan of another rule version is not blocked")]
    [InlineData(true, false)]
    [InlineData(true, true)]
    [InlineData(false, false)]
    [InlineData(false, true)]
    public async Task ClosedAtTheLimit_ThenAboveIt_IsShown_UntilTheItemIsDeleted(bool switchedOn, bool ordinary)
    {
        var item = await HoldAsync(raised: true);
        _world.SwitchedOn = switchedOn;
        _world.Reinstate(4);
        Close(item);
        _world.Reinstatements.Clear();

        foreach (var pass in new[] { "check-2", "check-3" })
        {
            var (blocked, _) = await PassAsync(Held(_world.Make().Only(Due)), pass, ordinary: ordinary);

            blocked.Intents!.Single().Should().Match<IntentOutcome>(i => i.State == nameof(IntentState.NotChosen) && i.EventId == item.Id);
            blocked.Reviews.Should().ContainSingle().Which.Should().Match<RunDiagnostic>(r =>
                r.Code == ExecutorCodes.PeriodBlockedByClosedItem && r.MemberKey == Due && r.RowIds!.Single() == item.Id, "it names the item and the period");
            (Items().Count, _world.Members.Count).Should().Be((1, 0));
        }

        ExecutorCodes.PeriodBlockedByClosedItemText.Should().Be(
            "This renewal period is planned again, and its Task was closed without being confirmed, so the period has no Task. Check the period's dates; if it still needs a Task, create one yourself.");
        var copy = Copy(item);
        await PassAsync(Held(_world.Make(version: 4).Only(Due)), "check-4", ordinary: ordinary);
        Items().Should().HaveCount(2, "another rule version has its own key");
        foreach (var other in Items().Where(i => i.Id != item.Id))
            _world.Events.Remove(other.Id);
        Untouched(copy, item);

        _world.Events.Remove(item.Id);
        (await PassAsync(Held(_world.Make().Only(Due)), "check-5", ordinary: ordinary)).Result.Reviews.Should().BeNull();
        Items().Should().ContainSingle().Which.Id.Should().NotBe(item.Id);
    }

    [Theory(DisplayName = "405d: closing, cancelling or deleting a held Task by hand says nothing about its period: the period's row keeps no outcome, no Decision Record is written and no Task is made, also after the next evaluation")]
    [InlineData("closed", true)]
    [InlineData("closed", false)]
    [InlineData("cancelled", true)]
    [InlineData("cancelled", false)]
    [InlineData("deleted", true)]
    [InlineData("deleted", false)]
    public async Task AHeldTaskEndedByHand_RecordsNothing(string how, bool switchedOn)
    {
        var item = await HoldAsync(raised: true);
        _world.SwitchedOn = switchedOn;
        _world.Reinstate(4);
        var before = Copy(_world.Renewal);

        if (how == "deleted")
            _world.Events.Remove(item.Id);
        else
            _world.Write(item, EventStateColumns.StatusCode, new OptionSetValue(how == "closed" ? EventStatusCode.Closed : EventStatusCode.Cancelled), RenewalWorld.Person);
        await PassAsync(_world.Make().Only(), ordinary: true);

        Untouched(before, _world.Renewal);
        _world.Renewal.GetAttributeValue<OptionSetValue>(IpRenewalDecisionRules.OutcomeColumn).Should().BeNull();
        _world.Records.Should().BeEmpty();
        _world.Members.Should().BeEmpty();
        Items().Should().HaveCount(how == "deleted" ? 0 : 1);
    }

    [Theory(DisplayName = "405n must-fire (uac-r2 2026-12-24): an item this very run made and a person closed before the redelivery blocks the period too")]
    [InlineData(false)]
    [InlineData(true)]
    public async Task AClosedItemOfThisRun_IsShown(bool ordinary)
    {
        var plan = Held(_world.Make().Only(Due));
        var (made, _) = await PassAsync(plan, ordinary: ordinary);
        made.Intents!.Single().State.Should().Be(nameof(IntentState.AwaitingConfirmation), "the test's premise");
        Close(Items().Single());

        var (result, _) = await PassAsync(plan, ordinary: ordinary);

        Shown(result).Should().Equal((ExecutorCodes.PeriodBlockedByClosedItem, Items().Single().Id));
        result.Intents!.Single().State.Should().Be(nameof(IntentState.NotChosen));
    }

    [Theory(DisplayName = "405n must-not-fire (uac-r2 2026-12-24): a closed item is not shown as blocking a period that is settled, that stands abandoned (an ordinary plan), or that has its Task under another key")]
    [InlineData("settled", nameof(IntentState.NotChosen), ExecutorCodes.PeriodSettled)]
    [InlineData("standing", nameof(IntentState.NotChosen), ExecutorCodes.PeriodStandingAbandoned)]
    [InlineData("has its Task", nameof(IntentState.AlreadyApplied), ExecutorCodes.PeriodTaskExists)]
    public async Task AClosedItem_BlocksNothing(string kind, string state, string code)
    {
        var item = await HoldAsync(raised: true);
        Close(item);
        if (kind == "has its Task")
            (await _world.RunAsync(_world.Make(version: 2).Only(Due), Guid.NewGuid())).Intents!.Single().State.Should().Be(nameof(IntentState.Applied), "the test's premise");
        else
            SetOutcome(paid: kind == "settled");

        var (result, _) = await PassAsync(Held(_world.Make().Only(Due)));

        result.Intents![^1].Should().Match<IntentOutcome>(i => i.State == state && i.Code == code);
        (result.Reviews ?? []).Select(r => (r.Code, r.RowIds)).Should().Equal(
            kind == "standing" ? [(ExecutorCodes.PeriodAbandonmentKept, null)] : Array.Empty<(string?, IReadOnlyList<Guid>?)>(), "the item blocks nothing; 405ap: a kept abandonment is shown, without a row");
    }

    [Theory(DisplayName = "405n must-fire (uac-r2 2026-12-24): a plan with the period's two alternatives, a row that stands abandoned and no confirmation from IP: a closed item with the plan's own key is shown as blocking the period, which has no Task")]
    [InlineData("IP does not confirm")]
    [InlineData("the plan does not ask")]
    [InlineData("the switch is off")]
    public async Task AClosedItem_BlocksAPeriodIpDoesNotConfirm(string kind)
    {
        var item = await HoldAsync(raised: true);
        Close(item);
        SetOutcome(paid: false);

        var (result, _) = await PassAsync(Unconfirmed(kind));

        result.Intents![^2].Code.Should().Be(kind == "the switch is off" ? ExecutorCodes.PeriodHeldBySwitch : ExecutorCodes.PeriodNotConfirmed);
        result.Intents![^1].Should().Match<IntentOutcome>(i => i.State == nameof(IntentState.NotChosen) && i.Code == ExecutorCodes.PeriodBlockedByClosedItem);
        Shown(result).Should().Equal((ExecutorCodes.PeriodBlockedByClosedItem, item.Id));
    }

    // ── Another Action's item, and a right with a reinstatement (405ae with 405d) ──

    [Theory(DisplayName = "405d with 405ae must-fire: an item was planned before the right's reinstatement, its period is above the limit, and another Action's plan of now meets it: nothing is written, no second item and no Task is made, it is shown as not updated and its confirmation is refused, in both positions of the renewal switch; its own Action's next evaluation plans it again, after which it answers for both Actions and is confirmed")]
    [InlineData(true, false)]
    [InlineData(true, true)]
    [InlineData(false, false)]
    [InlineData(false, true)]
    public async Task AfterAReinstatement_AnItemOfAnotherAction_WaitsForItsOwn(bool switchedOn, bool ordinary)
    {
        var item = await HoldAsync(action: RenewalWorld.OtherAction, raised: true);
        _world.SwitchedOn = switchedOn;
        _world.Reinstate(3);
        var before = Copy(item);
        var others = Held(_world.Make().Only(Due));

        foreach (var pass in new[] { "another", "another", "later" })
        {
            var (result, _) = await PassAsync(others, pass, ordinary: ordinary);

            result.State.Should().Be(PlanExecutionState.Executed, pass);
            result.Intents!.Single().Should().Match<IntentOutcome>(i => i.State == nameof(IntentState.NotChosen) && i.Code == ExecutorCodes.HeldItemNotUpdated && i.EventId == item.Id, pass);
            Shown(result).Should().Equal((ExecutorCodes.HeldItemNotUpdated, item.Id));
            Untouched(before, item);
            Items().Should().ContainSingle();
            _world.Members.Should().BeEmpty();
        }

        var refused = await ConfirmAsync(item);
        refused.Refusal!.ErrorCode.Should().Be(RenewalItemCodes.OutOfDate);
        RefusedWith(refused, before, item, 409, RenewalItemCodes.OutOfDateText);

        (await PassAsync(Held(_world.Make(action: RenewalWorld.OtherAction).Only(Due)), "own", ordinary: ordinary)).Result.Intents!.Single()
            .Should().Match<IntentOutcome>(i => i.Code == ExecutorCodes.HeldItemUpdated && i.EventId == item.Id);
        var (after, _) = await PassAsync(others, "after", ordinary: ordinary);
        after.Intents!.Single().Should().Match<IntentOutcome>(i => i.State == nameof(IntentState.AlreadyApplied) && i.Code == null && i.EventId == item.Id);
        after.Reviews.Should().BeNull();
        Items().Should().ContainSingle();
        ConfirmedWith(await ConfirmAsync(item), item, null);
        _world.Members.Should().Equal(Due);
        EngineRowSeal.Verify(item, RenewalWorld.App).Verified!.SourceActionId.Should().Be(RenewalWorld.OtherAction);
    }

    public static TheoryData<int, bool, bool, int> AtTheLimit()
    {
        var data = new TheoryData<int, bool, bool, int>();
        foreach (var limit in new[] { 4, 5 })
            foreach (var switchedOn in new[] { true, false })
                foreach (var ordinary in new[] { false, true })
                    foreach (var planned in new[] { 4, 6 })
                        data.Add(limit, switchedOn, ordinary, planned);
        return data;
    }

    [Theory(DisplayName = "405d with 405ae must-fire: the item of another Action is of a period at or below the limit of the right's reinstatement: a plan of now, for that period or for a later one, makes nothing for the item's period and writes nothing to the item; an ordinary run and a check pass end before they read it, so neither shows it, and never as another Action's; its confirmation says that it is not needed. In both positions of the renewal switch")]
    [MemberData(nameof(AtTheLimit))]
    public async Task AfterAReinstatement_AnItemOfAnotherActionAtTheLimit_IsNotNeeded(int limit, bool switchedOn, bool ordinary, int planned)
    {
        var item = await HoldAsync(action: RenewalWorld.OtherAction, raised: true);
        _world.SwitchedOn = switchedOn;
        _world.Reinstate(limit);
        var before = Copy(item);

        var (result, _) = await PassAsync(Held(_world.Make(period: planned).Only($"period:{planned}/due")), ordinary: ordinary);

        result.State.Should().Be(PlanExecutionState.Executed);
        var (state, code) = (planned, ordinary) switch
        {
            (4, true) => (IntentState.NotChosen, ExecutorCodes.PeriodSettled),
            (4, false) => (IntentState.Refused, ExecutorCodes.PeriodSettled),
            (_, true) => (IntentState.AwaitingConfirmation, null),
            _ => (IntentState.NotChosen, ExecutorCodes.NotInThisPass),
        };
        result.Intents!.Single().Should().Match<IntentOutcome>(i => i.State == state.ToString() && i.Code == code && i.EventId != item.Id);
        Shown(result).Should().BeEmpty();
        Untouched(before, item);
        Items().Where(i => Text(i, EngineEventColumns.MemberKey) == Due).Should().ContainSingle();
        _world.Members.Should().BeEmpty();

        var refused = await ConfirmAsync(item);
        refused.Refusal!.ErrorCode.Should().Be(RenewalItemCodes.NotNeeded);
        RefusedWith(refused, before, item, 409, RenewalItemCodes.ReinstatedText);
    }

    [Theory(DisplayName = "405d with 405ae must-fire: the reinstatement that leaves the period behind is recorded when another Action's run has begun, before its pass reads the inputs: nothing is made or written; a check pass shows the item as not needed, never as another Action's, and an ordinary run reads no item. In both positions of the renewal switch")]
    [InlineData(4, true, false)]
    [InlineData(4, true, true)]
    [InlineData(4, false, false)]
    [InlineData(4, false, true)]
    [InlineData(5, true, false)]
    [InlineData(5, false, false)]
    public async Task AReinstatementDuringTheRun_AnItemOfAnotherAction_IsNotNeeded(int limit, bool switchedOn, bool ordinary)
    {
        var item = await HoldAsync(action: RenewalWorld.OtherAction, raised: true);
        _world.SwitchedOn = switchedOn;
        var plan = Held(_world.Make().Only(Due));
        var before = Copy(item);
        ReinstateBeforeTheInputs(limit);

        var (result, _) = await PassAsync(plan, ordinary: ordinary);

        result.State.Should().Be(PlanExecutionState.Executed);
        result.Intents!.Single().Should().Match<IntentOutcome>(i => i.State == nameof(IntentState.NotChosen) && i.Code == ExecutorCodes.PeriodSettled && i.EventId == null);
        Shown(result).Should().Equal(ordinary ? [] : [(RenewalItemCodes.NotNeeded, item.Id)]);
        Untouched(before, item);
        Items().Should().ContainSingle();
        _world.Members.Should().BeEmpty();
    }

    [Theory(DisplayName = "405d with 405ae must-fire: the item's own Action is about another right now, and the right has a reinstatement whose limit is below the period: the other Action's run makes the period's own item, and the old one is shown as moved in every run and never written, in both positions of the renewal switch; the new item is confirmed into the one Task")]
    [InlineData(true, false)]
    [InlineData(true, true)]
    [InlineData(false, false)]
    [InlineData(false, true)]
    public async Task AfterAReinstatement_AMovedActionsItemAboveTheLimit_IsShown(bool switchedOn, bool ordinary)
    {
        var old = await HoldAsync(action: RenewalWorld.OtherAction, raised: true);
        Move(RenewalWorld.OtherAction);
        _world.SwitchedOn = switchedOn;
        _world.Reinstate(3);
        var before = Copy(old);
        var plan = Held(_world.Make().Only(Due));

        foreach (var (pass, state) in new[] { ("B", IntentState.AwaitingConfirmation), ("B", IntentState.AwaitingConfirmation), ("C", IntentState.AlreadyApplied) })
        {
            var (result, _) = await PassAsync(plan, pass, ordinary: ordinary);

            result.State.Should().Be(PlanExecutionState.Executed, pass);
            result.Intents!.Single().Should().Match<IntentOutcome>(i => i.State == state.ToString() && i.Code == null && i.EventId != old.Id && i.EventId != null, pass);
            Shown(result).Should().Equal((ExecutorCodes.HeldItemActionMoved, old.Id));
            Untouched(before, old);
            Items().Should().HaveCount(2);
        }

        var own = Items().Single(i => i.Id != old.Id);
        ConfirmedWith(await ConfirmAsync(own), own, null);
        _world.Members.Should().Equal(Due);
        Untouched(before, old);
    }

    [Theory(DisplayName = "405d with 405ae must-fire: the item's own Action is about another right now, and the period is at or below the limit of the right's reinstatement: nothing is made and nothing is written, in both positions of the renewal switch; a run that ends before it reads the items shows none, and a check pass that reads them shows the item as moved, once, and not as one that is not needed")]
    [InlineData(4, true, "ordinary")]
    [InlineData(4, true, "check")]
    [InlineData(4, true, "recorded during the check")]
    [InlineData(4, false, "ordinary")]
    [InlineData(4, false, "check")]
    [InlineData(4, false, "recorded during the check")]
    [InlineData(5, true, "recorded during the check")]
    [InlineData(5, false, "recorded during the check")]
    public async Task AfterAReinstatement_AMovedActionsItemAtTheLimit_MakesNothing(int limit, bool switchedOn, string kind)
    {
        var old = await HoldAsync(action: RenewalWorld.OtherAction, raised: true);
        Move(RenewalWorld.OtherAction);
        _world.SwitchedOn = switchedOn;
        var before = Copy(old);
        if (kind != "recorded during the check")
            _world.Reinstate(limit);
        var plan = Held(_world.Make().Only(Due));
        if (kind == "recorded during the check")
            ReinstateBeforeTheInputs(limit);

        var (result, _) = await PassAsync(plan, ordinary: kind == "ordinary");

        result.State.Should().Be(PlanExecutionState.Executed);
        result.Intents!.Single().Should().Match<IntentOutcome>(i =>
            i.State == (kind == "check" ? nameof(IntentState.Refused) : nameof(IntentState.NotChosen)) && i.Code == ExecutorCodes.PeriodSettled && i.EventId == null);
        Shown(result).Should().Equal(kind == "recorded during the check" ? [(ExecutorCodes.HeldItemActionMoved, old.Id)] : []);
        Untouched(before, old);
        Items().Should().ContainSingle();
        _world.Members.Should().BeEmpty();
    }

    [Theory(DisplayName = "405d with 405ae must-fire: the right's reinstatement cannot be read when another Action's run comes to the item: nothing is written or shown and the run is retried; the next one shows the item. In both positions of the renewal switch")]
    [InlineData("from the start", true, false)]
    [InlineData("from the start", false, false)]
    [InlineData("from the start", true, true)]
    [InlineData("from the start", false, true)]
    [InlineData("at the item", true, false)]
    [InlineData("at the item", true, true)]
    [InlineData("at the item", false, false)]
    [InlineData("at the item", false, true)]
    public async Task AnUnreadReinstatement_BesideAnItemOfAnotherAction_IsRetried(string from, bool switchedOn, bool ordinary)
    {
        var item = await HoldAsync(action: RenewalWorld.OtherAction, raised: true);
        _world.SwitchedOn = switchedOn;
        _world.Reinstate(3);
        var before = Copy(item);
        var plan = Held(_world.Make().Only(Due));
        UnreadReinstatement(from);

        var (failed, _) = await PassAsync(plan, ordinary: ordinary);

        (failed.State, failed.Code).Should().Be((PlanExecutionState.Failed, ExecutorCodes.RenewalInputsUnavailable));
        failed.Intents!.Single().Should().Match<IntentOutcome>(i => i.State == nameof(IntentState.Failed) && i.Code == ExecutorCodes.RenewalInputsUnavailable);
        Shown(failed).Should().BeEmpty();
        Untouched(before, item);
        Items().Should().ContainSingle();
        _world.Members.Should().BeEmpty();

        (_world.ReinstatementsFault, _world.InputsFault, _world.AfterInputs) = (null, null, null);
        Shown((await PassAsync(plan, ordinary: ordinary)).Result).Should().Equal((ExecutorCodes.HeldItemNotUpdated, item.Id));
        Untouched(before, item);
    }

    [Theory(DisplayName = "405d with 405ae must-fire: the right's reinstatement is not trusted when another Action's run is for the item's period: nothing is written or made, the Task has the code of a period that cannot be told, and the item is not judged; its confirmation is refused as out of date. In both positions of the renewal switch, also for the item's own Action's run")]
    [InlineData(true, false, false)]
    [InlineData(true, true, false)]
    [InlineData(false, false, false)]
    [InlineData(false, true, false)]
    [InlineData(true, true, true)]
    [InlineData(false, true, true)]
    public async Task ANotTrustedReinstatement_BesideAnItemOfAnotherAction_SaysNothingOfIt(bool switchedOn, bool ordinary, bool own)
    {
        var item = await HoldAsync(action: RenewalWorld.OtherAction, raised: true);
        _world.SwitchedOn = switchedOn;
        var record = _world.Reinstate(3);
        var before = Copy(item);
        var plan = Held(_world.Make(action: own ? RenewalWorld.OtherAction : null).Only(Due));
        Shared.Ip.IpReinstatementSamples.ChangedForAPerson(record);

        var (result, _) = await PassAsync(plan, ordinary: ordinary);

        result.State.Should().Be(PlanExecutionState.Executed);
        result.Intents!.Single().Should().Match<IntentOutcome>(i =>
            i.State == (ordinary ? nameof(IntentState.NotChosen) : nameof(IntentState.Refused)) && i.Code == ExecutorCodes.PeriodOutcomeUnknown && i.EventId == null);
        Shown(result).Should().BeEmpty();
        Untouched(before, item);
        Items().Should().ContainSingle();
        _world.Members.Should().BeEmpty();
        var refused = await ConfirmAsync(item);
        refused.Refusal!.ErrorCode.Should().Be(RenewalItemCodes.OutOfDate);
        RefusedWith(refused, before, item, 409, RenewalItemCodes.OutOfDateText);
    }

    /// <summary>The right's reinstatement is recorded when the run's pass reads the right's rows, just before it reads the facts.</summary>
    private void ReinstateBeforeTheInputs(int limit) => _world.BeforeRead = q =>
    {
        if (RenewalWorld.NameOf(q) == "rows" && _world.Reinstatements.Count == 0)
            _world.Reinstate(limit);
        return Task.CompletedTask;
    };

    /// <summary>The right's reinstatement cannot be read, by the guard or for the facts: from the start, or from the read of the facts that follows the run's own.</summary>
    private void UnreadReinstatement(string from)
    {
        var fault = new TimeoutException("records");
        if (from == "from the start")
        {
            (_world.ReinstatementsFault, _world.InputsFault) = (fault, Unread());
            return;
        }

        FactsFaultFrom(2, () =>
        {
            _world.ReinstatementsFault = fault;
            return Unread();
        });
    }

    /// <summary>What the read of a right's facts throws when the right's reinstatements cannot be read: a fault with that cause, or that fault itself.</summary>
    private static Exception Unread(bool bare = false) =>
        bare ? new IpReinstatementUnreadException() : new InvalidOperationException("facts", new IpReinstatementUnreadException());

    /// <summary>The facts cannot be read from the given read of a run on.</summary>
    private void FactsFaultFrom(int read, Func<Exception> fault)
    {
        var reads = 0;
        _world.AfterInputs = () => ++reads < read ? Task.CompletedTask : throw fault();
    }

    public static TheoryData<string, bool, bool, bool> EndedDuringTheRun()
    {
        var data = new TheoryData<string, bool, bool, bool>();
        foreach (var kind in new[] { "limit 4", "limit 5", "not trusted", "paid", "abandoned" })
            foreach (var switchedOn in new[] { true, false })
                foreach (var ordinary in new[] { false, true })
                    foreach (var own in new[] { false, true })
                        data.Add(kind, switchedOn, ordinary, own);
        return data;
    }

    [Theory(DisplayName = "405d with 405ae must-fire: the period ends, or can be told no more, after the run's pass and before the read that compares the item: the Task has the period's own code, nothing is written, no second item and no Task is made; a check pass shows the item of an ended period as not needed, and nothing else is shown. The same for another Action's item and for the own Action's that would be updated, in both positions of the renewal switch")]
    [MemberData(nameof(EndedDuringTheRun))]
    public async Task ThePeriodEndsBeforeTheItemIsCompared_ItsOwnCodeAnswers(string kind, bool switchedOn, bool ordinary, bool own)
    {
        var record = kind == "not trusted" ? _world.Reinstate(3) : null;
        var item = await HoldAsync(action: own ? null : RenewalWorld.OtherAction, raised: true);
        _world.SwitchedOn = switchedOn;
        if (own)
            _world.Grant = RenewalWorld.NewGrant; // the item is out of date, so its own Action's run reads again to update it
        var plan = Held(_world.Make().Only(Due));
        var before = Copy(item);
        var ended = false;
        _world.BeforeRead = q =>
        {
            if (ended || RenewalWorld.NameOf(q) != "tasks")
                return Task.CompletedTask;
            ended = true;
            if (record is not null)
                Shared.Ip.IpReinstatementSamples.ChangedForAPerson(record);
            else if (kind.StartsWith("limit", StringComparison.Ordinal))
                _world.Reinstate(kind[^1] - '0');
            else
                SetOutcome(paid: kind == "paid");
            return Task.CompletedTask;
        };

        var (result, _) = await PassAsync(plan, ordinary: ordinary);

        ended.Should().BeTrue("the test's premise");
        result.State.Should().Be(PlanExecutionState.Executed);
        var code = kind switch
        {
            "not trusted" => ExecutorCodes.PeriodOutcomeUnknown,
            "abandoned" => ExecutorCodes.PeriodStandingAbandoned,
            _ => ExecutorCodes.PeriodSettled,
        };
        result.Intents!.Single().Should().Match<IntentOutcome>(i => i.State == nameof(IntentState.NotChosen) && i.Code == code && i.EventId == null);
        Shown(result).Should().Equal(ordinary || kind == "not trusted" ? [] : [(RenewalItemCodes.NotNeeded, item.Id)]);
        Untouched(before, item);
        Items().Should().ContainSingle();
        _world.Members.Should().BeEmpty();
    }

    public static TheoryData<int, bool, bool, bool> UnreadForTheOwnRun()
    {
        var data = new TheoryData<int, bool, bool, bool>();
        foreach (var read in new[] { 1, 2 })
            foreach (var bare in new[] { true, false })
                foreach (var switchedOn in new[] { true, false })
                    foreach (var ordinary in new[] { false, true })
                        data.Add(read, bare, switchedOn, ordinary);
        return data;
    }

    [Theory(DisplayName = "405d with 405ae must-fire: the item's own Action's run cannot read the right's reinstatement among the facts, at its pass or at the one before the update: nothing is written or shown and the run is retried, in both positions of the renewal switch; the next one updates the item, once")]
    [MemberData(nameof(UnreadForTheOwnRun))]
    public async Task AnUnreadReinstatement_InTheOwnActionsRun_IsRetried(int read, bool bare, bool switchedOn, bool ordinary)
    {
        var item = await HoldAsync(raised: true);
        _world.SwitchedOn = switchedOn;
        _world.Grant = RenewalWorld.NewGrant;
        var before = Copy(item);
        var plan = Held(_world.Make().Only(Due));
        FactsFaultFrom(read, () => Unread(bare));

        var (failed, _) = await PassAsync(plan, ordinary: ordinary);

        (failed.State, failed.Code).Should().Be((PlanExecutionState.Failed, ExecutorCodes.RenewalInputsUnavailable));
        failed.Intents!.Single().Should().Match<IntentOutcome>(i => i.State == nameof(IntentState.Failed) && i.Code == ExecutorCodes.RenewalInputsUnavailable);
        Shown(failed).Should().BeEmpty();
        Untouched(before, item);
        Items().Should().ContainSingle();
        _world.Members.Should().BeEmpty();

        _world.AfterInputs = null;
        (await PassAsync(plan, ordinary: ordinary)).Result.Intents!.Single().Should().Match<IntentOutcome>(i => i.Code == ExecutorCodes.HeldItemUpdated && i.EventId == item.Id);
        Writes().Should().ContainSingle();
        Items().Should().ContainSingle();
    }

    [Theory(DisplayName = "405d with 405ae must-fire: the reinstatement still cannot be read at the last delivery: the run ends as failed with that code, never as executed, and the item is neither written nor shown. For another Action's item and the own Action's, in both positions of the renewal switch")]
    [InlineData(true, false, false)]
    [InlineData(true, true, true)]
    [InlineData(false, false, false)]
    [InlineData(false, true, false)]
    [InlineData(false, false, true)]
    [InlineData(false, true, true)]
    public async Task AnUnreadReinstatement_AtTheLastDelivery_FailsTheRun(bool switchedOn, bool ordinary, bool own)
    {
        var item = await HoldAsync(action: own ? null : RenewalWorld.OtherAction, raised: true);
        _world.SwitchedOn = switchedOn;
        if (own)
            _world.Grant = RenewalWorld.NewGrant;
        var before = Copy(item);
        var plan = Held(_world.Make().Only(Due));
        FactsFaultFrom(2, () => Unread());

        var (failed, _) = await PassAsync(plan, finalDelivery: true, ordinary: ordinary);

        (failed.State, failed.Code).Should().Be((PlanExecutionState.Failed, ExecutorCodes.RenewalInputsUnavailable));
        failed.Intents!.Single().Should().Match<IntentOutcome>(i => i.State == nameof(IntentState.Failed) && i.Code == ExecutorCodes.RenewalInputsUnavailable);
        Shown(failed).Should().BeEmpty();
        Untouched(before, item);
        Items().Should().ContainSingle();
        _world.Members.Should().BeEmpty();
    }

    [Theory(DisplayName = "405d with 405ae must-not-fire: with the renewal switch off any other fault of the read that compares another Action's item, of the facts or of the period's row, delays nothing and says nothing about the period: the run is executed and the item is shown as one that could not be compared")]
    [InlineData("facts", false)]
    [InlineData("facts", true)]
    [InlineData("rows", false)]
    [InlineData("rows", true)]
    public async Task WhileTheSwitchIsOff_AnotherFault_DelaysNothing(string what, bool ordinary)
    {
        var item = await HoldAsync(action: RenewalWorld.OtherAction, raised: true);
        _world.SwitchedOn = false;
        var before = Copy(item);
        var plan = Held(_world.Make().Only(Due));
        var rows = 0;
        if (what == "facts")
            FactsFaultFrom(2, () => new InvalidOperationException("facts", new TimeoutException("records")));
        else
            _world.BeforeRead = q => RenewalWorld.NameOf(q) == "rows" && ++rows == 2 ? throw new TimeoutException("rows") : Task.CompletedTask;

        var (result, _) = await PassAsync(plan, ordinary: ordinary);

        if (what == "rows")
            rows.Should().BeGreaterThanOrEqualTo(2, "the test's premise");
        result.State.Should().Be(PlanExecutionState.Executed);
        result.Intents!.Single().Should().Match<IntentOutcome>(i => i.State == nameof(IntentState.NotChosen) && i.Code == ExecutorCodes.RenewalInputsUnavailable && i.EventId == item.Id);
        Shown(result).Should().Equal((ExecutorCodes.RenewalInputsUnavailable, item.Id));
        Untouched(before, item);
        Items().Should().ContainSingle();
        _world.Members.Should().BeEmpty();
    }

    // ── No longer needed ──

    [Theory(DisplayName = "405n (uac-r2 2026-12-24), 405ap: the period has an outcome, whether or not the plan holds it: the item is not needed; but when the period stands abandoned and the plan holds no Task of it, the item is one to delete, never one of a settled period; the plan does not hold it and it has none: not planned now, another code. The item is unchanged, not closed, not set inactive")]
    [InlineData("the period is paid", true, "rules.renewal.held_item_not_needed")]
    [InlineData("the period is paid", false, "rules.renewal.held_item_not_needed")]
    [InlineData("the period is abandoned under a standing instruction", true, "rules.renewal.held_item_not_needed")]
    [InlineData("the plan is empty and the period is paid", true, "rules.renewal.held_item_not_needed")]
    [InlineData("the plan is empty and the period is abandoned", true, "rules.exec.held_item_keeps_key")]
    [InlineData("the plan is empty and the period is abandoned", false, "rules.exec.held_item_keeps_key")]
    [InlineData("the period was not paid in time", true, "rules.renewal.held_item_not_needed")]
    [InlineData("the period was not paid in time", false, "rules.renewal.held_item_not_needed")]
    [InlineData("the plan is for another period", true, "rules.renewal.held_item_not_planned")]
    [InlineData("the plan is empty", true, "rules.renewal.held_item_not_planned")]
    [InlineData("the plan is empty", false, "rules.renewal.held_item_not_planned")]
    public async Task AnItemThatIsNotNeeded_IsShown(string kind, bool switchedOn, string code)
    {
        var item = await HoldAsync(raised: true);
        _world.SwitchedOn = switchedOn;
        _world.Grant = RenewalWorld.NewGrant;
        var plan = Held(_world.Make(period: kind == "the plan is for another period" ? 5 : 4));
        if (kind.StartsWith("the plan is empty", StringComparison.Ordinal))
        {
            plan = plan.Only();
            if (kind != "the plan is empty")
                SetOutcome(kind.Contains("paid", StringComparison.Ordinal));
        }
        else if (kind != "the plan is for another period")
        {
            if (kind == "the period was not paid in time")
                _world.Write(_world.Renewal, IpRenewalDecisionRules.OutcomeColumn, new OptionSetValue((int)IpFactCodes.OutcomeNotPaid));
            else
                SetOutcome(kind.Contains("paid", StringComparison.Ordinal));
            plan = Held(_world.Make().Only(Due));
        }

        var before = Copy(item);

        var (result, _) = await PassAsync(plan);

        result.State.Should().Be(PlanExecutionState.Executed, result.Code);
        Shown(result).Should().Equal((code, item.Id));
        Untouched(before, item);
        Items().Should().ContainSingle();
    }

    [Theory(DisplayName = "405n, 405ap (uac-r2, 2026-12-28): a plan with the period's two alternatives, and IP confirms that the period stands abandoned: an open held item of the period, under the plan's own key or another one, or of a Task the plan does not hold, gives no do-not-pay record and no Task; it is not updated, and a check pass shows it once, as no longer needed; the one with the plan's own key, as one to delete; the one of the instruction, as an ordinary run shows it: closing it is enough")]
    [InlineData(4, Due, RenewalItemCodes.NotNeeded)]
    [InlineData(3, Due, ExecutorCodes.HeldItemKeepsKey)]
    [InlineData(3, Instruction, ExecutorCodes.PeriodOpenSideKept)]
    public async Task AConfirmedAbandonment_IsAnOutcomeForAHeldItem(int version, string member, string shown)
    {
        var item = await HoldAsync(raised: true, member: member);
        ClientDoesNotRenew();
        var plan = Held(WithAlternatives(_world.Make(version: version).Only(Raise, Due)));
        var before = Copy(item);

        var (result, _) = await PassAsync(plan);

        NeitherSide(result, item);
        Shown(result).Should().Equal((shown, item.Id));
        Untouched(before, item);
        Items().Should().ContainSingle();
        _world.Members.Should().BeEmpty();
    }

    [Theory(DisplayName = "405ap: a held item that gives neither side is listed once: an ordinary run shows it with the period's code, a check pass as no longer needed, and one whose own Action is about another right now with that code alone; once a person closed it, a run whose gate holds neither side makes the record")]
    [InlineData(true, false, ExecutorCodes.PeriodOpenSideKept)]
    [InlineData(false, false, RenewalItemCodes.NotNeeded)]
    [InlineData(true, true, ExecutorCodes.HeldItemActionMoved)]
    [InlineData(false, true, ExecutorCodes.HeldItemActionMoved)]
    public async Task AHeldItemThatGivesNeitherSide_IsListedOnce(bool ordinary, bool moved, string code)
    {
        var item = await HoldAsync(action: RenewalWorld.OtherAction, raised: true);
        if (moved)
            _world.Events[RenewalWorld.OtherAction][EngineEventRegardingLock.RightColumn] = new EntityReference("sprk_ipright", RenewalWorld.OtherRight);
        ClientDoesNotRenew();
        var before = Copy(item);

        var (result, _) = await PassAsync(Held(WithAlternatives(_world.Make().Only(Raise, Due))), ordinary: ordinary);

        result.State.Should().Be(PlanExecutionState.Executed, result.Code);
        NeitherSide(result, item);
        Shown(result).Should().Equal((code, item.Id));
        Untouched(before, item);
        _world.Members.Should().BeEmpty();

        Close(item);
        await PassAsync(WithAlternatives(_world.Make().Only(Raise, Due)), "later", ordinary: ordinary);
        _world.Members.Should().Equal(Record);
    }

    [Theory(DisplayName = "405ap (uac-r2, 2026-12-28): the period stands abandoned and has an open item of rule version 3: no record under version 4; a person closes it: while the gate holds the rule's Tasks the record is refused and listed once in each run, and the evaluations whose gate holds neither side make the record exactly once")]
    [InlineData(true)]
    [InlineData(false)]
    public async Task AnItemIsClosed_ThenTheRecordIsMadeOnce_UnderALooseGate(bool ordinary)
    {
        var item = await HoldAsync(version: 3, raised: true);
        ClientDoesNotRenew();
        RenewalWorld.MadePlan Now() => WithAlternatives(_world.Make(version: 4).Only(Raise, Due));

        var open = (await PassAsync(Held(Now()), "open", ordinary: ordinary)).Result;
        Shown(open).Should().Equal((ordinary ? ExecutorCodes.PeriodOpenSideKept : RenewalItemCodes.NotNeeded, item.Id));
        RefusedRecords(open).Should().BeEmpty("the record was not chosen");
        _world.Members.Should().BeEmpty();

        Close(item);
        var held = (await PassAsync(Held(Now()), "closed", ordinary: ordinary)).Result;
        Shown(held).Should().BeEmpty();
        RefusedRecords(held).Should().Equal((RenewalWorld.RuleKey, Raise));
        _world.Members.Should().BeEmpty();

        foreach (var pass in new[] { "loose", "again" })
        {
            var (result, _) = await PassAsync(Now(), pass, ordinary: ordinary);

            result.State.Should().Be(PlanExecutionState.Executed, result.Code);
            result.Reviews.Should().BeNull();
            _world.Members.Should().Equal(Record);
        }
    }

    [Theory(DisplayName = "405ap (uac-r2, 2026-12-28): an open item with the plan's own key is shown with its id, as one to delete and not to close; after the deletion an evaluation whose gate holds neither side makes the record")]
    [InlineData(true)]
    [InlineData(false)]
    public async Task AnItemWithThePlansKeyIsDeleted_ThenTheRecordIsMade_UnderALooseGate(bool ordinary)
    {
        var item = await HoldAsync(raised: true);
        ClientDoesNotRenew();
        var before = Copy(item);

        var (result, _) = await PassAsync(Held(WithAlternatives(_world.Make().Only(Raise, Due))), "open", ordinary: ordinary);

        result.State.Should().Be(PlanExecutionState.Executed, result.Code);
        Shown(result).Should().Equal((ExecutorCodes.HeldItemKeepsKey, item.Id));
        Untouched(before, item);
        _world.Members.Should().BeEmpty();

        _world.Events.Remove(item.Id).Should().BeTrue();
        (result, _) = await PassAsync(WithAlternatives(_world.Make().Only(Raise, Due)), "deleted", ordinary: ordinary);

        Shown(result).Should().BeEmpty();
        _world.Members.Should().Equal(Record);
    }

    [Theory(DisplayName = "405n, 405ap (uac-r2, 2026-12-28): a held item has the due Task's key when IP confirms the abandonment: the period gets no do-not-pay record and no Task, whatever the gate, and the item is shown once in every run, ordinary or a check pass; the same after a person closed it")]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public async Task AnItemThatHasTheKey_GivesNeitherSide(bool closed, bool ordinary)
    {
        var item = await HoldAsync(raised: true);
        if (closed)
            Close(item);
        ClientDoesNotRenew();
        var before = Copy(item);

        foreach (var pass in new[] { "B", "C" })
        {
            var plan = WithAlternatives(_world.Make().Only(Raise, Due));
            var (result, _) = await PassAsync(pass == "B" ? Held(plan) : plan, pass, ordinary: ordinary);

            NeitherSide(result, item);
            Shown(result).Should().Equal((ExecutorCodes.HeldItemKeepsKey, item.Id));
            RefusedRecords(result).Should().BeEmpty();
            Untouched(before, item);
            Items().Should().ContainSingle();
            _world.Members.Should().BeEmpty();
        }
    }

    [Theory(DisplayName = "405ap: the due and the grace Task are both held when IP confirms the abandonment: both are shown as ones to delete; a person deletes the due item, and it is not made again: neither a Task nor an item, and the grace item is still shown; after its deletion an evaluation whose gate holds neither side makes the record")]
    [InlineData(true)]
    [InlineData(false)]
    public async Task TheItemsOfBothOpenTasks_AreNotMadeAgain(bool ordinary)
    {
        var plan = Held(_world.Make().Only(Raise, Due, Grace));
        (await _world.RunAsync(plan, _world.Store(plan, "first"))).State.Should().Be(PlanExecutionState.Executed, "the test's premise");
        var (due, grace) = (ItemOf(Due), ItemOf(Grace));
        ClientDoesNotRenew();
        RenewalWorld.MadePlan Now() => WithAlternatives(_world.Make().Only(Raise, Due, Grace));

        Shown((await PassAsync(Held(Now()), "both", ordinary: ordinary)).Result).Should().BeEquivalentTo([(ExecutorCodes.HeldItemKeepsKey, due.Id), (ExecutorCodes.HeldItemKeepsKey, grace.Id)]);

        _world.Events.Remove(due.Id).Should().BeTrue();
        foreach (var held in new[] { true, false })
        {
            var (result, _) = await PassAsync(held ? Held(Now()) : Now(), "due deleted, " + held, ordinary: ordinary);

            result.Intents!.Skip(1).Should().HaveCount(3).And.OnlyContain(i => i.State == nameof(IntentState.NotChosen) && i.EventId == null);
            Shown(result).Should().Equal((ExecutorCodes.HeldItemKeepsKey, grace.Id));
            Items().Should().Equal(grace);
            _world.Members.Should().BeEmpty();
        }

        _world.Events.Remove(grace.Id).Should().BeTrue();
        Shown((await PassAsync(Now(), "both deleted", ordinary: ordinary)).Result).Should().BeEmpty();
        Items().Should().BeEmpty();
        _world.Members.Should().Equal(Record);
    }

    [Theory(DisplayName = "405ap must-not-fire: the period's own due Task is there, open, or in an ordinary run completed, beside the held grace item: the open side is kept as before, and the item is shown as open work beside it, never as one to delete; so is an item of a Task the plan does not hold")]
    [InlineData(Grace, true, false)]
    [InlineData(Grace, false, false)]
    [InlineData(Grace, true, true)]
    [InlineData(Instruction, false, false)]
    public async Task AnItemBesideTheOwnTask_IsNotOneToDelete(string member, bool ordinary, bool completed)
    {
        await _world.RunAsync(_world.Make().Only(Due), Guid.NewGuid());
        var item = await HoldAsync(raised: true, member: member);
        if (completed)
            _world.Write(_world.TaskRow(Due), EventStateColumns.StatusCode, new OptionSetValue(EventStatusCode.Completed), RenewalWorld.Person);
        ClientDoesNotRenew();

        var (result, _) = await PassAsync(Held(WithAlternatives(_world.Make().Only(Raise, Due, member == Grace ? Grace : Due))), ordinary: ordinary);

        result.State.Should().Be(PlanExecutionState.Executed, result.Code);
        (result.Intents![1].State, result.Intents[1].Code).Should().Be((nameof(IntentState.NotChosen), ExecutorCodes.PeriodOpenSideKept));
        (result.Intents[2].State, result.Intents[2].EventId).Should().Be((nameof(IntentState.AlreadyApplied), _world.TaskRow(Due).Id));
        Shown(result).Should().Equal((ExecutorCodes.PeriodOpenSideKept, item.Id));
        _world.Members.Should().Equal(Due);
    }

    [Theory(DisplayName = "405ap (uac-r2, 2026-12-29): the period's own due Task is completed beside a held grace item, open or closed: a check pass makes neither side and shows the item as one to delete; after its deletion the record is made")]
    [InlineData(false)]
    [InlineData(true)]
    public async Task AnItemBesideTheOwnClosedTask_IsOneToDelete(bool closed)
    {
        await _world.RunAsync(_world.Make().Only(Due), Guid.NewGuid());
        var item = await HoldAsync(raised: true, member: Grace);
        if (closed)
            Close(item);
        _world.Write(_world.TaskRow(Due), EventStateColumns.StatusCode, new OptionSetValue(EventStatusCode.Completed), RenewalWorld.Person);
        ClientDoesNotRenew();
        RenewalWorld.MadePlan Now() => WithAlternatives(_world.Make().Only(Raise, Due, Grace));

        var (result, _) = await PassAsync(Held(Now()));

        NeitherSide(result, item);
        Shown(result).Should().Equal((ExecutorCodes.HeldItemKeepsKey, item.Id));
        _world.Members.Should().Equal(Due);

        _world.Events.Remove(item.Id).Should().BeTrue();
        await PassAsync(Now(), "deleted");
        _world.Members.Should().BeEquivalentTo(Due, Record);
    }

    [Theory(DisplayName = "405ap: a closed item with the plan's own key beside an open item, or an open Task, under another key: neither side, and both are shown, the closed one as one to delete, in an ordinary run and in a check pass")]
    [InlineData("item", true, ExecutorCodes.PeriodOpenSideKept)]
    [InlineData("item", false, RenewalItemCodes.NotNeeded)]
    [InlineData("Task", true, ExecutorCodes.PeriodOpenSideKept)]
    [InlineData("Task", false, ExecutorCodes.PeriodOpenSideKept)]
    public async Task AClosedItemBesideOpenWork_BothAreShown(string other, bool ordinary, string code)
    {
        var closed = await HoldAsync(raised: true);
        Close(closed);
        Entity open;
        if (other == "item")
        {
            open = await HoldAsync(version: 2, pass: "older", beside: true);
        }
        else
        {
            await _world.RunAsync(_world.Make(version: 2).Only(Due), Guid.NewGuid());
            open = _world.TaskRow(Due);
        }

        ClientDoesNotRenew();
        var before = Copy(open);

        var (result, _) = await PassAsync(Held(WithAlternatives(_world.Make().Only(Raise, Due))), ordinary: ordinary);

        result.State.Should().Be(PlanExecutionState.Executed, result.Code);
        result.Intents!.TakeLast(2).Should().OnlyContain(i => i.State == nameof(IntentState.NotChosen) && i.Code == ExecutorCodes.PeriodOpenSideKept);
        Shown(result).Should().BeEquivalentTo([(ExecutorCodes.HeldItemKeepsKey, closed.Id), (code, open.Id)]);
        Untouched(before, open);
        Items().Should().HaveCount(other == "item" ? 2 : 1);
    }

    [Theory(DisplayName = "405ap must-fire: the due item was confirmed and its Task is open, a person closed the grace item without confirming it, and IP confirms the abandonment: a check pass that shows nothing else shows the closed item, as one to delete; an ordinary run shows nothing, as before")]
    [InlineData(false)]
    [InlineData(true)]
    public async Task AClosedItemBesideTheOwnTask_IsShown(bool ordinary)
    {
        await _world.RunAsync(_world.Make().Only(Due), Guid.NewGuid());
        var due = _world.TaskRow(Due);
        due[EngineEventColumns.ConfirmationState] = new OptionSetValue((int)EngineConfirmationState.Confirmed);
        due.Sealed();
        var item = await HoldAsync(raised: true, member: Grace);
        Close(item);
        ClientDoesNotRenew();
        var before = Copy(item);

        var (result, _) = await PassAsync(Held(WithAlternatives(_world.Make().Only(Raise, Due, Grace))), ordinary: ordinary);

        result.State.Should().Be(PlanExecutionState.Executed, result.Code);
        result.Intents!.Skip(1).Select(i => (i.State, i.Code)).Should().Equal(
            (nameof(IntentState.NotChosen), ExecutorCodes.PeriodOpenSideKept), (nameof(IntentState.AlreadyApplied), null), (nameof(IntentState.NotChosen), ExecutorCodes.PeriodStandingAbandoned));
        Shown(result).Should().Equal(ordinary ? [] : [(ExecutorCodes.HeldItemKeepsKey, item.Id)]);
        Untouched(before, item);
        _world.Members.Should().Equal(Due);
    }

    [Theory(DisplayName = "405ap (uac-r2, 2026-12-28): what the period's standing means for an item with the due Task's key: abandoned gives neither side, open item or closed; when the period stands open, or that cannot be told, the open side stays as it is: an open item answers for its Task, and a closed one is shown as the reason why the period has no Task")]
    [InlineData("abandoned", false)]
    [InlineData("abandoned", true)]
    [InlineData("open", false)]
    [InlineData("open", true)]
    [InlineData("cannot be told", false)]
    [InlineData("cannot be told", true)]
    public async Task TheStanding_DecidesWhatAnItemWithTheKeyMeans(string standing, bool closed)
    {
        var item = await HoldAsync(raised: true);
        if (closed)
            Close(item);
        if (standing == "abandoned")
            ClientDoesNotRenew();
        var plan = Held(WithAlternatives(_world.Make().Only(standing == "cannot be told" ? [Due] : [Raise, Due]))); // Without the raise nobody answers for the period.

        var (result, _) = await PassAsync(plan, ordinary: true);

        Items().Should().ContainSingle();
        _world.Members.Should().BeEmpty();
        if (standing == "abandoned")
        {
            NeitherSide(result, item);
            Shown(result).Should().Equal((ExecutorCodes.HeldItemKeepsKey, item.Id));
            return;
        }

        result.Intents![^2].Should().Match<IntentOutcome>(i => i.State == nameof(IntentState.NotChosen) && i.Code == ExecutorCodes.PeriodNotConfirmed);
        result.Intents[^1].Should().Match<IntentOutcome>(closed
            ? i => i.State == nameof(IntentState.NotChosen) && i.Code == ExecutorCodes.PeriodBlockedByClosedItem && i.EventId == item.Id
            : i => i.State == nameof(IntentState.AlreadyApplied) && i.Code == null && i.EventId == item.Id);
        Shown(result).Should().Equal(closed ? [(ExecutorCodes.PeriodBlockedByClosedItem, item.Id)] : []);
        ExecutorCodes.PeriodBlockedByClosedItemText.Should().Contain("so the period has no Task");
    }

    [Theory(DisplayName = "405ap: two rules of one slot plan the same period with its two alternatives, and one has the rows: each row has one code in the run, once, whichever rule comes first: the held item with a key of the plan is one to delete, and beside its own rule's Task it is open work like the Task")]
    [InlineData(false, false, true)]
    [InlineData(false, true, true)]
    [InlineData(true, false, true)]
    [InlineData(true, true, true)]
    [InlineData(false, false, false)]
    [InlineData(false, true, false)]
    [InlineData(true, false, false)]
    [InlineData(true, true, false)]
    public async Task TwoRulesOfOneSlot_GiveAnItemOneCode(bool withItsTask, bool otherFirst, bool ordinary)
    {
        if (withItsTask)
            await _world.RunAsync(_world.Make().Only(Due), Guid.NewGuid());
        var item = await HoldAsync(raised: true, member: Grace);
        ClientDoesNotRenew();
        var own = Held(WithAlternatives(_world.Make().Only(Raise, Due, Grace)));
        var others = Under("OTHER", own).Plan.Intents;
        var plan = own with
        {
            Plan = own.Plan with { Intents = otherFirst ? [.. others, .. own.Plan.Intents] : [.. own.Plan.Intents, .. others] },
            Inputs = Also(own.Inputs!, "OTHER", null),
        };

        var (result, _) = await PassAsync(plan, ordinary: ordinary, only: new RenewalCheckPeriod(Raise, [RenewalWorld.RuleKey, "OTHER"]));

        result.State.Should().Be(PlanExecutionState.Executed, result.Code);
        // IP answers the rule that comes first; the period is recorded then, and the other one's raise is refused. The first rule's own Task is no row to look at, another rule's is.
        plan.Plan.Intents.Zip(result.Intents!).Where(i => i.First.MemberKey == Record).Select(i => i.Second.State).Should().Equal(nameof(IntentState.NotChosen), nameof(IntentState.Refused));
        List<(string? Code, Guid Id)> expected = [(withItsTask ? ExecutorCodes.PeriodOpenSideKept : ExecutorCodes.HeldItemKeepsKey, item.Id)];
        if (withItsTask && otherFirst)
            expected.Add((ExecutorCodes.PeriodOpenSideKept, _world.TaskRow(Due).Id));
        Shown(result).Should().BeEquivalentTo(expected);
        Items().Should().Equal(item);
        _world.Members.Should().Equal(withItsTask ? [Due] : []);
    }

    [Theory(DisplayName = "405ap: the record has the gate of the rule's Tasks: when it holds them for a person, the record of an abandoned period stays refused, nothing is made, and the run lists it once, with the rule and the period and no row")]
    [InlineData(ContentGate.Confirm, true)]
    [InlineData(ContentGate.Confirm, false)]
    [InlineData(ContentGate.Manual, true)]
    [InlineData(ContentGate.Draft, false)]
    public async Task ARecordThatItsGateHolds_IsListedOnce(ContentGate gate, bool ordinary)
    {
        ClientDoesNotRenew();
        var plan = Held(WithAlternatives(_world.Make().Only(Raise, Due, Grace)), gate: gate);

        var (result, _) = await PassAsync(plan, ordinary: ordinary);

        result.State.Should().Be(PlanExecutionState.Executed, result.Code);
        (result.Intents![1].State, result.Intents[1].Code).Should().Be((nameof(IntentState.Refused), ExecutorCodes.ClosedRecordHeld));
        result.Intents.Skip(2).Should().OnlyContain(i => i.State == nameof(IntentState.NotChosen) && i.Code == ExecutorCodes.PeriodAbandoned);
        RunDiagnostics.WithExecution([], result.Intents, plan.Inputs, result.Reviews, out _).Should().Equal(
            new RunDiagnostic(RunDiagnostics.RenewalPeriodReviewKind, RunDiagnosticSeverity.Review, RenewalWorld.RuleKey, Raise, Code: ExecutorCodes.ClosedRecordHeld));
        (Items().Count, _world.Members.Count).Should().Be((0, 0));
    }

    [Theory(DisplayName = "405ap: the period has its do-not-pay record, of this rule version or another, in any state, and the gate of the rule's Tasks was tightened later: the record is answered as under a gate that holds nothing, and nothing is listed, in an ordinary run and a check pass")]
    [InlineData(ContentGate.Auto, 3, "as it was made", true)]
    [InlineData(ContentGate.Auto, 2, "as it was made", true)]
    [InlineData(ContentGate.Confirm, 3, "as it was made", true)]
    [InlineData(ContentGate.Confirm, 3, "as it was made", false)]
    [InlineData(ContentGate.Manual, 3, "reopened", true)]
    [InlineData(ContentGate.Draft, 3, "inactive", false)]
    [InlineData(ContentGate.Confirm, 2, "as it was made", true)]
    [InlineData(ContentGate.Confirm, 2, "as it was made", false)]
    [InlineData(ContentGate.Draft, 2, "reopened", true)]
    [InlineData(ContentGate.Manual, 2, "inactive", false)]
    public async Task ARecordThatExists_IsAnsweredUnderATighterGate(ContentGate gate, int madeBy, string state, bool ordinary)
    {
        var record = await RecordAsync(madeBy);
        if (state == "reopened")
            _world.Write(record, EventStateColumns.StatusCode, new OptionSetValue(EventStatusCode.Draft), RenewalWorld.Person);
        else if (state == "inactive")
            _world.Write(record, EventStateColumns.StateCode, new OptionSetValue(1), RenewalWorld.Person);
        var before = Copy(record);

        var (result, _) = await PassAsync(Held(WithAlternatives(_world.Make().Only(Raise, Due, Grace)), gate: gate), "tighter", ordinary: ordinary);

        result.State.Should().Be(PlanExecutionState.Executed, result.Code);
        result.Reviews.Should().BeNullOrEmpty();
        (result.Intents![1].State, result.Intents[1].Code, result.Intents[1].EventId)
            .Should().Be((nameof(IntentState.AlreadyApplied), madeBy == 3 ? null : ExecutorCodes.PeriodTaskExists, record.Id));
        result.Intents.Skip(2).Should().OnlyContain(i => i.State == nameof(IntentState.NotChosen) && i.Code == ExecutorCodes.PeriodAbandoned);
        Untouched(before, record);
        (Items().Count, _world.Members.Count).Should().Be((0, 1));
    }

    [Theory(DisplayName = "405ap: the period has its do-not-pay record with the Task type the rule had before: the answer names it, whatever the gate, and nothing is listed as not made")]
    [InlineData(ContentGate.Auto)]
    [InlineData(ContentGate.Confirm)]
    public async Task ARecordOfAnotherTaskType_IsAnswered(ContentGate gate)
    {
        var record = await RecordAsync(2);
        record[CreateTaskHandler.TypeCodeColumn] = "ASSET.RENEWAL.EARLIER";
        record.Sealed();

        var (result, _) = await PassAsync(Held(WithAlternatives(_world.Make().Only(Raise, Due)), gate: gate), "tighter", ordinary: true);

        result.State.Should().Be(PlanExecutionState.Executed, result.Code);
        result.Reviews.Should().BeNullOrEmpty();
        (result.Intents![1].State, result.Intents[1].Code, result.Intents[1].LookalikeEventId)
            .Should().Be((nameof(IntentState.NotChosen), ExecutorCodes.PeriodTaskOtherType, record.Id));
    }

    [Theory(DisplayName = "405ap: a gate holds the rule's Tasks, and it cannot be read whether the period has its do-not-pay record: the run is retried, or the record is still owed, and nothing is listed; the next delivery answers")]
    [InlineData("the period's Tasks", true, false)]
    [InlineData("the period's Tasks", true, true)]
    [InlineData("the period's Tasks", false, false)]
    [InlineData("the record's own key", true, false)]
    [InlineData("the record's own key", true, true)]
    [InlineData("the record's own key", false, true)]
    public async Task WhetherTheRecordExists_CannotBeRead(string what, bool exists, bool finalDelivery)
    {
        ClientDoesNotRenew();
        if (exists)
            await RecordAsync(3);
        var plan = Held(WithAlternatives(_world.Make().Only(Raise, Due)));
        var reads = 0;
        if (what == "the period's Tasks")
            _world.BeforeRead = q => RenewalWorld.NameOf(q) == "tasks" && ++reads == 2 ? throw new TimeoutException("dataverse") : Task.CompletedTask; // The first one chose the side.
        else
            _world.BeforeClaimRead = key => key == plan.Plan.Intents[1].IntentId ? throw new TimeoutException("dataverse") : Task.CompletedTask;

        var (result, _) = await PassAsync(plan, "unread", finalDelivery, ordinary: true);

        (result.State, result.Code).Should().Be((PlanExecutionState.Failed, ExecutorCodes.PeriodTasksUnread));
        (result.Intents![1].State, result.Intents[1].Code).Should().Be((nameof(IntentState.Failed), ExecutorCodes.PeriodTasksUnread));
        result.Reviews.Should().BeNullOrEmpty();

        (_world.BeforeRead, _world.BeforeClaimRead) = (null, null);
        (result, _) = await PassAsync(plan, "read", ordinary: true);
        result.State.Should().Be(PlanExecutionState.Executed, result.Code);
        RefusedRecords(result).Should().Equal(exists ? [] : [(RenewalWorld.RuleKey, Raise)]);
    }

    [Theory(DisplayName = "405ap must-not-fire: a record of another right, or a row that is not verified, is not the period's do-not-pay record, under the record's own key or another one: the record that the gate holds is refused and listed once")]
    [InlineData("of another right", 3)]
    [InlineData("of another right", 2)]
    [InlineData("not verified", 3)]
    [InlineData("not verified", 2)]
    public async Task ARowThatIsNotTheRecord_DoesNotAnswerForIt(string kind, int madeBy)
    {
        MakeOther(kind, await RecordAsync(madeBy));

        foreach (var ordinary in new[] { true, false })
        {
            var (result, _) = await PassAsync(Held(WithAlternatives(_world.Make().Only(Raise, Due))), "tighter " + ordinary, ordinary: ordinary);

            result.State.Should().Be(PlanExecutionState.Executed, result.Code);
            (result.Intents![1].State, result.Intents[1].Code).Should().Be((nameof(IntentState.Refused), ExecutorCodes.ClosedRecordHeld));
            RefusedRecords(result).Should().Equal((RenewalWorld.RuleKey, Raise));
        }
    }

    [Theory(DisplayName = "405ap: the period stands abandoned and has its do-not-pay record: an open item beside it is not needed any more, and a person may close it; it is never one to delete, and never said to keep the record from being made; in both positions of the renewal switch, and whatever state the record is in")]
    [InlineData(Due, 3, true, "as it was made", true)]
    [InlineData(Due, 2, true, "as it was made", true)]
    [InlineData(Due, 3, false, "as it was made", true)]
    [InlineData(Due, 3, true, "reopened", true)]
    [InlineData(Grace, 2, true, "inactive", true)]
    [InlineData(Instruction, 3, true, "as it was made", true)]
    [InlineData(Due, 3, true, "as it was made", false)]
    [InlineData(Instruction, 3, true, "as it was made", false)]
    public async Task AnItemBesideTheRecord_IsNotNeeded(string member, int madeBy, bool switchedOn, string state, bool planIsEmpty)
    {
        var item = await HoldAsync(raised: true, member: member);
        var record = await RecordAsync(madeBy);
        if (state == "reopened")
            _world.Write(record, EventStateColumns.StatusCode, new OptionSetValue(EventStatusCode.Draft), RenewalWorld.Person);
        else if (state == "inactive")
            _world.Write(record, EventStateColumns.StateCode, new OptionSetValue(1), RenewalWorld.Person);
        _world.SwitchedOn = switchedOn;
        var before = Copy(item);

        var (result, _) = await PassAsync(planIsEmpty ? _world.Make().Only() : Held(WithAlternatives(_world.Make().Only(Raise, Due))), "check");

        result.State.Should().Be(PlanExecutionState.Executed, result.Code);
        Shown(result).Should().Equal((RenewalItemCodes.NotNeeded, item.Id));
        Untouched(before, item);
    }

    [Theory(DisplayName = "405ap must-not-fire: the period stands abandoned and has no do-not-pay record of its own: none at all, one of another right, a row that is not verified, one of another period, or one of a rule of another slot: an open item is one to delete, and the one of the instruction is one that a person may close")]
    [InlineData("none")]
    [InlineData("of another right")]
    [InlineData("not verified")]
    [InlineData("of another period")]
    [InlineData("of another slot")]
    [InlineData("a key of something else")]
    public async Task AnItemWithoutTheRecord_KeepsItsCode(string kind)
    {
        var due = await HoldAsync(raised: true);
        var instruction = await HoldAsync(pass: "second", beside: true, member: Instruction);
        var record = await RecordAsync(3);
        if (kind == "none")
            _world.Events.Remove(record.Id);
        else
            MakeOther(kind, record);

        var (result, _) = await PassAsync(_world.Make().Only(), "check");

        result.State.Should().Be(PlanExecutionState.Executed, result.Code);
        Shown(result).Should().BeEquivalentTo(new (string?, Guid)[] { (ExecutorCodes.HeldItemKeepsKey, due.Id), (ExecutorCodes.PeriodOpenSideKept, instruction.Id) });
    }

    [Theory(DisplayName = "405ap: the period stands abandoned, and it cannot be read whether it has its do-not-pay record: the pass is retried, or still owed, and nothing is said about the item")]
    [InlineData(true, false, false)]
    [InlineData(true, true, false)]
    [InlineData(false, false, false)]
    [InlineData(true, false, true)]
    public async Task WhetherAnItemIsBesideTheRecord_CannotBeRead(bool exists, bool finalDelivery, bool notWhole)
    {
        var item = await HoldAsync(raised: true);
        var record = await RecordAsync(3);
        if (!exists)
            _world.Events.Remove(record.Id);
        var reads = 0;
        if (notWhole)
            _world.HasMore = q => RenewalWorld.NameOf(q) == "tasks" && ++reads == 2;
        else
            _world.BeforeRead = q => RenewalWorld.NameOf(q) == "tasks" && ++reads == 2 ? throw new TimeoutException("dataverse") : Task.CompletedTask; // The first one gave the items.

        var (result, _) = await PassAsync(_world.Make().Only(), "unread", finalDelivery);

        (result.State, result.Code).Should().Be((PlanExecutionState.Failed, ExecutorCodes.PeriodTasksUnread));
        result.Reviews.Should().BeNullOrEmpty();

        (_world.BeforeRead, _world.HasMore) = (null, null);
        Shown((await PassAsync(_world.Make().Only(), "read")).Result).Should().Equal((exists ? RenewalItemCodes.NotNeeded : ExecutorCodes.HeldItemKeepsKey, item.Id));
    }

    [Theory(DisplayName = "405ap: the period has its do-not-pay record, and the plan still holds its two alternatives: the record is answered with its id, and an open item beside it, with a key of the plan or of another rule version, is not needed any more; no second record and no Task, whatever the gate, in an ordinary run and a check pass")]
    [InlineData(3, 3, true, true)]
    [InlineData(3, 3, false, true)]
    [InlineData(3, 3, true, false)]
    [InlineData(3, 3, false, false)]
    [InlineData(3, 2, false, true)]
    [InlineData(3, 2, true, false)]
    [InlineData(2, 3, false, true)]
    [InlineData(2, 3, true, true)]
    [InlineData(2, 3, false, false)]
    [InlineData(2, 2, false, true)]
    public async Task AnExistingRecord_IsAnswered_BesideAnOpenItem(int itemOf, int madeBy, bool held, bool ordinary)
    {
        var item = await HoldAsync(version: itemOf, raised: true);
        var record = await RecordAsync(madeBy);
        var (itemBefore, recordBefore) = (Copy(item), Copy(record));

        foreach (var pass in new[] { "again", "once more" })
        {
            var plan = WithAlternatives(_world.Make().Only(Raise, Due, Grace));
            var (result, _) = await PassAsync(held ? Held(plan) : plan, pass, ordinary: ordinary);

            RecordAnswered(result, record, madeBy == 3 ? null : ExecutorCodes.PeriodTaskExists);
            Shown(result).Should().Equal((RenewalItemCodes.NotNeeded, item.Id));
            Untouched(itemBefore, item);
            Untouched(recordBefore, record);
            Items().Should().Equal(item);
            _world.Members.Should().Equal(Record);
        }
    }

    [Theory(DisplayName = "405ap: the period has its do-not-pay record, and a person closed the item with the plan's own key: the record is answered with its id, and nothing is shown")]
    [InlineData(3, true, false)]
    [InlineData(3, false, false)]
    [InlineData(2, true, false)]
    [InlineData(3, false, true)]
    public async Task AnExistingRecord_IsAnswered_BesideAClosedItem(int madeBy, bool held, bool ordinary)
    {
        var item = await HoldAsync(raised: true);
        Close(item);
        var record = await RecordAsync(madeBy);
        var plan = WithAlternatives(_world.Make().Only(Raise, Due));

        var (result, _) = await PassAsync(held ? Held(plan) : plan, "again", ordinary: ordinary);

        RecordAnswered(result, record, madeBy == 3 ? null : ExecutorCodes.PeriodTaskExists);
        result.Reviews.Should().BeNullOrEmpty();
        _world.Members.Should().Equal(Record);
    }

    [Theory(DisplayName = "405ap: the period has its do-not-pay record, and its Task of an older rule version is open again: the record is answered with its id, and the Task is unchanged and shown as not needed; one that cannot be verified is shown as that")]
    [InlineData(3, true, true)]
    [InlineData(3, false, true)]
    [InlineData(2, true, true)]
    [InlineData(3, true, false)]
    [InlineData(3, false, false)]
    public async Task AnExistingRecord_IsAnswered_BesideAnOpenTask(int madeBy, bool ordinary, bool verified)
    {
        var task = await MadeBeforeAsync(version: 2);
        var record = await RecordAsync(madeBy);
        _world.Events.Add(task.Id, task);
        if (!verified)
            task[EngineEventColumns.ContentHash] = "sha256:" + new string('f', 64);
        var before = Copy(task);

        var (result, _) = await PassAsync(WithAlternatives(_world.Make().Only(Raise, Due)), "again", ordinary: ordinary);

        RecordAnswered(result, record, madeBy == 3 ? null : ExecutorCodes.PeriodTaskExists);
        Shown(result).Should().Equal((verified ? RenewalItemCodes.NotNeeded : ExecutorCodes.PeriodTaskUnproven, task.Id));
        Untouched(before, task);
        _world.Members.Should().BeEquivalentTo(Due, Record);
    }

    [Theory(DisplayName = "405ap: the period has its do-not-pay record and a Task under the plan's own key: a finished one leaves the record answered and no grace Task is made; an open one keeps the open side, as before, and only an ordinary run makes the grace Task")]
    [InlineData(true, true)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(false, false)]
    public async Task AnExistingRecord_BesideTheOwnTask(bool finished, bool ordinary)
    {
        var task = await MadeBeforeAsync(version: 3);
        var record = await RecordAsync(3);
        _world.Events.Add(task.Id, task);
        if (finished)
            _world.Write(task, EventStateColumns.StatusCode, new OptionSetValue(EventStatusCode.Completed), RenewalWorld.Person);

        var (result, _) = await PassAsync(WithAlternatives(_world.Make().Only(Raise, Due, Grace)), "again", ordinary: ordinary);

        result.Reviews.Should().BeNullOrEmpty();
        if (finished)
        {
            RecordAnswered(result, record, null);
            _world.Members.Should().BeEquivalentTo(Due, Record);
            return;
        }

        result.State.Should().Be(PlanExecutionState.Executed, result.Code);
        (result.Intents![1].State, result.Intents[1].Code).Should().Be((nameof(IntentState.NotChosen), ExecutorCodes.PeriodOpenSideKept));
        _world.Members.Should().BeEquivalentTo(ordinary ? [Due, Grace, Record] : [Due, Record]);
    }

    [Theory(DisplayName = "405ap must-not-fire: the period has no do-not-pay record of its own (none, or one of another right, of another period, not verified, or of another rule with another Task type) and has an open item: neither side, no record is made, and the item keeps its code")]
    [InlineData("none", 3)]
    [InlineData("none", 2)]
    [InlineData("of another right", 3)]
    [InlineData("of another right", 2)]
    [InlineData("of another period", 3)]
    [InlineData("of another period", 2)]
    [InlineData("not verified", 3)]
    [InlineData("not verified", 2)]
    [InlineData("of another rule and Task type", 3)]
    [InlineData("of another rule and Task type", 2)]
    public async Task WithoutItsRecord_AnOpenItemGivesNeitherSide(string kind, int itemOf)
    {
        var item = await HoldAsync(version: itemOf, raised: true);
        var record = await RecordAsync(3);
        if (kind == "none")
        {
            _world.Events.Remove(record.Id);
        }
        else if (kind == "of another rule and Task type")
        {
            record[CreateTaskHandler.TypeCodeColumn] = "ASSET.RENEWAL.EARLIER";
            MakeOther("of another slot", record);
        }
        else
        {
            MakeOther(kind, record);
        }

        var rows = _world.Events.Keys.ToList();
        foreach (var ordinary in new[] { true, false })
        {
            var (result, _) = await PassAsync(WithAlternatives(_world.Make().Only(Raise, Due)), "again " + ordinary, ordinary: ordinary);

            NeitherSide(result, item);
            Shown(result).Should().Equal((itemOf == 3 ? ExecutorCodes.HeldItemKeepsKey : ordinary ? ExecutorCodes.PeriodOpenSideKept : RenewalItemCodes.NotNeeded, item.Id));
            _world.Events.Keys.Should().BeEquivalentTo(rows);
        }
    }

    [Theory(DisplayName = "405ap must-not-fire: the period's do-not-pay record is deleted after the side was chosen: no record is made beside the open item")]
    [InlineData(3)]
    [InlineData(2)]
    public async Task ARecordThatIsGoneBeforeTheCreate_IsNotMadeAgain(int madeBy)
    {
        var item = await HoldAsync(raised: true);
        var record = await RecordAsync(madeBy);
        var reads = 0;
        _world.BeforeRead = q =>
        {
            if (RenewalWorld.NameOf(q) == "tasks" && ++reads == 2)
                _world.Events.Remove(record.Id);
            return Task.CompletedTask;
        };

        var (result, _) = await PassAsync(WithAlternatives(_world.Make().Only(Raise, Due)), "again", ordinary: true);

        _world.Events.Should().NotContainKey(record.Id, "the test's premise");
        NeitherSide(result, item);
        _world.Members.Should().BeEmpty();
    }

    [Theory(DisplayName = "405ap: it cannot be read whether the period has its do-not-pay record beside an open item: the run is retried, or the period is still owed, and nothing is said about the item")]
    [InlineData(1, false)]
    [InlineData(1, true)]
    [InlineData(2, false)]
    public async Task AnExistingRecordBesideAnItem_CannotBeRead(int read, bool finalDelivery)
    {
        await HoldAsync(raised: true);
        await RecordAsync(3);
        var reads = 0;
        _world.BeforeRead = q => RenewalWorld.NameOf(q) == "tasks" && ++reads == read ? throw new TimeoutException("dataverse") : Task.CompletedTask;

        var (result, _) = await PassAsync(WithAlternatives(_world.Make().Only(Raise, Due)), "unread", finalDelivery, ordinary: true);

        (result.State, result.Code).Should().Be((PlanExecutionState.Failed, ExecutorCodes.PeriodTasksUnread));
        Shown(result).Should().NotContain(r => r.Code == ExecutorCodes.HeldItemKeepsKey || r.Code == ExecutorCodes.PeriodOpenSideKept);
        _world.Members.Should().Equal(Record);
    }

    [Theory(DisplayName = "405ap: the period's do-not-pay record is of a rule that was in use before, with the Task type the plan gives: a check pass answers it, and an open item whose Task the plan does not hold is not needed, as a create would find")]
    [InlineData(Instruction)]
    [InlineData(Grace)]
    [InlineData(Due)]
    public async Task ARecordOfAFormerRule_IsThePeriodsRecord(string member)
    {
        var item = await HoldAsync(raised: true, member: member);
        var record = await RecordAsync(3);
        Rekey(record, "FORMER", 1, Record);

        var (result, _) = await PassAsync(Held(WithAlternatives(_world.Make().Only(Raise, Due))), "again");

        RecordAnswered(result, record, ExecutorCodes.PeriodTaskExists);
        Shown(result).Should().Equal((RenewalItemCodes.NotNeeded, item.Id));
    }

    /// <summary>The run answered the period's do-not-pay record with the row that is there, and chose no open Task.</summary>
    private static void RecordAnswered(PlanExecutionResult result, Entity record, string? code)
    {
        result.State.Should().Be(PlanExecutionState.Executed, result.Code);
        (result.Intents![1].State, result.Intents[1].Code, result.Intents[1].EventId).Should().Be((nameof(IntentState.AlreadyApplied), code, record.Id));
        result.Intents.Skip(2).Should().NotBeEmpty().And.OnlyContain(i => i.State == nameof(IntentState.NotChosen) && i.Code == ExecutorCodes.PeriodAbandoned && i.EventId == null);
    }

    /// <summary>The period's due Task, open, as rule version <paramref name="version"/> made it before the period was abandoned; it is out of sight until the test adds it.</summary>
    private async Task<Entity> MadeBeforeAsync(int version)
    {
        await _world.RunAsync(_world.Make(version: version).Only(Due), Guid.NewGuid());
        var task = _world.TaskRow(Due);
        _world.Events.Remove(task.Id).Should().BeTrue();
        return task;
    }

    /// <summary>The period's do-not-pay record, made by an evaluation whose gate holds nothing, while there were no held items; with the key of rule version <paramref name="version"/>.</summary>
    private async Task<Entity> RecordAsync(int version)
    {
        ClientDoesNotRenew();
        var items = Items();
        items.ForEach(i => _world.Events.Remove(i.Id));
        await PassAsync(WithAlternatives(_world.Make().Only(Raise, Due)), "record", ordinary: true);
        items.ForEach(i => _world.Events.Add(i.Id, i));
        _world.Members.Should().Equal([Record], "the test's premise");
        var record = _world.TaskRow(Record);
        Rekey(record, RenewalWorld.RuleKey, version, Record);
        return record;
    }

    /// <summary>Gives <paramref name="record"/> the stamps and the key it has when that rule, version and member made it.</summary>
    private static void Rekey(Entity record, string rule, int version, string member)
    {
        record[EngineEventColumns.RuleKey] = rule;
        record[EngineEventColumns.RuleVersion] = version.ToString(CultureInfo.InvariantCulture);
        record[EngineEventColumns.MemberKey] = member;
        record[EngineEventColumns.IntentKey] = IntentId.Compute(RenewalWorld.ActionId.ToString("D"), rule, version, IntentKind.CreateTask, member);
        record.Sealed();
    }

    /// <summary>Makes <paramref name="record"/> a row that is not this period's do-not-pay record.</summary>
    private static void MakeOther(string kind, Entity record)
    {
        switch (kind)
        {
            case "of another right":
                record[EngineEventColumns.EngineRight] = new EntityReference(EngineEventColumns.EngineRightTable, RenewalWorld.OtherRight);
                record.Sealed();
                break;
            case "not verified":
                record[EngineEventColumns.ContentHash] = "sha256:" + new string('f', 64);
                break;
            case "of another period":
                Rekey(record, RenewalWorld.RuleKey, 3, "period:5/do-not-pay");
                break;
            case "of another slot":
                Rekey(record, "OTHER", 3, Record);
                break;
            case "a key of something else":
                record[EngineEventColumns.IntentKey] = "another key";
                record.Sealed();
                break;
            default:
                throw new ArgumentOutOfRangeException(nameof(kind), kind, null);
        }
    }

    [Fact(DisplayName = "405ap: the texts beside a period that gets no do-not-pay record")]
    public void TheTexts_OfARecordThatIsNotMade()
    {
        ExecutorCodes.HeldItemKeepsKeyText.Should().Be(
            "This item keeps the period's 'do not pay' record from being made. If it isn't needed, delete it; closing it is not enough. If you can't delete it, ask someone who can.");
        ExecutorCodes.PeriodOpenSideKeptText.Should().Be("This open work keeps the period's 'do not pay' record from being made.");
        ExecutorCodes.ClosedRecordHeldText.Should().Be("The 'do not pay' record of this period was not made, because this rule's Tasks wait for a person's confirmation.");
    }

    /// <summary>The run made neither side of the period because of <paramref name="row"/>: no intent of it names a row that was made.</summary>
    private static void NeitherSide(PlanExecutionResult result, Entity row)
    {
        result.State.Should().Be(PlanExecutionState.Executed, result.Code);
        result.Intents!.TakeLast(2).Should().OnlyContain(i =>
            i.State == nameof(IntentState.NotChosen) && i.Code == ExecutorCodes.PeriodOpenSideKept && i.EventId == null && i.LookalikeEventId == row.Id);
    }

    private Entity ItemOf(string member) => Items().Single(i => Text(i, EngineEventColumns.MemberKey) == member);

    [Theory(DisplayName = "405n must-fire (uac-r2 2026-12-24): a plan with the period's two alternatives, a row that stands abandoned, and IP did not confirm it or was not asked: the open side runs, so an open item is updated like any other, one that is not out of date is left, and nothing is shown as no longer needed; also when the row changes during the step")]
    [InlineData("IP does not confirm", "out of date")]
    [InlineData("IP does not confirm", "not out of date")]
    [InlineData("the plan does not ask", "out of date")]
    [InlineData("the plan does not ask", "not out of date")]
    [InlineData("the plan does not ask", "the row changes before the pass")]
    [InlineData("the plan does not ask", "the row changes before the write")]
    [InlineData("the switch is off", "out of date")]
    [InlineData("the switch is off", "not out of date")]
    public async Task AnAbandonmentIpDoesNotConfirm_IsNoOutcome(string kind, string state)
    {
        var item = await HoldAsync(raised: true);
        var dates = kind != "IP does not confirm" && state != "not out of date"; // W3 takes no new dates for a period that has a decision, so there the Action's type makes the item out of date.
        if (dates)
            _world.Grant = RenewalWorld.NewGrant;
        else if (state != "not out of date")
            _world.ActionTypes[RenewalWorld.ActionId] = "ASSET.RENEWAL.COMPLETED";
        if (state == "the row changes before the write")
            _world.Lease.Renewed = _ => SetOutcome(paid: false);
        else if (state == "the row changes before the pass")
            _world.BeforeRead = q =>
            {
                if (RenewalWorld.NameOf(q) == "tasks")
                {
                    _world.BeforeRead = null;
                    SetOutcome(paid: false);
                }

                return Task.CompletedTask;
            };
        else
            SetOutcome(paid: false);
        var plan = Unconfirmed(kind);

        var (result, _) = await PassAsync(plan);

        result.State.Should().Be(PlanExecutionState.Executed, result.Code);
        result.Intents![^1].Should().Match<IntentOutcome>(state == "not out of date"
            ? i => i.State == nameof(IntentState.AlreadyApplied) && i.Code == null && i.EventId == item.Id
            : i => i.State == nameof(IntentState.AwaitingConfirmation) && i.Code == ExecutorCodes.HeldItemUpdated && i.EventId == item.Id);
        Shown(result).Should().BeEmpty();
        Description(item).Should().Be(dates ? Lines : null);
        Items().Should().ContainSingle();
        _world.Members.Should().BeEmpty();
    }

    [Theory(DisplayName = "405n must-fire (uac-r2 2026-12-24): the same, for an item of a Task the plan does not hold: nobody says that it is not needed, so it is shown as not updated")]
    [InlineData("IP does not confirm")]
    [InlineData("the plan does not ask")]
    [InlineData("the switch is off")]
    public async Task AnItemOutsideThePlan_WithNoConfirmation_IsShownAsNotUpdated(string kind)
    {
        var item = await HoldAsync(raised: true, member: Instruction);
        SetOutcome(paid: false);

        var (result, _) = await PassAsync(Unconfirmed(kind));

        Shown(result).Should().Equal((ExecutorCodes.HeldItemNotUpdated, item.Id));
    }

    [Theory(DisplayName = "405n (uac-r2 2026-12-24): whether a period the plan does not hold has an outcome cannot be read: retried, or still owed; with the renewal switch off it delays nothing")]
    [InlineData(true, false)]
    [InlineData(true, true)]
    [InlineData(false, false)]
    public async Task AnUnreadableOutcome_IsNotGuessed(bool switchedOn, bool finalDelivery)
    {
        var item = await HoldAsync();
        _world.SwitchedOn = switchedOn;
        _world.BeforeRead = q => RenewalWorld.NameOf(q) == "row" ? throw new TimeoutException("dataverse") : Task.CompletedTask;

        var (result, _) = await PassAsync(_world.Make().Only(), finalDelivery: finalDelivery);

        (result.State, result.Code).Should().Be(switchedOn ? (PlanExecutionState.Failed, ExecutorCodes.RenewalInputsUnavailable) : (PlanExecutionState.Executed, null));
        Shown(result).Should().Equal(switchedOn ? [] : [(RenewalItemCodes.NotPlanned, item.Id)]);
    }

    [Theory(DisplayName = "405al: an earlier period with no record beside a plan that no longer holds the item's period: the rules did finish, so the item is not planned now; with another diagnostic for review it is shown as not updated")]
    [InlineData(PlanDiagnosticKind.RenewalPeriodPassedOver, RenewalItemCodes.NotPlanned)]
    [InlineData(PlanDiagnosticKind.SeriesComplete, RenewalItemCodes.NotPlanned)] // control: information only
    [InlineData(PlanDiagnosticKind.FirstApplicationTypeNotCounted, ExecutorCodes.HeldItemNotUpdated)]
    [InlineData(PlanDiagnosticKind.MissingFact, ExecutorCodes.HeldItemNotUpdated)]
    public async Task AnItemOutsideThePlan_BesideADiagnostic(PlanDiagnosticKind kind, string code)
    {
        var item = await HoldAsync();
        var plan = _world.Make().Only();
        plan = plan with
        {
            Plan = plan.Plan with { Diagnostics = [new PlanDiagnostic { Kind = kind, RuleKey = RenewalWorld.RuleKey, MemberKey = "period:2", Message = "m", MissingFacts = kind == PlanDiagnosticKind.MissingFact ? ["asset.dates.grant"] : [] }] },
        };

        Shown((await PassAsync(plan)).Result).Should().Equal((code, item.Id));
    }

    [Theory(DisplayName = "405d: the right's reinstatements cannot be read after the plan: nothing is said about the item, in both positions of the switch, and the pass is retried, or still owed")]
    [InlineData(true, false)]
    [InlineData(false, false)]
    [InlineData(true, true)]
    [InlineData(false, true)]
    public async Task UnreadReinstatements_SayNothingAboutAnItem(bool switchedOn, bool finalDelivery)
    {
        await HoldAsync();
        _world.SwitchedOn = switchedOn;
        _world.BeforeRead = q =>
        {
            if (RenewalWorld.NameOf(q) == "tasks")
                _world.ReinstatementsFault = new TimeoutException("records");
            return Task.CompletedTask;
        };

        var (result, _) = await PassAsync(_world.Make().Only(), finalDelivery: finalDelivery);

        (result.State, result.Code).Should().Be((PlanExecutionState.Failed, ExecutorCodes.RenewalInputsUnavailable));
        Shown(result).Should().BeEmpty();
    }

    [Theory(DisplayName = "405d must-fire: a reinstatement recorded after the plan leaves the item's period behind and the period's row cannot be read: the item is shown as not needed, in both positions of the switch; above the limit the row's fault is what it was")]
    [InlineData(4, true)]
    [InlineData(4, false)]
    [InlineData(3, true)]
    [InlineData(3, false)]
    public async Task AnUnreadRow_OfASkippedPeriod_IsNotNeeded(int limit, bool switchedOn)
    {
        var item = await HoldAsync();
        _world.SwitchedOn = switchedOn;
        _world.BeforeRead = q =>
        {
            if (RenewalWorld.NameOf(q) == "tasks" && _world.Reinstatements.Count == 0)
                _world.Reinstate(limit);
            return RenewalWorld.NameOf(q) == "row" ? throw new TimeoutException("row") : Task.CompletedTask;
        };

        var (result, _) = await PassAsync(_world.Make().Only());

        if (limit == 3 && switchedOn)
        {
            (result.State, result.Code).Should().Be((PlanExecutionState.Failed, ExecutorCodes.RenewalInputsUnavailable));
            Shown(result).Should().BeEmpty();
            return;
        }

        result.State.Should().Be(PlanExecutionState.Executed);
        Shown(result).Should().Equal((limit == 4 ? RenewalItemCodes.NotNeeded : RenewalItemCodes.NotPlanned, item.Id));
    }

    public static TheoryData<string, bool, bool> ReinstatedPasses()
    {
        var data = new TheoryData<string, bool, bool>();
        foreach (var reinstatement in new[] { "limit 4", "limit 5", "not trusted" })
            foreach (var switchedOn in new[] { true, false })
                foreach (var otherPeriod in new[] { true, false })
                    data.Add(reinstatement, switchedOn, otherPeriod);
        return data;
    }

    [Theory(DisplayName = "405d CheckPeriod must-fire: a pass for a period the right's reinstatements leave behind is refused as well when the plan holds nothing of the period: nothing of it is read, written or shown, and the run says so with the code of the refusal and the period, in both positions of the switch")]
    [MemberData(nameof(ReinstatedPasses))]
    public async Task ACheckPassWithoutAnIntent_IsRefusedToo(string reinstatement, bool switchedOn, bool otherPeriod)
    {
        var item = await HoldAsync(raised: true);
        var before = Copy(item);
        _world.SwitchedOn = switchedOn;
        var record = _world.Reinstate(reinstatement == "limit 5" ? 5 : 4);
        if (reinstatement == "not trusted")
            Shared.Ip.IpReinstatementSamples.ChangedForAPerson(record);
        var plan = otherPeriod ? _world.Make(period: 6) : _world.Make().Only();
        var run = _world.Store(plan, "check-1");
        List<string> read = [];
        _world.BeforeRead = q =>
        {
            read.Add(RenewalWorld.NameOf(q));
            return Task.CompletedTask;
        };
        _world.Lease.Calls.Clear();

        var result = await _world.Executor().ExecuteAsync(_world.RequestOf(plan, run) with { CheckPeriod = Four }, CancellationToken.None);

        var (code, severity) = reinstatement == "not trusted"
            ? (ExecutorCodes.PeriodOutcomeUnknown, RunDiagnosticSeverity.Review) : (ExecutorCodes.PeriodSettled, RunDiagnosticSeverity.Info);
        result.State.Should().Be(PlanExecutionState.Executed);
        result.Intents!.All(i => i.Code == ExecutorCodes.NotInThisPass).Should().BeTrue();
        result.Reviews.Should().ContainSingle().Which.Should().Be(
            new RunDiagnostic(RunDiagnostics.RenewalPeriodReviewKind, severity, MemberKey: "period:4", Code: code));
        read.Should().BeEmpty();
        _world.Lease.Calls.Should().BeEmpty();
        Untouched(before, item);
    }

    [Theory(DisplayName = "405d CheckPeriod: a pass for a period above the limit that the plan does not hold goes on as before: its held item is shown")]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ACheckPassWithoutAnIntent_GoesOnAboveTheLimit(bool switchedOn)
    {
        var item = await HoldAsync();
        _world.SwitchedOn = switchedOn;
        _world.Reinstate(3);

        Shown((await PassAsync(_world.Make().Only())).Result).Should().Equal(("rules.renewal.held_item_not_planned", item.Id));
    }

    [Theory(DisplayName = "405d CheckPeriod: the reinstatements cannot be read and the plan holds nothing of the period: the pass fails with the code and reads nothing, in both positions of the switch, and the next one goes on")]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ACheckPassWithoutAnIntent_IsRetried(bool switchedOn)
    {
        var item = await HoldAsync();
        _world.SwitchedOn = switchedOn;
        _world.ReinstatementsFault = new TimeoutException("records");
        var tasks = 0;
        _world.BeforeRead = q =>
        {
            tasks += RenewalWorld.NameOf(q) == "tasks" ? 1 : 0;
            return Task.CompletedTask;
        };

        var (failed, _) = await PassAsync(_world.Make().Only());

        (failed.State, failed.Code, tasks).Should().Be((PlanExecutionState.Failed, ExecutorCodes.RenewalInputsUnavailable, 0));
        failed.Reviews.Should().BeNull();
        _world.ReinstatementsFault = null;
        Shown((await PassAsync(_world.Make().Only())).Result).Should().Equal(("rules.renewal.held_item_not_planned", item.Id));
    }

    [Theory(DisplayName = "405n: the period's items cannot be read after the plan: the pass is retried, or still owed")]
    [InlineData(false)]
    [InlineData(true)]
    public async Task AFaultedLastLook_IsRetried(bool finalDelivery)
    {
        await HoldAsync();
        _world.BeforeRead = q => RenewalWorld.NameOf(q) == "tasks" ? throw new TimeoutException("dataverse") : Task.CompletedTask;

        var (result, _) = await PassAsync(_world.Make().Only(), finalDelivery: finalDelivery);

        (result.State, result.Code).Should().Be((PlanExecutionState.Failed, ExecutorCodes.PeriodTasksUnread));
    }

    [Theory(DisplayName = "405n must-not-fire: a plan that did not finish planning, or that holds the period without this Task, or whose period's row says nothing, never says \"no longer needed\" or \"not planned now\"; an ordinary run says nothing about an item whose Task it does not plan, and a check pass nothing about one that a person closed")]
    [InlineData("unfinished")]
    [InlineData("the Task is gone from the period")]
    [InlineData("an outcome this version does not know")]
    [InlineData("no check pass")]
    [InlineData("a person closed it")]
    public async Task WhenNobodyCanSay_ItIsShownAsNotUpdated(string kind)
    {
        var item = await HoldAsync(raised: true);
        if (kind == "a person closed it")
            Close(item);
        if (kind == "an outcome this version does not know")
            _world.Write(_world.Renewal, IpRenewalDecisionRules.OutcomeColumn, new OptionSetValue(1));
        var plan = Held(_world.Make().Only(kind == "the Task is gone from the period" ? [Instruction] : []));
        if (kind == "unfinished")
            plan = plan with { Plan = plan.Plan with { Diagnostics = [new PlanDiagnostic { Kind = PlanDiagnosticKind.MissingFact, RuleKey = RenewalWorld.RuleKey, Message = "m", MissingFacts = ["asset.dates.grant"] }] } };

        var result = kind == "no check pass" ? await _world.RunAsync(plan, Guid.NewGuid()) : (await PassAsync(plan)).Result;

        if (kind is "no check pass" or "a person closed it")
            result.Reviews.Should().BeNull();
        else
            Shown(result).Should().Equal((ExecutorCodes.HeldItemNotUpdated, item.Id));
    }

    // ── The write itself ──

    [Theory(DisplayName = "405n must-fire: the write refuses another right, member, rule or source Action, another route, an item that does not wait for a person, and a text with no room")]
    [InlineData("right", EngineEventWriter.MatchKeyChangedCode)]
    [InlineData("member", EngineEventWriter.MatchKeyChangedCode)]
    [InlineData("action", EngineEventWriter.MatchKeyChangedCode)]
    [InlineData("rule", EngineEventWriter.RuleKeyMismatchCode)]
    [InlineData("route", "engine_write.held_plan_route")]
    [InlineData("confirmed", EngineEventWriter.NotHeldItemCode)]
    [InlineData("closed", EngineEventWriter.NotHeldItemCode)]
    [InlineData("no room", "engine_write.description_full")]
    [InlineData("no room for the sentence", "engine_write.description_full")]
    [InlineData("seal", ExecutorCodes.SealRefused)]
    public async Task TheWrite_Refuses(string what, string code)
    {
        var item = await HoldAsync();
        switch (what)
        {
            case "confirmed": _world.Write(item, EngineEventColumns.ConfirmationState, new OptionSetValue((int)EngineConfirmationState.Confirmed)); break;
            case "closed": _world.Write(item, EventStateColumns.StatusCode, new OptionSetValue(EventStatusCode.Closed)); break;
            case "no room" or "no room for the sentence": _world.Write(item, PlanExecutor.DescriptionColumn, new string('x', PlanExecutor.DescriptionMaxLength), RenewalWorld.Person); break;
            case "seal": _world.Write(item, EngineEventColumns.ContentHash, "sha256:" + new string('f', 64)); break;
        }

        var before = Copy(item);

        var result = await RenewalGuards.Events(_world.Entities.Object).PlanHeldItemAgainAsync(
            new EngineRunRoute(what == "route" ? EngineRunKind.Recalculation : EngineRunKind.Evaluation, Guid.NewGuid()),
            new EngineEventHeldPlan(item.Id, new EngineEventStamp(what == "rule" ? "OTHER" : RenewalWorld.RuleKey, "3", "2027.Q2", "sha256:" + new string('3', 64)),
                what == "action" ? RenewalWorld.OtherAction : RenewalWorld.ActionId, what == "right" ? RenewalWorld.OtherRight : RenewalWorld.RightId,
                what == "member" ? Instruction : Due, item.RowVersion, Text(item, EngineEventColumns.RunId), what == "no room" ? [Lines] : [], NotApplied: what == "no room for the sentence"), CancellationToken.None);

        (result.Outcome, result.ReasonCode).Should().Be((EngineEventWriteOutcome.Refused, code));
        Untouched(before, item);
    }

    [Theory(DisplayName = "405n must-fire: the write is for the version and the run the caller read: another of either writes nothing")]
    [InlineData("version")]
    [InlineData("run")]
    [InlineData("neither")]
    public async Task TheWrite_IsForWhatWasRead(string moved)
    {
        var item = await HoldAsync();
        var before = Copy(item);

        var result = await RenewalGuards.Events(_world.Entities.Object).PlanHeldItemAgainAsync(new EngineRunRoute(EngineRunKind.Evaluation, Guid.NewGuid()),
            new EngineEventHeldPlan(item.Id, new EngineEventStamp(RenewalWorld.RuleKey, "3", "2027.Q2", "sha256:" + new string('3', 64)), RenewalWorld.ActionId, RenewalWorld.RightId, Due,
                moved == "version" ? "1" : item.RowVersion, moved == "run" ? Guid.NewGuid().ToString("D") : Text(item, EngineEventColumns.RunId), [], NotApplied: false), CancellationToken.None);

        result.Outcome.Should().Be(moved == "neither" ? EngineEventWriteOutcome.Written : EngineEventWriteOutcome.Conflict);
        if (moved != "neither")
            Untouched(before, item);
    }

    // ── The text ──

    private static readonly TaskEffect Old = new("n", "t", IsTask: true, BaseDate: new DateOnly(2026, 1, 1), DueDate: new DateOnly(2026, 6, 1), FinalDueDate: null);
    private static readonly DateOnly Today = new(2026, 12, 24);

    [Fact(DisplayName = "405n: one line for each date that changed, in one form; none when no date changed")]
    public void OneLinePerDate()
    {
        HeldItemDates.LinesOf(Old, Old, Today).Should().BeEmpty();
        HeldItemDates.LinesOf(Old, Old with { BaseDate = null, DueDate = new DateOnly(2026, 9, 1), FinalDueDate = new DateOnly(2027, 3, 1) }, Today).Should().Equal(
            "The dates were updated on 24 December 2026. Base date: 1 January 2026, now none.",
            "The dates were updated on 24 December 2026. Due date: 1 June 2026, now 1 September 2026.",
            "The dates were updated on 24 December 2026. Final due date: none, now 1 March 2027.");
    }

    [Theory(DisplayName = "405n (uac-r2 2026-12-24): the new lines go above the text that is there, and none of it changes: not the engine's earlier lines, not their line ends or spaces")]
    [InlineData("OWN")]
    [InlineData("OWN\r\nOWN\r\nnote")]
    [InlineData("note\nOWN\nmore")]
    [InlineData("OWN but wrong\r\nOWN\r\n\r\n  note  ")]
    public void TheTextThatIsThere_IsNeverChanged(string pattern)
    {
        const string New = "The dates were updated on 24 December 2026. Due date: 1 June 2026, now none.";
        var before = pattern.Replace("OWN", "The dates were updated on 3 May 2026. Due date: 1 June 2025, now 1 June 2026.", StringComparison.Ordinal);

        HeldItemDates.Above(before, [New], 2000).Should().Be(New + Environment.NewLine + before);
        HeldItemDates.Above(null, [New, Lines], 2000).Should().Be(New + Environment.NewLine + Lines);
    }

    [Fact(DisplayName = "405n (uac-r2 2026-12-24): only the text for a settled period says to close the item, because closing frees no key; the others say to delete it, or to shorten its description. One that was not updated, whose Action is gone or about another right, or whose closed Task keeps the key, says neither. One whose rules marking could not be verified is for an administrator, with no word of a delete (task 405ag)")]
    public void TheTexts_SayWhatHelps()
    {
        RenewalItemCodes.NotNeededText.Should().Contain("Close it");
        string[] others = [ExecutorCodes.HeldItemOtherActionText,
            ExecutorCodes.HeldItemNewerVersionText, RenewalItemCodes.NotPlannedText, ExecutorCodes.HeldItemKeepsKeyText];
        others.Should().OnlyContain(t => t.Contains("delete", StringComparison.OrdinalIgnoreCase));
        ExecutorCodes.HeldItemTextFullText.Should().Contain("Shorten the description");
        ClosureService.NoSourceActionText.Should().Be(
            "This item no longer names the Action it came from (deleted or removed), so it can't be confirmed. If its date still matters, record the Action again.");
        ExecutorCodes.HeldItemNotUpdatedText.Should().Be("This item may be out of date and was not updated. Check it.");
        string[] unverified = [ExecutorCodes.PeriodTaskUnprovenText, RenewalItemCodes.PeriodTaskUnprovenText];
        unverified.Should().OnlyContain(t => t.EndsWith(" Ask an administrator to check it.", StringComparison.Ordinal) && !t.Contains("delete", StringComparison.OrdinalIgnoreCase));
        others.Concat(unverified).Concat([ExecutorCodes.HeldItemTextFullText, ExecutorCodes.HeldItemNotUpdatedText, ExecutorCodes.HeldItemActionMovedText, ClosureService.NoSourceActionText, ExecutorCodes.PeriodBlockedByClosedItemText]).Should().OnlyContain(t => !t.Contains("close it", StringComparison.OrdinalIgnoreCase) && !t.Contains("or close", StringComparison.OrdinalIgnoreCase));
    }

    // ── Helpers ──

    /// <summary>
    /// The period's due Task (or another <paramref name="member"/>'s), held for a person by an ordinary run that stored its plan. <paramref name="beside"/>: the items that are there already are out of sight
    /// meanwhile, so that the run makes one of its own beside them.
    /// </summary>
    private async Task<Entity> HoldAsync(int version = 3, string pass = "first", ContentGate gate = ContentGate.Confirm, Guid? action = null, bool planStored = true, bool raised = false, bool beside = false, string member = Due)
    {
        var plan = Held(_world.Make(version: version, action: action), gate: gate);
        plan = raised ? plan.Only(Raise, member) : plan.Only(member);
        var run = _world.Store(plan, pass, planStored);
        var there = beside ? Items() : [];
        there.ForEach(i => _world.Events.Remove(i.Id));
        (await _world.RunAsync(plan, run)).State.Should().Be(PlanExecutionState.Executed, "the test's premise");
        there.ForEach(i => _world.Events.Add(i.Id, i));
        return Items().Single(r => Text(r, EngineEventColumns.RunId) == run.ToString("D"));
    }

    /// <summary><paramref name="plan"/> with its Tasks held for a person: a rule's do-not-pay record has the gate of its due Task, as the planner gives it.</summary>
    private static RenewalWorld.MadePlan Held(RenewalWorld.MadePlan plan, string release = "2027.Q1-full-draft", ContentGate gate = ContentGate.Confirm) => plan with
    {
        Plan = plan.Plan with { Release = release, Intents = plan.Plan.Intents.Select(i => i is CreateTaskIntent task ? task with { Gate = gate } : i).ToList() },
    };

    /// <summary>The same plan of another rule.</summary>
    private static RenewalWorld.MadePlan Under(string ruleKey, RenewalWorld.MadePlan plan)
    {
        var intents = plan.Plan.Intents.Select(i =>
        {
            var rule = i.Rule with { RuleKey = ruleKey };
            var kind = i is RaiseRenewalIntent ? IntentKind.RaiseRenewal : IntentKind.CreateTask;
            return i with { Trace = i.Trace with { Rule = rule }, IntentId = IntentId.Compute(plan.Plan.Source!.ActionId, rule, kind, i.MemberKey) };
        }).ToList();
        return plan with { Plan = plan.Plan with { Intents = intents }, Inputs = plan.Inputs! with { Periods = plan.Inputs.Periods.Select(p => p with { RuleKey = ruleKey }).ToList() } };
    }

    /// <summary>An evaluation of <paramref name="plan"/>: a check pass for the period, or an <paramref name="ordinary"/> run.</summary>
    private async Task<(PlanExecutionResult Result, Guid Run)> PassAsync(RenewalWorld.MadePlan plan, string pass = "check-1", bool finalDelivery = false, bool ordinary = false, RenewalCheckPeriod? only = null)
    {
        var run = _world.Store(plan, pass);
        return (await _world.Executor().ExecuteAsync(_world.RequestOf(plan, run, finalDelivery) with { CheckPeriod = ordinary ? null : only ?? Four }, CancellationToken.None), run);
    }

    /// <summary>
    /// Leaves <paramref name="item"/>, whose own Action stays <see cref="RenewalWorld.ActionId"/>, as last planned by the run of <paramref name="plan"/>: the one write of an
    /// update, whichever Action's run it is.
    /// </summary>
    private async Task<Guid> LastPlannedAsync(Entity item, RenewalWorld.MadePlan plan, string pass)
    {
        var run = _world.Store(plan, pass);
        var rule = plan.Only(Due).Plan.Intents.Single().Rule;
        var written = await RenewalGuards.Events(_world.Entities.Object).PlanHeldItemAgainAsync(new EngineRunRoute(EngineRunKind.Evaluation, run),
            new EngineEventHeldPlan(item.Id, new EngineEventStamp(rule.RuleKey, rule.Version.ToString(CultureInfo.InvariantCulture), plan.Plan.Release!, rule.ContentHash),
                RenewalWorld.ActionId, RenewalWorld.RightId, Due, item.RowVersion, Text(item, EngineEventColumns.RunId), [Lines], NotApplied: false), CancellationToken.None);
        written.Outcome.Should().Be(EngineEventWriteOutcome.Written, "the test's premise");
        return run;
    }

    /// <summary><paramref name="plan"/>, whose due Task differs from the one the world's facts give in <paramref name="kind"/> alone.</summary>
    private static RenewalWorld.MadePlan Differing(string kind, RenewalWorld.MadePlan plan)
    {
        var task = (CreateTaskIntent)plan.Plan.Intents.Single();
        task = kind switch
        {
            "an earlier due date" => task with { DueDate = new LocalDate(2026, 5, 1) },
            "a later due date" => task with { DueDate = new LocalDate(2026, 8, 1) },
            "another final due date" => task with { FinalDueDate = new LocalDate(2026, 12, 1) },
            "another Task type" => task with { TypeCode = "PAT.ANOTHER" },
            _ => task,
        };
        return plan with { Plan = plan.Plan with { Intents = [task] } };
    }

    /// <summary>The due Task of rule OTHER, held for a person by an ordinary run that stored its plan.</summary>
    private async Task<Entity> HoldOtherRuleAsync()
    {
        var plan = Under("OTHER", Held(_world.Make().Only(Due)));
        (await _world.RunAsync(plan, _world.Store(plan, "first"))).State.Should().Be(PlanExecutionState.Executed, "the test's premise");
        return Items().Single();
    }

    /// <summary>The inputs with an entry for another rule too, of the same slot unless one is given.</summary>
    private static RenewalInputs Also(RenewalInputs inputs, string ruleKey, string? slot) => inputs with
    {
        Periods = [.. inputs.Periods, inputs.Periods.Single() with { RuleKey = ruleKey, Slot = slot ?? inputs.Periods.Single().Slot }],
    };

    private Task<ConfirmResult> ConfirmAsync(Entity item) => _world.Closures().ConfirmAsync(
        item.Id, new TaskConfirmRequest(RenewalWorld.RightId, item.RowVersion),
        new ClosureCaller(RenewalWorld.Person, new DateOnly(2026, 1, 1), (_, _) => Task.FromResult(true)), CancellationToken.None);

    /// <summary>An attempt to accept <paramref name="item"/> as a held change; what follows the check of the row itself is never asked.</summary>
    private Task<FieldWriteResult> AcceptAsync(Entity item)
    {
        var other = new Recalculation.RecalculationWorld();
        return new AcceptHeldChangeService(_world.Entities.Object, other.Fields(), _world.Guard(), other.ChangeSets.Store, other.Judge(),
            Microsoft.Extensions.Logging.Abstractions.NullLogger<AcceptHeldChangeService>.Instance).AcceptAsync(item.Id, item.Id, RenewalWorld.Person, item.RowVersion, CancellationToken.None);
    }

    /// <summary>A person makes <paramref name="action"/> about another right.</summary>
    private void Move(Guid action) => _world.Events[action][EngineEventRegardingLock.RightColumn] = new EntityReference("sprk_ipright", RenewalWorld.OtherRight);

    /// <summary>A person closes an item without confirming it.</summary>
    private void Close(Entity item) => _world.Write(item, EventStateColumns.StatusCode, new OptionSetValue(EventStatusCode.Closed), RenewalWorld.Person);

    /// <summary>A plan of now with the period's two alternatives, for which IP does not confirm an abandonment, for one of three reasons.</summary>
    private RenewalWorld.MadePlan Unconfirmed(string kind)
    {
        _world.SwitchedOn = kind != "the switch is off";
        var plan = _world.Make();
        return Held(WithAlternatives(kind == "the plan does not ask" ? plan.Only(Due) : plan.Only(Raise, Due)));
    }

    // ── The confirmation of an item whose plan carries the period's two alternatives (slice 2h) ──

    private static readonly string IpLease = IpRenewalPeriodWriter.LeaseIdOf(RenewalWorld.RightId);

    /// <summary>
    /// The open side's due item, held although the period stands abandoned with IP's intact record: the client's instruction was withdrawn when the plan ran, so IP
    /// answered open. With <paramref name="record"/> the instruction stands, and IP answered open because its Decision Record was "missing" or "damaged".
    /// </summary>
    private async Task<Entity> HoldBesideAnAbandonmentAsync(bool withdrawn = true, string? record = null)
    {
        ClientDoesNotRenew();
        await _world.RunAsync(_world.Make().Only(Raise), Guid.NewGuid());
        _world.Renewal.GetAttributeValue<OptionSetValue>(IpRenewalDecisionRules.OutcomeColumn).Value.Should().Be((int)IpFactCodes.OutcomeAbandoned, "the test's premise");
        var written = _world.Records.Values.Should().ContainSingle("the test's premise").Subject;
        if (record == "missing")
            _world.Records.Clear();
        else if (record == "damaged")
            written[IpRenewalDecisionWriter.RecordFactSnapshotColumn] = "{}"; // No longer the record of this decision.
        else
            Instruct(null);
        var plan = Held(WithAlternatives(_world.Make().Only(Raise, Due)));
        var (result, _) = await PassAsync(plan, "held", ordinary: true);
        result.Intents![^2].Code.Should().Be(ExecutorCodes.PeriodNotConfirmed, "the test's premise");
        if (!withdrawn)
            ClientDoesNotRenew();
        _world.Lease.Calls.Clear();
        _world.Log.Clear();
        return Items().Single();
    }

    private void Instruct(int? instruction, long? scope = null)
    {
        var right = _world.Rights[RenewalWorld.RightId];
        right[IpRenewalDecisionWriter.InstructionColumn] = instruction is { } i ? new OptionSetValue(i) : null;
        right[IpRenewalDecisionWriter.ScopeColumn] = scope is { } s ? new OptionSetValue((int)s) : null;
    }

    /// <summary>What IP says now: through its standing entry, and through the read the confirmation uses.</summary>
    private async Task BothSayAsync(IpRenewalPeriodStanding standing)
    {
        (await _world.Decisions().RecordStandingDecisionAsync(IpRenewalDecisionInput.ForStanding(_world.Renewal.Id), CancellationToken.None)).PeriodStanding.Should().Be(standing);
        (await _world.Decisions().ReadPeriodStandingAsync(_world.Renewal.Id, RenewalWorld.RightId, RenewalWorld.Period, CancellationToken.None)).Standing.Should().Be(standing);
        _world.Lease.Calls.Clear();
        _world.Log.Clear();
    }

    private void ConfirmedWith(ConfirmResult result, Entity item, string? note)
    {
        result.Refusal.Should().BeNull();
        result.Value!.Note.Should().Be(note);
        item.GetAttributeValue<OptionSetValue>(EngineEventColumns.ConfirmationState).Value.Should().Be((int)EngineConfirmationState.Confirmed);
        LeasesAreFree();
    }

    private void RefusedWith(ConfirmResult result, Entity before, Entity item, int status, string text)
    {
        result.Value.Should().BeNull();
        (result.Refusal!.Status, result.Refusal.Detail, result.Refusal.Extensions).Should().Be((status, text, null), "the general text: it names no abandonment and no record");
        Untouched(before, item);
        LeasesAreFree();
    }

    private void LeasesAreFree() =>
        (_world.Lease.IsHeld(IpLease), _world.Lease.IsHeld(RenewalRightGuard.LeaseIdOf(RenewalWorld.RightId))).Should().Be((false, false), "both leases are given back");

    /// <remarks>
    /// The Decision Record cases are the ones a confirmation meets: the client's instruction is as it was planned from. A withdrawn instruction and the scope Monitor
    /// only are inputs of the plan (the fingerprint holds them), so in production the item is out of date before IP is asked; the inputs of these tests hold the grant
    /// date only. Those cases prove how IP's answer "open" is read, whatever its reason.
    /// </remarks>
    [Theory(DisplayName = "405n must-not-fire (uac-r2 2026-12-24): a period that stands abandoned on its row, but that IP does not confirm (its Decision Record is missing or damaged; also the instruction was withdrawn, or the scope is Monitor only): the open side's item is confirmed in both positions of the renewal switch, with no note")]
    [InlineData("the record is missing", true)]
    [InlineData("the record is missing", false)]
    [InlineData("the record is damaged", true)]
    [InlineData("the record is damaged", false)]
    [InlineData("withdrawn", true)]
    [InlineData("withdrawn", false)]
    [InlineData("Monitor only", true)]
    [InlineData("Monitor only", false)]
    public async Task IpSaysOpen_TheItemIsConfirmed(string kind, bool switchedOn)
    {
        var item = await HoldBesideAnAbandonmentAsync(record: kind.StartsWith("the record is ", StringComparison.Ordinal) ? kind["the record is ".Length..] : null);
        if (kind == "Monitor only")
            Instruct(659490002, IpFactCodes.RenewalScopeMonitorOnly);
        _world.Rights[RenewalWorld.RightId].GetAttributeValue<OptionSetValue>(IpRenewalDecisionWriter.InstructionColumn)?.Value
            .Should().Be(kind == "withdrawn" ? null : 659490002, "the test's premise");
        await BothSayAsync(IpRenewalPeriodStanding.Open);
        _world.SwitchedOn = switchedOn;

        ConfirmedWith(await ConfirmAsync(item), item, note: null);

        var own = RenewalRightGuard.LeaseIdOf(RenewalWorld.RightId);
        _world.Lease.Calls.Should().Equal(
            $"acquire {own}",
            $"acquire {IpLease}", $"renew {IpLease}", $"release {IpLease}",
            $"acquire {IpLease}", $"renew {IpLease}", $"release {IpLease}",
            $"renew {own}", $"release {own}");
        if (switchedOn)
            _world.Log.Skip(_world.Log.LastIndexOf("renew") + 1).First().Should().Be("read row", "the period's own row is the last read about the period");
    }

    [Theory(DisplayName = "405n must-fire (uac-r2 2026-12-24): IP confirms the abandonment, or says that the period is settled: the item is out of date with the general text and nothing is written; with the renewal switch off it is confirmed with the note")]
    [InlineData("confirmed", true)]
    [InlineData("confirmed", false)]
    [InlineData("the right is closed as lapsed", true)]
    [InlineData("the right is closed as lapsed", false)]
    public async Task IpSaysEnded_TheItemIsOutOfDate(string kind, bool switchedOn)
    {
        var item = await HoldBesideAnAbandonmentAsync(withdrawn: false);
        if (kind != "confirmed")
            Lapsed();
        await BothSayAsync(kind == "confirmed" ? IpRenewalPeriodStanding.StandingAbandoned : IpRenewalPeriodStanding.Settled);
        _world.SwitchedOn = switchedOn;
        var before = Copy(item);

        var result = await ConfirmAsync(item);

        if (switchedOn)
            RefusedWith(result, before, item, 409, RenewalItemCodes.OutOfDateText);
        else
            ConfirmedWith(result, item, note: RenewalItemCodes.OutOfDate);
        _world.Lease.Calls.Count(c => c == "acquire " + IpLease).Should().Be(1, "an end is not asked twice");
    }

    [Theory(DisplayName = "405n must-fire (uac-r2 2026-12-24): IP cannot answer now, or refuses to judge the row or the right: 503 with the renewal switch on, nothing is written and IP's code is only in the log; off, only the note, unless our own lease ended too, which is needed in both positions")]
    [InlineData("busy", true)]
    [InlineData("busy", false)]
    [InlineData("the lease is lost", true)]
    [InlineData("the lease is lost", false)]
    [InlineData("a fault", true)]
    [InlineData("a fault", false)]
    [InlineData("not_found", true)]
    [InlineData("not_found", false)]
    public async Task IpDoesNotAnswer_Is503_OrNoted(string kind, bool switchedOn)
    {
        var item = await HoldBesideAnAbandonmentAsync();
        _world.SwitchedOn = switchedOn;
        var code = kind switch
        {
            "busy" => IpRenewalDecisionRules.BusyCode,
            "the lease is lost" => IpRenewalDecisionRules.LeaseLostCode,
            "a fault" => IpRenewalDecisionRules.UnavailableCode,
            _ => IpRenewalDecisionRules.NotFoundCode,
        };
        switch (kind)
        {
            case "busy": await _world.Lease.TryAcquireAsync(IpLease, null, TimeSpan.FromMinutes(1), CancellationToken.None); break;
            case "the lease is lost": _world.Lease.Renewed = id => _world.Lease.Advance(id == IpLease ? IpRenewalPeriodWriter.LeaseDuration : TimeSpan.Zero); break;
            case "a fault": _world.Lease.Fails = (operation, id) => operation == "renew" && id == IpLease; break;
            default: _world.Rights[RenewalWorld.RightId][IpRenewalPeriodWriter.RightStateColumn] = new OptionSetValue(1); break;
        }

        var before = Copy(item);

        var result = await ConfirmAsync(item);

        if (kind == "busy")
            _world.Lease.Advance(TimeSpan.FromMinutes(5));
        if (switchedOn || kind == "the lease is lost") // There the clock moved past our own lease too, which is needed in both positions.
        {
            RefusedWith(result, before, item, 503, RenewalItemCodes.UnavailableText);
            result.Refusal!.ErrorCode.Should().Be(ClosureCodes.Unavailable);
        }
        else
        {
            ConfirmedWith(result, item, note: RenewalItemCodes.Unavailable);
        }

        _world.ClosureLog.Text.Should().Contain(code);
    }

    [Theory(DisplayName = "405n must-fire (uac-r2 2026-12-24): IP confirms the abandonment, or cannot answer, between the comparison and the write: nothing is written; with the renewal switch off, only the note")]
    [InlineData("confirms", true)]
    [InlineData("confirms", false)]
    [InlineData("cannot answer", true)]
    [InlineData("cannot answer", false)]
    public async Task IpIsAskedAgainBeforeTheWrite(string second, bool switchedOn)
    {
        var item = await HoldBesideAnAbandonmentAsync();
        _world.SwitchedOn = switchedOn;
        var asked = 0;
        _world.Lease.Fails = (operation, id) =>
        {
            if ((operation, id) != ("acquire", IpLease) || ++asked != 2)
                return false;
            if (second == "confirms")
                ClientDoesNotRenew();
            return second == "cannot answer";
        };
        var before = Copy(item);

        var result = await ConfirmAsync(item);

        asked.Should().Be(2);
        if (!switchedOn)
            ConfirmedWith(result, item, note: second == "confirms" ? RenewalItemCodes.OutOfDate : RenewalItemCodes.Unavailable);
        else if (second == "confirms")
            RefusedWith(result, before, item, 409, RenewalItemCodes.OutOfDateText);
        else
            RefusedWith(result, before, item, 503, RenewalItemCodes.UnavailableText);
    }

    [Theory(DisplayName = "405n must-fire (uac-r2 2026-12-24): the period's row says it stands abandoned only in the last read before the write, so IP was not asked in this step: the item is out of date and nothing is written; asked again, IP answers and the item is confirmed. A plan without the two alternatives never asks IP")]
    [InlineData(true)]
    [InlineData(false)]
    public async Task AbandonedInTheLastRead_IsOutOfDate(bool alternatives)
    {
        await _world.RunAsync(_world.Make().Only(Raise), Guid.NewGuid());
        await PassAsync(alternatives ? Held(WithAlternatives(_world.Make().Only(Raise, Due))) : Held(_world.Make().Only(Raise, Due)), "held", ordinary: true);
        var item = Items().Single();
        _world.Lease.Calls.Clear();
        _world.Lease.Renewed = id =>
        {
            if (id == RenewalRightGuard.LeaseIdOf(RenewalWorld.RightId))
                SetOutcome(paid: false);
        };
        var before = Copy(item);

        var result = await ConfirmAsync(item);

        RefusedWith(result, before, item, 409, RenewalItemCodes.OutOfDateText);
        _world.Lease.Calls.Should().NotContain("acquire " + IpLease);
    }

    [Theory(DisplayName = "405n must-fire (uac-r2 2026-12-24): IP is asked only when everything else is as it was planned: a changed fact is out of date although IP could not answer; and the plan must be the item's own and carry the alternatives of its rule and period")]
    [InlineData("a changed fact")]
    [InlineData("a plan without alternatives")]
    public async Task IpIsNotAsked_WhenItsAnswerDoesNotMatter(string kind)
    {
        Entity item;
        if (kind == "a changed fact")
        {
            item = await HoldBesideAnAbandonmentAsync();
            _world.Grant = RenewalWorld.NewGrant;
        }
        else
        {
            item = await HoldAsync(raised: true);
            SetOutcome(paid: false);
            _world.Store(Held(WithAlternatives(_world.Make().Only(Due))), "another plan of the right");
        }

        await _world.Lease.TryAcquireAsync(IpLease, null, TimeSpan.FromMinutes(1), CancellationToken.None);
        _world.Lease.Calls.Clear();
        var before = Copy(item);

        var result = await ConfirmAsync(item);

        _world.Lease.Advance(TimeSpan.FromMinutes(5));
        RefusedWith(result, before, item, 409, RenewalItemCodes.OutOfDateText);
        _world.Lease.Calls.Should().NotContain(c => c.EndsWith(IpLease, StringComparison.Ordinal));
    }

    /// <summary>The right is closed, and its closed reason says that it lapsed.</summary>
    private void Lapsed()
    {
        var reason = new Entity(IpStatusRules.ClosedReasonTable, Guid.NewGuid()) { ["sprk_code"] = IpRenewalDecisionWriter.LapsedClosedReasonCode };
        _world.ClosedReasons[reason.Id] = reason;
        var right = _world.Rights[RenewalWorld.RightId];
        right[IpStatusRules.LifecycleColumn] = new OptionSetValue((int)IpStatusRules.ClosedLifecycle);
        right[IpStatusRules.ClosedReasonColumn] = new EntityReference(IpStatusRules.ClosedReasonTable, reason.Id);
    }

    /// <summary>The client's standing instruction for the right is not to renew: W5 abandons the period, and confirms it, when it is asked.</summary>
    private void ClientDoesNotRenew() => _world.Rights[RenewalWorld.RightId][IpRenewalDecisionWriter.InstructionColumn] = new OptionSetValue(659490002);

    /// <summary>
    /// The plan of the due Task, and the grace Task when it holds one, as one side of the period's two alternatives, after the do-not-pay record (and after the raise, when the plan
    /// holds it). The record has the due Task's gate.
    /// </summary>
    private static RenewalWorld.MadePlan WithAlternatives(RenewalWorld.MadePlan plan)
    {
        var due = plan.Plan.Intents.OfType<CreateTaskIntent>().Single(i => i.MemberKey == Due);
        return plan with
        {
            Plan = plan.Plan with
            {
                Intents =
                [
                    .. plan.Plan.Intents.OfType<RaiseRenewalIntent>(),
                    due with { MemberKey = Record, IntentId = IntentId.Compute(RenewalWorld.ActionId.ToString("D"), due.Rule, IntentKind.CreateTask, Record), Alternative = PlanAlternative.DoNotPayRecord, ClosedOutcome = ContentCompletionOutcome.Abandoned },
                    .. plan.Plan.Intents.OfType<CreateTaskIntent>().Select(i => i with { Alternative = PlanAlternative.OpenTasks }),
                ],
            },
        };
    }

    /// <summary>The columns of the one write to an engine row, sorted.</summary>
    private List<string> WrittenColumns() => _world.Entities.Invocations
        .Single(i => i.Method.Name == nameof(IGenericEntityService.UpdateIfRowVersionMatchesAsync) && (string)i.Arguments[0] == EngineEventColumns.Table)
        .Arguments[3].As<Dictionary<string, object>>().Keys.Order(StringComparer.Ordinal).ToList();

    private RunRecorder Runs() => new(_world.Entities.Object, new RecordOwnershipResolverDouble(), TimeProvider.System, Microsoft.Extensions.Logging.Abstractions.NullLogger<RunRecorder>.Instance);

    private void SetOutcome(bool paid)
    {
        var row = _world.Renewal;
        _world.Write(row, IpRenewalDecisionRules.OutcomeColumn, new OptionSetValue(paid ? 100000001 : (int)IpFactCodes.OutcomeAbandoned));
        if (paid)
            return;
        _world.Write(row, IpRenewalDecisionRules.DecisionColumn, new OptionSetValue((int)IpRenewalDecisionRules.DecisionAbandon));
        _world.Write(row, IpRenewalDecisionRules.DecisionActorColumn, new OptionSetValue((int)IpRenewalDecisionRules.ActorStanding));
    }

    /// <summary>The items held for a person, and the ones a person closed.</summary>
    private List<Entity> Items() => _world.Events.Values.Where(r => r.GetAttributeValue<OptionSetValue>(EngineEventColumns.ConfirmationState)?.Value == (int)EngineConfirmationState.Pending).ToList();

    private List<string> Writes() => _world.Entities.Invocations.Where(i => i.Method.Name == nameof(IGenericEntityService.UpdateIfRowVersionMatchesAsync))
        .Where(i => (string)i.Arguments[0] == EngineEventColumns.Table).Select(i => (string)i.Arguments[2]).ToList();

    /// <summary>The rows a run shows, with their codes. A refused record has no row (<see cref="RefusedRecords"/>).</summary>
    private static List<(string? Code, Guid Id)> Shown(PlanExecutionResult result) =>
        (result.Reviews ?? []).Where(r => r is { Kind: RunDiagnostics.RenewalPeriodReviewKind, Severity: RunDiagnosticSeverity.Review } and not { Code: ExecutorCodes.ClosedRecordHeld })
            .Select(r => (r.Code, r.RowIds!.Single())).ToList();

    /// <summary>The do-not-pay records a run lists as refused: the rule and the period.</summary>
    private static List<(string? Rule, string? Period)> RefusedRecords(PlanExecutionResult result) =>
        (result.Reviews ?? []).Where(r => r is { Kind: RunDiagnostics.RenewalPeriodReviewKind, Severity: RunDiagnosticSeverity.Review, Code: ExecutorCodes.ClosedRecordHeld, RowIds: null })
            .Select(r => (r.RuleKey, r.MemberKey)).ToList();

    private static string? Text(Entity row, string column) => row.GetAttributeValue<string>(column);

    private static string? Description(Entity row) => Text(row, PlanExecutor.DescriptionColumn);

    private static Entity Copy(Entity row)
    {
        var copy = new Entity(row.LogicalName, row.Id) { RowVersion = row.RowVersion };
        copy.Attributes.AddRange(row.Attributes);
        return copy;
    }

    private static List<string> Changed(Entity before, Entity after) =>
        after.Attributes.Where(a => !before.Contains(a.Key) || !Equals(before[a.Key], a.Value)).Select(a => a.Key).Where(c => c != "modifiedby").ToList();

    private static void Untouched(Entity before, Entity after)
    {
        after.RowVersion.Should().Be(before.RowVersion);
        after.Attributes.Should().BeEquivalentTo(before.Attributes);
    }
}
