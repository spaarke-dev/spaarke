using FluentAssertions;
using Microsoft.Extensions.Logging;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Messages;
using Spaarke.Dataverse.Ip;
using Sprk.Bff.Api.Services.Ip;
using Sprk.Bff.Api.Services.Ip.Renewals;
using Sprk.Bff.Api.Tests.Domain.Ip;
using Sprk.Bff.Api.Tests.Shared.Ip;
using Xunit;

namespace Sprk.Bff.Api.Tests.Integration.DataMutation.Ip;

/// <summary>
/// spaarke-ip-module-r1, close a renewal period by hand (slice S3): the entry for the true outcome of a period stated as closed by mistake. The right's
/// statements come from the real reader (<see cref="IpClosedByMistakeReader"/>) over the same records and rows.
/// </summary>
public sealed partial class IpRenewalDecisionWriterTests
{
    private const string Paid = IpRenewalDecisionKey.OutcomePaid;
    private const string Abandoned = IpRenewalDecisionKey.OutcomeAbandoned;

    /// <summary>The period closed by Ann, and Ben's statement that it was a mistake.</summary>
    private async Task<IpMistakeStatementFacts> ClosedByMistake(string outcome = OtherChannel)
    {
        (await ClosePeriod(outcome)).Outcome.Should().Be(IpRenewalWriteOutcome.Written);
        return Stated();
    }

    private IpMistakeStatementFacts Stated()
    {
        var row = IpRenewalDecisionWriter.RowOf(Row);
        var statement = new IpMistakeStatementFacts(Renewal, Right, null, 4, row.CreatedOn!.Value, IpRenewalDecisionKey.OutcomeText(row.Outcome), row.DecidedOn);
        Recorded(statement, Ben);
        return statement;
    }

    private IpTrueOutcomeFacts Answer(IpMistakeStatementFacts statement, string outcome, Guid? by = null, string reason = Why, DateOnly? paidOn = null) =>
        IpPeriodCloseSamples.TrueOutcome(
            statement, by ?? Ben, reason, outcome, paidOn,
            toWrite: IpRenewalDecisionKey.NextDecidedOn(_time.GetUtcNow().UtcDateTime, Row.GetAttributeValue<DateTime?>("sprk_decidedon")));

    private Task<IpRenewalWriteResult> SendAnswer(IpTrueOutcomeFacts facts, string? seen = null, string? reason = Why, Guid? statement = null) =>
        Writer().RecordCorrectedOutcomeAsync(
            IpRenewalDecisionInput.ForCorrection(Renewal, facts.TrueOutcome, statement ?? facts.StatementId, facts.RecordId, reason, seen ?? Row.RowVersion), MayWrite,
            CancellationToken.None);

    private Task<IpRenewalWriteResult> Settle(IpTrueOutcomeFacts facts)
    {
        Recorded(facts);
        return SendAnswer(facts);
    }

    private async Task<IReadOnlyList<IpClosedByMistake>> InForce() =>
        await IpPeriodCloseSamples.MistakeReader(_entities.Object).ReadInForceAsync([Right], CancellationToken.None);

    [Theory]
    [InlineData(OtherChannel, Paid, IpFactCodes.OutcomePaid)]
    [InlineData(OtherChannel, NotPayable, IpFactCodes.OutcomeNotPayable)]
    [InlineData(OtherChannel, OtherChannel, IpFactCodes.OutcomePaidOtherChannel)]
    [InlineData(NotPayable, Paid, IpFactCodes.OutcomePaid)]
    [InlineData(NotPayable, OtherChannel, IpFactCodes.OutcomePaidOtherChannel)]
    [InlineData(NotPayable, NotPayable, IpFactCodes.OutcomeNotPayable)]
    public async Task TheTrueOutcome_IsWritten_AlsoWhenItIsTheOneTheRowHas_AndEndsTheStatement(string closed, string truth, long stored)
    {
        await Decide(IpRenewalDecisionKey.Pay, SecretReason);
        var statement = await ClosedByMistake(closed);
        Row["sprk_paidon"] = new DateTime(2020, 1, 1);
        Row["sprk_pipeline"] = new OptionSetValue((int)IpRenewalDecisionRules.PipelineInstructedToPay);
        (await InForce()).Should().ContainSingle().Which.StatementId.Should().Be(statement.RecordId);
        var before = Copy(Row);

        Is(await Settle(Answer(statement, truth)), IpRenewalWriteOutcome.Written, IpRenewalDecisionRules.WrittenCode);

        Option(Row, "sprk_outcome").Should().Be(stored);
        Row.GetAttributeValue<EntityReference>("sprk_decidedbyid").Id.Should().Be(Ben);
        Row.GetAttributeValue<DateTime>("sprk_decidedon").Should().BeAfter(before.GetAttributeValue<DateTime>("sprk_decidedon"));
        Row.GetAttributeValue<DateTime?>("sprk_paidon").Should().Be(truth == Paid ? new DateTime(2026, 5, 1) : null, "only Paid has a paid date");
        Option(Row, "sprk_pipeline").Should().Be(truth == Paid ? IpRenewalDecisionRules.PipelinePaidAwaitingReceipt : null);
        foreach (var column in new[] { "sprk_decision", "sprk_decisionactor", "sprk_decisionreason" })
            Row.GetAttributeValue<object>(column).Should().BeEquivalentTo(before.GetAttributeValue<object>(column), column);
        _transactions[^1].Should().ContainSingle().Which.Should().BeOfType<UpdateRequest>().Which.Target.Attributes.Keys
            .Should().BeEquivalentTo("sprk_outcome", "sprk_decidedbyid", "sprk_decidedon", "sprk_paidon", "sprk_pipeline");
        (await InForce()).Should().BeEmpty();
        _log.Messages.Should().NotContain(m => m.Contains("secret-qwop") || m.Contains(IpPeriodCloseSamples.Reference));
    }

    [Fact]
    public async Task Abandoned_WritesTheDecisionToo_AsAPersonsAbandonDoes()
    {
        await Decide(IpRenewalDecisionKey.Pay);
        var answer = Answer(await ClosedByMistake(), Abandoned);
        var decided = answer.DecidedOnToWrite;

        (await Settle(answer)).Outcome.Should().Be(IpRenewalWriteOutcome.Written);

        Option(Row, "sprk_outcome").Should().Be(IpFactCodes.OutcomeAbandoned);
        Option(Row, "sprk_decision").Should().Be(IpRenewalDecisionRules.DecisionAbandon);
        Option(Row, "sprk_decisionactor").Should().Be(IpRenewalDecisionRules.ActorUser);
        Option(Row, "sprk_pipeline").Should().Be(IpRenewalDecisionRules.PipelineAbandoned);
        Row.GetAttributeValue<EntityReference>("sprk_decidedbyid").Id.Should().Be(Ben);
        Row.GetAttributeValue<DateTime>("sprk_decidedon").Should().Be(decided);
        Row.GetAttributeValue<string>("sprk_decisionreason").Should().Be(Why);
        Row.Contains("sprk_paidon").Should().BeFalse();
        _transactions[^1].Should().ContainSingle().Which.Should().BeOfType<UpdateRequest>().Which.Target.Attributes.Keys
            .Should().BeEquivalentTo(IpRenewalDecisionRules.W5Columns);
    }

    [Fact]
    public void OnlyAbandoned_MovesTheRightToWillLapse()
    {
        var statement = IpPeriodCloseSamples.Mistake(Right);
        var row = new IpRenewalDecisionRow { Id = Renewal, Outcome = IpFactCodes.OutcomePaidOtherChannel };

        foreach (var outcome in IpRenewalDecisionKey.TrueOutcomes)
        {
            var facts = Answer(statement, outcome);
            var verdict = IpRenewalDecisionRules.Decide(
                IpRenewalDecisionInput.ForCorrection(Renewal, outcome, statement.RecordId, facts.RecordId, Why, "1"), row, Ben, At.UtcDateTime, record: facts);

            verdict.Kind.Should().Be(IpRenewalDecisionVerdictKind.Write);
            verdict.WillLapse.Should().Be(outcome == Abandoned, outcome);
        }
    }

    /// <summary>The right was reinstated after that period, so its true outcome Abandoned is recorded and says nothing about the right now.</summary>
    [Theory]
    [InlineData(null, null, true)]
    [InlineData(3, null, true)]
    [InlineData(4, null, false)]
    [InlineData(5, null, false)]
    [InlineData(4, 2, true)] // the row covers periods 4 and 5
    [InlineData(5, 2, false)]
    public void Abandoned_ForAPeriodAReinstatementLeftBehind_IsWritten_AndNeverMovesTheRightToWillLapse(int? skippedThrough, int? covers, bool willLapse)
    {
        var facts = Answer(IpPeriodCloseSamples.Mistake(Right), Abandoned);
        var row = new IpRenewalDecisionRow { Id = Renewal, PeriodNumber = 4, PeriodsCovered = covers, Outcome = IpFactCodes.OutcomePaidOtherChannel };

        foreach (var input in new[]
                 {
                     IpRenewalDecisionInput.ForCorrection(Renewal, Abandoned, facts.StatementId, facts.RecordId, Why, "1"),
                     IpRenewalDecisionInput.ForUntrustedStatement(Renewal, Abandoned, facts.StatementId, facts.RecordId, Why, "1"),
                 })
        {
            var verdict = IpRenewalDecisionRules.Decide(input, row, Ben, At.UtcDateTime, skippedThrough, facts);

            (verdict.Kind, verdict.WillLapse).Should().Be((IpRenewalDecisionVerdictKind.Write, willLapse));
            verdict.Columns["sprk_outcome"].Should().Be(new OptionSetValue((int)IpFactCodes.OutcomeAbandoned));
        }
    }

    [Fact]
    public async Task OnePerson_Pay_Close_Mistake_SettledAbandoned_PayAgain_ThePeriodIsOpenAndTheInstructionStands()
    {
        await Decide(IpRenewalDecisionKey.Pay);
        (await ClosePeriod(OtherChannel, Decider)).Outcome.Should().Be(IpRenewalWriteOutcome.Written);
        (await Settle(Answer(Stated(), Abandoned, Decider))).Outcome.Should().Be(IpRenewalWriteOutcome.Written);

        (await Decide(IpRenewalDecisionKey.Pay, at: At.AddDays(2))).Outcome.Should().Be(IpRenewalWriteOutcome.Written, "not taken for the earlier Pay");

        Row.Contains("sprk_outcome").Should().BeFalse("the period is open");
        Option(Row, "sprk_decision").Should().Be(IpRenewalDecisionRules.DecisionPay);
        Option(Row, "sprk_pipeline").Should().Be(IpRenewalDecisionRules.PipelineInstructedToPay);
        Row.GetAttributeValue<EntityReference>("sprk_decidedbyid").Id.Should().Be(Decider);
        (await InForce()).Should().BeEmpty("the answer ended the statement for good");
    }

    [Theory]
    [InlineData("there is none", IpRenewalDecisionRules.StatementNotInForceCode)]
    [InlineData("it is about another period", IpRenewalDecisionRules.StatementNotInForceCode)]
    [InlineData("it was answered already", IpRenewalDecisionRules.StatementNotInForceCode)]
    [InlineData("it is not trusted", IpRenewalDecisionRules.StatementNotTrustedCode)]
    [InlineData("it does not say when the row was created", IpRenewalDecisionRules.StatementNotTrustedCode)]
    public async Task WithoutATrustedStatementInForceForThisRow_NothingIsWritten(string why, string code)
    {
        var statement = await ClosedByMistake();
        switch (why)
        {
            case "there is none": _records.Remove(statement.RecordId); break;
            case "it is about another period":
                _records.Remove(statement.RecordId);
                statement = statement with { RenewalId = IpRenewalRowId.RowIdOf(Right, null, 5), PeriodNumber = 5 };
                Recorded(statement, Ben);
                var other = _renewals[statement.RenewalId] = RowAt(statement.RenewalId, Right, Me);
                (other["sprk_periodnumber"], other["sprk_outcome"], other["sprk_decidedon"]) = (5, Row["sprk_outcome"], Row["sprk_decidedon"]);
                (await InForce()).Should().ContainSingle();
                break;
            case "it was answered already": (await Settle(Answer(statement, Paid))).Outcome.Should().Be(IpRenewalWriteOutcome.Written); break;
            case "it is not trusted": IpReinstatementSamples.ChangedForAPerson(_records[statement.RecordId]); break;
            case "it does not say when the row was created":
                var record = _records[statement.RecordId];
                record["sprk_factsnapshot"] = record.GetAttributeValue<string>("sprk_factsnapshot").Replace("rowCreatedOn", "aFactOfAnotherName", StringComparison.Ordinal);
                (await InForce()).Should().ContainSingle().Which.NotTrustedCode.Should().Be(IpPeriodCloseRecords.UnreadableFactsCode);
                break;
        }

        var answer = Answer(statement, NotPayable, Ann) with { RenewalId = Renewal, PeriodNumber = 4 };
        Recorded(answer);

        await IsRefused(() => SendAnswer(answer), code);
    }

    /// <summary>Rows are created again under the same computed id: what an earlier row was closed with is not the new one's.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ARowCreatedAgain_HasNoStatementInForce_AndTheOldAnswerClosesNothing(bool answered)
    {
        var statement = await ClosedByMistake();
        var answer = Answer(statement, NotPayable);
        Recorded(answer);
        if (answered)
            (await SendAnswer(answer)).Outcome.Should().Be(IpRenewalWriteOutcome.Written);

        _renewals.Remove(Renewal);
        (await InForce()).Should().BeEmpty();
        CreateTheRowAgain();

        (await InForce()).Should().BeEmpty();
        await IsRefused(() => SendAnswer(answer), IpRenewalDecisionRules.RecordOfEarlierRowCode);

        (await Decide(IpRenewalDecisionKey.Pay)).Outcome.Should().Be(IpRenewalWriteOutcome.Written);
        (Option(Row, "sprk_decision"), Option(Row, "sprk_pipeline"), Row.Contains("sprk_outcome")).Should().Be(
            (IpRenewalDecisionRules.DecisionPay, IpRenewalDecisionRules.PipelineInstructedToPay, false));
        await IsRefused(() => SendAnswer(answer), IpRenewalDecisionRules.RecordOfEarlierRowCode);
    }

    /// <summary>The period's row as the engine creates it when the fee was paid by another channel: closed, with no decided-on.</summary>
    private void CreatedClosed(int secondsLater = 0)
    {
        _renewals[Renewal] = RowAt(Renewal, Right, Me, IpPeriodCloseSamples.RowCreatedAt.AddSeconds(secondsLater));
        Row["sprk_outcome"] = new OptionSetValue((int)IpFactCodes.OutcomePaidOtherChannel);
    }

    [Theory]
    [InlineData("nothing")]
    [InlineData("the row holds all that the old answer names")]
    [InlineData("two old answers that differ name what the row holds")]
    [InlineData("the right was closed")]
    public async Task ARowCreatedClosedAgainWithTheSameData_StartsWithoutAStatement_AndTheOldAnswerIsRefusedForGood(string since)
    {
        CreatedClosed();
        var statement = Stated();
        var answer = Answer(statement, OtherChannel);
        (await Settle(answer)).Outcome.Should().Be(IpRenewalWriteOutcome.Written);
        await WritesNothing(() => SendAnswer(answer, "1"), IpRenewalWriteOutcome.AlreadyWritten, IpRenewalDecisionRules.AlreadyWrittenCode);

        CreatedClosed(secondsLater: 1);
        if (since != "nothing")
            (Row["sprk_decidedon"], Row["sprk_decidedbyid"]) = (answer.DecidedOnToWrite, new EntityReference("systemuser", Ben));
        switch (since)
        {
            case "two old answers that differ name what the row holds": Recorded(Answer(statement, NotPayable) with { DecidedOnToWrite = answer.DecidedOnToWrite }); break;
            case "the right was closed": CloseRight("SOLD"); break;
        }

        (await InForce()).Should().BeEmpty();
        foreach (var seen in new[] { "1", "another" })
            await IsRefused(() => SendAnswer(answer, seen), IpRenewalDecisionRules.RecordOfEarlierRowCode);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ANewStatementAboutARowCreatedClosedAgain_IsAnotherRecord_AndIsInForceUntilItsOwnAnswer(bool answered)
    {
        CreatedClosed();
        var earlier = Stated();
        var oldAnswer = Answer(earlier, NotPayable);
        Recorded(oldAnswer);
        if (answered)
            (await SendAnswer(oldAnswer)).Outcome.Should().Be(IpRenewalWriteOutcome.Written);

        CreatedClosed(secondsLater: 1);
        (await InForce()).Should().BeEmpty();
        var again = Stated();
        (again with { RowCreatedOn = earlier.RowCreatedOn }).Should().Be(earlier, "the data is the same");
        again.RecordId.Should().NotBe(earlier.RecordId);
        (await InForce()).Should().ContainSingle().Which.StatementId.Should().Be(again.RecordId);

        await IsRefused(() => SendAnswer(oldAnswer), IpRenewalDecisionRules.RecordOfEarlierRowCode);
        Is(await Settle(Answer(again, NotPayable)), IpRenewalWriteOutcome.Written, IpRenewalDecisionRules.WrittenCode);
        (await InForce()).Should().BeEmpty();
    }

    /// <summary>The reader reads the rows itself; the write is conditional on the version of the row the entry read.</summary>
    [Fact]
    public void AStatementInForce_IsCheckedAgainstTheRowThatIsWritten()
    {
        var statement = IpPeriodCloseSamples.Mistake(Right);
        var read = new IpMistakeStatements(
            [new IpClosedByMistake(Right, statement.RecordId, null)
            {
                RenewalId = Renewal, RowCreatedOn = statement.RowCreatedOn, MistakenOutcome = statement.MistakenOutcome, MistakenDecidedOn = statement.MistakenDecidedOn,
            }], []);
        var row = new IpRenewalDecisionRow
        {
            Id = Renewal,
            CreatedOn = statement.RowCreatedOn,
            Outcome = IpFactCodes.OutcomePaidOtherChannel,
            DecidedOn = statement.MistakenDecidedOn,
        };
        string? For(IpRenewalDecisionRow of) => IpRenewalDecisionRules.StatementProblem(read, statement.RecordId, of);

        For(row).Should().BeNull();
        For(row with { Outcome = null }).Should().Be(IpRenewalDecisionRules.StatementNotInForceCode);
        For(row with { DecidedOn = At.UtcDateTime }).Should().Be(IpRenewalDecisionRules.StatementNotInForceCode);
        For(row with { Id = Guid.NewGuid() }).Should().Be(IpRenewalDecisionRules.StatementNotInForceCode);
        For(row with { CreatedOn = statement.RowCreatedOn.AddSeconds(1) }).Should().Be(IpRenewalDecisionRules.StatementNotInForceCode);
        For(row with { CreatedOn = null }).Should().Be(IpRenewalDecisionRules.StatementNotInForceCode);
        IpRenewalDecisionRules.IsOfThisRow(null, row with { CreatedOn = null }).Should().BeFalse("two times that are not there are not the same time");
    }

    [Theory]
    [InlineData(2000, true)]
    [InlineData(2001, false)]
    public async Task TheReasonOfAnAbandoned_IsWrittenWithoutTheSpaceAroundIt_AndTakesTwoThousandCharacters(int length, bool taken)
    {
        var reason = new string('r', length);
        var answer = Answer(await ClosedByMistake(), Abandoned, reason: reason);
        Recorded(answer);

        if (!taken)
        {
            await IsRefused(() => SendAnswer(answer, reason: reason), IpRenewalDecisionRules.PayloadInvalidCode);
            return;
        }

        (await SendAnswer(answer, reason: " " + reason + "\n")).Outcome.Should().Be(IpRenewalWriteOutcome.Written);
        Row.GetAttributeValue<string>("sprk_decisionreason").Should().Be(reason);
    }

    [Fact]
    public async Task StatementsThatCannotBeRead_AreARetry_NeverNoStatement()
    {
        var answer = Answer(await ClosedByMistake(), Paid);
        Recorded(answer);
        _reinstatementFault = new TimeoutException("scripted"); // the reader's own search

        await IsRetryable(() => SendAnswer(answer), IpRenewalDecisionRules.UnavailableCode);

        _reinstatementFault = null;
        (await SendAnswer(answer)).Outcome.Should().Be(IpRenewalWriteOutcome.Written);
    }

    [Theory]
    [InlineData("another outcome")]
    [InlineData("another statement")]
    [InlineData("another reason")]
    [InlineData("a close's record")]
    public async Task ARecordThatIsNotThisAnswers_WritesNothing(string what)
    {
        var statement = await ClosedByMistake();
        var answer = Answer(statement, NotPayable);
        Recorded(answer);
        var close = _records.Values.Single(r => r.GetAttributeValue<string>("sprk_actioncode") == IpRenewalDecisionKey.PersonCloseActionCodeOf(OtherChannel));

        await IsRefused(() => what switch
        {
            "another outcome" => Writer().RecordCorrectedOutcomeAsync(
                IpRenewalDecisionInput.ForCorrection(Renewal, OtherChannel, statement.RecordId, answer.RecordId, Why, Row.RowVersion), MayWrite, CancellationToken.None),
            "another statement" => SendAnswer(answer, statement: Guid.NewGuid()),
            "another reason" => SendAnswer(answer, reason: "something else"),
            _ => Writer().RecordCorrectedOutcomeAsync(
                IpRenewalDecisionInput.ForCorrection(Renewal, OtherChannel, statement.RecordId, close.Id, Why, Row.RowVersion), MayWrite, CancellationToken.None),
        }, IpRenewalDecisionRules.DecisionRecordInvalidCode);
    }

    [Fact]
    public async Task ATrueOutcome_NeedsTheRowAsThePersonSawIt()
    {
        var answer = Answer(await ClosedByMistake(), Paid);
        Recorded(answer);
        var seen = Row.RowVersion;
        Row.RowVersion = "9";

        await IsRetryable(() => SendAnswer(answer, seen), IpRenewalDecisionRules.ChangedCode);
        (await SendAnswer(answer, "9")).Outcome.Should().Be(IpRenewalWriteOutcome.Written);
    }

    [Theory]
    [InlineData("closed")]
    [InlineData("inactive")]
    public async Task ARightThatIsNotActive_TakesNoTrueOutcome(string why)
    {
        var answer = Answer(await ClosedByMistake(), Paid);
        Recorded(answer);
        if (why == "closed")
            CloseRight("SOLD");
        else
            _rights[Right]["statecode"] = new OptionSetValue(1);

        await IsRefused(() => SendAnswer(answer), IpRenewalDecisionRules.NotFoundCode);
    }

    [Fact]
    public void ADecidedOnThatIsNotLaterThanTheRows_IsNeverWritten()
    {
        var facts = Answer(IpPeriodCloseSamples.Mistake(Right), Paid);
        IpRenewalDecisionVerdict For(DateTime rowDecidedOn) => IpRenewalDecisionRules.Decide(
            IpRenewalDecisionInput.ForCorrection(Renewal, Paid, facts.StatementId, facts.RecordId, Why, "1"),
            new IpRenewalDecisionRow { Id = Renewal, Outcome = IpFactCodes.OutcomePaidOtherChannel, DecidedOn = rowDecidedOn }, Ben, At.UtcDateTime, record: facts);

        (For(facts.DecidedOnToWrite!.Value).Kind, For(facts.DecidedOnToWrite.Value).Code)
            .Should().Be((IpRenewalDecisionVerdictKind.Refuse, IpRenewalDecisionRules.ChangedCode));
        For(facts.DecidedOnToWrite.Value.AddSeconds(-1)).Kind.Should().Be(IpRenewalDecisionVerdictKind.Write);
    }

    [Fact]
    public async Task TheSameAnswerAgain_IsAlreadyWritten_ButNotWhenTheRowHoldsAnotherPaidDate()
    {
        var answer = Answer(await ClosedByMistake(), Paid);
        var seen = Row.RowVersion;
        (await Settle(answer)).Outcome.Should().Be(IpRenewalWriteOutcome.Written);

        await WritesNothing(() => SendAnswer(answer, seen), IpRenewalWriteOutcome.AlreadyWritten, IpRenewalDecisionRules.AlreadyWrittenCode);

        Row["sprk_paidon"] = new DateTime(2026, 5, 21);
        await IsRefused(() => SendAnswer(answer), IpRenewalDecisionRules.StatementNotInForceCode);
    }

    [Fact]
    public async Task AnAnswerThatNeverReachedTheRow_IsNotTakenAfterADifferentOneWas()
    {
        var statement = await ClosedByMistake();
        var first = Answer(statement, Paid);
        Recorded(first);
        _lease.LoseOnRenew = _lease.Renewals + 1;
        var seen = Row.RowVersion;
        await IsRetryable(() => SendAnswer(first), IpRenewalDecisionRules.LeaseLostCode);
        _lease.LoseOnRenew = null;

        _time.Advance(TimeSpan.FromMinutes(1));
        (await Settle(Answer(statement, NotPayable))).Outcome.Should().Be(IpRenewalWriteOutcome.Written);

        await IsRetryable(() => SendAnswer(first, seen), IpRenewalDecisionRules.ChangedCode);
        await IsRefused(() => SendAnswer(first), IpRenewalDecisionRules.StatementNotInForceCode);
        Option(Row, "sprk_outcome").Should().Be(IpFactCodes.OutcomeNotPayable);
    }

    /// <summary>One person sends Abandoned twice at the same moment, with another reason. The row holds one of them.</summary>
    [Fact]
    public async Task TwoAnswersAbandonedOfTheSameMoment_WithTwoReasons_TheOtherIsNeverToldAlreadyWritten()
    {
        const string held = "The client gave it up.\nConfirmed by letter.";
        const string other = "Merged into another right.";
        var statement = await ClosedByMistake();
        var (first, second) = (Answer(statement, Abandoned, reason: held), Answer(statement, Abandoned, reason: other));
        (first.DecidedOnToWrite, first.RecordId == second.RecordId).Should().Be((second.DecidedOnToWrite, false));
        Recorded(first);
        Recorded(second);
        var seen = Row.RowVersion;
        (await SendAnswer(first, seen, held)).Outcome.Should().Be(IpRenewalWriteOutcome.Written);

        await IsRefused(() => SendAnswer(second, seen, other), IpRenewalDecisionRules.StatementAnswersDifferCode);

        await WritesNothing(() => SendAnswer(first, seen, held), IpRenewalWriteOutcome.AlreadyWritten, IpRenewalDecisionRules.AlreadyWrittenCode);
        Row["sprk_decisionreason"] = held.Replace("\n", "\r\n");
        await WritesNothing(() => SendAnswer(first, seen, held), IpRenewalWriteOutcome.AlreadyWritten, IpRenewalDecisionRules.AlreadyWrittenCode);
    }

    [Theory]
    [InlineData(Paid, NotPayable, false)]
    [InlineData(NotPayable, NotPayable, true)]
    public async Task TwoPeopleWhoAnswerAtTheSameMoment_OneIsWritten_AndTheOtherIsNeverToldAlreadyWritten(string anns, string bens, bool agree)
    {
        var statement = await ClosedByMistake();
        var (ann, ben) = (Answer(statement, anns, Ann), Answer(statement, bens, Ben));
        ann.DecidedOnToWrite.Should().Be(ben.DecidedOnToWrite, "both records are made before either row write");
        Recorded(ann);
        Recorded(ben);
        var seen = Row.RowVersion;

        (await SendAnswer(ann, seen)).Outcome.Should().Be(IpRenewalWriteOutcome.Written);

        if (agree)
        {
            await IsRetryable(() => SendAnswer(ben, seen), IpRenewalDecisionRules.ChangedCode);
            await IsRefused(() => SendAnswer(ben), IpRenewalDecisionRules.StatementNotInForceCode);
            await WritesNothing(() => SendAnswer(ann, seen), IpRenewalWriteOutcome.AlreadyWritten, IpRenewalDecisionRules.AlreadyWrittenCode);
            return;
        }

        // Two trusted answers state the time the row holds: a conflict for both, whatever version they name.
        foreach (var answer in new[] { ann, ben })
        {
            await IsRefused(() => SendAnswer(answer, seen), IpRenewalDecisionRules.StatementAnswersDifferCode);
            await IsRefused(() => SendAnswer(answer), IpRenewalDecisionRules.StatementAnswersDifferCode);
        }

        Row.GetAttributeValue<EntityReference>("sprk_decidedbyid").Id.Should().Be(Ann);
    }

    [Theory]
    [InlineData("a period after it", IpRenewalDecisionRules.LaterPeriodExistsCode)]
    [InlineData("a period after it, paid", IpRenewalDecisionRules.LaterPeriodExistsCode)]
    [InlineData("a period after it, left behind by a reinstatement", IpRenewalDecisionRules.LaterPeriodExistsCode)]
    [InlineData("an earlier block that ends after it", IpRenewalDecisionRules.LaterPeriodExistsCode)]
    [InlineData("a row that cannot be judged", IpRenewalPeriodRules.HistoryUnreadableCode)]
    [InlineData("an earlier period", null)]
    [InlineData("an earlier block that ends with it", null)]
    [InlineData("a later period of a design item", null)]
    [InlineData("a later row a person created", null)]
    public async Task Abandoned_IsRefusedWhileTheSeriesHasALaterPeriod(string other, string? code)
    {
        var answer = Answer(await ClosedByMistake(), Abandoned);
        Recorded(answer);
        var period = other.Contains("earlier") ? 3 : 5;
        Guid? design = other.Contains("design item") ? Guid.NewGuid() : null;
        var id = IpRenewalRowId.RowIdOf(Right, design, period);
        var row = _renewals[id] = RowAt(id, Right, other.Contains("person") ? Person : other.Contains("judged") ? IpRenewalSamples.OtherApplication : Me);
        row["sprk_periodnumber"] = period;
        if (design is { } item)
            row["sprk_designitemid"] = new EntityReference("sprk_ipdesignitem", item);
        switch (other)
        {
            case "a period after it, paid": row["sprk_outcome"] = new OptionSetValue((int)IpFactCodes.OutcomePaid); break;
            case "a period after it, left behind by a reinstatement": Reinstated(5); break;
            case "an earlier block that ends after it": row["sprk_periodscovered"] = 3; break;
            case "an earlier block that ends with it": row["sprk_periodscovered"] = 2; break;
        }

        if (code is null)
            (await SendAnswer(answer)).Outcome.Should().Be(IpRenewalWriteOutcome.Written);
        else
            await IsRefused(() => SendAnswer(answer), code);
    }

    [Theory]
    [InlineData(Paid)]
    [InlineData(OtherChannel)]
    [InlineData(NotPayable)]
    public async Task ALaterPeriod_DoesNotStandInTheWayOfAnotherTrueOutcome(string truth)
    {
        var answer = Answer(await ClosedByMistake(), truth);
        var id = IpRenewalRowId.RowIdOf(Right, null, 5);
        _renewals[id] = RowAt(id, Right, Me);
        _renewals[id]["sprk_periodnumber"] = 5;

        (await Settle(answer)).Outcome.Should().Be(IpRenewalWriteOutcome.Written);
    }

    /// <summary>The rule "in force": nothing but the statement's own answer writes the row's decided-on. An entry added later has to be named here.</summary>
    [Theory]
    [InlineData(OtherChannel)]
    [InlineData(NotPayable)]
    public async Task WhileAStatementIsInForce_NoOtherEntryWritesTheRow(string closed)
    {
        var statement = await ClosedByMistake(closed);
        _confirmation.Known.Add((Task4, Right, 4));
        _time.Advance(TimeSpan.FromDays(1));
        var closeAgain = CloseFacts(NotPayable, Ben) with { PriorOutcome = "NONE" };
        Recorded(closeAgain);
        var administrators = Answer(statement, Paid) with { StatementNotTrustedCode = IpPeriodCloseRecords.ChangedCode };
        Recorded(administrators);
        var sent = _transactions.Count;
        var before = Copy(Row);

        foreach (var entry in Enum.GetValues<IpRenewalDecisionEntry>())
        {
            Func<Task<IpRenewalWriteResult>>[] calls = entry switch
            {
                IpRenewalDecisionEntry.Closure =>
                [
                    .. IpRenewalDecisionKey.UserDecisions.Select(d => (Func<Task<IpRenewalWriteResult>>)(() => Decide(d, SecretReason, at: At.AddDays(5)))),
                ],
                IpRenewalDecisionEntry.Outcome => [() => Pay()],
                IpRenewalDecisionEntry.Standing =>
                [
                    () => { Instruct(_rights[Right], PayAuto); return Standing(); },
                    () => { Instruct(_rights[Right], DoNotRenew); return Standing(); },
                ],
                IpRenewalDecisionEntry.PersonClose => [() => SendClose(closeAgain)],
                IpRenewalDecisionEntry.Correction => [],
                // The administrator's entry answers only a statement that is not trusted; this one is.
                IpRenewalDecisionEntry.UntrustedCorrection =>
                [
                    () => Writer().RecordOutcomeOfUntrustedStatementAsync(
                        IpRenewalDecisionInput.ForUntrustedStatement(Renewal, Paid, statement.RecordId, administrators.RecordId, Why, Row.RowVersion), MayWrite, CancellationToken.None),
                ],
                IpRenewalDecisionEntry.DecisionChange =>
                [
                    .. IpRenewalDecisionKey.UserDecisions.Select(d => (Func<Task<IpRenewalWriteResult>>)(() => Writer().RecordDecisionChangeAsync(
                        IpRenewalDecisionInput.ForDecisionChange(Renewal, d, Ben, Why, Row.RowVersion), MayWrite, CancellationToken.None))),
                ],
                _ => throw new InvalidOperationException($"{entry} is not covered: it must not write decided-on while a statement is in force."),
            };
            foreach (var call in calls)
                (await call()).Outcome.Should().BeOneOf([IpRenewalWriteOutcome.Refused, IpRenewalWriteOutcome.NotDecided], entry.ToString());
        }

        _transactions.Should().HaveCount(sent);
        Row.Attributes.Should().BeEquivalentTo(before.Attributes);
        (await InForce()).Should().ContainSingle();
    }
}
