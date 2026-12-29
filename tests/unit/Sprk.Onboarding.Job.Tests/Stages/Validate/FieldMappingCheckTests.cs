using System.Text.Json.Nodes;
using FluentAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Xrm.Sdk;
using Spaarke.Dataverse;
using Spaarke.Dataverse.FieldMapping;
using Spaarke.Dataverse.Invariants;
using Sprk.Onboarding.Job.Mapping.Users;
using Sprk.Onboarding.Job.Registry;
using Sprk.Onboarding.Job.Stages;
using Sprk.Onboarding.Job.Stages.Rows;
using Sprk.Onboarding.Job.Stages.Validate;
using Sprk.Onboarding.Job.Stages.Validate.Checks;
using Sprk.Onboarding.Job.Tests.Staging;
using Xunit;
using static Spaarke.Dataverse.FieldMapping.CreateTimeFieldMapping;
using static Sprk.Onboarding.Job.Tests.Stages.Validate.InvariantCheckTests;
using static Sprk.Onboarding.Job.Tests.Stages.Validate.ParentScene;

namespace Sprk.Onboarding.Job.Tests.Stages.Validate;

/// <summary>The section <c>fieldMapping</c>: what the rows get from their filing parents, the rules that cannot work, and what blocks. All data is
/// synthetic.</summary>
public class FieldMappingCheckTests
{
    private const string Attorney = "sprk_assignedattorney1";
    private const string AccessPermission = "sprk_accesspermission";
    private const string SecretColumn = "sprk_samplesecret";
    private const string StageColumn = "sprk_samplestage";

    private static readonly Guid Ann = Guid.Parse("03480000-0000-4000-8000-0000000000f1");

    /// <summary>Values and names of records and rules; none may leave the job.</summary>
    private static readonly string[] Planted = ["Zebra", "Otter", "Gecko", "Ibis"];

    /// <summary>A matter in Dataverse, "900", from which the rules of a profile copy.</summary>
    private sealed class Mapped : IDisposable
    {
        public Mapped(string target = Events)
        {
            World = new World();
            foreach (var column in new[] { "ownerid", SecretColumn, StageColumn })
            {
                World.Rules.Dataverse.Column(Matters, new ColumnMetadata(column, column == "ownerid" ? "Owner" : column == StageColumn ? "Picklist" : "String", true, column == SecretColumn, null));
            }

            Matter = Has("900");
            Profile = World.Rules.Profile(Matters, target);
        }

        public World World { get; }

        public Entity Matter { get; }

        public Guid Profile { get; }

        public JsonObject Section => World.Scene.Findings.Sections["fieldMapping"];

        public string[] Codes => [.. Section["codes"]!.AsArray().Select(code => code!.GetValue<string>())];

        public bool Blocks => World.Scene.Blocking.Contains("fieldMapping");

        public string? Hash => Section["rulesHash"]?.GetValue<string>();

        public Entity Has(string sourceId, bool isSecure = false)
        {
            var id = World.Has(Matters, sourceId, isSecure);
            var matter = World.Rules.Records.Single(record => record.Id == id);
            matter["ownerid"] = new EntityReference("team", AnswersRoutes.OwnTeam);
            matter["sprk_mattername"] = "Zebra-Title";
            matter["sprk_matterdescription"] = null;
            matter[SecretColumn] = "Otter-Secret";
            matter[Attorney] = new EntityReference(People, Ann) { Name = "Ibis-Person" };
            return matter;
        }

        public Guid Rule(string target, string? source = null, int type = FieldTypeText, int mapping = MappingTypeCopy, string? value = null, string? expression = null, int order = 1) =>
            World.Rules.MappingRule(Profile, target, source, type, mapping, value, expression, order);

        public async Task<Mapped> CheckAsync()
        {
            await World.CheckAsync();
            NothingLeaves();
            return this;
        }

        /// <summary>The lines of a list as "member=value,...", without those that are null.</summary>
        public string[] Lines(JsonNode? list) =>
            [.. list!.AsArray().Select(line => string.Join(",", line!.AsObject().Where(member => member.Value is not null).Select(member => $"{member.Key}={member.Value}")))];

        public string[] Of(string table, string list) => Lines(Section["tables"]![table]![list]);

        public int Count(string table, string member) => int.Parse(Section["tables"]![table]![member]!.ToJsonString(), System.Globalization.CultureInfo.InvariantCulture);

        /// <summary>The kinds that are said of a rule.</summary>
        public string[] Kinds(Guid rule) =>
            [.. Section["rules"]!.AsArray().Where(line => line!["rule"]!.GetValue<string>() == rule.ToString("D")).Select(line => line!["code"]!.GetValue<string>())];

        /// <summary>No value and no record id stands in the section, in the list of rows or in a log line; ids of profiles and rules may.</summary>
        private void NothingLeaves()
        {
            List<string> hidden = [.. Planted, .. World.Rules.Records
                .Where(record => record.LogicalName is not (RuleWorld.Profiles or RuleWorld.MappingRules)).Select(record => record.Id.ToString("D")), Ann.ToString("D")];
            foreach (var text in World.Scene.Logs.Concat(World.Scene.Lines).Append(Section.ToJsonString()))
            {
                hidden.Should().NotContain(value => text.Contains(value, StringComparison.OrdinalIgnoreCase), text);
            }
        }

        public void Dispose() => World.Dispose();
    }

    private static Dictionary<string, object?> Under(string id, params (string Column, object? Value)[] values) => Event(id, [("sprk_regardingmatter", "900"), .. values]);

    // ── Counts ────────────────────────────────────────────────────────────────────────────────────────────────────────

    [Fact]
    public async Task EveryJudgedRow_IsCountedOnce_ByWhatItsMappingCameTo()
    {
        using var mapped = new Mapped();
        mapped.Rule("sprk_description", "sprk_mattername");
        mapped.World.Has(Projects, "800");
        mapped.World.Scene.With(Matters, Matter("1")).With(Events,
            Under("1"), Under("2", ("sprk_description", "Theirs")), Under("3"),
            Event("4", ("$creatorid", Ann.ToString("D"))),
            Event("5", ("sprk_regardingproject", "800")),
            Event("6", ("sprk_regardingmatter", "1")), Event("7", ("sprk_regardingmatter", "1")));

        await mapped.CheckAsync();

        mapped.Of(Events, "rows").Should().Equal(
            "state=applied,rows=3", $"state=nothing,reason={LoadedMappingReason.NoParent},rows=1", $"state=nothing,reason={LoadedMappingReason.NoRules},rows=1");
        (mapped.Count(Events, "judged"), mapped.Count(Events, "waitsForParent"), mapped.Count(Events, "notReached")).Should().Be((7, 2, 0));
        mapped.Of(Events, "targets").Should().Equal("column=sprk_description,state=alreadyPresent,rows=1", "column=sprk_description,state=filled,rows=2");
        mapped.Section["tables"]!.AsObject().Select(table => table.Key).Should().Equal(Events);
        mapped.Section["countsRejectedRows"]!.GetValue<bool>().Should().BeTrue();
        (mapped.Blocks, mapped.Codes.Length).Should().Be((false, 0));
    }

    [Fact]
    public async Task WhatIsCopied_IsCountedByColumnAndRule_PeopleAndSecuredColumnsApart()
    {
        using var mapped = new Mapped();
        var secret = mapped.Rule("sprk_description", SecretColumn);
        mapped.Rule(Attorney, Attorney, FieldTypeLookup);
        mapped.Rule("sprk_eventname", "sprk_matterdescription");
        mapped.World.Rules.Records.Add(new Entity("role", Guid.NewGuid()));
        mapped.World.Scene.With(Events, Under("1"), Under("2"), Under("3", (Attorney, "none")));
        mapped.World.Scene.RejectedBySchema.Add((Events, 1, 1));

        await mapped.CheckAsync();

        mapped.Of(Events, "securedCopies").Should().Equal($"rule={secret:D},sourceColumn={SecretColumn},column=sprk_description,rows=2");
        mapped.Of(Events, "peopleAndFirms").Should().Equal($"column={Attorney},table={People},rows=2");
        mapped.Of(Events, "targets").Should().Contain($"column={Attorney},state=filled,rows=2");
        mapped.Count(Events, "judged").Should().Be(2, "the schema check rejected the third");
    }

    [Fact]
    public async Task WithoutSecuredColumnsAndPeople_ThereAreNone()
    {
        using var mapped = new Mapped();
        mapped.Rule("sprk_description", "sprk_mattername");
        mapped.World.Scene.With(Events, Under("1"));

        await mapped.CheckAsync();

        foreach (var list in new[] { "securedCopies", "peopleAndFirms", "refused", "warnings" })
        {
            mapped.Of(Events, list).Should().BeEmpty(list);
        }
    }

    /// <summary>A choice is written as text and its label was not there: the rows are one line, by the column of the source.</summary>
    [Fact]
    public async Task RowsRefusedForAMissingLabel_AreCountedByTheColumnOfTheSource()
    {
        using var mapped = new Mapped();
        mapped.Rule("sprk_description", StageColumn);
        mapped.Matter[StageColumn] = new OptionSetValue(3);
        mapped.World.Scene.With(Events, Under("1"), Under("2"));

        await mapped.CheckAsync();

        const string code = FieldMappingFromFilingParentCheck.UndecidedCode;
        mapped.Of(Events, "refused").Should().Equal($"code={code},sourceColumn={StageColumn},rows=2");
        mapped.Of(Events, "rows").Should().Equal("state=undecided,rows=2");
        mapped.World.Scene.Rejected.Should().Equal("sprk_event:1", "sprk_event:2");
        mapped.Blocks.Should().BeFalse("a refused row is left out of the load");
    }

    [Fact]
    public async Task TheEnginesWarnings_AreCountedByRule()
    {
        using var mapped = new Mapped();
        var blank = mapped.Rule("sprk_description", mapping: MappingTypeTemplate, expression: "Case {sprk_matterdescription}");
        var noTarget = mapped.Rule(" ", "sprk_mattername");
        mapped.World.Scene.With(Events, Under("1"), Under("2"));

        await mapped.CheckAsync();

        mapped.Of(Events, "warnings").Should().BeEquivalentTo(
            $"rule={blank:D},code={MappingRuleWarningCode.BlankPart},rows=2", $"rule={noTarget:D},code={MappingRuleWarningCode.NoTarget},rows=2");
    }

    /// <summary>The number of a matter is refused before anything is mapped, and a matter is not mapped at all.</summary>
    [Fact]
    public async Task ARowThatAnEarlierRuleRefuses_CountsAsNotReached_OnlyWhenItsMappingWasNot()
    {
        using var mapped = new Mapped();
        mapped.Rule("sprk_description", "sprk_mattername");
        mapped.World.Scene.With(Events, Under("1", ("sprk_containerid", "x")));

        await mapped.CheckAsync();

        mapped.World.Scene.Rejected.Should().Equal("sprk_event:1");
        (mapped.Count(Events, "judged"), mapped.Count(Events, "notReached")).Should().Be((1, 0), "a check refuses after the mapping");
        mapped.Of(Events, "targets").Should().Equal("column=sprk_description,state=filled,rows=1");

        var judged = new JudgedFieldMapping([]);
        judged.Add(Events, waits: false, fill: null);
        judged.Add(Matters, waits: false, fill: null);
        var tables = FieldMappingCheck.ResultOf(judged).Content["tables"]!.AsObject();
        tables.Select(table => table.Key).Should().Equal(Events);
        tables[Events]!["notReached"]!.ToJsonString().Should().Be("1");
    }

    // ── Rules that will not do what they say ──────────────────────────────────────────────────────────────────────────

    [Fact]
    public async Task ARuleThatCannotWork_IsNamedByItsKind_AndASoundOneIsNot()
    {
        using var mapped = new Mapped();
        var access = mapped.Rule("sprk_description", mapping: MappingTypeConcat, expression: "{sprk_mattername} {sprk_issecure}");
        var concat = mapped.Rule("sprk_eventname", mapping: MappingTypeConcat, expression: "{sprk_mattername} {sprk_matternumber}");
        var none = mapped.Rule("sprk_legacytypelabel", " ");
        var missing = mapped.Rule("sprk_meetinglink", "sprk_nosuchcolumn");
        var never = mapped.Rule("sprk_regardingproject", "sprk_mattername", FieldTypeLookup);
        var absent = mapped.Rule("sprk_nosuchtarget", "sprk_mattername");
        var one = mapped.Rule("sprk_meetingtype", "sprk_mattername", order: 4);
        var two = mapped.Rule("sprk_meetingtype", "sprk_matternumber", order: 4);
        var sound = mapped.Rule("sprk_eventtypecode", "sprk_mattername", order: 1);
        var later = mapped.Rule("sprk_eventtypecode", "sprk_matternumber", order: 2);
        var fixedText = mapped.Rule("sprk_priority", mapping: MappingTypeDefault, value: "Sample");
        mapped.World.Scene.With(Events, Under("1"));

        await mapped.CheckAsync();

        mapped.Kinds(access).Should().Equal(FieldMappingCheck.ReadsAccessColumn);
        mapped.Kinds(none).Should().Equal(FieldMappingCheck.NoSourceColumn);
        mapped.Kinds(missing).Should().Equal(FieldMappingCheck.SourceColumnMissing);
        mapped.Kinds(never).Should().Equal(FieldMappingCheck.NeverFilled);
        mapped.Kinds(absent).Should().Equal(FieldMappingCheck.NeverFilled);
        mapped.Kinds(one).Should().Equal(FieldMappingCheck.SameOrder);
        mapped.Kinds(two).Should().Equal(FieldMappingCheck.SameOrder);
        foreach (var rule in new[] { concat, sound, later, fixedText })
        {
            mapped.Kinds(rule).Should().BeEmpty();
        }

        mapped.Lines(mapped.Section["rules"]).Should().Contain(
        [
            $"table={Events},source={Matters},rule={access:D},code={FieldMappingCheck.ReadsAccessColumn},column=sprk_description,sourceColumn=sprk_issecure",
            $"table={Events},source={Matters},rule={never:D},code={FieldMappingCheck.NeverFilled},column=sprk_regardingproject,reason={LoadedMappingReason.DecidesFiling}",
        ]);
        mapped.Blocks.Should().BeFalse("such a rule is for the approver to see");
    }

    /// <summary>A rule may name a column that is none; it cannot forge a line of the report.</summary>
    [Fact]
    public async Task AColumnNameOfARule_IsShownInPlainCharacters()
    {
        using var mapped = new Mapped();
        mapped.Rule("sprk_description", "sprk_a\nb");
        mapped.World.Scene.With(Events, Under("1"));

        await mapped.CheckAsync();

        mapped.Lines(mapped.Section["rules"]).Should().ContainSingle().Which.Should().EndWith("sourceColumn=sprk_a\\u000Ab");
    }

    // ── What blocks ───────────────────────────────────────────────────────────────────────────────────────────────────

    [Fact]
    public async Task WithoutAProfile_NothingBlocks_AndTheReportSaysSo()
    {
        using var world = new World();
        world.Scene.With(Events, Event("1", ("$creatorid", Ann.ToString("D"))));

        await world.CheckAsync();

        var section = world.Scene.Findings.Sections["fieldMapping"];
        world.Scene.Blocking.Should().NotContain("fieldMapping");
        section["pairs"]!.AsArray().Should().NotBeEmpty().And.OnlyContain(pair => pair!["state"]!.GetValue<string>() == "noProfile" && pair["profile"] == null && pair["activeRules"] == null);
        section["rulesHash"]!.GetValue<string>().Should().MatchRegex("^[0-9a-f]{64}$");
        (section["codes"]!.AsArray().Count, section["rules"]!.AsArray().Count).Should().Be((0, 0));
    }

    /// <summary>Also when no row of the batch uses the pair.</summary>
    [Fact]
    public async Task TwoActiveProfiles_Block_AndAnInactiveSecondDoesNot()
    {
        using var two = new Mapped();
        two.World.Rules.Profile(Matters, Events);
        two.World.Scene.With(Events, Event("1", ("$creatorid", Ann.ToString("D"))));
        await two.CheckAsync();

        (two.Blocks, two.Hash).Should().Be((true, null));
        two.Codes.Should().Equal(StageCodes.FieldMappingProfilesNotUnique);
        two.Lines(two.Section["blocks"]).Should().Equal($"code={StageCodes.FieldMappingProfilesNotUnique},table={Events},source={Matters}");
        two.Lines(two.Section["pairs"]).Should().Contain($"table={Events},source={Matters},state=severalProfiles");

        using var one = new Mapped();
        one.Rule("sprk_description", "sprk_mattername");
        var second = one.World.Rules.Profile(Matters, Events);
        one.World.Rules.Records.Single(record => record.Id == second)["statecode"] = new OptionSetValue(1);
        one.World.Scene.With(Events, Under("1"));
        await one.CheckAsync();

        (one.Blocks, one.Hash is null, one.Codes.Length).Should().Be((false, false, 0));
        one.Lines(one.Section["pairs"]).Should().Contain($"table={Events},source={Matters},state=found,profile={one.Profile:D},activeRules=1");
    }

    [Theory]
    [InlineData(Messages, MappingTypeDefault, null, "100000000", null)]
    [InlineData(Documents, MappingTypeDefault, null, "100000000", null)]
    [InlineData(Documents, MappingTypeCopy, "sprk_mattername", null, null)]
    [InlineData(Documents, MappingTypeCopy, null, null, null)]
    [InlineData(Messages, MappingTypeTemplate, null, null, "{sprk_accesspermission}")]
    [InlineData(Messages, 9, "sprk_accesspermission", null, null)]
    public async Task ARuleThatSetsAnAccessPermissionItself_Blocks(string target, int mapping, string? source, string? value, string? expression)
    {
        using var mapped = new Mapped(target);
        var rule = mapped.Rule(AccessPermission, source, FieldTypeOptionSet, mapping, value, expression);
        mapped.World.Scene.With(target, target == Messages ? Message("1", ("sprk_regardingmatter", "900")) : Document("1", ("sprk_matter", "900")));

        await mapped.CheckAsync();

        mapped.Blocks.Should().BeTrue();
        mapped.Codes.Should().Equal(StageCodes.FieldMappingSetsAccess);
        mapped.Lines(mapped.Section["blocks"]).Should().Equal($"code={StageCodes.FieldMappingSetsAccess},table={target},source={Matters},rule={rule:D}");
        mapped.Kinds(rule).Should().NotContain(FieldMappingCheck.Inherited);
        mapped.Hash.Should().NotBeNull("the rules are known");
    }

    [Theory]
    [InlineData(Messages)]
    [InlineData(Documents)]
    public async Task ARuleThatCopiesTheParentsOwnAccessPermission_IsReportedAsInherited_AndDoesNotBlock(string target)
    {
        using var mapped = new Mapped(target);
        var rule = mapped.Rule(" SPRK_AccessPermission", "sprk_AccessPermission ", FieldTypeOptionSet);
        var off = mapped.World.Rules.MappingRule(mapped.Profile, AccessPermission, type: FieldTypeOptionSet, mapping: MappingTypeDefault, value: "1", isActive: false);
        mapped.World.Scene.With(target, target == Messages ? Message("1", ("sprk_regardingmatter", "900")) : Document("1", ("sprk_matter", "900")));

        await mapped.CheckAsync();

        (mapped.Blocks, mapped.Codes.Length).Should().Be((false, 0));
        mapped.Kinds(rule).Should().Equal(FieldMappingCheck.Inherited);
        mapped.Kinds(off).Should().BeEmpty("the rule is not active");
    }

    /// <summary>A filing parent whose table has no Access Permission has none to pass on, so the rule is not the inherited one.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void ARuleThatCopiesAnAccessPermissionTheParentsTableDoesNotHave_Blocks(bool hasColumn)
    {
        var target = new Dictionary<string, ColumnMetadata> { [AccessPermission] = new(AccessPermission, "Picklist", true, true, null) };
        var rule = new FieldMappingRuleEntity { Id = Guid.NewGuid(), Name = "Sample", SourceField = AccessPermission, TargetField = AccessPermission, MappingType = MappingTypeCopy, IsActive = true };
        var plan = MappingPlan.Found("sprk_servicerequest", [rule], hasColumn ? target : new() { ["sprk_name"] = new("sprk_name", "String", true, false, 100) }, target, [], Guid.NewGuid());

        var result = FieldMappingCheck.ResultOf(new JudgedFieldMapping([new FieldMappingPair(Documents, "sprk_servicerequest", plan)]));

        result.Blocks.Should().Be(!hasColumn);
        result.Content["codes"]!.ToJsonString().Should().Be(hasColumn ? "[]" : $"""["{StageCodes.FieldMappingSetsAccess}"]""");
    }

    /// <summary>An event is not one of the two tables: the load leaves the column alone, and the rule is named for that.</summary>
    [Fact]
    public async Task ARuleOnTheAccessPermissionOfAnEvent_IsNamedAsNeverFilled_AndATableWithoutSuchARuleIsClean()
    {
        using var mapped = new Mapped();
        var rule = mapped.Rule(AccessPermission, null, FieldTypeOptionSet, MappingTypeDefault, "1");
        mapped.World.Scene.With(Events, Under("1")).With(Documents, Document("1", ("sprk_matter", "900")));

        await mapped.CheckAsync();

        mapped.Blocks.Should().BeFalse();
        mapped.Kinds(rule).Should().Equal(FieldMappingCheck.NeverFilled);
        mapped.Section["rules"]!.AsArray().Should().OnlyContain(line => line!["table"]!.GetValue<string>() == Events);
    }

    [Theory]
    [InlineData(RuleWorld.Profiles, false)]
    [InlineData(RuleWorld.Profiles, true)]
    [InlineData(RuleWorld.MappingRules, false)]
    [InlineData(RuleWorld.MappingRules, true)]
    public async Task RulesThatWereNotReadWhole_Block_AndNeverReadAsNoRules(string table, bool isPartial)
    {
        using var mapped = new Mapped();
        mapped.Rule("sprk_description", "sprk_mattername");
        (isPartial ? mapped.World.Rules.Partial : mapped.World.Rules.Faults).Add(table);
        mapped.World.Scene.With(Events, Under("1"));

        await mapped.CheckAsync();

        (mapped.Blocks, mapped.Hash).Should().Be((true, null));
        mapped.Codes.Should().Equal(StageCodes.FieldMappingUndecided);
        mapped.Lines(mapped.Section["pairs"]).Should().Contain($"table={Events},source={Matters},state=undetermined");
        mapped.Lines(mapped.Section["blocks"]).Should().Contain($"code={StageCodes.FieldMappingUndecided},table={Events},source={Matters}");
        mapped.Of(Events, "rows").Should().Equal("state=undecided,rows=1");
    }

    /// <summary>A profile whose rules the job cannot see is not one without rules.</summary>
    [Fact]
    public async Task AProfileWithoutAnyRule_Blocks_AndOneWhoseRulesAreAllInactiveDoesNot()
    {
        using var bare = new Mapped();
        bare.World.Scene.With(Events, Under("1"));
        await bare.CheckAsync();
        bare.Codes.Should().Equal(StageCodes.FieldMappingUndecided);

        using var idle = new Mapped();
        idle.World.Rules.MappingRule(idle.Profile, "sprk_description", "sprk_mattername", isActive: false);
        idle.World.Scene.With(Events, Under("1"));
        await idle.CheckAsync();
        (idle.Blocks, idle.Hash is null).Should().Be((false, false));
        idle.Lines(idle.Section["pairs"]).Should().Contain($"table={Events},source={Matters},state=found,profile={idle.Profile:D},activeRules=0");
    }

    /// <summary>The hash and the rules come from one read: the rows, the report and the hash ask for each pair once.</summary>
    [Fact]
    public async Task TheRules_AreReadOncePerPair()
    {
        using var mapped = new Mapped();
        mapped.Rule("sprk_description", "sprk_mattername");
        mapped.World.Scene.With(Events, [.. Enumerable.Range(1, 9).Select(id => Under($"{id}"))]);

        await mapped.CheckAsync();

        var reads = mapped.World.Rules.Reads.Where(read => read.EntityName == RuleWorld.Profiles).ToList();
        reads.Select(read => string.Join(",", read.Criteria.Conditions.SelectMany(condition => condition.Values))).Should().OnlyHaveUniqueItems();
        mapped.World.Rules.Reads.Count(read => read.EntityName == RuleWorld.MappingRules).Should().Be(1);
        mapped.Of(Events, "targets").Should().Equal("column=sprk_description,state=filled,rows=9");
    }

    // ── One run only ──────────────────────────────────────────────────────────────────────────────────────────────────

    private static ValidationContext Context(Guid mapRun, OwnerAnswersResult? first) =>
        ValidationContexts.Of(Guid.NewGuid(), mapRun) with { FirstOwnerAnswers = first };

    [Fact]
    public async Task WhatAnotherRunFound_IsNeverUsed()
    {
        var (map, first) = (Guid.NewGuid(), new OwnerAnswersResult(new Dictionary<OwnerQuestion, OwnerAnswer>(), null, null, new Dictionary<string, IReadOnlySet<string>?>()));
        var found = new JudgedFieldMapping([]);
        foreach (var (kept, asked, isGiven) in new[]
        {
            (Context(map, first), Context(map, first), true),
            (Context(map, first), Context(Guid.NewGuid(), first), false),
            (Context(map, first), Context(map, first with { }), false),
            (Context(map, first), Context(map, null), false),
        })
        {
            var run = new FieldMappingOfRun();
            run.Keep(kept, found);
            var check = new FieldMappingCheck(run, NullLogger<FieldMappingCheck>.Instance);
            if (isGiven)
            {
                (await check.CheckAsync(asked, _ => ValueTask.CompletedTask, default)).Blocks.Should().BeFalse();
            }

            await RefusesAsync(check, asked); // the second time too: it is given once
        }

        var forgotten = new FieldMappingOfRun();
        forgotten.Keep(Context(map, first), found);
        forgotten.Forget();
        await RefusesAsync(new FieldMappingCheck(forgotten, NullLogger<FieldMappingCheck>.Instance), Context(map, first));

        static async Task RefusesAsync(FieldMappingCheck check, ValidationContext context) =>
            (await FluentActions.Awaiting(() => check.CheckAsync(context, _ => ValueTask.CompletedTask, default)).Should().ThrowAsync<StageRefusedException>())
                .Which.Code.Should().Be(StageCodes.RuleFactsUndecided);
    }

    // ── In the job ────────────────────────────────────────────────────────────────────────────────────────────────────

    /// <summary>The job's own registration: hearings under a matter that Dataverse has, two of them under each other. Every table is closed, and the
    /// rows are judged and reported all the same.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ThroughTheJob_TheReportHoldsTheSection_AndTheRowsOnACircleAreListed(bool isFaulted)
    {
        var world = new RuleWorld();
        var profile = world.Profile(Matters, Events);
        world.MappingRule(profile, "sprk_description", "sprk_mattername");
        using var sample = await InJobAsync(world,
            cases: """
                CASE_ID,KIND,TITLE,OPENED,CLIENT,STATE,UNDER,BESIDE
                1,PAT,Zebra-Title,2026-02-01,10,OPEN,,
                5,HEAR,Lynx-Title,2026-02-01,10,OPEN,900,
                6,HEAR,Lynx-Title,2026-02-01,10,OPEN,900,7
                7,HEAR,Lynx-Title,2026-02-01,10,OPEN,900,6
                """,
            define: text => text.Replace("\r\n", "\n", StringComparison.Ordinal)
                .Replace("  relationships:\n", """
                        hearings:
                          table: sprk_event
                          source: CASES
                          filter:
                            KIND: { in: [HEAR] }
                          fields:
                            sprk_sourceid: { fn: source_key, args: [CASE_ID] }
                            sprk_eventname: { fn: trim, args: [TITLE] }
                            sprk_eventnumber: { fn: trim, args: [CASE_ID] }
                      relationships:
                        hearings:
                          sprk_regardingmatter: { parent: matters, fn: parent_key, args: [UNDER] }
                          sprk_regardingevent: { parent: hearings, fn: parent_key, args: [BESIDE] }

                    """.Replace("\r\n", "\n", StringComparison.Ordinal), StringComparison.Ordinal));
        foreach (var column in new[] { "sprk_sourceid", "sprk_eventname", "sprk_eventnumber", "sprk_description" })
        {
            sample.Schema.Column(Events, new ColumnMetadata(column, "String", true, false, 100, IsValidForCreate: true));
        }

        sample.Schema.Column(Events, new ColumnMetadata("sprk_regardingmatter", "Lookup", true, false, null, Targets: [Matters], IsValidForCreate: true));
        sample.Schema.Column(Events, new ColumnMetadata("sprk_regardingevent", "Lookup", true, false, null, Targets: [Events], IsValidForCreate: true));
        foreach (var (column, type) in new[] { ("sprk_issecure", "Boolean"), ("ownerid", "Owner"), (AccessPermission, "Picklist") })
        {
            sample.Schema.Column(Matters, new ColumnMetadata(column, type, true, false, null));
        }

        world.Record(Matters, sample.Stored.Add(Matters, "900").Id, ("sprk_issecure", false), ("sprk_mattername", "Otter-Matter"),
            ("ownerid", new EntityReference("team", AnswersRoutes.OwnTeam)));
        var others = sample.Routes.Answer!;
        sample.Routes.Answer = question => question.Table != Events ? others(question)
            : new OwnerAnswerItem(question.Id, OwnerAnswersContract.OwnedState, AnswersRoutes.OwnTeam, null, [.. question.Parents.Select(parent => new OwnerAnswerParent(Matters, parent.Id))]);
        if (isFaulted)
        {
            world.Partial.Add(RuleWorld.MappingRules);
        }

        (await sample.ValidateAsync()).Should().Be(StageCodes.ValidationBlocked);

        var report = sample.Report()!.Value.Json;
        report["notRun"]!.AsObject().Should().BeEmpty();
        report["blockingChecks"]!.AsArray().Select(name => name!.GetValue<string>()).Should().Equal(isFaulted ? ["fieldMapping", "invariants"] : ["invariants"]);
        var section = report["sections"]!["fieldMapping"]!;
        section["codes"]!["entries"]!.ToJsonString().Should().Be(isFaulted ? $"""["{StageCodes.FieldMappingUndecided}"]""" : "[]");
        section["pairs"]!["entries"]!.AsArray().Where(pair => pair!["profile"] is not null).Select(pair => pair!["profile"]!.GetValue<string>())
            .Should().Equal(isFaulted ? [] : [profile.ToString("D")]);
        (section["rulesHash"] is null).Should().Be(isFaulted);
        section["tables"]![Events]!["judged"]!.ToJsonString().Should().Be("3");
        if (!isFaulted)
        {
            section["tables"]![Events]!["targets"]!["entries"]!.ToJsonString().Should().Be("""[{"column":"sprk_description","reason":null,"rows":3,"state":"filled"}]""");
        }

        sample.Rows().Where(row => row.Contains(StageCodes.FilingCircle, StringComparison.Ordinal)).Should().HaveCount(2)
            .And.OnlyContain(row => row.Contains("sprk_regardingevent: the lookups of the batch file this row under itself.", StringComparison.Ordinal));
        foreach (var text in sample.Rows().Concat(sample.Job.Logs.Lines).Append(section.ToJsonString()))
        {
            Planted.Should().NotContain(value => text.Contains(value, StringComparison.OrdinalIgnoreCase), text);
        }
    }

    [Fact]
    public void TheSection_StandsAfterTheOneThatJudgesTheRows()
    {
        var names = RequiredChecks.Names.ToList();
        names.IndexOf(RequiredChecks.FieldMapping).Should().Be(names.IndexOf(RequiredChecks.Invariants) + 1);
    }
}
