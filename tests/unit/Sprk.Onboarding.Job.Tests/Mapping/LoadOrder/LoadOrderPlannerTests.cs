using System.Text.Json;
using FluentAssertions;
using Sprk.Onboarding.Job.Mapping;
using Sprk.Onboarding.Job.Mapping.LoadOrder;
using Sprk.Onboarding.Job.Registry;
using Xunit;

namespace Sprk.Onboarding.Job.Tests.Mapping.LoadOrder;

/// <summary>Task 033 (spec FR-08): a parent loads before its child; what closes a cycle is filled in a second pass.</summary>
public sealed class LoadOrderPlannerTests
{
    /// <summary>A synthetic table with a lookup <c>to_{target}</c> for each target.</summary>
    private static TableDescriptorFile Table(string table, params (string Target, bool Deferred)[] lookups) => new($"{table}.json", JsonSerializer.Serialize(new
    {
        table,
        entitySet = $"{table}s",
        primaryKey = $"{table}id",
        alternateKeyName = $"{table}_key",
        columns = new[] { "zz_name" },
        parentLookups = lookups.Select(lookup => new
        {
            column = $"to_{lookup.Target}",
            navigationProperty = $"to_{lookup.Target}",
            targetTable = lookup.Target,
            targetEntitySet = $"{lookup.Target}s",
            deferred = lookup.Deferred,
        }),
    }));

    private static readonly TableDescriptorRegistry Synthetic = new(
        [
            Table("zz_parent"),
            Table("zz_child", ("zz_parent", false)),
            Table("zz_node", ("zz_node", true)),
            Table("zz_left", ("zz_right", false)),
            Table("zz_right", ("zz_left", true)),
        ],
        []);

    private static MappingEntity Entity(string name, string table, params string[] fields) => new()
    {
        Name = name,
        Table = table,
        Source = name,
        Fields = [.. fields.Select(column => new FieldRule(column, new TransformRule("copy", [new TransformArgument(column, null)])))],
    };

    private static MappingDefinition Definition(MappingEntity[] entities, params (string Entity, string Lookup)[] relationships) => new()
    {
        Name = "Sample order",
        Source = new MappingSource("legacy-ipms", "csv", new Dictionary<string, string>()),
        Entities = entities,
        Relationships = [.. relationships.Select(r => new MappingRelationship(r.Entity, r.Lookup, r.Entity, null, new TransformRule("parent_key", [])))],
    };

    private static IEnumerable<string> Written(LoadPlan plan) =>
        plan.Steps.Select(step => $"{step.Pass} {step.MappingEntity} ({step.Table}) {string.Join(",", step.DeferredColumns)}".TrimEnd());

    [Fact]
    public void Plan_SelfReferenceParentAndCycle_WaitsOnlyWithWhatTheDescriptorsDefer()
    {
        var definition = Definition(
            [Entity("children", "zz_child"), Entity("rights", "zz_right"), Entity("nodes", "zz_node"), Entity("parents", "zz_parent"), Entity("lefts", "zz_left")],
            ("children", "to_zz_parent"), ("rights", "to_zz_left"), ("nodes", "to_zz_node"), ("lefts", "to_zz_right"));

        var plan = new LoadOrderPlanner(Synthetic).Plan(definition);

        Written(plan).Should().Equal(
            "1 rights (zz_right) to_zz_left",
            "1 nodes (zz_node) to_zz_node",
            "1 parents (zz_parent)",
            "1 children (zz_child)",
            "1 lefts (zz_left)",
            "2 rights (zz_right) to_zz_left",
            "2 nodes (zz_node) to_zz_node");

        // What a first step still fills points at a table that is written before it.
        var first = plan.Steps.Where(step => step.Pass == 1).ToList();
        for (var i = 0; i < first.Count; i++)
        {
            var targets = Synthetic.Find(first[i].Table)!.ParentLookups.Where(l => !first[i].DeferredColumns.Contains(l.Column)).Select(l => l.TargetTable);
            targets.Except(first.Take(i).Select(step => step.Table)).Should().BeEmpty();
        }
    }

    [Fact]
    public void Plan_EntitiesOfOneTableAndTablesThatAreBothReady_FollowTheDefinitionsOrder()
    {
        var definition = Definition([Entity("history", "zz_parent"), Entity("loose", "zz_node"), Entity("docket", "zz_parent")]);

        Written(new LoadOrderPlanner(Synthetic).Plan(definition)).Should().Equal(
            "1 history (zz_parent)", "1 docket (zz_parent)", "1 loose (zz_node)");
    }

    [Fact]
    public void Plan_ParentTableNotFilledAndDeferredLookupNotFilled_GivesOnePass()
    {
        var definition = Definition([Entity("children", "zz_child", "to_zz_parent"), Entity("nodes", "zz_node", "zz_name")]);

        Written(new LoadOrderPlanner(Synthetic).Plan(definition)).Should().Equal("1 children (zz_child)", "1 nodes (zz_node)");
    }

    [Fact]
    public void Plan_DeferredLookupFilledByAField_HasASecondStep()
    {
        var definition = Definition([Entity("nodes", "zz_node", "to_zz_node")]);

        Written(new LoadOrderPlanner(Synthetic).Plan(definition)).Should().Equal("1 nodes (zz_node) to_zz_node", "2 nodes (zz_node) to_zz_node");
    }

    [Fact]
    public void Plan_TwoEntitiesOfOneTable_OnlyTheOneThatFillsTheDeferredLookupHasASecondStep()
    {
        var definition = Definition([Entity("history", "zz_node", "zz_name"), Entity("docket", "zz_node")], ("docket", "to_zz_node"));

        Written(new LoadOrderPlanner(Synthetic).Plan(definition)).Should().Equal(
            "1 history (zz_node)", "1 docket (zz_node) to_zz_node", "2 docket (zz_node) to_zz_node");
    }

    [Fact]
    public void Plan_DeferredLookupThatIsTheDefaultPersonField_HasASecondStep()
    {
        var definition = Definition([Entity("nodes", "zz_node", "zz_name"), Entity("parents", "zz_parent")]) with
        {
            Users = new UsersMap(
                new Dictionary<string, MappedUser>(), new DepartedPolicy(null), new Dictionary<string, string> { ["zz_node"] = "to_zz_node" }),
        };

        Written(new LoadOrderPlanner(Synthetic).Plan(definition)).Should().Equal(
            "1 nodes (zz_node) to_zz_node", "1 parents (zz_parent)", "2 nodes (zz_node) to_zz_node");
    }

    [Fact]
    public void Plan_ShippedDescriptors_LoadOrganisationsContactsCoreRecordsThenEventsAndDocuments()
    {
        using var fixture = new MappingFixture();
        // The names run against the expected order, so only the lookups can give it.
        var result = fixture.Loader.Load("""
            mapping:
              name: Sample order
              source: { system: legacy-ipms, format: csv }
              entities:
                a_documents: { table: sprk_document, source: D, fields: { sprk_sourceid: { fn: source_key, args: [ID] } } }
                b_events: { table: sprk_event, source: E, fields: { sprk_sourceid: { fn: source_key, args: [ID] } } }
                c_matters: { table: sprk_matter, source: M, fields: { sprk_sourceid: { fn: source_key, args: [ID] } } }
                d_people: { table: contact, source: P, fields: { sprk_sourceid: { fn: source_key, args: [ID] } } }
                e_firms: { table: sprk_organization, source: O, fields: { sprk_sourceid: { fn: source_key, args: [ID] } } }
              relationships:
                a_documents:
                  sprk_matter: { parent: c_matters, fn: parent_key, args: [MATTER] }
                  sprk_relatedevent: { parent: b_events, fn: parent_key, args: [EVENT] }
                b_events:
                  sprk_regardingmatter: { parent: c_matters, fn: parent_key, args: [MATTER] }
                  sprk_regardingevent: { parent: b_events, fn: parent_key, args: [FOLLOWS] }
                c_matters:
                  sprk_assignedlawfirm1: { parent: e_firms, fn: parent_key, args: [FIRM] }
                  sprk_assignedattorney1: { parent: d_people, fn: parent_key, args: [ATTORNEY] }
                d_people:
                  sprk_organization: { parent: e_firms, fn: parent_key, args: [FIRM] }
                e_firms:
                  sprk_primarycontact1: { parent: d_people, fn: parent_key, args: [CONTACT] }
            """);
        result.Errors.Should().BeEmpty();

        var plan = fixture.Get<LoadOrderPlanner>().Plan(result.Definition!);

        Written(plan).Should().Equal(
            "1 e_firms (sprk_organization) sprk_primarycontact1",
            "1 d_people (contact)",
            "1 c_matters (sprk_matter)",
            "1 b_events (sprk_event) sprk_regardingevent",
            "1 a_documents (sprk_document)",
            "2 e_firms (sprk_organization) sprk_primarycontact1",
            "2 b_events (sprk_event) sprk_regardingevent");
    }

    [Fact]
    public void Descriptors_EveryDeferredLookup_ClosesASelfReferenceOrACycle()
    {
        using var fixture = new MappingFixture();
        var tables = fixture.Get<TableDescriptorRegistry>();

        bool Reaches(string from, string to, HashSet<string> seen) => from == to || (seen.Add(from)
            && tables.Find(from)!.ParentLookups.Where(l => !l.Reference).Any(l => Reaches(l.TargetTable, to, seen)));

        var deferred = tables.All.SelectMany(t => t.ParentLookups.Where(l => l.Deferred).Select(l => (t.Table, l.Column, l.TargetTable))).ToList();

        deferred.Should().NotBeEmpty();
        deferred.Where(l => !Reaches(l.TargetTable, l.Table, [])).Should().BeEmpty();
    }
}
