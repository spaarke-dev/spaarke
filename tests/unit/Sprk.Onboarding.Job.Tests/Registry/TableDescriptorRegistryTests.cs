using System.Text.Json.Nodes;
using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Spaarke.Dataverse.Invariants;
using Spaarke.Dataverse.Onboarding;
using Sprk.Onboarding.Job.Registry;
using Sprk.Onboarding.Job.Tests.Staging;
using Xunit;

namespace Sprk.Onboarding.Job.Tests.Registry;

/// <summary>
/// Task 030 (spec FR-11): the descriptor set is checked as a whole at start, each refusal names the file and the reason, and a new table
/// needs a descriptor and its invariants only.
/// </summary>
public class TableDescriptorRegistryTests
{
    private static readonly IReadOnlyList<TableDescriptorFile> Embedded = TableDescriptorFile.Embedded();

    private static TableDescriptorRegistry Load(params TableDescriptorFile[] added) => new([.. Embedded, .. added], RecordInvariants.Entries);

    /// <summary>A valid descriptor of a table no other file describes, with <paramref name="change"/> applied to its JSON.</summary>
    private static TableDescriptorFile Extra(Action<JsonObject>? change = null)
    {
        var json = JsonNode.Parse("""
            {
              "table": "sprk_testtable", "entitySet": "sprk_testtables", "primaryKey": "sprk_testtableid", "alternateKeyName": "sprk_testtable_sourcekey",
              "columns": ["sprk_name", "sprk_filedon", "statuscode"],
              "parentLookups": [
                { "column": "sprk_matter", "navigationProperty": "sprk_Matter", "targetTable": "sprk_matter", "targetEntitySet": "sprk_matters" },
                { "column": "sprk_kind", "navigationProperty": "sprk_Kind", "targetTable": "sprk_testkind_ref", "targetEntitySet": "sprk_testkind_refs", "reference": true }
              ],
              "triggerPolicy": {
                "statusColumn": "statuscode", "codeColumns": ["sprk_kind"], "dateColumns": ["sprk_filedon"],
                "activeStatusCodes": [1], "inactiveStatusCodes": [2], "recordDateColumn": "sprk_filedon"
              }
            }
            """)!.AsObject();
        change?.Invoke(json);
        return new TableDescriptorFile("extra.json", json.ToJsonString());
    }

    private static IReadOnlyList<string> Failures(params TableDescriptorFile[] added)
    {
        var act = () => Load(added);
        return act.Should().Throw<TableDescriptorException>().Which.Failures;
    }

    [Fact]
    public void Embedded_HoldsTheSevenTablesOfTheFirstRelease() =>
        Load().Tables.Should().Equal(
            "contact", "sprk_communication", "sprk_document", "sprk_event", "sprk_matter", "sprk_organization", "sprk_project");

    [Fact]
    public void Embedded_LeavesOutTheExternalIdentifier() // owner decision Q-O5: a later release loads it on another path
    {
        Load().Find("sprk_externalidentifier").Should().BeNull();
        Embedded.Should().NotContain(file => file.Json.Contains("externalidentifier", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void Embedded_OnlyTheMainContactsOfAnOrganizationAreOptional() // owner decision D-ON-30
        => Embedded.SelectMany(file => JsonNode.Parse(file.Json)!["parentLookups"]!.AsArray()
                .Where(lookup => lookup!["optional"]?.GetValue<bool>() == true).Select(lookup => $"{file.Name} {lookup!["column"]}"))
            .Should().Equal("sprk_organization.json sprk_primarycontact1", "sprk_organization.json sprk_primarycontact2");

    [Fact]
    public void Embedded_EveryTableHasColumnsThatNameItsRecords() // task 034 slice 10b: a person who confirms a match sees one of them
    {
        var registry = Load();

        registry.Tables.Should().OnlyContain(table => registry.Find(table)!.NameColumns.Count > 0);
    }

    [Fact]
    public void Embedded_FilesAreNamedAfterTheirTable() // a refusal takes the table of a file it cannot read from the file's name
    {
        Embedded.Select(file => Path.GetFileNameWithoutExtension(file.Name)).Should().BeEquivalentTo(Load().Tables);
    }

    [Theory]
    [InlineData("sprk_organization", "sprk_primarycontact1", "contact")]
    [InlineData("sprk_organization", "sprk_primarycontact2", "contact")]
    [InlineData("sprk_organization", "sprk_billingcontact", "contact")]
    [InlineData("sprk_event", "sprk_regardingcommunication", "sprk_communication")]
    [InlineData("sprk_event", "sprk_regardingevent", "sprk_event")] // a lookup to its own table
    public void Embedded_WithOneOfItsDeferredLookupsInTheFirstPass_RefusesNamingTheCycle(string table, string column, string other)
    {
        var files = Embedded.Select(file => file.Name == $"{table}.json" ? Changed(file, json =>
        {
            LookupOf(json, column).Remove("deferred");
            LookupOf(json, column).Remove("optional"); // it needs the second pass
            LookupOf(json, column).Remove("withoutIt");
        }) : file);

        var act = () => new TableDescriptorRegistry(files, RecordInvariants.Entries);

        var failure = act.Should().Throw<TableDescriptorException>().Which.Failures.Should().ContainSingle().Which;
        failure.Split(':')[0].Split(", ").Should().BeEquivalentTo(new[] { table, other }.Distinct().Select(t => $"{t}.json"));
        failure.Should().Contain($"'{table}.{column}'").And.Contain($"'{table}'").And.Contain($"'{other}'");
    }

    [Theory]
    [InlineData("sprk_regardingevent")]
    [InlineData("sprk_regardingcommunication")]
    public void Embedded_WithAFilingThatIsOptional_Refuses(string column)
    {
        var files = Embedded.Select(file => file.Name == "sprk_event.json" ? Changed(file, json => MakeOptional(LookupOf(json, column))) : file);

        var act = () => new TableDescriptorRegistry(files, RecordInvariants.Entries);

        act.Should().Throw<TableDescriptorException>().Which.Failures.Should()
            .Contain($"sprk_event.json: the lookup '{column}' is optional and files the row; a row is not loaded without its filing.");
    }

    [Fact]
    public void Embedded_WithAnOptionalLookupOnATableWithRecordRules_Refuses() // uac-r2, 2026-12-29
    {
        const string Column = "sprk_assignedattorney1";
        var files = Embedded.Select(file => file.Name == "sprk_matter.json" ? Changed(file, json =>
        {
            LookupOf(json, Column)["deferred"] = true;
            MakeOptional(LookupOf(json, Column));
        }) : file);

        var act = () => new TableDescriptorRegistry(files, RecordInvariants.Entries);

        act.Should().Throw<TableDescriptorException>().Which.Failures.Should().Equal(
            $"sprk_matter.json: the lookup '{Column}' is optional and the table has record rules; they would judge a row with a parent it is loaded without.");
    }

    [Theory]
    [InlineData("sprk_primarycontact1", null)]
    [InlineData("sprk_primarycontact1", " ")]
    [InlineData("sprk_billingcontact", "Invoices go nowhere.")]
    public void Embedded_WhereOptionalAndWhatFollowsDoNotGoTogether_Refuses(string column, string? withoutIt)
    {
        var files = Embedded.Select(file => file.Name == "sprk_organization.json" ? Changed(file, json => LookupOf(json, column)["withoutIt"] = withoutIt) : file);

        var act = () => new TableDescriptorRegistry(files, RecordInvariants.Entries);

        act.Should().Throw<TableDescriptorException>().Which.Failures.Should()
            .Equal($"sprk_organization.json: the lookup '{column}' needs 'withoutIt' when it is optional, and only then.");
    }

    private static void MakeOptional(JsonObject lookup) => (lookup["optional"], lookup["withoutIt"]) = (true, "Nothing.");

    private static TableDescriptorFile Changed(TableDescriptorFile file, Action<JsonObject> change)
    {
        var json = JsonNode.Parse(file.Json)!.AsObject();
        change(json);
        return file with { Json = json.ToJsonString() };
    }

    private static JsonObject LookupOf(JsonObject descriptor, string column) =>
        descriptor["parentLookups"]!.AsArray().Select(l => l!.AsObject()).Single(l => (string)l["column"]! == column);

    [Fact]
    public void Embedded_ParentsBeforeChildren_OrganizationsThenContactsThenMatters()
    {
        var waiting = Load().All.ToDictionary(d => d.Table, d => d.ParentLookups.Where(l => l.OrdersTheLoad).Select(l => l.TargetTable).ToHashSet());
        var steps = new List<string>();
        while (waiting.Where(t => t.Value.IsSubsetOf(steps)).Select(t => t.Key).Order(StringComparer.Ordinal).FirstOrDefault() is { } next)
        {
            steps.Add(next);
            waiting.Remove(next);
        }

        waiting.Should().BeEmpty();
        steps.Should().Equal(
            "sprk_organization", "contact", "sprk_matter", "sprk_project", "sprk_event", "sprk_communication", "sprk_document");
    }

    [Fact]
    public void Lookup_WithSeveralTargets_CannotBeStated() // so a rule about the target always sees all of it
    {
        Failures(Extra(json => LookupOf(json, "sprk_matter")["targetTables"] = new JsonArray("sprk_matter", "contact")))
            .Should().ContainSingle().Which.Should().StartWith("extra.json: not a table descriptor.");
        Failures(Extra(json => LookupOf(json, "sprk_matter")["targetTable"] = new JsonArray("sprk_matter", "contact")))
            .Should().ContainSingle().Which.Should().StartWith("extra.json: not a table descriptor.");
    }

    [Fact]
    public void NewTable_WithADescriptorAndAnInvariant_IsAcceptedEverywhere()
    {
        const string rule = "TestTableRule";
        InvariantEntry[] entries = [.. RecordInvariants.Entries, new InvariantEntry("sprk_testtable", 10, new AcceptingCheck(rule))];

        var registry = new TableDescriptorRegistry([.. Embedded, Extra(json => json["invariants"] = new JsonArray(rule))], entries);

        // The descriptor and the parent graph.
        registry.Tables.Should().HaveCount(Embedded.Count + 1);
        var descriptor = registry.Find("sprk_testtable")!;
        descriptor.Holds("sprk_name").Should().BeTrue();
        descriptor.Holds("sprk_matter").Should().BeTrue();
        descriptor.Holds("sprk_other").Should().BeFalse();
        descriptor.ParentLookups.Where(l => l.OrdersTheLoad).Select(l => registry.Find(l.TargetTable)!.Table).Should().Equal("sprk_matter");

        // The bulk writer's gate and the trigger policy take the table from the same two facts.
        new RecordInvariantRegistry(entries, []).GetTableAdmission("sprk_testtable").Should().Be(RecordTableAdmission.Admitted);
        var policy = TriggerPolicyPresets.InitialImport(new DateOnly(2026, 1, 1), new TriggerPolicyColumnCatalog(registry));
        policy.Tables["sprk_testtable"].LiveWhen.Should().ContainSingle();
        policy.Tables["sprk_testtable"].DontMonitorWhen.Should().BeEmpty("its rows never take the stamp");
    }

    [Fact]
    public void Load_InvariantNotRegisteredForTheTable_RefusesNamingFileAndInvariant()
    {
        // The name exists, for other tables: it is the table's registration that counts.
        var known = RecordInvariants.Entries.First(e => e.TableLogicalName == "sprk_matter").Invariant.Name;

        Failures(Extra(json => json["invariants"] = new JsonArray(known)))
            .Should().Equal($"extra.json: no invariant '{known}' is registered for the table.");
    }

    [Fact]
    public void Load_DuplicateTable_RefusesNamingTheSecondFile() =>
        Failures(Extra(json => json["table"] = "sprk_matter"))
            .Should().Equal("extra.json: the table 'sprk_matter' already has a descriptor.");

    public static TheoryData<string, Action<JsonObject>> Changes => new()
    {
        { "'sprk_nosuchtable', which has no descriptor", json => json["parentLookups"]![0]!["targetTable"] = "sprk_nosuchtable" },
        { "'sprk_testkind_ref', which has no descriptor", json => json["parentLookups"]![1]!["reference"] = false },
        { "calls 'sprk_matter' a reference table", json => json["parentLookups"]![0]!["reference"] = true },
        { "its descriptor says 'sprk_matters'", json => json["parentLookups"]![0]!["targetEntitySet"] = "sprk_matter" },
        { "'sprk_kind' to a reference table is deferred", json => json["parentLookups"]![1]!["deferred"] = true },
        { "'sprk_matter' is optional and not deferred", json => json["parentLookups"]![0]!["optional"] = true },
        {
            "the lookups 'sprk_testtable.sprk_parent' form a cycle",
            json => json["parentLookups"]!.AsArray().Add(JsonNode.Parse(
                """{ "column": "sprk_parent", "navigationProperty": "sprk_Parent", "targetTable": "sprk_testtable", "targetEntitySet": "sprk_testtables" }"""))
        },
        { "lists no columns", json => { json["columns"] = new JsonArray(); json.Remove("triggerPolicy"); } },
        { "'sprk_namex'", json => json["nameColumns"] = new JsonArray("sprk_namex") },
        { "'sprk_name' is listed more than once", json => json["columns"]!.AsArray().Add("sprk_name") },
        { "'sprk_matter' is listed more than once", json => json["columns"]!.AsArray().Add("sprk_matter") },
        { "'sprk_sourceid' is set by the bulk writer", json => json["columns"]!.AsArray().Add("sprk_sourceid") },
        { "'sprk_dontmonitor' is set by the bulk writer", json => json["columns"]!.AsArray().Add("sprk_dontmonitor") },
        { "is not a lower-case logical name: 'Sprk_DontMonitor'", json => json["columns"]!.AsArray().Add("Sprk_DontMonitor") },
        { "names the column 'sprk_statusx', which the descriptor does not hold", json => json["triggerPolicy"]!["statusColumn"] = "sprk_statusx" },
        { "names the column 'sprk_codex', which the descriptor does not hold", json => json["triggerPolicy"]!["codeColumns"]!.AsArray().Add("sprk_codex") },
        { "names the column 'sprk_datex', which the descriptor does not hold", json => json["triggerPolicy"]!["dateColumns"]!.AsArray().Add("sprk_datex") },
        { "names the column 'sprk_kind' more than once", json => json["triggerPolicy"]!["dateColumns"]!.AsArray().Add("sprk_kind") },
        { "record date column 'sprk_name' is not one of its date columns", json => json["triggerPolicy"]!["recordDateColumn"] = "sprk_name" },
        { "names no status column", json => json["triggerPolicy"]!.AsObject().Remove("statusColumn") },
        { "the status code 1 more than once", json => json["triggerPolicy"]!["inactiveStatusCodes"] = new JsonArray(1) },
        { "'Sprk_TestTable'", json => json["table"] = "Sprk_TestTable" },
        { "a name is missing", json => json["parentLookups"]!.AsArray().Add(null) },
        { "a name is missing", json => json["parentLookups"]![0]!["navigationProperty"] = "" },
        { "not a table descriptor", json => json.Remove("primaryKey") },
        { "not a table descriptor", json => json["primaryKey"] = null },
        { "not a table descriptor", json => json["matchColumns"] = new JsonArray() }, // a member the job does not know
        { "not a table descriptor", json => json["overriddenCreatedOn"] = false }, // no load sets the created date
    };

    [Theory]
    [MemberData(nameof(Changes))]
    public void Load_DescriptorThatDoesNotFit_RefusesNamingFileAndReason(string reason, Action<JsonObject> change)
    {
        var failures = Failures(Extra(change));

        failures.Should().OnlyContain(failure => failure.StartsWith("extra.json: "));
        failures.Should().Contain(failure => failure.Contains(reason));
    }

    [Theory]
    [InlineData("null")]
    [InlineData("{ not json")]
    public void Load_FileThatHoldsNoDescriptor_RefusesNamingTheFile(string json) =>
        Failures(new TableDescriptorFile("broken.json", json)).Should().ContainSingle().Which.Should().StartWith("broken.json: ");

    [Fact]
    public void Load_FileThatCannotBeRead_LeavesOutWhatFollowsFromItAndNothingElse()
    {
        var files = Embedded.Select(file => file.Name == "sprk_matter.json" ? file with { Json = "{ not json" } : file)
            .Append(Extra(json => json["parentLookups"]![0]!["targetTable"] = "sprk_nosuchtable"));

        var act = () => new TableDescriptorRegistry(files, RecordInvariants.Entries);

        var failures = act.Should().Throw<TableDescriptorException>().Which.Failures;
        failures.Should().HaveCount(2);
        failures[0].Should().StartWith("sprk_matter.json: not a table descriptor.");
        failures[1].Should().StartWith("extra.json: ").And.Contain("'sprk_nosuchtable', which has no descriptor");
    }

    [Fact]
    public void Load_SeveralFailures_ReportsAllOfThem() =>
        Failures(new TableDescriptorFile("broken.json", "{}"), Extra(json => json["columns"]!.AsArray().Add("sprk_sourceetag")))
            .Should().HaveCount(2);

    [Fact]
    public async Task Job_WithADescriptorThatDoesNotFit_StopsAtStartNamingFileAndReason()
    {
        var logs = new TestLogs();

        var exitCode = await Run(logs, services => services.AddSingleton(_ => Load(Extra(json => json["parentLookups"]![0]!["targetTable"] = "sprk_nosuchtable"))));

        exitCode.Should().Be(JobExitCodes.Failure);
        logs.Lines.Should().Contain(line => line.Contains("extra.json") && line.Contains("sprk_nosuchtable"));
    }

    [Fact]
    public async Task Job_WithItsOwnDescriptors_Starts() => (await Run(new TestLogs())).Should().Be(JobExitCodes.Success);

    private static Task<int> Run(TestLogs logs, Action<IServiceCollection>? register = null) =>
        JobRunner.RunAsync(
            ["--stage", "noop"],
            services =>
            {
                services.AddLogging(b => b.ClearProviders().AddProvider(logs));
                register?.Invoke(services);
            },
            new Dictionary<string, string?>(),
            new StringWriter());

    private sealed class AcceptingCheck(string name) : IRowCheck
    {
        public string Name { get; } = name;

        public CheckResult Check(InvariantRow row, InvariantWriteContext context, IReferenceSnapshot refs) => CheckResult.Accept;
    }
}
