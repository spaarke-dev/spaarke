using FluentAssertions;
using Microsoft.Xrm.Sdk;
using Sprk.Bff.Api.Services.Ip;
using Sprk.Bff.Api.Services.Ip.Renewals;
using Sprk.Bff.Api.Services.Signals;
using Sprk.Bff.Api.Tests.Integration.DataMutation.Signals;
using Sprk.Bff.Api.Tests.Services.Signals;
using Sprk.Bff.Api.Tests.Shared.Ip;
using Xunit;

namespace Sprk.Bff.Api.Tests.Integration.DataMutation.Ip;

/// <summary>
/// spaarke-ip-module-r1, close a renewal period by hand: both halves together. <see cref="DecisionRecordWriter"/> writes each record to the store its own
/// tests use, and the decision writer and the reader of statements judge that record as it was stored.
/// </summary>
public sealed partial class IpRenewalDecisionWriterTests
{
    /// <summary>The two writers and the reader of statements over the one store; the last item takes what the record writer wrote into Dataverse, and lets a
    /// minute pass unless <paramref name="clockStands"/>.</summary>
    private (DecisionRecordWriter Records, IpRenewalDecisionWriter Writer, IpClosedByMistakeReader Mistakes, ApplicationRecordIdentities Identities,
        Func<DecisionRecordWriteResult, Entity> Stored) BothHalves(bool clockStands = false)
    {
        var (store, records) = DecisionRecordWriterIpPeriodCloseTests.World(right: Right, clock: _time);
        var identities = IpPeriodCloseSamples.Identities(DecisionRecordWriterTests.WriterUser);
        var reinstatements = IpReinstatementSamples.Reader(_entities.Object, _ => Task.FromResult(DecisionRecordWriterTests.WriterUser));
        var mistakes = IpPeriodCloseSamples.MistakeReader(_entities.Object, reinstatements);
        var writer = new IpRenewalDecisionWriter(
            _entities.Object, _lease, _confirmation, _ => Task.FromResult(DecisionRecordWriterTests.WriterUser), _standingRecords.WriteAsync,
            records.WriteIpPeriodDecisionChangeAsync, _time, reinstatements, mistakes, _log, _bffApplications);
        Entity Stored(DecisionRecordWriteResult written)
        {
            written.AlreadyRecorded.Should().BeFalse();
            var created = store.Created.Single(c => c.Id == written.RecordId);
            // What Dataverse sets itself.
            created["createdby"] = created["modifiedby"] = new EntityReference("systemuser", DecisionRecordWriterTests.WriterUser);
            created["createdon"] = _time.GetUtcNow().UtcDateTime;
            _records[created.Id] = Copy(created);
            if (!clockStands)
                _time.Advance(TimeSpan.FromMinutes(1));
            return created;
        }

        return (records, writer, mistakes, identities, Stored);
    }

    [Theory]
    [InlineData(OtherChannel, Paid)]
    [InlineData(OtherChannel, Abandoned)]
    [InlineData(NotPayable, OtherChannel)]
    public async Task ACloseAStatementAndATrueOutcome_AreTakenFromTheRecordsAsTheyWereStored(string closed, string truth)
    {
        var (records, writer, mistakes, identities, stored) = BothHalves();
        Entity Stored(DecisionRecordWriteResult written) => stored(written);

        void RowIsOf(Entity record, Guid person)
        {
            Row.GetAttributeValue<DateTime>("sprk_decidedon").Should().Be(record.GetAttributeValue<DateTime>("sprk_decidedon"));
            Row.GetAttributeValue<EntityReference>("sprk_decidedbyid").Id.Should().Be(person).And.Be(record.GetAttributeValue<EntityReference>("sprk_confirmedby").Id);
        }

        // The close.
        var close = Stored(await records.WriteIpPeriodCloseAsync(CloseFacts(closed) with { DecidedOnToWrite = null }, Why, identities, default));
        Is(await writer.RecordPersonCloseAsync(IpRenewalDecisionInput.ForPersonClose(Renewal, closed, close.Id, Row.RowVersion), MayWrite, default),
            IpRenewalWriteOutcome.Written, IpRenewalDecisionRules.WrittenCode);
        RowIsOf(close, Ann);

        // The statement.
        var row = IpRenewalDecisionWriter.RowOf(Row);
        var stated = new IpMistakeStatementFacts(Renewal, Right, null, 4, row.CreatedOn!.Value, IpRenewalDecisionKey.OutcomeText(row.Outcome), row.DecidedOn);
        var statement = Stored(await records.WriteIpPeriodCorrectionAsync(IpPeriodCorrection.Mistake(stated, Ben, Why), identities, default));
        var inForce = (await mistakes.ReadInForceAsync([Right], default)).Should().ContainSingle().Subject;
        (inForce.StatementId, inForce.Trusted, inForce.MistakenOutcome, inForce.MistakenDecidedOn).Should().Be((statement.Id, true, closed, row.DecidedOn));

        // The true outcome, with a reason as long as the column, and a line end after it.
        var reason = new string('r', 2000) + "\n";
        var facts = IpPeriodCloseSamples.TrueOutcome(stated, Ben, reason, truth);
        var answer = Stored(await records.WriteIpPeriodCorrectionAsync(
            IpPeriodCorrection.TrueOutcome(facts, row.DecidedOn, reason, truth == Paid ? IpPeriodCloseSamples.Reference : null), identities, default));
        var input = IpRenewalDecisionInput.ForCorrection(Renewal, truth, statement.Id, answer.Id, reason, Row.RowVersion);
        Is(await writer.RecordCorrectedOutcomeAsync(input, MayWrite, default), IpRenewalWriteOutcome.Written, IpRenewalDecisionRules.WrittenCode);
        RowIsOf(answer, Ben);
        IpRenewalDecisionKey.OutcomeText(Option(Row, "sprk_outcome")).Should().Be(truth);
        Row.GetAttributeValue<string>("sprk_decisionreason").Should().Be(truth == Abandoned ? answer.GetAttributeValue<string>("sprk_reason") : null);
        answer.GetAttributeValue<string>("sprk_reason").Should().HaveLength(2000);
        (await mistakes.ReadInForceAsync([Right], default)).Should().BeEmpty();

        Is(await writer.RecordCorrectedOutcomeAsync(input, MayWrite, default), IpRenewalWriteOutcome.AlreadyWritten, IpRenewalDecisionRules.AlreadyWrittenCode);
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public async Task ARowCreatedAgain_TakesTheSameCloseStatementAndTrueOutcome_EachAsARecordOfItsOwn(bool answered, bool clockStands)
    {
        var (records, writer, mistakes, identities, stored) = BothHalves(clockStands);
        Task<IpRenewalWriteResult> Send(Guid close) =>
            writer.RecordPersonCloseAsync(IpRenewalDecisionInput.ForPersonClose(Renewal, OtherChannel, close, Row.RowVersion), MayWrite, default);
        async Task<Guid> Closed()
        {
            var close = stored(await records.WriteIpPeriodCloseAsync(CloseFacts() with { DecidedOnToWrite = null }, Why, identities, default)).Id;
            Is(await Send(close), IpRenewalWriteOutcome.Written, IpRenewalDecisionRules.WrittenCode);
            Is(await Send(close), IpRenewalWriteOutcome.AlreadyWritten, IpRenewalDecisionRules.AlreadyWrittenCode);
            return close;
        }

        async Task<(Guid Id, Func<Task<Guid>> Answered)> StatedAsMistake()
        {
            var row = IpRenewalDecisionWriter.RowOf(Row);
            var on = row.DecidedOn;
            var facts = new IpMistakeStatementFacts(Renewal, Right, null, 4, row.CreatedOn!.Value, OtherChannel, on);
            var statement = stored(await records.WriteIpPeriodCorrectionAsync(IpPeriodCorrection.Mistake(facts, Ann, Why), identities, default)).Id;
            return (statement, async () =>
            {
                var answer = stored(await records.WriteIpPeriodCorrectionAsync(IpPeriodCorrection.TrueOutcome(
                    IpPeriodCloseSamples.TrueOutcome(facts, Ann, Why, OtherChannel), on, Why, reference: null), identities, default)).Id;
                Is(await writer.RecordCorrectedOutcomeAsync(IpRenewalDecisionInput.ForCorrection(Renewal, OtherChannel, statement, answer, Why, Row.RowVersion), MayWrite, default),
                    IpRenewalWriteOutcome.Written, IpRenewalDecisionRules.WrittenCode);
                return answer;
            }
            );
        }

        async Task<IEnumerable<Guid>> InForceNow() => (await mistakes.ReadInForceAsync([Right], default)).Select(s => s.StatementId);

        var firstClose = await Closed();
        var first = await StatedAsMistake();
        Guid? firstAnswer = answered ? await first.Answered() : null;

        CreateTheRowAgain();
        await IsRefused(() => Send(firstClose), IpRenewalDecisionRules.RecordOfEarlierRowCode);
        var secondClose = await Closed();
        (await InForceNow()).Should().BeEmpty();
        await IsRefused(() => Send(firstClose), IpRenewalDecisionRules.RecordOfEarlierRowCode);

        var second = await StatedAsMistake();
        (await InForceNow()).Should().Equal(second.Id);
        var secondAnswer = await second.Answered();
        (await InForceNow()).Should().BeEmpty();

        new[] { firstClose, first.Id, secondClose, second.Id, secondAnswer, firstAnswer ?? Guid.Empty }.Should().OnlyHaveUniqueItems();
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ARowCreatedClosedAgain_StartsWithoutAStatement_AndTakesOneOfItsOwn(bool answered)
    {
        var (records, writer, mistakes, identities, stored) = BothHalves(clockStands: true);
        async Task<(IpMistakeStatementFacts Facts, Guid Id)> StatedNow()
        {
            var row = IpRenewalDecisionWriter.RowOf(Row);
            row.DecidedOn.Should().BeNull();
            var facts = new IpMistakeStatementFacts(Renewal, Right, null, 4, row.CreatedOn!.Value, OtherChannel, MistakenDecidedOn: null);
            return (facts, stored(await records.WriteIpPeriodCorrectionAsync(IpPeriodCorrection.Mistake(facts, Ann, Why), identities, default)).Id);
        }

        async Task<Guid> AnswerTo(IpMistakeStatementFacts facts) => stored(await records.WriteIpPeriodCorrectionAsync(IpPeriodCorrection.TrueOutcome(
            IpPeriodCloseSamples.TrueOutcome(facts, Ann, Why, NotPayable), rowDecidedOn: null, Why, reference: null), identities, default)).Id;
        Task<IpRenewalWriteResult> Send(Guid statement, Guid answer) => writer.RecordCorrectedOutcomeAsync(
            IpRenewalDecisionInput.ForCorrection(Renewal, NotPayable, statement, answer, Why, Row.RowVersion), MayWrite, default);
        async Task<IEnumerable<Guid>> InForceNow() => (await mistakes.ReadInForceAsync([Right], default)).Select(s => s.StatementId);

        CreatedClosed();
        var first = await StatedNow();
        (await InForceNow()).Should().Equal(first.Id);
        var firstAnswer = await AnswerTo(first.Facts);
        if (answered)
        {
            Is(await Send(first.Id, firstAnswer), IpRenewalWriteOutcome.Written, IpRenewalDecisionRules.WrittenCode);
            Is(await Send(first.Id, firstAnswer), IpRenewalWriteOutcome.AlreadyWritten, IpRenewalDecisionRules.AlreadyWrittenCode);
        }

        CreatedClosed(secondsLater: 1);
        (await InForceNow()).Should().BeEmpty();
        await IsRefused(() => Send(first.Id, firstAnswer), IpRenewalDecisionRules.RecordOfEarlierRowCode);

        var second = await StatedNow();
        (await InForceNow()).Should().Equal(second.Id);
        await IsRefused(() => Send(first.Id, firstAnswer), IpRenewalDecisionRules.RecordOfEarlierRowCode);
        var secondAnswer = await AnswerTo(second.Facts);
        Is(await Send(second.Id, secondAnswer), IpRenewalWriteOutcome.Written, IpRenewalDecisionRules.WrittenCode);
        Is(await Send(second.Id, secondAnswer), IpRenewalWriteOutcome.AlreadyWritten, IpRenewalDecisionRules.AlreadyWrittenCode);
        (await InForceNow()).Should().BeEmpty();

        new[] { first.Id, firstAnswer, second.Id, secondAnswer }.Should().OnlyHaveUniqueItems();
    }
}
