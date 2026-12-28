using System.Text.Json;
using FluentAssertions;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Query;
using Moq;
using Spaarke.Dataverse;
using Sprk.Bff.Api.Services.Ip;
using Sprk.Bff.Api.Services.Signals;
using Sprk.Bff.Api.Tests.Shared.Ip;
using Xunit;

namespace Sprk.Bff.Api.Tests.Integration.DataMutation.Ip;

/// <summary>
/// spaarke-ip-module-r1 task 064 slice R1a: the one trust check of a reinstatement's Decision Record (<see cref="IpReinstatementRecord"/>), and the
/// facts it carries. Each condition has a case that fails without it. KEEP path: tests/integration/data-mutation (ADR-038).
/// </summary>
public sealed class IpReinstatementRecordTests
{
    private static readonly Guid Right = Guid.Parse("a064d000-0000-4000-8000-0000000000d1");
    private static readonly Guid AnotherRight = Guid.Parse("a064d000-0000-4000-8000-0000000000d2");
    private static readonly Guid Writer = Guid.Parse("a064d000-0000-4000-8000-0000000000a1");
    private static readonly Guid Bff = Guid.Parse("a064d000-0000-4000-8000-0000000000a2");
    private static readonly Guid Person = Guid.Parse("a064d000-0000-4000-8000-0000000000b1");
    private static readonly Guid Record = IpReinstateDecisionKey.RecordIdOf(Right, "7");
    private static readonly Guid BffApplication = Guid.Parse("a064d000-0000-4000-8000-0000000000c1");
    private static readonly IReadOnlySet<Guid> BffApplications = new HashSet<Guid> { BffApplication };

    private static readonly IpReinstatementFacts Facts = new(Right, "7", "LAPSED", "GRANTED",
        new IpReinstatementAnswers(Guid.Parse("a064d000-0000-4000-8000-0000000000e1"), new DateOnly(2026, 12, 1), "NOT_PAID", new DateOnly(2027, 2, 1), "PAY_BY", 5),
        LapsedPeriodOpen: true, HasDesignItemRows: false);

    private static string Snapshot(IpReinstatementFacts facts) => JsonSerializer.Serialize(new { facts = facts.ToFactValues() });

    private static Entity Row(Action<Entity>? change = null, Guid? id = null)
    {
        var row = new Entity("sprk_decisionrecord", id ?? Record)
        {
            ["sprk_actioncode"] = "ip-reinstate",
            ["sprk_regardingipright"] = new EntityReference("sprk_ipright", Right),
            ["sprk_confirmedby"] = new EntityReference("systemuser", Person),
            ["sprk_factsnapshot"] = Snapshot(Facts),
            ["createdby"] = new EntityReference("systemuser", Writer),
            ["modifiedby"] = new EntityReference("systemuser", Writer),
        };
        change?.Invoke(row);
        return row;
    }

    /// <summary>What says that a record is a reinstatement: its action code, or a snapshot with the fact itself. The fact's name in a text is not the
    /// fact, however the quotes in that text are escaped.</summary>
    [Theory]
    [InlineData("its action code", true)]
    [InlineData("the fact in its snapshot", true)]
    [InlineData("the fact in a snapshot that is cut off", true)]
    [InlineData("the name in a text", false)]
    [InlineData("the name in quotes in a text", false)]
    [InlineData("the name in quotes in a text, escaped with a backslash", false)]
    [InlineData("neither", false)]
    public void ACandidate_IsOneByItsCodeOrByTheFact_NotByAWordInAText(string what, bool candidate)
    {
        const string Close = "ip-close-abandoned";
        var quoted = new { facts = new { comment = "It says \"reinstatedOn\": \"2026-12-01\"." } };
        var (code, snapshot) = what switch
        {
            "its action code" => ("ip-reinstate", (string?)null),
            "the fact in its snapshot" => (Close, Snapshot(Facts)),
            "the fact in a snapshot that is cut off" => (Close, Snapshot(Facts)[..(Snapshot(Facts).IndexOf("reinstatedOn", StringComparison.Ordinal) + 20)]),
            "the name in a text" => (Close, JsonSerializer.Serialize(new { facts = new { comment = "See reinstatedOn." } })),
            "the name in quotes in a text" => (Close, JsonSerializer.Serialize(quoted)),
            "the name in quotes in a text, escaped with a backslash" => (Close, JsonSerializer.Serialize(quoted,
                new JsonSerializerOptions { Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping })),
            _ => (Close, (string?)JsonSerializer.Serialize(new { facts = new { stage = "CLOSED" } })),
        };

        IpReinstatementFacts.IsCandidate(code, snapshot).Should().Be(candidate);
    }

    private static Task<IpReinstatementTrust> Read(Entity? row, Func<CancellationToken, Task<Guid>>? writer = null, Guid? recordId = null, bool bffIsKnown = true)
    {
        var entities = new Mock<IGenericEntityService>(MockBehavior.Strict);
        entities.Setup(e => e.RetrieveMultipleAsync(It.IsAny<QueryExpression>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((QueryExpression query, CancellationToken _) =>
            {
                if (query.EntityName == "systemuser")
                {
                    query.Criteria.Conditions.Single().Values.Single().Should().Be(BffApplication);
                    return bffIsKnown ? QueriedColumns.Of(query, new EntityCollection([new Entity("systemuser", Bff)])) : throw new TimeoutException("scripted");
                }

                query.EntityName.Should().Be("sprk_decisionrecord");
                return QueriedColumns.Of(query, new EntityCollection(row is null ? [] : [row]));
            });
        return IpReinstatementRecord.ReadAsync(
            entities.Object, writer ?? (_ => Task.FromResult(Writer)), BffApplications, recordId ?? Record, Right, default);
    }

    [Fact]
    public async Task TheWritersOwnRecord_IsTrusted_WithItsFactsAndThePersonWhoConfirmedIt() =>
        (await Read(Row())).Should().Be(new IpReinstatementTrust.Trusted(Facts, Person));

    /// <summary>The BFF changes the record's owner when the family is made secure or opened again.</summary>
    [Fact]
    public async Task ARecordTheBffChangedLast_IsTrusted() =>
        (await Read(Row(r => r["modifiedby"] = new EntityReference("systemuser", Bff)))).Should().Be(new IpReinstatementTrust.Trusted(Facts, Person));

    public static TheoryData<string, string> Untrusted() => new()
    {
        { "another action", IpReinstatementRecord.OtherActionCode },
        { "about another right", IpReinstatementRecord.OtherRightCode },
        { "facts about another right", IpReinstatementRecord.OtherRightCode },
        { "created by the BFF", IpReinstatementRecord.NotTheWriterCode },
        { "created by nobody", IpReinstatementRecord.NotTheWriterCode },
        { "created on behalf of a person", IpReinstatementRecord.OnBehalfCode },
        { "changed by a person", IpReinstatementRecord.ChangedCode },
        { "changed on behalf of a person", IpReinstatementRecord.ChangedCode },
        { "no last changer", IpReinstatementRecord.ChangedCode },
        { "facts of another version", IpReinstatementRecord.OtherIdCode },
        { "no facts", IpReinstatementRecord.UnreadableFactsCode },
        { "facts that do not fit together", IpReinstatementRecord.UnreadableFactsCode },
        { "nobody confirmed it", IpReinstatementRecord.UnreadableFactsCode },
    };

    [Theory]
    [MemberData(nameof(Untrusted))]
    public async Task ARecordThatFailsOneCondition_IsNotTrusted(string how, string code)
    {
        var row = Row(r =>
        {
            switch (how)
            {
                case "another action": r["sprk_actioncode"] = "ip-close-abandoned"; break;
                case "about another right": r["sprk_regardingipright"] = new EntityReference("sprk_ipright", AnotherRight); break;
                case "facts about another right": r["sprk_factsnapshot"] = Snapshot(Facts with { RightId = AnotherRight }); break;
                case "created by the BFF": r["createdby"] = r["modifiedby"] = new EntityReference("systemuser", Bff); break;
                case "created by nobody": r.Attributes.Remove("createdby"); break;
                case "created on behalf of a person": r["createdonbehalfby"] = new EntityReference("systemuser", Person); break;
                case "changed by a person": r["modifiedby"] = new EntityReference("systemuser", Person); break;
                case "changed on behalf of a person": r["modifiedonbehalfby"] = new EntityReference("systemuser", Person); break;
                case "no last changer": r.Attributes.Remove("modifiedby"); break;
                case "facts of another version": r["sprk_factsnapshot"] = Snapshot(Facts with { RowVersion = "8" }); break;
                case "no facts": r.Attributes.Remove("sprk_factsnapshot"); break;
                case "facts that do not fit together": r["sprk_factsnapshot"] = Snapshot(Facts with { Answers = Facts.Answers with { Fee = "PAID" } }); break;
                default: r.Attributes.Remove("sprk_confirmedby"); break;
            }
        });

        (await Read(row)).Should().Be(new IpReinstatementTrust.NotTrusted(code));
    }

    [Fact]
    public async Task ACopyAtAnotherId_IsNotTrusted()
    {
        var copy = Guid.NewGuid();
        (await Read(Row(id: copy), recordId: copy)).Should().Be(new IpReinstatementTrust.NotTrusted(IpReinstatementRecord.OtherIdCode));
    }

    [Fact]
    public async Task NoRecord_IsNotFound() => (await Read(null)).Should().Be(new IpReinstatementTrust.NotTrusted(IpReinstatementRecord.NotFoundCode));

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task AWriterWhoseIdentityIsNotKnown_IsUnavailable(bool faults) =>
        (await Read(Row(), _ => faults ? throw new InvalidOperationException("scripted") : Task.FromResult(Guid.Empty)))
            .Should().Be(new IpReinstatementTrust.Unavailable());

    [Fact]
    public async Task ALastChangerThatCannotBeCheckedNow_IsUnavailable() =>
        (await Read(Row(r => r["modifiedby"] = new EntityReference("systemuser", Person)), bffIsKnown: false))
            .Should().Be(new IpReinstatementTrust.Unavailable());

    [Fact]
    public async Task ARecordThatCannotBeReadNow_IsUnavailable_NotNotFound()
    {
        var entities = new Mock<IGenericEntityService>(MockBehavior.Strict);
        entities.Setup(e => e.RetrieveMultipleAsync(It.IsAny<QueryExpression>(), It.IsAny<CancellationToken>())).ThrowsAsync(new HttpRequestException("scripted"));

        (await IpReinstatementRecord.ReadAsync(entities.Object, _ => Task.FromResult(Writer), BffApplications, Record, Right, default)).Should().Be(new IpReinstatementTrust.Unavailable());
    }

    [Theory]
    [InlineData("PAID", "2026-11-20", null, 5, true)]
    [InlineData("NOT_PAID", "2027-02-01", "FOLLOW_UP", 5, false)]
    [InlineData("NOT_APPLICABLE", null, null, null, null)]
    public void TheFacts_ReadBackAsTheyWereWritten(string fee, string? date, string? kind, int? period, bool? open)
    {
        var facts = Facts with
        {
            Answers = Facts.Answers with { Fee = fee, FeeDate = date is null ? null : DateOnly.ParseExact(date, "yyyy-MM-dd"), FeeDateKind = kind, LapsedPeriod = period },
            LapsedPeriodOpen = open,
        };

        IpReinstatementFacts.Parse(Snapshot(facts)).Should().Be(facts);
    }

    [Fact]
    public void FactsWithOneLeftOut_AreNotRead()
    {
        foreach (var name in Facts.ToFactValues().Keys)
        {
            var values = Facts.ToFactValues().Where(v => v.Key != name).ToDictionary(v => v.Key, v => v.Value);
            IpReinstatementFacts.Parse(JsonSerializer.Serialize(new { facts = values })).Should().BeNull(name);
        }

        IpReinstatementFacts.Parse("not json").Should().BeNull();
        IpReinstatementFacts.Parse(Snapshot(Facts with { ClosedReasonBefore = "ABANDONED" })).Should().BeNull("only a lapsed right is reinstated");
        IpReinstatementFacts.Parse(Snapshot(Facts with { LapsedPeriodOpen = null })).Should().BeNull("a period is open or not");
    }
}
