using FluentAssertions;
using Microsoft.Extensions.Logging;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Messages;
using Spaarke.Dataverse.Ip;
using Sprk.Bff.Api.Services.Ip;
using Sprk.Bff.Api.Services.Ip.Renewals;
using Sprk.Bff.Api.Tests.Services.Signals;
using Sprk.Bff.Api.Tests.Shared.Ip;
using Xunit;

namespace Sprk.Bff.Api.Tests.Integration.DataMutation.Ip;

/// <summary>
/// spaarke-ip-module-r1: a user may change the decision on a renewal period until it is paid or the right has lapsed. W5's entry for that change, over the real
/// Decision Record writer: the record first, then the row, both under the right's lease.
/// </summary>
public sealed partial class IpRenewalDecisionWriterTests
{
    private const string NoDecision = "NONE";

    private Task<IpRenewalWriteResult> ChangeTo(
        string decision, string? reason = Why, Guid? by = null, string? seen = null, Func<CancellationToken, Task<bool>>? mayChange = null)
    {
        ByHand();
        return OverTheStoredRecords().Writer.RecordDecisionChangeAsync(
            IpRenewalDecisionInput.ForDecisionChange(Renewal, decision, by ?? Ann, reason, seen ?? Row.RowVersion), mayChange ?? MayWrite, CancellationToken.None);
    }

    /// <summary>The change as its Decision Record states it.</summary>
    private static IpDecisionChangeFacts ChangeIn(Entity record) => IpPeriodCloseRecords.StatedFactsOf(record).Should().BeOfType<IpDecisionChangeFacts>().Subject;

    /// <summary>Puts the row at <paramref name="decision"/>, as a closure left it, a while ago.</summary>
    private async Task TheRowIsAt(string decision)
    {
        if (decision != NoDecision)
            (await Decide(decision, decision == IpRenewalDecisionKey.Abandon ? SecretReason : null)).Outcome.Should().Be(IpRenewalWriteOutcome.Written);
        _records.Clear(); // the engine's record of that decision, by another writer than the one here
        _transactions.Clear();
    }

    /// <summary>The columns of a change besides the decision, its actor, who, when and the reason; absent: not written.</summary>
    public static TheoryData<string, string, string, string> ChangeCells => new()
    {
        { NoDecision, IpRenewalDecisionKey.Pay, "-", "INSTRUCTED" },
        { NoDecision, IpRenewalDecisionKey.Hold, "ON_HOLD", "-" },
        { NoDecision, IpRenewalDecisionKey.Abandon, "ABANDONED", "ABANDONED" },
        { IpRenewalDecisionKey.Pay, IpRenewalDecisionKey.Hold, "ON_HOLD", "EMPTY" },
        { IpRenewalDecisionKey.Pay, IpRenewalDecisionKey.Abandon, "ABANDONED", "ABANDONED" },
        { IpRenewalDecisionKey.Hold, IpRenewalDecisionKey.Pay, "EMPTY", "INSTRUCTED" },
        { IpRenewalDecisionKey.Hold, IpRenewalDecisionKey.Abandon, "ABANDONED", "ABANDONED" },
        { IpRenewalDecisionKey.Abandon, IpRenewalDecisionKey.Pay, "EMPTY", "INSTRUCTED" },
        { IpRenewalDecisionKey.Abandon, IpRenewalDecisionKey.Hold, "ON_HOLD", "EMPTY" },
    };

    [Theory]
    [MemberData(nameof(ChangeCells))]
    public async Task AChange_IsRecordedAndWritten_WithItsColumnsAndNoOther(string from, string to, string outcome, string pipeline)
    {
        await TheRowIsAt(from);
        var before = Copy(Row);

        var result = await ChangeTo(to, by: Ben);

        result.Should().Be(new IpRenewalWriteResult(IpRenewalWriteOutcome.Written, Renewal, IpRenewalDecisionRules.WrittenCode, IpRenewalPeriodStanding.Open));
        var record = _recordStore.Created.Should().ContainSingle().Subject;
        var facts = ChangeIn(record);
        (facts.ChangedDecision, facts.PriorDecision, facts.ChangedBy, facts.RenewalId, facts.RightId, facts.PeriodNumber).Should().Be((to, from, Ben, Renewal, Right, 4));
        facts.PriorDecidedOn.Should().Be(before.GetAttributeValue<DateTime?>("sprk_decidedon"));
        (record.Id, record.GetAttributeValue<string>("sprk_reason")).Should().Be((facts.RecordId, Why));

        var update = _transactions.Should().ContainSingle().Which.Should().ContainSingle().Which.Should().BeOfType<UpdateRequest>().Subject;
        (update.ConcurrencyBehavior, update.Target.RowVersion).Should().Be((ConcurrencyBehavior.IfRowVersionMatches, before.RowVersion));
        var expected = new Dictionary<string, object?>
        {
            ["sprk_decision"] = to switch
            {
                IpRenewalDecisionKey.Pay => IpRenewalDecisionRules.DecisionPay,
                IpRenewalDecisionKey.Hold => IpRenewalDecisionRules.DecisionHold,
                _ => IpRenewalDecisionRules.DecisionAbandon,
            },
            ["sprk_decisionactor"] = IpRenewalDecisionRules.ActorUser,
            ["sprk_decidedbyid"] = Ben,
            ["sprk_decidedon"] = facts.DecidedOnToWrite,
            ["sprk_decisionreason"] = Why,
        };
        if (outcome != "-")
            expected["sprk_outcome"] = outcome switch { "ON_HOLD" => IpFactCodes.OutcomeOnHold, "ABANDONED" => IpFactCodes.OutcomeAbandoned, _ => (long?)null };
        if (pipeline != "-")
            expected["sprk_pipeline"] = pipeline switch { "INSTRUCTED" => IpRenewalDecisionRules.PipelineInstructedToPay, "ABANDONED" => IpRenewalDecisionRules.PipelineAbandoned, _ => (long?)null };
        update.Target.Attributes.ToDictionary(a => a.Key, a => a.Value switch { OptionSetValue o => (long)o.Value, EntityReference r => r.Id, var v => v })
            .Should().BeEquivalentTo(expected);
        DecidedOn.Should().Be(facts.DecidedOnToWrite!.Value, "the record and the row share one moment");
        if (facts.PriorDecidedOn is { } prior)
            DecidedOn.Should().BeAfter(prior);
        _log.Messages.Should().NotContain(m => m.Contains("secret-qwop") || m.Contains(SecretReason));
    }

    [Fact]
    public async Task AChangeWithoutAReason_EmptiesTheColumn_AndItsRecordSaysThatThereIsNone()
    {
        await TheRowIsAt(IpRenewalDecisionKey.Pay);
        Row["sprk_decisionreason"] = SecretReason;

        (await ChangeTo(IpRenewalDecisionKey.Hold, "  ")).Outcome.Should().Be(IpRenewalWriteOutcome.Written);

        Row.Contains("sprk_decisionreason").Should().BeFalse();
        var record = _recordStore.Created.Should().ContainSingle().Subject;
        (ChangeIn(record).ReasonHash, record.Contains("sprk_reason")).Should().Be((null, false));
    }

    /// <summary>The rights are asked before the record and again before the row; a lost right is the same code at either point.</summary>
    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(2)]
    public async Task TheRightsAreAskedBeforeTheRecord_AndAgainBeforeTheRow(int yes)
    {
        var (asked, recorded) = (0, new List<int>());
        var before = Copy(Row);
        ByHand();

        var result = await ChangeTo(IpRenewalDecisionKey.Pay, mayChange: _ =>
        {
            recorded.Add(_recordStore.Created.Count);
            return Task.FromResult(asked++ < yes);
        });

        recorded.Should().Equal(yes == 0 ? [0] : [0, 1]);
        _recordStore.Created.Should().HaveCount(yes == 0 ? 0 : 1);
        if (yes == 2)
        {
            result.Outcome.Should().Be(IpRenewalWriteOutcome.Written);
            return;
        }

        Is(result, IpRenewalWriteOutcome.Refused, IpRenewalDecisionRules.WriteNotHeldCode);
        _transactions.Should().BeEmpty();
        (Row.RowVersion, Row.Attributes).Should().BeEquivalentTo((before.RowVersion, before.Attributes));
    }

    /// <summary>The row's write failed after the record. The same request a minute later finds the record and lands on its moment.</summary>
    [Fact]
    public async Task TheSameChangeAgain_AfterTheRowsWriteFailed_HasOneRecord_AndTheRowGetsThatRecordsMoment()
    {
        _beforeApply = () => throw new TimeoutException("scripted");
        Is(await ChangeTo(IpRenewalDecisionKey.Pay), IpRenewalWriteOutcome.Unavailable, IpRenewalDecisionRules.UnavailableCode);
        var first = ChangeIn(_recordStore.Created.Should().ContainSingle().Subject).DecidedOnToWrite;
        _beforeApply = null;
        _time.Advance(TimeSpan.FromMinutes(1));

        (await ChangeTo(IpRenewalDecisionKey.Pay)).Outcome.Should().Be(IpRenewalWriteOutcome.Written);

        _recordStore.Created.Should().ContainSingle();
        DecidedOn.Should().Be(first!.Value);
    }

    [Theory]
    [InlineData("another reason")]
    [InlineData("no reason")]
    [InlineData("another decision")]
    [InlineData("another person")]
    public async Task AnotherChangeOfTheSameRow_HasItsOwnRecord_LaterThanTheOneThatDidNotLand(string other)
    {
        _beforeApply = () => throw new TimeoutException("scripted");
        await ChangeTo(IpRenewalDecisionKey.Pay);
        _beforeApply = null;

        var result = await ChangeTo(
            other == "another decision" ? IpRenewalDecisionKey.Hold : IpRenewalDecisionKey.Pay,
            other switch { "another reason" => "Another reason.", "no reason" => null, _ => Why }, other == "another person" ? Ben : Ann);

        result.Outcome.Should().Be(IpRenewalWriteOutcome.Written);
        _recordStore.Created.Should().HaveCount(2);
        var (first, second) = (ChangeIn(_recordStore.Created[0]), ChangeIn(_recordStore.Created[1]));
        second.RecordId.Should().NotBe(first.RecordId);
        second.DecidedOnToWrite!.Value.Should().BeAfter(first.DecidedOnToWrite!.Value);
        DecidedOn.Should().Be(second.DecidedOnToWrite.Value);
        Row.GetAttributeValue<EntityReference>("sprk_decidedbyid").Id.Should().Be(second.ChangedBy);
    }

    [Fact]
    public async Task ThreeChangesWithinOneSecond_HaveThreeRecords_AtLaterAndLaterMoments()
    {
        foreach (var decision in new[] { IpRenewalDecisionKey.Pay, IpRenewalDecisionKey.Hold, IpRenewalDecisionKey.Pay })
            (await ChangeTo(decision)).Outcome.Should().Be(IpRenewalWriteOutcome.Written);

        var changes = _recordStore.Created.Select(ChangeIn).ToList();
        changes.Should().HaveCount(3);
        changes.Select(c => c.RecordId).Should().OnlyHaveUniqueItems();
        changes.Select(c => c.DecidedOnToWrite!.Value).Should().BeInAscendingOrder().And.OnlyHaveUniqueItems();
        DecidedOn.Should().Be(changes[^1].DecidedOnToWrite!.Value);
    }

    [Fact]
    public async Task AnOwnWriteThatLanded_AndIsAnsweredWithAVersionMismatch_IsFoundOnTheRow_WithOneRecord()
    {
        TheUpdateIsSentAgainAfterItLanded();

        (await ChangeTo(IpRenewalDecisionKey.Hold)).Should()
            .Be(new IpRenewalWriteResult(IpRenewalWriteOutcome.AlreadyWritten, Renewal, IpRenewalDecisionRules.AlreadyWrittenCode, IpRenewalPeriodStanding.Open));

        _transactions.Should().ContainSingle();
        _recordStore.Created.Should().ContainSingle();
    }

    /// <summary>The row moved under the write: what the other writer left stands, and this change has one record and no second write.</summary>
    [Theory]
    [InlineData("a payment started")]
    [InlineData("the same decision with another reason")]
    public async Task ARowThatMovedUnderTheWrite_KeepsWhatItHas(string by)
    {
        await TheRowIsAt(IpRenewalDecisionKey.Pay);
        _beforeApply = () =>
        {
            _beforeApply = null;
            if (by == "a payment started")
            {
                Row["sprk_pipeline"] = new OptionSetValue((int)IpRenewalDecisionRules.PipelineReminderSent);
                Row.RowVersion = IpRenewalPeriodWriterTests.NextVersion(Row.RowVersion);
                return;
            }

            Apply(_transactions[^1]);
            Row["sprk_decisionreason"] = "Another reason.";
        };

        Is(await ChangeTo(IpRenewalDecisionKey.Hold), IpRenewalWriteOutcome.Unavailable, IpRenewalDecisionRules.ChangedCode);

        _transactions.Should().ContainSingle();
        _recordStore.Created.Should().ContainSingle();
    }

    [Theory]
    [InlineData("the same decision of a person", IpRenewalDecisionRules.DecisionSameCode)]
    [InlineData("a payment under way", IpRenewalDecisionRules.PaymentUnderWayCode)]
    [InlineData("a paid period", IpRenewalDecisionRules.DecisionClosedCode)]
    [InlineData("a period that was not paid", IpRenewalDecisionRules.DecisionClosedCode)]
    [InlineData("a closed right", IpRenewalDecisionRules.NotFoundCode)]
    [InlineData("an inactive right", IpRenewalDecisionRules.NotFoundCode)]
    [InlineData("a design item", IpRenewalDecisionRules.NotFoundCode)]
    [InlineData("no due date", IpRenewalDecisionRules.NotFoundCode)]
    [InlineData("a grace end before the due date", IpRenewalDecisionRules.DatesDoNotFitCode)]
    [InlineData("a decision that is not known", IpRenewalDecisionRules.DecisionUnknownCode)]
    [InlineData("a later period", IpRenewalDecisionRules.LaterPeriodExistsCode)]
    [InlineData("a later period that is abandoned", IpRenewalDecisionRules.LaterPeriodExistsCode)]
    [InlineData("left behind by a reinstatement", IpRenewalDecisionRules.DecisionClosedCode)]
    [InlineData("a reinstatement that is not trusted", IpRenewalPeriodRules.ReinstatementNotTrustedCode)]
    [InlineData("leaving Abandon without a reason", IpRenewalDecisionRules.ReasonRequiredCode)]
    [InlineData("Abandon without a reason", IpRenewalDecisionRules.ReasonRequiredCode)]
    public async Task APeriodThatTakesNoChange_IsRefused_AndHasNoRecord(string why, string code)
    {
        var (to, reason) = (IpRenewalDecisionKey.Hold, (string?)Why);
        switch (why)
        {
            case "the same decision of a person": await TheRowIsAt(IpRenewalDecisionKey.Hold); break;
            case "a payment under way":
                await TheRowIsAt(IpRenewalDecisionKey.Pay);
                Row["sprk_pipeline"] = new OptionSetValue((int)IpRenewalDecisionRules.PipelineReminderSent);
                break;
            case "a paid period": Row["sprk_outcome"] = new OptionSetValue((int)IpFactCodes.OutcomePaid); break;
            case "a period that was not paid": Row["sprk_outcome"] = new OptionSetValue((int)IpFactCodes.OutcomeNotPaid); break;
            case "a closed right": CloseRight("SOLD"); break;
            case "an inactive right": _rights[Right]["statecode"] = new OptionSetValue(1); break;
            case "no due date": Row.Attributes.Remove("sprk_duedate"); break;
            case "a grace end before the due date": Row["sprk_graceperiodend"] = new DateTime(2026, 5, 31); break;
            case "a decision that is not known": Row["sprk_decision"] = new OptionSetValue(7); break;
            case "a design item":
                var item = Guid.NewGuid();
                var id = IpRenewalRowId.RowIdOf(Right, item, 4);
                _renewals[id] = RowAt(id, Right, Me);
                _renewals[id]["sprk_designitemid"] = new EntityReference("sprk_ipdesignitem", item);
                ByHand();
                var answer = await OverTheStoredRecords().Writer.RecordDecisionChangeAsync(
                    IpRenewalDecisionInput.ForDecisionChange(id, to, Ann, reason, "1"), MayWrite, default);
                (answer.Outcome, answer.Code).Should().Be((IpRenewalWriteOutcome.Refused, code));
                _recordStore.Created.Should().BeEmpty();
                return;
            case "a later period": APeriodAfterIt(); break;
            case "a later period that is abandoned": APeriodAfterIt()["sprk_outcome"] = new OptionSetValue((int)IpFactCodes.OutcomeAbandoned); break;
            case "left behind by a reinstatement": OfThisWriter(Reinstated(4)); break;
            case "a reinstatement that is not trusted": IpReinstatementSamples.ChangedForAPerson(Reinstated(4)); break;
            case "leaving Abandon without a reason": await TheRowIsAt(IpRenewalDecisionKey.Abandon); reason = null; break;
            case "Abandon without a reason": (to, reason) = (IpRenewalDecisionKey.Abandon, null); break;
        }

        await IsRefused(() => ChangeTo(to, reason), code);

        _recordStore.Created.Should().BeEmpty();
    }

    /// <summary>The ground is asked for every decision, not only for one that closes the period.</summary>
    [Theory]
    [InlineData(IpRenewalDecisionKey.Pay)]
    [InlineData(IpRenewalDecisionKey.Hold)]
    [InlineData(IpRenewalDecisionKey.Abandon)]
    public async Task EveryDecision_IsRefusedWithALaterPeriod_AndIsARetryWhenTheReinstatementCannotBeRead(string decision)
    {
        var searches = 0;
        _beforeRead = q =>
        {
            // The first search is the one for the statements.
            if (q.EntityName == "sprk_decisionrecord" && ++searches == 2)
                throw new TimeoutException("scripted");
        };
        await IsRetryable(() => ChangeTo(decision), IpRenewalPeriodRules.ReinstatementUnavailableCode);
        _beforeRead = null;

        APeriodAfterIt();
        await IsRefused(() => ChangeTo(decision), IpRenewalDecisionRules.LaterPeriodExistsCode);

        _recordStore.Created.Should().BeEmpty();
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task APeriodWhoseResultIsStatedAsWrong_TakesNoChange_AndStatementsThatCannotBeReadAreARetry(bool changedSince)
    {
        var statement = await AStatedMistake();
        if (changedSince)
        {
            // A statement that is not trusted stays in force, whatever the row holds.
            SomebodyChanged(statement);
            Row.Attributes.Remove("sprk_outcome");
        }

        var records = _recordStore.Created.Count;

        await IsRefused(() => ChangeTo(IpRenewalDecisionKey.Hold), IpRenewalDecisionRules.MistakeStatedCode);

        _beforeRead = q =>
        {
            if (q.EntityName == "sprk_decisionrecord")
                throw new TimeoutException("scripted");
        };
        await IsRetryable(() => ChangeTo(IpRenewalDecisionKey.Hold), IpRenewalDecisionRules.StatementsUnreadableCode);

        _recordStore.Created.Should().HaveCount(records);
        _log.Messages.Should().Contain(m => m.Contains("statements not read")).And.NotContain(m => m.Contains("scripted"));
    }

    [Fact]
    public async Task AnotherVersionThanThePersonSaw_IsChanged_AndHasNoRecord()
    {
        await IsRetryable(() => ChangeTo(IpRenewalDecisionKey.Pay, seen: "7"), IpRenewalDecisionRules.ChangedCode);

        _recordStore.Created.Should().BeEmpty();
    }

    [Theory]
    [InlineData(1, 0)]
    [InlineData(2, 1)]
    public async Task ALostLease_StopsTheChange_BeforeTheRecordOrBeforeTheRow(int renewal, int records)
    {
        _lease.LoseOnRenew = renewal;

        await IsRetryable(() => ChangeTo(IpRenewalDecisionKey.Pay), IpRenewalDecisionRules.LeaseLostCode);

        _recordStore.Created.Should().HaveCount(records);
    }

    /// <summary>The record's create was not answered: what is stored decides.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ARecordWhoseCreateWasNotAnswered_IsReadBack(bool landed)
    {
        ByHand();
        _recordStore.Org.Setup(o => o.CreateAsync(Moq.It.IsAny<Entity>(), Moq.It.IsAny<CancellationToken>()))
            .Returns((Entity e, CancellationToken _) =>
            {
                if (landed)
                    _recordStore.Created.Add(e);
                return Task.FromException<Guid>(new TimeoutException("scripted"));
            });

        var result = await ChangeTo(IpRenewalDecisionKey.Pay);

        if (landed)
            result.Outcome.Should().Be(IpRenewalWriteOutcome.Written);
        else
            Is(result, IpRenewalWriteOutcome.Unavailable, IpRenewalDecisionRules.UnavailableCode);
        _transactions.Should().HaveCount(landed ? 1 : 0);
        _log.Messages.Should().NotContain(m => m.Contains("secret-qwop"));
    }

    /// <summary>The record that is read back is judged, whoever said that it was written.</summary>
    [Theory]
    [InlineData("changed by a person")]
    [InlineData("its facts were changed")]
    [InlineData("written on someone's behalf")]
    public async Task ARecordThatIsNotTrusted_ChangesNoRow(string why)
    {
        ByHand();
        _beforeRead = q =>
        {
            if (q.EntityName != "sprk_decisionrecord")
                return;
            TakeWhatWasRecorded();
            foreach (var record in _records.Values)
            {
                switch (why)
                {
                    case "changed by a person": record["modifiedby"] = new EntityReference("systemuser", Person); break;
                    case "its facts were changed":
                        record["sprk_factsnapshot"] = record.GetAttributeValue<string>("sprk_factsnapshot").Replace("PAY", "HOLD", StringComparison.Ordinal);
                        break;
                    default: record["createdonbehalfby"] = new EntityReference("systemuser", Person); break;
                }
            }
        };

        await IsRefused(() => ChangeTo(IpRenewalDecisionKey.Pay), IpRenewalDecisionRules.DecisionRecordInvalidCode);

        _recordStore.Created.Should().ContainSingle();
        _log.Entries.Should().Contain(e => e.Level == LogLevel.Warning && e.Message.Contains("record not used"));
    }

    /// <summary>A decision of a person is not taken back by the hand-off of a standing instruction.</summary>
    [Theory]
    [InlineData(IpRenewalDecisionKey.Pay)]
    [InlineData(IpRenewalDecisionKey.Hold)]
    [InlineData(IpRenewalDecisionKey.Abandon)]
    public async Task AStandingHandOffAfterTheChange_LeavesThePersonsDecision(string decision)
    {
        Instruct(_rights[Right], decision == IpRenewalDecisionKey.Pay ? DoNotRenew : PayAuto);
        (await ChangeTo(decision)).Outcome.Should().Be(IpRenewalWriteOutcome.Written);
        var before = Copy(Row);

        await OverTheStoredRecords().Writer.RecordStandingDecisionAsync(IpRenewalDecisionInput.ForStanding(Renewal), default);

        (Row.RowVersion, Row.Attributes).Should().BeEquivalentTo((before.RowVersion, before.Attributes));
        _transactions.Should().ContainSingle();
    }

    /// <summary>An instruction's decision can be taken over by a person's same decision, which then names the person.</summary>
    [Theory]
    [InlineData(IpRenewalDecisionKey.Pay)]
    [InlineData(IpRenewalDecisionKey.Abandon)]
    public async Task TheSameDecisionOfAnInstruction_CanBeMadeByAPerson(string decision)
    {
        await TheRowIsAt(decision);
        Row["sprk_decisionactor"] = new OptionSetValue((int)IpRenewalDecisionRules.ActorStanding);
        Row.Attributes.Remove("sprk_decidedbyid");

        (await ChangeTo(decision)).Outcome.Should().Be(IpRenewalWriteOutcome.Written);

        (Option(Row, "sprk_decisionactor"), Row.GetAttributeValue<EntityReference>("sprk_decidedbyid").Id).Should().Be((IpRenewalDecisionRules.ActorUser, Ann));
        ChangeIn(_recordStore.Created.Should().ContainSingle().Subject).PriorDecision.Should().Be(decision);
    }

    /// <summary>An instruction's Abandon can be taken over after the last day to pay too: only a move away from it ends there.</summary>
    [Theory]
    [InlineData(IpRenewalDecisionKey.Abandon, null)]
    [InlineData(IpRenewalDecisionKey.Hold, IpRenewalDecisionRules.LapseDatePassedCode)]
    public async Task AnAbandonOfAnInstruction_AfterTheLastDayToPay_CanOnlyBeTakenOver(string to, string? refused)
    {
        await TheRowIsAt(IpRenewalDecisionKey.Abandon);
        Row["sprk_decisionactor"] = new OptionSetValue((int)IpRenewalDecisionRules.ActorStanding);
        Row.Attributes.Remove("sprk_decidedbyid");
        Row["sprk_officetimezone"] = "Europe/Berlin";
        _time.SetUtcNow(new DateTimeOffset(2026, 12, 3, 8, 0, 0, TimeSpan.Zero));

        if (refused is not null)
        {
            await IsRefused(() => ChangeTo(to), refused);
            _recordStore.Created.Should().BeEmpty();
            return;
        }

        (await ChangeTo(to)).Outcome.Should().Be(IpRenewalWriteOutcome.Written);

        (Option(Row, "sprk_decisionactor"), Row.GetAttributeValue<EntityReference>("sprk_decidedbyid").Id).Should().Be((IpRenewalDecisionRules.ActorUser, Ann));
        (Option(Row, "sprk_outcome"), Option(Row, "sprk_pipeline")).Should().Be((IpFactCodes.OutcomeAbandoned, IpRenewalDecisionRules.PipelineAbandoned));
        var change = ChangeIn(_recordStore.Created.Should().ContainSingle().Subject);
        (change.PriorDecision, change.PriorActor).Should().Be((IpRenewalDecisionKey.Abandon, IpRenewalDecisionKey.ActorInstruction));
    }

    /// <summary>A close by hand after a change that did not land is later than that change's record.</summary>
    [Fact]
    public async Task ACloseAfterAChangeThatDidNotLand_IsLaterThanTheChangesRecord()
    {
        _beforeApply = () => throw new TimeoutException("scripted");
        await ChangeTo(IpRenewalDecisionKey.Hold);
        _beforeApply = null;

        Answered<IpRenewalByHand.PeriodClosed>(await SendPeriodClose()).Outcome.Should().Be(OtherChannel);

        _recordStore.Created.Should().HaveCount(2);
        DecidedOn.Should().BeAfter(ChangeIn(_recordStore.Created[0]).DecidedOnToWrite!.Value);
    }
}
