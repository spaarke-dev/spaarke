using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using FluentAssertions;
using Microsoft.Xrm.Sdk;
using Spaarke.Dataverse;
using Spaarke.Dataverse.Invariants;
using Spaarke.Dataverse.Onboarding;
using Sprk.Onboarding.Job.Mapping;
using Sprk.Onboarding.Job.Registry;
using Sprk.Onboarding.Job.Stages.Validate;
using Xunit;
using static Sprk.Onboarding.Job.Tests.Stages.Validate.ParentScene;

namespace Sprk.Onboarding.Job.Tests.Stages.Validate;

/// <summary>Task 034 slice 10b: the pairs a person confirms, their file, and what a confirmation changes. All data is synthetic.</summary>
public class MatchConfirmationTests
{
    private const string Mail = "emailaddress1";
    private const string FirmName = "sprk_organizationname";
    private const string Firm = "sprk_assignedlawfirm1";
    private const string MatterName = "sprk_mattername";
    private const string EventName = "sprk_eventname";
    private const string Matter = "sprk_regardingmatter";
    private const string Level = "sprk_accesspermission";
    private const string Flag = "sprk_issecure";
    private const string Unconfirmed = "ONBOARDING_MATCH_UNCONFIRMED";
    private const int Standard = AccessPermissionLevels.Standard;
    private const int Limited = AccessPermissionLevels.Limited;
    private const int Restricted = AccessPermissionLevels.Restricted;

    private static JsonObject Section(ParentScene scene) => scene.Findings.Sections["dedupe"];

    private static string[] Codes(ParentScene scene) => [.. Section(scene)["codes"]!.AsArray().Select(code => (string)code!)];

    private static MatchPairsFile FileOf(ParentScene scene) => scene.PairsFile!.ToObjectFromJson<MatchPairsFile>()!;

    /// <summary>Why nobody can confirm the only pair, or null.</summary>
    private static string? BarOf(ParentScene scene) => (string?)Section(scene)["toConfirm"]!["entries"]!.AsArray().Should().ContainSingle().Which!["cannotBeConfirmed"];

    private static ColumnMetadata Choice(string name, bool isSecured = false) =>
        new(name, "Picklist", true, isSecured, null, OptionValues: [Standard, Limited, Restricted], IsValidForCreate: true);

    private static ColumnMetadata Lookup(string name, string target) => new(name, "Lookup", true, false, null, Targets: [target], IsValidForCreate: true);

    private static ColumnMetadata Flagged => new(Flag, "Boolean", true, false, null, IsValidForCreate: true);

    /// <summary>Two firms of one name with a record of it, and two matters that name them in the lookup that gives access.</summary>
    private static ParentScene Firms(bool hasRecord = true)
    {
        var scene = new ParentScene().Rule("clients", "by_name", SourceDuplicate.KeepFirst, ExistingDuplicate.Skip, FirmName)
            .With(Clients, Row("clients", "c1", (FirmName, "Lynx")), Row("clients", "c2", (FirmName, "Lynx")))
            .With(Matters, Row("matters", "m1", (Firm, "c1")), Row("matters", "m2", (Firm, "c2")));
        scene.Conferring[Matters] = [Firm];
        if (hasRecord)
        {
            scene.Existing.Add(Clients, null, columns: [(FirmName, "LYNX")]);
        }

        return scene;
    }

    /// <summary>Two matters of one name that differ in their level.</summary>
    private static ParentScene Levels(object? standing, object? dropped, object? isSecure = null)
    {
        var scene = new ParentScene().Rule("matters", "by_name", SourceDuplicate.KeepFirst, ExistingDuplicate.Flag, MatterName)
            .With(Matters, Row("matters", "m1", (MatterName, "Lynx"), (Level, standing)), Row("matters", "m2", (MatterName, "lynx"), (Level, dropped), (Flag, isSecure)));
        scene.Schema.Column(Matters, Choice(Level));
        scene.Schema.Column(Matters, Flagged);
        return scene;
    }

    /// <summary>Two events of one name under two matters, which are records unless the batch has a row for them.</summary>
    private static ParentScene Filed(params Dictionary<string, object?>[] matters) => Filed(matters, [], null);

    /// <summary>The same with other events in their place.</summary>
    private static ParentScene Filed(
        Dictionary<string, object?>[] matters, Dictionary<string, object?>[] events, TableDescriptorRegistry? tables = null)
    {
        var scene = (tables is null ? new ParentScene() : new ParentScene { Tables = tables })
            .Rule("events", "by_name", SourceDuplicate.KeepFirst, ExistingDuplicate.Flag, EventName);
        if (matters.Length > 0)
        {
            scene.With(Matters, matters);
        }

        scene.With(Events, events.Length > 0
            ? events : [Row("events", "e1", (EventName, "Lynx"), (Matter, "m1")), Row("events", "e2", (EventName, "Lynx"), (Matter, "m2"))]);
        scene.Schema.Column(Events, Lookup(Matter, Matters));
        scene.Schema.Column(Events, Lookup("sprk_regardingevent", Events));
        scene.Schema.Column(Events, Choice(Level));
        scene.Schema.Column(Matters, Choice(Level));
        scene.Schema.Column(Matters, Flagged);
        scene.Schema.Column(Matters, new ColumnMetadata(MatterName, "String", true, false, null, IsValidForCreate: true));
        scene.Pairs.Answer = question => new OwnerAnswerItem(question.Id, OwnerAnswersContract.OwnedState, AnswersRoutes.OwnTeam, null, []);
        return scene;
    }

    // ---- what a confirmation changes ----

    [Fact]
    public async Task ConfirmedPairs_NoLongerHoldTheBatchBack_AndAreListedAsConfirmed()
    {
        var scene = Firms();
        scene.Pairs.People.Confirmed = _ => true;

        await scene.CheckAsync();

        Codes(scene).Should().BeEmpty();
        scene.Lines.Should().NotContain(line => line.Contains(Unconfirmed, StringComparison.Ordinal));
        (Section(scene)["toConfirm"]!["total"]!.GetValue<long>(), Section(scene)["unconfirmed"]!["total"]!.GetValue<long>()).Should().Be((0, 0));
        Section(scene)["confirmed"]!["entries"]!.AsArray().Select(pair => (string)pair!["action"]!).Should().Equal("skip", "drop");
        Section(scene)["confirmedByTable"]!.ToJsonString().Should().Be("""{"sprk_organization":2}""");
        scene.Repointed.Should().Equal(["sprk_matter:sprk_assignedlawfirm1:c2:c1"], "a confirmation changes no decision about the rows");
    }

    [Theory]
    [InlineData(MatchPairs.KindRecord, 1)]
    [InlineData(MatchPairs.KindMoved, 2)]
    public async Task OnePairConfirmed_LeavesTheOtherToConfirm(string confirmed, int stillUnconfirmed)
    {
        var scene = Firms();
        scene.Pairs.People.Confirmed = pair => pair.Kinds.Contains(confirmed);

        await scene.CheckAsync();

        Codes(scene).Should().Equal(Unconfirmed);
        Section(scene)["unconfirmed"]!["total"]!.GetValue<long>().Should().Be(stillUnconfirmed, "the second matter takes both steps");
        (Section(scene)["toConfirm"]!["total"]!.GetValue<long>(), Section(scene)["confirmed"]!["total"]!.GetValue<long>()).Should().Be((1, 1));
    }

    [Fact]
    public async Task AnAnswerThatIsNotKnown_IsNoConfirmation()
    {
        var undecided = Firms();
        undecided.Pairs.People.Confirmed = _ => null;
        await undecided.CheckAsync();
        var older = Firms();
        older.Pairs.People.Failures.Enqueue(System.Net.HttpStatusCode.BadRequest); // a BFF that does not know the question refuses the call
        older.Pairs.People.Confirmed = _ => true;
        await older.CheckAsync();

        foreach (var scene in new[] { undecided, older })
        {
            Codes(scene).Should().Equal(Unconfirmed);
            Section(scene)["toConfirm"]!["total"]!.GetValue<long>().Should().Be(2);
        }
    }

    [Fact]
    public async Task AConfirmation_LeavesEveryOtherReasonStanding()
    {
        var scene = new ParentScene().Rule("clients", "by_name", SourceDuplicate.KeepFirst, ExistingDuplicate.Update, FirmName)
            .With(Clients, Row("clients", "c1", (FirmName, "Lynx"))).With(Matters, Row("matters", "m1", (Firm, "c1")));
        scene.Conferring[Matters] = [Firm];
        scene.Existing.Add(Clients, null, columns: [(FirmName, "Lynx")]);
        scene.Pairs.People.Confirmed = _ => true;

        await scene.CheckAsync();

        Codes(scene).Should().Equal(["ONBOARDING_RECORD_MATCHED"], "the load cannot write such an update yet");
    }

    // ---- the question and the file ----

    [Fact]
    public async Task TheQuestion_IsTheOneTheBffMakesOfTheFile_AndTheFileHoldsTheValuesOfTheRowsOnly()
    {
        var scene = await Firms().CheckAsync();

        var file = FileOf(scene);
        (file.BatchId, file.MapRunId, file.MappingVersion, file.MappingHash).Should().Be((MappedRowsFixture.Batch, MappedRowsFixture.MapRun, 3, MappedRowsFixture.Hash));
        file.Pairs.Should().HaveCount(2).And.OnlyContain(pair => MatchPairs.InvalidMember(pair) == null);
        var record = file.Pairs.Single(pair => pair.RecordId is not null);
        record.Columns.Should().ContainSingle().Which.Should().BeEquivalentTo(new { Column = FirmName, Type = "String", Row = "Lynx", Standing = (string?)null });
        (record.Row.SourceId, record.Row.Name, record.Row.IsSecure, record.Row.AccessRank).Should().Be(("c1", "Lynx", false, 0));
        var asked = scene.Pairs.People.Pairs.ToList();
        asked.Should().HaveCount(2);
        foreach (var pair in file.Pairs)
        {
            var values = pair.RecordId is null ? null : new Dictionary<string, string?> { [FirmName] = "LYNX" };
            asked.Should().ContainSingle(question => question.IsSameAs(MatchQuestion.Of(file, pair, values)));
        }

        scene.PairsFile!.ToString().Should().NotContain("LYNX", "the record's values are read as the person who looks");
        scene.Logs.Should().NotContain(line => line.Contains("lynx", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public async Task WithoutAPair_TheFileIsMadeWithoutOne_AndNobodyIsAsked()
    {
        var scene = await new ParentScene().With(Clients, Row("clients", "c1", (FirmName, "Lynx"))).CheckAsync();

        FileOf(scene).Pairs.Should().BeEmpty();
        scene.Pairs.People.Calls.Should().BeEmpty();
    }

    [Fact]
    public async Task MorePairsThanTheFileTakes_AreAllAskedAbout_AndTheConfirmedOnesStandLast()
    {
        var rows = Enumerable.Range(0, MatchPairs.MaxPairs + 5).ToList();
        var scene = new ParentScene { RowsPerPart = 5000 }.Rule("people", "by_mail", SourceDuplicate.KeepFirst, ExistingDuplicate.Flag, Mail)
            .With(People, [.. rows.SelectMany(row => new[] { Row("people", $"a{row}", (Mail, $"{row}@example.test")), Row("people", $"b{row}", (Mail, $"{row}@example.test")) })])
            .With(Matters, [.. rows.Select(row => Row("matters", $"m{row}", ("sprk_assignedattorney1", $"b{row}")))]);
        scene.Conferring[Matters] = ["sprk_assignedattorney1"];
        var asked = 0;
        scene.Pairs.People.Confirmed = _ => asked++ < 3;

        await scene.CheckAsync();

        scene.Pairs.People.Calls.Should().OnlyContain(call => call.Request.Entries.Count <= PersonAnswersContract.MaxEntries && call.Request.Entries.All(entry => entry.Match != null));
        scene.Pairs.People.Pairs.Should().HaveCount(rows.Count);
        Section(scene)["confirmed"]!["total"]!.GetValue<long>().Should().Be(3);
        var file = FileOf(scene);
        file.Pairs.Should().HaveCount(MatchPairs.MaxPairs);
        scene.PairsFile!.ToMemory().Length.Should().BeLessThanOrEqualTo(MatchPairs.MaxFileBytes);
        var listed = Section(scene)["confirmed"]!["entries"]!.AsArray().Select(pair => $"b{(pair!["row"]!.GetValue<long>() / 2) - 1}");
        file.Pairs.Select(pair => pair.Row.SourceId).Should().NotIntersectWith(listed, "what is still to confirm comes first");
    }

    [Fact]
    public async Task LongValues_KeepTheFileUnderItsLimit()
    {
        var text = new string('x', 200_000);
        var scene = new ParentScene { RowsPerPart = 5000 }.Rule("matters", "by_name", SourceDuplicate.KeepFirst, ExistingDuplicate.Flag, MatterName)
            .With(Matters, [.. Enumerable.Range(0, 30).SelectMany(row => new[] { (Id: $"a{row}", Level: (long)Standard), (Id: $"b{row}", Level: Limited) }
                .Select(side => Row("matters", side.Id, (MatterName, $"{row} {text}"), (Level, side.Level))))]);
        scene.Schema.Column(Matters, Choice(Level));
        scene.Pairs.People.Confirmed = _ => false;

        await scene.CheckAsync();

        scene.PairsFile!.ToMemory().Length.Should().BeLessThanOrEqualTo(MatchPairs.MaxFileBytes);
        FileOf(scene).Pairs.Count.Should().BeInRange(1, 29);
    }

    [Fact]
    public async Task AGuardedLookup_IsShownByTheKeyOfItsParent_NeverByTheParentsName()
    {
        var scene = Filed(Row("matters", "m1", (MatterName, "Zebra")), Row("matters", "m2", (MatterName, "Walrus")));

        await scene.CheckAsync();

        var pair = FileOf(scene).Pairs.Should().ContainSingle().Which;
        pair.Columns.Single(column => column.Column == Matter).Should().BeEquivalentTo(new { Type = "Lookup", Row = "m2", Standing = "m1" });
        scene.PairsFile!.ToString().Should().NotContain("Zebra").And.NotContain("Walrus");
    }

    [Fact]
    public async Task ALookupThatNamesItsParentByItsName_IsShownByTheIdOnly()
    {
        var scene = new ParentScene().Rule("hearings", "by_name", SourceDuplicate.KeepFirst, ExistingDuplicate.Flag, EventName)
            .With(Matters, Row("matters", "m1", (MatterName, "Zebra")))
            .With(Events, Row("hearings", "h1", (EventName, "Lynx"), (Matter, "Zebra")), Row("hearings", "h2", (EventName, "Lynx"), (Matter, "Walrus")));
        scene.Schema.Column(Events, Lookup(Matter, Matters));
        scene.Schema.Column(Matters, new ColumnMetadata(MatterName, "String", true, false, null, IsValidForCreate: true));
        scene.Pairs.Answer = question => new OwnerAnswerItem(question.Id, OwnerAnswersContract.OwnedState, AnswersRoutes.OwnTeam, null, []);
        var record = scene.Records.Add(Matters, null, columns: [(MatterName, "Walrus")]);
        scene.Existing.Answers(record);

        await scene.CheckAsync();

        FileOf(scene).Pairs.Should().ContainSingle().Which.Columns.Single(column => column.Column == Matter)
            .Should().BeEquivalentTo(new { Row = record.Id.ToString("D"), Standing = "m1" });
        scene.PairsFile!.ToString().Should().NotContain("Zebra").And.NotContain("Walrus");
    }

    // ---- who may confirm at all ----

    [Theory]
    [InlineData(null, (long)Limited, "moreRestricted")]
    [InlineData((long)Limited, (long)Restricted, "moreRestricted")]
    [InlineData((long)Restricted, (long)Limited, null)]
    [InlineData((long)Limited, null, null)]
    public async Task ARowThatIsMoreRestrictedThanTheOneThatStands_CannotBeConfirmed(object? standing, object? dropped, string? bar)
    {
        var scene = Levels(standing, dropped);
        scene.Pairs.People.Confirmed = _ => true;

        await scene.CheckAsync();

        scene.Pairs.People.Pairs.Count().Should().Be(bar is null ? 1 : 0, "about a pair that nobody can confirm no question is asked");
        Codes(scene).Should().Equal(bar is null ? [] : [Unconfirmed]);
        if (bar is not null)
        {
            BarOf(scene).Should().Be(bar);
        }

        FileOf(scene).Pairs.Should().ContainSingle("a pair that cannot be confirmed is shown too");
    }

    [Fact]
    public async Task ASecureRow_CannotBeConfirmed_AndItsValuesStandNowhere()
    {
        var scene = Levels((long)Restricted, (long)Limited, isSecure: true);
        scene.Pairs.People.Confirmed = _ => true;

        await scene.CheckAsync();

        (BarOf(scene), scene.Pairs.People.Calls.Count).Should().Be(("secureOrNotDecided", 0));
        var pair = FileOf(scene).Pairs.Single();
        (pair.Row.IsSecure, pair.Row.Name, pair.StandingRow!.Name).Should().Be((true, null, "Lynx"));
        pair.Columns.Should().OnlyContain(column => column.Row == null).And.Contain(column => column.Standing == "Lynx");
        scene.PairsFile!.ToString().Should().NotContain("lynx");
    }

    [Theory]
    [InlineData(OwnerAnswersContract.SecureState, "secureOrNotDecided")]
    [InlineData(OwnerAnswersContract.RefusedState, "secureOrNotDecided")]
    [InlineData(OwnerAnswersContract.OwnedState, null)]
    public async Task ARowUnderARecord_IsSecureUnlessTheRouteGivesItAnOwner(string state, string? bar)
    {
        var scene = Filed();
        var (one, other) = (scene.Records.Add(Matters, "m1"), scene.Records.Add(Matters, "m2"));
        scene.Existing.Answers(one, other);
        scene.Pairs.Answer = question => new OwnerAnswerItem(
            question.Id, question.Parents.Any(parent => parent.Id == other.Id) ? state : OwnerAnswersContract.OwnedState,
            state == OwnerAnswersContract.OwnedState || question.Parents.All(parent => parent.Id != other.Id) ? AnswersRoutes.OwnTeam : null,
            state == OwnerAnswersContract.RefusedState ? "sample.no_owner" : null, []);

        await scene.CheckAsync();

        BarOf(scene).Should().Be(bar);
        FileOf(scene).Pairs.Single().Columns.Should().OnlyContain(column => bar == null || column.Row == null);
    }

    [Fact]
    public async Task ARowUnderASecureRowOfTheBatch_CannotBeConfirmed()
    {
        var scene = Filed(Row("matters", "m1"), Row("matters", "m2", (Flag, true)));

        await scene.CheckAsync();

        BarOf(scene).Should().Be("secureOrNotDecided");
    }

    [Theory]
    [InlineData((long)Limited, (long)Restricted, null, "moreRestricted")]
    [InlineData((long)Restricted, (long)Limited, null, null)]
    [InlineData((long)Restricted, (long)Limited, (long)Limited, null)]
    [InlineData((long)Restricted, (long)Limited, (long)Standard, "accessNotKnown")]
    public async Task TheLevelOfAFiledRow_IsThatOfTheRowAboveIt(object? standing, object? dropped, object? own, string? bar)
    {
        var scene = new ParentScene().Rule("events", "by_name", SourceDuplicate.KeepFirst, ExistingDuplicate.Flag, EventName)
            .With(Matters, Row("matters", "m1", (Level, standing)), Row("matters", "m2", (Level, dropped)))
            .With(Events, Row("events", "e1", (EventName, "Lynx"), (Matter, "m1")), Row("events", "e2", (EventName, "Lynx"), (Matter, "m2"), (Level, own)));
        scene.Schema.Column(Events, Lookup(Matter, Matters));
        scene.Schema.Column(Events, Choice(Level));
        scene.Schema.Column(Matters, Choice(Level));

        await scene.CheckAsync();

        BarOf(scene).Should().Be(bar);
    }

    [Theory]
    [InlineData(Limited, Restricted, false, "moreRestricted")]
    [InlineData(Restricted, Limited, false, null)]
    [InlineData(Restricted, null, false, null)]
    [InlineData(Restricted, null, true, "accessNotKnown")]
    public async Task TheLevelOfAFiledRow_IsThatOfTheRecordAboveIt_AndABlankInAColumnThatIsNotProvenReadableIsNotKnown(
        int standing, int? dropped, bool isSecured, string? bar)
    {
        var scene = Filed();
        scene.Schema.Column(Matters, Choice(Level, isSecured));
        var one = scene.Records.Add(Matters, "m1", columns: [(Level, new OptionSetValue(standing))]);
        var other = dropped is { } level ? scene.Records.Add(Matters, "m2", columns: [(Level, new OptionSetValue(level))]) : scene.Records.Add(Matters, "m2");
        scene.Existing.Answers(one, other);

        await scene.CheckAsync();

        BarOf(scene).Should().Be(bar);
    }

    [Fact]
    public async Task ARecordWithAnotherLevel_IsTheOneThatStands()
    {
        async Task<string?> BarAsync(int row, int record)
        {
            var scene = new ParentScene().Rule("matters", "by_name", SourceDuplicate.Flag, ExistingDuplicate.Skip, MatterName)
                .With(Matters, Row("matters", "m1", (MatterName, "Lynx"), (Level, (long)row)))
                .With(Events, Row("events", "e1", (Matter, "m1")));
            scene.Schema.Column(Matters, Choice(Level));
            scene.Existing.Add(Matters, null, columns: [(MatterName, "Lynx"), (Level, new OptionSetValue(record))]);
            await scene.CheckAsync();
            return BarOf(scene);
        }

        (await BarAsync(Restricted, Limited)).Should().Be("moreRestricted");
        (await BarAsync(Limited, Restricted)).Should().BeNull();
    }

    /// <summary>The bar of the pair whose dropped row has the source id <paramref name="sourceId"/>, with its side in the file.</summary>
    private static (string? Bar, MatchPair Pair) PairOf(ParentScene scene, string sourceId)
    {
        var pair = FileOf(scene).Pairs.Single(pair => pair.Row.SourceId == sourceId);
        return (pair.Row.IsSecure is not false ? "secureOrNotDecided" : MatchPairs.BarOf(pair, null) switch
        {
            MatchPairBar.Secure => "secureOrNotDecided",
            MatchPairBar.MoreRestricted => "moreRestricted",
            MatchPairBar.AccessNotKnown => "accessNotKnown",
            MatchPairBar.None => null,
            var other => other.ToString(),
        }, pair);
    }

    [Theory]
    [InlineData(true, null, "secureOrNotDecided")]
    [InlineData(null, (long)Restricted, "accessNotKnown")]
    [InlineData(null, null, null)]
    public async Task ARowUnderADroppedRow_IsJudgedByWhatThatRowStandsUnder(object? isSecure, object? level, string? bar)
    {
        var scene = Filed(
            [Row("matters", "m1"), Row("matters", "m2", (Flag, isSecure), (Level, level))],
            [Row("events", "e1", (EventName, "Lynx"), (Matter, "m1")), Row("events", "e2", (EventName, "Lynx"), (Matter, "m2")),
                Row("events", "e3", (EventName, "Vole"), ("sprk_regardingevent", "e1")), Row("events", "e4", (EventName, "Vole"), ("sprk_regardingevent", "e2"))]);

        await scene.CheckAsync();

        var (found, pair) = PairOf(scene, "e4");
        found.Should().Be(bar, "what stands for the parent is its parent only when a person confirms that");
        pair.Row.Name.Should().Be(isSecure is null ? "Vole" : null);
        pair.Columns.Any(column => column.Row is not null).Should().Be(isSecure is null);
    }

    [Theory]
    [InlineData(true, null, "secureOrNotDecided")]
    [InlineData(null, (long)Restricted, "accessNotKnown")]
    [InlineData(null, null, null)]
    public async Task ARowUnderASkippedRow_IsJudgedByThatRowToo(object? isSecure, object? level, string? bar)
    {
        var scene = Filed(Row("matters", "m1"), Row("matters", "m2", (MatterName, "Zebra"), (Flag, isSecure), (Level, level)))
            .Rule("matters", "by_name", SourceDuplicate.Flag, ExistingDuplicate.Skip, MatterName);
        scene.Existing.Add(Matters, null, columns: [(MatterName, "Zebra")]);

        await scene.CheckAsync();

        PairOf(scene, "e2").Bar.Should().Be(bar);
    }

    [Theory]
    [InlineData("e1", "e1")]
    [InlineData("e2", "e2")]
    public async Task ARowWithARecordOfItsOwn_IsNotKnown(string recorded, string notKnown)
    {
        var scene = Filed(Row("matters", "m1"), Row("matters", "m2"));
        scene.Existing.Add(Events, recorded);

        await scene.CheckAsync();

        BarOf(scene).Should().Be("secureOrNotDecided", "the record may have become Secure since it was loaded");
        var pair = FileOf(scene).Pairs.Single();
        (pair.Row.SourceId == notKnown ? pair.Row : pair.StandingRow!).Should().BeEquivalentTo(new { SourceId = notKnown, IsSecure = (bool?)null, Name = (string?)null });
    }

    [Fact]
    public async Task ARowUnderARecordThatIsItselfFiled_HasALevelNobodyKnows()
    {
        var scene = Filed(
            [Row("matters", "m1")],
            [Row("events", "e1", (EventName, "Lynx"), (Matter, "m1")), Row("events", "e2", (EventName, "Lynx"), ("sprk_regardingevent", "e9"))]);
        scene.Existing.Answers(scene.Records.Add(Events, "e9"));

        await scene.CheckAsync();

        BarOf(scene).Should().Be("accessNotKnown", "what is above that event is not read");
    }

    [Theory]
    [InlineData(true, false, "secureOrNotDecided")]
    [InlineData(false, true, "secureOrNotDecided")]
    [InlineData(true, true, "accessNotKnown")]
    public async Task ARegardingPair_LeavesTheLevelNotKnown_AndHalfAPairAlsoWhetherItIsSecure(bool hasId, bool hasType, string bar)
    {
        var scene = Filed([], [Row("events", "e1", (EventName, "Lynx"), (Level, (long)Restricted)), Row("events", "e2", (EventName, "Lynx"),
            (RecordColumnSets.RegardingPairIdColumn, hasId ? Guid.NewGuid().ToString("D") : null),
            (RecordColumnSets.RegardingPairTypeColumn, hasType ? Guid.NewGuid().ToString("D") : null))],
            InvariantCheckTests.WithLookup(Events, RecordColumnSets.RegardingPairTypeColumn, "sprk_recordtype_ref", isReference: true));
        scene.Schema.Column(Events, new ColumnMetadata(RecordColumnSets.RegardingPairIdColumn, "String", true, false, 100, IsValidForCreate: true));
        scene.Schema.Column(Events, Lookup(RecordColumnSets.RegardingPairTypeColumn, "sprk_recordtype_ref"));

        await scene.CheckAsync();

        BarOf(scene).Should().Be(bar);
    }

    [Fact]
    public async Task AMessageThatNamesItsThread_IsNotKnownToBeUnsecured()
    {
        const string thread = "sprk_communicationthread";
        var scene = new ParentScene { Tables = InvariantCheckTests.WithLookup(Messages, thread, thread, isReference: true) }
            .Rule("messages", "by_name", SourceDuplicate.KeepFirst, ExistingDuplicate.Flag, "sprk_name")
            .With(Messages, Row("messages", "c1", ("sprk_name", "Lynx"), (Level, (long)Restricted)),
                Row("messages", "c2", ("sprk_name", "Lynx"), (thread, Guid.NewGuid().ToString("D"))));
        scene.Schema.Column(Messages, Choice(Level));
        scene.Schema.Column(Messages, Lookup(thread, thread));

        await scene.CheckAsync();

        BarOf(scene).Should().Be("secureOrNotDecided", "the owner question says nothing of the thread");
    }

    [Fact]
    public async Task AChainOfMoreRowsThanAreFollowed_IsNotKnown_AndIsNotReadToItsEnd()
    {
        var scene = new ParentScene { RowsPerPart = 5000 }.Rule("events", "by_name", SourceDuplicate.KeepFirst, ExistingDuplicate.Flag, EventName)
            .With(Events, [Row("events", "a", (EventName, "Lynx")), Row("events", "b", (EventName, "Lynx"), ("sprk_regardingevent", "c0")),
                .. Enumerable.Range(0, 300).Select(at => Row("events", $"c{at}", (EventName, $"Vole {at}"), ("sprk_regardingevent", at < 299 ? $"c{at + 1}" : null)))]);
        scene.Schema.Column(Events, Lookup("sprk_regardingevent", Events));

        await scene.CheckAsync();

        BarOf(scene).Should().Be("secureOrNotDecided");
        scene.PassesOver(Events).Should().BeLessThan(150);
    }

    [Fact]
    public async Task APairThatNeverFitsTheFile_CannotBeConfirmed_AndLeavesTheOthersTheirPlace()
    {
        var text = new string('\u00e9', 800_000); // six bytes each in the file
        var scene = Levels((long)Restricted, (long)Limited).With(Clients, Row("clients", "c1", (FirmName, "Firm")));
        scene.With(Events, Row("events", "e1", (EventName, text), (Level, (long)Restricted)), Row("events", "e2", (EventName, text), (Level, (long)Limited)))
            .Rule("events", "by_name", SourceDuplicate.KeepFirst, ExistingDuplicate.Flag, EventName);
        scene.Schema.Column(Events, Choice(Level));
        scene.Pairs.People.Confirmed = _ => false;

        await scene.CheckAsync();

        FileOf(scene).Pairs.Should().ContainSingle().Which.Table.Should().Be(Matters);
        Section(scene)["toConfirm"]!["entries"]!.AsArray().ToDictionary(pair => (string)pair!["table"]!, pair => (string?)pair!["cannotBeConfirmed"])
            .Should().Equal(new Dictionary<string, string?> { [Matters] = null, [Events] = "valuesNotKnown" });
    }

    [Theory]
    [InlineData(5000)]
    [InlineData(1)]
    public async Task RowsWithOneSourceId_AreInNoPair_AndLeaveTheOthersTheirs(int rowsPerPart)
    {
        var scene = Levels((long)Restricted, (long)Limited);
        scene.RowsPerPart = rowsPerPart;
        scene.With(Events, Row("events", "e1", (EventName, "Vole"), (Level, (long)Restricted)), Row("events", "e2", (EventName, "Vole"), (Level, (long)Limited)),
                Row("events", "e2", (EventName, "Vole"), (Level, (long)Limited)))
            .Rule("events", "by_name", SourceDuplicate.KeepFirst, ExistingDuplicate.Flag, EventName);
        scene.Schema.Column(Events, Choice(Level));
        scene.Pairs.People.Confirmed = _ => true;

        await scene.CheckAsync();

        // What the BFF asks of a file: every pair whole, and each id once.
        var file = FileOf(scene);
        file.Pairs.Should().OnlyContain(pair => MatchPairs.InvalidMember(pair) == null);
        file.Pairs.Select(pair => MatchPairs.IdOf(file.BatchId, file.MapRunId, pair)).Should().OnlyHaveUniqueItems();
        file.Pairs.Should().ContainSingle().Which.Table.Should().Be(Matters);
        Section(scene)["confirmedByTable"]!.ToJsonString().Should().Be("""{"sprk_matter":1}""");
        Section(scene)["toConfirm"]!["total"]!.GetValue<long>().Should().Be(0, "no rule is applied to a row whose source id another row has");
    }

    [Theory]
    [InlineData(0, "p2", "secureOrNotDecided")]
    [InlineData(2, "p2", "secureOrNotDecided")]
    [InlineData(0, "p1", "secureOrNotDecided")]
    [InlineData(2, "p1", "secureOrNotDecided")]
    [InlineData(1, "p1", null)]
    [InlineData(1, "p2", null)]
    public async Task ALookupThatGivesAccess_AndNamesNoParentThatCanBeShown_LeavesThePairUnconfirmed(int records, string naming, string? bar)
    {
        var scene = new ParentScene().Rule("patents", "by_name", SourceDuplicate.KeepFirst, ExistingDuplicate.Flag, MatterName)
            .With(Clients, Row("clients", "c1", (FirmName, "Zebra")))
            .With(Matters, [.. new[] { "p1", "p2" }.Select(id => Row("patents", id, (MatterName, "Lynx"), (Firm, id == naming ? "Walrus" : "Zebra")))]);
        scene.Conferring[Matters] = [Firm];
        scene.Schema.Column(Matters, Lookup(Firm, Clients));
        scene.Schema.Column(Clients, new ColumnMetadata(FirmName, "String", true, false, null, IsValidForCreate: true));
        for (var at = 0; at < records; at++)
        {
            scene.Records.Add(Clients, null, columns: [(FirmName, "Walrus")]);
        }

        scene.Pairs.People.Confirmed = _ => true;

        await scene.CheckAsync();

        Section(scene)["confirmed"]!["total"]!.GetValue<long>().Should().Be(bar is null ? 1 : 0);
        Section(scene)["toConfirm"]!["entries"]!.AsArray().Select(pair => (string?)pair!["cannotBeConfirmed"]).Should().Equal(bar is null ? [] : [bar]);
        scene.PairsFile!.ToString().Should().NotContain("Walrus").And.NotContain("Zebra");
    }

    [Theory]
    [InlineData("p1")]
    [InlineData("p2")]
    public async Task ALookupThatNamesARowWithoutASourceId_CannotBeShown_AndLeavesThePairUnconfirmed(string naming)
    {
        var scene = new ParentScene().Rule("patents", "by_name", SourceDuplicate.KeepFirst, ExistingDuplicate.Flag, MatterName)
            .With(Clients, Row("clients", "c1", (FirmName, "Zebra")), Row("clients", null, (FirmName, "Walrus")))
            .With(Matters, [.. new[] { "p1", "p2" }.Select(id => Row("patents", id, (MatterName, "Lynx"), (Firm, id == naming ? "Walrus" : "Zebra")))]);
        scene.Conferring[Matters] = [Firm];
        scene.Schema.Column(Matters, Lookup(Firm, Clients));
        scene.Schema.Column(Clients, new ColumnMetadata(FirmName, "String", true, false, null, IsValidForCreate: true));
        scene.Pairs.People.Confirmed = _ => true;

        await scene.CheckAsync();

        BarOf(scene).Should().Be("valuesNotKnown");
        FileOf(scene).Pairs.Should().BeEmpty("a person would see a blank where the row states a parent");
        scene.PairsFile!.ToString().Should().NotContain("Walrus").And.NotContain("Zebra");
    }

    [Fact]
    public async Task MorePairsThanMayBeAskedAbout_AreLeftUnconfirmed_AndTheReportSaysSo()
    {
        var scene = new ParentScene { RowsPerPart = 5000 }.Rule("matters", "by_name", SourceDuplicate.KeepFirst, ExistingDuplicate.Flag, MatterName)
            .With(Matters, [.. Enumerable.Range(0, PersonAnswersContract.MaxEntries + 3).SelectMany(at => new[]
                { Row("matters", $"a{at}", (MatterName, $"{at}"), (Level, (long)Restricted)), Row("matters", $"b{at}", (MatterName, $"{at}"), (Level, (long)Limited)) })]);
        scene.Schema.Column(Matters, Choice(Level));
        scene.Options.MaxAnswerCalls = 1;
        scene.Pairs.People.Confirmed = _ => true;

        await scene.CheckAsync();

        scene.Pairs.People.Calls.Should().ContainSingle();
        Codes(scene).Should().Equal(Unconfirmed);
        Section(scene)["confirmed"]!["total"]!.GetValue<long>().Should().Be(PersonAnswersContract.MaxEntries);
        Section(scene)["toConfirm"]!["entries"]!.AsArray().Select(pair => (string?)pair!["cannotBeConfirmed"]).Should().Equal("tooManyPairs", "tooManyPairs", "tooManyPairs");
    }

    [Fact]
    public async Task ALookupThatNamesADroppedRow_IsShownByThatRow_SoThatThePairShowsWhatDiffers()
    {
        var scene = new ParentScene().Rule("hearings", "by_name", SourceDuplicate.KeepFirst, ExistingDuplicate.Flag, EventName)
            .Rule("matters", "by_number", SourceDuplicate.KeepFirst, ExistingDuplicate.Flag, "sprk_matternumber")
            .With(Matters, Row("matters", "m1", (MatterName, "Zebra"), ("sprk_matternumber", "7")), Row("matters", "m2", (MatterName, "Walrus"), ("sprk_matternumber", "7")))
            .With(Events, Row("hearings", "h1", (EventName, "Lynx"), (Matter, "Zebra")), Row("hearings", "h2", (EventName, "Lynx"), (Matter, "Walrus")));
        scene.Schema.Column(Events, Lookup(Matter, Matters));
        scene.Schema.Column(Matters, new ColumnMetadata(MatterName, "String", true, false, null, IsValidForCreate: true));

        await scene.CheckAsync();

        PairOf(scene, "h2").Pair.Columns.Single(column => column.Column == Matter).Should().BeEquivalentTo(new { Row = "m2", Standing = "m1" });
    }

    /// <summary>Two events of one name under matters named by name. The standing one's "Zebra" is the name of <paramref name="s"/>, which is left
    /// out, and of the matter that is its parent: a row, or a record when <paramref name="hasRow"/> is false.</summary>
    private static ParentScene NamedByName(Dictionary<string, object?> s, bool isSkipped, bool hasRow)
    {
        Dictionary<string, object?>[] matters = [s, Row("matters", "t", (MatterName, hasRow ? "Zebra" : "Ibis"), ("sprk_matternumber", isSkipped ? "8" : "7")),
            Row("matters", "w", (MatterName, "Walrus"), (Level, (long)Limited))];
        var scene = new ParentScene().Rule("hearings", "by_name", SourceDuplicate.KeepFirst, ExistingDuplicate.Flag, EventName)
            .Rule("matters", "by_number", SourceDuplicate.KeepLast, isSkipped ? ExistingDuplicate.Skip : ExistingDuplicate.Flag, "sprk_matternumber")
            .With(Matters, matters)
            .With(Events, Row("hearings", "h1", (EventName, "Lynx"), (Matter, "Zebra")), Row("hearings", "h2", (EventName, "Lynx"), (Matter, "Walrus")));
        scene.Schema.Column(Events, Lookup(Matter, Matters));
        scene.Schema.Column(Events, Choice(Level));
        scene.Schema.Column(Matters, Choice(Level));
        scene.Schema.Column(Matters, new ColumnMetadata(MatterName, "String", true, false, null, IsValidForCreate: true));
        scene.Pairs.Answer = question => new OwnerAnswerItem(question.Id, OwnerAnswersContract.OwnedState, AnswersRoutes.OwnTeam, null, []);
        if (isSkipped)
        {
            scene.Records.Answers(scene.Existing.Add(Matters, null, columns: [("sprk_matternumber", "7"), (MatterName, "Heron")]));
        }

        return scene;
    }

    [Theory]
    [InlineData(false, true)]
    [InlineData(true, true)]
    [InlineData(false, false)]
    [InlineData(true, false)]
    public async Task ARowThatIsLeftOut_NeverRaisesTheLevelOfTheOneThatStands_AndIsNotShownAsItsParent(bool isSkipped, bool hasRow)
    {
        async Task<(string? Bar, MatchPair Pair, Guid Record)> PairAsync(object? level)
        {
            var scene = NamedByName(Row("matters", "s", (MatterName, "Zebra"), ("sprk_matternumber", "7"), (Level, level)), isSkipped, hasRow);
            var record = hasRow ? null : scene.Records.Add(Matters, null, columns: [(MatterName, "Zebra")]);
            if (record is not null)
            {
                scene.Existing.Answers(record);
            }

            await scene.CheckAsync();
            var (bar, pair) = PairOf(scene, "h2");
            return (bar, pair, record?.Id ?? Guid.Empty);
        }

        var (bar, pair, record) = await PairAsync((long)Restricted);

        bar.Should().Be("accessNotKnown", "the parent of the row that stands is not the one that is left out");
        pair.StandingRow!.AccessRank.Should().BeNull();
        pair.Columns.Single(column => column.Column == Matter).Standing.Should().Be(hasRow ? "t" : record.ToString("D"));
        (await PairAsync(null)).Bar.Should().Be("moreRestricted", "the level is then that of the parent");
    }

    [Fact]
    public async Task ARowWhoseParentTheBatchUpdates_CannotBeConfirmed()
    {
        var scene = Filed(Row("matters", "m1"), Row("matters", "m2"));
        var held = scene.Existing.Add(Matters, "m2", columns: [("sprk_importbatch", new EntityReference("sprk_importbatch", MappedRowsFixture.Batch))]);
        scene.Records.Answers(held);

        await scene.CheckAsync();

        BarOf(scene).Should().Be("secureOrNotDecided", "neither the record nor the row says what stands there after the load");
    }

    [Fact]
    public async Task ARowUnderRowsThatStandUnderEachOther_CannotBeConfirmed()
    {
        var scene = new ParentScene().Rule("events", "by_name", SourceDuplicate.KeepFirst, ExistingDuplicate.Flag, EventName)
            .With(Events, Row("events", "e1", (EventName, "Lynx")), Row("events", "e2", (EventName, "Lynx"), ("sprk_regardingevent", "e3")),
                Row("events", "e3", (EventName, "Vole"), ("sprk_regardingevent", "e4")), Row("events", "e4", (EventName, "Ibis"), ("sprk_regardingevent", "e3")));
        scene.Schema.Column(Events, Lookup("sprk_regardingevent", Events));

        await scene.CheckAsync();

        Section(scene)["toConfirm"]!["entries"]!.AsArray().Should().NotBeEmpty().And.OnlyContain(pair => (string?)pair!["cannotBeConfirmed"] != null);
    }

    [Fact]
    public async Task ARowWhoseParentNobodyKnows_CannotBeConfirmed()
    {
        var scene = Filed(Row("matters", "m1"));

        await scene.CheckAsync();

        BarOf(scene).Should().Be("secureOrNotDecided", "the matter of the dropped row is missing");
    }
}
