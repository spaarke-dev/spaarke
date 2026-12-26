using System.Globalization;
using FluentAssertions;
using Microsoft.Xrm.Sdk;
using Sprk.Bff.Api.Services.Rules.Execution;
using Xunit;

namespace Sprk.Bff.Api.Tests.Seam.RecordCreation;

/// <summary>
/// spaarke-rules-engine-r1 task 405h slice 3: every row the engine creates carries its own seal, written in the one create over the id the creator chose.
/// The real engine creator over the real <c>RecordCreationService</c>; the stored row is rebuilt from the write's own body by this class's column mapping.
/// </summary>
public sealed partial class RecordCreationServicePipelineSeamTests
{
    public static TheoryData<string> EngineRowShapes() => new(["normal", "claim-only", "held", "created closed", "completion Action", "TaskMissed Action"]);

    private static EngineEventCreate TheRow(string shape) => shape switch
    {
        "normal" => TheTask(new Dictionary<string, object?>
        {
            ["sprk_eventname"] = "Respond to Office Action",
            ["sprk_eventtypecode"] = "US.PAT.OA.RESPOND",
            ["sprk_basedate"] = "2027-03-01",
            ["sprk_duedate"] = "2027-06-01",
        }) with
        { IsTask = true, BlockId = "block-1", ClosureGroup = "group-1", Stamp = EngineStamp with { OfficeTimeZone = "America/New_York" } },
        "claim-only" => ClaimOnlyRow.Create(ParentEvent, TaskRight, EngineIntentKey, EngineStamp),
        "held" => TheTask(new Dictionary<string, object?> { ["sprk_eventname"] = "Respond to Office Action", ["sprk_basedate"] = "2027-03-01" })
            with
        { Confirmation = EngineConfirmationState.Pending, Band = EngineConfidenceBand.Yellow, BlockId = "block-1" },
        "created closed" => TheClosedRecord(),
        "completion Action" => TheSystemAction("US.PAT.OA.RESPONSE_FILED"),
        "TaskMissed Action" => TheSystemAction("SYS.TASK_MISSED"),
        _ => throw new ArgumentOutOfRangeException(nameof(shape)),
    };

    private static EngineEventCreate TheSystemAction(string typeCode) =>
        TheTask(new Dictionary<string, object?> { ["sprk_eventname"] = typeCode, ["sprk_eventtypecode"] = typeCode, ["sprk_basedate"] = "2027-05-20" }) with { MemberKey = null };

    /// <summary>The row Dataverse would hold after the create: this class's own reading of the body.</summary>
    private static Entity Stored(Guid id, IReadOnlyDictionary<string, object?> fields)
    {
        var row = new Entity("sprk_event", id) { ["createdby"] = new EntityReference("systemuser", EngineApp) };
        foreach (var column in new[]
                 {
                     "sprk_intentkey", "sprk_rulekey", "sprk_ruleversion", "sprk_releaseid", "sprk_contenthash", "sprk_memberkey", "sprk_blockid", "sprk_closuregroup",
                     "sprk_eventtypecode", "sprk_officetimezone", "sprk_engineseal", "sprk_fieldprovenance",
                 })
        {
            if (StringOf(fields, column) is { } text)
                row[column] = text;
        }

        if (IntOf(fields, "sprk_source") is { } source)
            row["sprk_source"] = new OptionSetValue(source);
        if (StringOf(fields, "sprk_basedate") is { } day)
            row["sprk_basedate"] = DateTime.ParseExact(day, "yyyy-MM-dd", CultureInfo.InvariantCulture);
        foreach (var (column, table) in new[]
                 {
                     ("sprk_engineright", "sprk_ipright"), ("sprk_sourceaction", "sprk_event"), ("sprk_regardingipright", "sprk_ipright"),
                     ("sprk_regardingevent", "sprk_event"),
                 })
        {
            var bind = fields.Keys.SingleOrDefault(k => string.Equals(k, column + "@odata.bind", StringComparison.OrdinalIgnoreCase));
            if (bind is not null)
                row[column] = new EntityReference(table, Guid.Parse(Bind(fields, bind)![^37..^1]));
        }

        return row;
    }

    [Theory(DisplayName = "405h: a row of each kind the engine makes is verified straight after its create, which is one write")]
    [MemberData(nameof(EngineRowShapes))]
    public async Task EngineCreate_SealsTheRow_InTheOneCreate(string shape)
    {
        TheSourceActionUnder(OrdinaryMatter);

        var result = await Creator(ReadsAs(EngineApp)).CreateAsync(EngineRoute, TheRow(shape), FixedCorrelation, CancellationToken.None);

        result.Outcome.Should().Be(EngineEventCreateOutcome.Created, result.Code);
        var (_, id, fields) = _creates.Should().ContainSingle("the row and its seal are one write").Subject;
        result.EventId.Should().Be(id);

        var stored = Stored(id, fields);
        var verdict = EngineRowSeal.Verify(stored, EngineApp);
        verdict.Reason.Should().BeNull();
        verdict.Verified!.RightId.Should().Be(TaskRight);
        verdict.Verified.SourceActionId.Should().Be(ParentEvent);

        stored["sprk_memberkey"] = "another";
        EngineRowSeal.Verify(stored, EngineApp).Reason.Should().Be(EngineRowSeal.SealMismatch, "the seal is this row's, not a constant");
    }

    [Fact(DisplayName = "405h: two creates of the same content have different ids and different seals")]
    public async Task EngineCreate_SealsTheRowsOwnId()
    {
        TheSourceActionUnder(OrdinaryMatter);
        await Creator(ReadsAs(EngineApp)).CreateAsync(EngineRoute, TheRow("normal"), FixedCorrelation, CancellationToken.None);
        await Creator(ReadsAs(EngineApp)).CreateAsync(EngineRoute, TheRow("normal"), FixedCorrelation, CancellationToken.None);

        _creates.Select(c => c.Id).Should().HaveCount(2).And.OnlyHaveUniqueItems();
        _creates.Select(c => StringOf(c.Fields, "sprk_engineseal")).Should().OnlyHaveUniqueItems();
    }

    public static TheoryData<string> PaddedStamps() => new(["rule key", "rule version", "release", "member key", "block id", "closure group", "type code", "no UTF-8 form"]);

    [Theory(DisplayName = "405h: a stamp with a leading or trailing space, or with no UTF-8 form, is refused at the create, with its code; nothing is written")]
    [MemberData(nameof(PaddedStamps))]
    public async Task EngineCreate_OfAStampThatCannotBeSealed_IsRefused(string which)
    {
        TheSourceActionUnder(OrdinaryMatter);
        var row = TheRow("normal");
        row = which switch
        {
            "rule key" => row with { Stamp = row.Stamp with { RuleKey = row.Stamp.RuleKey + " " } },
            "rule version" => row with { Stamp = row.Stamp with { RuleVersion = " 7" } },
            "release" => row with { Stamp = row.Stamp with { ReleaseId = row.Stamp.ReleaseId + "\t" } },
            "member key" => row with { MemberKey = "ssp " },
            "block id" => row with { BlockId = " block-1" },
            "closure group" => row with { ClosureGroup = "group-1 " },
            "type code" => row with { Columns = new Dictionary<string, object?>(row.Columns) { ["sprk_eventtypecode"] = "US.PAT.OA.RESPOND " } },
            "no UTF-8 form" => row with { MemberKey = "ssp\ud800x" },
            _ => throw new ArgumentOutOfRangeException(nameof(which)),
        };

        var result = await Creator(ReadsAs(EngineApp)).CreateAsync(EngineRoute, row, FixedCorrelation, CancellationToken.None);

        result.Outcome.Should().Be(EngineEventCreateOutcome.Refused);
        result.Code.Should().Be(EngineEventCreator.StampNotSealableCode);
        _creates.Should().BeEmpty();
    }

    [Theory(DisplayName = "405h: a create that names the seal itself is refused, on the engine route and off it; the creator alone writes it")]
    [InlineData("sprk_engineseal")]
    [InlineData("SPRK_EngineSeal")]
    public async Task ACreateNamingTheSeal_IsRefused(string key)
    {
        var columns = new Dictionary<string, object?> { ["sprk_eventname"] = "x", [key] = "v1:sha256:" + new string('0', 64) };
        await FluentActions.Awaiting(() => Creator(ReadsAs(EngineApp)).CreateAsync(EngineRoute, TheTask(columns), FixedCorrelation, CancellationToken.None))
            .Should().ThrowAsync<ArgumentException>();
        _creates.Should().BeEmpty();
    }
}
