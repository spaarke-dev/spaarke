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
    public void Embedded_ParentsLoadInOnePass_OrganizationsThenContactsThenMatters()
    {
        var waiting = Load().All.ToDictionary(d => d.Table, d => d.ParentLookups.Where(l => !l.Reference).Select(l => l.TargetTable).ToHashSet());
        var steps = new List<string>();
        while (waiting.Where(t => t.Value.IsSubsetOf(steps)).Select(t => t.Key).Order(StringComparer.Ordinal).FirstOrDefault() is { } next)
        {
            steps.Add(next);
            waiting.Remove(next);
        }

        waiting.Should().BeEmpty("a table whose parents are never loaded needs a second pass");
        steps.Should().Equal(
            "sprk_organization", "contact", "sprk_matter", "sprk_project", "sprk_event", "sprk_communication", "sprk_document");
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
        descriptor.ParentLookups.Where(l => !l.Reference).Select(l => registry.Find(l.TargetTable)!.Table).Should().Equal("sprk_matter");

        // The bulk writer's gate and the trigger policy take the table from the same two facts.
        new RecordInvariantRegistry(entries, []).GetTableAdmission("sprk_testtable").Should().Be(RecordTableAdmission.Admitted);
        var policy = TriggerPolicyPresets.InitialImport(new DateOnly(2026, 1, 1), new TriggerPolicyColumnCatalog(registry));
        policy.Tables["sprk_testtable"].LiveWhen.Should().ContainSingle();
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
        { "lists no columns", json => { json["columns"] = new JsonArray(); json.Remove("triggerPolicy"); } },
        { "'sprk_name' is listed more than once", json => json["columns"]!.AsArray().Add("sprk_name") },
        { "'sprk_matter' is listed more than once", json => json["columns"]!.AsArray().Add("sprk_matter") },
        { "'sprk_sourceid' is set by the bulk writer", json => json["columns"]!.AsArray().Add("sprk_sourceid") },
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
