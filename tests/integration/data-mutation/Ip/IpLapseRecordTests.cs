using System.Text.Json;
using System.Text.Json.Nodes;
using FluentAssertions;
using Microsoft.Xrm.Sdk;
using Spaarke.Dataverse.Ip;
using Spaarke.Rules.Data;
using Sprk.Bff.Api.Services.Ip;
using Sprk.Bff.Api.Services.Ip.Renewals;
using Sprk.Bff.Api.Services.Signals;
using Sprk.Bff.Api.Services.Signals.Actions;
using Sprk.Bff.Api.Tests.Shared.Ip;
using Xunit;
using static Sprk.Bff.Api.Tests.Shared.Ip.IpPeriodCloseSamples;

namespace Sprk.Bff.Api.Tests.Integration.DataMutation.Ip;

/// <summary>
/// spaarke-ip-module-r1 (fact contract 1.15.0): the record that a right lapsed by a renewal period that was not paid. Its facts are a closed list, and
/// <see cref="IpLapseRecord.CheckAsync"/> trusts it only when the application wrote it, nobody else changed it, and it agrees with the right and the period's row.
/// Anything else is "not known". KEEP path: tests/integration/data-mutation.
/// </summary>
public sealed class IpLapseRecordTests
{
    private static readonly Guid Writer = IpReinstatementSamples.Writer;
    private static readonly DateOnly GraceEnd = new(2026, 9, 30);

    private static readonly IpLapseRecordFacts Facts = new(
        RenewalOf(Right), RowCreatedAt, 4, GraceEnd, RollStated: true, "release-7", "PAT.ANNUITY.TEST", 3, "sha256-test");

    private static IpRenewalDecisionRow Row() => new()
    {
        Id = RenewalOf(Right),
        RightId = Right,
        PeriodNumber = 4,
        CreatedOn = RowCreatedAt.AddMilliseconds(300),
        DueDate = new DateOnly(2026, 3, 31),
        GraceEnd = GraceEnd,
        Outcome = IpFactCodes.OutcomeNotPaid,
    };

    private static string SnapshotOf(IpLapseRecordFacts facts) => JsonSerializer.Serialize(new { facts = facts.ToFactValues() });

    private static Entity Record(IpLapseRecordFacts? facts = null) => new("sprk_decisionrecord", Guid.NewGuid())
    {
        ["sprk_actioncode"] = "ip-renewal-lapsed",
        ["sprk_regardingipright"] = new EntityReference("sprk_ipright", Right),
        ["sprk_factsnapshot"] = SnapshotOf(facts ?? Facts),
        ["createdby"] = new EntityReference("systemuser", Writer),
        ["modifiedby"] = new EntityReference("systemuser", Writer),
    };

    private static Task<IpLapseRecordTrust> CheckAsync(Entity record, IpRenewalDecisionRow? row = null, Guid? right = null, ApplicationRecordIdentities? identities = null) =>
        IpLapseRecord.CheckAsync(record, right ?? Right, row ?? Row(), identities ?? Identities(), CancellationToken.None);

    [Fact]
    public async Task ARecordOfTheWriter_ThatAgreesWithItsRow_IsTrusted_WithItsFacts()
    {
        (await CheckAsync(Record())).Should().Be(new IpLapseRecordTrust.Trusted(Facts));

        // A period without a grace end: its due date is the last day.
        var noGrace = Row() with { GraceEnd = null };
        (await CheckAsync(Record(Facts with { FinalDate = new DateOnly(2026, 3, 31) }), noGrace)).Should().BeOfType<IpLapseRecordTrust.Trusted>();
    }

    public static TheoryData<string, string> NotTrusted => new()
    {
        { "another action", "ip_lapse_record.other_action" },
        { "the action in capitals", "ip_lapse_record.other_action" },
        { "another right", "ip_lapse_record.other_right" },
        { "no right", "ip_lapse_record.other_right" },
        { "a person who confirmed it", "ip_lapse_record.names_a_person" },
        { "no facts", "ip_lapse_record.unreadable_facts" },
        { "another row", "ip_lapse_record.other_row" },
        { "a row created again at the same id", "ip_lapse_record.other_row" },
        { "another period", "ip_lapse_record.other_period" },
        { "another last day", "ip_lapse_record.other_date" },
        { "the due date, where there is a grace end", "ip_lapse_record.other_date" },
        { "another creator", "ip_lapse_record.not_the_writer" },
        { "no creator", "ip_lapse_record.not_the_writer" },
        { "created on behalf of a person", "ip_lapse_record.on_behalf" },
        { "changed on behalf of a person", "ip_lapse_record.changed" },
    };

    [Theory]
    [MemberData(nameof(NotTrusted))]
    public async Task ARecordThatDiffersInOneThing_IsNotKnown(string what, string code)
    {
        var (record, row) = (Record(), Row());
        var person = new EntityReference("systemuser", Person);
        switch (what)
        {
            case "another action": record["sprk_actioncode"] = DecisionActionCatalog.IpRenewalAbandonCode; break;
            case "the action in capitals": record["sprk_actioncode"] = "IP-RENEWAL-LAPSED"; break;
            case "another right": record["sprk_regardingipright"] = new EntityReference("sprk_ipright", Guid.NewGuid()); break;
            case "no right": record.Attributes.Remove("sprk_regardingipright"); break;
            case "a person who confirmed it": record["sprk_confirmedby"] = person; break;
            case "no facts": record.Attributes.Remove("sprk_factsnapshot"); break;
            case "another row": record = Record(Facts with { RenewalId = RenewalOf(Right, 5) }); break;
            case "a row created again at the same id": row = row with { CreatedOn = RowCreatedAt.AddDays(1) }; break;
            case "another period": record = Record(Facts with { Period = 5 }); break;
            case "another last day": record = Record(Facts with { FinalDate = GraceEnd.AddDays(1) }); break;
            case "the due date, where there is a grace end": record = Record(Facts with { FinalDate = row.DueDate!.Value }); break;
            case "another creator": record["createdby"] = person; break;
            case "no creator": record.Attributes.Remove("createdby"); break;
            case "created on behalf of a person": record["createdonbehalfby"] = person; break;
            case "changed on behalf of a person": record["modifiedonbehalfby"] = person; break;
            default: throw new InvalidOperationException(what);
        }

        (await CheckAsync(record, row)).Should().Be(new IpLapseRecordTrust.NotKnown(code));
    }

    [Fact]
    public async Task TheRowOfAnotherRight_IsNotKnown() =>
        (await CheckAsync(Record(), Row() with { RightId = Guid.NewGuid() })).Should().Be(new IpLapseRecordTrust.NotKnown("ip_lapse_record.other_row"));

    /// <summary>The writer can't be looked up now: that is no answer about the lapse either way.</summary>
    [Fact]
    public async Task WhenTheWriterCannotBeLookedUp_ItIsNotKnown()
    {
        var identities = new ApplicationRecordIdentities(new InMemoryEntityWorld().Entities.Object, _ => throw new TimeoutException(), new HashSet<Guid>());

        (await CheckAsync(Record(), identities: identities)).Should().BeOfType<IpLapseRecordTrust.NotKnown>();
    }

    [Fact]
    public void TheFacts_AreAClosedList()
    {
        IpLapseRecordFacts.Names.Should().Equal("renewalId", "rowCreatedOn", "period", "finalDate", "rollStated", "releaseId", "ruleKey", "ruleVersion", "contentHash");
        Facts.ToFactValues().Keys.Should().BeEquivalentTo(IpLapseRecordFacts.Names);
        IpLapseRecordFacts.Parse(SnapshotOf(Facts)).Should().Be(Facts);
    }

    public static TheoryData<string> EachFact() => new(IpLapseRecordFacts.Names);

    /// <summary>A fact that is missing, is null or has another shape, and one fact more.</summary>
    [Theory]
    [MemberData(nameof(EachFact))]
    public async Task ASnapshotWithoutOneOfTheFacts_IsNotRead(string fact)
    {
        foreach (var change in new Action<JsonObject>[]
                 {
                     facts => facts.Remove(fact), facts => facts[fact] = null, facts => facts[fact] = new JsonObject(),
                     facts => facts[fact + "2"] = facts[fact]!.DeepClone(),
                 })
        {
            var snapshot = JsonNode.Parse(SnapshotOf(Facts))!.AsObject();
            change(snapshot["facts"]!.AsObject());
            var record = Record();
            record["sprk_factsnapshot"] = snapshot.ToJsonString();

            IpLapseRecordFacts.Parse(snapshot.ToJsonString()).Should().BeNull();
            (await CheckAsync(record)).Should().Be(new IpLapseRecordTrust.NotKnown("ip_lapse_record.unreadable_facts"));
        }
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("{}")]
    [InlineData("[]")]
    [InlineData("not json")]
    [InlineData("{\"facts\":[]}")]
    public void TextThatHoldsNoFacts_IsNotRead(string? snapshot) => IpLapseRecordFacts.Parse(snapshot).Should().BeNull();

    [Fact]
    public void FactsWithoutARuleOrARelease_AreNotRead()
    {
        foreach (var facts in new[]
                 {
                     Facts with { RuleKey = " " }, Facts with { ReleaseId = "" }, Facts with { ContentHash = "" }, Facts with { RuleVersion = 0 },
                     Facts with { Period = 0 }, Facts with { Period = 201 }, Facts with { FinalDate = default }, Facts with { RenewalId = Guid.Empty },
                 })
        {
            IpLapseRecordFacts.Parse(SnapshotOf(facts)).Should().BeNull(facts.ToString());
        }
    }

    // ── The kind ──────────────────────────────────────────────────────────────────────────────────────────────────────────────────

    /// <summary>The system's lapse is a kind of its own: in none of the sets that an entry for a person or a tool resolves a code in.</summary>
    [Fact]
    public void TheLapseCode_IsInNoOtherCatalogSet()
    {
        const string code = DecisionActionCatalog.IpRenewalLapsedCode;
        DecisionActionCatalog.IpLapseActions.Select(a => a.Code).Should().Equal("ip-renewal-lapsed").And.Equal(code);
        DecisionActionCatalog.TryGetIpLapse(code, out var definition).Should().BeTrue();
        definition.RecordClass.Should().Be(DecisionRecordClass.Routine, "no person decides it");
        DecisionActionCatalog.TryGetIpLapse(code.ToUpperInvariant(), out _).Should().BeFalse("a code is never guessed");

        DecisionActionCatalog.TryGet(code, out _).Should().BeFalse();
        DecisionActionCatalog.TryGetBilling(code, out _).Should().BeFalse();
        DecisionActionCatalog.TryGetRecordProcedure(code, out _).Should().BeFalse();
        DecisionActionCatalog.TryGetIpClose(code, out _).Should().BeFalse();
        DecisionActionCatalog.TryGetIpFamilyWizard(code, out _).Should().BeFalse();
        DecisionActionCatalog.TryGetIpRenewal(code, out _).Should().BeFalse();
        DecisionActionCatalog.TryGetIpPeriodClose(code, out _).Should().BeFalse();
        DecisionActionCatalog.TryGetIpReinstate(code, out _).Should().BeFalse();
        DecisionActionCatalog.TryGetOnboarding(code, out _).Should().BeFalse();
        DecisionActionCatalog.TryGetMonitoring(code, out _).Should().BeFalse();
    }

    /// <summary>A close by a person and a lapse by the system stay two kinds: each reader takes only its own.</summary>
    [Fact]
    public async Task TheSystemsLapse_IsNoCloseByAPerson_AndTheReverse()
    {
        IpPeriodRecordFacts.KindOf(DecisionActionCatalog.IpRenewalLapsedCode, SnapshotOf(Facts)).Should().BeNull();

        var byAPerson = IpPeriodCloseSamples.Record(Close());
        byAPerson["createdby"] = byAPerson["modifiedby"] = new EntityReference("systemuser", Writer);
        (await CheckAsync(byAPerson)).Should().Be(new IpLapseRecordTrust.NotKnown(IpLapseRecord.OtherActionCode));
    }
}
