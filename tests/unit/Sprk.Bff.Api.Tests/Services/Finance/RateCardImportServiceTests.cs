using FluentAssertions;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Query;
using Moq;
using Spaarke.Dataverse;
using Sprk.Bff.Api.Services.Dataverse;
using Sprk.Bff.Api.Services.Finance;
using Sprk.Bff.Api.Services.Finance.Files;
using Sprk.Bff.Api.Services.Finance.Procedures;
using Sprk.Bff.Api.Tests.Finance.Files;
using Sprk.Bff.Api.Tests.TestInfrastructure;
using Xunit;

namespace Sprk.Bff.Api.Tests.Services.Finance;

/// <summary>
/// <see cref="RateCardImportService"/> (ebilling-r1 task 078, FR-29 / FR-08): the template, the all-or-nothing import, the overlap rule at
/// import and at publish, and the Draft-to-Published move.
/// </summary>
/// <remarks>
/// Maintain-class (ADR-038): the guarantees admins and the rules (046, 071, 072) rely on — an invalid row writes nothing (no record, no
/// file), nothing is Published or Approved before publish, overlap is refused twice, and the source workbook becomes the Procedure Version's
/// source file (task 116) after the rows, a refused or failed file write removing them. Dataverse is substituted at its narrow seam; the file
/// store is the REAL <see cref="StoredFileService"/> over its fakes; the parser, the validator and the orchestration are real.
/// </remarks>
public sealed class RateCardImportServiceTests
{
    internal static readonly Guid FirmId = Guid.NewGuid();
    internal static readonly Guid ProcedureId = Guid.NewGuid();
    internal static readonly Guid VersionId = Guid.NewGuid();
    private static readonly Guid TeamId = Guid.NewGuid();
    internal static readonly Guid UsdId = Guid.NewGuid();
    private static readonly Guid CallerOid = Guid.NewGuid();

    /// <summary>#4482: the systemuser a publish is asked by.</summary>
    internal static readonly Guid Person = Guid.NewGuid();
    private static readonly StoredFileParent VersionParent = new(StoredFileParentKind.ProcedureVersion, VersionId);

    // ── Workbook helpers (rows are positional per RateCardWorkbook's column order) ──

    internal static object?[] Tk(string? name, string? classification = "Partner", string? from = "2026-01-01", string? to = "2026-12-31", string? email = null) =>
        new object?[] { name, classification, from, to, email };

    internal static object?[] Rate(string? timekeeper, string? classification, string? approved = "800", string? rack = "1000",
        string? currency = "USD", string? from = "2026-01-01", string? to = "2026-12-31") =>
        new object?[] { timekeeper, classification, approved, rack, currency, from, to };

    internal static byte[] Workbook(object?[][] timekeepers, object?[][] rates) => RateCardWorkbook.Build(timekeepers, rates);

    internal static byte[] ValidWorkbook() => Workbook(
        new[] { Tk("Jane Doe"), Tk("John Roe", "Associate") },
        new[] { Rate("Jane Doe", null), Rate("John Roe", null, "500", "600"), Rate(null, "Paralegal", "200", "250") });

    // ── Harness ──

    internal sealed class Harness
    {
        public readonly Mock<IGenericEntityService> Entities = new();
        public readonly Mock<IRecordOwnershipResolver> Ownership = new();

        /// <summary>Task 116: the REAL file store over its fakes; the caller holds Write on <see cref="VersionId"/> unless a test says otherwise.</summary>
        public readonly StoredFileRig Files;

        public readonly Dictionary<string, List<Entity>> Rows = new();
        public readonly List<Entity> Created = new();
        public readonly List<(string Entity, Guid Id)> Deleted = new();
        public readonly List<(string Entity, Guid Id, Dictionary<string, object> Fields)> Updated = new();
        public readonly List<(string Entity, List<(Guid id, Dictionary<string, object> fields)> Updates)> BulkUpdated = new();
        public readonly List<RecordOwnershipContext> OwnerContexts = new();
        public Func<Entity, bool>? FailCreateWhen;
        public Exception CreateFailure = new InvalidOperationException("simulated Dataverse failure");
        public RecordOwnerResolution OwnerAnswer = RecordOwnerResolution.Owned(TeamId);

        /// <summary>Rows created plus every file store write (row writes and blobs).</summary>
        public int CreatedWrites => Created.Count + Files.Dataverse.Writes + Files.Gateway.Names.Count;

        /// <summary>The version's stored-file rows, by status.</summary>
        public IEnumerable<Entity> FilesWith(StoredFileStatus status) =>
            Files.Dataverse.Rows.Values.Where(r => r.GetAttributeValue<OptionSetValue>(StoredFileSchema.Status)?.Value == (int)status);

        public Harness(bool storeConfigured = true)
        {
            Files = new StoredFileRig(configured: storeConfigured);
            Files.GrantVersion(VersionId, ProcedureId, AccessRights.Read | AccessRights.Write);
            Seed(new Entity("sprk_organization", FirmId));
            Seed(ProcedureRow(ProcedureId, ProcedureType.RateCard, FirmId), VersionRow(VersionId, ProcedureId, ProcedureEntity.VersionStatusDraft));
            Seed(Currency("USD", UsdId), Currency("EUR", Guid.NewGuid()));

            Ownership.Setup(o => o.ResolveOwnerAsync(It.IsAny<RecordOwnershipContext>(), It.IsAny<CancellationToken>()))
                .ReturnsAsync((RecordOwnershipContext c, CancellationToken _) =>
                {
                    OwnerContexts.Add(c);
                    return OwnerAnswer;
                });

            Entities.Setup(e => e.RetrieveMultipleAsync(It.IsAny<QueryExpression>(), It.IsAny<CancellationToken>()))
                .ReturnsAsync((QueryExpression q, CancellationToken _) => Query(q));
            Entities.Setup(e => e.CreateAsync(It.IsAny<Entity>(), It.IsAny<CancellationToken>()))
                .ReturnsAsync((Entity entity, CancellationToken _) =>
                {
                    if (FailCreateWhen?.Invoke(entity) == true)
                    {
                        throw CreateFailure;
                    }

                    entity.Id = Guid.NewGuid();
                    Created.Add(entity);
                    Seed(entity);
                    return entity.Id;
                });
            Entities.Setup(e => e.DeleteAsync(It.IsAny<string>(), It.IsAny<Guid>(), It.IsAny<CancellationToken>()))
                .Callback((string entity, Guid id, CancellationToken _) =>
                {
                    Deleted.Add((entity, id));
                    Rows.GetValueOrDefault(entity)?.RemoveAll(r => r.Id == id);
                })
                .Returns(Task.CompletedTask);
            Entities.Setup(e => e.UpdateAsync(It.IsAny<string>(), It.IsAny<Guid>(), It.IsAny<Dictionary<string, object>>(), It.IsAny<CancellationToken>()))
                .Returns((string entity, Guid id, Dictionary<string, object> fields, CancellationToken token) =>
                {
                    token.ThrowIfCancellationRequested();
                    if (UpdateIsLost)
                    {
                        throw new TimeoutException("simulated: the update did not reach Dataverse");
                    }

                    Updated.Add((entity, id, fields));
                    var row = Rows[entity].Single(r => r.Id == id);
                    foreach (var (column, value) in fields)
                    {
                        row[column] = value;
                    }

                    row.RowVersion += "1";
                    AfterUpdate?.Invoke(row);
                    return Task.CompletedTask;
                });
            Entities.Setup(e => e.UpdateIfRowVersionMatchesAsync(
                    It.IsAny<string>(), It.IsAny<Guid>(), It.IsAny<string>(), It.IsAny<Dictionary<string, object>>(), It.IsAny<CancellationToken>()))
                .Returns((string entity, Guid id, string rowVersion, Dictionary<string, object> fields, CancellationToken _) =>
                {
                    BeforeConditionalUpdate?.Invoke();
                    if (Rows[entity].Single(r => r.Id == id).RowVersion != rowVersion)
                    {
                        throw new System.Data.DBConcurrencyException("simulated row version mismatch: nothing applied");
                    }

                    Updated.Add((entity, id, fields));
                    return Task.CompletedTask;
                });
            // ISS-083: the card and its version in one transaction, all or nothing; a version rewritten with its own status is only counted.
            Entities.Setup(e => e.ExecuteTransactionAsync(It.IsAny<IReadOnlyList<Microsoft.Xrm.Sdk.OrganizationRequest>>(), It.IsAny<CancellationToken>()))
                .Returns((IReadOnlyList<Microsoft.Xrm.Sdk.OrganizationRequest> requests, CancellationToken _) =>
                {
                    BeforeConditionalUpdate?.Invoke();
                    if (requests is [Microsoft.Xrm.Sdk.Messages.DeleteRequest delete])
                    {
                        var (table, id) = (delete.Target.LogicalName, delete.Target.Id);
                        if (delete.ConcurrencyBehavior != Microsoft.Xrm.Sdk.ConcurrencyBehavior.IfRowVersionMatches
                            || Rows[table].Single(r => r.Id == id).RowVersion != delete.Target.RowVersion)
                        {
                            throw new System.Data.DBConcurrencyException("simulated row version mismatch: nothing applied");
                        }

                        Deleted.Add((table, id));
                        Rows[table].RemoveAll(r => r.Id == id);
                        foreach (var rate in (Rows.GetValueOrDefault("sprk_ratecardrate") ?? []).Where(r => r.GetAttributeValue<EntityReference>("sprk_ratecard")?.Id == id).ToList())
                        {
                            Deleted.Add((rate.LogicalName, rate.Id)); // parental cascade
                            Rows[rate.LogicalName].Remove(rate);
                        }

                        return Task.CompletedTask;
                    }

                    var updates = requests.Cast<Microsoft.Xrm.Sdk.Messages.UpdateRequest>().ToList();
                    if (updates.Any(u => u.ConcurrencyBehavior != Microsoft.Xrm.Sdk.ConcurrencyBehavior.IfRowVersionMatches
                        || Rows[u.Target.LogicalName].Single(r => r.Id == u.Target.Id).RowVersion != u.Target.RowVersion))
                    {
                        throw new System.Data.DBConcurrencyException("simulated row version mismatch: nothing applied");
                    }

                    foreach (var target in updates.Select(u => u.Target))
                    {
                        if (target.LogicalName == ProcedureEntity.VersionEntity)
                        {
                            VersionsRewritten.Add((target.Id, target.GetAttributeValue<OptionSetValue>("sprk_status").Value));
                            continue;
                        }

                        Updated.Add((target.LogicalName, target.Id, target.Attributes.ToDictionary(a => a.Key, a => a.Value)));
                    }

                    return Task.CompletedTask;
                });
            Entities.Setup(e => e.BulkUpdateAsync(It.IsAny<string>(), It.IsAny<List<(Guid id, Dictionary<string, object> fields)>>(), It.IsAny<CancellationToken>()))
                .Callback((string entity, List<(Guid id, Dictionary<string, object> fields)> updates, CancellationToken _) => BulkUpdated.Add((entity, updates)))
                .Returns(Task.CompletedTask);
        }

        public TimeProvider Clock = TimeProvider.System;

        public RateCardImportService Service() => new(
            Entities.Object, Files.Service, Ownership.Object, Mock.Of<ILogger<RateCardImportService>>())
        { Clock = Clock };

        /// <summary>A plain update faults and changes nothing.</summary>
        public bool UpdateIsLost;

        /// <summary>Runs after a plain update was applied: what happens before its answer arrives.</summary>
        public Action<Entity>? AfterUpdate;

        /// <summary>Runs just before a conditional write: what another person does to the row in between.</summary>
        public Action? BeforeConditionalUpdate;

        /// <summary>The versions a card's publish rewrote, with the status written.</summary>
        public readonly List<(Guid Id, int Status)> VersionsRewritten = new();

        public void Seed(params Entity[] rows)
        {
            foreach (var row in rows)
            {
                row.RowVersion ??= "1"; // every stored row has one
                if (!Rows.TryGetValue(row.LogicalName, out var list))
                {
                    Rows[row.LogicalName] = list = new List<Entity>();
                }

                list.Add(row);
            }
        }

        /// <summary>A Procedure: its Type and (when given) its firm are what the import reads.</summary>
        public static Entity ProcedureRow(Guid id, ProcedureType type, Guid? firm)
        {
            var e = new Entity("sprk_procedure", id);
            e["sprk_proceduretype"] = new OptionSetValue((int)type);
            if (firm is { } f) e["sprk_firm"] = new EntityReference("sprk_organization", f);
            return e;
        }

        public static Entity VersionRow(Guid id, Guid procedureId, int status)
        {
            var e = new Entity("sprk_procedureversion", id);
            e["sprk_procedure"] = new EntityReference("sprk_procedure", procedureId);
            e["sprk_status"] = new OptionSetValue(status);
            return e;
        }

        private static Entity Currency(string iso, Guid id)
        {
            var e = new Entity("transactioncurrency", id);
            e["isocurrencycode"] = iso;
            return e;
        }

        /// <summary>Entity whose reads report <c>MoreRecords</c> (the 5,000-row cap of IGenericEntityService).</summary>
        public string? TruncatedEntity;

        private EntityCollection Query(QueryExpression q)
        {
            var rows = (Rows.GetValueOrDefault(q.EntityName) ?? new List<Entity>())
                .Where(r => q.Criteria.Conditions.All(c => Matches(r, c)))
                .ToList();
            return new EntityCollection(q.TopCount is { } top ? rows.Take(top).ToList() : rows)
            {
                MoreRecords = TruncatedEntity == q.EntityName,
            };
        }

        private static bool Matches(Entity row, ConditionExpression c)
        {
            object? actual = c.AttributeName == row.LogicalName + "id"
                ? row.Id
                : row.Contains(c.AttributeName) ? row[c.AttributeName] : c.AttributeName == "statecode" ? new OptionSetValue(0) : null;
            actual = actual switch { EntityReference r => r.Id, OptionSetValue o => o.Value, _ => actual };
            var wanted = c.Values.Select(v => v is OptionSetValue o ? o.Value : v).ToList();
            return c.Operator switch
            {
                ConditionOperator.Equal => Equals(actual, wanted[0]),
                ConditionOperator.In => wanted.Any(w => w is object[] arr
                    ? arr.Any(a => Same(actual, a))
                    : Same(actual, w)),
                _ => throw new NotSupportedException(c.Operator.ToString()),
            };
        }

        private static bool Same(object? a, object? b) =>
            a is string sa && b is string sb ? string.Equals(sa, sb, StringComparison.OrdinalIgnoreCase) : Equals(a, b);
    }

    internal static RateCardImportRequest Request(Guid? firm = null, Guid? version = null) =>
        new(firm, "2026 Acme rates", version ?? VersionId, CallerOid, StoredFileRig.Caller(), "caller-token");

    /// <summary>Task 116: the card names no source lookup (the workbook is the version's file).</summary>
    private static void NamesNoSourceLookup(Entity card) =>
        card.Attributes.Keys.Should().NotContain(k => k.StartsWith("sprk_source", StringComparison.Ordinal), "the workbook is the version's file (task 116)");

    // ═══════════════════════════════════════════════════════════════════════════
    // Template and parser
    // ═══════════════════════════════════════════════════════════════════════════

    [Fact]
    public void Template_RoundTripsThroughTheParser_WithBothSheetsAndTheExampleRowIgnored()
    {
        var bytes = new Harness().Service().BuildTemplate();

        var read = RateCardWorkbook.Read(new MemoryStream(bytes));

        read.Errors.Should().BeEmpty();
        read.TimekeeperRows.Should().BeEmpty("the template's example row is skipped");
        read.RateRows.Should().BeEmpty();
    }

    [Fact]
    public void Template_ColumnsAreTheSingleSource_AndAReadWorkbookUsesThem()
    {
        var read = RateCardWorkbook.Read(new MemoryStream(Workbook(
            new[] { Tk("Jane Doe", email: "jane@firm.com") }, new[] { Rate("Jane Doe", null) })));

        read.Errors.Should().BeEmpty();
        read.TimekeeperRows.Single().Cells.Keys.Should().BeSubsetOf(RateCardWorkbook.TimekeeperColumns);
        read.RateRows.Single().Cells.Keys.Should().BeSubsetOf(RateCardWorkbook.RateColumns);
        read.TimekeeperRows.Single().Row.Should().Be(2);
    }

    [Fact]
    public async Task Import_OfTheUnmodifiedTemplate_IsRefusedAsEmpty_AndWritesNothing()
    {
        var h = new Harness();

        var outcome = await h.Service().ImportAsync(Request(), h.Service().BuildTemplate(), default);

        outcome.Kind.Should().Be(RateCardOutcomeKind.Invalid);
        outcome.Errors.Should().ContainSingle().Which.Message.Should().Contain("no timekeeper or rate rows");
        h.CreatedWrites.Should().Be(0);
    }

    [Fact]
    public async Task Import_OfANonWorkbookFile_ReturnsAnErrorAndWritesNothing()
    {
        var h = new Harness();

        var outcome = await h.Service().ImportAsync(Request(), new byte[] { 1, 2, 3, 4 }, default);

        outcome.Kind.Should().Be(RateCardOutcomeKind.Invalid);
        outcome.Errors.Should().ContainSingle().Which.Message.Should().Contain("not a valid .xlsx");
        h.CreatedWrites.Should().Be(0);
    }

    [Fact]
    public async Task Import_OfAZipWhoseSheetXmlIsCorrupt_IsABadFile_NotAServerFault()
    {
        var h = new Harness();
        var bytes = ValidWorkbook();
        using (var ms = new MemoryStream())
        {
            ms.Write(bytes);
            using (var zip = new System.IO.Compression.ZipArchive(ms, System.IO.Compression.ZipArchiveMode.Update, leaveOpen: true))
            {
                var entry = zip.Entries.First(e => e.FullName.StartsWith("xl/worksheets/", StringComparison.Ordinal) && e.FullName.EndsWith(".xml", StringComparison.Ordinal));
                var name = entry.FullName;
                entry.Delete();
                using var writer = new StreamWriter(zip.CreateEntry(name).Open());
                writer.Write("<worksheet><sheetData><row r=\"1\"><c"); // truncated, not well-formed
            }

            bytes = ms.ToArray();
        }

        var outcome = await h.Service().ImportAsync(Request(), bytes, default);

        outcome.Kind.Should().Be(RateCardOutcomeKind.Invalid);
        outcome.Errors.Should().ContainSingle().Which.Message.Should().Contain("not a valid .xlsx");
        h.CreatedWrites.Should().Be(0);
    }

    [Fact]
    public async Task Import_OfAWorkbookThatUnpacksTooLarge_IsRefusedBeforeItIsParsed()
    {
        var h = new Harness();
        using var ms = new MemoryStream();
        using (var zip = new System.IO.Compression.ZipArchive(ms, System.IO.Compression.ZipArchiveMode.Create, leaveOpen: true))
        {
            using var s = zip.CreateEntry("xl/worksheets/sheet1.xml", System.IO.Compression.CompressionLevel.Optimal).Open();
            var chunk = new byte[1024 * 1024];
            for (var i = 0; i < (RateCardWorkbook.MaxUnpackedBytes / chunk.Length) + 2; i++)
            {
                s.Write(chunk);
            }
        }

        var outcome = await h.Service().ImportAsync(Request(), ms.ToArray(), default);

        outcome.Kind.Should().Be(RateCardOutcomeKind.Invalid);
        outcome.Errors.Should().ContainSingle().Which.Message.Should().Contain("too large when unpacked");
        h.CreatedWrites.Should().Be(0);
    }

    [Fact]
    public async Task Import_WithAMissingSheet_NamesTheSheet_AndWritesNothing()
    {
        var h = new Harness();
        using var ms = new MemoryStream();
        using (var doc = DocumentFormat.OpenXml.Packaging.SpreadsheetDocument.Create(ms, DocumentFormat.OpenXml.SpreadsheetDocumentType.Workbook))
        {
            var wb = doc.AddWorkbookPart();
            wb.Workbook = new DocumentFormat.OpenXml.Spreadsheet.Workbook(new DocumentFormat.OpenXml.Spreadsheet.Sheets());
            var part = wb.AddNewPart<DocumentFormat.OpenXml.Packaging.WorksheetPart>();
            part.Worksheet = new DocumentFormat.OpenXml.Spreadsheet.Worksheet(new DocumentFormat.OpenXml.Spreadsheet.SheetData());
            wb.Workbook.GetFirstChild<DocumentFormat.OpenXml.Spreadsheet.Sheets>()!.Append(
                new DocumentFormat.OpenXml.Spreadsheet.Sheet { Id = wb.GetIdOfPart(part), SheetId = 1, Name = "Timekeepers" });
            wb.Workbook.Save();
        }

        var outcome = await h.Service().ImportAsync(Request(), ms.ToArray(), default);

        outcome.Kind.Should().Be(RateCardOutcomeKind.Invalid);
        outcome.Errors.Should().Contain(e => e.Sheet == "Rates" && e.Message.Contains("no sheet named 'Rates'"));
        outcome.Errors.Should().Contain(e => e.Sheet == "Timekeepers" && e.Column == "Name" && e.Message.Contains("missing from the header"));
        h.CreatedWrites.Should().Be(0);
    }

    // ═══════════════════════════════════════════════════════════════════════════
    // Import: valid
    // ═══════════════════════════════════════════════════════════════════════════

    [Fact]
    public async Task Import_Valid_CreatesOneDraftCardWithItsRatesAndPendingTimekeepers_NothingPublishedOrApproved()
    {
        var h = new Harness();

        var outcome = await h.Service().ImportAsync(Request(), ValidWorkbook(), default);

        outcome.Kind.Should().Be(RateCardOutcomeKind.Done);
        outcome.Value!.Status.Should().Be("Draft");
        outcome.Value.RateCount.Should().Be(3);
        outcome.Value.TimekeepersCreated.Should().Be(2);

        var card = h.Created.Single(e => e.LogicalName == "sprk_ratecard");
        card.GetAttributeValue<OptionSetValue>("statuscode").Value.Should().Be(RateCardImportService.CardDraft);
        card.GetAttributeValue<EntityReference>("sprk_firm").Id.Should().Be(FirmId, "the firm comes from the Procedure");
        card.GetAttributeValue<EntityReference>("sprk_procedureversion").Id.Should().Be(VersionId);
        NamesNoSourceLookup(card);
        card.GetAttributeValue<EntityReference>("ownerid").Id.Should().Be(TeamId);
        card.GetAttributeValue<DateTime>("sprk_effectivefrom").Should().Be(new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc));
        card.GetAttributeValue<DateTime>("sprk_effectiveto").Should().Be(new DateTime(2026, 12, 31, 0, 0, 0, DateTimeKind.Utc));
        // D-120: no core-record lookup and no scope column is written.
        card.Contains("sprk_matter").Should().BeFalse();
        card.Contains("sprk_project").Should().BeFalse();
        card.Contains("sprk_workassignment").Should().BeFalse();
        card.Contains("sprk_scope").Should().BeFalse();

        var timekeepers = h.Created.Where(e => e.LogicalName == "sprk_timekeeper").ToList();
        timekeepers.Should().HaveCount(2);
        timekeepers.Should().OnlyContain(t => t.GetAttributeValue<OptionSetValue>("statuscode").Value == RateCardImportService.TimekeeperPending);
        timekeepers.Should().OnlyContain(t => t.GetAttributeValue<EntityReference>("sprk_firm").Id == FirmId);
        timekeepers.Select(t => t.GetAttributeValue<string>("sprk_name")).Should().BeEquivalentTo("Jane Doe", "John Roe");
        timekeepers.Single(t => t.GetAttributeValue<string>("sprk_name") == "John Roe")
            .GetAttributeValue<OptionSetValue>("sprk_classification").Value.Should().Be(100000003); // Associate

        var rates = h.Created.Where(e => e.LogicalName == "sprk_ratecardrate").ToList();
        rates.Should().HaveCount(3);
        rates.Should().OnlyContain(r => r.GetAttributeValue<EntityReference>("sprk_ratecard").Id == card.Id);
        var janeId = timekeepers.Single(t => t.GetAttributeValue<string>("sprk_name") == "Jane Doe").Id;
        var jane = rates.Single(r => r.GetAttributeValue<EntityReference>("sprk_timekeeper")?.Id == janeId);
        jane.GetAttributeValue<Money>("sprk_approvedrate").Value.Should().Be(800m);
        jane.GetAttributeValue<Money>("sprk_rackrate").Value.Should().Be(1000m);
        jane.GetAttributeValue<EntityReference>("transactioncurrencyid").Id.Should().Be(UsdId);
        var byClassification = rates.Single(r => r.Contains("sprk_classification"));
        byClassification.GetAttributeValue<OptionSetValue>("sprk_classification").Value.Should().Be(100000004); // Paralegal
        byClassification.Contains("sprk_timekeeper").Should().BeFalse();

        h.Updated.Should().ContainSingle("the card's version is written last; import never moves anything to Published or Approved")
            .Which.Fields.Keys.Should().Equal("sprk_procedureversion");
        h.BulkUpdated.Should().BeEmpty();
    }

    [Fact(DisplayName = "116: the workbook becomes the version's ONE Servable source file, written after the rows, as the caller; the result carries its id")]
    public async Task Import_Valid_StoresTheWorkbookAsTheVersionsSourceFile_AfterTheRows()
    {
        var h = new Harness();
        var workbook = ValidWorkbook();
        var rowsWhenTheFileWasStaged = -1;
        h.Files.Gateway.BeforeOp = (op, _) => rowsWhenTheFileWasStaged = rowsWhenTheFileWasStaged < 0 ? h.Created.Count : rowsWhenTheFileWasStaged;

        var outcome = await h.Service().ImportAsync(Request(), workbook, default);

        outcome.Kind.Should().Be(RateCardOutcomeKind.Done);
        var file = h.FilesWith(StoredFileStatus.Servable).Should().ContainSingle().Subject;
        outcome.Value!.SourceFileId.Should().Be(file.Id);
        file.GetAttributeValue<EntityReference>(StoredFileSchema.ProcedureVersionTable).Id.Should().Be(VersionId);
        file.GetAttributeValue<OptionSetValue>(StoredFileSchema.Purpose).Value.Should().Be((int)StoredFilePurpose.ProcedureSource);
        file.GetAttributeValue<string>(StoredFileSchema.ContentType).Should().Be("application/vnd.openxmlformats-officedocument.spreadsheetml.sheet");
        file.GetAttributeValue<string>(StoredFileSchema.Name).Should().EndWith(".xlsx").And.NotContain("/");
        rowsWhenTheFileWasStaged.Should().Be(h.Created.Count, "the file is written after every card, rate and timekeeper row");
        h.Files.Probe.Calls.Should().Contain(c => c.Set == StoredFileSchema.ProcedureVersionEntitySet && c.Id == VersionId && c.Token == "caller-token",
            "the caller's own right to change the version is asked, with the caller's token");
    }

    [Fact(DisplayName = "116: a second import replaces the version's source file: the new one Servable, the earlier one Removed")]
    public async Task Import_Again_ReplacesTheVersionsEarlierSourceFile()
    {
        var h = new Harness();
        var earlier = Guid.NewGuid();
        h.Files.SeedFile(earlier, VersionParent, new byte[] { 1 }, purpose: StoredFilePurpose.ProcedureSource);

        var outcome = await h.Service().ImportAsync(Request(), ValidWorkbook(), default);

        outcome.Kind.Should().Be(RateCardOutcomeKind.Done);
        h.FilesWith(StoredFileStatus.Servable).Select(r => r.Id).Should().Equal(outcome.Value!.SourceFileId);
        h.FilesWith(StoredFileStatus.Removed).Select(r => r.Id).Should().Equal(earlier);
    }

    [Theory(DisplayName = "116 must-fire: a refused file write removes every row the import created and returns the store's refusal")]
    [InlineData("noWrite", StoredFileRefusal.NoWriteOnParent)]
    [InlineData("noOwner", StoredFileRefusal.OwnerUnresolved)]
    public async Task Import_WhenTheFileWriteIsRefused_RemovesTheRows_AndReturnsTheRefusal(string scenario, string code)
    {
        var h = new Harness();
        var earlier = Guid.NewGuid();
        h.Files.SeedFile(earlier, VersionParent, new byte[] { 1 }, purpose: StoredFilePurpose.ProcedureSource);
        if (scenario == "noWrite")
        {
            h.Files.GrantVersion(VersionId, ProcedureId, AccessRights.Read);
        }
        else
        {
            h.Files.OwnerAnswer = RecordOwnerResolution.Refused(RecordOwnerRefusal.NoOwnerSource, "no team");
        }

        var outcome = await h.Service().ImportAsync(Request(), ValidWorkbook(), default);

        outcome.Kind.Should().Be(RateCardOutcomeKind.FileRefused);
        outcome.FileRefusal!.RefusalCode.Should().Be(code);
        h.Created.Should().NotBeEmpty("the rows were written before the file");
        h.Deleted.Select(d => d.Id).Should().BeEquivalentTo(h.Created.Select(e => e.Id), "every row it created is removed");
        h.Rows["sprk_ratecard"].Should().BeEmpty();
        h.Rows["sprk_timekeeper"].Should().BeEmpty();
        h.FilesWith(StoredFileStatus.Servable).Select(r => r.Id).Should().Equal(new[] { earlier }, "the earlier source file is untouched");
    }

    [Fact(DisplayName = "116 must-fire: a file write that faults (the earlier file cannot be withdrawn) removes the rows; 500 import_failed; the earlier file stays Servable")]
    public async Task Import_WhenTheFileWriteFaults_RemovesTheRows_AndAnswersImportFailed()
    {
        var h = new Harness();
        var earlier = Guid.NewGuid();
        h.Files.SeedFile(earlier, VersionParent, new byte[] { 1 }, purpose: StoredFilePurpose.ProcedureSource);
        h.Files.Dataverse.Mock.Setup(e => e.UpdateIfRowVersionMatchesAsync(
                StoredFileSchema.Entity, earlier, It.IsAny<string>(), It.IsAny<Dictionary<string, object>>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new InvalidOperationException("simulated Dataverse 429"));

        var outcome = await h.Service().ImportAsync(Request(), ValidWorkbook(), default);

        outcome.Kind.Should().Be(RateCardOutcomeKind.Refused);
        outcome.StatusCode.Should().Be(500);
        outcome.ErrorCode.Should().Be(RateCardImportService.CodeImportFailed);
        h.Deleted.Select(d => d.Id).Should().BeEquivalentTo(h.Created.Select(e => e.Id));
        h.Rows["sprk_ratecard"].Should().BeEmpty();
        h.FilesWith(StoredFileStatus.Servable).Select(r => r.Id).Should().Equal(new[] { earlier });
    }

    [Fact]
    public async Task Import_ResolvesTheOwnerWithNoParents_TheCardIsReusableNotACoreRecordsChild()
    {
        var h = new Harness();

        var outcome = await h.Service().ImportAsync(Request(), ValidWorkbook(), default);

        outcome.Kind.Should().Be(RateCardOutcomeKind.Done);
        var context = h.OwnerContexts.Should().ContainSingle().Subject;
        context.HasTarget.Should().BeFalse();
        context.Parents.Should().BeEmpty();
        context.CallerObjectId.Should().Be(CallerOid);
        // 194b R3b-2: asked through ForRow for the card's table.
        context.ChildEntityLogicalName.Should().Be(RateCardImportService.RateCardEntity);

    }

    [Fact]
    public async Task Import_WithTheProceduresFirmNamedInTheRequest_IsAccepted()
    {
        var h = new Harness();

        var outcome = await h.Service().ImportAsync(Request(firm: FirmId), ValidWorkbook(), default);

        outcome.Kind.Should().Be(RateCardOutcomeKind.Done);
    }

    [Fact]
    public async Task Import_WithAFirmThatIsNotTheProceduresFirm_Is400_AndWritesNothing()
    {
        var h = new Harness();

        var outcome = await h.Service().ImportAsync(Request(firm: Guid.NewGuid()), ValidWorkbook(), default);

        outcome.Kind.Should().Be(RateCardOutcomeKind.Invalid);
        outcome.Errors.Select(e => e.Column).Should().Contain("firmId");
        h.CreatedWrites.Should().Be(0);
    }

    [Theory]
    [InlineData(ProcedureEntity.VersionStatusActive)]
    [InlineData(ProcedureEntity.VersionStatusSuperseded)]
    [InlineData(ProcedureEntity.VersionStatusRetired)]
    public async Task Import_OntoAVersionThatIsNotADraft_Is400ProcedureVersionInvalid_AndWritesNothing(int status)
    {
        var h = new Harness();
        var version = Guid.NewGuid();
        h.Seed(Harness.VersionRow(version, ProcedureId, status));

        var outcome = await h.Service().ImportAsync(Request(version: version), ValidWorkbook(), default);

        outcome.Kind.Should().Be(RateCardOutcomeKind.Refused);
        outcome.StatusCode.Should().Be(400);
        outcome.ErrorCode.Should().Be("ratecard.procedure_version_invalid");
        h.CreatedWrites.Should().Be(0);
    }

    [Theory]
    [InlineData(ProcedureType.Guideline)]
    [InlineData(ProcedureType.BillingInstructions)]
    [InlineData(ProcedureType.InternalStandard)]
    [InlineData(ProcedureType.Other)]
    public async Task Import_OntoAProcedureThatIsNotARateCard_Is400ProcedureVersionInvalid_AndWritesNothing(ProcedureType type)
    {
        var h = new Harness();
        var procedure = Guid.NewGuid();
        var version = Guid.NewGuid();
        h.Seed(Harness.ProcedureRow(procedure, type, FirmId), Harness.VersionRow(version, procedure, ProcedureEntity.VersionStatusDraft));

        var outcome = await h.Service().ImportAsync(Request(version: version), ValidWorkbook(), default);

        outcome.Kind.Should().Be(RateCardOutcomeKind.Refused);
        outcome.StatusCode.Should().Be(400);
        outcome.ErrorCode.Should().Be("ratecard.procedure_version_invalid");
        h.CreatedWrites.Should().Be(0);
    }

    [Fact]
    public async Task Import_OntoAnUnknownVersion_OrOneWhoseProcedureNamesNoFirm_Is400ProcedureVersionInvalid()
    {
        var h = new Harness();
        var noFirmProcedure = Guid.NewGuid();
        var noFirmVersion = Guid.NewGuid();
        h.Seed(Harness.ProcedureRow(noFirmProcedure, ProcedureType.RateCard, firm: null), Harness.VersionRow(noFirmVersion, noFirmProcedure, ProcedureEntity.VersionStatusDraft));

        foreach (var version in new[] { Guid.NewGuid(), Guid.Empty, noFirmVersion })
        {
            var outcome = await h.Service().ImportAsync(Request(version: version), ValidWorkbook(), default);

            outcome.Kind.Should().Be(RateCardOutcomeKind.Refused);
            outcome.ErrorCode.Should().Be("ratecard.procedure_version_invalid");
        }

        h.CreatedWrites.Should().Be(0);
    }

    // ═══════════════════════════════════════════════════════════════════════════
    // Copy-forward (085, model 7.2)
    // ═══════════════════════════════════════════════════════════════════════════

    private static readonly Guid NextVersionId = Guid.NewGuid();

    private static Entity PublishedCard(Guid id, Guid version, int status = RateCardImportService.CardPublished, int state = 0, Guid? firm = null)
    {
        var card = new Entity("sprk_ratecard", id)
        {
            ["sprk_name"] = "2026 Acme rates",
            ["sprk_firm"] = new EntityReference("sprk_organization", firm ?? FirmId),
            ["sprk_procedureversion"] = new EntityReference("sprk_procedureversion", version),
            ["sprk_effectivefrom"] = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc),
            ["sprk_effectiveto"] = new DateTime(2026, 12, 31, 0, 0, 0, DateTimeKind.Utc),
            ["statuscode"] = new OptionSetValue(status),
            ["statecode"] = new OptionSetValue(state),
        };
        return card;
    }

    private static Entity CardRate(Guid card, decimal approved, Guid? timekeeper = null, int? classification = null, int state = 0)
    {
        var rate = new Entity("sprk_ratecardrate", Guid.NewGuid())
        {
            ["sprk_name"] = "rate",
            ["sprk_ratecard"] = new EntityReference("sprk_ratecard", card),
            ["sprk_approvedrate"] = new Money(approved),
            ["sprk_rackrate"] = new Money(approved + 100m),
            ["transactioncurrencyid"] = new EntityReference("transactioncurrency", UsdId),
            ["sprk_effectivefrom"] = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc),
            ["statecode"] = new OptionSetValue(state),
        };
        if (timekeeper is { } t) rate["sprk_timekeeper"] = new EntityReference("sprk_timekeeper", t);
        if (classification is { } c) rate["sprk_classification"] = new OptionSetValue(c);
        return rate;
    }

    [Fact]
    public async Task CopyForward_PlansADraftCardUnderTheNewVersion_WithThePreviousCardsActiveRates_AndTouchesNothing()
    {
        var h = new Harness();
        var previous = Guid.NewGuid();
        var card = Guid.NewGuid();
        var tk = Guid.NewGuid();
        var inactive = CardRate(card, 999m, classification: 1, state: 1);
        h.Seed(PublishedCard(card, previous), CardRate(card, 800m, timekeeper: tk), CardRate(card, 200m, classification: 4), inactive);

        var plan = await RateCardImportService.PlanCopyForwardAsync(h.Entities.Object, previous, NextVersionId, RecordOwnerResolution.Owned(TeamId), 1000, default);

        plan.Truncated.Should().BeFalse();
        plan.CardsCopied.Should().Be(1);
        plan.RatesCopied.Should().Be(2, "the inactive rate is not copied");
        var creates = plan.Creates.Cast<Microsoft.Xrm.Sdk.Messages.CreateRequest>().Select(r => r.Target).ToList();
        var copy = creates.Single(e => e.LogicalName == "sprk_ratecard");
        copy.Id.Should().NotBe(card);
        copy.GetAttributeValue<OptionSetValue>("statuscode").Value.Should().Be(RateCardImportService.CardDraft, "a copy is in force nowhere until published");
        copy.GetAttributeValue<EntityReference>("sprk_procedureversion").Id.Should().Be(NextVersionId);
        copy.GetAttributeValue<EntityReference>("sprk_firm").Id.Should().Be(FirmId);
        copy.GetAttributeValue<EntityReference>("ownerid").Id.Should().Be(TeamId);
        NamesNoSourceLookup(copy);
        copy.Contains("sprk_matter").Should().BeFalse();
        var rates = creates.Where(e => e.LogicalName == "sprk_ratecardrate").ToList();
        rates.Should().OnlyContain(r => r.GetAttributeValue<EntityReference>("sprk_ratecard").Id == copy.Id);
        rates.Select(r => r.GetAttributeValue<Money>("sprk_approvedrate").Value).Should().BeEquivalentTo(new[] { 800m, 200m });
        rates.Single(r => r.Contains("sprk_timekeeper")).GetAttributeValue<EntityReference>("sprk_timekeeper").Id.Should().Be(tk);
        rates.Single(r => r.Contains("sprk_classification")).GetAttributeValue<OptionSetValue>("sprk_classification").Value.Should().Be(4);

        // Nothing is written by the plan, and the previous card is unchanged.
        h.Created.Should().BeEmpty();
        h.Updated.Should().BeEmpty();
        h.Deleted.Should().BeEmpty();
        h.Rows["sprk_ratecard"].Should().ContainSingle().Which.GetAttributeValue<OptionSetValue>("statuscode").Value.Should().Be(RateCardImportService.CardPublished);
    }

    [Fact]
    public async Task CopyForward_CopiesPublishedActiveCardsOfThePreviousVersionOnly()
    {
        var h = new Harness();
        var previous = Guid.NewGuid();
        var otherVersion = Guid.NewGuid();
        var drafts = Guid.NewGuid();
        var inactive = Guid.NewGuid();
        var elsewhere = Guid.NewGuid();
        h.Seed(
            PublishedCard(drafts, previous, status: RateCardImportService.CardDraft),
            PublishedCard(inactive, previous, state: 1),
            PublishedCard(elsewhere, otherVersion),
            CardRate(drafts, 1m, classification: 1), CardRate(inactive, 2m, classification: 1), CardRate(elsewhere, 3m, classification: 1));

        var plan = await RateCardImportService.PlanCopyForwardAsync(h.Entities.Object, previous, NextVersionId, RecordOwnerResolution.Owned(TeamId), 1000, default);

        plan.CardsCopied.Should().Be(0);
        plan.Creates.Should().BeEmpty();
        plan.Truncated.Should().BeFalse();
    }

    [Fact]
    public async Task CopyForward_OfMoreRequestsThanTheTransactionCarries_IsTruncated_NotPartial()
    {
        var h = new Harness();
        var previous = Guid.NewGuid();
        var card = Guid.NewGuid();
        h.Seed(PublishedCard(card, previous), CardRate(card, 1m, classification: 1), CardRate(card, 2m, classification: 2));

        var plan = await RateCardImportService.PlanCopyForwardAsync(h.Entities.Object, previous, NextVersionId, RecordOwnerResolution.Owned(TeamId), 2, default);

        plan.Truncated.Should().BeTrue();
        plan.Creates.Should().BeEmpty();
    }

    [Fact]
    public async Task Import_AcceptsExcelDateAndNumberCells_AndLedesCodesAndEmailContacts()
    {
        var h = new Harness();
        var contactId = Guid.NewGuid();
        var contact = new Entity("contact", contactId);
        contact["emailaddress1"] = "Jane.Doe@Firm.com";
        h.Seed(contact);
        var bytes = Workbook(
            new[] { new object?[] { "Jane Doe", "PARTNR", new DateTime(2026, 1, 1), new DateTime(2026, 12, 31), "jane.doe@firm.com" } },
            new[] { new object?[] { "Jane Doe", null, 800.5, 1000, "usd", new DateTime(2026, 1, 1), null } });

        var outcome = await h.Service().ImportAsync(Request(), bytes, default);

        outcome.Kind.Should().Be(RateCardOutcomeKind.Done, string.Join("; ", outcome.Errors.Select(e => e.Message)));
        h.Created.Single(e => e.LogicalName == "sprk_timekeeper").GetAttributeValue<EntityReference>("sprk_contact").Id.Should().Be(contactId);
        h.Created.Single(e => e.LogicalName == "sprk_ratecardrate").GetAttributeValue<Money>("sprk_approvedrate").Value.Should().Be(800.5m);
        h.Created.Single(e => e.LogicalName == "sprk_ratecard").Contains("sprk_effectiveto").Should().BeFalse("an open-ended rate leaves the card open-ended");
    }

    [Fact]
    public async Task Import_ReusesTimekeepersAlreadyOnTheFirmRoster_InsteadOfDuplicatingThem()
    {
        var h = new Harness();
        var rosterId = Guid.NewGuid();
        var rostered = new Entity("sprk_timekeeper", rosterId);
        rostered["sprk_name"] = "Jane  Doe";
        rostered["sprk_firm"] = new EntityReference("sprk_organization", FirmId);
        // The sheet row's values (the Tk defaults) equal the stored row's, so it is reused (a different value is the 078 review F1-2 rule).
        rostered["sprk_classification"] = new OptionSetValue(100000001);
        rostered["sprk_effectivefrom"] = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);
        rostered["sprk_effectiveto"] = new DateTime(2026, 12, 31, 0, 0, 0, DateTimeKind.Utc);
        var other = new Entity("sprk_timekeeper", Guid.NewGuid());
        other["sprk_name"] = "Pat Smith";
        other["sprk_firm"] = new EntityReference("sprk_organization", FirmId);
        h.Seed(rostered, other);
        var bytes = Workbook(
            new[] { Tk("jane doe") },                                   // on the sheet AND on the roster: reused
            new[] { Rate("Jane Doe", null), Rate("Pat Smith", null) });  // Pat is on the roster only

        var outcome = await h.Service().ImportAsync(Request(), bytes, default);

        outcome.Kind.Should().Be(RateCardOutcomeKind.Done, string.Join("; ", outcome.Errors.Select(e => e.Message)));
        h.Created.Where(e => e.LogicalName == "sprk_timekeeper").Should().BeEmpty();
        outcome.Value!.TimekeepersReused.Should().Be(1);
        var rateTargets = h.Created.Where(e => e.LogicalName == "sprk_ratecardrate")
            .Select(r => r.GetAttributeValue<EntityReference>("sprk_timekeeper").Id).ToList();
        rateTargets.Should().BeEquivalentTo(new[] { rosterId, other.Id });
    }

    // ═══════════════════════════════════════════════════════════════════════════
    // Import: invalid rows write nothing
    // ═══════════════════════════════════════════════════════════════════════════

    [Fact]
    public async Task Import_WithSeveralInvalidRows_ReportsEachOneWithSheetRowColumnAndMessage_AndWritesNothing()
    {
        var h = new Harness();
        var bytes = Workbook(
            new[]
            {
                Tk("Jane Doe"),
                Tk(null),                                  // row 3: name missing
                Tk("Bad Class", "Wizard"),                 // row 4: unknown classification
                Tk("Bad Date", "Partner", "01/02/2026"),   // row 5: date format
                Tk("Backwards", "Partner", "2026-06-01", "2026-01-01"), // row 6: To before From
                Tk("Bad Mail", "Partner", "2026-01-01", null, "not-an-email"), // row 7
                Tk("No Contact", "Partner", "2026-01-01", null, "nobody@firm.com"), // row 8
            },
            new[]
            {
                Rate("Jane Doe", null),                                  // row 2 fine
                Rate("Ghost", null),                                     // row 3: unknown timekeeper
                Rate(null, null),                                        // row 4: neither
                Rate("Jane Doe", "Partner"),                             // row 5: both
                Rate(null, "Partner", "1200", "1000"),                   // row 6: approved above rack
                Rate(null, "Associate", "abc", "1000"),                  // row 7: not a number
                Rate(null, "Associate", "10.123", "20"),                 // row 8: 3 decimals
                Rate(null, "Associate", "-5", "20"),                     // row 9: negative
                Rate(null, "Analyst", "10", "20", "XXX"),                // row 10: unknown currency
                Rate(null, "Analyst", "10", "20", null),                 // row 11: currency missing
                Rate(null, "Wizard"),                                    // row 12: unknown classification
            });

        var outcome = await h.Service().ImportAsync(Request(), bytes, default);

        outcome.Kind.Should().Be(RateCardOutcomeKind.Invalid);
        var errors = outcome.Errors;
        bool Has(string sheet, int row, string column, string fragment) =>
            errors.Any(e => e.Sheet == sheet && e.Row == row && e.Column == column && e.Message.Contains(fragment, StringComparison.OrdinalIgnoreCase));

        Has("Timekeepers", 3, "Name", "required").Should().BeTrue();
        Has("Timekeepers", 4, "Classification", "Wizard").Should().BeTrue();
        Has("Timekeepers", 5, "Effective From", "yyyy-mm-dd").Should().BeTrue();
        Has("Timekeepers", 6, "Effective To", "before").Should().BeTrue();
        Has("Timekeepers", 7, "Contact Email", "valid email").Should().BeTrue();
        Has("Timekeepers", 8, "Contact Email", "No contact").Should().BeTrue();
        Has("Rates", 3, "Timekeeper", "Ghost").Should().BeTrue();
        Has("Rates", 4, "Timekeeper", "either").Should().BeTrue();
        Has("Rates", 5, "Classification", "not both").Should().BeTrue();
        Has("Rates", 6, "Approved Rate", "higher than Rack").Should().BeTrue();
        Has("Rates", 7, "Approved Rate", "not a number").Should().BeTrue();
        Has("Rates", 8, "Approved Rate", "2 decimal").Should().BeTrue();
        Has("Rates", 9, "Approved Rate", "between").Should().BeTrue();
        Has("Rates", 10, "Currency", "XXX").Should().BeTrue();
        Has("Rates", 11, "Currency", "required").Should().BeTrue();
        Has("Rates", 12, "Classification", "Wizard").Should().BeTrue();

        h.CreatedWrites.Should().Be(0, "an invalid import writes no record, no document and no file");
        h.Updated.Should().BeEmpty();
        h.Ownership.Verify(o => o.ResolveOwnerAsync(It.IsAny<RecordOwnershipContext>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task Import_OneBadRowAmongManyGoodOnes_WritesNothing()
    {
        var h = new Harness();
        var rates = Enumerable.Range(0, 20)
            .Select(i => Rate(null, "Paralegal", "100", "120", "USD", $"{2020 + i}-01-01", $"{2020 + i}-12-31"))
            .Append(Rate(null, "Analyst", "300", "250")) // approved above rack
            .ToArray();

        var outcome = await h.Service().ImportAsync(Request(), Workbook(Array.Empty<object?[]>(), rates), default);

        outcome.Kind.Should().Be(RateCardOutcomeKind.Invalid);
        outcome.Errors.Should().ContainSingle().Which.Should().Match<RateCardImportError>(e => e.Row == 22 && e.Column == "Approved Rate");
        h.CreatedWrites.Should().Be(0);
    }

    [Fact]
    public async Task Import_ATimekeeperWithNoRate_IsRefused_BecausePublishCouldNeverApproveIt()
    {
        var h = new Harness();
        var bytes = Workbook(new[] { Tk("Jane Doe"), Tk("Lonely") }, new[] { Rate("Jane Doe", null) });

        var outcome = await h.Service().ImportAsync(Request(), bytes, default);

        outcome.Kind.Should().Be(RateCardOutcomeKind.Invalid);
        outcome.Errors.Should().ContainSingle().Which.Should().Match<RateCardImportError>(
            e => e.Sheet == "Timekeepers" && e.Row == 3 && e.Message.Contains("Lonely"));
        h.CreatedWrites.Should().Be(0);
    }

    // ═══════════════════════════════════════════════════════════════════════════
    // Overlap, at import
    // ═══════════════════════════════════════════════════════════════════════════

    [Theory]
    [InlineData("2026-01-01", "2026-06-30", "2026-06-30", "2026-12-31", true)]   // share the boundary day
    [InlineData("2026-01-01", "2026-06-30", "2026-03-01", "2026-04-01", true)]   // contained
    [InlineData("2026-01-01", null, "2030-01-01", "2030-12-31", true)]           // open-ended runs into the later range
    [InlineData("2026-01-01", "2026-06-30", "2026-07-01", "2026-12-31", false)]  // adjacent, no shared day
    [InlineData("2026-01-01", "2026-06-30", "2025-01-01", "2025-12-31", false)]  // earlier
    public async Task Import_SameTimekeeper_OverlappingRanges_AreRefusedOnTheLaterRow(string aFrom, string? aTo, string bFrom, string bTo, bool overlaps)
    {
        var h = new Harness();
        var bytes = Workbook(
            new[] { Tk("Jane Doe") },
            new[] { Rate("Jane Doe", null, "800", "1000", "USD", aFrom, aTo), Rate("Jane Doe", null, "800", "1000", "USD", bFrom, bTo) });

        var outcome = await h.Service().ImportAsync(Request(), bytes, default);

        if (overlaps)
        {
            outcome.Kind.Should().Be(RateCardOutcomeKind.Invalid);
            outcome.Errors.Should().ContainSingle().Which.Should().Match<RateCardImportError>(
                e => e.Sheet == "Rates" && e.Row == 3 && e.Message.Contains("overlap row 2"));
            h.CreatedWrites.Should().Be(0);
        }
        else
        {
            outcome.Kind.Should().Be(RateCardOutcomeKind.Done);
        }
    }

    [Fact]
    public async Task Import_SameClassification_Overlapping_IsRefused_ButDifferentTimekeepersAndClassificationsAreIndependent()
    {
        var h = new Harness();
        var overlapping = Workbook(Array.Empty<object?[]>(), new[] { Rate(null, "Paralegal"), Rate(null, "PARALG", "100", "120", "USD", "2026-06-01", "2027-01-01") });
        var independent = Workbook(
            new[] { Tk("Jane Doe"), Tk("John Roe") },
            new[] { Rate("Jane Doe", null), Rate("John Roe", null), Rate(null, "Paralegal"), Rate(null, "Analyst") });

        (await h.Service().ImportAsync(Request(), overlapping, default)).Kind.Should().Be(RateCardOutcomeKind.Invalid);
        h.CreatedWrites.Should().Be(0);
        (await h.Service().ImportAsync(Request(), independent, default)).Kind.Should().Be(RateCardOutcomeKind.Done);
    }

    // ═══════════════════════════════════════════════════════════════════════════
    // Import: refusals and failure
    // ═══════════════════════════════════════════════════════════════════════════

    [Fact(DisplayName = "116: a file store that is not configured refuses 503 stored_file.store_not_configured before anything is written")]
    public async Task Import_WhenTheFileStoreIsNotConfigured_IsRefusedWith503_AndWritesNothing()
    {
        var h = new Harness(storeConfigured: false);

        var outcome = await h.Service().ImportAsync(Request(), ValidWorkbook(), default);

        outcome.Kind.Should().Be(RateCardOutcomeKind.Refused);
        outcome.StatusCode.Should().Be(503);
        outcome.ErrorCode.Should().Be(StoredFileRefusal.NotConfigured);
        h.CreatedWrites.Should().Be(0);
        h.OwnerContexts.Should().BeEmpty("refused before any read or owner question");
    }

    [Fact]
    public async Task Import_WhenNoOwnerResolves_IsRefusedBeforeAnythingIsWritten()
    {
        var h = new Harness();
        h.OwnerAnswer = RecordOwnerResolution.Refused(RecordOwnerRefusal.NoOwnerSource, "no team");

        var outcome = await h.Service().ImportAsync(Request(), ValidWorkbook(), default);

        outcome.Kind.Should().Be(RateCardOutcomeKind.OwnerRefused);
        outcome.OwnerRefusal!.RefusalCode.Should().Be(RecordOwnerRefusal.NoOwnerSource);
        h.CreatedWrites.Should().Be(0, "no file is uploaded and no row is written when the owner cannot be resolved");
    }

    [Fact]
    public async Task Import_WhenAWriteFailsPartWay_RemovesEverythingItCreated_AndStoresNoFile()
    {
        var h = new Harness();
        var rateWrites = 0;
        h.FailCreateWhen = e => e.LogicalName == "sprk_ratecardrate" && ++rateWrites == 2;

        var outcome = await h.Service().ImportAsync(Request(), ValidWorkbook(), default);

        outcome.Kind.Should().Be(RateCardOutcomeKind.Refused);
        outcome.ErrorCode.Should().Be(RateCardImportService.CodeImportFailed);
        outcome.StatusCode.Should().Be(500);
        h.Created.Count.Should().Be(2 + 1 + 1, "two timekeepers, the card and the first rate had been written");
        h.Deleted.Select(d => d.Id).Should().BeEquivalentTo(h.Created.Select(e => e.Id));
        h.Deleted.First().Entity.Should().Be("sprk_ratecard", "the card goes first, on its row version; its rates cascade");
        h.Files.Dataverse.Writes.Should().Be(0, "the file is written last, so a row failure stores none");
        h.Files.Gateway.Names.Should().BeEmpty();
        h.Rows["sprk_ratecard"].Should().BeEmpty();
        h.Rows["sprk_timekeeper"].Should().BeEmpty();
    }

    [Fact(DisplayName = "#4465 must-fire (uac-r2 F1): the card names its version only when every rate and the workbook are stored")]
    public async Task Import_LinksTheCardToItsVersionLast()
    {
        var h = new Harness();
        var linkedEarly = new List<string>();
        void Look(string when)
        {
            if (h.Rows.GetValueOrDefault("sprk_ratecard")?.Any(c => c.Contains("sprk_procedureversion")) == true) linkedEarly.Add(when);
        }

        h.FailCreateWhen = e =>
        {
            Look(e.LogicalName);
            return false;
        };
        h.Files.Gateway.BeforeOp = (op, _) => Look("file");

        var outcome = await h.Service().ImportAsync(Request(), ValidWorkbook(), default);

        outcome.Kind.Should().Be(RateCardOutcomeKind.Done);
        linkedEarly.Should().BeEmpty();
        h.Rows["sprk_ratecard"].Single().GetAttributeValue<EntityReference>("sprk_procedureversion").Id.Should().Be(VersionId);
    }

    [Fact(DisplayName = "#4465: when the last write is lost, the rows are removed and the answer says the workbook was stored")]
    public async Task Import_WhenTheLinkIsLost_RemovesTheRows_AndSaysTheWorkbookIsStored()
    {
        var h = new Harness { UpdateIsLost = true };

        var outcome = await h.Service().ImportAsync(Request(), ValidWorkbook(), default);

        outcome.ErrorCode.Should().Be(RateCardImportService.CodeImportFailed);
        outcome.Detail.Should().Contain("workbook was stored").And.NotContain("nothing was saved");
        h.Rows["sprk_ratecard"].Should().BeEmpty();
        h.Rows["sprk_ratecardrate"].Should().BeEmpty();
        h.Rows["sprk_timekeeper"].Should().BeEmpty();
        h.FilesWith(StoredFileStatus.Servable).Should().ContainSingle();
    }

    [Theory(DisplayName = "#4465 must-fire (uac-r2 F1): the clean-up never deletes a card that was published or changed meanwhile, nor its timekeepers; the answer does not say nothing was saved")]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Import_TheCleanUp_KeepsACardSomeoneElseChanged(bool published)
    {
        var h = new Harness();
        h.AfterUpdate = card =>
        {
            // The link landed but its answer did not, and someone else got to the card.
            if (published) card["statuscode"] = new OptionSetValue(RateCardImportService.CardPublished);
            else h.BeforeConditionalUpdate = () => card.RowVersion += "9"; // after the clean-up read it
            throw new TimeoutException("simulated: no answer");
        };

        var outcome = await h.Service().ImportAsync(Request(), ValidWorkbook(), default);

        outcome.StatusCode.Should().Be(500);
        outcome.ErrorCode.Should().Be(RateCardImportService.CodeImportUnknown);
        outcome.Detail.Should().NotContain("nothing was saved");
        h.Deleted.Should().BeEmpty();
        h.Rows["sprk_ratecard"].Should().ContainSingle();
        h.Rows["sprk_ratecardrate"].Should().HaveCount(3);
        h.Rows["sprk_timekeeper"].Should().HaveCount(2);
    }

    [Theory(DisplayName = "#4533 must-fire: a card or timekeeper whose create got no answer may be saved, so the answer does not say nothing was saved")]
    [InlineData("sprk_ratecard", true)]
    [InlineData("sprk_ratecard", false)]
    [InlineData("sprk_timekeeper", true)]
    public async Task Import_WhenACreateGetsNoAnswer_SaysTheOutcomeIsUnknown(string table, bool saved)
    {
        var h = new Harness();
        h.FailCreateWhen = e =>
        {
            if (e.LogicalName != table) return false;
            if (saved) h.Seed(new Entity(table, Guid.NewGuid()));
            return true;
        };
        h.CreateFailure = new InvalidOperationException("wrapped", new TimeoutException("simulated: no answer"));

        var outcome = await h.Service().ImportAsync(Request(), ValidWorkbook(), default);

        outcome.StatusCode.Should().Be(500);
        outcome.ErrorCode.Should().Be(RateCardImportService.CodeImportUnknown);
        outcome.Detail.Should().NotContain("nothing was saved");
        h.Deleted.Select(d => d.Id).Should().BeEquivalentTo(h.Created.Select(e => e.Id), "what it knows of is still removed");
        h.Files.Dataverse.Writes.Should().Be(0);
    }

    [Theory(DisplayName = "#4533 must-not-fire: a create Dataverse refused saved nothing, and the answer says so")]
    [InlineData("sprk_ratecard")]
    [InlineData("sprk_timekeeper")]
    public async Task Import_WhenACreateIsRefused_SaysNothingWasSaved(string table)
    {
        var h = new Harness { FailCreateWhen = e => e.LogicalName == table };
        h.CreateFailure = new InvalidOperationException("wrapped",
            new System.ServiceModel.FaultException<OrganizationServiceFault>(new OrganizationServiceFault(), "simulated refusal"));

        var outcome = await h.Service().ImportAsync(Request(), ValidWorkbook(), default);

        outcome.ErrorCode.Should().Be(RateCardImportService.CodeImportFailed);
        outcome.Detail.Should().Contain("nothing was saved");
        h.Rows.GetValueOrDefault("sprk_timekeeper").Should().BeNullOrEmpty();
    }

    [Fact(DisplayName = "#4533 must-fire (ontology-r1 F1): a timekeeper the clean-up could not delete is still there, so the answer does not say nothing was saved")]
    public async Task Import_WhenATimekeeperCannotBeRemoved_SaysTheOutcomeIsUnknown_AndStillRemovesTheRest()
    {
        var h = new Harness { FailCreateWhen = e => e.LogicalName == "sprk_ratecardrate" };
        var attempts = 0;
        Guid kept = default;
        h.Entities.Setup(e => e.DeleteAsync("sprk_timekeeper", It.IsAny<Guid>(), It.IsAny<CancellationToken>()))
            .Returns((string _, Guid id, CancellationToken _) =>
            {
                if (++attempts == 1)
                {
                    kept = id;
                    throw new InvalidOperationException("simulated: the delete failed");
                }

                h.Rows["sprk_timekeeper"].RemoveAll(r => r.Id == id);
                return Task.CompletedTask;
            });

        var outcome = await h.Service().ImportAsync(Request(), ValidWorkbook(), default);

        outcome.ErrorCode.Should().Be(RateCardImportService.CodeImportUnknown);
        outcome.Detail.Should().NotContain("nothing was saved");
        attempts.Should().Be(2, "one failed delete does not stop the others");
        h.Rows["sprk_timekeeper"].Should().ContainSingle().Which.Id.Should().Be(kept);
        h.Rows["sprk_ratecard"].Should().BeEmpty();
    }

    [Fact]
    public async Task Import_WhenTheRequestIsCancelledPartWay_RemovesWhatItCreated_AndStillCancels()
    {
        var h = new Harness();
        using var cts = new CancellationTokenSource();
        h.FailCreateWhen = e =>
        {
            if (e.LogicalName != "sprk_ratecard") return false;
            cts.Cancel(); // the client went away (a cancellation that is not the caller's is answered, not rethrown)
            return true;
        };
        h.CreateFailure = new OperationCanceledException();

        var act = () => h.Service().ImportAsync(Request(), ValidWorkbook(), cts.Token);

        await act.Should().ThrowAsync<OperationCanceledException>();
        h.Rows["sprk_timekeeper"].Should().BeEmpty("the timekeepers written before the cancel are removed");
        h.Files.Dataverse.Writes.Should().Be(0, "no file was stored before the cancel");
        h.Deleted.Select(d => d.Entity).Should().Contain("sprk_timekeeper");
    }

    // ═══════════════════════════════════════════════════════════════════════════
    // Publish
    // ═══════════════════════════════════════════════════════════════════════════

    internal static Entity Card(Guid id, int status = RateCardImportService.CardDraft)
    {
        var e = new Entity("sprk_ratecard", id);
        e["statuscode"] = new OptionSetValue(status);
        e["sprk_firm"] = new EntityReference("sprk_organization", FirmId);
        e["sprk_procedureversion"] = new EntityReference("sprk_procedureversion", VersionId);
        return e;
    }

    internal static Entity Tkp(Guid id, int status, Guid? firm = null)
    {
        var e = new Entity("sprk_timekeeper", id);
        e["statuscode"] = new OptionSetValue(status);
        e["sprk_firm"] = new EntityReference("sprk_organization", firm ?? FirmId);
        return e;
    }

    internal static Entity StoredRate(Guid cardId, string name, Guid? timekeeper, int? classification, DateTime? from, DateTime? to)
    {
        var e = new Entity("sprk_ratecardrate", Guid.NewGuid());
        e["sprk_name"] = name;
        e["sprk_ratecard"] = new EntityReference("sprk_ratecard", cardId);
        if (timekeeper is { } t) e["sprk_timekeeper"] = new EntityReference("sprk_timekeeper", t);
        if (classification is { } c) e["sprk_classification"] = new OptionSetValue(c);
        if (from is { } f) e["sprk_effectivefrom"] = f;
        if (to is { } x) e["sprk_effectiveto"] = x;
        return e;
    }

    [Fact]
    public async Task Publish_MovesTheCardToPublished_AndItsPendingTimekeepersToApproved_CardLast()
    {
        var h = new Harness();
        var cardId = Guid.NewGuid();
        var pending = Guid.NewGuid();
        var approved = Guid.NewGuid();
        var otherFirmPending = Guid.NewGuid();
        var unrelatedPending = Guid.NewGuid();
        h.Seed(Card(cardId),
            Tkp(pending, RateCardImportService.TimekeeperPending),
            Tkp(approved, RateCardImportService.TimekeeperApproved),
            Tkp(otherFirmPending, RateCardImportService.TimekeeperPending, firm: Guid.NewGuid()),
            Tkp(unrelatedPending, RateCardImportService.TimekeeperPending),
            StoredRate(cardId, "A", pending, null, new DateTime(2026, 1, 1), new DateTime(2026, 12, 31)),
            StoredRate(cardId, "B", approved, null, new DateTime(2026, 1, 1), null),
            StoredRate(cardId, "C", otherFirmPending, null, new DateTime(2026, 1, 1), null),
            StoredRate(cardId, "D", null, 100000004, new DateTime(2026, 1, 1), null));

        var outcome = await h.Service().PublishAsync(cardId, VersionId, Person, default);

        outcome.Kind.Should().Be(RateCardOutcomeKind.Done);
        outcome.Value!.Status.Should().Be("Published");
        outcome.Value.TimekeepersApproved.Should().Be(1);
        var bulk = h.BulkUpdated.Should().ContainSingle().Subject;
        bulk.Entity.Should().Be("sprk_timekeeper");
        bulk.Updates.Select(u => u.id).Should().Equal(pending);
        ((OptionSetValue)bulk.Updates[0].fields["statuscode"]).Value.Should().Be(RateCardImportService.TimekeeperApproved);
        var update = h.Updated.Should().ContainSingle().Subject;
        update.Entity.Should().Be("sprk_ratecard");
        update.Id.Should().Be(cardId);
        ((OptionSetValue)update.Fields["statuscode"]).Value.Should().Be(RateCardImportService.CardPublished);
    }

    [Fact(DisplayName = "#4482: publishing a rate card records who published it and when, in the write that makes it Published; publishing again changes nothing")]
    public async Task Publish_RecordsWhoAndWhen_Once()
    {
        var instant = new DateTimeOffset(2027, 3, 1, 10, 15, 30, TimeSpan.Zero);
        var h = new Harness { Clock = new Microsoft.Extensions.Time.Testing.FakeTimeProvider(instant) };
        var cardId = Guid.NewGuid();
        var published = Card(Guid.NewGuid());
        published["statuscode"] = new OptionSetValue(RateCardImportService.CardPublished);
        h.Seed(Card(cardId), StoredRate(cardId, "D", null, 100000004, new DateTime(2026, 1, 1), null), published);

        (await h.Service().PublishAsync(cardId, VersionId, Person, default)).Kind.Should().Be(RateCardOutcomeKind.Done);
        (await h.Service().PublishAsync(published.Id, VersionId, Guid.NewGuid(), default)).Kind.Should().Be(RateCardOutcomeKind.Refused);

        var fields = h.Updated.Should().ContainSingle(u => u.Entity == "sprk_ratecard").Subject.Fields;
        ((OptionSetValue)fields["statuscode"]).Value.Should().Be(RateCardImportService.CardPublished);
        var by = (EntityReference)fields[RateCardImportService.CardPublishedByColumn];
        (by.LogicalName, by.Id).Should().Be(("systemuser", Person));
        fields[RateCardImportService.CardPublishedOnColumn].Should().Be(instant.UtcDateTime);
    }

    [Fact(DisplayName = "#4482: without a person a rate card is not published and nothing is written")]
    public async Task Publish_WithoutAPerson_WritesNothing()
    {
        var h = new Harness();
        var cardId = Guid.NewGuid();
        h.Seed(Card(cardId), StoredRate(cardId, "D", null, 100000004, new DateTime(2026, 1, 1), null));

        var act = () => h.Service().PublishAsync(cardId, VersionId, Guid.Empty, default);

        await act.Should().ThrowAsync<ArgumentException>();
        h.Updated.Should().BeEmpty();
        h.BulkUpdated.Should().BeEmpty();
    }

    [Fact]
    public async Task Publish_RefusesRangesOverlappingAfterAFormEdit_AndChangesNothing()
    {
        var h = new Harness();
        var cardId = Guid.NewGuid();
        var jane = Guid.NewGuid();
        h.Seed(Card(cardId), Tkp(jane, RateCardImportService.TimekeeperPending),
            StoredRate(cardId, "Jane H1", jane, null, new DateTime(2026, 1, 1), new DateTime(2026, 6, 30)),
            StoredRate(cardId, "Jane H2 (edited on the form)", jane, null, new DateTime(2026, 6, 1), new DateTime(2026, 12, 31)));

        var outcome = await h.Service().PublishAsync(cardId, VersionId, Person, default);

        outcome.Kind.Should().Be(RateCardOutcomeKind.Invalid);
        outcome.Errors.Should().ContainSingle().Which.Message.Should().Contain("overlaps");
        h.Updated.Should().BeEmpty();
        h.BulkUpdated.Should().BeEmpty();
    }

    [Fact]
    public async Task Publish_WhenTheRateReadIsTruncated_IsRefusedAndChangesNothing()
    {
        var h = new Harness();
        var cardId = Guid.NewGuid();
        var jane = Guid.NewGuid();
        h.Seed(Card(cardId), Tkp(jane, RateCardImportService.TimekeeperPending),
            StoredRate(cardId, "Jane H1", jane, null, new DateTime(2026, 1, 1), null));
        h.TruncatedEntity = "sprk_ratecardrate";

        var outcome = await h.Service().PublishAsync(cardId, VersionId, Person, default);

        outcome.Kind.Should().Be(RateCardOutcomeKind.Refused);
        outcome.ErrorCode.Should().Be(RateCardImportService.CodeResultTruncated);
        outcome.StatusCode.Should().Be(422);
        h.Updated.Should().BeEmpty();
        h.BulkUpdated.Should().BeEmpty();
    }

    [Fact]
    public async Task Import_WhenTheFirmRosterReadIsTruncated_IsRefusedAndWritesNothing()
    {
        var h = new Harness();
        h.TruncatedEntity = "sprk_timekeeper";

        var outcome = await h.Service().ImportAsync(Request(), ValidWorkbook(), default);

        outcome.Kind.Should().Be(RateCardOutcomeKind.Refused);
        outcome.ErrorCode.Should().Be(RateCardImportService.CodeResultTruncated);
        h.Created.Should().BeEmpty();
        h.CreatedWrites.Should().Be(0);
    }

    [Fact]
    public async Task Publish_RefusesOverlappingClassificationRates_AndRowsMissingTheirDates()
    {
        var h = new Harness();
        var cardId = Guid.NewGuid();
        h.Seed(Card(cardId),
            StoredRate(cardId, "P1", null, 100000004, new DateTime(2026, 1, 1), null),
            StoredRate(cardId, "P2", null, 100000004, new DateTime(2027, 1, 1), null),
            StoredRate(cardId, "NoDates", null, 100000003, null, null),
            StoredRate(cardId, "Nobody", null, null, new DateTime(2026, 1, 1), null),
            StoredRate(cardId, "Backwards", null, 100000006, new DateTime(2026, 5, 1), new DateTime(2026, 1, 1)));

        var outcome = await h.Service().PublishAsync(cardId, VersionId, Person, default);

        outcome.Kind.Should().Be(RateCardOutcomeKind.Invalid);
        outcome.Errors.Select(e => e.Message).Should().Contain(m => m.Contains("P2") && m.Contains("overlaps"))
            .And.Contain(m => m.Contains("NoDates") && m.Contains("no Effective From"))
            .And.Contain(m => m.Contains("Nobody") && m.Contains("neither"))
            .And.Contain(m => m.Contains("Backwards") && m.Contains("ends before"));
        h.Updated.Should().BeEmpty();
    }

    [Fact]
    public async Task Publish_OfAPublishedCard_IsRefusedWith409_AndOfAMissingCardWith404()
    {
        var h = new Harness();
        var published = Guid.NewGuid();
        h.Seed(Card(published, RateCardImportService.CardPublished));

        var already = await h.Service().PublishAsync(published, VersionId, Person, default);
        var missing = await h.Service().PublishAsync(Guid.NewGuid(), VersionId, Person, default);

        already.Kind.Should().Be(RateCardOutcomeKind.Refused);
        already.StatusCode.Should().Be(409);
        already.ErrorCode.Should().Be(RateCardImportService.CodeNotDraft);
        missing.StatusCode.Should().Be(404);
        missing.ErrorCode.Should().Be(RateCardImportService.CodeNotFound);
        h.Updated.Should().BeEmpty();
        h.BulkUpdated.Should().BeEmpty();
    }

    [Fact(DisplayName = "Publish must-fire: a card that names another version than the one the Procedure check named is refused 409 ratecard.version_changed and nothing is written")]
    public async Task Publish_WhenTheCardNowNamesAnotherVersion_IsRefusedWith409_AndWritesNothing()
    {
        var h = new Harness();
        var cardId = Guid.NewGuid();
        var jane = Guid.NewGuid();
        var checkedVersion = Guid.NewGuid();
        var card = Card(cardId);
        card["sprk_procedureversion"] = new EntityReference("sprk_procedureversion", Guid.NewGuid()); // moved since the check
        h.Seed(card, Tkp(jane, RateCardImportService.TimekeeperPending),
            StoredRate(cardId, "Jane", jane, null, new DateTime(2026, 1, 1), null));

        var outcome = await h.Service().PublishAsync(cardId, checkedVersion, Person, default);

        outcome.Kind.Should().Be(RateCardOutcomeKind.Refused);
        outcome.StatusCode.Should().Be(409);
        outcome.ErrorCode.Should().Be(RateCardImportService.CodeVersionChanged);
        h.Updated.Should().BeEmpty();
        h.BulkUpdated.Should().BeEmpty();
    }

    [Theory(DisplayName = "ISS-084 must-fire: a card of a Retired version, or of one with no known status or no row, is refused 409 ratecard.version_retired and nothing is written")]
    [InlineData(ProcedureEntity.VersionStatusRetired)]
    [InlineData(null)]
    [InlineData(-1)] // no row
    public async Task Publish_OnAVersionThatIsNotLive_IsRefusedWith409_AndWritesNothing(int? status)
    {
        var (h, cardId) = CardOnAVersion(status);

        var outcome = await h.Service().PublishAsync(cardId, VersionId, Person, default);

        outcome.Kind.Should().Be(RateCardOutcomeKind.Refused);
        outcome.StatusCode.Should().Be(409);
        outcome.ErrorCode.Should().Be(RateCardImportService.CodeVersionRetired);
        h.Updated.Should().BeEmpty();
        h.BulkUpdated.Should().BeEmpty("no timekeeper is approved for a card that is refused");
    }

    [Theory(DisplayName = "ISS-084 must-not-fire: a card is published on a Draft, Active or Superseded version (the last two stay in force for their own window)")]
    [InlineData(ProcedureEntity.VersionStatusDraft)]
    [InlineData(ProcedureEntity.VersionStatusActive)]
    [InlineData(ProcedureEntity.VersionStatusSuperseded)]
    public async Task Publish_OnADraftActiveOrSupersededVersion_IsPublished(int status)
    {
        var (h, cardId) = CardOnAVersion(status);

        var outcome = await h.Service().PublishAsync(cardId, VersionId, Person, default);

        outcome.Kind.Should().Be(RateCardOutcomeKind.Done);
        h.Updated.Should().ContainSingle().Which.Id.Should().Be(cardId);
        h.VersionsRewritten.Should().Equal((VersionId, status)); // its own status: a publish of a card never changes the version's
    }

    [Fact(DisplayName = "ISS-083 must-fire (uac-r2): a version changed after its rates were checked (another publish of it or of its cards) is refused 409 ratecard.changed")]
    public async Task Publish_WhenTheVersionChangesBeforeTheLastWrite_IsRefusedWith409_AndIsNotPublished()
    {
        var (h, cardId) = CardOnAVersion(ProcedureEntity.VersionStatusDraft);
        h.BeforeConditionalUpdate = () => h.Rows["sprk_procedureversion"].Single().RowVersion = "2";

        var outcome = await h.Service().PublishAsync(cardId, VersionId, Person, default);

        outcome.StatusCode.Should().Be(409);
        outcome.ErrorCode.Should().Be(RateCardImportService.CodeChanged);
        h.Updated.Should().BeEmpty();
    }

    [Fact(DisplayName = "ISS-083 must-fire (uac-r2): a fault reading the version's published rates is 503 ratecard.rates_unknown, never a conflict and never a publish")]
    public async Task Publish_WhenThePublishedRatesCannotBeRead_IsRefusedAsTemporary()
    {
        var (h, cardId) = CardOnAVersion(ProcedureEntity.VersionStatusDraft);
        h.Entities.Setup(e => e.RetrieveMultipleAsync(It.Is<QueryExpression>(q => q.EntityName == "sprk_ratecardrate" && q.LinkEntities.Count > 0), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new InvalidOperationException("simulated Dataverse 429"));

        var outcome = await h.Service().PublishAsync(cardId, VersionId, Person, default);

        outcome.StatusCode.Should().Be(503);
        outcome.ErrorCode.Should().Be("ratecard.rates_unknown");
        h.Updated.Should().BeEmpty();
        h.BulkUpdated.Should().BeEmpty("no timekeeper is approved for a card that was not checked");
    }

    [Fact(DisplayName = "ISS-084 must-fire: a card changed after it was read is refused 409 ratecard.changed and is not published")]
    public async Task Publish_WhenTheCardChangesBeforeTheLastWrite_IsRefusedWith409_AndIsNotPublished()
    {
        var (h, cardId) = CardOnAVersion(ProcedureEntity.VersionStatusDraft);
        h.BeforeConditionalUpdate = () => h.Rows["sprk_ratecard"].Single().RowVersion = "2";

        var outcome = await h.Service().PublishAsync(cardId, VersionId, Person, default);

        outcome.Kind.Should().Be(RateCardOutcomeKind.Refused);
        outcome.StatusCode.Should().Be(409);
        outcome.ErrorCode.Should().Be(RateCardImportService.CodeChanged);
        h.Updated.Should().BeEmpty();
    }

    [Fact(DisplayName = "ISS-084: a card read without a row version is a fault before any write, never an unconditional publish")]
    public async Task Publish_WhenTheCardHasNoRowVersion_Throws_AndWritesNothing()
    {
        var (h, cardId) = CardOnAVersion(ProcedureEntity.VersionStatusDraft);
        h.Rows["sprk_ratecard"].Single().RowVersion = null;

        var act = () => h.Service().PublishAsync(cardId, VersionId, Person, default);

        await act.Should().ThrowAsync<InvalidOperationException>();
        h.Updated.Should().BeEmpty();
        h.BulkUpdated.Should().BeEmpty();
    }

    /// <summary>A Draft card with one Pending timekeeper on <see cref="VersionId"/>, whose status is <paramref name="status"/> (null: none; -1: no row).</summary>
    private static (Harness H, Guid CardId) CardOnAVersion(int? status)
    {
        var h = new Harness();
        var version = h.Rows["sprk_procedureversion"].Single();
        if (status is null) version.Attributes.Remove("sprk_status");
        else if (status == -1) h.Rows["sprk_procedureversion"].Clear();
        else version["sprk_status"] = new OptionSetValue(status.Value);

        var cardId = Guid.NewGuid();
        var jane = Guid.NewGuid();
        h.Seed(Card(cardId), Tkp(jane, RateCardImportService.TimekeeperPending), StoredRate(cardId, "Jane", jane, null, new DateTime(2026, 1, 1), null));
        return (h, cardId);
    }

    [Fact(DisplayName = "Publish must-fire: a card that now names no version is refused 409 ratecard.version_changed and nothing is written")]
    public async Task Publish_WhenTheCardNowNamesNoVersion_IsRefusedWith409_AndWritesNothing()
    {
        var h = new Harness();
        var cardId = Guid.NewGuid();
        var unversioned = Card(cardId);
        unversioned.Attributes.Remove("sprk_procedureversion");
        h.Seed(unversioned);

        var outcome = await h.Service().PublishAsync(cardId, Guid.NewGuid(), Person, default);

        outcome.StatusCode.Should().Be(409);
        outcome.ErrorCode.Should().Be(RateCardImportService.CodeVersionChanged);
        h.Updated.Should().BeEmpty();
        h.BulkUpdated.Should().BeEmpty();
    }

    [Fact(DisplayName = "Publish must-not-fire: the card still names the version the Procedure check named, so it is published")]
    public async Task Publish_WhenTheCardStillNamesTheCheckedVersion_IsPublished()
    {
        var h = new Harness();
        var cardId = Guid.NewGuid();
        var jane = Guid.NewGuid();
        var checkedVersion = Guid.NewGuid();
        var card = Card(cardId);
        card["sprk_procedureversion"] = new EntityReference("sprk_procedureversion", checkedVersion);
        h.Seed(Harness.VersionRow(checkedVersion, ProcedureId, ProcedureEntity.VersionStatusDraft));
        h.Seed(card, Tkp(jane, RateCardImportService.TimekeeperPending),
            StoredRate(cardId, "Jane", jane, null, new DateTime(2026, 1, 1), null));

        var outcome = await h.Service().PublishAsync(cardId, checkedVersion, Person, default);

        outcome.Kind.Should().Be(RateCardOutcomeKind.Done);
        h.Updated.Should().ContainSingle().Which.Id.Should().Be(cardId);
    }

    [Fact]
    public async Task EndToEnd_ImportThenPublish_NothingIsInForceUntilPublish()
    {
        var h = new Harness();
        var imported = await h.Service().ImportAsync(Request(), ValidWorkbook(), default);
        imported.Kind.Should().Be(RateCardOutcomeKind.Done);
        h.Created.Where(e => e.LogicalName == "sprk_ratecard")
            .Should().OnlyContain(c => c.GetAttributeValue<OptionSetValue>("statuscode").Value == RateCardImportService.CardDraft);

        var published = await h.Service().PublishAsync(imported.Value!.RateCardId, VersionId, Person, default);

        published.Kind.Should().Be(RateCardOutcomeKind.Done);
        published.Value!.TimekeepersApproved.Should().Be(2);
    }

    // ═══════════════════════════════════════════════════════════════════════════
    // Pure pieces
    // ═══════════════════════════════════════════════════════════════════════════

    [Fact]
    public void Classifications_AreTheTwentyLedesOptions_WithDistinctValuesAndCodes()
    {
        TimekeeperClassifications.All.Should().HaveCount(20);
        TimekeeperClassifications.All.Select(c => c.Value).Should().OnlyHaveUniqueItems();
        TimekeeperClassifications.All.Select(c => c.Code).Should().OnlyHaveUniqueItems();
        TimekeeperClassifications.TryParse(" partner ", out var partner).Should().BeTrue();
        partner.Should().Be(100000001);
        TimekeeperClassifications.TryParse("Senior Partner", out _).Should().BeFalse("not a LEDES classification since D-84");
    }

    [Theory]
    [InlineData("2026-03-04", true)]
    [InlineData("46086", true)]      // an Excel date serial
    [InlineData("2026-3-4x", false)]
    [InlineData("0", false)]
    [InlineData("04/03/2026", false)]
    public void TryParseDate_AcceptsIsoTextAndExcelSerials_Only(string text, bool ok) =>
        RateCardImportService.TryParseDate(text, out _).Should().Be(ok);

    [Fact(DisplayName = "116 fix 1 (A1) must-fire: a version published while the workbook is stored: the new file is withdrawn, every row removed, the earlier file stays Servable")]
    public async Task Import_AVersionPublishedDuringTheFileWrite_IsRefused_AndRemovesTheRows()
    {
        var h = new Harness();
        var earlier = Guid.NewGuid();
        h.Files.SeedFile(earlier, VersionParent, new byte[] { 1 }, purpose: StoredFilePurpose.ProcedureSource);
        h.Files.Gateway.BeforeOp = (_, _) =>
            h.Rows[ProcedureEntity.VersionEntity].Single(r => r.Id == VersionId)[ProcedureEntity.VersionStatusColumn] = new OptionSetValue(ProcedureEntity.VersionStatusActive);

        var outcome = await h.Service().ImportAsync(Request(), ValidWorkbook(), default);

        outcome.Kind.Should().Be(RateCardOutcomeKind.FileRefused);
        outcome.FileRefusal!.RefusalCode.Should().Be(StoredFileRefusal.ParentNoLongerAccepts);
        h.Deleted.Select(d => d.Id).Should().BeEquivalentTo(h.Created.Select(e => e.Id), "the refusal runs the row compensation");
        h.FilesWith(StoredFileStatus.Servable).Select(r => r.Id).Should().Equal(new[] { earlier });
    }

    [Fact(DisplayName = "116 fix 1 (A3) must-fire: a request cancelled once the workbook is Servable completes: rows kept, exactly one Servable file")]
    public async Task Import_CancelledOnceTheFileIsServable_KeepsTheRowsAndOneFile()
    {
        var h = new Harness();
        var earlier = Guid.NewGuid();
        h.Files.SeedFile(earlier, VersionParent, new byte[] { 1 }, purpose: StoredFilePurpose.ProcedureSource);
        using var request = new CancellationTokenSource();
        h.Files.Dataverse.Mock.Setup(e => e.UpdateIfRowVersionMatchesAsync(
                StoredFileSchema.Entity, earlier, It.IsAny<string>(), It.IsAny<Dictionary<string, object>>(), It.IsAny<CancellationToken>()))
            .Returns((string _, Guid id, string _, Dictionary<string, object> fields, CancellationToken token) =>
            {
                request.Cancel(); // the client goes away right after the new file became Servable
                token.ThrowIfCancellationRequested(); // a real call observes the token it is given
                h.Files.Dataverse.Rows[id][StoredFileSchema.Status] = fields[StoredFileSchema.Status];
                return Task.CompletedTask;
            });

        var outcome = await h.Service().ImportAsync(Request(), ValidWorkbook(), request.Token);

        outcome.Kind.Should().Be(RateCardOutcomeKind.Done);
        h.Deleted.Should().BeEmpty();
        h.FilesWith(StoredFileStatus.Servable).Should().ContainSingle().Which.Id.Should().Be(outcome.Value!.SourceFileId);
    }
}
