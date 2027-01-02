using System.Text.Json;
using FluentAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Query;
using Moq;
using Sprk.Bff.Api.Services.Dataverse;
using Sprk.Bff.Api.Services.Ip.Renewals;
using Sprk.Bff.Api.Services.Signals;
using Sprk.Bff.Api.Services.Signals.Actions;
using Sprk.Bff.Api.Tests.Services.Signals;
using Sprk.Bff.Api.Tests.Shared.Ip;
using Sprk.Bff.Api.Tests.TestInfrastructure;
using Xunit;
using static Sprk.Bff.Api.Tests.Shared.Ip.IpPeriodCloseSamples;

namespace Sprk.Bff.Api.Tests.Integration.DataMutation.Signals;

/// <summary>
/// spaarke-ip-module-r1, close a renewal period by hand (slice S1): the Decision Records of a person's close, of the statement that a close was a mistake and
/// of the true outcome (<see cref="DecisionRecordWriter.WriteIpPeriodCloseAsync"/>, <see cref="DecisionRecordWriter.WriteIpPeriodCorrectionAsync"/>), and the
/// one check of them (<see cref="IpPeriodCloseRecords.CheckAsync"/>). The writer's Dataverse doubles are <see cref="DecisionRecordWriterTests.Harness"/>'s,
/// with the lookups evaluated. KEEP path: tests/integration/data-mutation (ADR-038).
/// </summary>
public sealed class DecisionRecordWriterIpPeriodCloseTests
{
    private static readonly Guid FamilyId = Guid.Parse("c105e000-0000-4000-8000-0000000000f1");
    private static readonly DateTime Now = new(2026, 12, 20, 9, 30, 0, 700, DateTimeKind.Utc);
    private static readonly DateTime NowStored = new(2026, 12, 20, 9, 30, 0, DateTimeKind.Utc);

    /// <summary>The writer over the harness's Dataverse, with <paramref name="right"/> filed under a family.</summary>
    internal static (DecisionRecordWriterTests.Harness H, DecisionRecordWriter Writer) World(DateTime? now = null, Guid? right = null, TimeProvider? clock = null)
    {
        var filed = right ?? Right;
        var h = DecisionRecordWriterTests.WithBillingLookups(new DecisionRecordWriterTests.Harness());
        h.Ownership.Setup(r => r.ResolveOwnerAsync(It.IsAny<RecordOwnershipContext>(), It.IsAny<CancellationToken>()))
            .Callback<RecordOwnershipContext, CancellationToken>((c, _) => h.OwnerAsks.Add(c))
            .ReturnsAsync((RecordOwnershipContext c, CancellationToken _) =>
                RecordOwnerResolution.Owned(Guid.NewGuid()) with { CreatedByPerson = c.RequestedBy?.SystemUserId });
        h.Rows[("sprk_ipright", filed)] = new Entity("sprk_ipright", filed)
        {
            ["sprk_familyid"] = new EntityReference("sprk_ipfamily", FamilyId),
            ["sprk_regardingipfamily"] = new EntityReference("sprk_ipfamily", FamilyId),
        };
        var catalog = new Dictionary<string, Guid>(RecordTypeCatalogStub.SpaarkeDev1, StringComparer.Ordinal)
        {
            ["sprk_ipfamily"] = Guid.NewGuid(),
            ["sprk_ipright"] = Guid.NewGuid(),
        };
        var coreAncestors = new CoreAncestorResolver(
            h.Entities.Object,
            (_, _) => Task.FromResult<IReadOnlySet<string>>(new HashSet<string>(
                CoreAncestorResolver.CoreAncestorLookups.Select(l => l.LookupAttribute)
                    .Concat(CoreAncestorResolver.IntermediateRootColumns.Values.SelectMany(c => c.Select(x => x.Column))),
                StringComparer.OrdinalIgnoreCase)),
            NullLogger<CoreAncestorResolver>.Instance);
        var writer = new DecisionRecordWriter(
            new OntologyWriterDataverseClient(() => h.Org.Object, NullLogger<OntologyWriterDataverseClient>.Instance),
            h.Ownership.Object, coreAncestors, h.Entities.Object, new RecordTypeCatalogStub(catalog),
            clock ?? new FakeTimeProvider(new DateTimeOffset(now ?? Now, TimeSpan.Zero)), h.Log, new GateSharingWorld().Sharing, new Sprk.Bff.Api.Tests.Integration.DataMutation.CoreAncestorStamping.StampWorld().AfterWriteRestamp);
        return (h, writer);
    }

    private static ApplicationRecordIdentities Ids() => Identities(DecisionRecordWriterTests.WriterUser);

    private static Task<DecisionRecordWriteResult> WriteAsync(DecisionRecordWriter writer, IpPeriodCloseFacts facts, string reason = Reason) =>
        writer.WriteIpPeriodCloseAsync(facts, reason, Ids(), default);

    private static Task<DecisionRecordWriteResult> WriteAsync(DecisionRecordWriter writer, IpPeriodCorrection correction) =>
        writer.WriteIpPeriodCorrectionAsync(correction, Ids(), default);

    private static Task<DecisionRecordWriteResult> WriteAsync(DecisionRecordWriter writer, IpDecisionChangeFacts facts, string? reason = Reason) =>
        writer.WriteIpPeriodDecisionChangeAsync(facts, reason, Ids(), default);

    private static IpPeriodCorrection Answer(IpTrueOutcomeFacts facts, DateTime? row = null, string reason = Reason, string? reference = Reference) =>
        IpPeriodCorrection.TrueOutcome(facts, row ?? ClosedAt, reason, facts.TrueOutcome == IpRenewalDecisionKey.OutcomePaid ? reference : null);

    /// <summary>The records created so far as the writer left them: changed last by the writer.</summary>
    private static Entity Stored(DecisionRecordWriterTests.Harness h)
    {
        foreach (var created in h.Created)
            created["modifiedby"] = new EntityReference("systemuser", DecisionRecordWriterTests.WriterUser);
        return h.Created[^1];
    }

    private static T FactsOf<T>(Entity record) where T : IpPeriodRecordFacts =>
        IpPeriodCloseRecords.StatedFactsOf(record).Should().BeOfType<T>().Subject;

    private static bool IsEarlierRead(QueryExpression query) =>
        query.EntityName == "sprk_decisionrecord" && query.Criteria.Conditions.All(c => c.AttributeName != "sprk_steps");

    [Theory]
    [InlineData(IpRenewalDecisionKey.OutcomePaidOtherChannel, "ip-renewal-close-paid-other")]
    [InlineData(IpRenewalDecisionKey.OutcomeNotPayable, "ip-renewal-close-not-payable")]
    public async Task AClose_IsRecordedUnderTheRight_WithThePersonAndTheReason_AndIsTrusted(string outcome, string code)
    {
        var (h, writer) = World();
        var facts = Close(outcome: outcome);

        var result = await WriteAsync(writer, facts, "  " + Reason + "\n");

        var row = Stored(h);
        (result.RecordId, result.AlreadyRecorded, row.Id).Should().Be((facts.RecordId, false, facts.RecordId));
        row.GetAttributeValue<string>("sprk_actioncode").Should().Be(code);
        row.GetAttributeValue<EntityReference>("sprk_regardingipright").Id.Should().Be(Right);
        row.GetAttributeValue<string>("sprk_corerecordid").Should().Be(FamilyId.ToString("D"));
        row.GetAttributeValue<EntityReference>("sprk_confirmedby").Id.Should().Be(Person);
        row.GetAttributeValue<string>("sprk_reason").Should().Be(Reason);
        row.GetAttributeValue<OptionSetValue>("sprk_recordclass").Value.Should().Be((int)RecordedDecisionClass.Judgement);
        row.GetAttributeValue<DateTime>("sprk_decidedon").Should().Be(NowStored);
        h.OwnerAsks.Should().ContainSingle().Which.RequestedBy!.SystemUserId.Should().Be(Person, "a person asked for it");

        FactsOf<IpPeriodCloseFacts>(row).Should().Be(facts with { DecidedOnToWrite = NowStored }, "the clock, to the second");
        (await TrustOf(row)).Should().Be(new IpPeriodRecordTrust.Trusted(facts with { DecidedOnToWrite = NowStored }, Person));
    }

    /// <summary>A stored close from before the payment's step could be a fact: its texts never change.</summary>
    [Fact]
    public async Task AStoredCloseWithoutAPaymentStep_IsReadAndTrusted_AndTheSameCloseStillMeetsIt()
    {
        const string snapshot =
            "{\"facts\":{\"renewalId\":\"345b0128-d61c-8649-be38-f3f53261392e\",\"rightId\":\"c105e000-0000-4000-8000-0000000000a1\",\"designItemId\":null,\"periodNumber\":4,\"rowCreatedOn\":\"2026-03-01T08:30:15Z\"," +
            "\"priorOutcome\":\"NONE\",\"priorDecision\":\"PAY\",\"priorDecidedOn\":\"2026-12-20T09:00:00Z\",\"dueDate\":\"2026-06-01\",\"lastPayableDate\":\"2026-12-01\"," +
            "\"periodCloseOutcome\":\"PAID_OTHER_CHANNEL\",\"closedBy\":\"c105e000-0000-4000-8000-0000000000b1\",\"reasonHash\":\"9737045AE51EDEB2D0D2FCFEF3DF73A46869DCFBB6DB50944B0E73F82E96A730\",\"decidedOnToWrite\":\"2026-12-20T09:30:00Z\"}}";
        const string hash = "9B1E33523E75A7E4935D1336CEBB40A26D73869613C66C2433992BFD81CD2368";
        var facts = Close(prior: ClosedAt);
        var stored = StoredAs(facts with { DecidedOnToWrite = NowStored });
        stored.Id = Guid.Parse("54686284-c4a7-f9be-5db7-8ce808499ea1");
        stored["sprk_factsnapshot"] = snapshot;

        (await TrustOf(stored)).Should().Be(new IpPeriodRecordTrust.Trusted(facts with { DecidedOnToWrite = NowStored }, Person));
        facts.RecordId.Should().Be(stored.Id);
        DecisionRecordWriter.IpPeriodRecordHash(facts, facts.ActionCode, Person, Reason).Should().Be(hash);

        // The same close, whose facts now name who decided before.
        DecisionRecordWriter.IpPeriodRecordHash(
            facts with { PriorActor = IpRenewalDecisionKey.ActorPerson, PriorDecidedBy = OtherPerson.ToString("D") }, facts.ActionCode, Person, Reason).Should().Be(hash);
    }

    /// <summary>Who decided before never makes another close of the same one: the record that is there stands, with what it says or does not say of it.</summary>
    [Theory]
    [InlineData(null, null)]
    [InlineData("PERSON", "c105e000-0000-4000-8000-0000000000b2")]
    [InlineData("NOT_STATED", "NOT_STATED")]
    public async Task TheSameClose_MeetsItsRecord_WhateverThatSaysOfWhoDecidedBefore(string? actor, string? by)
    {
        var (h, writer) = World();
        var recorded = Close(prior: ClosedAt) with { PriorActor = actor, PriorDecidedBy = by };
        await WriteAsync(writer, recorded);

        var again = await WriteAsync(writer, recorded with { PriorActor = IpRenewalDecisionKey.ActorInstruction, PriorDecidedBy = null });

        (again.RecordId, again.AlreadyRecorded).Should().Be((recorded.RecordId, true));
        h.Created.Should().ContainSingle();
        var facts = FactsOf<IpPeriodCloseFacts>(Stored(h));
        (facts.PriorActor, facts.PriorDecidedBy).Should().Be((actor, by));
        h.Created[0].Attributes.Where(a => by is not null && a.Value is string text && text.Contains(by, StringComparison.Ordinal)).Select(a => a.Key)
            .Should().BeSubsetOf(["sprk_factsnapshot"]);
    }

    [Fact]
    public async Task AStatement_AndATrueOutcome_AreRecordedAndTrusted_TheReferenceInTheStepOnly()
    {
        var (h, writer) = World();

        await WriteAsync(writer, IpPeriodCorrection.Mistake(Mistake(), OtherPerson, Reason));
        var statement = Stored(h);
        statement.GetAttributeValue<string>("sprk_actioncode").Should().Be("ip-renewal-closed-by-mistake");
        statement.GetAttributeValue<EntityReference>("sprk_confirmedby").Id.Should().Be(OtherPerson);
        statement.GetAttributeValue<string>("sprk_reason").Should().Be(Reason);
        (await TrustOf(statement)).Should().Be(new IpPeriodRecordTrust.Trusted(Mistake(), OtherPerson));

        await WriteAsync(writer, Answer(TrueOutcome()));
        var answer = Stored(h);
        answer.Id.Should().Be(TrueOutcome().RecordId);
        answer.GetAttributeValue<string>("sprk_actioncode").Should().Be("ip-renewal-true-outcome");
        (await TrustOf(answer)).Should().Be(new IpPeriodRecordTrust.Trusted(TrueOutcome(toWrite: NowStored), Person));
        answer.Attributes.Where(a => a.Value is string text && text.Contains(Reference, StringComparison.Ordinal)).Select(a => a.Key).Should().Equal("sprk_steps");
        JsonDocument.Parse(answer.GetAttributeValue<string>("sprk_factsnapshot")).RootElement.GetProperty("facts").GetProperty("paidOn").GetString().Should().Be("2026-05-01");
    }

    [Theory]
    [InlineData(Reason)]
    [InlineData(null)]
    public async Task AChangeOfTheDecision_IsRecordedUnderTheRight_WithThePersonAndItsReasonIfAny_AndIsTrusted(string? reason)
    {
        var (h, writer) = World();
        var facts = Change(IpRenewalDecisionKey.Hold, IpRenewalDecisionKey.Pay, reason: reason, prior: ClosedAt);

        var result = await WriteAsync(writer, facts, reason is null ? null : "  " + reason + "\n");

        var row = Stored(h);
        (result.RecordId, result.AlreadyRecorded, row.Id).Should().Be((facts.RecordId, false, facts.RecordId));
        row.GetAttributeValue<string>("sprk_actioncode").Should().Be("ip-renewal-decision-changed");
        row.GetAttributeValue<EntityReference>("sprk_regardingipright").Id.Should().Be(Right);
        row.GetAttributeValue<EntityReference>("sprk_confirmedby").Id.Should().Be(Person);
        row.GetAttributeValue<string>("sprk_reason").Should().Be(reason);
        row.Contains("sprk_reason").Should().Be(reason is not null);
        row.GetAttributeValue<OptionSetValue>("sprk_recordclass").Value.Should().Be((int)RecordedDecisionClass.Judgement);
        row.GetAttributeValue<DateTime>("sprk_decidedon").Should().Be(NowStored);
        h.OwnerAsks.Should().ContainSingle().Which.RequestedBy!.SystemUserId.Should().Be(Person);
        var step = JsonDocument.Parse(row.GetAttributeValue<string>("sprk_steps")).RootElement.ToString();
        step.Should().ContainAll("2026-06-01", "2026-12-01", "HOLD");
        row.GetAttributeValue<string>("sprk_factsnapshot").Should().NotContain(Reason);
        (await TrustOf(row)).Should().Be(new IpPeriodRecordTrust.Trusted(facts with { DecidedOnToWrite = NowStored }, Person));

        // The same request again, and with another reason.
        (await WriteAsync(writer, facts, reason)).AlreadyRecorded.Should().BeTrue();
        h.Created.Should().ContainSingle();
        await WriteAsync(writer, Change(IpRenewalDecisionKey.Hold, IpRenewalDecisionKey.Pay, reason: "Another reason.", prior: ClosedAt), "Another reason.");
        h.Created.Should().HaveCount(2);
    }

    /// <summary>The first change or close did not reach the row: the next one of the same renewal states a later decided-on all the same.</summary>
    [Fact]
    public async Task AChangeAfterAClose_AndACloseAfterAChange_StateALaterDecidedOn()
    {
        var (h, writer) = World();

        await WriteAsync(writer, Change());
        FactsOf<IpDecisionChangeFacts>(Stored(h)).DecidedOnToWrite.Should().Be(NowStored);
        await WriteAsync(writer, Close());
        FactsOf<IpPeriodCloseFacts>(Stored(h)).DecidedOnToWrite.Should().Be(NowStored.AddSeconds(1));
        await WriteAsync(writer, Change(person: OtherPerson));
        FactsOf<IpDecisionChangeFacts>(Stored(h)).DecidedOnToWrite.Should().Be(NowStored.AddSeconds(2));
        await WriteAsync(writer, Change(period: 5));
        FactsOf<IpDecisionChangeFacts>(Stored(h)).DecidedOnToWrite.Should().Be(NowStored, "another renewal");
        await WriteAsync(writer, Answer(TrueOutcome()));
        FactsOf<IpTrueOutcomeFacts>(Stored(h)).DecidedOnToWrite.Should().Be(NowStored, "an answer follows answers");
    }

    [Theory]
    [InlineData("as written", null)]
    [InlineData("changed on behalf of a user", IpPeriodCloseRecords.ChangedCode)]
    [InlineData("created on behalf of a user", IpPeriodCloseRecords.OnBehalfCode)]
    [InlineData("with another decision in its facts", IpPeriodCloseRecords.OtherIdCode)]
    [InlineData("with a close's code", IpPeriodCloseRecords.OtherActionCode)]
    [InlineData("with facts that cannot be read", IpPeriodCloseRecords.UnreadableFactsCode)]
    [InlineData("confirmed by another person", IpPeriodCloseRecords.OtherPersonCode)]
    public async Task ARecordOfAChange_IsTrustedOnlyAsTheWriterLeftIt(string how, string? code)
    {
        var facts = Change(toWrite: NowStored);
        var record = StoredAs(facts);
        var user = new EntityReference("systemuser", OtherPerson);
        switch (how)
        {
            case "changed on behalf of a user": record["modifiedonbehalfby"] = user; break;
            case "created on behalf of a user": record["createdonbehalfby"] = user; break;
            case "with another decision in its facts": record["sprk_factsnapshot"] = SnapshotOf(facts with { ChangedDecision = IpRenewalDecisionKey.Pay }); break;
            case "with a close's code": record["sprk_actioncode"] = DecisionActionCatalog.IpRenewalClosePaidOtherCode; break;
            case "with facts that cannot be read": record["sprk_factsnapshot"] = "{\"facts\":{\"changedDecision\":1}}"; break;
            case "confirmed by another person": record["sprk_confirmedby"] = user; break;
        }

        var trust = await IpPeriodCloseRecords.CheckAsync(record, Right, Ids(), default);

        trust.Should().Be(code is null ? new IpPeriodRecordTrust.Trusted(facts, Person) : new IpPeriodRecordTrust.NotTrusted(code));
    }

    [Fact]
    public async Task TheSameRequestTwice_LeavesOneRecord_WithItsFirstDecidedOn()
    {
        var (h, writer) = World();
        await WriteAsync(writer, Close());
        await WriteAsync(writer, IpPeriodCorrection.Mistake(Mistake(), Person, Reason));
        await WriteAsync(writer, Answer(TrueOutcome()));
        Stored(h);
        // A later clock, over the same records.
        var (later, laterWriter) = World(Now.AddHours(1));
        later.Seeded.AddRange(h.Created.Select(c => { c["createdby"] = c["modifiedby"]; return c; }));

        var close = await WriteAsync(laterWriter, Close());
        var statement = await WriteAsync(laterWriter, IpPeriodCorrection.Mistake(Mistake(), Person, " " + Reason));
        var answer = await WriteAsync(laterWriter, Answer(TrueOutcome(), row: NowStored));

        later.Created.Should().BeEmpty();
        new[] { close, statement, answer }.Should().OnlyContain(r => r.AlreadyRecorded);
        new[] { close.RecordId, statement.RecordId, answer.RecordId }.Should().Equal(h.Created.Select(c => c.Id));
    }

    [Fact]
    public async Task TwoConcurrentAttempts_LeaveOneRecord_AndTheOtherFindsIt()
    {
        var (h, writer) = World();
        h.HoldKeyedLookupsUntil(2);

        var results = await Task.WhenAll(Task.Run(() => WriteAsync(writer, Close())), Task.Run(() => WriteAsync(writer, Close())));

        h.Created.Should().ContainSingle();
        h.DuplicateRefusals.Should().Be(1, "both attempts passed the lookup and reached the create");
        results.Count(r => r.AlreadyRecorded).Should().Be(1);
        results.Select(r => r.RecordId).Distinct().Should().ContainSingle();
    }

    [Fact]
    public async Task AnotherPersonOrReason_GivesAnotherClose_AndAnotherAnswer_ButMeetsTheOneStatement()
    {
        var (h, writer) = World();
        await WriteAsync(writer, Close());
        Stored(h);
        await WriteAsync(writer, Close(person: OtherPerson));
        Stored(h);
        await WriteAsync(writer, Close(reason: "Another reason."), "Another reason.");
        Stored(h);
        await WriteAsync(writer, Answer(TrueOutcome()));
        Stored(h);
        await WriteAsync(writer, Answer(TrueOutcome(person: OtherPerson)));
        Stored(h);
        await WriteAsync(writer, IpPeriodCorrection.Mistake(Mistake(), Person, Reason));
        h.Created.Select(c => c.Id).Should().OnlyHaveUniqueItems().And.HaveCount(6);

        foreach (var (person, reason) in new[] { (OtherPerson, Reason), (Person, "Another reason.") })
        {
            var refused = await FluentActions.Awaiting(() => WriteAsync(writer, IpPeriodCorrection.Mistake(Mistake(), person, reason)))
                .Should().ThrowAsync<DecisionRecordRefusedException>();
            refused.Which.Reason.Should().Be(DecisionRecordRefusalReason.ReviewInvalid);
            refused.Which.IsOtherContent.Should().BeTrue("the statement stands, with what the first person said");
        }

        h.Created.Should().HaveCount(6);
    }

    [Theory]
    [InlineData(-3600, false)] // the clock is an hour ahead of the row
    [InlineData(0, true)]      // the same second
    [InlineData(3600, true)]   // the clock is an hour behind the row
    public async Task TheDecidedOnToWrite_IsAWholeSecond_LaterThanTheRows(int rowAheadBySeconds, bool afterTheRow)
    {
        var row = NowStored.AddSeconds(rowAheadBySeconds);
        var expected = afterTheRow ? row.AddSeconds(1) : NowStored;
        var (h, writer) = World();

        await WriteAsync(writer, Close(prior: row));
        FactsOf<IpPeriodCloseFacts>(Stored(h)).DecidedOnToWrite.Should().Be(expected).And.BeAfter(row);
        h.Created[^1].GetAttributeValue<DateTime>("sprk_decidedon").Should().Be(expected, "the record and the row state one time");

        await WriteAsync(writer, Answer(TrueOutcome(), row));
        FactsOf<IpTrueOutcomeFacts>(Stored(h)).DecidedOnToWrite.Should().Be(expected);
    }

    [Fact]
    public async Task ACloseThatFollowsAnother_AndASecondAnswer_StateALaterDecidedOn()
    {
        var (h, writer) = World();
        List<DateTime?> closes = [], answers = [];
        foreach (var person in new[] { Person, OtherPerson, Guid.NewGuid() })
        {
            await WriteAsync(writer, Close(person: person));
            closes.Add(FactsOf<IpPeriodCloseFacts>(Stored(h)).DecidedOnToWrite);
            await WriteAsync(writer, Answer(TrueOutcome(person: person)));
            answers.Add(FactsOf<IpTrueOutcomeFacts>(Stored(h)).DecidedOnToWrite);
        }

        closes.Should().Equal(NowStored, NowStored.AddSeconds(1), NowStored.AddSeconds(2));
        answers.Should().Equal(closes, "the closes do not move an answer, nor the answers a close");
    }

    [Fact]
    public async Task ARecordOfAnotherPeriod_OrStatement_OrOneThatIsNotTrusted_MovesNothing()
    {
        var (h, writer) = World();
        var far = NowStored.AddYears(1);
        var forged = StoredAs(Close(person: OtherPerson, toWrite: far));
        forged["modifiedby"] = new EntityReference("systemuser", OtherPerson);
        forged["modifiedonbehalfby"] = new EntityReference("systemuser", OtherPerson);
        h.Seeded.AddRange(
        [
            forged, StoredAs(Close(period: 5, toWrite: far)), StoredAs(TrueOutcome(Mistake(decidedOn: ClosedAt.AddSeconds(5)), toWrite: far)),
            StoredAs(Mistake()),
        ]);

        await WriteAsync(writer, Close());
        FactsOf<IpPeriodCloseFacts>(Stored(h)).DecidedOnToWrite.Should().Be(NowStored);
        await WriteAsync(writer, Answer(TrueOutcome()));
        FactsOf<IpTrueOutcomeFacts>(Stored(h)).DecidedOnToWrite.Should().Be(NowStored);
    }

    public static TheoryData<string> NotRead => new() { "a failed read", "a full page", "an unknown writer", "a check that cannot be made", "a failed lookup" };

    [Theory]
    [MemberData(nameof(NotRead))]
    public async Task EarlierRecordsThatCannotBeReadOrChecked_LeaveNothingWritten_AndTheSameRequestMayBeSentAgain(string notRead)
    {
        var (h, writer) = World();
        var identities = Ids();
        switch (notRead)
        {
            case "a failed read":
                h.QueryFault = (query, _) => IsEarlierRead(query) ? new TimeoutException("later") : null;
                break;
            case "a failed lookup":
                h.QueryFault = (query, _) => IsEarlierRead(query) ? null : new TimeoutException("later");
                break;
            case "a full page":
                h.Entities.Setup(e => e.RetrieveMultipleAsync(It.Is<QueryExpression>(q => IsEarlierRead(q)), It.IsAny<CancellationToken>()))
                    .ReturnsAsync(new EntityCollection { MoreRecords = true });
                break;
            case "an unknown writer":
                identities = new(h.Entities.Object, _ => throw new TimeoutException("later"), new HashSet<Guid>());
                break;
            default: // Changed last by a user this server cannot name: it knows no BFF identity of its own.
                h.Seeded.AddRange([StoredAs(Close(person: OtherPerson, toWrite: NowStored)), StoredAs(TrueOutcome(person: OtherPerson, toWrite: NowStored))]);
                h.Seeded.ForEach(r => r["modifiedby"] = new EntityReference("systemuser", Guid.NewGuid()));
                break;
        }

        Func<Task>[] writes =
        [
            () => writer.WriteIpPeriodCloseAsync(Close(), Reason, identities, default),
            () => writer.WriteIpPeriodCorrectionAsync(Answer(TrueOutcome()), identities, default),
            () => writer.WriteIpPeriodDecisionChangeAsync(Change(), Reason, identities, default),
        ];
        foreach (var write in writes)
            (await write.Should().ThrowAsync<DecisionRecordRefusedException>()).Which.Reason.Should().Be("decision_ip_period_close_lookup_failed");

        h.Created.Should().BeEmpty();
        h.Log.Entries.Count(e => e.Message.Contains(ApplicationDecisionRecord.NoBffIdentityCode, StringComparison.Ordinal))
            .Should().Be(notRead == "a check that cannot be made" ? 3 : 0, "a missing configuration has its own code");
    }

    [Fact]
    public async Task ARightWithoutAFamily_IsRefused_AndNothingIsWritten()
    {
        var (h, writer) = World();
        h.Rows[("sprk_ipright", Right)] = new Entity("sprk_ipright", Right);

        (await FluentActions.Awaiting(() => WriteAsync(writer, Close())).Should().ThrowAsync<DecisionRecordRefusedException>())
            .Which.Reason.Should().Be(DecisionRecordRefusalReason.SubjectUnfileable);
        h.Created.Should().BeEmpty();
    }

    /// <summary>The question before a write has the answer of the write: the same rights can be filed.</summary>
    [Theory]
    [InlineData("one family", true)]
    [InlineData("the family's own column only", true)]
    [InlineData("none", false)]
    [InlineData("two different ones", false)]
    [InlineData("the right is gone", false)]
    [InlineData("a failed read", null)]
    public async Task WhetherTheRightIsUnderOneFamily_IsAnsweredAsTheWriteWould(string families, bool? filed)
    {
        var (h, writer) = World();
        var right = h.Rows[("sprk_ipright", Right)];
        switch (families)
        {
            case "the family's own column only": right.Attributes.Remove("sprk_regardingipfamily"); break;
            case "none": right.Attributes.Clear(); break;
            case "two different ones": right["sprk_regardingipfamily"] = new EntityReference("sprk_ipfamily", Guid.NewGuid()); break;
            case "the right is gone":
                h.RowReadFault = new System.ServiceModel.FaultException<OrganizationServiceFault>(new OrganizationServiceFault { ErrorCode = unchecked((int)0x80040217) }, "gone");
                break;
            case "a failed read": h.RowReadFault = new TimeoutException("later"); break;
        }

        string? writes = null, asked = null;
        try { await WriteAsync(writer, Close()); }
        catch (DecisionRecordRefusedException refused) { writes = refused.Reason; }

        try { asked = await writer.IsIpRightUnderOneFamilyAsync(Right, default) ? null : DecisionRecordRefusalReason.SubjectUnfileable; }
        catch (DecisionRecordRefusedException refused) { asked = refused.Reason; }

        asked.Should().Be(writes).And.Be(filed switch { true => null, false => DecisionRecordRefusalReason.SubjectUnfileable, null => DecisionRecordRefusalReason.FilingFailed });
        h.Created.Should().HaveCount(filed == true ? 1 : 0);
    }

    public static TheoryData<string> Invalid => new()
    {
        "facts of another period", "facts without the row's creation", "a creation that is no whole second",
        "a statement without the row's creation", "a statement with a creation that is no whole second",
        "a decided-on handed in", "no reason", "a reason too long", "another reason than the facts'", "no person",
        "a payment without a reference", "another reference than the facts'", "a reference without a payment", "a reference too long",
        "a change whose facts name a reason it has not", "a change with a reason its facts do not name", "a change with a blank reason", "a change with another reason",
        "a change with a reason too long", "a change with its decided-on", "a close without a reason", "a statement without a reason",
    };

    [Theory]
    [MemberData(nameof(Invalid))]
    public async Task AnInvalidRequest_IsRefusedBeforeAnyRead_AndRepeatsNoText(string invalid)
    {
        var (h, writer) = World();
        var tooLong = new string('x', 2001);
        Func<Task> write = invalid switch
        {
            "facts of another period" => () => WriteAsync(writer, Close() with { PeriodNumber = 5 }),
            "facts without the row's creation" => () => WriteAsync(writer, Close() with { RowCreatedOn = default }),
            "a creation that is no whole second" => () => WriteAsync(writer, Close() with { RowCreatedOn = ClosedAt.AddMilliseconds(500) }),
            "a statement without the row's creation" => () => WriteAsync(writer, IpPeriodCorrection.Mistake(Mistake() with { RowCreatedOn = default }, Person, Reason)),
            "a statement with a creation that is no whole second" =>
                () => WriteAsync(writer, IpPeriodCorrection.Mistake(Mistake(rowCreated: ClosedAt.AddMilliseconds(500)), Person, Reason)),
            "a decided-on handed in" => () => WriteAsync(writer, Close(toWrite: NowStored)),
            "no reason" => () => WriteAsync(writer, Close(reason: " "), " "),
            "a reason too long" => () => WriteAsync(writer, Close(reason: tooLong), tooLong),
            "another reason than the facts'" => () => WriteAsync(writer, Close(), "Another reason."),
            "no person" => () => WriteAsync(writer, IpPeriodCorrection.Mistake(Mistake(), Guid.Empty, Reason)),
            "a payment without a reference" => () => WriteAsync(writer, Answer(TrueOutcome(), reference: " ")),
            "another reference than the facts'" => () => WriteAsync(writer, Answer(TrueOutcome(), reference: "RCPT-1")),
            "a reference without a payment" => () => WriteAsync(writer,
                IpPeriodCorrection.TrueOutcome(TrueOutcome(outcome: IpRenewalDecisionKey.OutcomeAbandoned), ClosedAt, Reason, Reference)),
            "a change whose facts name a reason it has not" => () => WriteAsync(writer, Change(), null),
            "a change with a reason its facts do not name" => () => WriteAsync(writer, Change(reason: null)),
            "a change with a blank reason" => () => WriteAsync(writer, Change(reason: null), " "),
            "a change with another reason" => () => WriteAsync(writer, Change(), "Another reason."),
            "a change with a reason too long" => () => WriteAsync(writer, Change(reason: tooLong), tooLong),
            "a change with its decided-on" => () => WriteAsync(writer, Change(toWrite: NowStored)),
            "a close without a reason" => () => WriteAsync(writer, Close(), null!),
            "a statement without a reason" => () => WriteAsync(writer, IpPeriodCorrection.Mistake(Mistake(), Person, null!)),
            _ => () => WriteAsync(writer, Answer(TrueOutcome(reference: tooLong[..101]), reference: tooLong[..101])),
        };

        (await write.Should().ThrowAsync<DecisionRecordRefusedException>()).Which.Reason.Should().Be(DecisionRecordRefusalReason.ReviewInvalid);

        h.Created.Should().BeEmpty();
        h.Lookups.Should().BeEmpty();
    }

    [Fact]
    public async Task NoLogNamesAReasonOrAReference_NorDoesARefusal()
    {
        var (h, writer) = World();
        await WriteAsync(writer, Close());
        Stored(h);
        await WriteAsync(writer, Close());
        await WriteAsync(writer, IpPeriodCorrection.Mistake(Mistake(), Person, Reason));
        await WriteAsync(writer, Answer(TrueOutcome()));
        await WriteAsync(writer, Change());
        var refusals = new List<Exception>();
        foreach (var write in new Func<Task>[]
                 {
                     () => WriteAsync(writer, IpPeriodCorrection.Mistake(Mistake(), OtherPerson, Reason)),
                     () => WriteAsync(writer, Close(), Reason + " More."),
                     () => WriteAsync(writer, Change(reason: null)),
                     () => WriteAsync(writer, Answer(TrueOutcome(), reference: Reference + "9")),
                 })
            refusals.Add((await write.Should().ThrowAsync<DecisionRecordRefusedException>()).Which);

        h.Log.Entries.Should().HaveCountGreaterThanOrEqualTo(7);
        var texts = h.Log.Entries.Select(e => e.Message + e.Exception).Concat(refusals.Select(r => r.ToString()));
        texts.Should().NotContain(t => t.Contains(Reason, StringComparison.Ordinal) || t.Contains(Reference, StringComparison.Ordinal));
        IpPeriodCorrection.Mistake(Mistake(), Person, Reason).ToString().Should().NotContain(Reason);
    }

    public static TheoryData<string, string?> Judged => new()
    {
        { "as written", null },
        { "about another right", IpPeriodCloseRecords.OtherRightCode },
        { "with another code of the set", IpPeriodCloseRecords.OtherActionCode },
        { "with the other close's code", IpPeriodCloseRecords.OtherActionCode },
        { "with another decision's code", IpPeriodCloseRecords.OtherActionCode },
        { "with another outcome in its facts", IpPeriodCloseRecords.OtherActionCode },
        { "with another due date in its facts", IpPeriodCloseRecords.OtherIdCode },
        { "with facts that cannot be read", IpPeriodCloseRecords.UnreadableFactsCode },
        { "without a person", IpPeriodCloseRecords.UnreadableFactsCode },
        { "confirmed by another person", IpPeriodCloseRecords.OtherPersonCode },
        { "at another id", IpPeriodCloseRecords.OtherIdCode },
        { "created by another user", IpPeriodCloseRecords.NotTheWriterCode },
        { "created on behalf of a user", IpPeriodCloseRecords.OnBehalfCode },
        { "changed on behalf of a user", IpPeriodCloseRecords.ChangedCode },
    };

    [Theory]
    [MemberData(nameof(Judged))]
    public async Task ARecord_IsTrustedOnlyAsTheWriterLeftIt(string how, string? code)
    {
        var facts = Close(toWrite: NowStored);
        var record = StoredAs(facts);
        var right = Right;
        var user = new EntityReference("systemuser", OtherPerson);
        switch (how)
        {
            case "about another right": right = Guid.NewGuid(); break;
            case "with another code of the set": record["sprk_actioncode"] = DecisionActionCatalog.IpRenewalTrueOutcomeCode; break;
            case "with the other close's code": record["sprk_actioncode"] = DecisionActionCatalog.IpRenewalCloseNotPayableCode; break;
            case "with another decision's code": record["sprk_actioncode"] = DecisionActionCatalog.IpRenewalPayCode; break;
            case "with another outcome in its facts":
                record["sprk_factsnapshot"] = SnapshotOf(facts with { Outcome = IpRenewalDecisionKey.OutcomeNotPayable });
                break;
            case "with another due date in its facts": record["sprk_factsnapshot"] = SnapshotOf(facts with { DueDate = new(2026, 6, 2) }); break;
            case "with facts that cannot be read": record["sprk_factsnapshot"] = "{\"facts\":{\"periodCloseOutcome\":1}}"; break;
            case "without a person": record.Attributes.Remove("sprk_confirmedby"); break;
            case "confirmed by another person": record["sprk_confirmedby"] = user; break;
            case "at another id": record.Id = Guid.NewGuid(); break;
            case "created by another user": record["createdby"] = user; break;
            case "created on behalf of a user": record["createdonbehalfby"] = user; break;
            case "changed on behalf of a user": record["modifiedonbehalfby"] = user; break;
        }

        var trust = await IpPeriodCloseRecords.CheckAsync(record, right, Ids(), default);

        trust.Should().Be(code is null ? new IpPeriodRecordTrust.Trusted(facts, Person) : new IpPeriodRecordTrust.NotTrusted(code));
    }

    [Fact]
    public async Task ADecidedOnChangedInTheFacts_IsNotDetectedByTheId_SoOnlyTheLastChangeProtectsIt()
    {
        var facts = Close(toWrite: NowStored);
        var record = StoredAs(facts);
        record["sprk_factsnapshot"] = SnapshotOf(facts with { DecidedOnToWrite = NowStored.AddDays(1) });
        record["modifiedby"] = new EntityReference("systemuser", OtherPerson);

        (await IpPeriodCloseRecords.CheckAsync(record, Right, Ids(), default)).Should().BeOfType<IpPeriodRecordTrust.Unavailable>(
            "who changed it is not known here, and that is never trusted");
    }

    private static Entity StoredAs(IpPeriodRecordFacts facts) => Record(facts, writer: DecisionRecordWriterTests.WriterUser);

    private static Task<IpPeriodRecordTrust> TrustOf(Entity stored)
    {
        var read = new Entity(stored.LogicalName, stored.Id);
        foreach (var (name, value) in stored.Attributes)
            read[name] = value;
        read["createdby"] = new EntityReference("systemuser", DecisionRecordWriterTests.WriterUser);
        return IpPeriodCloseRecords.CheckAsync(read, Right, Ids(), default);
    }

    [Fact]
    public async Task TheOtherEntries_TakeNoneOfTheseCodes()
    {
        var (h, writer) = World();
        foreach (var action in DecisionActionCatalog.IpPeriodCloseActions)
        {
            var standing = new IpRenewalDecisionRecordRequest(
                RenewalOf(Right), Right, 4, action.Code, "RIGHT", new DateOnly(2026, 6, 1), new DateOnly(2026, 12, 1), new DateTimeOffset(Now, TimeSpan.Zero));
            await FluentActions.Awaiting(() => writer.WriteIpRenewalDecisionAsync(standing, default)).Should().ThrowAsync<DecisionRecordRefusedException>();
            new Action(() => IpRenewalDecisionKey.EngineActionCodeOf(action.Code)).Should().Throw<ArgumentOutOfRangeException>("the engine's codes are its own three");
        }

        h.Created.Should().BeEmpty();
    }
}
