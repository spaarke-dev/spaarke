using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Xrm.Sdk;
using Spaarke.Dataverse;
using Spaarke.Dataverse.Onboarding;
using Sprk.Onboarding.Job.Mapping.Versioning;
using Sprk.Onboarding.Job.Sources;
using Sprk.Onboarding.Job.Stages.Extract;
using Sprk.Onboarding.Job.Staging;
using Sprk.Onboarding.Job.Tests.Mapping;
using Sprk.Onboarding.Job.Tests.Sources;
using Sprk.Onboarding.Job.Tests.Staging;

namespace Sprk.Onboarding.Job.Tests.Stages;

/// <summary>
/// One batch with its source files, its mapping and its runs, and the job run against it as the command line starts it. Dataverse, the
/// staging container and the source files are in memory; everything else is the job's own. All data is synthetic.
/// </summary>
internal sealed class StageFixture : IDisposable
{
    public static readonly Guid BatchId = Guid.Parse(InMemorySourceFiles.Location.Split('/')[0]);
    public static readonly Guid Person = Guid.Parse("03100000-0000-4000-8000-0000000000a1");
    public static readonly Guid OtherId = Guid.Parse("03100000-0000-4000-8000-0000000000ff");
    private const string Customer = "acme";

    private readonly MappingFixture _mappings = new();

    public OnboardingTables Tables { get; } = new();

    public HookedStagingStore Staging { get; } = new();

    public InMemorySourceFiles Files { get; } = new();

    public TestLogs Logs { get; } = new();

    public Dictionary<string, string?> Settings { get; } = new()
    {
        ["Dataverse:ServiceUrl"] = "https://stamp.crm.example.invalid",
        ["AZURE_CLIENT_ID"] = "22222222-2222-2222-2222-222222222222",
        ["Staging:BlobEndpoint"] = "https://stamp.blob.core.windows.net",
        ["Staging:Container"] = "onboarding-staging",
    };

    public ExtractReader Reader => new(Staging);

    public StageFixture()
    {
        var batch = new Entity(OnboardingTables.Batches, BatchId)
        {
            ["sprk_batchstatus"] = new OptionSetValue((int)ImportBatchStatus.Staged),
            ["sprk_statuschangedon"] = new DateTime(2026, 12, 1, 8, 0, 0, DateTimeKind.Utc),
            ["sprk_stagedby"] = new EntityReference("systemuser", Person),
            ["sprk_customerid"] = Customer,
            ["sprk_sourcesystem"] = "legacy-ipms",
        };
        Tables.Add(batch);
    }

    /// <summary>A fixture with a CSV mapping and two files; one row of the second cannot be read.</summary>
    public static async Task<StageFixture> WithSourceAsync()
    {
        var fixture = new StageFixture();
        await fixture.SaveMappingAsync("csv");
        fixture.Files.Add("CASES.csv", "CASE_ID,TITLE\n1,Zebra-Title\n2,\n3,Yak-Title\n");
        fixture.Files.Add("CLIENTS.csv", "CLIENT_ID,NAME,UNUSED\n10,Walrus-Name,x\n11,Vole-Name\n12,Newt-Name,y\n");
        return fixture;
    }

    public Task SaveMappingAsync(string format) =>
        SaveDefinitionAsync($"""
            mapping:
              name: Sample practice
              source: {"{"} system: legacy-ipms, format: {format} {"}"}
              entities:
                clients:
                  table: sprk_organization
                  source: CLIENTS
                  fields:
                    sprk_sourceid: {"{"} fn: source_key, args: [CLIENT_ID] {"}"}
            """);

    /// <summary>Saves the next version of the customer's mapping.</summary>
    public async Task SaveDefinitionAsync(string definition)
    {
        var store = new MappingVersionStore(Staging.Inner, _mappings.Loader, NullLogger<MappingVersionStore>.Instance);
        var saved = await store.SaveAsync(Customer, new MappingFiles(definition, new Dictionary<string, string>()));
        if (saved.Version is null)
        {
            throw new InvalidOperationException(string.Join("; ", saved.Errors));
        }
    }

    /// <summary>Stores <paramref name="definition"/> as version <paramref name="version"/> without loading it, as an earlier release could have.</summary>
    public Task StoreVersionAsync(int version, string definition) => Staging.Inner.AppendLedgerEntryAsync(
        MappingVersionStore.HistoryIdFor(Customer, "legacy-ipms"),
        "mapping_versions",
        FormattableString.Invariant($"v{version:D9}"),
        BinaryData.FromObjectAsJson(new MappingVersion
        {
            Version = version,
            Hash = new string('0', 64),
            Files = new MappingFiles(definition, new Dictionary<string, string>()),
            Changes = [],
            Content = new Dictionary<string, string>(),
        }));

    /// <summary>A queued run, as the BFF creates one: the next attempt of the batch and stage.</summary>
    public Guid Queue(string stage, Guid? batch = null)
    {
        var attempt = 1;
        while (Tables.Holds(OnboardingTables.Runs, ImportBatchStageRuns.RunIdFor(batch ?? BatchId, stage, attempt)))
        {
            attempt++;
        }

        var id = ImportBatchStageRuns.RunIdFor(batch ?? BatchId, stage, attempt);
        var run = new Entity(OnboardingTables.Runs, id)
        {
            ["sprk_jobtype"] = new OptionSetValue(8),
            ["sprk_status"] = new OptionSetValue(0),
            ["sprk_importbatch"] = new EntityReference(OnboardingTables.Batches, batch ?? BatchId),
            ["sprk_currentstage"] = stage,
            ["sprk_idempotencykey"] = ImportBatchStageRuns.IdempotencyKeyFor(batch ?? BatchId, stage, attempt),
            ["sprk_createdbyperson"] = new EntityReference("systemuser", Person),
            ["sprk_initiatedby"] = new EntityReference("systemuser", OtherId),
        };
        Tables.Add(run);
        return id;
    }

    public void SetStatus(ImportBatchStatus status) =>
        Tables.Change(OnboardingTables.Batches, BatchId, ("sprk_batchstatus", new OptionSetValue((int)status)));

    public ImportBatchStatus Status => (ImportBatchStatus)Tables[OnboardingTables.Batches, BatchId].GetAttributeValue<OptionSetValue>("sprk_batchstatus").Value;

    /// <summary>The run's status and failure code.</summary>
    public (int Status, string? Code) Run(Guid id)
    {
        var run = Tables[OnboardingTables.Runs, id];
        return (run.GetAttributeValue<OptionSetValue>("sprk_status").Value, run.GetAttributeValue<string>("sprk_errorcode"));
    }

    /// <summary>Runs the job for the batch and returns its exit code.</summary>
    public Task<int> JobAsync(string stage, Guid run, Action<IServiceCollection>? register = null) => JobAsync(stage, run.ToString(), register);

    public Task<int> JobAsync(string stage, string correlationId, Action<IServiceCollection>? register = null) =>
        JobRunner.RunAsync(
            ["--stage", stage, "--batch", BatchId.ToString(), "--correlation-id", correlationId],
            services =>
            {
                services.AddLogging(logging => logging.ClearProviders().AddProvider(Logs));
                services.AddSingleton<IGenericEntityService>(Tables);
                services.AddSingleton<ISourceFiles>(Files);
                services.AddSingleton<TimeProvider>(new FixedTime());
                services.AddSingleton<IStagingStore>(sp =>
                {
                    Staging.StopHost = sp.GetRequiredService<IHostApplicationLifetime>().StopApplication;
                    return Staging;
                });
                register?.Invoke(services);
            },
            Settings,
            new StringWriter());

    public Task<IReadOnlyList<string>> RawTablesAsync() => Staging.Inner.ListTablesAsync(BatchId, StagingArea.Raw);

    public Task<ExtractSummary?> SummaryAsync() => Reader.ReadSummaryAsync(BatchId, CancellationToken.None);

    /// <summary>Every staged row of the batch's summary, by set key.</summary>
    public async Task<Dictionary<string, List<ExtractedRow>>> RowsAsync()
    {
        var summary = (await SummaryAsync())!;
        var rows = new Dictionary<string, List<ExtractedRow>>();
        foreach (var set in summary.Sets)
        {
            rows[set.Key] = await Reader.ReadRowsAsync(BatchId, summary, set, CancellationToken.None).ToListAsync();
        }

        return rows;
    }

    public void Dispose() => _mappings.Dispose();

    /// <summary>All moves fall into one second, so only what the store writes can tell them apart.</summary>
    private sealed class FixedTime : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => new(2026, 12, 26, 9, 30, 15, 700, TimeSpan.Zero);
    }
}

/// <summary>The in-memory staging store, with a record of each write to it and a hook at the points a test acts in between.</summary>
internal sealed class HookedStagingStore : IStagingStore
{
    public InMemoryStagingStore Inner { get; } = new();

    /// <summary>Stops the host of the run that uses the store.</summary>
    public Action? StopHost { get; set; }

    /// <summary>Every write through the stages: rows, reports and removals.</summary>
    public List<string> Writes { get; } = [];

    /// <summary>The part asked for by each read of rows.</summary>
    public List<(string Table, int? Part)> RowReads { get; } = [];

    /// <summary>The entry asked for by each ledger read; null for a read of every entry.</summary>
    public List<string?> LedgerReads { get; } = [];

    /// <summary>Runs once, when the ledger is read.</summary>
    public Action? OnLedgerRead { get; set; }

    /// <summary>Runs once, when the raw tables are listed.</summary>
    public Func<Task>? OnList { get; set; }

    /// <summary>Runs once, when the second table's rows are about to be written.</summary>
    public Func<Task>? OnSecondTable { get; set; }

    /// <summary>Runs once, after a report was written.</summary>
    public Func<Task>? AfterReport { get; set; }

    /// <summary>A report whose write fails.</summary>
    public StagingReportName? Unwritable { get; set; }

    /// <summary>A report that a read does not find.</summary>
    public StagingReportName? Missing { get; set; }

    private readonly HashSet<string> _tables = [];

    public async Task<long> WriteRowsAsync(
        Guid batchId, StagingArea area, string table, int part, IAsyncEnumerable<IReadOnlyDictionary<string, object?>> rows, bool overwrite = false, CancellationToken ct = default)
    {
        Writes.Add($"rows {area} {table} {part}");
        if (_tables.Add(table) && _tables.Count > 1)
        {
            (var hook, OnSecondTable) = (OnSecondTable, null);
            await (hook?.Invoke() ?? Task.CompletedTask);
        }

        return await Inner.WriteRowsAsync(batchId, area, table, part, rows, overwrite, ct);
    }

    public async Task<IReadOnlyList<string>> ListTablesAsync(Guid batchId, StagingArea area, CancellationToken ct = default)
    {
        (var hook, OnList) = (OnList, null);
        await (hook?.Invoke() ?? Task.CompletedTask);
        return await Inner.ListTablesAsync(batchId, area, ct);
    }

    public async Task PutReportAsync(Guid batchId, StagingReportName name, BinaryData content, bool overwrite = false, CancellationToken ct = default)
    {
        Writes.Add($"report {name}");
        if (name == Unwritable)
        {
            throw new InvalidOperationException("The store refuses 'CASES.csv'.");
        }

        await Inner.PutReportAsync(batchId, name, content, overwrite, ct);
        (var hook, AfterReport) = (AfterReport, null);
        await (hook?.Invoke() ?? Task.CompletedTask);
    }

    /// <summary>Removals are listed when there was something to remove, so that the order of an ordinary extract stays readable.</summary>
    public async Task RemoveReportAsync(Guid batchId, StagingReportName name, CancellationToken ct = default)
    {
        if (await Inner.GetReportAsync(batchId, name, ct) is not null)
        {
            Writes.Add($"remove report {name}");
        }

        if (Unwritable == name)
        {
            throw new InvalidOperationException("The report cannot be removed.");
        }

        await Inner.RemoveReportAsync(batchId, name, ct);
    }

    public Task<string> PutValidationReportAsync(Guid batchId, BinaryData content, CancellationToken ct = default)
    {
        Writes.Add("validation report");
        return Inner.PutValidationReportAsync(batchId, content, ct);
    }

    public Task<string> PutPairsFileAsync(Guid batchId, BinaryData content, CancellationToken ct = default)
    {
        Writes.Add("pairs file");
        return Inner.PutPairsFileAsync(batchId, content, ct);
    }

    public Task<StagedTextFile> PutTextFileAsync(Guid batchId, Func<Stream, CancellationToken, Task> write, CancellationToken ct = default)
    {
        Writes.Add("text file");
        return Inner.PutTextFileAsync(batchId, write, ct);
    }

    public Task RemoveRawTableAsync(Guid batchId, string table, CancellationToken ct = default)
    {
        Writes.Add($"remove {table}");
        return Inner.RemoveRawTableAsync(batchId, table, ct);
    }

    public IAsyncEnumerable<IReadOnlyDictionary<string, object?>> ReadRowsAsync(Guid batchId, StagingArea area, string table, int? part = null, CancellationToken ct = default)
    {
        RowReads.Add((table, part));
        return Inner.ReadRowsAsync(batchId, area, table, part, ct);
    }

    public Task<BinaryData?> GetReportAsync(Guid batchId, StagingReportName name, CancellationToken ct = default) =>
        name == Missing ? Task.FromResult<BinaryData?>(null) : Inner.GetReportAsync(batchId, name, ct);

    public Task<bool> AppendLedgerEntryAsync(Guid batchId, string table, string chunkId, BinaryData entry, CancellationToken ct = default) =>
        throw new InvalidOperationException("The stages write no ledger entry.");

    public IAsyncEnumerable<StagingLedgerEntry> ReadLedgerAsync(Guid batchId, string table, string? chunkId = null, CancellationToken ct = default)
    {
        LedgerReads.Add(chunkId);
        (var hook, OnLedgerRead) = (OnLedgerRead, null);
        hook?.Invoke();
        return Inner.ReadLedgerAsync(batchId, table, chunkId, ct);
    }
}
