using System.Text.Json;
using System.Text.Json.Nodes;
using FluentAssertions;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Query;
using Moq;
using Spaarke.Dataverse;
using Spaarke.Dataverse.Onboarding;
using Sprk.Bff.Api.Services.Signals;
using Sprk.Bff.Api.Services.Signals.Actions;
using Xunit;

namespace Sprk.Bff.Api.Tests.Services.Signals;

/// <summary>
/// spaarke-data-onboarding-r1 task 034, slice 10: the Decision Record of a confirmed import match, and which records count as one when they
/// are read (<see cref="DecisionRecordWriter.ReadMatchConfirmationsAsync"/>).
/// </summary>
public sealed partial class DecisionRecordWriterTests
{
    private static readonly Guid McRun = Guid.Parse("00340000-0000-4000-8000-0000000000e1");
    private static readonly Guid McRecord = Guid.Parse("00340000-0000-4000-8000-0000000000e2");

    private static MatchQuestion Question(Guid? pair = null, Guid? run = null) => new()
    {
        MapRunId = run ?? McRun,
        MappingVersion = 3,
        MappingHash = new string('a', 64),
        Kinds = [MatchPairs.KindRecord],
        Table = "contact",
        PairId = pair ?? Guid.Parse("00340000-0000-4000-8000-0000000000e3"),
        RecordId = McRecord,
        Hash = new string('b', 64),
    };

    private static MatchConfirmationRecordRequest Confirmation(Guid? person = null, MatchQuestion? match = null) =>
        new(IbBatch, person ?? IbApprover, match ?? Question(), IbCreator, IbStager, [IbStager, IbValidator]);

    private static async Task<Harness> ConfirmedAsync()
    {
        var h = ImportBatchHarness();
        await h.Writer.WriteMatchConfirmationAsync(Confirmation());
        return h;
    }

    private static async Task<IReadOnlyList<(Guid ConfirmedBy, MatchQuestion Match)>> ReadAsync(Harness h, Guid? run = null) =>
        await h.Writer.ReadMatchConfirmationsAsync(IbBatch, run ?? McRun, CancellationToken.None);

    /// <summary>The one written record as a row that someone else could have made or changed.</summary>
    private static Entity Moved(Harness h)
    {
        var row = h.Row;
        h.Created.Clear();
        row.Id = Guid.NewGuid();
        row["createdby"] = new EntityReference("systemuser", WriterUser);
        row["statecode"] = new OptionSetValue(0);
        h.Seeded.Add(row);
        return row;
    }

    [Fact]
    public async Task ConfirmationsOnALaterPage_AreRead()
    {
        var h = await ConfirmedAsync();
        var row = Moved(h);
        var pages = new List<(int Page, string? Cookie)>();
        h.Entities.Setup(e => e.RetrieveMultipleAsync(It.Is<QueryExpression>(q => q.EntityName == "sprk_decisionrecord"), It.IsAny<CancellationToken>()))
            .ReturnsAsync((QueryExpression query, CancellationToken _) =>
            {
                pages.Add((query.PageInfo.PageNumber, query.PageInfo.PagingCookie));
                return query.PageInfo.PageNumber == 1
                    ? new EntityCollection { MoreRecords = true, PagingCookie = "<cookie page=\"1\" />" } : new EntityCollection([row]);
            });

        (await ReadAsync(h)).Should().ContainSingle();
        pages.Should().Equal((1, null), (2, "<cookie page=\"1\" />"));
    }

    [Fact]
    public async Task MoreConfirmationsThanAreRead_AreNoAnswer()
    {
        var h = ImportBatchHarness();
        h.Entities.Setup(e => e.RetrieveMultipleAsync(It.Is<QueryExpression>(q => q.EntityName == "sprk_decisionrecord"), It.IsAny<CancellationToken>()))
            .ReturnsAsync(() => new EntityCollection { MoreRecords = true, PagingCookie = "<cookie />" });

        await FluentActions.Awaiting(() => ReadAsync(h)).Should().ThrowAsync<InvalidOperationException>();
    }

    [Fact]
    public async Task AConfirmation_IsOneRecordUnderTheBatch_AndIsReadBack()
    {
        var h = ImportBatchHarness();

        var written = await h.Writer.WriteMatchConfirmationAsync(Confirmation());

        written.AlreadyRecorded.Should().BeFalse();
        var row = h.Row;
        row.Id.Should().Be(written.RecordId).And.NotBe(Guid.Empty);
        row.GetAttributeValue<string>("sprk_actioncode").Should().Be("onboarding.match.confirm");
        row.GetAttributeValue<EntityReference>("sprk_regardingimportbatch").Id.Should().Be(IbBatch);
        row.GetAttributeValue<EntityReference>("sprk_confirmedby").Id.Should().Be(IbApprover);
        var read = (await ReadAsync(h)).Should().ContainSingle().Which;
        read.ConfirmedBy.Should().Be(IbApprover);
        read.Match.IsSameAs(Question()).Should().BeTrue();
    }

    [Fact]
    public async Task ARepeat_WritesNothing_AndAnotherPersonOrPairIsAnotherRecord()
    {
        var h = await ConfirmedAsync();

        (await h.Writer.WriteMatchConfirmationAsync(Confirmation())).AlreadyRecorded.Should().BeTrue();
        h.Created.Should().ContainSingle();

        await h.Writer.WriteMatchConfirmationAsync(Confirmation(IbOtherApprover));
        await h.Writer.WriteMatchConfirmationAsync(Confirmation(match: Question(Guid.NewGuid())));
        (await ReadAsync(h)).Should().HaveCount(3);
        h.Created.Select(row => row.Id).Should().OnlyHaveUniqueItems();
    }

    [Fact]
    public async Task ALaterStageRun_DoesNotMakeAnotherRecordOfTheSameConfirmation()
    {
        var h = await ConfirmedAsync();

        var again = await h.Writer.WriteMatchConfirmationAsync(Confirmation() with { StageRunPersons = [IbStager, IbValidator, IbRequester] });

        again.AlreadyRecorded.Should().BeTrue();
        h.Created.Should().ContainSingle();
    }

    public static TheoryData<string> WrongConfirmations() => new()
    {
        "creator", "stager", "stage run", "no person", "no batch", "no runs", "unknown run person", "unknown creator", "unknown stager", "half a question",
    };

    [Theory]
    [MemberData(nameof(WrongConfirmations))]
    public async Task APersonWhoStagedTheBatch_AndWhatIsNotWhole_AreRefused(string wrong)
    {
        var h = ImportBatchHarness();
        var request = wrong switch
        {
            "creator" => Confirmation(IbCreator),
            "stager" => Confirmation(IbStager),
            "stage run" => Confirmation(IbValidator),
            "no person" => Confirmation(Guid.Empty),
            "no batch" => Confirmation() with { BatchId = Guid.Empty },
            "no runs" => Confirmation() with { StageRunPersons = [] },
            "unknown run person" => Confirmation() with { StageRunPersons = [IbStager, Guid.Empty] },
            "unknown creator" => Confirmation() with { CreatedBy = Guid.Empty },
            "unknown stager" => Confirmation() with { StagedBy = Guid.Empty },
            _ => Confirmation(match: Question() with { RecordId = null }),
        };

        await h.Writer.Invoking(w => w.WriteMatchConfirmationAsync(request)).Should().ThrowAsync<DecisionRecordRefusedException>();

        h.Created.Should().BeEmpty();
    }

    /// <summary>The control of <see cref="ARecordThatDoesNotProveItself_CountsForNothing"/>: the row as it is moved there still counts.</summary>
    [Fact]
    public async Task TheRowItself_StillCounts()
    {
        var h = await ConfirmedAsync();
        Moved(h);

        (await ReadAsync(h)).Should().ContainSingle();
    }

    [Theory]
    [InlineData("made by a person")]
    [InlineData("made on the application's behalf")]
    [InlineData("withdrawn")]
    [InlineData("not authorized")]
    [InlineData("the approval's code")]
    [InlineData("another batch")]
    [InlineData("another batch in the facts")]
    [InlineData("another person")]
    [InlineData("no person")]
    [InlineData("another map run")]
    [InlineData("no match")]
    [InlineData("half a match")]
    [InlineData("no facts")]
    public async Task ARecordThatDoesNotProveItself_CountsForNothing(string change)
    {
        var h = await ConfirmedAsync();
        var row = Moved(h);
        switch (change)
        {
            case "made by a person": row["createdby"] = new EntityReference("systemuser", IbApprover); break;
            case "made on the application's behalf": row["createdonbehalfby"] = new EntityReference("systemuser", IbApprover); break;
            case "withdrawn": row["statecode"] = new OptionSetValue(1); break;
            case "not authorized": row["sprk_decisionoutcome"] = new OptionSetValue(-1); break;
            case "the approval's code": row["sprk_actioncode"] = ImportBatchStore.ApprovalActionCode; break;
            case "another batch": row["sprk_regardingimportbatch"] = new EntityReference("sprk_importbatch", McRun); break;
            case "another batch in the facts": Facts(facts => facts["batchId"] = McRecord.ToString()); break;
            case "another person": row["sprk_confirmedby"] = new EntityReference("systemuser", IbOtherApprover); break;
            case "no person": row.Attributes.Remove("sprk_confirmedby"); break;
            case "another map run": Facts(facts => facts["match"]!["mapRunId"] = McRecord.ToString()); break;
            case "no match": Facts(facts => facts["other"] = Take(facts, "match")); break;
            case "half a match": Facts(facts => facts["match"]!.AsObject().Remove("hash")); break;
            default: row["sprk_factsnapshot"] = $"\"mapRunId\":\"{McRun:D}\""; break;
        }

        (await ReadAsync(h)).Should().BeEmpty();

        void Facts(Action<JsonNode> edit)
        {
            var snapshot = JsonNode.Parse(row.GetAttributeValue<string>("sprk_factsnapshot"))!;
            edit(snapshot["facts"]!);
            row["sprk_factsnapshot"] = snapshot.ToJsonString();
        }

        static JsonNode Take(JsonNode facts, string name)
        {
            var taken = facts[name]!.DeepClone();
            facts.AsObject().Remove(name);
            return taken;
        }
    }

    [Fact]
    public async Task ARecordOfAnotherMapRun_IsNotRead()
    {
        var h = await ConfirmedAsync();

        (await ReadAsync(h, McRecord)).Should().BeEmpty();
    }

    [Fact]
    public async Task AFailedRead_IsAFault_AndNotNoConfirmation()
    {
        var h = await ConfirmedAsync();
        h.LookupFault = new TimeoutException("throttled");

        await FluentActions.Invoking(() => ReadAsync(h)).Should().ThrowAsync<TimeoutException>();
    }

    [Fact]
    public async Task AConfirmation_HoldsNoValueOfThePair()
    {
        var h = await ConfirmedAsync();

        using var snapshot = JsonDocument.Parse(h.Row.GetAttributeValue<string>("sprk_factsnapshot"));
        snapshot.RootElement.GetProperty("facts").EnumerateObject().Select(fact => fact.Name)
            .Should().BeEquivalentTo("batchId", "confirmedBy", "match", "createdBy", "stagedBy", "stageRunPersons");
        snapshot.RootElement.GetProperty("facts").GetProperty("match").EnumerateObject().Select(fact => fact.Name)
            .Should().BeEquivalentTo("mapRunId", "mappingVersion", "mappingHash", "kinds", "table", "pairId", "recordId", "hash");
    }

    [Fact]
    public void TheConfirmationsCode_IsAnOnboardingCodeOnly()
    {
        DecisionActionCatalog.TryGetOnboarding(MatchPairs.ConfirmActionCode, out var definition).Should().BeTrue();
        definition.Gate.Should().NotBeNull();
        DecisionActionCatalog.TryGet(MatchPairs.ConfirmActionCode, out _).Should().BeFalse();
        DecisionActionCatalog.TryGetBilling(MatchPairs.ConfirmActionCode, out _).Should().BeFalse();
        DecisionActionCatalog.TryGetRecordProcedure(MatchPairs.ConfirmActionCode, out _).Should().BeFalse();
    }
}
