using FluentAssertions;
using Sprk.Bff.Api.Api;
using Sprk.Bff.Api.Services.Dataverse;
using Sprk.Bff.Api.Services.Office;
using Sprk.Bff.Api.Services.RecordCreation;
using Xunit;

namespace Sprk.Bff.Api.Tests.Domain.Dataverse.RecordCreation;

/// <summary>
/// The per-table create rules registry (field-mapping-server-write-path-r1 task 012, spec FR-11). The five column lists
/// it replaces are now views over it; each view must hold exactly what its list held before the registry, because the
/// create paths that read them (the child-records route, the chat create tool, the Office quick-create) must not change.
/// The expected values are the pre-change list contents, copied from the source at 83bf5cfa8 (task 012 notes,
/// "Inventory"). Pure data and lookups, no I/O — hence <c>tests/unit/domain/**</c> (ADR-038 §2 path 6).
/// </summary>
public class RecordTableRulesTests
{
    // ── The views equal the pre-change lists ─────────────────────────────────────────────────────────────────────────

    [Fact]
    public void ServerOwnedColumns_View_EqualsThePreRegistryList()
    {
        OwnedChildWrite.ServerOwnedColumns.Should().BeEquivalentTo(
            "ownerid", "owninguser", "owningteam", "owningbusinessunit",
            "createdby", "createdon", "createdonbehalfby",
            "modifiedby", "modifiedon", "modifiedonbehalfby",
            "overriddencreatedon", "importsequencenumber");
        OwnedChildWrite.ServerOwnedColumns.Contains("OwnerId").Should().BeTrue("the list was case-insensitive");
    }

    [Fact]
    public void RootServerOwnedColumns_View_EqualsThePreRegistryList_PlusTheMonitoringFlag()
    {
        // Task 017: the route's view was deleted when the route moved onto the service; the registry entry it viewed is read.
        var workAssignment = RecordTableRules.Get("sprk_workassignment").TableServerOwnedColumns;
        workAssignment.Should().BeEquivalentTo(
            "sprk_containerid", "sprk_securitybu", "sprk_accesspermission", "sprk_dontmonitor");
        workAssignment.Contains("SPRK_ContainerId").Should().BeTrue("the list was case-insensitive");
    }

    // The pre-registry lists plus #2220: the secure flag and the access columns are the BFF's own on every secure root.
    private static readonly string[] SecureRootAccessColumns =
        ["sprk_issecure", "sprk_accesspermission", "sprk_accessinheritance", "sprk_securitybu"];

    [Fact]
    public void MatterMappingProtectedColumns_EqualThePreRegistryList_PlusTheSecureRootAccessColumns()
    {
        // Task 018c: the Office core's view over this set is deleted; the pin stays on the registry, its one source.
        RecordTableRules.Get("sprk_matter").MappingProtectedColumns.Should().BeEquivalentTo(
            ["sprk_matternumber", "ownerid", "sprk_containerid", "sprk_createdbyperson", .. SecureRootAccessColumns]);
        RecordTableRules.Get("sprk_matter").MappingProtectedColumns.Contains("SPRK_MatterNumber").Should().BeTrue("the list was case-insensitive");
    }

    [Fact]
    public void ProjectMappingProtectedColumns_EqualThePreRegistryList_PlusTheSecureRootAccessColumns()
    {
        RecordTableRules.Get("sprk_project").MappingProtectedColumns.Should().BeEquivalentTo(
            ["sprk_projectnumber", "ownerid", "sprk_containerid", "sprk_createdbyperson", .. SecureRootAccessColumns]);
        RecordTableRules.Get("sprk_project").MappingProtectedColumns.Contains("Sprk_IsSecure").Should().BeTrue("the list was case-insensitive");
    }

    [Fact]
    public void MatterAndProjectMappingProtectedColumns_StayPerTable_NotMerged()
    {
        // Task 031: a merged set would newly skip a mapping rule targeting sprk_projectnumber on a MATTER create.
        RecordTableRules.Get("sprk_matter").MappingProtectedColumns.Should().NotContain("sprk_projectnumber");
        RecordTableRules.Get("sprk_project").MappingProtectedColumns.Should().NotContain("sprk_matternumber");
    }

    // ── #2220: the secure flag and access columns are never mapped, identically on every secure root ────────────────────

    /// <summary>The secure roots, from the registry that names them (<see cref="RecordCreatorPerson.StampedTables"/>), so a new one is included.</summary>
    public static TheoryData<string> SecureRoots()
    {
        var data = new TheoryData<string>();
        foreach (var root in RecordCreatorPerson.StampedTables.Order())
            data.Add(root);
        return data;
    }

    [Theory]
    [MemberData(nameof(SecureRoots))]
    public void UnifiedCreate_EverySecureRoot_ProtectsExactlyTheSameSecureFlagAndAccessColumnsFromMapping(string table)
    {
        // The set the unified service applies to a mapping rule (registry ∪ table-owned ∪ the secure-root additions).
        var protectedFromMapping = RecordCreationService.ProtectedFromMapping(table, RecordTableRules.Get(table), null);

        protectedFromMapping.Intersect(SecureRootAccessColumns, StringComparer.OrdinalIgnoreCase)
            .Should().BeEquivalentTo(SecureRootAccessColumns, $"{table}: the four columns are the BFF's own (#2220)");
    }

    [Fact]
    public void SecureRootAccessColumns_AreNotProtectedOnAnOrdinaryChild()
    {
        // Must not fire: a child's access columns (a document's sprk_accesspermission) stay fill-only, task 014.
        RecordCreationService.ProtectedFromMapping("sprk_document", RecordTableRules.Get("sprk_document"), null)
            .Should().NotContain("sprk_accesspermission").And.NotContain("sprk_issecure").And.NotContain("sprk_securitybu");
    }

    [Fact]
    public void ForPersonColumns_View_EqualsThePreRegistryMap()
    {
        OwnedChildWrite.ForPersonColumns.Should().BeEquivalentTo(new Dictionary<string, OwnedChildWrite.ForPersonColumn>
        {
            ["sprk_todo"] = new("sprk_assignedto", "contact"),
            ["sprk_event"] = new("sprk_assignedto", "contact"),
            ["sprk_matter"] = new("sprk_assignedtointernal", "contact"),
            ["sprk_project"] = new("sprk_assignedtointernal", "contact"),
            ["sprk_workassignment"] = new("sprk_assignedtointernal", "contact"),
            ["sprk_communication"] = new("sprk_sentby", "systemuser"),
        });
        OwnedChildWrite.ForPersonColumns.ContainsKey("SPRK_Todo").Should().BeTrue("the map was case-insensitive");
        OwnedChildWrite.ForPersonColumns.ContainsKey("sprk_memo").Should().BeFalse("a table not listed has no 'for' column");
    }

    // ── Lookups ──────────────────────────────────────────────────────────────────────────────────────────────────────

    [Theory]
    [InlineData("sprk_notaregisteredtable")]
    [InlineData("")]
    [InlineData(null)]
    public void Find_TableWithNoEntry_ReturnsNull(string? table)
    {
        RecordTableRules.Find(table).Should().BeNull();
    }

    [Fact]
    public void Get_TableWithNoEntry_ThrowsNamingTheTable()
    {
        var act = () => RecordTableRules.Get("sprk_notaregisteredtable");

        act.Should().Throw<KeyNotFoundException>().WithMessage("*sprk_notaregisteredtable*");
    }

    [Fact]
    public void Find_IgnoresCaseAndPadding()
    {
        RecordTableRules.Find("  SPRK_Matter ")!.Table.Should().Be("sprk_matter");
    }

    // ── Per-table facts the old lists did not carry ──────────────────────────────────────────────────────────────────

    [Theory]
    [InlineData("sprk_matter", "sprk_matternumber")]
    [InlineData("sprk_project", "sprk_projectnumber")]
    [InlineData("sprk_budget", "sprk_budgetnumber")] // task 167 (D-193): BUD-{SEQNUM:6}
    [InlineData("sprk_event", "sprk_eventnumber")] // #2515: EVT-{SEQNUM:6}
    public void AutonumberColumn_IsTheNumberingSchemaColumn_AndIsProtectedFromMapping(string table, string column)
    {
        var rule = RecordTableRules.Get(table);

        rule.AutonumberColumn.Should().Be(column);
        rule.MappingProtectedColumns.Should().Contain(column, "a mapped number would pre-empt the platform sequence (task 076)");
    }

    // Task 167 (D-193): the rule says the platform fills the number, so the solution source must declare the format on that very column.
    [Theory]
    [InlineData("sprk_Matter", "sprk_matternumber", "MAT-{SEQNUM:6}")]
    [InlineData("sprk_Project", "sprk_projectnumber", "PRJ-{SEQNUM:6}")]
    [InlineData("sprk_Budget", "sprk_budgetnumber", "BUD-{SEQNUM:6}")]
    [InlineData("sprk_Event", "sprk_eventnumber", "EVT-{SEQNUM:6}")] // #2515
    public void AutonumberColumn_IsDeclaredWithItsSeqnumFormat_InTheSolutionSource(string folder, string column, string format)
    {
        var entityXml = System.Xml.Linq.XDocument.Load(Path.Combine(
            RepoRoot(), "src", "dataverse", "solutions", "SpaarkeMaster", "Entities", folder, "Entity.xml"));

        var attribute = entityXml.Descendants("attribute")
            .Single(a => string.Equals((string?)a.Element("LogicalName"), column, StringComparison.Ordinal));

        ((string?)attribute.Element("AutoNumberFormat")).Should().Be(format);
        RecordTableRules.Get(folder.ToLowerInvariant()).AutonumberColumn.Should().Be(column);
    }

    private static string RepoRoot()
    {
        var dir = AppContext.BaseDirectory;
        while (dir is not null)
        {
            var git = Path.Combine(dir, ".git");
            if (Directory.Exists(git) || File.Exists(git))
                return dir;
            dir = Directory.GetParent(dir)?.FullName;
        }

        throw new InvalidOperationException("Repository root not found above " + AppContext.BaseDirectory);
    }

    [Theory]
    [InlineData("sprk_invoice")]
    [InlineData("sprk_billingevent")]
    public void MappingProtectedColumns_TheInvoiceFamilysCoreLookups_AreNeverMapped(string table)
    {
        // Task 014 (ebilling-r1's review of 013, item 3): InvoiceFamilyCoreRecordGuard.CoreRecordLookups on work/ebilling-r1
        // (TypedMatterProjectPlusRegardingWorkAssignment) — a row names exactly ONE core record, the caller's.
        // ebilling-r1 082c-2 (uac-r2 2026-11-04): sprk_invoice also protects its review detail, which only typed BFF writers derive.
        string[] expected = table == "sprk_invoice"
            ? ["sprk_matter", "sprk_project", "sprk_regardingworkassignment", "sprk_reviewdetail",
                // ebilling-r1 task 166 fix round (EB-D-200): the billed total and the five derived totals, written only by typed finance writers.
                "sprk_totalamount", "sprk_feestotal", "sprk_expensestotal", "sprk_lineadjustmentstotal", "sprk_invoiceadjustmentstotal", "sprk_approvedtotal",
                // ebilling-r1 task 165d (EB-D-207): the AP export claim, set and cleared only by AP export.
                "sprk_billingexport"]
            : ["sprk_matter", "sprk_project", "sprk_regardingworkassignment"];
        RecordTableRules.Get(table).MappingProtectedColumns.Should().BeEquivalentTo(expected);
        RecordTableRules.Get(table).MappingProtectedColumns.Contains("SPRK_Matter").Should().BeTrue("case-insensitive, as every list");
    }

    [Fact]
    public void MappingProtectedColumns_ADocumentsAccessInheritance_IsNeverMapped_ItsAccessPermissionStaysFillOnly()
    {
        // Task 014 (unified-access-control-r2 D7 / #2169): the BFF writes sprk_accessinheritance; sprk_accesspermission is a
        // value a mapping may fill when the caller left it empty.
        var document = RecordTableRules.Get("sprk_document");

        document.MappingProtectedColumns.Should().BeEquivalentTo(Sprk.Bff.Api.Services.Access.AccessInheritance.Column);
        document.MappingProtectedColumns.Should().NotContain("sprk_accesspermission");
        Sprk.Bff.Api.Services.Access.AccessInheritance.Column.Should().Be("sprk_accessinheritance");
    }

    [Fact]
    public void MappingProtectedColumns_AreDeclaredOnlyOnTheTablesThatNeedThem()
    {
        RecordTableRules.All.Where(r => r.MappingProtectedColumns.Count > 0).Select(r => r.Table)
            .Should().BeEquivalentTo("sprk_matter", "sprk_project", "sprk_invoice", "sprk_billingevent", "sprk_document", "sprk_budget",
                // #2515: the event's platform number (EVT-{SEQNUM:6}).
                "sprk_event",
                // Task 017 (coordinator item 8): the other four invoice-family tables protect their core lookups too.
                "sprk_invoicesubmission", "sprk_invoiceapproval", "sprk_externalidentifier", "sprk_invoicecorrection",
                // ebilling-r1 DEF-061: the Procedure Version's publish stamp, written only by ProcedureService.
                "sprk_procedureversion",
                // ebilling-r1 #4482: who retired a Procedure or published a rate card, and when.
                "sprk_procedure", "sprk_ratecard",
                // spaarke-ip-module-r1 task 021 (reference numbers, the derived identity) and 030 (the family stamp, the
                // family's owner and access columns): the IP tables' own protected columns.
                "sprk_ipfamily", "sprk_ipright", "sprk_iprightlink", "sprk_ipinventorlink", "sprk_ipownership",
                // spaarke-ip-module-r1 task 029d: onboarding's landing columns, the import writer's on every IP record table.
                "sprk_ipinventor",
                // task 051: the class rows and design items (the family stamp, and the same landing columns).
                "sprk_iptrademarkclass", "sprk_ipdesignitem",
                // task 063b: the renewal period (the family stamp, the landing columns, who decided).
                "sprk_iprenewal",
                // #4311: a communication's access record, as a document's.
                "sprk_communication");
    }

    // ── Task 017 (coordinator item 8): every invoice-family table's core lookups are mapping-protected ───────────────

    public static TheoryData<string> InvoiceFamilyTables() => new(InvoiceFamilyCoreRecordGuard.CoreRecordLookups.Keys);

    /// <summary>The guard's core lookups of <paramref name="table"/> that <paramref name="protectedColumns"/> leaves mappable.</summary>
    private static IReadOnlyList<string> UnprotectedCoreLookups(string table, IReadOnlySet<string> protectedColumns) =>
        InvoiceFamilyCoreRecordGuard.CoreRecordLookups[table].Select(l => l.Column).Where(c => !protectedColumns.Contains(c)).ToArray();

    [Theory]
    [MemberData(nameof(InvoiceFamilyTables))]
    public void MappingProtectedColumns_EveryInvoiceFamilyTable_CoversEveryCoreLookupItsGuardReads(string table)
    {
        // A mapping that filled a SECOND core lookup would fail a valid create with invoice_family_multiple_core_records; the
        // protected set is derived from the guard, so it covers every core lookup the guard reads, on every family table.
        var rule = RecordTableRules.Find(table);
        rule.Should().NotBeNull($"{table} is an invoice-family table, so the registry declares it");
        UnprotectedCoreLookups(table, rule!.MappingProtectedColumns).Should().BeEmpty();
        rule.PreWriteRules.Should().Contain(RecordTableRules.InvoiceFamilyRule);
    }

    [Fact]
    public void MappingProtectedColumns_TheCoreLookupCheck_FiresOnASetMissingOne()
    {
        // Must fire: the check above finds a core lookup a protected set leaves mappable.
        var missingProject = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "sprk_regardingmatter", "sprk_regardingworkassignment" };
        UnprotectedCoreLookups("sprk_invoicesubmission", missingProject).Should().Equal("sprk_regardingproject");
        UnprotectedCoreLookups("sprk_invoice", new HashSet<string>()).Should()
            .BeEquivalentTo("sprk_matter", "sprk_project", "sprk_regardingworkassignment");
    }

    // ── Task 017 (#1608, decision 2b): one server-owned set on every secure root; a document's access record ─────────

    [Theory]
    [InlineData("sprk_matter")]
    [InlineData("sprk_project")]
    [InlineData("sprk_workassignment")]
    public void TableServerOwnedColumns_EverySecureRoot_RefusesTheSameFourColumns(string table) =>
        RecordTableRules.Get(table).TableServerOwnedColumns.Should().BeEquivalentTo(
            "sprk_containerid", "sprk_securitybu", "sprk_accesspermission", "sprk_dontmonitor");

    [Fact]
    public void TableServerOwnedColumns_ADocument_RefusesItsAccessInheritance_NotItsAccessPermission()
    {
        var document = RecordTableRules.Get("sprk_document").TableServerOwnedColumns;
        document.Should().BeEquivalentTo(Sprk.Bff.Api.Services.Access.AccessInheritance.Column);
        document.Should().NotContain(InheritedAccessPermission.Column, "UAC-r2 D7: a caller may fill it at create");
    }

    [Fact]
    public void Kind_TheThreeSecureRootsAreRoots_EveryOtherTableIsAChild()
    {
        RecordTableRules.All.Where(r => r.Kind == RecordTableKind.Root).Select(r => r.Table)
            .Should().BeEquivalentTo(RecordCreatorPerson.StampedTables.Append("sprk_ipfamily"),
                // spaarke-ip-module-r1 task 030: the IP family is a secure root (SecureChildLineage.NonGrantRoots) that carries
                // no creator person column (docs/data-model/sprk_ipfamily.md); the three external-grant roots carry it.
                "the roots are the creator-stamped roots and the IP family");
    }

    [Theory]
    [InlineData("sprk_signal")]
    [InlineData("sprk_decisionrecord")]
    [InlineData("sprk_budgetrevision")]
    public void MappingApplies_OntologyWriterTables_AreExcludedByANamedRule(string table)
    {
        var rule = RecordTableRules.Get(table);

        rule.MappingApplies.Should().BeFalse("§0.3 binds their content (ontology-r1)");
        rule.MappingExclusion!.Name.Should().Be("OntologyContentIsNotMapped");
    }

    [Theory]
    [InlineData("sprk_signal")]
    [InlineData("sprk_decisionrecord")]
    [InlineData("sprk_budgetrevision")]
    public void CreatedOnlyByItsWriter_OntologyWriterTables_AreFlagged(string table)
    {
        // Task 042c fix round 4 (owner decision 2026-11-04, ontology D-204): created only by their writers; the service refuses them.
        RecordTableRules.Get(table).CreatedOnlyByItsWriter.Should().BeTrue();
    }

    [Fact]
    public void CreatedOnlyByItsWriter_IsTheThreeOntologyWriterTables_TheInvoiceCorrection_TheImportBatch_TheProcessingJob_AndTheOutbox()
    {
        // spaarke-data-onboarding-r1 task 036b (uac-r2 gate review): an import batch is created and moved only by its writers.
        RecordTableRules.All.Where(r => r.CreatedOnlyByItsWriter).Select(r => r.Table)
            .Should().BeEquivalentTo("sprk_signal", "sprk_decisionrecord", "sprk_budgetrevision", "sprk_importbatch", "sprk_invoicecorrection", "sprk_processingjob",
                // spaarke-ip-module-r1 task 037b (b1): the family wizard run row, written only by IpWizardRunWriter.
                "sprk_ipwizardrun",
                "sprk_rulesimulation", "sprk_docketreminder", "sprk_renewalcheck", "sprk_notificationoutbox");
    }

    [Fact]
    public void NotificationOutbox_IsWriterOnly_SoEveryGenericCreateUpdateAndDeleteIsRefused()
    {
        // See #4168: OutboxService is the table's one writer (app-only, through IGenericEntityService). Unregistered, the chat create tool
        // posted a caller's row as the caller (the table is per-user), and the delivery drain pushed it to its owner.
        var rule = RecordTableRules.Get("sprk_notificationoutbox");
        rule.CreatedOnlyByItsWriter.Should().BeTrue();
        rule.GenericCreateRefused.Should().BeTrue();

        RecordTableRules.RefuseWriterOnlyTableUpdate(" SPRK_NotificationOutbox ")!.RefusalCode
            .Should().Be(RecordTableRules.ChangedOnlyByItsWriterReasonCode);
        RecordTableRules.RefuseWriterOnlyTableDelete("sprk_notificationoutbox")!.RefusalCode
            .Should().Be(RecordTableRules.RemovedOnlyByItsWriterReasonCode);
    }

    [Fact]
    public void ProcessingJob_IsWriterOnly_SoEveryGenericCreateUpdateAndDeleteIsRefused()
    {
        // uac-r2 access review of spaarke-rules-engine-r1 task 401: a system-started playbook run reaches the generic update paths with the
        // table and id from its config; an app-only write there resets modifiedby to the BFF user and would defeat the rules run row's identity
        // check. The typed writers (Office job store, intake run store, rules run recorder) never use these paths.
        var rule = RecordTableRules.Get("sprk_processingjob");
        rule.CreatedOnlyByItsWriter.Should().BeTrue();
        rule.GenericCreateRefused.Should().BeTrue();

        RecordTableRules.RefuseWriterOnlyTableUpdate(" SPRK_ProcessingJob ")!.RefusalCode
            .Should().Be(RecordTableRules.ChangedOnlyByItsWriterReasonCode);
        RecordTableRules.RefuseWriterOnlyTableDelete("sprk_processingjob")!.RefusalCode
            .Should().Be(RecordTableRules.RemovedOnlyByItsWriterReasonCode);
    }

    [Fact]
    public void RuleSimulation_IsWriterOnly_SoEveryGenericCreateUpdateAndDeleteIsRefused()
    {
        // spaarke-rules-engine-r1 task 413a-2 (design escalation D4): a recalculation change set's counts, status and report lookup are what is
        // approved and what rollback reads; the generic paths run app-only as the only identity with Write on the table. Must fire: create, update
        // (any column, sprk_name included) and delete are refused for the table, however it is spelled.
        var rule = RecordTableRules.Get("sprk_rulesimulation");
        rule.CreatedOnlyByItsWriter.Should().BeTrue();
        rule.GenericCreateRefused.Should().BeTrue();
        RecordTableRules.RefuseWriterOnlyTableUpdate(" SPRK_RuleSimulation ")!.RefusalCode
            .Should().Be(RecordTableRules.ChangedOnlyByItsWriterReasonCode);
        RecordTableRules.RefuseWriterOnlyTableDelete("sprk_rulesimulation")!.RefusalCode
            .Should().Be(RecordTableRules.RemovedOnlyByItsWriterReasonCode);

        // Nothing else is declared: not mapped into, no owner exception, no "for" person, no defaults, no column sets, not search-indexed.
        rule.Kind.Should().Be(RecordTableKind.Child);
        rule.GenericCreateOnlyRefused.Should().BeFalse("the whole table is writer-only, not only its create");
        rule.WriterOnlyColumns.Should().BeEmpty("the table-level refusal already covers every column");
        rule.MappingProtectedColumns.Should().BeEmpty();
        rule.TableServerOwnedColumns.Should().BeEmpty();
        rule.FixedAfterCreateColumns.Should().BeEmpty();
        rule.ServerDefaults.Should().BeEmpty();
        rule.PreWriteRules.Should().BeEmpty();
        rule.ForPerson.Should().BeNull();
        rule.OwnershipException.Should().BeNull();
        rule.AutonumberColumn.Should().BeNull();
        rule.SearchIndexed.Should().BeFalse();

        // Must not fire: the neighbouring rules tables the registration does not name keep every generic path (a rule set and a Stored File,
        // which holds the change set's report, are written through their own services but are not registered writer-only tables).
        foreach (var neighbour in new[] { "sprk_ruleset", "sprk_storedfile", "sprk_rulesimulations", "sprk_rulesimulation_x" })
        {
            RecordTableRules.RefuseWriterOnlyTableUpdate(neighbour).Should().BeNull(neighbour);
            RecordTableRules.RefuseWriterOnlyTableDelete(neighbour).Should().BeNull(neighbour);
            RecordTableRules.Find(neighbour).Should().BeNull(neighbour);
        }
    }

    [Fact]
    public void GenericCreateRefused_IsTheWriterOnlyTables_PlusTheInvoiceLine_WhoseCreateAloneIsRefused()
    {
        // ebilling-r1 task 164a-1 (uac-r2 Q6): an invoice line's generic create is refused; its update and delete are not.
        // ebilling-r1 DEF-061: and a Procedure Version, which only ProcedureService creates (registered for its writer-only publish stamp).
        // Consolidation task 062 (uac-r2 review): and the playbook run row, which only PlaybookRunRecordStore writes (registered for its two
        // writer-only person columns). Task 418 (uac-r2 pass 1 item 2): and the policy and policy version (their rule columns).
        // spaarke-ip-module-r1 task 063b: and the renewal period, created only by its app-only writers (W3, the import).
        RecordTableRules.All.Where(r => r.GenericCreateOnlyRefused).Select(r => r.Table)
            .Should().Equal("sprk_billingevent", "sprk_procedureversion", "sprk_procedure", "sprk_ratecard", "sprk_playbookrun", "sprk_iprenewal", "sprk_policy", "sprk_policyversion");
        RecordTableRules.All.Where(r => r.GenericCreateRefused).Select(r => r.Table)
            .Should().BeEquivalentTo("sprk_signal", "sprk_decisionrecord", "sprk_budgetrevision", "sprk_importbatch", "sprk_invoicecorrection", "sprk_processingjob", "sprk_rulesimulation",
                "sprk_docketreminder", "sprk_renewalcheck", "sprk_notificationoutbox", "sprk_billingevent", "sprk_procedureversion", "sprk_procedure", "sprk_ratecard", "sprk_playbookrun", "sprk_policy", "sprk_policyversion",
                // spaarke-ip-module-r1 task 037b (b1): the family wizard run row, written only by IpWizardRunWriter.
                "sprk_ipwizardrun",
                // task 063b: the renewal period.
                "sprk_iprenewal");

        var line = RecordTableRules.Get("sprk_billingevent");
        line.CreatedOnlyByItsWriter.Should().BeFalse("the update and delete refusals read this flag alone");
        RecordTableRules.RefuseWriterOnlyTableUpdate("sprk_billingevent").Should().BeNull("D-96 updates a line generically");
        RecordTableRules.RefuseWriterOnlyTableDelete("sprk_billingevent").Should().BeNull("delete is unchanged");
        // The rest of the line's entry is as before.
        line.PreWriteRules.Should().NotBeEmpty();
        line.MappingApplies.Should().BeTrue();
    }

    [Theory]
    [InlineData("task")]
    [InlineData("contact")]
    [InlineData("account")]
    public void ChatPlatformTables_DeclareOnlyWhatTheOwnedCreateAppliesToday(string table)
    {
        // Task 017-d2 (owner decision 2026-10-30, option b): registered for the chat create, keeping today's behaviour.
        var rule = RecordTableRules.Get(table);

        rule.Kind.Should().Be(RecordTableKind.Child);
        rule.MappingApplies.Should().BeFalse("the chat create maps nothing today");
        rule.MappingExclusion!.Name.Should().Be("ChatPlatformTableIsNotMapped");
        rule.OwnershipException.Should().BeNull("the owner is the resolver's team, as today");
        rule.TableServerOwnedColumns.Should().BeEmpty();
        rule.MappingProtectedColumns.Should().BeEmpty();
        rule.AutonumberColumn.Should().BeNull();
        rule.ForPerson.Should().BeNull();
        rule.ServerDefaults.Should().BeEmpty();
        rule.SearchIndexed.Should().BeFalse();
        rule.OptionalReferenceLookups.Should().BeEmpty();
        rule.PreWriteRules.Should().BeEmpty();
    }

    [Fact]
    public void MappingApplies_EveryOtherTable_IsTrue()
    {
        RecordTableRules.All.Where(r => !r.MappingApplies).Select(r => r.Table)
            .Should().BeEquivalentTo("sprk_signal", "sprk_decisionrecord", "sprk_budgetrevision", "task", "contact", "account",
                // data-onboarding task 015 (Q-F5): registered unmapped (OrganizationIsNotMapped).
                "sprk_organization",
                // spaarke-ip-module-r1 task 037b (b1): IpWizardRunIsNotMapped.
                "sprk_ipwizardrun");
    }

    [Fact]
    public void SearchIndexed_IsTheSixIndexedTablesOnly()
    {
        // Task 039 (FR-38): work assignment, event and invoice join matter, project and document (was: the last three only).
        RecordTableRules.All.Where(r => r.SearchIndexed).Select(r => r.Table)
            .Should().BeEquivalentTo("sprk_matter", "sprk_project", "sprk_document", "sprk_workassignment", "sprk_event", "sprk_invoice");
    }

    /// <summary>Round 2 (S3): the name shape is anchored with \A...\z, so a trailing newline (which "$" accepts) is not an index name.</summary>
    [Theory]
    [InlineData("spaarke-files-index\n")]
    [InlineData("spaarke-files-index\r\n")]
    [InlineData("a\nb")]
    public void LoggableIndexName_ANameWithALineBreak_IsNotAnIndexName(string name)
    {
        RecordTableRules.LoggableIndexName(name).Should().Be($"<not an index name> (length {name.Length})");
    }

    [Theory]
    [InlineData("spaarke-files-index")]
    [InlineData("a")]
    public void LoggableIndexName_AnIndexName_IsLoggedAsIs(string name)
    {
        RecordTableRules.LoggableIndexName(name).Should().Be(name);
    }

    // ── Round 3 (G3): the one update-path drop sequence ──────────────────────────────────────────────────────────────

    private static readonly Guid UpdatedRowId = Guid.Parse("a0390000-0000-4000-8000-0000000000c1");

    private static Dictionary<string, object?> Fields(params string[] keys) => keys.ToDictionary(k => k, _ => (object?)"v");

    [Fact]
    public void DropSearchIndexFromUpdate_OnlyTheIndex_EmptiesTheDictionary_AndLogsOncePerColumn()
    {
        var log = new Sprk.Bff.Api.Tests.Integration.DataMutation.RecordOwnership.CapturingLog<object>();
        var fields = Fields("sprk_searchindexname", "sprk_AI_Search_Index@odata.bind");

        var result = RecordTableRules.DropSearchIndexFromUpdate(
            " SPRK_Event ", UpdatedRowId, fields, RecordTableRules.SearchIndexOriginMapping, log);

        result.Should().Be((true, true));
        fields.Should().BeEmpty();
        log.Messages.Should().HaveCount(2).And.OnlyContain(m => m.Contains("table=sprk_event") && m.Contains($"record={UpdatedRowId}")
            && m.Contains("origin=mapping") && m.Contains("unchanged"), "the table name is logged trimmed and lower-cased");
    }

    [Fact]
    public void DropSearchIndexFromUpdate_WithOtherColumns_RemovesTheIndex_AndDoesNotEmpty()
    {
        var log = new Sprk.Bff.Api.Tests.Integration.DataMutation.RecordOwnership.CapturingLog<object>();
        var fields = Fields("sprk_description", "sprk_searchindexname");

        var result = RecordTableRules.DropSearchIndexFromUpdate(
            "sprk_workassignment", UpdatedRowId, fields, RecordTableRules.SearchIndexOriginCaller, log);

        result.Should().Be((true, false));
        fields.Keys.Should().Equal("sprk_description");
    }

    [Theory]
    [InlineData("sprk_todo")]
    [InlineData(null)]
    public void DropSearchIndexFromUpdate_ATableThatDoesNotOwnItsIndex_ChangesNothing(string? table)
    {
        var log = new Sprk.Bff.Api.Tests.Integration.DataMutation.RecordOwnership.CapturingLog<object>();
        var fields = Fields("sprk_searchindexname");

        RecordTableRules.DropSearchIndexFromUpdate(table, UpdatedRowId, fields, RecordTableRules.SearchIndexOriginCaller, log)
            .Should().Be((false, false));
        fields.Keys.Should().Equal("sprk_searchindexname");
        log.Messages.Should().BeEmpty();
    }

    /// <summary>The rule lives inside the helper: a payload empty BEFORE the drop is not "emptied" (its caller keeps its own refusal).</summary>
    [Fact]
    public void DropSearchIndexFromUpdate_APayloadEmptyBeforeAnyDrop_IsNotEmptied_AndLogsNothing()
    {
        var log = new Sprk.Bff.Api.Tests.Integration.DataMutation.RecordOwnership.CapturingLog<object>();
        var fields = new Dictionary<string, object?>();

        RecordTableRules.DropSearchIndexFromUpdate("sprk_event", UpdatedRowId, fields, RecordTableRules.SearchIndexOriginCaller, log)
            .Should().Be((false, false));
        log.Messages.Should().BeEmpty();

        var json = System.Text.Json.JsonDocument.Parse("{}").RootElement;
        var body = RecordTableRules.DropSearchIndexFromUpdate("sprk_event", UpdatedRowId, json, RecordTableRules.SearchIndexOriginCaller, log);
        (body.DroppedAny, body.Emptied).Should().Be((false, false));
        log.Messages.Should().BeEmpty();
    }

    [Fact]
    public void DropSearchIndexFromUpdate_AJsonBody_IsHandledLikeADictionary()
    {
        var log = new Sprk.Bff.Api.Tests.Integration.DataMutation.RecordOwnership.CapturingLog<object>();
        var onlyIndex = System.Text.Json.JsonDocument.Parse("{\"sprk_searchindexname\":\"x\",\"sprk_ai_search_index@odata.bind\":\"/sprk_aisearchindexes(a0390000-0000-4000-8000-0000000000c2)\"}").RootElement;
        var mixed = System.Text.Json.JsonDocument.Parse("{\"sprk_description\":\"d\",\"sprk_searchindexname\":\"x\"}").RootElement;

        var first = RecordTableRules.DropSearchIndexFromUpdate("sprk_invoice", UpdatedRowId, onlyIndex, RecordTableRules.SearchIndexOriginCaller, log);
        var second = RecordTableRules.DropSearchIndexFromUpdate("sprk_invoice", UpdatedRowId, mixed, RecordTableRules.SearchIndexOriginCaller, log);

        (first.DroppedAny, first.Emptied).Should().Be((true, true));
        (second.DroppedAny, second.Emptied).Should().Be((true, false));
        second.Body.EnumerateObject().Select(p => p.Name).Should().Equal("sprk_description");
    }

    // ── Named rules carry a rationale ────────────────────────────────────────────────────────────────────────────────

    [Fact]
    public void EveryNamedRule_HasANameAndARationale()
    {
        var named = RecordTableRules.All
            .SelectMany(r => new[] { r.OwnershipException, r.MappingExclusion }.Concat(r.PreWriteRules.Select(p => p.Rule)))
            .Where(n => n is not null)
            .ToList();

        named.Should().NotBeEmpty();
        named.Should().OnlyContain(n => !string.IsNullOrWhiteSpace(n!.Name) && !string.IsNullOrWhiteSpace(n.Rationale));
    }

    [Fact]
    public void OwnershipException_IsDeclaredExactlyWhereThePathKeepsTheCreatorWhenUnfiled()
    {
        // The registry's exception and OwnedChildWrite.KeepsItsCreatorWhenUnfiled (the rule PathFor enforces today) must
        // name the same registered tables; sprk_communicationthread (E2) is not a registry table yet (task 012 notes).
        var declared = RecordTableRules.All
            .Where(r => r.OwnershipException?.Name == "UnfiledCommunicationKeepsCreator").Select(r => r.Table);
        var enforced = RecordTableRules.All
            .Where(r => OwnedChildWrite.KeepsItsCreatorWhenUnfiled(r.Table)).Select(r => r.Table);

        declared.Should().BeEquivalentTo(enforced).And.Equal("sprk_communication");
        RecordTableRules.All.Where(r => r.OwnershipException is not null).Should().HaveCount(1);
    }

    [Theory]
    [InlineData("", "detail")]
    [InlineData("invoice_family_no_core_record", " ")]
    public void PreWriteRefusal_RefusedWithoutACodeOrADetail_IsRefused(string code, string detail)
    {
        var act = () => PreWriteRefusal.Refused(code, detail);

        act.Should().Throw<ArgumentException>();
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    public void NamedRule_BlankRationale_IsRefused(string rationale)
    {
        var act = () => new NamedRule("SomeException", rationale);

        act.Should().Throw<ArgumentException>();
    }

    // ── Task 018a fix round (F4-1): the optional references ──────────────────────────────────────────────────────────

    [Fact]
    public void OptionalReferenceLookups_AreExactlyWhatTheOfficeCreateDropsToday()
    {
        // The deleted Office core's ApplyReferenceAsync (MatterTypeAttribute, MatterPracticeAreaAttribute,
        // ProjectTypeAttribute at 2a5f076857): literals, so the pin outlives task 018c's deletion of that service.
        RecordTableRules.Get("sprk_matter").OptionalReferenceLookups.Should().BeEquivalentTo("sprk_mattertype", "sprk_practicearea");
        RecordTableRules.Get("sprk_project").OptionalReferenceLookups.Should().BeEquivalentTo("sprk_projecttype_ref");
        RecordTableRules.All.Where(r => r.Table is not ("sprk_matter" or "sprk_project"))
            .Should().OnlyContain(r => r.OptionalReferenceLookups.Count == 0, "no other table declares a reference");
    }

    [Fact]
    public void OptionalReferenceLookups_NeverHoldAColumnThatIsNeverAReference()
    {
        var offending = RecordTableRules.All
            .SelectMany(r => r.OptionalReferenceLookups.Select(c => (r.Table, Column: c, Rule: r)))
            .Where(x => RecordCreationService.IsNeverAReference(x.Table, x.Rule, x.Column))
            .Select(x => $"{x.Table}.{x.Column}");

        offending.Should().BeEmpty(
            "a reference is dropped with a warning, so it may never be the for person, a column mapping never writes, the " +
            "regarding pair, a filing lookup, or an access-conferring or Assigned* column");
    }

    [Theory]
    [InlineData("sprk_event", "sprk_assignedto")] // the for person (and Assigned*)
    [InlineData("sprk_todo", "sprk_assignedto")]
    [InlineData("sprk_matter", "sprk_assignedtointernal")]
    [InlineData("sprk_project", "sprk_assignedtointernal")]
    [InlineData("sprk_workassignment", "sprk_assignedattorney1")] // Assigned*, not the for person
    [InlineData("sprk_project", "sprk_regardingrecordtype")] // the regarding pair
    [InlineData("sprk_project", "sprk_regardingrecordid")]
    [InlineData("sprk_matter", "ownerid")] // ProtectedFromMapping
    [InlineData("sprk_matter", "sprk_matternumber")]
    [InlineData("sprk_event", "sprk_regardingmatter")] // filing lookups
    [InlineData("sprk_workassignment", "sprk_regardingmatter")]
    [InlineData("sprk_document", "sprk_matter")]
    [InlineData("sprk_document", "sprk_accesspermission")] // access-conferring
    [InlineData("sprk_matter", "sprk_issecure")]
    [InlineData("sprk_event", "sprk_containerid")]
    public void IsNeverAReference_Fires(string table, string column)
    {
        RecordCreationService.IsNeverAReference(table, RecordTableRules.Get(table), column).Should().BeTrue();
        RecordCreationService.IsNeverAReference(table, RecordTableRules.Get(table), column.ToUpperInvariant()).Should().BeTrue();
    }

    [Theory]
    [InlineData("sprk_matter", "sprk_mattertype")]
    [InlineData("sprk_matter", "sprk_practicearea")]
    [InlineData("sprk_project", "sprk_projecttype_ref")]
    public void IsNeverAReference_DoesNotFire_OnTheDeclaredReferences(string table, string column) =>
        RecordCreationService.IsNeverAReference(table, RecordTableRules.Get(table), column).Should().BeFalse();

    // ── Task 037 (FR-36): the work assignment's Assigned To, copied from its own Assigned To Internal ────────────────

    private static readonly Guid Internal = Guid.Parse("a0370000-0000-4000-8000-0000000000c1");
    private static readonly Guid Chosen = Guid.Parse("a0370000-0000-4000-8000-0000000000c2");

    private static DataverseWriteItemMapper.MappedLookup ContactIn(string column, Guid id) => new(column, "contact", "contacts", id);

    private static DataverseWriteItemMapper.MappedItem Row(
        IReadOnlyList<DataverseWriteItemMapper.MappedLookup> lookups, params string[] otherColumns) =>
        new("{}", [.. otherColumns, .. lookups.Select(l => l.Column)]) { Lookups = lookups, ClearedColumns = [] };

    [Fact]
    public void CopiedDefault_IsDeclaredExactlyOnce_TheWorkAssignmentsAssignedTo_FromItsAssignedToInternal()
    {
        var copied = RecordTableRules.All
            .SelectMany(r => r.ServerDefaults.Where(d => d.CopiedFrom is not null).Select(d => (r.Table, d.Column, d.CopiedFrom)))
            .ToList();

        copied.Should().Equal([("sprk_workassignment", "sprk_assignedto", "sprk_assignedtointernal")],
            "FR-36 is declared once, on the work assignment's rule, and no other table copies a column");
    }

    /// <summary>
    /// Task 037 fix round 2 (UAC-r2 K3): the declaration rule a copied default must keep — its TARGET is never a filing lookup.
    /// A copy of a server-set source is server-set (no AppendTo), but RecordCreationService's "a server-set lookup is never a
    /// filing lookup" refusal runs BEFORE step 3½ extends the server-set set, and OwnedChildWrite has no such refusal: a copy
    /// onto a filing lookup would file the row under a record nobody asked about. Filing = the create paths' own predicate
    /// (<see cref="RecordCreationService.IsFilingLookup(string, string)"/>: lineage, ownership-parent and secure-root filing
    /// columns), or a column whose referenced table is an ownership parent
    /// (<see cref="RecordReparent.FilingParentOf"/> → <see cref="RecordOwnershipResolver.IsOwnershipParent"/>).
    /// </summary>
    private static string? CopiedOntoAFilingLookup(string table, ServerDefault copied)
    {
        if (copied.CopiedFrom is null)
            return null;
        var target = copied.Column;
        return RecordCreationService.IsFilingLookup(table, target)
               || RecordOwnershipResolver.IsOwnershipParent(RecordReparent.FilingParentOf(table, target))
            ? target
            : null;
    }

    [Fact]
    public void CopiedDefault_NoDeclaredCopyTargetsAFilingLookup()
    {
        RecordTableRules.All
            .SelectMany(r => r.ServerDefaults.Select(d => (r.Table, Target: CopiedOntoAFilingLookup(r.Table, d))))
            .Where(c => c.Target is not null)
            .Should().BeEmpty("a copied default (server-set when its source is) must never be a lookup that files the row");
    }

    [Fact]
    public void CopiedDefault_FilingTargetGuard_MustNotFire_OnTheRealAssignedToRule()
    {
        var real = RecordTableRules.Get("sprk_workassignment").ServerDefaults.Single(d => d.CopiedFrom is not null);

        CopiedOntoAFilingLookup("sprk_workassignment", real).Should().BeNull("sprk_assignedto is a person, not a filing lookup");
    }

    [Theory]
    [InlineData("sprk_workassignment", "sprk_regardingmatter")] // a secure root's filing column
    [InlineData("sprk_todo", "sprk_regardingmatter")]           // a child's lineage lookup to an ownership parent
    public void CopiedDefault_FilingTargetGuard_MustFire_OnASyntheticCopyOntoAFilingLookup(string table, string target)
    {
        var synthetic = new ServerDefault(target, "a synthetic control", "copied onto a filing lookup")
        {
            CopiedFrom = "sprk_assignedtointernal",
        };

        CopiedOntoAFilingLookup(table, synthetic).Should().Be(target);
    }

    [Fact]
    public void CopiedDefaultsFor_AssignedToUnset_FillsItWithTheBoundAssignedToInternal_AsIs()
    {
        var fill = RecordTableRules.CopiedDefaultsFor(
                RecordTableRules.Get("sprk_workassignment"), Row([ContactIn("sprk_assignedtointernal", Internal)], "sprk_name"))
            .Should().ContainSingle().Subject;

        fill.Default.Column.Should().Be("sprk_assignedto");
        fill.Source.Should().Be(ContactIn("sprk_assignedtointernal", Internal), "the reference is copied unchanged (contact → contact)");
    }

    [Fact]
    public void CopiedDefaultsFor_ASuppliedAssignedTo_FillsNothing()
    {
        RecordTableRules.CopiedDefaultsFor(RecordTableRules.Get("sprk_workassignment"),
                Row([ContactIn("sprk_assignedtointernal", Internal), ContactIn("sprk_assignedto", Chosen)]))
            .Should().BeEmpty("the caller's value wins");
    }

    [Fact]
    public void CopiedDefaultsFor_AnExplicitNullAssignedTo_FillsNothing_UnsetIsAbsentOnly()
    {
        var cleared = new DataverseWriteItemMapper.MappedItem("{}", ["sprk_assignedtointernal", "sprk_assignedto"])
        {
            Lookups = [ContactIn("sprk_assignedtointernal", Internal)],
            ClearedColumns = ["sprk_assignedto"],
        };

        RecordTableRules.CopiedDefaultsFor(RecordTableRules.Get("sprk_workassignment"), cleared)
            .Should().BeEmpty("an explicit null is the caller's choice, not an unset column");
    }

    [Fact]
    public void CopiedDefaultsFor_AssignedToInternalUnsetOrCleared_NamesTheFill_WithNoSource()
    {
        var unset = Row([], "sprk_name");
        var cleared = new DataverseWriteItemMapper.MappedItem("{}", ["sprk_assignedtointernal"]) { ClearedColumns = ["sprk_assignedtointernal"] };

        foreach (var row in new[] { unset, cleared })
        {
            var fill = RecordTableRules.CopiedDefaultsFor(RecordTableRules.Get("sprk_workassignment"), row).Should().ContainSingle().Subject;
            fill.Default.Column.Should().Be("sprk_assignedto");
            fill.Source.Should().BeNull("no source: the column stays blank (the create paths log a warning)");
        }
    }

    [Theory]
    [InlineData("sprk_matter")]
    [InlineData("sprk_project")]
    [InlineData("sprk_todo")]
    [InlineData("sprk_notaregisteredtable")]
    public void CopiedDefaultsFor_AnyOtherTable_FillsNothing(string table)
    {
        RecordTableRules.CopiedDefaultsFor(RecordTableRules.Find(table), Row([ContactIn("sprk_assignedtointernal", Internal)]))
            .Should().BeEmpty();
    }

    // ── The core record pair is fixed after create on BFF update paths (update only) ─────────────────────────────────

    [Theory]
    [InlineData("sprk_signal")]
    [InlineData("sprk_decisionrecord")]
    public void FixedAfterCreateColumns_ASignalAndADecisionRecord_HoldTheCoreRecordPair_AndNotTheCreateRefusal(string table)
    {
        var rule = RecordTableRules.Get(table);
        rule.FixedAfterCreateColumns.Should().BeEquivalentTo("sprk_corerecordtype", "sprk_corerecordid");
        rule.TableServerOwnedColumns.Should().NotContain(rule.FixedAfterCreateColumns, "the create still takes the pair");
    }

    [Theory]
    [InlineData("sprk_signal", "sprk_corerecordid")]
    [InlineData("sprk_signal", "sprk_corerecordtype")]
    [InlineData(" SPRK_Signal ", "SPRK_CoreRecordId")]
    [InlineData("sprk_decisionrecord", "sprk_CoreRecordType@odata.bind")]
    [InlineData("sprk_decisionrecord", "_sprk_corerecordtype_value")]
    [InlineData("sprk_decisionrecord", " Sprk_CoreRecordId ")]
    public void RefuseFixedAfterCreateColumns_ACorePairKeyInAnyForm_IsRefused(string table, string key)
    {
        var refusal = RecordTableRules.RefuseFixedAfterCreateColumns(table, ["sprk_name", key]);

        refusal.Should().NotBeNull();
        refusal!.RefusalCode.Should().Be(RecordTableRules.FixedAfterCreateReasonCode);
        refusal.Reason.Should().EndWith("cannot be changed").And.NotContain("not written");
    }

    [Theory]
    [InlineData("sprk_signal", "sprk_corerecordtype @odata.bind")]
    [InlineData("sprk_decisionrecord", "Sprk_CoreRecordType  @odata.bind")]
    public void RefuseFixedAfterCreateColumns_ABindKeyWithASpaceBeforeTheAt_NamesItsColumn(string table, string key)
    {
        var refusal = RecordTableRules.RefuseFixedAfterCreateColumns(table, [key]);

        refusal.Should().NotBeNull();
        refusal!.RefusalCode.Should().Be(RecordTableRules.FixedAfterCreateReasonCode);
        refusal.Reason.Should().StartWith("sprk_corerecordtype of a ");
    }

    [Theory]
    [InlineData("sprk_signal", "sprk_name")]
    [InlineData("sprk_decisionrecord", "sprk_regardingrecordid")]
    [InlineData("sprk_todo", "sprk_corerecordid")]
    [InlineData("sprk_matter", "sprk_corerecordtype")]
    [InlineData("not_registered", "sprk_corerecordid")]
    [InlineData(null, "sprk_corerecordid")]
    public void RefuseFixedAfterCreateColumns_AnotherColumn_OrAnotherTable_IsNotRefused(string? table, string key) =>
        RecordTableRules.RefuseFixedAfterCreateColumns(table, [key]).Should().BeNull();

    /// <summary>
    /// The record number (<see cref="RecordTableRule.AutonumberColumn"/>), filled by the platform at create, is fixed after create
    /// on every generic update path, in any key form (must fire). MUTATION: dropping the AutonumberColumn arm lets each through.
    /// </summary>
    [Theory]
    [InlineData("sprk_matter", "sprk_matternumber")]
    [InlineData("sprk_project", "SPRK_ProjectNumber")]
    [InlineData("sprk_event", " sprk_eventnumber ")]
    [InlineData("sprk_budget", "sprk_budgetnumber")]
    [InlineData(" SPRK_Matter ", "_sprk_matternumber_value")]
    public void RefuseFixedAfterCreateColumns_TheRecordNumber_IsRefused(string table, string key)
    {
        var refusal = RecordTableRules.RefuseFixedAfterCreateColumns(table, ["sprk_description", key]);

        refusal.Should().NotBeNull();
        refusal!.RefusalCode.Should().Be(RecordTableRules.FixedAfterCreateReasonCode);
        refusal.Reason.Should().EndWith("cannot be changed");
    }

    /// <summary>Every table with a record number refuses it after create: the set is the registry's, not a list here.</summary>
    [Fact]
    public void RefuseFixedAfterCreateColumns_EveryAutonumberColumn_IsRefused() =>
        RecordTableRules.All.Where(r => r.AutonumberColumn is not null)
            .Where(r => RecordTableRules.RefuseFixedAfterCreateColumns(r.Table, [r.AutonumberColumn!]) is null)
            .Select(r => r.Table).Should().BeEmpty();

    /// <summary>Must not fire: another table's number column, and the number's own table with other columns only.</summary>
    [Theory]
    [InlineData("sprk_todo", "sprk_matternumber")]
    [InlineData("sprk_matter", "sprk_projectnumber")]
    [InlineData("sprk_matter", "sprk_mattername")]
    public void RefuseFixedAfterCreateColumns_NotTheTablesNumber_IsNotRefused(string table, string key) =>
        RecordTableRules.RefuseFixedAfterCreateColumns(table, [key]).Should().BeNull();

    [Fact]
    public void FixedAfterCreateColumns_NoOtherTable_DeclaresAny() =>
        RecordTableRules.All.Where(r => r.FixedAfterCreateColumns.Count > 0).Select(r => r.Table)
            .Should().BeEquivalentTo("sprk_signal", "sprk_decisionrecord",
                // sprk_event: its origin (spaarke-rules-engine-r1 task 305).
                "sprk_event",
                // spaarke-ip-module-r1 task 021 (owner 2026-12-08, E1: the key fields; FR-04: the reference tables) and 030 (the
                // family stamp, and the family lookup of a row that sits on the family).
                "sprk_ipfamily", "sprk_ipright", "sprk_iprightlink", "sprk_ipinventorlink", "sprk_ipownership",
                // task 051: the class rows and design items fix the right, the number and (a class row) the filing basis.
                "sprk_iptrademarkclass", "sprk_ipdesignitem",
                // task 063b: the renewal period fixes its right (and the family stamp).
                "sprk_iprenewal",
                "sprk_ipfilingtype_ref", "sprk_iplinktype_ref", "sprk_ipstage_ref", "sprk_ipclosedreason_ref");
}
