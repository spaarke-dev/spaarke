using FluentAssertions;
using Spaarke.Dataverse;
using Sprk.Bff.Api.Infrastructure.Dataverse;
using Sprk.Bff.Api.Services.Access;
using Sprk.Bff.Api.Services.Dataverse;
using Xunit;

namespace Sprk.Bff.Api.Tests.Domain.Access;

/// <summary>
/// unified-access-control-r2 task 149 — the two tables the secure-child share synchronizer decides from: which tables hold
/// a secure record's children (and how they are filed), and what a root's share carries onto a child.
/// </summary>
public class SecureChildLineageTests
{
    /// <summary>
    /// Role-set child tables that deliberately have no lineage row. Mirrors <c>SecureFamilyConsistencyTests.RoleSetNotInLineage</c>
    /// (tests/Spaarke.ArchTests), which holds the full reason. <c>sprk_processingjob</c> (intake-pipeline-r1 task 013, path (b)
    /// chosen by unified-access-control-r2 2026-11-27): an intake run's only filing parent is its service request, which the
    /// secure walk never looks through (D-36), so it takes its owner once at create from IRecordOwnershipResolver and is never
    /// re-owned or share-mirrored.
    /// </summary>
    private static readonly string[] RoleSetChildrenNotInLineage = ["sprk_processingjob"];

    /// <summary>
    /// Every child table the Secure Record Owner role covers (config/secure-record-owner-role.json — the ONE codified set,
    /// task 145/146) is a table the synchronizer mirrors, and nothing else is. A child table added to the role set without
    /// a lineage entry would be owned by the Secure team and shared with nobody — unless it is listed in
    /// <see cref="RoleSetChildrenNotInLineage"/> with its reason.
    /// </summary>
    [Fact]
    public void TheLineageMapCoversExactlyTheCodifiedChildTables()
    {
        var codified = SecureRecordOwnerRoleSet.Embedded.Tables
            .Where(t => t.Kind == "child")
            .Select(t => t.LogicalName)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

        codified.Should().Contain(RoleSetChildrenNotInLineage, "an exception for a table no longer in the role set is stale");
        SecureChildLineage.Children.Keys.Should().NotContain(RoleSetChildrenNotInLineage,
            "an exception for a table that now has a lineage row is stale");
        SecureChildLineage.Children.Keys.Should().BeEquivalentTo(codified.Except(RoleSetChildrenNotInLineage));
        SecureRecordOwnerRoleSet.Embedded.Tables.Where(t => t.Kind == "root").Select(t => t.LogicalName)
            .Should().BeEquivalentTo(SecureChildLineage.Roots);
    }

    /// <summary>Every lookup files a row under a root or another mirrored child — never an identity or a non-secure core (a service
    /// request; an import batch, spaarke-data-onboarding-r1 task 036a).</summary>
    [Fact]
    public void EveryLookupTargetsARootOrAMirroredChild()
    {
        foreach (var table in SecureChildLineage.Children.Values)
        {
            table.Lookups.Should().NotBeEmpty($"{table.LogicalName} must be fileable under something");
            foreach (var (column, target) in table.Lookups)
            {
                (SecureChildLineage.IsRoot(target) || SecureChildLineage.IsChild(target))
                    .Should().BeTrue($"{table.LogicalName}.{column} targets {target}");
                RecordOwnershipResolver.NonSecureCoreRoots.Should().NotContain(target,
                    "the ownership resolver never looks through a non-secure core (a service request, an import batch), so nothing "
                    + "under one is secure");
            }
        }
    }

    /// <summary>
    /// Task 194 F1-b: a budget's buckets are its children, through the one lookup the solution XML declares
    /// (<c>sprk_BudgetBucket/Entity.xml</c>: <c>sprk_budget</c>; entity set <c>sprk_budgetbuckets</c>).
    /// </summary>
    [Fact]
    public void TheBudgetBucketRow_IsFiledUnderItsBudget()
    {
        var bucket = SecureChildLineage.Children["sprk_budgetbucket"];

        bucket.EntitySet.Should().Be("sprk_budgetbuckets");
        bucket.Lookups.Should().BeEquivalentTo(new Dictionary<string, string> { ["sprk_budget"] = "sprk_budget" });
    }

    /// <summary>
    /// Task 182 (contract C4): the Decision Record is filed under its subject like a Signal. Its row carries the same nine (eight before ebilling-r1 task 026)
    /// subject lookups as the Signal row (never the service request's) and keeps the three typed core lookups: they are
    /// the decision context and a lineage parent, kept for good (ontology task 144 K1 / 145), not retired after a backfill.
    /// </summary>
    [Fact]
    public void TheDecisionRecordRow_HoldsTheSubjectLookups_AndTheTypedCores_ButNoServiceRequest()
    {
        var decisionRecord = SecureChildLineage.Children["sprk_decisionrecord"].Lookups;
        var signalSubjects = SecureChildLineage.Children["sprk_signal"].Lookups
            .Where(l => l.Key.StartsWith("sprk_regarding", StringComparison.Ordinal))
            .ToDictionary(l => l.Key, l => l.Value);

        // Nine since ebilling-r1 task 026 (FR-15, D-94): + sprk_regardinginvoiceline -> sprk_billingevent.
        signalSubjects.Should().HaveCount(9);
        signalSubjects.Should().Contain("sprk_regardinginvoiceline", "sprk_billingevent");
        // Task 023 criterion 4 (2026-12-09): + the IP right subject and the IP family stamp, on the Decision Record only (uac-r2: no R1
        // producer files a Signal under an IP right).
        decisionRecord.Where(l => l.Key.StartsWith("sprk_regarding", StringComparison.Ordinal))
            .ToDictionary(l => l.Key, l => l.Value)
            .Should().BeEquivalentTo(new Dictionary<string, string>(signalSubjects)
            {
                ["sprk_regardingipright"] = "sprk_ipright",
                ["sprk_regardingipfamily"] = "sprk_ipfamily",
                // spaarke-data-onboarding-r1 task 046: a Don't Monitor decision about a budget or its revision, last.
                ["sprk_regardingbudget"] = "sprk_budget",
                ["sprk_regardingbudgetrevision"] = "sprk_budgetrevision",
            });
        decisionRecord.Keys.TakeLast(2).Should().Equal("sprk_regardingbudget", "sprk_regardingbudgetrevision");
        signalSubjects.Keys.Should().NotContain(
            ["sprk_regardingipright", "sprk_regardingipfamily", "sprk_regardingbudget", "sprk_regardingbudgetrevision"]);
        decisionRecord.Should().Contain(new Dictionary<string, string>
        {
            ["sprk_matter"] = "sprk_matter",
            ["sprk_project"] = "sprk_project",
            ["sprk_workassignment"] = "sprk_workassignment",
        });
        decisionRecord.Should().HaveCount(16);
        decisionRecord.Keys.Should().NotContain("sprk_regardingservicerequest");
        decisionRecord.Keys.Should().NotContain("sprk_regardingimportbatch", "an import batch is a non-secure core (036a)");
    }

    /// <summary>
    /// spaarke-data-onboarding-r1 task 036a (uac-r2 ruling 2026-12-08): an import batch is treated exactly like a service request — a
    /// non-secure core of its own family. It is an ownership parent but not a reparentable child, neither a lineage root nor a lineage
    /// child, no lineage lookup targets it, and its stage runs (sprk_processingjob) get no lineage row for it.
    /// </summary>
    [Fact]
    public void AnImportBatch_IsANonSecureCore_LikeTheServiceRequest()
    {
        RecordOwnershipResolver.NonSecureCoreRoots.Should().BeEquivalentTo(["sprk_servicerequest", "sprk_importbatch"]);
        RecordOwnershipResolver.IsOwnershipParent("sprk_importbatch").Should().BeTrue("a stage run or Decision Record under it is routed");
        RecordOwnershipResolver.IsReparentableChild("sprk_importbatch").Should().BeFalse();
        RecordOwnershipResolver.IsReparentableChild("sprk_servicerequest").Should().BeFalse();
        SecureChildLineage.IsRoot("sprk_importbatch").Should().BeFalse();
        SecureChildLineage.IsChild("sprk_importbatch").Should().BeFalse();
        SecureChildLineage.Children.Keys.Should().NotContain("sprk_processingjob");
        SecureChildLineage.Children.Values.SelectMany(c => c.Lookups.Values).Should().NotContain("sprk_importbatch");
    }

    /// <summary>
    /// ebilling-r1 task 013 (FR-05): every core-record lookup of the invoice family is a lineage parent — a dropped one
    /// could leave out the root with the fewest sharees and widen the child's share intersection. The line's invoice stays
    /// a parent too (an extra lookup only narrows), but the line's CORE record is its own lookup (D-75).
    /// </summary>
    [Theory]
    [InlineData("sprk_invoice", "sprk_matter", "sprk_project", "sprk_regardingworkassignment")]
    [InlineData("sprk_billingevent", "sprk_matter", "sprk_project", "sprk_regardingworkassignment")]
    [InlineData("sprk_invoicesubmission", "sprk_regardingmatter", "sprk_regardingproject", "sprk_regardingworkassignment")]
    [InlineData("sprk_invoiceapproval", "sprk_regardingmatter", "sprk_regardingproject", "sprk_regardingworkassignment")]
    [InlineData("sprk_externalidentifier", "sprk_regardingmatter", "sprk_regardingproject", "sprk_regardingworkassignment")]
    [InlineData("sprk_invoicecorrection", "sprk_regardingmatter", "sprk_regardingproject", "sprk_regardingworkassignment")]
    public void TheInvoiceFamily_FilesUnderEveryCoreRecordLookup(string table, string matter, string project, string workAssignment)
    {
        var lookups = SecureChildLineage.Children[table].Lookups;

        lookups.Should().Contain(new Dictionary<string, string>
        {
            [matter] = "sprk_matter",
            [project] = "sprk_project",
            [workAssignment] = "sprk_workassignment",
        });
        InvoiceFamilyCoreRecordGuard.CoreRecordLookups[table].Select(l => l.Column)
            .Should().BeSubsetOf(lookups.Keys, "the guard's core lookups and the lineage's parents are the same columns");
    }

    /// <summary>ebilling-r1 task 013: the family rows that name an invoice, a line or a document keep that parent too.</summary>
    [Fact]
    public void TheInvoiceFamily_KeepsItsInvoiceLineAndDocumentParents()
    {
        SecureChildLineage.Children["sprk_invoicesubmission"].Lookups.Should().Contain(new Dictionary<string, string>
        {
            ["sprk_invoice"] = "sprk_invoice",
            ["sprk_document"] = "sprk_document",
            ["sprk_reportdocument"] = "sprk_document",
            ["sprk_resubmissionof"] = "sprk_invoicesubmission",
        });
        SecureChildLineage.Children["sprk_invoiceapproval"].Lookups.Should().Contain("sprk_invoice", "sprk_invoice");
        SecureChildLineage.Children["sprk_invoiceapproval"].Lookups.Keys.Should().NotContain("sprk_decisionrecord",
            "a Decision Record is stamped outside the access taxonomy; nothing but a Signal is filed under one");
        SecureChildLineage.Children["sprk_externalidentifier"].Lookups.Should().Contain("sprk_regardinginvoice", "sprk_invoice");
        SecureChildLineage.Children["sprk_invoicecorrection"].Lookups.Should().Contain(new Dictionary<string, string>
        {
            ["sprk_invoice"] = "sprk_invoice",
            ["sprk_invoiceline"] = "sprk_billingevent",
        });
    }

    /// <summary>
    /// UAC-r2 ruling on RecordFamilyEdges (2026-10-28): a submission's core record is its ownership primary, even when the
    /// invoice it produced (and its submitted PDF) is set. A row read with the lineage's columns, in their order, names the
    /// core record first; the invoice is an output, not the submission's filing.
    /// </summary>
    [Fact]
    public void TheInvoiceSubmission_OwnershipPrimaryIsItsCoreRecord_EvenWithItsInvoiceSet()
    {
        var lineage = SecureChildLineage.Children["sprk_invoicesubmission"].Lookups;
        lineage.Keys.Take(4).Should().Equal(
            "sprk_regardingmatter", "sprk_regardingproject", "sprk_regardingworkassignment", "sprk_document");

        var matter = Guid.NewGuid();
        var values = new Dictionary<string, Microsoft.Xrm.Sdk.EntityReference>
        {
            ["sprk_regardingmatter"] = new("sprk_matter", matter),
            ["sprk_document"] = new("sprk_document", Guid.NewGuid()),
            ["sprk_invoice"] = new("sprk_invoice", Guid.NewGuid()),
            ["sprk_reportdocument"] = new("sprk_document", Guid.NewGuid()),
        };
        var row = new Microsoft.Xrm.Sdk.Entity("sprk_invoicesubmission", Guid.NewGuid());
        foreach (var column in lineage.Keys.Where(values.ContainsKey))
            row[column] = values[column]; // as a read projected by the lineage's columns returns them

        var context = RecordOwnershipContext.ForParents(RecordOwnershipContext.ParentsOf(row));

        context.TargetEntityLogicalName.Should().Be("sprk_matter");
        context.TargetRecordId.Should().Be(matter);
        context.Parents.Select(p => p.EntityLogicalName).Should().Contain("sprk_invoice", "the invoice stays a lineage parent");
    }

    /// <summary>
    /// The mirror follows the ownership resolver: every table it treats as a reparentable child is mirrored, except
    /// <c>sprk_servicerequest</c>, which the resolver treats as a root of its own.
    /// </summary>
    [Fact]
    public void EveryReparentableChildOfTheResolverIsMirrored()
    {
        foreach (var table in RecordOwnershipResolver.OwnershipParentEntities.Where(RecordOwnershipResolver.IsReparentableChild))
            SecureChildLineage.IsChild(table).Should().BeTrue($"{table} is owned by the Secure team under a secure parent");
    }

    /// <summary>
    /// #2084 (owner round 102 item 4): a rule is filed under its matter, a version under its rule (solution XML:
    /// sprk_policy_matter, sprk_policyversion_policy). The rule is a reparentable child of the resolver; the version is a lineage
    /// child only, because Signals and Decision Records name the version they cite. ebilling-r1 task 089a (model 5.2): a record rule
    /// is also filed under its record-scoped rule set.
    /// </summary>
    [Fact]
    public void ARuleIsFiledUnderItsMatter_AndAVersionUnderItsRule()
    {
        var rule = SecureChildLineage.Children["sprk_policy"];
        rule.EntitySet.Should().Be("sprk_policies");
        rule.Lookups.Should().BeEquivalentTo(
            new Dictionary<string, string> { ["sprk_matter"] = "sprk_matter", ["sprk_ruleset"] = "sprk_ruleset" },
            "sprk_currentversion names the rule's own version and can add no root");

        var version = SecureChildLineage.Children["sprk_policyversion"];
        version.EntitySet.Should().Be("sprk_policyversions");
        version.Lookups.Should().BeEquivalentTo(new Dictionary<string, string> { ["sprk_policy"] = "sprk_policy" });

        RecordOwnershipResolver.IsReparentableChild("sprk_policy").Should().BeTrue();
        RecordOwnershipResolver.IsOwnershipParent("sprk_policyversion").Should().BeFalse(
            "a Signal or Decision Record citing a version is not filed under it");
    }

    /// <summary>
    /// ebilling-r1 task 086 (procedure model 5.2/9.1): an invoice Stored File is a leaf child filed under its invoice ONLY. The
    /// Procedure-version, export and source lookups are not lineage lookups (a Procedure document or an export file is never reached from
    /// a secure root, and no secure root's walk reaches a Stored File through its source). The invoice is the row's PRIMARY (must fire:
    /// first in the order the writer and the reconciler ask in); the source document and communication stay in the row's question as
    /// secure-if-any parents, not citations (uac-r2 194b re-check K: a Secure source still gives the Secure team; pinned by
    /// StoredFileServiceOwnershipTests). sprk_storedfile is not an ownership parent: nothing is filed under a Stored File.
    /// </summary>
    [Fact]
    public void AnInvoiceStoredFileIsFiledUnderItsInvoiceOnly_TheInvoiceIsItsPrimary()
    {
        var file = SecureChildLineage.Children["sprk_storedfile"];
        file.EntitySet.Should().Be("sprk_storedfiles");
        file.Lookups.Should().BeEquivalentTo(
            new Dictionary<string, string> { ["sprk_invoice"] = "sprk_invoice" },
            "the Procedure-version, export and source lookups do not file a Stored File under a secure root");
        file.Lookups.Keys.First().Should().Be("sprk_invoice", "uac-r2 194b: declaration order is the primary-parent order");

        RecordOwnershipResolver.OwnershipParentEntities.Should().NotContain("sprk_storedfile");
        RecordOwnershipResolver.IsReparentableChild("sprk_storedfile").Should().BeFalse();

        var (invoice, document, communication, version, billingExport) = (Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid());
        // The source lookups come first in the row, so the order below is the lineage's, not the attributes'.
        var row = new Microsoft.Xrm.Sdk.Entity("sprk_storedfile", Guid.NewGuid())
        {
            ["sprk_sourcedocument"] = new Microsoft.Xrm.Sdk.EntityReference("sprk_document", document),
            ["sprk_sourcecommunication"] = new Microsoft.Xrm.Sdk.EntityReference("sprk_communication", communication),
            ["sprk_invoice"] = new Microsoft.Xrm.Sdk.EntityReference("sprk_invoice", invoice),
        };
        var ordered = RecordOwnershipContext.OrderedParentsOf(row);
        ordered.First().Should().Be(new RecordOwnershipParent("sprk_invoice", invoice), "the invoice decides an invoice file's business unit");
        ordered.Should().BeEquivalentTo(new[]
        {
            new RecordOwnershipParent("sprk_invoice", invoice),
            new RecordOwnershipParent("sprk_document", document),
            new RecordOwnershipParent("sprk_communication", communication),
        });
        RecordOwnershipContext.ForChild(row).Parents.First().Should().Be(new RecordOwnershipParent("sprk_invoice", invoice),
            "the writer's question has the reconciler's primary");
        RecordOwnershipResolver.IsCitation("sprk_storedfile", "sprk_invoice").Should().BeFalse();
        RecordOwnershipResolver.IsCitation("sprk_storedfile", "sprk_sourcedocument").Should().BeFalse("uac-r2 194b re-check K");

        // A Procedure-source or export file names no ownership parent: nothing re-owns it.
        RecordOwnershipContext.ParentsOf(new Microsoft.Xrm.Sdk.Entity("sprk_storedfile", Guid.NewGuid())
        {
            ["sprk_procedureversion"] = new Microsoft.Xrm.Sdk.EntityReference("sprk_procedureversion", version),
            ["sprk_billingexport"] = new Microsoft.Xrm.Sdk.EntityReference("sprk_billingexport", billingExport),
        }).Should().BeEmpty();
    }

    /// <summary>
    /// #2084: a Signal CITES the rule that raised it; it is not filed under it. Reading an existing row's parents drops the
    /// citation (must fire), and the same lookup on a version still files the version under its rule (must not fire).
    /// </summary>
    [Fact]
    public void ASignalsRuleIsACitation_NotAParent_WhileAVersionsRuleIsItsParent()
    {
        var (rule, matter) = (Guid.NewGuid(), Guid.NewGuid());
        var signal = new Microsoft.Xrm.Sdk.Entity("sprk_signal", Guid.NewGuid())
        {
            ["sprk_policy"] = new Microsoft.Xrm.Sdk.EntityReference("sprk_policy", rule),
            ["sprk_matter"] = new Microsoft.Xrm.Sdk.EntityReference("sprk_matter", matter),
        };
        var version = new Microsoft.Xrm.Sdk.Entity("sprk_policyversion", Guid.NewGuid())
        {
            ["sprk_policy"] = new Microsoft.Xrm.Sdk.EntityReference("sprk_policy", rule),
        };

        RecordOwnershipContext.ParentsOf(signal).Should().Equal(new RecordOwnershipParent("sprk_matter", matter));
        RecordOwnershipContext.ParentsOf(version).Should().Equal(new RecordOwnershipParent("sprk_policy", rule));
        RecordOwnershipResolver.IsCitation("SPRK_SIGNAL", "Sprk_Policy").Should().BeTrue("logical names compare case-insensitively");
        RecordOwnershipResolver.IsCitation("sprk_policyversion", "sprk_policy").Should().BeFalse();
    }

    /// <summary>
    /// #2084 round 2: ONE predicate for every parent derivation of a row being created — the attribute form keyed by its table,
    /// <see cref="RecordOwnershipContext.ForChild"/>, and the create tool's <see cref="OwnedChildWrite.ParentsOf"/>. A Signal created
    /// naming its rule is filed under its matter only (must fire); a version naming its rule is filed under it (must not fire).
    /// </summary>
    [Fact]
    public void ACreatedSignalsRule_IsACitationOnEveryCreatePath_WhileAVersionsRuleIsItsParent()
    {
        var (rule, matter) = (Guid.NewGuid(), Guid.NewGuid());
        var signal = new Microsoft.Xrm.Sdk.Entity("sprk_signal")
        {
            ["sprk_policy"] = new Microsoft.Xrm.Sdk.EntityReference("sprk_policy", rule),
            ["sprk_matter"] = new Microsoft.Xrm.Sdk.EntityReference("sprk_matter", matter),
        };

        RecordOwnershipContext.ParentsOf(signal.Attributes, "sprk_signal").Should().Equal(new RecordOwnershipParent("sprk_matter", matter));
        var context = RecordOwnershipContext.ForChild(signal);
        context.Parents.Should().Equal(new RecordOwnershipParent("sprk_matter", matter));
        context.TargetEntityLogicalName.Should().Be("sprk_matter");

        var item = new DataverseWriteItemMapper.MappedItem("{}", [])
        {
            Lookups =
            [
                new DataverseWriteItemMapper.MappedLookup("sprk_policy", "sprk_policy", "sprk_policies", rule),
                new DataverseWriteItemMapper.MappedLookup("sprk_matter", "sprk_matter", "sprk_matters", matter),
            ],
        };
        OwnedChildWrite.ParentsOf("sprk_signal", item).Should().Equal(new RecordOwnershipParent("sprk_matter", matter));
        OwnedChildWrite.ParentsOf("sprk_policyversion", item).Should().Equal(
            new RecordOwnershipParent("sprk_policy", rule), new RecordOwnershipParent("sprk_matter", matter));
        RecordOwnershipContext.ForChild(new Microsoft.Xrm.Sdk.Entity("sprk_policyversion")
        {
            ["sprk_policy"] = new Microsoft.Xrm.Sdk.EntityReference("sprk_policy", rule),
        }).Parents.Should().Equal(new RecordOwnershipParent("sprk_policy", rule));
    }

    /// <summary>
    /// ebilling-r1 task 089a (procedure model 5.2): a Procedure assignment and a record-scoped rule set are filed under the core
    /// record they name (live metadata 2026-11-03: sprk_matter, sprk_project, sprk_workassignment on both tables). Both are
    /// reparentable children of the resolver; a Procedure rule set (sprk_procedure only) has no lineage parent and stays outside.
    /// </summary>
    [Theory]
    [InlineData("sprk_procedureassignment", "sprk_procedureassignments")]
    [InlineData("sprk_ruleset", "sprk_rulesets")]
    public void AnAssignmentAndARecordScopedRuleSet_AreFiledUnderTheirCoreRecord(string table, string entitySet)
    {
        var row = SecureChildLineage.Children[table];

        row.EntitySet.Should().Be(entitySet);
        row.Lookups.Should().BeEquivalentTo(new Dictionary<string, string>
        {
            ["sprk_matter"] = "sprk_matter",
            ["sprk_project"] = "sprk_project",
            ["sprk_workassignment"] = "sprk_workassignment",
        });
        RecordOwnershipResolver.IsOwnershipParent(table).Should().BeTrue();
        RecordOwnershipResolver.IsReparentableChild(table).Should().BeTrue();
    }

    /// <summary>
    /// spaarke-ip-module-r1 task 051 (uac-r2 K2, 2026-12-10): a design item's representation document CITES a document and files
    /// nothing. Must fire: the item's only ownership parent is its right, so an item under an ordinary right that cites a Secure
    /// document is owned like its right and never pulled into the Secure Record Owners team by the document. Must not fire: the
    /// right and the family stamp stay parents, and a trademark class row (no document lookup) is unchanged.
    /// </summary>
    [Fact]
    public void ADesignItemsRepresentationDocument_IsACitation_NotAParent()
    {
        var (right, family, secureDocument) = (Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid());
        var item = new Microsoft.Xrm.Sdk.Entity("sprk_ipdesignitem", Guid.NewGuid())
        {
            ["sprk_rightid"] = new Microsoft.Xrm.Sdk.EntityReference("sprk_ipright", right),
            ["sprk_regardingipfamily"] = new Microsoft.Xrm.Sdk.EntityReference("sprk_ipfamily", family),
            ["sprk_representationdocumentid"] = new Microsoft.Xrm.Sdk.EntityReference("sprk_document", secureDocument),
        };

        RecordOwnershipResolver.IsCitation("sprk_ipdesignitem", "sprk_representationdocumentid").Should().BeTrue();
        RecordOwnershipContext.ParentsOf(item).Select(p => p.EntityLogicalName).Should().BeEquivalentTo("sprk_ipright", "sprk_ipfamily");
        RecordOwnershipContext.ParentsOf(item).Select(p => p.RecordId).Should().NotContain(secureDocument,
            "a Secure document it cites must not decide the item's owner or isolation");
        RecordOwnershipResolver.IsCitation("sprk_ipdesignitem", "sprk_rightid").Should().BeFalse("the right is the item's filing parent");
    }

    /// <summary>
    /// spaarke-ip-module-r1: a family's first filing right is a cross-reference. The right is filed under the family, never the family under the right: the
    /// pointer is no parent of the family, no lineage lookup and no filing edge, so the right decides neither the family's owner nor its isolation.
    /// Must not fire: the right stays filed under its family.
    /// </summary>
    [Fact]
    public void AFamilysFirstFilingRight_IsACitation_NotAParent()
    {
        var family = new Microsoft.Xrm.Sdk.Entity("sprk_ipfamily", Guid.NewGuid())
        {
            ["sprk_firstfilingrightid"] = new Microsoft.Xrm.Sdk.EntityReference("sprk_ipright", Guid.NewGuid()),
        };

        RecordOwnershipResolver.IsOwnershipParent("sprk_ipright").Should().BeTrue("the right is a parent table, which is why the lookup must be declared a citation");
        RecordOwnershipResolver.IsCitation("sprk_ipfamily", "sprk_firstfilingrightid").Should().BeTrue();
        RecordOwnershipContext.ParentsOf(family).Should().BeEmpty();
        SecureChildLineage.Children.Should().NotContainKey("sprk_ipfamily", "a family is a root");
        RecordFamilyEdges.All.Should().NotContain(e => e.ChildTable == "sprk_ipfamily" || e.LookupColumn == "sprk_firstfilingrightid");
        RecordOwnershipResolver.IsCitation("sprk_ipright", "sprk_familyid").Should().BeFalse("the family is the right's filing parent");
    }

    /// <summary>
    /// spaarke-ip-module-r1 task 060b (owner decision 2026-12-11): a renewal's invoice CITES an invoice and files nothing. Must fire:
    /// the invoice is an ownership-parent table that many renewals share, so read as a parent it would file the renewal under the
    /// invoice's matter and pull an ordinary right's renewal into a Secure invoice's isolation. Must not fire: the right and the family
    /// stamp stay parents, the right's lookup is no citation, and the invoice is no lineage lookup of the renewal.
    /// </summary>
    [Fact]
    public void ARenewalsInvoice_IsACitation_NotAParent()
    {
        var (right, family, secureInvoice) = (Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid());
        var renewal = new Microsoft.Xrm.Sdk.Entity("sprk_iprenewal", Guid.NewGuid())
        {
            ["sprk_rightid"] = new Microsoft.Xrm.Sdk.EntityReference("sprk_ipright", right),
            ["sprk_regardingipfamily"] = new Microsoft.Xrm.Sdk.EntityReference("sprk_ipfamily", family),
            ["sprk_invoiceid"] = new Microsoft.Xrm.Sdk.EntityReference("sprk_invoice", secureInvoice),
        };

        RecordOwnershipResolver.IsOwnershipParent("sprk_invoice").Should().BeTrue("the invoice is a parent table, which is why the lookup must be declared a citation");
        RecordOwnershipResolver.IsCitation("sprk_iprenewal", "sprk_invoiceid").Should().BeTrue();
        RecordOwnershipContext.ParentsOf(renewal).Select(p => p.EntityLogicalName).Should().BeEquivalentTo("sprk_ipright", "sprk_ipfamily");
        RecordOwnershipContext.ParentsOf(renewal).Select(p => p.RecordId).Should().NotContain(secureInvoice,
            "a Secure invoice it cites must not decide the renewal's owner or isolation");
        RecordOwnershipResolver.IsCitation("sprk_iprenewal", "sprk_rightid").Should().BeFalse("the right is the renewal's filing parent");
        SecureChildLineage.Children["sprk_iprenewal"].Lookups.Keys.Should().BeEquivalentTo("sprk_rightid", "sprk_regardingipfamily");
    }

    /// <summary>
    /// ebilling-r1 task 089a: an assignment CITES the Procedure, the pinned version and the excluded rule it names; it is filed
    /// only under its core record (must fire: the cited lookups are dropped). A Procedure rule set names no core record, so its
    /// row has no ownership parent (must not fire: it stays outside the secure family).
    /// </summary>
    [Fact]
    public void AnAssignmentsProcedureVersionAndRule_AreCitations_AndAProcedureRuleSetHasNoParent()
    {
        var (matter, procedure, version, policy) = (Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid());
        var assignment = new Microsoft.Xrm.Sdk.Entity("sprk_procedureassignment", Guid.NewGuid())
        {
            ["sprk_matter"] = new Microsoft.Xrm.Sdk.EntityReference("sprk_matter", matter),
            ["sprk_procedure"] = new Microsoft.Xrm.Sdk.EntityReference("sprk_procedure", procedure),
            ["sprk_pinnedversion"] = new Microsoft.Xrm.Sdk.EntityReference("sprk_procedureversion", version),
            ["sprk_excludedpolicy"] = new Microsoft.Xrm.Sdk.EntityReference("sprk_policy", policy),
        };

        RecordOwnershipContext.ParentsOf(assignment).Should().Equal(new RecordOwnershipParent("sprk_matter", matter));
        RecordOwnershipContext.ForChild(assignment).TargetEntityLogicalName.Should().Be("sprk_matter");
        RecordOwnershipResolver.IsCitation("sprk_procedureassignment", "sprk_excludedpolicy").Should().BeTrue(
            "sprk_policy is an ownership parent, so without the citation an assignment would be filed under the rule it excludes");
        RecordOwnershipResolver.IsCitation("sprk_procedureassignment", "sprk_procedure").Should().BeTrue();
        RecordOwnershipResolver.IsCitation("sprk_procedureassignment", "sprk_pinnedversion").Should().BeTrue();
        RecordOwnershipResolver.IsCitation("sprk_procedureassignment", "sprk_matter").Should().BeFalse();

        var procedureSet = new Microsoft.Xrm.Sdk.Entity("sprk_ruleset", Guid.NewGuid())
        {
            ["sprk_procedure"] = new Microsoft.Xrm.Sdk.EntityReference("sprk_procedure", procedure),
        };
        RecordOwnershipContext.ParentsOf(procedureSet).Should().BeEmpty("a Procedure rule set is not a secure child (model 5.2)");

        // 089a review K7: a LEGACY uploaded set carries the document it was read from (RuleSetService). sprk_document is an
        // ownership parent, so without the citation the set would be filed under the document. ebilling-r1 task 116: these cases pin
        // the entry until the column's -Delete run; they go in the same change that removes the entry.
        var legacySourceDocument = Guid.NewGuid();
        var legacySet = new Microsoft.Xrm.Sdk.Entity("sprk_ruleset", Guid.NewGuid())
        {
            ["sprk_sourcedocument"] = new Microsoft.Xrm.Sdk.EntityReference("sprk_document", legacySourceDocument),
        };
        RecordOwnershipResolver.IsCitation("sprk_ruleset", "sprk_sourcedocument").Should().BeTrue();
        RecordOwnershipContext.ParentsOf(legacySet).Should().BeEmpty("a legacy set's source document is provenance, not parentage");

        var legacyRecordSet = new Microsoft.Xrm.Sdk.Entity("sprk_ruleset", Guid.NewGuid())
        {
            ["sprk_matter"] = new Microsoft.Xrm.Sdk.EntityReference("sprk_matter", matter),
            ["sprk_sourcedocument"] = new Microsoft.Xrm.Sdk.EntityReference("sprk_document", legacySourceDocument),
        };
        RecordOwnershipContext.ParentsOf(legacyRecordSet).Should().Equal(new RecordOwnershipParent("sprk_matter", matter));

        var recordRule = new Microsoft.Xrm.Sdk.Entity("sprk_policy", Guid.NewGuid())
        {
            ["sprk_ruleset"] = new Microsoft.Xrm.Sdk.EntityReference("sprk_ruleset", Guid.NewGuid()),
        };
        RecordOwnershipContext.ParentsOf(recordRule).Select(p => p.EntityLogicalName).Should().Equal("sprk_ruleset");
    }

    // ── The core record pair (a Signal's and Decision Record's core record) ─────────────────────────────────────────────

    /// <summary>The pair is read by every lineage walk on the two tables that hold one, and is never an entry of the lookup map
    /// (ownership order, filing edges and the form library read the map as an edge registry).</summary>
    [Fact]
    public void LineageColumns_AreTheLookupsPlusTheCorePair_OnlyOnSignalsAndDecisionRecords()
    {
        foreach (var table in SecureChildLineage.Children.Values)
        {
            table.Lookups.Keys.Should().NotContain(new[] { "sprk_corerecordtype", "sprk_corerecordid" }, $"{table.LogicalName}'s pair is not a lookup");
            var expected = table.LogicalName is "sprk_signal" or "sprk_decisionrecord"
                ? table.Lookups.Keys.Concat(["sprk_corerecordtype", "sprk_corerecordid"])
                : table.Lookups.Keys;
            table.LineageColumns.Should().Equal(expected, table.LogicalName);
            table.HoldsCorePair.Should().Be(RecordOwnershipContext.CorePairTables.Contains(table.LogicalName));
        }
    }

    [Theory]
    [InlineData("sprk_project", true)]
    [InlineData("sprk_matter", true)]
    [InlineData("sprk_workassignment", true)]
    [InlineData("SPRK_PROJECT", true)]
    [InlineData("sprk_servicerequest", false)] // D-36: not a root, so the pair adds nothing
    [InlineData(null, false)]                  // the catalog names no core table: the caller holds it before asking
    public void CorePairParent_IsTheCoreRecord_OnlyWhenItIsARoot(string? coreTable, bool isParent)
    {
        var core = Guid.NewGuid();

        var parent = SecureChildLineage.CorePairParent(coreTable, core);

        if (isParent)
            parent.Should().Be((coreTable!.ToLowerInvariant(), core));
        else
            parent.Should().BeNull();
    }

    [Fact]
    public void CorePairMatches_NameTheFrontiersRootsByTheirStoredId_OnlyOnTablesWithAPair()
    {
        var (project, matter) = (Guid.NewGuid(), Guid.NewGuid());
        (string, Guid)[] frontier = [("sprk_project", project), ("sprk_event", Guid.NewGuid()), ("sprk_matter", matter)];

        SecureChildLineage.CorePairMatches("sprk_signal", frontier).Should().Equal(
            new[] { "D", "B", "P", "N" }.Select(f => ("sprk_corerecordid", (object)project.ToString(f).ToLowerInvariant()))
                .Concat(new[] { "D", "B", "P", "N" }.Select(f => ("sprk_corerecordid", (object)matter.ToString(f).ToLowerInvariant()))),
            "every form Guid.TryParse reads that a writer could store: D, {B}, (P) and N");
        SecureChildLineage.CorePairMatches("SPRK_DECISIONRECORD", frontier).Should().HaveCount(8);
        SecureChildLineage.CorePairMatches("sprk_event", frontier).Should().BeEmpty("an event has no pair");
        SecureChildLineage.CorePairMatches("sprk_signal", [("sprk_event", Guid.NewGuid())]).Should().BeEmpty("a child is never a core record");
    }

    [Fact]
    public void CorePairMatches_EveryStoredForm_ParsesBackToTheRoot_AsTheUpwardReadReadsIt()
    {
        var project = Guid.NewGuid();

        foreach (var (_, value) in SecureChildLineage.CorePairMatches("sprk_signal", [("sprk_project", project)]))
        {
            var row = new Microsoft.Xrm.Sdk.Entity("sprk_signal", Guid.NewGuid())
            {
                ["sprk_corerecordtype"] = new Microsoft.Xrm.Sdk.EntityReference("sprk_recordtype_ref", Guid.NewGuid()),
                ["sprk_corerecordid"] = (string)value,
            };
            RecordOwnershipContext.CorePairOf(row).CoreId.Should().Be(project, $"{value} is a form the upward read accepts");
        }
    }

    [Fact]
    public void CorePairMatches_AServiceRequestRoot_IsMatchedOnlyForTheOrdinaryPass()
    {
        var request = Guid.NewGuid();
        (string, Guid)[] frontier = [("sprk_servicerequest", request)];

        SecureChildLineage.CorePairMatches("sprk_signal", frontier).Should().BeEmpty("D-36: a service request is no secure root");
        SecureChildLineage.CorePairMatches("sprk_signal", frontier, alsoServiceRequests: true).Select(m => m.Value)
            .Should().Equal(new[] { "D", "B", "P", "N" }.Select(f => (object)request.ToString(f).ToLowerInvariant()));
        SecureChildLineage.CorePairMatches("sprk_event", frontier, alsoServiceRequests: true).Should().BeEmpty("an event has no pair");
    }

    // ── What a child receives (Dataverse AccessRights values as literals) ────────────────────────────────────────────

    // Owner round 91 (2026-10-10, task 179): Share is carried where the root share holds it; never Assign or Create.
    [Theory]
    [InlineData(1, 1)]                    // View Only
    [InlineData(262167, 262167)]          // Collaborate → Share kept (round 91)
    [InlineData(327703, 327703)]          // Full Access → Delete and Share kept
    [InlineData(23, 23)]                  // legacy Collaborate: no Share on the root, none on the child
    [InlineData(1 | 524288, 1)]           // a UI share carrying Assign → no Assign
    [InlineData(1 | 32, 1)]               // Create means nothing on a share
    [InlineData(262167 | 524288, 262167)] // Collaborate + Assign → Assign dropped, Share kept
    public void ChildMirrorMask_KeepsTheRootsRights_ExceptAssignAndCreate(int rootMask, int childMask)
    {
        // Must-not-fire (GitHub #2560): an ordinary child table keeps the full mirror, Share included where the root holds it.
        RecordShareLevels.ChildMirrorMask("sprk_document", rootMask).Should().Be(childMask);
        RecordShareLevels.ChildMirrorMask("sprk_event", rootMask).Should().Be(childMask);
    }

    // GitHub #2560: a mirrored share on a hard-deny row carries Read only — whatever the root share carries.
    public static TheoryData<string, int, int> HardDenyMirrors()
    {
        var data = new TheoryData<string, int, int>();
        foreach (var table in new[] { "sprk_storedfile", "sprk_procedureassignment", "sprk_ruleset", "sprk_policy", "sprk_policyversion" })
        {
            data.Add(table, 327703, 1);           // Full Access → Read
            data.Add(table, 262167, 1);           // Collaborate → Read
            data.Add(table, 1, 1);                // View Only → Read
            data.Add(table, 2, 0);                // Write only: no Read on the root, nothing on the child
            data.Add(table, 2 | 65536 | 262144, 0); // Write, Delete, Share without Read → nothing
            data.Add(table, 1 | 524288, 1);       // Read + Assign → Read
        }

        return data;
    }

    [Theory]
    [MemberData(nameof(HardDenyMirrors))]
    public void ChildMirrorMask_OnAHardDenyTable_IsReadOnly(string table, int rootMask, int childMask)
    {
        RecordShareLevels.ChildMirrorMask(table, rootMask).Should().Be(childMask);
        RecordShareLevels.ChildMirrorMask(" " + table.ToUpperInvariant() + " ", rootMask).Should().Be(childMask,
            "the hard-deny rule is by table name, as RecordOwnershipResolver.IsRestrictedContentTable reads it");
    }

    /// <summary>GitHub #2560: every hard-deny table, from the ONE list — so a table added to it later is covered too.</summary>
    [Fact]
    public void ChildMirrorMask_OnEveryHardDenyTable_CarriesReadOnly()
    {
        RecordOwnershipResolver.RestrictedContentTables.Should().NotBeEmpty();
        foreach (var table in RecordOwnershipResolver.RestrictedContentTables)
            RecordShareLevels.ChildMirrorMask(table, 327703 | 524288 | 32).Should().Be(1, $"{table} is a hard-deny table");

        // Which hard-deny tables are secure-lineage children today (the others are covered by name all the same). eBilling's rule set,
        // Procedure assignment and Stored File tables (ebilling-r1 tasks 089 / 090, on master since #2689) are both hard-deny and
        // filed under a secure root.
        SecureChildLineage.Children.Keys.Where(RecordOwnershipResolver.IsRestrictedContentTable)
            .Should().BeEquivalentTo("sprk_policy", "sprk_policyversion", "sprk_ruleset", "sprk_procedureassignment", "sprk_storedfile");
    }

    [Fact]
    public void ChildMirrorMask_RefusesABlankTable()
    {
        var blank = () => RecordShareLevels.ChildMirrorMask(" ", 1);
        blank.Should().Throw<ArgumentException>("every child mirror names the child's table");
    }

    // Must-not-fire (GitHub #2560): a secure ROOT inheriting its parent's sharees (task 158) keeps the full mirror.
    [Theory]
    [InlineData(1, 1)]
    [InlineData(262167, 262167)]
    [InlineData(327703, 327703)]
    [InlineData(23, 23)]
    [InlineData(1 | 524288, 1)]
    [InlineData(1 | 32, 1)]
    [InlineData(262167 | 524288, 262167)]
    public void InheritedRootMirrorMask_KeepsTheParentsRights_ExceptAssignAndCreate(int parentMask, int rootMask)
        => RecordShareLevels.InheritedRootMirrorMask(parentMask).Should().Be(rootMask);

    // ── GitHub #2560: the reconcile's drift finding ─────────────────────────────────────────────────────────────────

    [Fact]
    public void HardDenySharesWiderThanRead_FiresForAHardDenyRowWithAWiderShare_ByPrincipalKind()
    {
        var user = DataversePrincipalRef.User(Guid.Parse("00000000-0000-4000-8000-000000000001"));
        var team = DataversePrincipalRef.Team(Guid.Parse("00000000-0000-4000-8000-000000000002"));
        var reader = DataversePrincipalRef.User(Guid.Parse("00000000-0000-4000-8000-000000000003"));
        var shares = new Dictionary<DataversePrincipalRef, int> { [user] = 1 | 2 | 65536 | 262144, [team] = 2, [reader] = 1 };

        SecureChildShareSynchronizer.HardDenySharesWiderThanRead("sprk_policy", shares)
            .Should().Equal(DataversePrincipalKind.SystemUser, DataversePrincipalKind.Team);
    }

    [Fact]
    public void HardDenySharesWiderThanRead_DoesNotFire_ForReadOnlySharesOrAnOrdinaryTable()
    {
        var user = DataversePrincipalRef.User(Guid.NewGuid());
        SecureChildShareSynchronizer.HardDenySharesWiderThanRead(
                "sprk_policyversion", new Dictionary<DataversePrincipalRef, int> { [user] = 1 })
            .Should().BeEmpty("a Read-only share on a hard-deny row is the mirror");
        SecureChildShareSynchronizer.HardDenySharesWiderThanRead(
                "sprk_document", new Dictionary<DataversePrincipalRef, int> { [user] = 327703 })
            .Should().BeEmpty("an ordinary child table carries the full mirror");
    }

    [Fact]
    public void ChildMirrorRights_WritesTheCanonicalLiteral_AndRefusesAssign()
    {
        RecordShareLevels.ChildMirrorRights("sprk_document", 65559).AccessRightsCsv
            .Should().Be("ReadAccess,WriteAccess,AppendAccess,AppendToAccess,DeleteAccess");
        RecordShareLevels.ChildMirrorRights("sprk_document", 262167).AccessRightsCsv
            .Should().Be("ReadAccess,WriteAccess,AppendAccess,AppendToAccess,ShareAccess");
        RecordShareLevels.ChildMirrorRights("sprk_document", 1).AccessRightsCsv.Should().Be("ReadAccess");

        var withAssign = () => RecordShareLevels.ChildMirrorRights("sprk_document", 1 | 524288);
        withAssign.Should().Throw<ArgumentOutOfRangeException>("a child mirror never carries Assign");
    }

    // GitHub #2560, defence in depth: the last check before a mirrored share is written refuses anything but Read on a
    // hard-deny table, whatever the caller computed.
    [Theory]
    [InlineData("sprk_policy", 1 | 2)]
    [InlineData("sprk_policy", 2)]
    [InlineData("sprk_policyversion", 262167)]
    [InlineData("sprk_storedfile", 1 | 65536)]
    [InlineData("SPRK_POLICY", 1 | 262144)]
    public void ChildMirrorRights_OnAHardDenyTable_RefusesEveryBitButRead(string table, int mask)
    {
        var write = () => RecordShareLevels.ChildMirrorRights(table, mask);
        write.Should().Throw<ArgumentOutOfRangeException>("a mirrored share on a hard-deny row carries only Read")
            .WithMessage("*hard-deny*");
    }

    [Fact]
    public void ChildMirrorRights_OnAHardDenyTable_AllowsRead_AndAnOrdinaryTableAllowsWrite()
    {
        RecordShareLevels.ChildMirrorRights("sprk_policy", 1).AccessRightsCsv.Should().Be("ReadAccess");
        RecordShareLevels.ChildMirrorRights("sprk_policyversion", 1).AccessRightsCsv.Should().Be("ReadAccess");

        // Must-not-fire: an ordinary child table takes Write (and the rest of the mirrorable set) as before.
        RecordShareLevels.ChildMirrorRights("sprk_document", 1 | 2).AccessRightsCsv.Should().Be("ReadAccess,WriteAccess");
        RecordShareLevels.ChildMirrorRights("sprk_event", 2).AccessRightsCsv.Should().Be("WriteAccess");
    }

    [Fact]
    public void ChildMirrorRights_RefusesABlankTable()
    {
        var blank = () => RecordShareLevels.ChildMirrorRights(" ", 1);
        blank.Should().Throw<ArgumentException>();
    }

    // ── unified-access-control-r2 task 191b: the external markers ────────────────────────────────────────────────────

    /// <summary>
    /// Task 191b (#2179 design v2 §3.3): every registry table's marker, pinned. A table added without a decision does not
    /// compile (the marker is a required positional argument); a marker changed by accident fails here.
    /// </summary>
    [Fact]
    public void EveryTable_DeclaresTheExpectedExternalMarker()
    {
        var expected = new Dictionary<string, ExternalMarker>(StringComparer.OrdinalIgnoreCase)
        {
            ["sprk_communication"] = ExternalMarker.Predicate(ExternalOwnRule.Communication065),
            ["sprk_communicationthread"] = ExternalMarker.Predicate(ExternalOwnRule.ThreadOpen),
            ["sprk_document"] = ExternalMarker.Predicate(ExternalOwnRule.DocumentNarrowing),
            ["sprk_invoice"] = ExternalMarker.Predicate(ExternalOwnRule.InvoiceSource),
            ["sprk_emailartifact"] = ExternalMarker.Never,
            ["sprk_attachmentartifact"] = ExternalMarker.Never,
            ["sprk_emailreviewlog"] = ExternalMarker.Never,
            ["sprk_analysis"] = ExternalMarker.DocumentText,
            ["sprk_analysisoutput"] = ExternalMarker.DocumentText,
            ["sprk_policy"] = ExternalMarker.HardDeny,
            ["sprk_policyversion"] = ExternalMarker.HardDeny,
            ["sprk_procedureassignment"] = ExternalMarker.HardDeny,
            ["sprk_ruleset"] = ExternalMarker.HardDeny,
            ["sprk_storedfile"] = ExternalMarker.HardDeny,
            // spaarke-ip-module-r1 task 030: never external until task 031 decides external grants on a family.
            ["sprk_ipright"] = ExternalMarker.Never,
            ["sprk_iprightlink"] = ExternalMarker.Never,
            ["sprk_ipinventorlink"] = ExternalMarker.Never,
            ["sprk_ipownership"] = ExternalMarker.Never,
            ["sprk_iptrademarkclass"] = ExternalMarker.Never,
            ["sprk_ipdesignitem"] = ExternalMarker.Never,
            ["sprk_iprenewal"] = ExternalMarker.Never,
            ["sprk_ipwizardrun"] = ExternalMarker.Never,
        };

        foreach (var table in SecureChildLineage.Children.Values)
        {
            table.External.Should().NotBeNull($"{table.LogicalName} declares a marker");
            table.External.Should().Be(
                expected.TryGetValue(table.LogicalName, out var marker) ? marker : ExternalMarker.None,
                $"{table.LogicalName}'s external marker");
        }

        // ebilling-r1 ISS-054 (#3143): the Procedure and its versions are hard-deny outside the lineage, not communication content.
        SecureChildLineage.OutsideLineage.Should().BeEquivalentTo(
            new Dictionary<string, ExternalMarker>
            {
                ["sprk_affinity"] = ExternalMarker.Never,
                ["sprk_procedure"] = ExternalMarker.HardDeny,
                ["sprk_procedureversion"] = ExternalMarker.HardDeny,
            });
    }

    /// <summary>ebilling-r1 ISS-054 (#3143): the registry itself says the Procedure tables are never external (hard-deny), they
    /// are not lineage children, and they stay out of the communication-content set the assistant's guard refuses.</summary>
    [Fact]
    public void ExternalMarkerOf_TheProcedureTables_IsHardDeny_AndNotCommunicationContent()
    {
        foreach (var table in new[] { "sprk_procedure", "sprk_procedureversion", "SPRK_Procedure" })
        {
            SecureChildLineage.ExternalMarkerOf(table).Should().Be(ExternalMarker.HardDeny, table);
            SecureChildLineage.IsChild(table).Should().BeFalse(table);
            SecureChildLineage.IsRoot(table).Should().BeFalse(table);
            SecureChildLineage.NeverExternalTables.Should().NotContain(table);
        }

        SecureChildLineage.ExternalMarkerOf("sprk_procedures").Should().BeNull("a neighbouring name is not declared");
    }

    /// <summary>Task 191b: the communication-content tables (the guard's refused list) are the registry's Never markers.</summary>
    [Fact]
    public void NeverExternalTables_AreTheCommunicationContentTables()
    {
        SecureChildLineage.NeverExternalTables.Should().BeEquivalentTo(
            "sprk_emailartifact", "sprk_attachmentartifact", "sprk_emailreviewlog", "sprk_affinity",
            // spaarke-ip-module-r1 task 030: the IP children are never external (no grant can name a family) until task 031.
            "sprk_ipright", "sprk_iprightlink", "sprk_ipinventorlink", "sprk_ipownership",
            // spaarke-ip-module-r1 task 050: the right's class rows and design item rows.
            "sprk_iptrademarkclass", "sprk_ipdesignitem",
            // spaarke-ip-module-r1 task 060: the right's renewal period rows.
            "sprk_iprenewal",
            // spaarke-ip-module-r1 task 037b (b1): the family's wizard run rows.
            "sprk_ipwizardrun");
        SecureChildLineage.ExternalMarkerOf("sprk_affinity").Should().Be(ExternalMarker.Never);
        SecureChildLineage.ExternalMarkerOf("sprk_matter").Should().BeNull("a root declares no marker: its own flags decide it");
        SecureChildLineage.ExternalMarkerOf("sprk_unknown").Should().BeNull();
    }

    [Fact]
    public void ExternalMarker_Predicate_RefusesNoRule_AndTheKindsAreDistinct()
    {
        var none = () => ExternalMarker.Predicate(ExternalOwnRule.None);
        none.Should().Throw<ArgumentOutOfRangeException>();

        ExternalMarker.None.Kind.Should().Be(ExternalMarkerKind.None);
        ExternalMarker.DocumentText.Kind.Should().Be(ExternalMarkerKind.None);
        ExternalMarker.DocumentText.CarriesDocumentText.Should().BeTrue();
        ExternalMarker.None.CarriesDocumentText.Should().BeFalse();
        ExternalMarker.Never.Kind.Should().Be(ExternalMarkerKind.Never);
        ExternalMarker.HardDeny.Kind.Should().Be(ExternalMarkerKind.HardDeny);
        ExternalMarker.HardDeny.Should().NotBe(ExternalMarker.Never);
        ExternalMarker.Predicate(ExternalOwnRule.ThreadOpen).Should().Be(ExternalMarker.Predicate(ExternalOwnRule.ThreadOpen));
        ExternalMarker.None.Should().NotBe(ExternalMarker.DocumentText);
    }

    /// <summary>
    /// Task 191b (#2179 design §0 item 1): every hard-deny table (<see cref="RecordOwnershipResolver.RestrictedContentTables"/>)
    /// the registry knows is <see cref="ExternalMarkerKind.HardDeny"/> (or <see cref="ExternalMarkerKind.Never"/>), so a new
    /// hard-deny table cannot arrive as None and be shared with externals; and none is in the Never set, which is the
    /// assistant guard's refused list and message (unchanged).
    /// </summary>
    [Fact]
    public void EveryHardDenyTableInTheRegistry_IsNeverExternallyVisible()
    {
        var inRegistry = RecordOwnershipResolver.RestrictedContentTables
            .Where(t => SecureChildLineage.ExternalMarkerOf(t) is not null)
            .ToList();

        inRegistry.Should().NotBeEmpty();
        foreach (var table in inRegistry)
            SecureChildLineage.ExternalMarkerOf(table)!.Kind.Should().BeOneOf(
                new[] { ExternalMarkerKind.HardDeny, ExternalMarkerKind.Never }, $"{table} is a hard-deny table");
        SecureChildLineage.NeverExternalTables.Should().NotIntersectWith(RecordOwnershipResolver.RestrictedContentTables);
    }

    /// <summary>
    /// #1821, task 194b: a document filed under several records is owned through its parent document, then its core records, then
    /// its <c>sprk_related*</c> links, whatever order Dataverse returns its columns in. The first one's business unit decides an
    /// ordinary document's owner, so a reversed order would give the document to another unit's team.
    /// </summary>
    [Fact]
    public void ADocumentsPrimary_IsItsParentDocument_ThenItsCoreRecord_ThenARelatedLink()
    {
        var parentDocument = new Microsoft.Xrm.Sdk.EntityReference("sprk_document", Guid.NewGuid());
        var matter = new Microsoft.Xrm.Sdk.EntityReference("sprk_matter", Guid.NewGuid());
        var communication = new Microsoft.Xrm.Sdk.EntityReference("sprk_communication", Guid.NewGuid());
        var row = new Microsoft.Xrm.Sdk.Entity("sprk_document", Guid.NewGuid())
        {
            ["sprk_relatedcommunication"] = communication,
            ["sprk_matter"] = matter,
            ["sprk_parentdocument"] = parentDocument,
        };

        Parents().Should().Equal(parentDocument.Id, matter.Id, communication.Id);
        row.Attributes.Remove("sprk_parentdocument");
        Parents().Should().Equal(matter.Id, communication.Id);

        IEnumerable<Guid> Parents() => RecordOwnershipContext.OrderedParentsOf(row).Select(p => p.RecordId);
    }

    /// <summary>
    /// #1821, task 194b: within each of those groups a document's lookups keep their declaration order, and the version link, added
    /// to the shared filing definition here, comes last.
    /// </summary>
    [Fact]
    public void ADocumentsLookupOrder_KeepsTheDeclarationOrderInEachGroup_AndTheVersionLinkLast()
    {
        string[] core = ["sprk_matter", "sprk_project", "sprk_workassignment"];
        var declared = Spaarke.Dataverse.Invariants.RecordFilingLookups.ByTable["sprk_document"].Select(l => l.Column).ToList();
        declared.Should().Contain(core).And.Contain("sprk_parentdocument");

        SecureChildLineage.Children["sprk_document"].LookupOrder.Should().Equal(
        [
            "sprk_parentdocument",
            .. declared.Where(core.Contains),
            .. declared.Where(c => c != "sprk_parentdocument" && !core.Contains(c)),
            "sprk_currentversionid",
        ]);
    }

    /// <summary>Task 191b: the predicate's two document edges are registry lookups of the document (a renamed column would
    /// silently stop the chain bound).</summary>
    [Fact]
    public void TheDocumentChainAndLinkColumns_AreDocumentLookups()
    {
        var document = SecureChildLineage.Children["sprk_document"];

        document.Lookups[Sprk.Bff.Api.Infrastructure.ExternalAccess.ExternalDocumentNarrowing.ParentDocumentAttribute]
            .Should().Be("sprk_document");
        document.Lookups[Sprk.Bff.Api.Infrastructure.ExternalAccess.ExternalDocumentNarrowing.RelatedCommunicationAttribute]
            .Should().Be("sprk_communication");
    }
}
