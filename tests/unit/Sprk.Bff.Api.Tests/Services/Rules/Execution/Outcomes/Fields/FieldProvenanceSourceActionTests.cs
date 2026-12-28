using FluentAssertions;
using Microsoft.Extensions.Options;
using Microsoft.Xrm.Sdk;
using Moq;
using Spaarke.Dataverse;
using Sprk.Bff.Api.Services.Rules.Closures;
using Sprk.Bff.Api.Services.Rules.Execution;
using Sprk.Bff.Api.Services.Rules.Execution.Outcomes.Events;
using Sprk.Bff.Api.Services.Rules.Execution.Outcomes.Fields;
using Sprk.Bff.Api.Tests.TestInfrastructure;
using Xunit;

namespace Sprk.Bff.Api.Tests.Services.Rules.Execution.Outcomes.Fields;

/// <summary>
/// spaarke-rules-engine-r1 task 405h (uac-r2, 2026-12-23): the source Action's id in a renewal period's completion Action's provenance. It is read strictly
/// (one entry, one id, as the engine writes it), a write of another entry keeps it, no write makes one out of a text that does not give it, and no other
/// reader of the provenance sees it.
/// </summary>
public sealed class FieldProvenanceSourceActionTests
{
    private const string Id = "405a0000-0000-4000-8000-0000000000aa";
    private const string OtherId = "405a0000-0000-4000-8000-0000000000bb";
    private static readonly Guid Run = Guid.Parse("405a0000-0000-4000-8000-0000000000ee");

    private static string Entry(string members) => $$"""{"source":"Engine","hash":"sha256:x"{{(members.Length == 0 ? "" : ",")}}{{members}}}""";

    private static string Text(string fields, string version = "\"v\":1") => "{" + version + ",\"fields\":{" + fields + "}}";

    private static readonly string Good = Text($"\"sprk_sourceaction\":{Entry($"\"sourceAction\":\"{Id}\"")}");

    /// <summary>Texts that give no id. The first members of the pairs name the case.</summary>
    private static readonly Dictionary<string, string?> NoId = new()
    {
        ["no text"] = null,
        ["a blank text"] = "  ",
        ["not JSON"] = "{\"v\":1,\"fields\":",
        ["JSON that is no object"] = "[1]",
        ["another version"] = Text($"\"sprk_sourceaction\":{Entry($"\"sourceAction\":\"{Id}\"")}", "\"v\":2"),
        ["no version"] = "{\"fields\":{\"sprk_sourceaction\":" + Entry($"\"sourceAction\":\"{Id}\"") + "}}",
        ["two versions"] = Text($"\"sprk_sourceaction\":{Entry($"\"sourceAction\":\"{Id}\"")}", "\"v\":1,\"v\":1"),
        ["no entry"] = Text($"\"sprk_basedate\":{Entry("")}"),
        ["an entry with no id"] = Text($"\"sprk_sourceaction\":{Entry("")}"),
        ["an empty id"] = Text($"\"sprk_sourceaction\":{Entry("\"sourceAction\":\"\"")}"),
        ["the empty Guid"] = Text($"\"sprk_sourceaction\":{Entry("\"sourceAction\":\"00000000-0000-0000-0000-000000000000\"")}"),
        ["an id that is null"] = Text($"\"sprk_sourceaction\":{Entry("\"sourceAction\":null")}"),
        ["an id that is a number"] = Text($"\"sprk_sourceaction\":{Entry("\"sourceAction\":7")}"),
        ["an id that is no Guid"] = Text($"\"sprk_sourceaction\":{Entry("\"sourceAction\":\"the grant\"")}"),
        ["an id with a space"] = Text($"\"sprk_sourceaction\":{Entry($"\"sourceAction\":\" {Id}\"")}"),
        ["an id in capitals"] = Text($"\"sprk_sourceaction\":{Entry($"\"sourceAction\":\"{Id.ToUpperInvariant()}\"")}"),
        ["an id in braces"] = Text($"\"sprk_sourceaction\":{Entry($"\"sourceAction\":\"{{{Id}}}\"")}"),
        ["two ids"] = Text($"\"sprk_sourceaction\":{Entry($"\"sourceAction\":[\"{Id}\",\"{OtherId}\"]")}"),
        ["the id twice in the entry"] = Text($"\"sprk_sourceaction\":{Entry($"\"sourceAction\":\"{OtherId}\",\"sourceAction\":\"{Id}\"")}"),
        ["the same id twice in the entry"] = Text($"\"sprk_sourceaction\":{Entry($"\"sourceAction\":\"{Id}\",\"sourceAction\":\"{Id}\"")}"),
        ["the id twice, once in another case"] = Text($"\"sprk_sourceaction\":{Entry($"\"SourceAction\":\"{OtherId}\",\"sourceAction\":\"{Id}\"")}"),
        ["two entries"] = Text($"\"sprk_sourceaction\":{Entry($"\"sourceAction\":\"{OtherId}\"")},\"sprk_sourceaction\":{Entry($"\"sourceAction\":\"{Id}\"")}"),
        ["two entries, one with no id"] = Text($"\"sprk_sourceaction\":{Entry("")},\"sprk_sourceaction\":{Entry($"\"sourceAction\":\"{Id}\"")}"),
        ["two entries, one in another case"] = Text($"\"SPRK_SourceAction\":{Entry($"\"sourceAction\":\"{OtherId}\"")},\"sprk_sourceaction\":{Entry($"\"sourceAction\":\"{Id}\"")}"),
        ["one entry in another case"] = Text($"\"SPRK_SourceAction\":{Entry($"\"sourceAction\":\"{Id}\"")}"),
        ["two lists of entries"] = "{\"v\":1,\"fields\":{},\"fields\":{\"sprk_sourceaction\":" + Entry($"\"sourceAction\":\"{Id}\"") + "}}",
        ["a text that is no text"] = Text($"\"sprk_sourceaction\":{Entry("\"sourceAction\":\"\\ud800\"")}"),
        ["the entry is no object"] = Text($"\"sprk_sourceaction\":\"{Id}\""),
    };

    public static TheoryData<string> TextsWithNoId() => new(NoId.Keys);

    [Fact(DisplayName = "405h must-not-fire: one entry with one id gives that id, also beside other entries")]
    public void OneEntryWithOneId_GivesTheId()
    {
        FieldProvenance.SourceActionIdOf(Good).Should().Be(Guid.Parse(Id));
        FieldProvenance.SourceActionIdOf(Text($"\"sprk_basedate\":{Entry("")},\"sprk_sourceaction\":{Entry($"\"sourceAction\":\"{Id}\"")}")).Should().Be(Guid.Parse(Id));
    }

    [Theory(DisplayName = "405h must-fire: a text without exactly one entry with exactly one id gives no id")]
    [MemberData(nameof(TextsWithNoId))]
    public void AnyOtherText_GivesNoId(string why) => FieldProvenance.SourceActionIdOf(NoId[why]).Should().BeNull(why);

    [Theory(DisplayName = "405h must-fire: a write of another entry over a text that gives no id does not make one: the written text gives none either")]
    [MemberData(nameof(TextsWithNoId))]
    public void AWrite_NeverRepairsTheEntry(string why)
    {
        var written = FieldProvenance.With(NoId[why], [("sprk_basedate", FieldProvenanceEntry.For(FieldValueSource.Engine, new DateOnly(2027, 1, 1), Run))]);

        FieldProvenance.SourceActionIdOf(written).Should().BeNull(why);
        FieldProvenance.Read(written).Should().ContainKey("sprk_basedate", "the entry that was asked for is written");
    }

    [Fact(DisplayName = "405h: no entry the engine writes for another field names a source Action")]
    public void AnOrdinaryEntry_HasNoId()
    {
        var written = FieldProvenance.With(null, [("sprk_sourceaction", FieldProvenanceEntry.For(FieldValueSource.Engine, Id, Run))]);
        written.Should().NotContain("sourceAction\":");
        FieldProvenance.SourceActionIdOf(written).Should().BeNull();
    }

    // ── The other readers of the provenance ──

    /// <summary>A closed Action or Task with a date, its provenance with or without the entry on the source Action.</summary>
    private static Entity Row(bool withId)
    {
        var app = Guid.Parse(OtherId);
        var row = EventRow(app);
        var text = FieldProvenance.With(withId ? Good : null,
        [
            ("sprk_finalduedate", FieldProvenanceEntry.For(FieldValueSource.Engine, new DateOnly(2027, 1, 1), Run)),
            ("sprk_basedate", FieldProvenanceEntry.For(FieldValueSource.Human, new DateOnly(2027, 1, 1), Run)),
            (EngineEventColumns.CompletionOutcome, FieldProvenanceEntry.For(FieldValueSource.Human, 1, Run) with { ClosedBy = OtherId, ClosedOn = "2027-05-01" }),
        ]);
        (FieldProvenance.SourceActionIdOf(text) is not null).Should().Be(withId, "the test's premise");
        row[EngineEventColumns.FieldProvenance] = text;
        return row;
    }

    private static Entity EventRow(Guid app) => new Entity("sprk_event", Guid.Parse("405a0000-0000-4000-8000-0000000000c1"))
    {
        ["createdby"] = new EntityReference("systemuser", app),
        ["modifiedby"] = new EntityReference("systemuser", app),
        ["statecode"] = new OptionSetValue(0),
        ["sprk_source"] = new OptionSetValue(EngineEventColumns.EngineSourceValue),
        ["sprk_rulekey"] = "US-PAT-RENEWAL",
        ["sprk_ruleversion"] = "3",
        ["sprk_releaseid"] = "2027.Q1",
        ["sprk_contenthash"] = "sha256:" + new string('a', 64),
        ["sprk_intentkey"] = "key",
        ["sprk_eventtypecode"] = "US.PAT.MAINT.FEE.PAID",
        ["sprk_sourceaction"] = new EntityReference("sprk_event", Guid.Parse(Id)),
        ["sprk_regardingevent"] = new EntityReference("sprk_event", Guid.Parse(Id)),
    }.Sealed();

    [Theory(DisplayName = "405h must-not-fire: the trust order decides a field the same with and without the source Action's id beside it")]
    [InlineData("sprk_finalduedate")]
    [InlineData("sprk_basedate")]
    [InlineData("sprk_duedate")]
    public async Task TheTrustOrder_IgnoresTheId(string column)
    {
        var guard = new TrustOrderManualValueGuard(Mock.Of<IOptionsMonitor<FieldWriteOptions>>(o => o.CurrentValue == new FieldWriteOptions()));
        Task<EngineFieldDecision> DecideAsync(bool withId) => guard.DecideAsync(
            new EngineFieldWrite(Guid.NewGuid(), column, new DateOnly(2027, 1, 1), new DateOnly(2027, 2, 2), Row(withId), new EngineRunRoute(EngineRunKind.Recalculation, Run)), default);

        (await DecideAsync(true)).Should().Be(await DecideAsync(false));
        FieldProvenance.Of(Row(true), column, new DateOnly(2027, 1, 1)).Should().Be(FieldProvenance.Of(Row(false), column, new DateOnly(2027, 1, 1)));
    }

    [Fact(DisplayName = "405h must-not-fire: the close date and the closer, and whether undo finds the row untouched, are the same with and without the id")]
    public void TheCloseAndTheUndo_IgnoreTheId()
    {
        foreach (var withId in new[] { true, false })
        {
            var row = Row(withId);
            ClosureService.StoredCloseDate(row, EventStatusCode.Closed).Should().Be(new DateOnly(2027, 5, 1));
            var entries = FieldProvenance.Read(row.GetAttributeValue<string>(EngineEventColumns.FieldProvenance))!;
            entries.Values.Select(e => e.ClosedBy).Where(p => p is not null).Should().Equal(OtherId);
            entries.Values.Should().OnlyContain(e => e.ConfirmedBy == null && e.HeldChange == null && e.AcceptedBy == null && !e.Override);
            UndoService.IsUntouched(row, Guid.Parse(OtherId)).Should().BeTrue();
        }
    }
}
