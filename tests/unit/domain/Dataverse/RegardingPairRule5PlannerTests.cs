using FluentAssertions;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Query;
using Moq;
using Spaarke.Dataverse;
using Sprk.Bff.Api.Infrastructure.Dataverse;
using Sprk.Bff.Api.Services.Access;
using Sprk.Bff.Api.Services.Dataverse;
using Xunit;
using static Sprk.Bff.Api.Services.Dataverse.OwnedChildWrite;

namespace Sprk.Bff.Api.Tests.Domain.Dataverse;

/// <summary>
/// spaarkeai-word-add-in-r1 task 157, rule 5 of the update planner (owner 2026-12-15 "Server fills the type"; uac-r2 (a)–(d),
/// field-mapping-r1 placement): an update that moves the pair id to X, sends no pair type, and leaves exactly one agreement
/// lookup naming X has the pair type filled from the catalog row of that lookup's table, and rule 3 re-derives the display
/// from the filled type. Maintain-class (ADR-038, <c>tests/unit/domain/**</c>), beside <c>RegardingPairUpdatePlannerTests</c>.
/// </summary>
public sealed class RegardingPairRule5PlannerTests
{
    private static readonly Guid MatterType = Guid.Parse("a0157500-0000-4000-8000-000000000001");
    private static readonly Guid ProjectType = Guid.Parse("a0157500-0000-4000-8000-000000000002");
    private static readonly Guid Matter = Guid.Parse("a0157500-0000-4000-8000-0000000000a1");
    private static readonly Guid Project = Guid.Parse("a0157500-0000-4000-8000-0000000000b1");
    private static readonly Guid Invoice = Guid.Parse("a0157500-0000-4000-8000-0000000000c1");
    private static readonly Guid Row = Guid.Parse("a0157500-0000-4000-8000-0000000000f1");

    private static string MatterNameColumn => RegardingRecordType.GetPrimaryNameField("sprk_matter")!;
    private static string ProjectNameColumn => RegardingRecordType.GetPrimaryNameField("sprk_project")!;

    /// <summary>The path's reader, faked: the row, the catalog by id and by table, and the regarded record.</summary>
    private sealed class Reads
    {
        public RegardingPairRow? Row { get; set; }
        public Dictionary<Guid, RegardingPairType> Types { get; } = new()
        {
            [MatterType] = new RegardingPairType("sprk_matter", "sprk_matternumber"),
            [ProjectType] = new RegardingPairType("sprk_project", "sprk_projectnumber"),
        };

        /// <summary>The catalog by table: the active rows naming each table (a table not listed has none).</summary>
        public Dictionary<string, Guid[]> TypesByTable { get; } = new(StringComparer.OrdinalIgnoreCase)
        {
            ["sprk_matter"] = [MatterType],
            ["sprk_project"] = [ProjectType],
        };

        /// <summary>A status the catalog-by-table read fails with (null: it answers).</summary>
        public int? TypesOfTableStatus { get; set; }

        public Dictionary<Guid, Dictionary<string, string?>> Records { get; } = new()
        {
            [Matter] = new() { [MatterNameColumn] = "Acme v. Widget", ["sprk_matternumber"] = "M-0001" },
            [Project] = new() { [ProjectNameColumn] = "Project Alpha", ["sprk_projectnumber"] = "P-0001" },
        };

        public List<string> TablesAsked { get; } = new();
        public int RowReads { get; private set; }

        public RegardingPairReaders Readers => new(
            _ =>
            {
                RowReads++;
                return Task.FromResult(Row is { } row
                    ? RegardingPairRead<RegardingPairRow>.Ok(row)
                    : new RegardingPairRead<RegardingPairRow>(null, 404, null));
            },
            (id, _) => Task.FromResult(Types.TryGetValue(id, out var type)
                ? RegardingPairRead<RegardingPairType>.Ok(type)
                : new RegardingPairRead<RegardingPairType>(null, 404, null)),
            (_, id, _, _) => Task.FromResult(Records.TryGetValue(id, out var values)
                ? RegardingPairRead<IReadOnlyDictionary<string, string?>>.Ok(values)
                : new RegardingPairRead<IReadOnlyDictionary<string, string?>>(null, 404, null)),
            TypesOfTable: (table, _) =>
            {
                TablesAsked.Add(table);
                return Task.FromResult(TypesOfTableStatus is { } status
                    ? new RegardingPairRead<IReadOnlyList<Guid>>(null, status, null)
                    : RegardingPairRead<IReadOnlyList<Guid>>.Ok(TypesByTable.TryGetValue(table, out var ids) ? ids : []));
            });
    }

    private static RegardingPairRow RowOf(string? id = null, Guid? type = null, params (string Column, Guid Id)[] lookups) =>
        new(id, type, lookups.ToDictionary(l => l.Column, l => l.Id, StringComparer.OrdinalIgnoreCase));

    /// <summary>C filed to the matter: its pair (matter type, matter id) repeating its matter lookup.</summary>
    private static RegardingPairRow FiledToTheMatter() => RowOf(Matter.ToString("D"), MatterType, ("sprk_regardingmatter", Matter));

    /// <summary>The Outlook dialog's cross-type Change body (task 157): the project bound, the matter nulled, the new id, no type.</summary>
    private static Dictionary<string, object?> CrossTypeChange() => new()
    {
        ["sprk_RegardingProject@odata.bind"] = $"/sprk_projects({Project:D})",
        ["sprk_RegardingMatter@odata.bind"] = null,
        ["sprk_regardingrecordid"] = Project.ToString("D"),
    };

    private static Task<RegardingPairPlan> Plan(string table, Dictionary<string, object?> payload, Reads reads, bool lookupsAreMapped = false) =>
        PlanRegardingPairAsync(table, PairChangeOf(table, payload), reads.Readers, CancellationToken.None, lookupsAreMapped);

    private static void ShouldHaveTheProjectsDisplay(RegardingPairPlan plan)
    {
        plan.Columns["sprk_regardingrecordname"].Should().Be("Project Alpha");
        plan.Columns["sprk_regardingrecordnumber"].Should().Be("P-0001");
        plan.Columns["sprk_regardingrecordurl"].Should().Be(RegardingRecordType.BuildRecordUrl("sprk_project", Project.ToString("D")));
    }

    /// <summary>Rule 5 did not fire: no type is written, and the move is today's (rule 3 reads the OLD table for the new id).</summary>
    private static void ShouldBeWrittenAsSent(RegardingPairPlan plan)
    {
        plan.Failed.Should().BeFalse();
        plan.Columns.Should().NotContainKey(SecureRootInheritance.PairTypeColumn, "no type is filled; the write goes as sent");
    }

    // ── Must fire (uac-r2 (d)): one per pair family touched ──────────────────────────────────────────────────────────────

    [Fact]
    public async Task ACommunicationMovedFromAMatterToAProject_WithNoType_HasTheProjectTypeFilled_AndTheProjectsDisplay()
    {
        // Baseline before rule 5: rule 3 read the OLD (matter) type's table for the project id, got 404, and cleared the display;
        // the pair was left (matter type, project id).
        var reads = new Reads { Row = FiledToTheMatter() };

        var plan = await Plan("sprk_communication", CrossTypeChange(), reads);

        plan.Failed.Should().BeFalse();
        plan.Columns[SecureRootInheritance.PairTypeColumn].Should().Be(ProjectType, "(a) the type is the project table's catalog row");
        plan.Columns.Should().NotContainKey(SecureRootInheritance.PairIdColumn, "the update's own id stands");
        ShouldHaveTheProjectsDisplay(plan);
        plan.ClearsThePair.Should().BeFalse();
        reads.TablesAsked.Should().Equal("sprk_project");
    }

    [Fact]
    public async Task AnEventMovedFromAMatterToAProject_WithNoType_HasTheProjectTypeFilled_AndTheProjectsDisplay()
    {
        PairAgreementColumns("sprk_event").Should().Contain("sprk_regardingproject", "sprk_project", "the precondition");
        var reads = new Reads { Row = FiledToTheMatter() };

        var plan = await Plan("sprk_event", CrossTypeChange(), reads);

        plan.Columns[SecureRootInheritance.PairTypeColumn].Should().Be(ProjectType);
        ShouldHaveTheProjectsDisplay(plan);
    }

    [Fact]
    public async Task AnUntypedPair_MovedOntoTheOneLookupNamingIt_IsTyped()
    {
        var reads = new Reads { Row = RowOf(Matter.ToString("D"), lookups: ("sprk_regardingmatter", Matter)) };

        var plan = await Plan("sprk_communication", CrossTypeChange(), reads);

        plan.Columns[SecureRootInheritance.PairTypeColumn].Should().Be(ProjectType);
        ShouldHaveTheProjectsDisplay(plan);
    }

    [Fact]
    public async Task EveryDisplayColumnSent_TheTypeIsStillFilled_AndTheSentDisplayStands()
    {
        var payload = CrossTypeChange();
        payload["sprk_regardingrecordname"] = "Sent name";
        payload["sprk_regardingrecordnumber"] = "Sent number";
        payload["sprk_regardingrecordurl"] = "Sent url";

        var plan = await Plan("sprk_communication", payload, new Reads { Row = FiledToTheMatter() });

        plan.Columns[SecureRootInheritance.PairTypeColumn].Should().Be(ProjectType);
        plan.Columns.Keys.Should().NotContain(PairDisplayColumns, "columns the update itself sends are never overwritten");
    }

    [Fact]
    public async Task APush_FillsFromALookupTheRowKeeps()
    {
        // The push's own lookups are never candidates (below); a lookup the row already holds is.
        var reads = new Reads
        {
            Row = RowOf(Matter.ToString("D"), MatterType, ("sprk_regardingmatter", Matter), ("sprk_regardingproject", Project)),
        };

        var plan = await Plan("sprk_communication", new() { ["sprk_regardingrecordid"] = Project.ToString("D") }, reads,
            lookupsAreMapped: true);

        plan.Columns[SecureRootInheritance.PairTypeColumn].Should().Be(ProjectType);
    }

    [Fact]
    public async Task TheSameType_IsNotWrittenAgain_AndTheMoveIsTodays()
    {
        // Control: a same-type move by id (another matter) reads the catalog, but the type it finds is the row's own.
        var other = Guid.Parse("a0157500-0000-4000-8000-0000000000a2");
        var reads = new Reads { Row = FiledToTheMatter() };
        reads.Records[other] = new() { [MatterNameColumn] = "Beta v. Gamma", ["sprk_matternumber"] = "M-0002" };

        var plan = await Plan("sprk_communication", new()
        {
            ["sprk_RegardingMatter@odata.bind"] = $"/sprk_matters({other:D})",
            ["sprk_regardingrecordid"] = other.ToString("D"),
        }, reads);

        ShouldBeWrittenAsSent(plan);
        plan.Columns["sprk_regardingrecordname"].Should().Be("Beta v. Gamma");
    }

    // ── Must not fire ─────────────────────────────────────────────────────────────────────────────────────────────────

    [Fact]
    public async Task TheUpdateSendsAType_RuleFiveDoesNotApply_AndTheCatalogIsNotAskedByTable()
    {
        // (b): a type the body sends is decided by today's rules (the mismatch refusal is the re-file core's).
        var payload = CrossTypeChange();
        payload["sprk_RegardingRecordType@odata.bind"] = $"/sprk_recordtype_refs({MatterType:D})";
        var reads = new Reads { Row = FiledToTheMatter() };

        var plan = await Plan("sprk_communication", payload, reads);

        plan.Columns.Should().NotContainKey(SecureRootInheritance.PairTypeColumn, "the body's own type stands");
        reads.TablesAsked.Should().BeEmpty();
    }

    [Fact]
    public async Task TwoLookupsNamingTheNewId_NoFill()
    {
        // (c): counted are the agreement lookups the row will hold (the update's own and the row's kept ones) naming X — two.
        PairAgreementColumns("sprk_communication").Should().Contain("sprk_regardingorganization", "sprk_organization", "the precondition");
        var payload = CrossTypeChange();
        payload["sprk_RegardingOrganization@odata.bind"] = $"/sprk_organizations({Project:D})";
        var reads = new Reads { Row = FiledToTheMatter() };

        var plan = await Plan("sprk_communication", payload, reads);

        ShouldBeWrittenAsSent(plan);
        reads.TablesAsked.Should().BeEmpty();
    }

    [Fact]
    public async Task NoLookupNamingTheNewId_NoFill()
    {
        var reads = new Reads { Row = FiledToTheMatter() };

        var plan = await Plan("sprk_communication", new() { ["sprk_regardingrecordid"] = Project.ToString("D") }, reads);

        ShouldBeWrittenAsSent(plan);
        reads.TablesAsked.Should().BeEmpty();
    }

    [Theory]
    [InlineData(403)]
    [InlineData(404)]
    public async Task TheCatalogReadAnswers403Or404_NoFill_WrittenAsSent(int status)
    {
        var reads = new Reads { Row = FiledToTheMatter(), TypesOfTableStatus = status };

        var plan = await Plan("sprk_communication", CrossTypeChange(), reads);

        ShouldBeWrittenAsSent(plan);
        reads.TablesAsked.Should().Equal("sprk_project");
    }

    [Theory]
    [InlineData(0)]
    [InlineData(2)]
    public async Task TheCatalogNamesNoneOrSeveralRows_NoFill_WrittenAsSent(int rows)
    {
        var reads = new Reads { Row = FiledToTheMatter() };
        reads.TypesByTable["sprk_project"] = rows == 0 ? [] : [ProjectType, Guid.Parse("a0157500-0000-4000-8000-000000000003")];

        ShouldBeWrittenAsSent(await Plan("sprk_communication", CrossTypeChange(), reads));
    }

    [Theory]
    [InlineData(500)]
    [InlineData(503)]
    public async Task TheCatalogReadFailsOtherwise_IsTheReadsFailure_AndNothingIsPlanned(int status)
    {
        var reads = new Reads { Row = FiledToTheMatter(), TypesOfTableStatus = status };

        var plan = await Plan("sprk_communication", CrossTypeChange(), reads);

        plan.Failed.Should().BeTrue();
        plan.FailedStatus.Should().Be(status);
        plan.Columns.Should().BeEmpty("nothing is written");
    }

    [Fact]
    public async Task APush_NeverFillsFromALookupItMapsItself()
    {
        // Owner ruling Q2 (045a step 4½): the push's own lookups are mapped values, never candidates.
        var reads = new Reads { Row = FiledToTheMatter() };

        var plan = await Plan("sprk_communication", CrossTypeChange(), reads, lookupsAreMapped: true);

        ShouldBeWrittenAsSent(plan);
        reads.TablesAsked.Should().BeEmpty();
    }

    [Fact]
    public async Task TheIdTheRowAlreadyHolds_NoFill()
    {
        var reads = new Reads { Row = RowOf(Project.ToString("D"), MatterType, ("sprk_regardingproject", Project)) };

        var plan = await Plan("sprk_communication", new()
        {
            ["sprk_RegardingProject@odata.bind"] = $"/sprk_projects({Project:D})",
            ["sprk_regardingrecordid"] = Project.ToString("D"),
        }, reads);

        plan.Columns.Should().NotContainKey(SecureRootInheritance.PairTypeColumn);
        reads.TablesAsked.Should().BeEmpty();
    }

    [Fact]
    public async Task AStampColumn_WhileAnIntermediateIsBound_IsNoCandidate()
    {
        // The to-do is filed under an invoice: its matter column is the invoice's I-1 stamp, never the lookup the pair names.
        PairAgreementColumns("sprk_todo").Should().ContainKeys("sprk_regardingmatter", "sprk_regardinginvoice");
        var reads = new Reads { Row = RowOf(Invoice.ToString("D"), null, ("sprk_regardinginvoice", Invoice)) };

        var plan = await Plan("sprk_todo", new()
        {
            ["sprk_RegardingMatter@odata.bind"] = $"/sprk_matters({Matter:D})",
            ["sprk_regardingrecordid"] = Matter.ToString("D"),
        }, reads);

        plan.Columns.Should().NotContainKey(SecureRootInheritance.PairTypeColumn);
        reads.TablesAsked.Should().BeEmpty();
    }

    [Fact]
    public async Task TheProject_AndATableWithNoPair_AreStillNotPlanned()
    {
        var reads = new Reads { Row = FiledToTheMatter() };

        (await Plan("sprk_project", CrossTypeChange(), reads)).Should().BeSameAs(RegardingPairPlan.Nothing, "the project's pair is BFF-managed");
        (await Plan("sprk_matter", CrossTypeChange(), reads)).Should().BeSameAs(RegardingPairPlan.Nothing);
        reads.RowReads.Should().Be(0);
        reads.TablesAsked.Should().BeEmpty();
    }

    // ── The app-only reader: the type is bound by the table's own navigation property ──────────────────────────────────

    [Fact]
    public async Task AppOnly_AnInvoiceMovedFromAMatterToAProject_IsTypedByTheInvoicesOwnNavigationProperty()
    {
        var agreement = PairAgreementColumns("sprk_invoice");
        var matterColumn = agreement.First(c => c.Value == "sprk_matter").Key;
        var projectColumn = agreement.First(c => c.Value == "sprk_project").Key;
        var entities = new Mock<IGenericEntityService>(MockBehavior.Strict);
        entities.Setup(e => e.RetrieveAsync("sprk_invoice", Row, It.IsAny<string[]>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new Entity("sprk_invoice", Row)
            {
                [matterColumn] = new EntityReference("sprk_matter", Matter),
                [SecureRootInheritance.PairIdColumn] = Matter.ToString("D"),
                [SecureRootInheritance.PairTypeColumn] = new EntityReference("sprk_recordtype_ref", MatterType),
            });
        QueryExpression? asked = null;
        entities.Setup(e => e.RetrieveMultipleAsync(It.IsAny<QueryExpression>(), It.IsAny<CancellationToken>()))
            .Callback((QueryExpression q, CancellationToken _) => asked = q)
            .ReturnsAsync(new EntityCollection([new Entity("sprk_recordtype_ref", ProjectType)]));
        entities.Setup(e => e.RetrieveAsync("sprk_recordtype_ref", ProjectType, It.IsAny<string[]>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new Entity("sprk_recordtype_ref", ProjectType) { ["sprk_recordlogicalname"] = "sprk_project" });

        var written = await KeepRegardingPairWholeAppOnlyAsync(entities.Object, "sprk_invoice", Row, new()
        {
            [projectColumn] = new EntityReference("sprk_project", Project),
            [matterColumn] = null,
            [SecureRootInheritance.PairIdColumn] = Project.ToString("D"),
        }, "UpdateRecord", null, default);

        written.Should().ContainKey("sprk_regardingrecordtype@odata.bind").WhoseValue.Should().Be($"/sprk_recordtype_refs({ProjectType:D})");
        written.Should().NotContainKey("sprk_RegardingRecordType@odata.bind", "the invoice's navigation property is lower-case");
        asked!.EntityName.Should().Be("sprk_recordtype_ref");
        asked.Criteria.Conditions.Should().Contain(c => c.AttributeName == "sprk_recordlogicalname" && Equals(c.Values.Single(), "sprk_project"));
    }
}
