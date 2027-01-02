using NetArchTest.Rules;
using Sprk.Bff.Api.Services.RecordCreation;
using Xunit;

namespace Spaarke.ArchTests;

/// <summary>
/// field-mapping-server-write-path-r1 task 042c fix round 4 (owner decision 2026-11-04, ontology D-204): a Signal, a Decision
/// Record, a Budget Revision and (ISS-028, EB-D-248) a correction row are created only by their writers, and the general create refuses those tables
/// (<see cref="RecordTableRule.CreatedOnlyByItsWriter"/>). So the writers themselves must never reach the general create: if one
/// did, the refusal would stop it. This guard names each writer and proves none of them depends on the general create.
/// </summary>
/// <remarks>
/// <para><b>The writers, named.</b> <c>SignalWriter</c> (Signals), <c>DecisionRecordWriter</c> (Decision Records),
/// <c>ReviseBudgetExecutor</c> (the decision action executor that creates a Budget Revision) and
/// <c>OntologyWriterDataverseClient</c> (the writer identity the Budget Revision is created with), and <c>InvoiceCorrectionService</c> and
/// <c>InvoiceLineDecisionService</c> (the correction rows).</para>
/// <para><b>The general create.</b> <c>RecordCreationService</c> and its request, the in-process child-records route
/// (<c>ChildRecordEndpoints</c>, and <c>DecisionRouteCores</c> whose <c>CreateChildAsync</c> calls it), and the chat
/// <c>dataverse.create_record</c> tool (<c>DataverseCreateRecordHandler</c>).</para>
/// <para><b>Signal.</b> Two scans, so a miss in one is caught by the other. (1) IL: NetArchTest's dependency search over the
/// compiled BFF, for each writer type AND every type nested in it (an async method's body compiles into a nested state
/// machine), so a call through a local, a cast or <c>GetRequiredService&lt;RecordCreationService&gt;()</c> is seen. (2) Source:
/// the writers' files (the Budget Revision executor's class span only, since the other executors in its file do use the
/// general create on purpose) hold none of the general create's names in code text (line comments stripped).</para>
/// <para><b>Limits.</b> A dependency reached only through ANOTHER type the writer calls (a helper that itself creates through
/// the service) is not followed; the writers' behaviour tests (the Budget Revision commit in
/// <c>SecureChildOwnershipAiToolTests.DecisionCommit</c>) cover that path. Enforced by: this guard (ArchTests in CI and the
/// Stop hook). No baseline: there are no violations today.</para>
/// <para><b>Controls.</b> Must fire: a seeded fixture whose async method calls <c>RecordCreationService.CreateAsync</c> (only
/// inside its state machine) is found by the IL scan, and seeded source lines are found by the source scan. Must not fire: a
/// fixture with an async method that never names the general create, and source that only mentions it in a comment.</para>
/// </remarks>
public class WriterOnlyTablesWritersGuardTests
{
    /// <summary>The writers of the tables only their writers create, by full type name.</summary>
    internal static readonly string[] Writers =
    [
        "Sprk.Bff.Api.Services.Signals.SignalWriter",
        "Sprk.Bff.Api.Services.Signals.DecisionRecordWriter",
        "Sprk.Bff.Api.Services.Signals.Actions.ReviseBudgetExecutor",
        "Sprk.Bff.Api.Services.Signals.OntologyWriterDataverseClient",
        // ebilling-r1 ISS-028 (EB-D-248): the two services that write correction rows (and their note); sprk_invoicecorrection is writer-only.
        "Sprk.Bff.Api.Services.Finance.InvoiceCorrectionService",
        "Sprk.Bff.Api.Services.Finance.InvoiceLineDecisionService",
        // spaarke-data-onboarding-r1 task 036b: sprk_importbatch is writer-only too. Its writer, Spaarke.Dataverse.Onboarding.ImportBatchStore,
        // is not listed: it lives in Spaarke.Dataverse, which the BFF references and which cannot reference the BFF, so it cannot reach
        // the general create or update (the project graph is the guard).
    ];

    /// <summary>The general create, by full type name (a dependency on any of these is a route into it).</summary>
    internal static readonly string[] GeneralCreate =
    [
        "Sprk.Bff.Api.Services.RecordCreation.RecordCreationService",
        "Sprk.Bff.Api.Services.RecordCreation.RecordCreationRequest",
        "Sprk.Bff.Api.Api.ChildRecordEndpoints",
        "Sprk.Bff.Api.Services.Signals.Actions.DecisionRouteCores",
        "Sprk.Bff.Api.Services.Ai.Handlers.DataverseCreateRecordHandler",
    ];

    /// <summary>
    /// Task 048 (D-204 extended to updates): the generic update paths, which refuse the three tables
    /// (<c>RecordTableRules.RefuseWriterOnlyTableUpdate</c>), by full type name. A writer's own updates (a Signal's lifecycle and its
    /// Decision Record link, the decision commit, the Budget Revision) must never route through one of them.
    /// </summary>
    internal static readonly string[] GeneralUpdate =
    [
        "Sprk.Bff.Api.Services.Ai.Handlers.DataverseUpdateRecordHandler",
        "Sprk.Bff.Api.Services.Records.RecordUpdateService",
        "Sprk.Bff.Api.Services.Ai.Nodes.UpdateRecordActionCore",
        "Sprk.Bff.Api.Services.Ai.Nodes.UpdateRecordNodeExecutor",
        "Sprk.Bff.Api.Services.Ai.PublicContracts.ActionSeam",
        "Sprk.Bff.Api.Services.Ai.PublicContracts.IActionSeam",
        "Sprk.Bff.Api.Services.Dataverse.DataverseUpdateHandler",
        "Sprk.Bff.Api.Services.Dataverse.IDataverseUpdateHandler",
        "Sprk.Bff.Api.Api.FieldMappings.FieldMappingEndpoints",
        "Sprk.Bff.Api.Services.Ai.TopicRegistryWorkProductPersister",
        // The re-file core (OwnedChildWrite.RefileAsync) asks the same refusal; a writer calling it would be refused.
        "Sprk.Bff.Api.Services.Dataverse.OwnedChildWrite",
    ];

    /// <summary>The writers whose own updates of the three tables the update refusal must leave alone: the writers above, and
    /// the decision commit that drives <c>DecisionRecordWriter</c> and the decision executors.</summary>
    internal static readonly string[] UpdatingWriters =
    [
        .. Writers,
        "Sprk.Bff.Api.Services.Signals.DecisionCommitService",
    ];

    /// <summary>The writers' source: the file, and the class whose span is scanned (null: the whole file).</summary>
    internal static readonly (string File, string? Class)[] WriterSources =
    [
        ("src/server/api/Sprk.Bff.Api/Services/Signals/SignalWriter.cs", null),
        ("src/server/api/Sprk.Bff.Api/Services/Signals/DecisionRecordWriter.cs", null),
        ("src/server/api/Sprk.Bff.Api/Services/Signals/OntologyWriterDataverseClient.cs", null),
        ("src/server/api/Sprk.Bff.Api/Services/Finance/InvoiceCorrectionService.cs", null),
        ("src/server/api/Sprk.Bff.Api/Services/Finance/InvoiceLineDecisionService.cs", null),
        ("src/server/api/Sprk.Bff.Api/Services/Signals/Actions/DecisionActionExecutors.cs", "ReviseBudgetExecutor"),
    ];

    /// <summary>
    /// The typed writers of <c>sprk_processingjob</c>, which is writer-only (uac-r2 access review of spaarke-rules-engine-r1 task 401): the Office
    /// job store and its workers (through <c>IProcessingJobService</c>), the intake run store and the runner core's row store it calls (job type 7) and the rules run recorder (job type 9)
    /// (through <c>IGenericEntityService</c>), and the onboarding stage-run creator (job type 8, spaarke-data-onboarding-r1 task 036b: the only
    /// create of a stage run, through <c>IGenericEntityService</c>; added at the data-onboarding master merge). None may reach a generic create or
    /// update path: the refusal would stop its writes. <c>OfficeService</c> is not listed: it names <c>RecordCreationService</c> for the quick
    /// create of a matter, project or to do, and writes its job only through <c>OfficeJobStatusService</c>. <c>ImportBatchStageRuns</c> (which
    /// adopts and completes a stage run) is not listed: it lives in <c>Spaarke.Dataverse</c>, which this BFF-assembly scan does not read, and that
    /// assembly has no generic record route to reach.
    /// </summary>
    internal static readonly string[] ProcessingJobWriters =
    [
        "Sprk.Bff.Api.Services.Office.OfficeJobStatusService",
        "Sprk.Bff.Api.Services.Intake.IntakeRunStore",
        "Sprk.Bff.Api.Services.Ai.DurableWorkflows.Runner.DurableRunRowStore`1",
        "Sprk.Bff.Api.Services.Ai.DurableWorkflows.Runner.DurableRunStore",
        "Sprk.Bff.Api.Services.Onboarding.OnboardingStageRunCreator",
        "Sprk.Bff.Api.Services.Rules.Evaluation.RunRecorder",
        "Sprk.Bff.Api.Services.Ip.IpProcessingJobStore",
        "Sprk.Bff.Api.Workers.Office.IndexingWorkerHostedService",
        "Sprk.Bff.Api.Workers.Office.ProfileSummaryWorker",
        "Sprk.Bff.Api.Workers.Office.UploadFinalizationWorker",
    ];

    /// <summary>
    /// The typed writer of <c>sprk_rulesimulation</c>, which is writer-only (spaarke-rules-engine-r1 task 413a-2, D4): the recalculation change-set
    /// store, through <c>IGenericEntityService</c> (the row) and <c>StoredFileService</c> (the report). The impact-report writer (task 414) joins
    /// it when it is built.
    /// </summary>
    internal static readonly string[] RuleSimulationWriters =
    [
        "Sprk.Bff.Api.Services.Rules.Recalculation.ChangeSetStore",
    ];

    private static readonly string[] GeneralCreateNames =
        ["RecordCreationService", "RecordCreationRequest", "ChildRecordEndpoints", "DecisionRouteCores", "CreateChildAsync",
         "DataverseCreateRecordHandler"];

    /// <summary>IL: the types in <paramref name="assembly"/> named in <paramref name="writers"/> (or nested in one of them) that
    /// depend on the general create, by the writer they belong to.</summary>
    internal static IReadOnlyList<string> WritersThatDependOnTheGeneralCreate(
        System.Reflection.Assembly assembly, IReadOnlyCollection<string> writers) =>
        WritersThatDependOnAny(assembly, writers, GeneralCreate);

    /// <summary>IL: the types in <paramref name="assembly"/> named in <paramref name="writers"/> (or nested in one of them) that
    /// depend on any of <paramref name="targets"/>, by the writer they belong to.</summary>
    internal static IReadOnlyList<string> WritersThatDependOnAny(
        System.Reflection.Assembly assembly, IReadOnlyCollection<string> writers, string[] targets)
    {
        var dependents = Types.InAssembly(assembly).That().HaveDependencyOnAny(targets).GetTypes();
        return dependents
            .Select(OutermostOf)
            .Where(t => t.FullName is { } name && writers.Contains(name, StringComparer.Ordinal))
            .Select(t => t.FullName!)
            .Distinct(StringComparer.Ordinal)
            .Order(StringComparer.Ordinal)
            .ToList();

        static Type OutermostOf(Type type)
        {
            while (type.DeclaringType is { } outer)
                type = outer;
            return type;
        }
    }

    /// <summary>Source: each line of <paramref name="source"/> (comments stripped; the span of class <paramref name="className"/>
    /// when given) that names the general create.</summary>
    internal static IReadOnlyList<string> GeneralCreateNamesIn(string source, string? className)
    {
        var code = SourceScan.CodeText(source.Replace("\r", string.Empty, StringComparison.Ordinal).Split('\n'));
        var start = 0;
        var end = code.Length;
        if (className is not null)
        {
            var declaration = System.Text.RegularExpressions.Regex.Match(code, @"\bclass\s+" + className + @"\b");
            if (!declaration.Success)
                return [$"class {className} not found: the scan lost its signal"];
            start = declaration.Index;
            var next = System.Text.RegularExpressions.Regex.Match(code[(start + declaration.Length)..],
                @"^(?:public|internal)\s+(?:sealed\s+|abstract\s+|static\s+|partial\s+)*(?:class|record|enum|interface)\s",
                System.Text.RegularExpressions.RegexOptions.Multiline);
            end = next.Success ? start + declaration.Length + next.Index : code.Length;
        }

        var span = code[start..end];
        var hits = new List<string>();
        foreach (var name in GeneralCreateNames)
        {
            foreach (System.Text.RegularExpressions.Match m in System.Text.RegularExpressions.Regex.Matches(span, @"\b" + name + @"\b"))
                hits.Add($"line {SourceScan.LineOf(code, start + m.Index)}: names {name}");
        }

        return hits;
    }

    [Fact(DisplayName = "042c fix round 4 (D-204): the writers of the writer-only tables never depend on the general create (IL)")]
    public void TheWriters_NeverDependOnTheGeneralCreate_IL()
    {
        var bff = typeof(RecordCreationService).Assembly;

        // Non-vacuity: every named writer is a type of the BFF.
        foreach (var writer in Writers)
            Assert.True(bff.GetType(writer) is not null, $"{writer} is not a type of the BFF: the guard lost its signal.");

        var found = WritersThatDependOnTheGeneralCreate(bff, Writers);
        Assert.True(found.Count == 0,
            "A writer-only table (see RecordTableRule.CreatedOnlyByItsWriter) is created only by its writer, and the general create refuses it, "
            + "so a writer may not reach it (owner decision D-204): "
            + string.Join(", ", found));
    }

    [Fact(DisplayName = "048 (D-204, must not fire): the writers and the decision commit never depend on a generic update path, so their own updates are not refused (IL)")]
    public void TheWriters_NeverDependOnTheGenericUpdatePaths_IL()
    {
        var bff = typeof(RecordCreationService).Assembly;

        // Non-vacuity: every named writer and update path is a type of the BFF.
        foreach (var type in UpdatingWriters.Concat(GeneralUpdate))
            Assert.True(bff.GetType(type) is not null, $"{type} is not a type of the BFF: the guard lost its signal.");

        var found = WritersThatDependOnAny(bff, UpdatingWriters, GeneralUpdate);
        Assert.True(found.Count == 0,
            "A writer-only table is changed only by its writer, and the generic update paths refuse it "
            + "(RecordTableRules.RefuseWriterOnlyTableUpdate; owner decision D-204), so a writer may not reach one: "
            + string.Join(", ", found));
    }

    [Fact(DisplayName = "048 control (must fire / must not fire): a seeded dependency on a generic update path is found; a clean writer is not")]
    public void Control_ASeededDependencyOnAGenericUpdatePath_IsFound()
    {
        var tests = typeof(WriterOnlyTablesWritersGuardTests).Assembly;

        Assert.Equal([typeof(WriterGuardSeededUpdateFixture).FullName!],
            WritersThatDependOnAny(tests,
                [typeof(WriterGuardSeededUpdateFixture).FullName!, typeof(WriterGuardCleanFixture).FullName!], GeneralUpdate));
    }

    [Fact(DisplayName = "401 access review (must not fire): the typed writers of sprk_processingjob never depend on a generic create or update path, and the table they write is the writer-only one")]
    public void TheProcessingJobWriters_NeverDependOnAGenericPath_AndWriteTheWriterOnlyTable()
    {
        var bff = typeof(RecordCreationService).Assembly;

        // Non-vacuity: every writer is a type of the BFF, and each writes the table the registry refuses to every generic path.
        foreach (var writer in ProcessingJobWriters)
            Assert.True(bff.GetType(writer) is not null, $"{writer} is not a type of the BFF: the guard lost its signal.");
        foreach (var table in new[]
        {
            Sprk.Bff.Api.Services.Intake.IntakeRunStore.RunEntity,
            Sprk.Bff.Api.Services.Rules.Evaluation.RunRecorder.RunEntity,
            Sprk.Bff.Api.Api.ExternalAccess.WorkforceRoleCeilingGate.ProcessingJobTable,
        })
        {
            Assert.Equal("sprk_processingjob", table);
            Assert.NotNull(RecordTableRules.RefuseWriterOnlyTableUpdate(table));
            Assert.NotNull(RecordTableRules.RefuseWriterOnlyTableDelete(table));
            Assert.True(RecordTableRules.Find(table)!.GenericCreateRefused);
        }

        var found = WritersThatDependOnAny(bff, ProcessingJobWriters, [.. GeneralCreate, .. GeneralUpdate]);
        Assert.True(found.Count == 0,
            "sprk_processingjob is writer-only (RecordTableRule.CreatedOnlyByItsWriter): its typed writers write through IProcessingJobService or "
            + "IGenericEntityService, which ask no generic refusal. One that reached a generic path would be refused: "
            + string.Join(", ", found));
    }

    [Fact(DisplayName = "413a-2 D4 (must not fire): the typed writer of sprk_rulesimulation never depends on a generic create or update path, and the table it writes is the writer-only one")]
    public void TheRuleSimulationWriters_NeverDependOnAGenericPath_AndWriteTheWriterOnlyTable()
    {
        var bff = typeof(RecordCreationService).Assembly;

        foreach (var writer in RuleSimulationWriters)
            Assert.True(bff.GetType(writer) is not null, $"{writer} is not a type of the BFF: the guard lost its signal.");
        foreach (var table in new[]
        {
            Sprk.Bff.Api.Services.Rules.Recalculation.ChangeSetStore.Table,
            Sprk.Bff.Api.Services.Finance.Files.StoredFileSchema.RuleSimulationTable,
        })
        {
            Assert.Equal("sprk_rulesimulation", table);
            Assert.NotNull(RecordTableRules.RefuseWriterOnlyTableUpdate(table));
            Assert.NotNull(RecordTableRules.RefuseWriterOnlyTableDelete(table));
            Assert.True(RecordTableRules.Find(table)!.GenericCreateRefused);
        }

        var found = WritersThatDependOnAny(bff, RuleSimulationWriters, [.. GeneralCreate, .. GeneralUpdate]);
        Assert.True(found.Count == 0,
            "sprk_rulesimulation is writer-only (RecordTableRule.CreatedOnlyByItsWriter): its typed writer writes through IGenericEntityService "
            + "and StoredFileService, which ask no generic refusal. One that reached a generic path would be refused: " + string.Join(", ", found));
    }

    [Fact(DisplayName = "412 (must not fire): the reminder store never depends on a generic create or update path, and the table it writes is writer-only")]
    public void TheReminderStore_NeverDependsOnAGenericPath_AndWritesTheWriterOnlyTable()
    {
        const string table = Sprk.Bff.Api.Services.Rules.Sweeps.Reminder.ReminderStore.Table;
        Assert.NotNull(RecordTableRules.RefuseWriterOnlyTableUpdate(table));
        Assert.NotNull(RecordTableRules.RefuseWriterOnlyTableDelete(table));
        Assert.True(RecordTableRules.Find(table)!.GenericCreateRefused);

        var found = WritersThatDependOnAny(typeof(RecordCreationService).Assembly,
            [typeof(Sprk.Bff.Api.Services.Rules.Sweeps.Reminder.ReminderStore).FullName!], [.. GeneralCreate, .. GeneralUpdate]);
        Assert.True(found.Count == 0, "sprk_docketreminder is writer-only (RecordTableRule.CreatedOnlyByItsWriter): " + string.Join(", ", found));
    }

    [Fact(DisplayName = "405l (must not fire): the renewal check's store never depends on a generic create or update path, and the table it writes is writer-only")]
    public void TheRenewalCheckStore_NeverDependsOnAGenericPath_AndWritesTheWriterOnlyTable()
    {
        const string table = Sprk.Bff.Api.Services.Rules.Sweeps.RenewalCheck.RenewalCheckColumns.Table;
        Assert.NotNull(RecordTableRules.RefuseWriterOnlyTableUpdate(table));
        Assert.NotNull(RecordTableRules.RefuseWriterOnlyTableDelete(table));
        Assert.True(RecordTableRules.Find(table)!.GenericCreateRefused);

        var found = WritersThatDependOnAny(typeof(RecordCreationService).Assembly,
            [typeof(Sprk.Bff.Api.Services.Rules.Sweeps.RenewalCheck.RenewalCheckStore).FullName!], [.. GeneralCreate, .. GeneralUpdate]);
        Assert.True(found.Count == 0, "sprk_renewalcheck is writer-only (RecordTableRule.CreatedOnlyByItsWriter): " + string.Join(", ", found));
    }

    /// <summary>The one writer of <c>sprk_notificationoutbox</c>, which is writer-only (see #4168): it creates and dismisses rows through
    /// <c>IGenericEntityService</c>, the app-only connection, which asks no generic refusal.</summary>
    internal static readonly string[] NotificationOutboxWriters = ["Sprk.Bff.Api.Services.Notifications.OutboxService"];

    [Fact(DisplayName = "#4168 (must not fire): the notification outbox's writer never depends on a generic create or update path, and the table it writes is writer-only")]
    public void TheNotificationOutboxWriter_NeverDependsOnAGenericPath_AndWritesTheWriterOnlyTable()
    {
        var bff = typeof(RecordCreationService).Assembly;

        // Non-vacuity: the writer is a type of the BFF, and the registry refuses its table to every generic path.
        foreach (var writer in NotificationOutboxWriters)
            Assert.True(bff.GetType(writer) is not null, $"{writer} is not a type of the BFF: the guard lost its signal.");
        Assert.NotNull(RecordTableRules.RefuseWriterOnlyTableUpdate("sprk_notificationoutbox"));
        Assert.NotNull(RecordTableRules.RefuseWriterOnlyTableDelete("sprk_notificationoutbox"));
        Assert.True(RecordTableRules.Find("sprk_notificationoutbox")!.GenericCreateRefused);

        var found = WritersThatDependOnAny(bff, NotificationOutboxWriters, [.. GeneralCreate, .. GeneralUpdate]);
        Assert.True(found.Count == 0,
            "sprk_notificationoutbox is writer-only (RecordTableRule.CreatedOnlyByItsWriter): OutboxService writes it through IGenericEntityService, "
            + "which asks no generic refusal. A writer that reached a generic path would be refused: " + string.Join(", ", found));
    }

    [Fact(DisplayName = "042c fix round 4 (D-204): the writers' source never names the general create")]
    public void TheWriters_NeverNameTheGeneralCreate_Source()
    {
        var problems = new List<string>();
        foreach (var (file, className) in WriterSources)
        {
            var path = Path.Combine(SourceScan.RepoRoot, file.Replace('/', Path.DirectorySeparatorChar));
            Assert.True(File.Exists(path), $"{file} does not exist: the guard lost its signal.");
            problems.AddRange(GeneralCreateNamesIn(File.ReadAllText(path), className).Select(p => $"{file}: {p}"));
        }

        Assert.True(problems.Count == 0,
            "The writers of the tables only their writers create may not name the general create:\n" + string.Join("\n", problems));
    }

    [Fact(DisplayName = "042c fix round 4 control (must fire): a seeded call of RecordCreationService inside an async method is found")]
    public void Control_ASeededCallOfTheGeneralCreate_IsFound()
    {
        var tests = typeof(WriterOnlyTablesWritersGuardTests).Assembly;

        Assert.Equal([typeof(WriterGuardSeededFixture).FullName!],
            WritersThatDependOnTheGeneralCreate(tests, [typeof(WriterGuardSeededFixture).FullName!, typeof(WriterGuardCleanFixture).FullName!]));

        Assert.Single(GeneralCreateNamesIn("""
            public sealed class W
            {
                private async Task M(object s) => await ((RecordCreationService)s).CreateAsync(null!, null!, default);
            }
            """, null));
        Assert.Single(GeneralCreateNamesIn("""
            public sealed class ReviseBudgetExecutor
            {
                private Task M(HttpContext h, DecisionRouteCores c) => Task.CompletedTask;
            }
            public sealed class CreateBudgetExecutor { }
            """, "ReviseBudgetExecutor"));
    }

    [Fact(DisplayName = "042c fix round 4 control (must not fire): a writer that never names the general create, and a comment, are not flagged")]
    public void Control_AWriterThatNeverNamesTheGeneralCreate_IsNotFound()
    {
        var tests = typeof(WriterOnlyTablesWritersGuardTests).Assembly;

        Assert.Empty(WritersThatDependOnTheGeneralCreate(tests, [typeof(WriterGuardCleanFixture).FullName!]));

        Assert.Empty(GeneralCreateNamesIn("""
            public sealed class ReviseBudgetExecutor
            {
                // never through RecordCreationService
                private Task M() => Task.CompletedTask;
            }
            public sealed class CreateBudgetExecutor
            {
                private Task N(DecisionRouteCores c) => c.CreateChildAsync(null!, "sprk_budget", default, default);
            }
            """, "ReviseBudgetExecutor"));
    }
}

/// <summary>Must-fire fixture: the general create is named only inside an async method's body (its state machine).</summary>
internal sealed class WriterGuardSeededFixture
{
    private readonly object _service = new();

    internal async Task<bool> WriteAsync() =>
        (await ((RecordCreationService)_service).CreateAsync(null!, null!, CancellationToken.None)).Succeeded;
}

/// <summary>Must-fire fixture (task 048): a generic update path is named only inside an async method's body (its state machine).</summary>
internal sealed class WriterGuardSeededUpdateFixture
{
    private readonly object _handler = new();

    internal async Task WriteAsync() =>
        await ((Sprk.Bff.Api.Services.Dataverse.IDataverseUpdateHandler)_handler).UpdateAsync(
            "sprk_signal", Guid.Empty, new Dictionary<string, object?>(), Sprk.Bff.Api.Services.Dataverse.ConcurrencyMode.None, 1, CancellationToken.None);
}

/// <summary>Must-not-fire fixture: an async writer that never names the general create.</summary>
internal sealed class WriterGuardCleanFixture
{
    internal async Task<int> WriteAsync()
    {
        await Task.Yield();
        return 1;
    }
}
