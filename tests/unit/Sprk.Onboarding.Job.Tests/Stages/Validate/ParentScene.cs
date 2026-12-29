using System.Text;
using System.Text.Json.Nodes;
using FluentAssertions;
using Microsoft.Extensions.Options;
using Spaarke.Dataverse.Invariants;
using Sprk.Onboarding.Job.Mapping;
using Sprk.Onboarding.Job.Registry;
using Sprk.Onboarding.Job.Stages.Extract;
using Sprk.Onboarding.Job.Stages.Map;
using Sprk.Onboarding.Job.Stages.Validate;
using Sprk.Onboarding.Job.Stages.Validate.Checks;
using Sprk.Onboarding.Job.Tests.Mapping.CodeLists;
using Sprk.Onboarding.Job.Tests.Staging;

namespace Sprk.Onboarding.Job.Tests.Stages.Validate;

/// <summary>
/// The mapped rows of several tables, the records Dataverse has, and the two checks of keys and parents run over them as the stage runs them,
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
            Parent("events", "sprk_regardingmatter", "matters"), Parent("events", "sprk_regardingevent", "events"),
            Parent("events", "sprk_regardingcommunication", "messages"), Parent("hearings", "sprk_regardingmatter", "matters", "sprk_mattername"),
            Parent("messages", "sprk_regardingmatter", "matters"), Parent("messages", "sprk_regardingevent", "events"),
            Parent("documents", "sprk_matter", "matters"), Parent("documents", "sprk_relatedevent", "events"),
        ],
    };

    private readonly List<(string Table, Dictionary<string, object?>[] Rows)> _tables = [];
    private readonly TestLogs _logs = new();

    public StoredParents Records { get; } = new();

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
            MappedRowsFixture.Batch, Mapping,
            new MappingSummary
            {
                MapRunId = MappedRowsFixture.MapRun,
                ExtractRunId = MappedRowsFixture.ExtractRun,
                MappingVersion = 3,
                MappingHash = MappedRowsFixture.Hash,
                Tables = counts,
            },
            new ExtractSummary { RunId = MappedRowsFixture.ExtractRun, MappingVersion = 3, Sets = [] }, new JsonObject());
        var reader = new MappedRowReader(Staging);
        var indexes = HashOf is null ? new KeyIndexes(reader) : new KeyIndexes(reader) { HashOf = HashOf };
        var records = Answers = new ParentRecords(
            new ReadOnlyDataverse { Reads = Records.Answer }, Microsoft.Extensions.Options.Options.Create(Options), _logs.For<ParentRecords>());
        await using var csv = new RowsCsv(Staging, MappedRowsFixture.Batch);
        Findings = new ValidationFindings(csv, context.Tables, AllOrNothing);
        IValidationCheck[] checks = [new ReferentialCheck(indexes, records, reader, Descriptors), new SourceKeyCheck(indexes, reader)];
        foreach (var check in checks)
        {
            var result = await check.CheckAsync(context, finding => Findings.AddAsync(check.SectionName, finding, default), default);
            result.Blocks.Should().BeFalse("whether a rejected row blocks is a matter of its table");
            Findings.Sections[check.SectionName] = result.Content;
        }

        foreach (var finding in Later)
        {
            await Findings.AddAsync("later", finding, default);
        }

        await new ParentCascade(indexes, records, reader, Descriptors, _logs.For<ParentCascade>())
            .RejectChildrenAsync(Guid.Empty, context, Findings, default);
        var stored = Staging.Inner.Stored($"{MappedRowsFixture.Batch:D}/reports/{(await csv.WriteAsync(default)).File.Name}")!;
        Lines = [.. Encoding.UTF8.GetString(stored).Split('\n', StringSplitOptions.RemoveEmptyEntries)[1..].Select(line => line.Replace("\",\"", " ").Trim('"'))];
        return this;
    }

    /// <summary>How often the rows of <paramref name="table"/> were read from the first part on.</summary>
    public int PassesOver(string table) => Staging.RowReads.Count(read => read.Part == 0 && read.Table.EndsWith($"_{table}", StringComparison.Ordinal));

    /// <summary>The rejected rows as "table:source row number over the parts".</summary>
    public IEnumerable<string> Rejected => _tables.SelectMany(table => Findings.Rejected(table.Table)
        .Select(position => (position.Part * (long)RowsPerPart) + position.RowNumber).Order().Select(row => $"{table.Table}:{row}"));

    private static MappingRelationship Parent(string entity, string lookup, string parent, string? matchOn = null) =>
        new(entity, lookup, parent, matchOn, new TransformRule(matchOn is null ? "parent_key" : "trim", []));
}
