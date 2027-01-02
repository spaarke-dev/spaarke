using System.Text.Json.Nodes;
using Azure.Core;
using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Xrm.Sdk;
using Spaarke.Dataverse;
using Spaarke.Dataverse.Invariants;
using Spaarke.Dataverse.Onboarding;
using Sprk.Onboarding.Job.Registry;
using Sprk.Onboarding.Job.Stages.Map;
using Sprk.Onboarding.Job.Stages.Validate;
using Sprk.Onboarding.Job.Stages.Validate.Checks;
using Sprk.Onboarding.Job.Stages.Validate.EnvironmentChecks;
using Sprk.Onboarding.Job.Staging;
using Sprk.Onboarding.Job.Tests.Mapping.CodeLists;
using Sprk.Onboarding.Job.Tests.Sources;

namespace Sprk.Onboarding.Job.Tests.Stages.Validate;

/// <summary>
/// A batch that the job itself has extracted, profiled and mapped from synthetic files, ready to be validated. Only the checks that are not
/// built are stand-ins, and only Dataverse, the staging container, the files and the BFF's routes are in memory.
/// </summary>
internal sealed class ValidateSample : IDisposable
{
    public const string Matters = "sprk_matter";
    public const string People = "contact";
    public const string Clients = "sprk_organization";
    public static readonly Guid Team = Guid.Parse("03400000-0000-4000-8000-0000000000a1");

    /// <summary>The sections with a stand-in: the check of the record rules, whose tables are closed to loads, and the one that reports what it
    /// found. Both have tests of their own.</summary>
    public static readonly string[] NotBuilt = ["invariants", "fieldMapping"];

    /// <summary>Matters may lose a row; people may not.</summary>
    public const string Definition = """
        mapping:
          name: Sample practice
          source: { system: legacy-ipms, format: csv }
          entities:
            clients:
              table: sprk_organization
              source: CLIENTS
              fields:
                sprk_sourceid: { fn: source_key, args: [CLIENT_ID] }
            people:
              table: contact
              source: PEOPLE
              fields:
                sprk_sourceid: { fn: source_key, args: [PERSON_ID] }
                lastname: { fn: trim, args: [LAST_NAME] }
            matters:
              table: sprk_matter
              source: CASES
              filter:
                KIND: { in: [PAT] }
              fields:
                sprk_sourceid: { fn: source_key, args: [CASE_ID] }
                sprk_mattername: { fn: trim, args: [TITLE] }
                sprk_openeddate: { fn: parse_date, args: [OPENED, { const: yyyy-MM-dd }, { const: UTC }] }
                statuscode: { fn: code_list, args: [STATE, { const: status }] }
          relationships:
            matters:
              sprk_assignedlawfirm1: { parent: clients, fn: parent_key, args: [CLIENT] }
          codeLists:
            status:
              target: { kind: choice, table: sprk_matter, column: statuscode }
              values: { OPEN: 1, SHUT: 2 }
              unmapped: reject
          users:
            departedPolicy: { kind: contact }
            map:
              Yak-User: { kind: systemuser, upn: yak@example.test }
          qualityRules:
            matters:
              rules:
                name_required: { rule: required, args: [sprk_mattername] }
            people:
              allOrNothing: true
              rules:
                surname_required: { rule: required, args: [lastname] }
        """;

    public const string Cases = """
        CASE_ID,KIND,TITLE,OPENED,CLIENT,STATE
        1,PAT,Zebra-Title,2026-02-01,10,OPEN
        2,PAT,Walrus-Title,2019-01-02,10,OPEN
        3,PAT,Lynx-Title,2026-03-01,11,SHUT
        4,DES,Otter-Title,2026-03-01,11,OPEN
        """;

    public const string Persons = "PERSON_ID,LAST_NAME\n21,Ibis-Name\n22,Vole-Name\n";

    public const string Firms = "CLIENT_ID\n10\n11\n";

    /// <summary>Synthetic values and names of the source and the map; none may stand in a log line, a run row or the reason of a finding.</summary>
    public static readonly string[] Planted =
        ["Zebra", "Walrus", "Lynx", "Otter", "Ibis", "Vole", "Yak", "Gnu", "Newt", "example.test", "CASES", "CASE_ID", "99123"];

    public StageFixture Job { get; } = new();

    public AnswersRoutes Routes { get; } = new();

    /// <summary>The checks beside the job's own; a test takes one away or puts another in its place.</summary>
    public Dictionary<string, IValidationCheck> StandIns { get; } =
        NotBuilt.ToDictionary(name => name, name => (IValidationCheck)new StandInCheck(name)
        {
            // What the job's own check says of a batch without a table that is mapped from a filing parent.
            Content = name == "fieldMapping" ? () => FieldMappingCheck.ResultOf(new JudgedFieldMapping([])).Content : null,
        });

    /// <summary>Whether the job's own check of duplicates and records is registered.</summary>
    public bool HasDedupeCheck { get; set; } = true;

    /// <summary>Whether the job's own checks of the record rules and of the field mapping are registered; without a stand-in in its place nothing gives the section.</summary>
    public bool HasInvariantCheck { get; set; }

    /// <summary>Whether the two checks of the environment are registered; without them the report says that their sections are not checked.</summary>
    public bool HasEnvironmentChecks { get; set; }

    /// <summary>The records Dataverse has.</summary>
    public StoredParents Stored { get; } = new();

    public ReadOnlyDataverse Schema => Job.Tables.Reference!;

    public Entity Batch => Job.Tables[OnboardingTables.Batches, StageFixture.BatchId];

    public Guid ExtractRun { get; private set; }

    public Guid MapRun { get; private set; }

    public Guid ValidateRun { get; private set; }

    public static async Task<ValidateSample> MappedAsync(
        string cases = Cases, string persons = Persons, string definition = Definition, string firms = Firms)
    {
        var sample = await ExtractedAsync(cases, persons, definition, firms);
        (await sample.MapAsync()).Should().BeNull();
        return sample;
    }

    public static async Task<ValidateSample> ExtractedAsync(
        string cases = Cases, string persons = Persons, string definition = Definition, string firms = Firms)
    {
        var sample = new ValidateSample();
        sample.Routes.People.Resolved("yak@example.test", Guid.NewGuid(), Guid.NewGuid());
        sample.Routes.Team = new OwnerAnswersFallbackTeam(Team, "Sample team", 3);
        var schema = sample.Job.Tables.Reference = new ReadOnlyDataverse { Reads = sample.Stored.Answer };
        foreach (var table in new[] { Clients, People, Matters })
        {
            schema.Column(table, Text("sprk_sourceid", 100));
        }

        foreach (var table in new[] { Clients, "sprk_communication", "sprk_document", "sprk_event", "sprk_project" })
        {
            schema.Column(table, "statuscode", 1, 2); // the preset tests the status of these tables too
        }

        schema.Column(People, Text("lastname", 50));
        schema.Column(Matters, Text("sprk_mattername", 20));
        schema.Column(Matters, new ColumnMetadata("sprk_openeddate", "DateTime", true, false, null, IsValidForCreate: true, DateTimeBehavior: "TimeZoneIndependent"));
        schema.Column(Matters, new ColumnMetadata("statuscode", "Status", true, false, null, OptionValues: [1, 2], IsValidForCreate: true));
        schema.Column(Matters, new ColumnMetadata("sprk_assignedlawfirm1", "Lookup", true, false, null, Targets: [Clients], IsValidForCreate: true));
        sample.Job.Settings["Onboarding:Bff:BaseUrl"] = "https://bff.example.test";
        sample.Job.Settings["Onboarding:Bff:Scope"] = "api://sample/.default";
        sample.Job.Files.Add("CASES.csv", cases).Add("CLIENTS.csv", firms).Add("PEOPLE.csv", persons);
        sample.Job.Tables.Granted.UnionWith(["sprk_triggerpolicyrequest", "sprk_fallbackteam"]);
        sample.Change("sprk_triggerpolicyrequest", """{"preset":"initial-import","recordCutoff":"2026-01-01"}""");
        sample.Change("sprk_fallbackteam", new EntityReference("team", Team));

        await sample.Job.SaveDefinitionAsync(definition);
        await sample.ExtractAsync();
        return sample;
    }

    /// <summary>Extracts and profiles the files as they are now.</summary>
    public async Task ExtractAsync()
    {
        ExtractRun = Job.Queue("extract");
        (await Job.JobAsync("extract", ExtractRun)).Should().Be(JobExitCodes.Success);
        (await Job.JobAsync("profile", Job.Queue("profile"))).Should().Be(JobExitCodes.Success);
    }

    /// <summary>Runs the map stage.</summary>
    /// <returns>The run's failure code, or null.</returns>
    public async Task<string?> MapAsync()
    {
        MapRun = Job.Queue("map");
        await Job.JobAsync("map", MapRun, Register);
        return Job.Run(MapRun).Code;
    }

    public void Change(string column, object? value) => Job.Tables.Change(OnboardingTables.Batches, StageFixture.BatchId, (column, value));

    /// <summary>
    /// Runs the validate stage and holds it to what it may write: its own run, and the batch once and only when it succeeds. No planted value
    /// stands in a log line or in what it wrote to a row.
    /// </summary>
    /// <returns>The run's failure code, or null.</returns>
    public async Task<string?> ValidateAsync(params IValidationCheck[] more)
    {
        var run = ValidateRun = Job.Queue("validate");
        Job.Staging.Writes.Clear();
        Job.Tables.Updates.Clear();
        var exit = await Job.JobAsync("validate", run, services =>
        {
            Register(services);
            if (!HasDedupeCheck)
            {
                services.Remove(services.Single(service => service.ImplementationType == typeof(DedupeCheck)));
            }

            if (!HasInvariantCheck)
            {
                services.Remove(services.Single(service => service.ImplementationType == typeof(InvariantCheck)));
                services.Remove(services.Single(service => service.ImplementationType == typeof(FieldMappingCheck)));
            }

            if (!HasEnvironmentChecks)
            {
                services.Remove(services.Single(service => service.ImplementationType == typeof(RoleCheck)));
                services.Remove(services.Single(service => service.ImplementationType == typeof(AutomationCheck)));
            }

            foreach (var check in StandIns.Values.Concat(more))
            {
                services.AddSingleton(check);
            }
        });

        var (status, code) = Job.Run(run);
        (exit, status).Should().Be(code is null ? (JobExitCodes.Success, 2) : (JobExitCodes.Failure, 3));
        Job.Tables.Updates.Where(update => update.Table == OnboardingTables.Runs).Should().NotBeEmpty().And.OnlyContain(update => update.Id == run);
        Job.Tables.Updates.Count(update => update.Table != OnboardingTables.Runs).Should().BeLessThanOrEqualTo(1);
        Schema.Writes.Should().BeEmpty();
        Job.Logs.Lines.Should().NotContain(line => Planted.Any(text => line.Contains(text, StringComparison.OrdinalIgnoreCase)));
        Job.Tables.Updates.SelectMany(update => update.Fields.Values).OfType<string>()
            .Should().NotContain(value => Planted.Any(text => value.Contains(text, StringComparison.OrdinalIgnoreCase)));
        if (code is not null)
        {
            Job.Status.Should().NotBe(Spaarke.Dataverse.Onboarding.ImportBatchStatus.Failed);
        }

        return code;
    }

    /// <summary>The report the last validation wrote, from the bytes under its hash; null when none was written.</summary>
    public (string Hash, byte[] Bytes, JsonObject Json)? Report()
    {
        if (File("validation-latest.json") is not { } latest)
        {
            return null;
        }

        var hash = JsonNode.Parse(latest)!["reportHash"]!.GetValue<string>();
        var bytes = File($"validation-{hash}.json")!;
        return (hash, bytes, JsonNode.Parse(bytes)!.AsObject());
    }

    /// <summary>The pairs file that the row of the last validate run names.</summary>
    public MatchPairsFile PairsFile()
    {
        var noted = JsonNode.Parse((string)Job.Tables[OnboardingTables.Runs, ValidateRun]["sprk_result"])!["pairs"]!;
        return System.Text.Json.JsonSerializer.Deserialize<MatchPairsFile>(
            Job.Staging.Inner.Stored(StagingPaths.PairsFile(StageFixture.BatchId, noted.GetValue<string>()))!)!;
    }

    public byte[]? File(string report) => Job.Staging.Inner.Stored($"{StageFixture.BatchId:D}/reports/{report}");

    /// <summary>The lines of the list of rejected and warned rows, without the heading.</summary>
    public string[] Rows() =>
        System.Text.Encoding.UTF8.GetString(File(Report()!.Value.Json["rowsCsv"]!["name"]!.GetValue<string>())!).Split('\n', StringSplitOptions.RemoveEmptyEntries)[1..];

    public Task<MappingSummary?> MappingAsync() => new MappingSummaryReader(Job.Staging.Inner).ReadAsync(StageFixture.BatchId, CancellationToken.None);

    public void Dispose()
    {
        Job.Dispose();
        Routes.Dispose();
    }

    private void Register(IServiceCollection services) =>
        services.AddSingleton<IHttpClientFactory>(Routes).AddSingleton<TokenCredential>(new FakeCredential());

    private static ColumnMetadata Text(string column, int length) => new(column, "String", true, false, length, IsValidForCreate: true);
}

/// <summary>A check in the place of one that is not built: it finds what a test gives it.</summary>
internal sealed class StandInCheck(string name, bool blocks = false, params RowFinding[] findings) : IValidationCheck
{
    public string SectionName => name;

    /// <summary>Runs before the check hands anything over.</summary>
    public Action? OnCheck { get; init; }

    /// <summary>The section it gives instead of the ordinary one.</summary>
    public Func<JsonObject>? Content { get; init; }

    public async Task<ValidationCheckResult> CheckAsync(ValidationContext context, Func<RowFinding, ValueTask> report, CancellationToken ct)
    {
        OnCheck?.Invoke();
        foreach (var finding in findings)
        {
            await report(finding);
        }

        return new ValidationCheckResult(Content?.Invoke() ?? new JsonObject { ["standIn"] = true }, blocks);
    }
}
