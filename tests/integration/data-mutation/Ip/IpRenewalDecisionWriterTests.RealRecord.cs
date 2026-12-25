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
    [Theory]
    [InlineData(OtherChannel, Paid)]
    [InlineData(OtherChannel, Abandoned)]
    [InlineData(NotPayable, OtherChannel)]
    public async Task ACloseAStatementAndATrueOutcome_AreTakenFromTheRecordsAsTheyWereStored(string closed, string truth)
    {
        var (store, records) = DecisionRecordWriterIpPeriodCloseTests.World(right: Right, clock: _time);
        var identities = IpPeriodCloseSamples.Identities(DecisionRecordWriterTests.WriterUser);
        var reinstatements = IpReinstatementSamples.Reader(_entities.Object, _ => Task.FromResult(DecisionRecordWriterTests.WriterUser));
        var mistakes = IpPeriodCloseSamples.MistakeReader(_entities.Object, reinstatements);
        var writer = new IpRenewalDecisionWriter(
            _entities.Object, _lease, _confirmation, _ => Task.FromResult(DecisionRecordWriterTests.WriterUser), _standingRecords.WriteAsync, _time, reinstatements,
            mistakes, _log, _bffApplications);
        Entity Stored(DecisionRecordWriteResult written)
        {
            written.AlreadyRecorded.Should().BeFalse();
            var created = store.Created.Single(c => c.Id == written.RecordId);
            // What Dataverse sets itself.
            created["createdby"] = created["modifiedby"] = new EntityReference("systemuser", DecisionRecordWriterTests.WriterUser);
            created["createdon"] = _time.GetUtcNow().UtcDateTime;
            _records[created.Id] = Copy(created);
            _time.Advance(TimeSpan.FromMinutes(1));
            return created;
        }

        void RowIsOf(Entity record, Guid person)
        {
            Row.GetAttributeValue<DateTime>("sprk_decidedon").Should().Be(record.GetAttributeValue<DateTime>("sprk_decidedon"));
            Row.GetAttributeValue<EntityReference>("sprk_decidedbyid").Id.Should().Be(person).And.Be(record.GetAttributeValue<EntityReference>("sprk_confirmedby").Id);
        }

        // The close.
        var close = Stored(await records.WriteIpPeriodCloseAsync(CloseFacts(closed) with { DecidedOnToWrite = null }, Why, identities, default));
        Is(await writer.RecordPersonCloseAsync(IpRenewalDecisionInput.ForPersonClose(Renewal, closed, close.Id, Row.RowVersion), default),
            IpRenewalWriteOutcome.Written, IpRenewalDecisionRules.WrittenCode);
        RowIsOf(close, Ann);

        // The statement.
        var row = IpRenewalDecisionWriter.RowOf(Row);
        var stated = new IpMistakeStatementFacts(Renewal, Right, null, 4, IpRenewalDecisionKey.OutcomeText(row.Outcome), row.DecidedOn);
        var statement = Stored(await records.WriteIpPeriodCorrectionAsync(IpPeriodCorrection.Mistake(stated, Ben, Why), identities, default));
        var inForce = (await mistakes.ReadInForceAsync([Right], default)).Should().ContainSingle().Subject;
        (inForce.StatementId, inForce.Trusted, inForce.MistakenOutcome, inForce.MistakenDecidedOn).Should().Be((statement.Id, true, closed, row.DecidedOn));

        // The true outcome, with a reason as long as the column, and a line end after it.
        var reason = new string('r', 2000) + "\n";
        var facts = IpPeriodCloseSamples.TrueOutcome(stated, Ben, reason, truth);
        var answer = Stored(await records.WriteIpPeriodCorrectionAsync(
            IpPeriodCorrection.TrueOutcome(facts, row.DecidedOn, reason, truth == Paid ? IpPeriodCloseSamples.Reference : null), identities, default));
        var input = IpRenewalDecisionInput.ForCorrection(Renewal, truth, statement.Id, answer.Id, reason, Row.RowVersion);
        Is(await writer.RecordCorrectedOutcomeAsync(input, default), IpRenewalWriteOutcome.Written, IpRenewalDecisionRules.WrittenCode);
        RowIsOf(answer, Ben);
        IpRenewalDecisionKey.OutcomeText(Option(Row, "sprk_outcome")).Should().Be(truth);
        Row.GetAttributeValue<string>("sprk_decisionreason").Should().Be(truth == Abandoned ? answer.GetAttributeValue<string>("sprk_reason") : null);
        answer.GetAttributeValue<string>("sprk_reason").Should().HaveLength(2000);
        (await mistakes.ReadInForceAsync([Right], default)).Should().BeEmpty();

        Is(await writer.RecordCorrectedOutcomeAsync(input, default), IpRenewalWriteOutcome.AlreadyWritten, IpRenewalDecisionRules.AlreadyWrittenCode);
    }
}
