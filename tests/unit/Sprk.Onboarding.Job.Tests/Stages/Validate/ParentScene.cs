using System.Text;
using System.Text.Json.Nodes;
using FluentAssertions;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Spaarke.Dataverse;
using Spaarke.Dataverse.Invariants;
using Sprk.Onboarding.Job.Mapping;
using Sprk.Onboarding.Job.Mapping.Users;
using Sprk.Onboarding.Job.Registry;
using Sprk.Onboarding.Job.Stages.Extract;
using Sprk.Onboarding.Job.Stages.Map;
using Sprk.Onboarding.Job.Stages.Rows;
using Sprk.Onboarding.Job.Stages.Validate;
using Sprk.Onboarding.Job.Stages.Validate.Checks;
using Sprk.Onboarding.Job.Stages.Validate.Dedupe;
using Sprk.Onboarding.Job.Tests.Mapping.CodeLists;
using Sprk.Onboarding.Job.Tests.Sources;
using Sprk.Onboarding.Job.Tests.Staging;

namespace Sprk.Onboarding.Job.Tests.Stages.Validate;

/// <summary>
/// The mapped rows of several tables, the records Dataverse has, and the checks of keys, parents and duplicates run over them as the stage runs them,
/// with the rejection of children after them. All data is synthetic.
/// </summary>
internal sealed class ParentScene
{
    public const string Clients = "sprk_organization";
    public const string People = "contact";
    public const string Matters = "sprk_matter";
    public const string Events = "sprk_event";
    public const string Messages = "sprk_communication";
    public const string Documents = "sprk_document";

    private static readonly TableDescriptorRegistry Descriptors = new(TableDescriptorFile.Embedded(), RecordInvariants.Entries);

    /// <summary>Two entities fill the matters, and two the events; a hearing names its matter by the matter's name.</summary>
    private static readonly MappingDefinition Mapping = ValidationContexts.Definition(
        ValidationContexts.Entity("clients", Clients), ValidationContexts.Entity("people", People),
        ValidationContexts.Entity("matters", Matters), ValidationContexts.Entity("patents", Matters),
        ValidationContexts.Entity("events", Events), ValidationContexts.Entity("hearings", Events),
        ValidationContexts.Entity("messages", Messages), ValidationContexts.Entity("documents", Documents)) with
    {
        Relationships =
        [
            Parent("clients", "sprk_primarycontact1", "people"), Parent("clients", "sprk_billingcontact", "people"),
            Parent("matters", "sprk_assignedlawfirm1", "clients"), Parent("matters", "sprk_assignedattorney1", "people"),
            Parent("matters", "sprk_assignedlawfirm2", "clients"), Parent("matters", "sprk_assignedtoexternal", "people"),
            Parent("events", "sprk_regardingmatter", "matters"), Parent("events", "sprk_regardingevent", "events"),
            Parent("events", "sprk_regardingcommunication", "messages"), Parent("hearings", "sprk_regardingmatter", "matters", "sprk_mattername"),
            Parent("messages", "sprk_regardingmatter", "matters"), Parent("messages", "sprk_regardingevent", "events"),
            Parent("documents", "sprk_matter", "matters"), Parent("documents", "sprk_relatedevent", "events"),
            Parent("patents", "sprk_assignedlawfirm1", "clients", "sprk_organizationname"), Parent("hearings", "sprk_regardingevent", "events", "sprk_eventname"),
        ],
    };

    private readonly List<(string Table, Dictionary<string, object?>[] Rows)> _tables = [];
    private readonly TestLogs _logs = new();

    /// <summary>The job's table descriptors, or those of a test that adds some.</summary>
    public TableDescriptorRegistry Tables { get; init; } = Descriptors;

    /// <summary>Entities and relationships that a test adds to the mapping.</summary>
    public List<MappingEntity> MoreEntities { get; } = [];

    public List<MappingRelationship> MoreRelationships { get; } = [];

    /// <summary>The records that are asked for parents.</summary>
    public StoredParents Records { get; init; } = new();

    /// <summary>The records that are asked for the rows' own keys. Another store, so that a test of the parents sees its own queries only.</summary>
    public StoredParents Existing { get; init; } = new();

    /// <summary>Tells the columns of a table; a test of a dedupe rule adds those of its keys.</summary>
    public ReadOnlyDataverse Schema { get; } = new();

    /// <summary>The dedupe rules by mapping entity.</summary>
    public Dictionary<string, DedupeKey[]> Dedupe { get; } = [];

    /// <summary>Per table the columns that give somebody access.</summary>
    public Dictionary<string, IReadOnlyCollection<string>> Conferring { get; } = [];

    /// <summary>The answer routes of the BFF. When set, the checks of the owners and the people run too, after the others.</summary>
    public AnswersRoutes? Routes { get; set; }

    /// <summary>The answer routes for the pairs to confirm, when <see cref="Routes"/> is not set.</summary>
    public AnswersRoutes Pairs { get; } = new();

    /// <summary>The pairs file that the check of the duplicates made.</summary>
    public BinaryData? PairsFile { get; private set; }

    /// <summary>What the record rules read of Dataverse. When set, with <see cref="Routes"/>, the checks of the record rules and of the
    /// field mapping run too, last.</summary>
    public RuleWorld? Rules { get; set; }

    /// <summary>Whether every table with rules is open to loads, as none is yet. Only a test can say so.</summary>
    public bool IsOpen { get; init; }

    /// <summary>What the registry says of every table with rules, when <see cref="IsOpen"/>.</summary>
    public RecordTableAdmission Admission { get; set; } = RecordTableAdmission.Admitted;

    /// <summary>What stands in for the registry of the rows under a row of the batch.</summary>
    public Func<IRecordInvariantRegistry, IRecordInvariantRegistry> UnderBatchParent { get; set; } = registry => registry;

    /// <summary>The rows that the schema check rejected.</summary>
    public HashSet<(string Table, int Part, int Row)> RejectedBySchema { get; } = [];

    public UsersMap? Users { get; set; }

    /// <summary>The sections that block.</summary>
    public HashSet<string> Blocking { get; } = [];

    /// <summary>Adds a dedupe rule over text columns.</summary>
    public ParentScene Rule(string entity, string name, SourceDuplicate within, ExistingDuplicate against, params string[] columns)
    {
        Dedupe[entity] = [.. Dedupe.GetValueOrDefault(entity) ?? [], new DedupeKey(name, columns, within, against)];
        foreach (var column in columns)
        {
            Schema.Column(
                Mapping.Entities.Single(known => known.Name == entity).Table, new ColumnMetadata(column, "String", true, false, null, IsValidForCreate: true));
        }

        return this;
    }

    /// <summary>What was decided about the rows.</summary>
    public DedupeResult Decided { get; private set; } = null!;

    /// <summary>The lookups that got another parent key, as "table:column:from:to", and ":" with the parent's column when the line names it.</summary>
    public string[] Repointed { get; private set; } = [];

    /// <summary>The lookups that loaded rows leave out, as "table:row number over the parts:column:value".</summary>
    public string[] Without { get; private set; } = [];

    /// <summary>A scene in which one store answers every question.</summary>
    public static ParentScene WithOneStore()
    {
        var records = new StoredParents();
        return new ParentScene { Records = records, Existing = records };
    }

    public HookedStagingStore Staging { get; } = new();

    public ValidationOptions Options { get; } = new();

    public int RowsPerPart { get; set; } = 2;

    /// <summary>Gives another hash than the job's own.</summary>
    public Func<KeyColumn, string, KeyHash>? HashOf { get; set; }

    public HashSet<string> AllOrNothing { get; } = [];

    /// <summary>What another check finds after these two.</summary>
    public List<RowFinding> Later { get; } = [];

    public IReadOnlyList<string> Logs => _logs.Lines;

    /// <summary>The findings, one text each: table, part, row, source id, check, severity, code and reason.</summary>
    public string[] Lines { get; private set; } = [];

    public ValidationFindings Findings { get; private set; } = null!;

    /// <summary>The answers about parents that the checks were given.</summary>
    public ParentRecords Answers { get; private set; } = null!;

    /// <summary>Adds a table's rows; the tables load in the order they are added.</summary>
    public ParentScene With(string table, params Dictionary<string, object?>[] rows)
    {
        _tables.Add((table, rows));
        return this;
    }

    public static Dictionary<string, object?> Row(string entity, string? id, params (string Column, object? Value)[] values)
    {
        var row = MappedRowsFixture.Row(id, values);
        row["$entity"] = entity;
        return row;
    }

    public async Task<ParentScene> CheckAsync()
    {
        var counts = new List<MappedTableCounts>();
        foreach (var (table, rows) in _tables)
        {
            var (parts, count) = await new MappedRowWriter(Staging, MappedRowsFixture.Batch, MappedRowsFixture.MapRun, RowsPerPart)
                .WriteAsync(table, rows.ToAsyncEnumerable(), CancellationToken.None);
            counts.Add(new MappedTableCounts(table, parts, count, []));
        }

        var context = new ValidationContext(
            MappedRowsFixture.Batch,
            Mapping with { Entities = [.. Mapping.Entities, .. MoreEntities], Relationships = [.. Mapping.Relationships, .. MoreRelationships], Users = Users, QualityRules = Dedupe.ToDictionary(rules => rules.Key, rules => new EntityQuality(false, [], rules.Value)) },
            new MappingSummary
            {
                MapRunId = MappedRowsFixture.MapRun,
                ExtractRunId = MappedRowsFixture.ExtractRun,
                MappingVersion = 3,
                MappingHash = MappedRowsFixture.Hash,
                Tables = counts,
            },
            new ExtractSummary { RunId = MappedRowsFixture.ExtractRun, MappingVersion = 3, Sets = [] }, new JsonObject())
        {
            ConferringColumns = Conferring,
            RejectedBySchema = RejectedBySchema.GroupBy(row => row.Table).ToDictionary(
                rows => rows.Key, rows => (IReadOnlySet<StagedRowPosition>)rows.Select(row => new StagedRowPosition(row.Part, row.Row)).ToHashSet()),
        };
        var reader = new MappedRowReader(Staging);
        var indexes = HashOf is null ? new KeyIndexes(reader) : new KeyIndexes(reader) { HashOf = HashOf };
        var records = Answers = new ParentRecords(
            new ReadOnlyDataverse { Reads = Records.Answer }, Microsoft.Extensions.Options.Options.Create(Options), _logs.For<ParentRecords>());
        Schema.Reads = Existing.Answer;
        var decisions = new DedupeDecisions(
            Schema, indexes, reader, Microsoft.Extensions.Options.Options.Create(Options), _logs.For<DedupeDecisions>());
        await using var csv = new RowsCsv(Staging, MappedRowsFixture.Batch);
        Findings = new ValidationFindings(csv, context.Tables, AllOrNothing);
        var routes = Routes ?? Pairs;
        var bff = Microsoft.Extensions.Options.Options.Create(
            new OnboardingBffOptions { BaseUrl = "https://bff.example.test", Scope = "api://sample/.default" });
        var limits = Microsoft.Extensions.Options.Options.Create(Options);
        var owners = new OwnerAnswers(
            new OwnerAnswersClient(routes, new FakeCredential(), bff, TimeProvider.System, _logs.For<OwnerAnswersClient>()), limits, _logs.For<OwnerAnswers>());
        var people = new PersonAnswersClient(routes, new FakeCredential(), bff, TimeProvider.System, _logs.For<PersonAnswersClient>());
        var confirmations = new MatchConfirmations(
            new MatchSides(records, reader, Tables, Schema, new SdkColumnReadPermissionSource(Schema), owners, limits, _logs.For<MatchSides>()),
            Schema, people, limits, _logs.For<MatchConfirmations>());
        List<IValidationCheck> checks =
        [
            new ReferentialCheck(indexes, decisions, records, reader, Tables), new SourceKeyCheck(indexes, decisions, reader),
            new DedupeCheck(indexes, decisions, records, reader, Tables, confirmations),
        ];
        if (Routes is not null)
        {
            checks.Add(new OwnerPreviewCheck(indexes, decisions, records, reader, Tables, owners));
            checks.Add(new PeopleCheck(
                indexes, decisions, records, reader, Tables,
                people,
                limits, _logs.For<PeopleCheck>()));
            if (Rules is not null)
            {
                Rules.Describe(Tables);
                var mapping = new FieldMappingOfRun();
                var units = Microsoft.Extensions.Options.Options.Create(Rules.Units);
                checks.Add(new InvariantCheck(
                    indexes, decisions, records, reader, Tables, Rules.Dataverse, owners,
                    IsOpen ? new OpenRegistries(Rules.Dataverse, units, new LoggerFactory([_logs])) { UnderBatchParent = UnderBatchParent, Admission = Admission } : new RecordRuleRegistries(Rules.Dataverse, units, new LoggerFactory([_logs])),
                    mapping, limits, _logs.For<InvariantCheck>()));
                checks.Add(new FieldMappingCheck(mapping, _logs.For<FieldMappingCheck>()));
            }
        }

        foreach (var check in checks)
        {
            var result = await check.CheckAsync(context, finding => Findings.AddAsync(check.SectionName, finding, default), default);
            if (check is not (OwnerPreviewCheck or PeopleCheck or InvariantCheck or FieldMappingCheck))
            {
                result.Blocks.Should().Be(check is DedupeCheck && result.Content["codes"]!.AsArray().Count > 0, "whether a rejected row blocks is a matter of its table");
            }
            else if (result.Blocks)
            {
                Blocking.Add(check.SectionName);
            }

            Findings.Sections[check.SectionName] = result.Content;
            PairsFile = result.PairsFile ?? PairsFile;
        }

        foreach (var finding in Later)
        {
            await Findings.AddAsync("later", finding, default);
        }

        Decided = await decisions.OfAsync(context, default);
        var lookups = await new ParentCascade(indexes, decisions, records, reader, Tables, _logs.For<ParentCascade>())
            .RejectChildrenAsync(Guid.Empty, context, Findings, default);
        Without = [.. lookups.SelectMany(table => table.Value.Where(line => line.Action is RowAction.Without)
            .Select(line => $"{table.Key}:{(line.Position.Part * (long)RowsPerPart) + line.Position.RowNumber}:{line.Column}:{line.From}"))];
        Repointed = [.. lookups.SelectMany(table => table.Value.Where(line => line.Action is RowAction.Repoint).Select(line => $"{table.Key}:{line.Column}:{line.From}:{line.To}{(line.By is null ? null : $":{line.By}")}")).Order(StringComparer.Ordinal)];
        var stored = Staging.Inner.Stored($"{MappedRowsFixture.Batch:D}/reports/{(await csv.WriteAsync(default)).File.Name}")!;
        Lines = [.. Encoding.UTF8.GetString(stored).Split('\n', StringSplitOptions.RemoveEmptyEntries)[1..].Select(line => line.Replace("\",\"", " ").Trim('"'))];
        return this;
    }

    /// <summary>How often the rows of <paramref name="table"/> were read from the first part on.</summary>
    public int PassesOver(string table) => Staging.RowReads.Count(read => read.Part == 0 && read.Table.EndsWith($"_{table}", StringComparison.Ordinal));

    /// <summary>The rejected rows as "table:source row number over the parts".</summary>
    public IEnumerable<string> Rejected => _tables.SelectMany(table => Findings.Rejected(table.Table)
        .Select(position => (position.Part * (long)RowsPerPart) + position.RowNumber).Order().Select(row => $"{table.Table}:{row}"));

    public static MappingRelationship Parent(string entity, string lookup, string parent, string? matchOn = null) =>
        new(entity, lookup, parent, matchOn, new TransformRule(matchOn is null ? "parent_key" : "trim", []));
}
