using System.Collections.Frozen;
using System.Xml.Linq;
using FluentAssertions;
using Spaarke.Dataverse;
using Spaarke.Dataverse.Invariants;
using Sprk.Bff.Api.Infrastructure.Dataverse;
using Sprk.Bff.Api.Infrastructure.ExternalAccess;
using Sprk.Bff.Api.Services.Access;
using Sprk.Bff.Api.Services.Communication;
using Sprk.Bff.Api.Services.Communication.Access;
using Sprk.Bff.Api.Services.Dataverse;
using Sprk.Bff.Api.Services.RecordCreation;
using Xunit;

namespace Sprk.Bff.Api.Tests.Domain.Dataverse.Invariants;

/// <summary>
/// The shared column sets (<see cref="RecordColumnSets"/>, data-onboarding task 015 step 3b, part 1). The BFF's
/// <c>RecordTableRules</c> and <c>InheritedAccessPermission</c> now read these sets instead of their own lists, and the
/// onboarding bulk checks read them too.
/// </summary>
/// <remarks>
/// <para><b>Edits go to the owner.</b> The snapshot tests below pin each set's exact members. A failing snapshot means a
/// set changed: the owner reviews the change before the snapshot is updated. The <c>RecordTableRules</c> sets belong to
/// field-mapping-r1; the owner, creator, access and communication sets belong to uac-r2.</para>
/// <para><b>Same as before the move.</b> The expected members are the lists as they were in <c>RecordTableRules.cs</c> and
/// <c>ParentLineage.cs</c> at master 94e9c68488. Each set is case-insensitive and frozen, as uac-r2 required. The BFF views
/// are the same instances, not copies. Where a member was a BFF constant, a test pins the shared literal equal to that
/// constant, so neither can drift.</para>
/// <para>Pure data, no I/O: <c>tests/unit/domain/**</c> (ADR-038 §2 path 6).</para>
/// </remarks>
public class RecordColumnSetsTests
{
    // ── Snapshots: the exact members (edits go to the set's owner) ────────────────────────────────────────────────

    [Fact(DisplayName = "Task 015 3b (field-mapping-r1 owns): CommonServerOwnedColumns holds exactly the pre-move list")]
    public void CommonServerOwnedColumns_Snapshot() =>
        AssertFrozenAndExactly(RecordColumnSets.CommonServerOwnedColumns,
            "ownerid", "owninguser", "owningteam", "owningbusinessunit",
            "createdby", "createdon", "createdonbehalfby",
            "modifiedby", "modifiedon", "modifiedonbehalfby",
            "overriddencreatedon", "importsequencenumber");

    [Fact(DisplayName = "MessageColumns holds exactly the message columns of a communication")]
    public void MessageColumns_Snapshot()
    {
        AssertFrozenAndExactly(RecordColumnSets.MessageColumns,
            "sprk_from", "sprk_to", "sprk_cc", "sprk_bcc",
            "sprk_subject", "sprk_body", "sprk_bodyformat",
            "sprk_sentat", "sprk_receiveddate", "overriddencreatedon",
            "sprk_direction", "sprk_communicationtype",
            "sprk_graphmessageid", "sprk_internetmessageid", "sprk_inreplyto",
            "sprk_acsmessageid", "sprk_acsthreadid", "sprk_correlationid",
            "sprk_hasattachments", "sprk_attachmentcount",
            "sprk_deliveredmailboxes", "sprk_savedbyusers",
            "sprk_errormessage", "sprk_retrycount",
            "sprk_isprivate", "sprk_isinternalonly",
            "statuscode", "statecode");
        RecordColumnSets.MessageTable.Should().Be("sprk_communication");
        RecordColumnSets.MessageColumns.Should()
            .NotContain(RecordColumnSets.BffOwnedCommunicationColumns[RecordColumnSets.MessageTable], "that set has its own refusal")
            .And.Contain(RecordColumnSets.CommunicationAccessColumns);
    }

    [Fact(DisplayName = "Task 015 4a (uac-r2 pass 2 condition a; uac-r2 owns): NeverDerivedColumns holds exactly the platform columns and every engine stamp")]
    public void NeverDerivedColumns_Snapshot() =>
        AssertFrozenAndExactly(RecordColumnSets.NeverDerivedColumns,
            [
                "ownerid", "owninguser", "owningteam", "owningbusinessunit",
                "createdby", "createdon", "createdonbehalfby",
                "modifiedby", "modifiedon", "modifiedonbehalfby",
                "overriddencreatedon", "importsequencenumber",
                "sprk_securitybu", "statecode",
                "sprk_rulekey", "sprk_ruleversion", "sprk_releaseid", "sprk_contenthash", "sprk_engineversion", "sprk_calendarversion",
                "sprk_sourceaction", "sprk_runid", "sprk_fieldprovenance", "sprk_officetimezone",
                "sprk_engineright", "sprk_engineseal",
                "sprk_blockid", "sprk_memberkey", "sprk_closuregroup", "sprk_familystatus",
                "sprk_intentkey", "sprk_candidateid", "sprk_sourcedocument", "sprk_confirmationstate",
                "sprk_completionoutcome", "sprk_intakechannel", "sprk_confidenceband", "sprk_candidatepayload", "sprk_candidatefinished",
            ]);

    [Fact(DisplayName = "Task 015 4a (uac-r2 pass 2 condition a): NeverDerivedColumns covers every engine stamp, and uac-r2's listed platform columns")]
    public void NeverDerivedColumns_CoversTheEngineStampsAndTheListedPlatformColumns()
    {
        RecordColumnSets.NeverDerivedColumns.Should().Contain(RecordColumnSets.EventWriterOnlyColumns);
        RecordColumnSets.NeverDerivedColumns.Should().Contain(
        [
            "ownerid", "owninguser", "owningteam", "owningbusinessunit", "sprk_securitybu", "createdon", "createdby",
            "modifiedon", "modifiedby", "overriddencreatedon", "createdonbehalfby", "statecode",
        ]);
        RecordColumnSets.NeverDerivedColumns.Should().NotContain("sprk_accesspermission", "slice 4d's row-7 derivation sets it, declared");
    }

    [Fact(DisplayName = "Task 015 3b (field-mapping-r1 owns): RootServerOwnedColumns holds exactly the pre-move list, and task 041's flag")]
    public void RootServerOwnedColumns_Snapshot() =>
        AssertFrozenAndExactly(RecordColumnSets.RootServerOwnedColumns,
            "sprk_containerid", "sprk_securitybu", "sprk_accesspermission", "sprk_dontmonitor");

    [Fact(DisplayName = "Task 041: the Don't Monitor flag is one shared name, alone in its set")]
    public void MonitoringFlagOnly_Snapshot() =>
        AssertFrozenAndExactly(RecordColumnSets.MonitoringFlagOnly, "sprk_dontmonitor");

    [Fact(DisplayName = "Task 015 3b (field-mapping-r1 owns): the single-column names are the pre-move literals")]
    public void SingleColumnNames_Snapshot()
    {
        RecordColumnSets.DocumentAccessRecordColumn.Should().Be("sprk_accessinheritance");
        RecordColumnSets.MatterNumberColumn.Should().Be("sprk_matternumber");
        RecordColumnSets.ProjectNumberColumn.Should().Be("sprk_projectnumber");
        RecordColumnSets.EventNumberColumn.Should().Be("sprk_eventnumber");
    }

    [Fact(DisplayName = "Task 015 3b (uac-r2 owns): the regarding pair names are the pre-move literals")]
    public void RegardingPairNames_Snapshot()
    {
        RecordColumnSets.RegardingPairIdColumn.Should().Be("sprk_regardingrecordid");
        RecordColumnSets.RegardingPairTypeColumn.Should().Be("sprk_regardingrecordtype");
    }

    [Fact(DisplayName = "Task 015 4d-2: the core ancestor columns of the event and the communication are those the solution deploys")]
    public void CoreAncestorColumns_AreTheSolutionsCoreLookups()
    {
        var core = CoreAncestorTaxonomy.CoreAncestorLookups.Select(l => l.LookupAttribute).ToList();
        foreach (var (table, folder, set) in new[]
                 {
                     ("sprk_event", "sprk_Event", RecordColumnSets.EventCoreAncestorColumns),
                     ("sprk_communication", "sprk_Communication", RecordColumnSets.CommunicationCoreAncestorColumns),
                 })
        {
            var entity = File.ReadAllText(Path.Combine(
                RecordNumberFixture.RepoRoot(), "src", "dataverse", "solutions", "SpaarkeMaster", "Entities", folder, "Entity.xml"));
            var deployed = core.Where(c => entity.Contains($"<attribute PhysicalName=\"{c}\"", StringComparison.OrdinalIgnoreCase));

            // The IP family column is deployed, and a load does not take it yet (R1UnsupportedRegardingLookups).
            AssertFrozenAndExactly(set, [.. deployed.Except(RecordColumnSets.R1UnsupportedRegardingLookups[table])]);
            AssertFrozenAndExactly(set, "sprk_regardingproject", "sprk_regardingmatter", "sprk_regardingworkassignment",
                "sprk_regardingservicerequest");
            RecordColumnSets.R1CoreAncestorColumns[table].Should().BeSameAs(set);
        }

        RecordColumnSets.R1CoreAncestorColumns.Keys.Should().BeEquivalentTo("sprk_event", "sprk_communication");
    }

    [Theory(DisplayName = "Task 015 4d-2 (uac-r2): every regarding lookup a stamped table deploys is in exactly one of the rule's lists")]
    [InlineData("sprk_event", "sprk_Event")]
    [InlineData("sprk_communication", "sprk_Communication")]
    public void EveryRegardingLookupOfAStampedTable_IsKnownToTheStampRule_Once(string table, string folder)
    {
        var deployed = XDocument.Load(Path.Combine(
                RecordNumberFixture.RepoRoot(), "src", "dataverse", "solutions", "SpaarkeMaster", "Entities", folder, "Entity.xml"))
            .Descendants("attribute")
            .Where(a => string.Equals((string?)a.Element("Type"), "lookup", StringComparison.OrdinalIgnoreCase))
            .Select(a => ((string)a.Attribute("PhysicalName")!).ToLowerInvariant())
            .Where(name => name.StartsWith("sprk_regarding", StringComparison.Ordinal))
            .ToList();
        List<string> listed =
        [
            .. CoreAncestorTaxonomy.StampSourceColumns[table].Select(s => s.Column)
                .Except(RecordColumnSets.R1UnsupportedRegardingLookups[table]),
            .. RecordColumnSets.R1CoreAncestorColumns[table],
            .. CoreAncestorTaxonomy.PartyRegardingColumnNames(table),
            RecordColumnSets.RegardingPairTypeColumn,
            .. RecordColumnSets.R1UnsupportedRegardingLookups[table],
        ];

        deployed.Should().Contain("sprk_regardingmatter", "the solution file was read");
        listed.Should().OnlyHaveUniqueItems().And.BeEquivalentTo(deployed);
        RecordColumnSets.R1UnsupportedRegardingLookups.Keys.Should().BeEquivalentTo(RecordColumnSets.R1CoreAncestorColumns.Keys);
        AssertFrozenAndExactly(
            RecordColumnSets.R1UnsupportedRegardingLookups[table], "sprk_regardingipright", "sprk_regardingipfamily");
    }

    [Fact(DisplayName = "Task 015 3b (uac-r2 owns): OwnerColumns holds exactly the pre-move list")]
    public void OwnerColumns_Snapshot() =>
        AssertFrozenAndExactly(RecordColumnSets.OwnerColumns,
            "ownerid", "owninguser", "owningteam", "owningbusinessunit");

    [Fact(DisplayName = "Task 015 3b (uac-r2 owns): CreatorColumns holds exactly the pre-move list")]
    public void CreatorColumns_Snapshot() =>
        AssertFrozenAndExactly(RecordColumnSets.CreatorColumns,
            "sprk_createdbyperson", "sprk_createdbycontact", "sprk_requestedby");

    [Fact(DisplayName = "Task 015 3b (uac-r2 owns): ContactAccessColumns holds exactly the pre-move list")]
    public void ContactAccessColumns_Snapshot() =>
        AssertFrozenAndExactly(RecordColumnSets.ContactAccessColumns,
            "sprk_externalobjectid", "sprk_externalobjectidkey", "sprk_identityplane", "sprk_externaltenantid",
            "sprk_externalinvitedon", "sprk_externalinvitecodehash", "sprk_externalaccessremovedon",
            "sprk_externalinvitedemailhash", "sprk_externalinvitedtenantid",
            "sprk_identitycollisionon", "sprk_identitycollisionoid", "sprk_identitycollisionplane",
            "sprk_identitycollisionreason", "sprk_identitycollisionparties",
            "sprk_standinggrant", "sprk_accesspermissiongrant");

    [Fact(DisplayName = "Task 015 3b (uac-r2 owns): OrganizationAccessColumns holds exactly the pre-move list")]
    public void OrganizationAccessColumns_Snapshot() =>
        AssertFrozenAndExactly(RecordColumnSets.OrganizationAccessColumns,
            "sprk_standinggrant", "sprk_accesspermissiongrant");

    [Fact(DisplayName = "Task 015 3b (uac-r2 owns): BffOwnedCommunicationColumns holds exactly the pre-move tables and columns")]
    public void BffOwnedCommunicationColumns_Snapshot()
    {
        var sets = RecordColumnSets.BffOwnedCommunicationColumns;
        sets.Should().BeAssignableTo<FrozenDictionary<string, IReadOnlySet<string>>>("the dictionary cannot be added to at run time");
        sets.Keys.Should().BeEquivalentTo("sprk_communicationthread", "sprk_communication");
        sets.ContainsKey("SPRK_Communication").Should().BeTrue("the tables were matched in any case");

        AssertFrozenAndExactly(sets["sprk_communicationthread"], "sprk_threadtype", "sprk_isdefaultthread");
        AssertFrozenAndExactly(sets["sprk_communication"],
            "sprk_sentby", "sprk_directrecipient", "sprk_communicationthread",
            "sprk_privatecontextmatter", "sprk_privatecontextproject", "sprk_privatecontextworkassignment",
            "sprk_documentfilingpending");
    }

    [Fact(DisplayName = "Task 015 4b (uac-r2 condition 3; uac-r2 owns): the RefuseAppOnlyWrite column names are the pre-move literals")]
    public void AppOnlyColumnNames_Snapshot()
    {
        RecordColumnSets.AccessPermissionColumn.Should().Be("sprk_accesspermission");
        RecordColumnSets.SubmissionMarkerColumn.Should().Be("sprk_restrictedbysubmission");
        RecordColumnSets.DocumentTable.Should().Be("sprk_document");
    }

    [Fact(DisplayName = "Task 015 4b (uac-r2 condition 3; uac-r2 owns): NarrowingRecordTables holds exactly the pre-move list")]
    public void NarrowingRecordTables_Snapshot() =>
        AssertFrozenAndExactly(RecordColumnSets.NarrowingRecordTables, "sprk_document", "sprk_communication");

    [Fact(DisplayName = "Task 015 4b (uac-r2 condition 3; uac-r2 owns): DocumentLinkColumns holds exactly the pre-move list")]
    public void DocumentLinkColumns_Snapshot() =>
        AssertFrozenAndExactly(RecordColumnSets.DocumentLinkColumns, "sprk_parentdocument", "sprk_relatedcommunication");

    [Fact(DisplayName = "Task 015 4b (uac-r2 condition 3; uac-r2 owns): BffOwnedDocumentColumns holds exactly the pre-move list")]
    public void BffOwnedDocumentColumns_Snapshot() =>
        AssertFrozenAndExactly(RecordColumnSets.BffOwnedDocumentColumns,
            "sprk_graphdriveid", "sprk_graphitemid", "sprk_graphitemidbound", "sprk_driveitemid", "sprk_relocationpending",
            "sprk_relocatedversions", "sprk_filepath", "sprk_emailmessageid", "sprk_isemailarchive");

    [Fact(DisplayName = "Task 015 4b (uac-r2 condition 3; uac-r2 owns): SecureRootColumns holds exactly the pre-move list")]
    public void SecureRootColumns_Snapshot() =>
        AssertFrozenAndExactly(RecordColumnSets.SecureRootColumns,
            "sprk_issecure", "sprk_accesspermission", "sprk_accessinheritance", "sprk_securitybu", "sprk_containerid");

    // ── One source: the BFF reads these sets, it holds no copy ────────────────────────────────────────────────────

    [Fact(DisplayName = "Task 015 4b (uac-r2 condition 3): InheritedAccessPermission's RefuseAppOnlyWrite sets are the shared instances, not copies")]
    public void InheritedAccessPermission_ReadsTheSharedAppOnlySets()
    {
        InheritedAccessPermission.RecordTables.Should().BeSameAs(RecordColumnSets.NarrowingRecordTables);
        InheritedAccessPermission.DocumentLinkColumns.Should().BeSameAs(RecordColumnSets.DocumentLinkColumns);
        InheritedAccessPermission.BffOwnedDocumentColumns.Should().BeSameAs(RecordColumnSets.BffOwnedDocumentColumns);
        InheritedAccessPermission.SecureRootColumns.Should().NotBeEmpty();
        foreach (var (root, columns) in InheritedAccessPermission.SecureRootColumns)
            columns.Should().BeSameAs(RecordColumnSets.SecureRootColumns, root);

        InheritedAccessPermission.Column.Should().Be(RecordColumnSets.AccessPermissionColumn);
        InheritedAccessPermission.SubmissionMarkerColumn.Should().Be(RecordColumnSets.SubmissionMarkerColumn);
    }

    [Fact(DisplayName = "Task 015 4b: RecordTableRules.SecureRootAccessColumns is the shared SecureRootColumns without the container")]
    public void SecureRootAccessColumns_AreTheSharedSetWithoutTheContainer()
    {
        RecordTableRules.SecureRootAccessColumns.Should().BeEquivalentTo(
            RecordColumnSets.SecureRootColumns.Where(c => c != RecordContainerResolver.ContainerColumn));
        RecordTableRules.SecureRootAccessColumns.Should().HaveCount(4).And.OnlyHaveUniqueItems()
            .And.NotContain(RecordContainerResolver.ContainerColumn);
        RecordTableRules.SecureRootAccessColumns.Should().BeEquivalentTo(
            "sprk_issecure", "sprk_accesspermission", "sprk_accessinheritance", "sprk_securitybu");
    }

    [Fact(DisplayName = "Task 015 3b: RecordTableRules reads the shared sets and constants, not copies")]
    public void RecordTableRules_ReadsTheSharedSets()
    {
        RecordTableRules.CommonServerOwnedColumns.Should().BeSameAs(RecordColumnSets.CommonServerOwnedColumns);
        foreach (var root in new[] { "sprk_matter", "sprk_project", "sprk_workassignment" })
            RecordTableRules.Get(root).TableServerOwnedColumns.Should().BeSameAs(RecordColumnSets.RootServerOwnedColumns, root);

        RecordTableRules.Get("sprk_document").TableServerOwnedColumns.Should().BeEquivalentTo([RecordColumnSets.DocumentAccessRecordColumn]);
        RecordTableRules.Get("sprk_matter").AutonumberColumn.Should().Be(RecordColumnSets.MatterNumberColumn);
        RecordTableRules.Get("sprk_project").AutonumberColumn.Should().Be(RecordColumnSets.ProjectNumberColumn);
        RecordTableRules.Get("sprk_event").AutonumberColumn.Should().Be(RecordColumnSets.EventNumberColumn);
    }

    [Fact(DisplayName = "Task 015 3b: InheritedAccessPermission reads the shared sets, not copies")]
    public void InheritedAccessPermission_ReadsTheSharedSets()
    {
        InheritedAccessPermission.OwnerColumns.Should().BeSameAs(RecordColumnSets.OwnerColumns);
        InheritedAccessPermission.CreatorColumns.Should().BeSameAs(RecordColumnSets.CreatorColumns);
        InheritedAccessPermission.BffOwnedCommunicationColumns.Should().BeSameAs(RecordColumnSets.BffOwnedCommunicationColumns);
        InheritedAccessPermission.AccessColumns[SubjectStandingGrantReader.ContactEntity]
            .Should().BeSameAs(RecordColumnSets.ContactAccessColumns);
        InheritedAccessPermission.AccessColumns[SubjectStandingGrantReader.OrganizationEntity]
            .Should().BeSameAs(RecordColumnSets.OrganizationAccessColumns);
    }

    // ── Pins: each shared literal equals the BFF constant it replaced ─────────────────────────────────────────────

    [Fact(DisplayName = "Task 015 3b: the field-mapping sets equal the BFF constants they were built from")]
    public void FieldMappingSets_EqualTheBffConstants()
    {
        RecordColumnSets.RootServerOwnedColumns.Should().BeEquivalentTo(
            "sprk_containerid", SecurableEntityRegistry.SecurityBusinessUnitAttribute, InheritedAccessPermission.Column, RecordColumnSets.MonitoringFlagColumn);
        RecordColumnSets.DocumentAccessRecordColumn.Should().Be(AccessInheritance.Column);
    }

    [Fact(DisplayName = "Task 015 3b (field-mapping-r1 condition 2): the regarding pair names equal SecureRootInheritance's")]
    public void RegardingPairNames_EqualSecureRootInheritance()
    {
        const string because = "SecureRootInheritance is uac-r2's file and is not repointed at the shared name: if the two differ, the "
            + "edit goes to uac-r2, and RecordColumnSets (field-mapping-r1, used by the mapping core and the onboarding job) moves with it";
        RecordColumnSets.RegardingPairIdColumn.Should().Be(SecureRootInheritance.PairIdColumn, because);
        RecordColumnSets.RegardingPairTypeColumn.Should().Be(SecureRootInheritance.PairTypeColumn, because);
    }

    [Fact(DisplayName = "Task 015 3b: the uac-r2 sets equal the BFF constants they were built from")]
    public void AccessSets_EqualTheBffConstants()
    {
        RecordColumnSets.CreatorColumns.Should().BeEquivalentTo(
            RecordCreatorPerson.Column, ExternalDataService.CreatedByContactColumn, "sprk_requestedby");

        RecordColumnSets.ContactAccessColumns.Should().BeEquivalentTo(
            ContactBindingDecision.ExternalObjectIdColumn,
            ContactBindingDecision.KeyMirrorColumn,
            ContactBindingDecision.IdentityPlaneColumn,
            ContactBindingDecision.ExternalTenantIdColumn,
            ContactBindingDecision.ExternalInvitedOnColumn,
            ContactBindingDecision.ExternalInviteCodeHashColumn,
            ContactBindingDecision.ExternalAccessRemovedOnColumn,
            ContactBindingDecision.ExternalInvitedEmailHashColumn,
            ContactBindingDecision.ExternalInvitedTenantIdColumn,
            DataverseContactIdentityStore.FlagOnColumn,
            DataverseContactIdentityStore.FlagOidColumn,
            DataverseContactIdentityStore.FlagPlaneColumn,
            DataverseContactIdentityStore.FlagReasonColumn,
            DataverseContactIdentityStore.FlagPartiesColumn,
            SubjectStandingGrantReader.StandingGrantAttribute,
            SubjectStandingGrantReader.BaselineAttribute);

        RecordColumnSets.OrganizationAccessColumns.Should().BeEquivalentTo(
            SubjectStandingGrantReader.StandingGrantAttribute, SubjectStandingGrantReader.BaselineAttribute);

        var sets = RecordColumnSets.BffOwnedCommunicationColumns;
        sets.Keys.Should().BeEquivalentTo(DirectMessageParticipantShares.ThreadTable, DirectMessageParticipantShares.CommunicationTable);
        sets[DirectMessageParticipantShares.ThreadTable].Should().BeEquivalentTo(
            DirectMessageParticipantShares.ThreadTypeColumn, DirectMessageParticipantShares.DefaultThreadColumn);
        sets[DirectMessageParticipantShares.CommunicationTable].Should().BeEquivalentTo(
            DirectMessageParticipantShares.SentByColumn,
            DirectMessageParticipantShares.DirectRecipientColumn,
            DirectMessageParticipantShares.ThreadLookup,
            PrivateContextColumns.Matter,
            PrivateContextColumns.Project,
            PrivateContextColumns.WorkAssignment,
            EmailDocumentFilingMirror.PendingMarkerColumn);
    }

    [Fact(DisplayName = "Task 015 4b: the RefuseAppOnlyWrite sets equal the BFF constants they were built from")]
    public void AppOnlySets_EqualTheBffConstants()
    {
        RecordColumnSets.AccessPermissionColumn.Should().Be(InheritedAccessPermission.Column);
        RecordColumnSets.DocumentTable.Should().Be(ExternalDocumentNarrowing.DocumentTable);
        RecordColumnSets.NarrowingRecordTables.Should().BeEquivalentTo(ExternalDocumentNarrowing.DocumentTable, RecordThreadFiling.CommunicationTable);

        RecordColumnSets.DocumentLinkColumns.Should().BeEquivalentTo(
            ExternalDocumentNarrowing.ParentDocumentAttribute, ExternalDocumentNarrowing.RelatedCommunicationAttribute);

        RecordColumnSets.BffOwnedDocumentColumns.Should().BeEquivalentTo(
            "sprk_graphdriveid",
            Spaarke.Dataverse.DocumentPointerBinding.ItemIdColumn,
            Spaarke.Dataverse.DocumentPointerBinding.BoundItemIdColumn,
            "sprk_driveitemid",
            Sprk.Bff.Api.Services.Documents.DocumentContainerRelocator.RelocationLedgerColumn,
            Sprk.Bff.Api.Services.Documents.RelocatedVersionHistory.Column,
            "sprk_filepath",
            CrossPathLink.EmailMessageIdAttribute,
            CrossPathLink.IsEmailArchiveAttribute);

        RecordColumnSets.SecureRootColumns.Should().BeEquivalentTo(
            SecurableEntityRegistry.SecureFlagAttribute,
            InheritedAccessPermission.Column,
            AccessInheritance.Column,
            SecurableEntityRegistry.SecurityBusinessUnitAttribute,
            RecordContainerResolver.ContainerColumn);
    }

    // ── Helpers ──────────────────────────────────────────────────────────────────────────────────────────────────

    /// <summary>
    /// The set is frozen (cannot be added to at run time), case-insensitive as before the move, and holds exactly
    /// <paramref name="expected"/>, each in lower and upper case.
    /// </summary>
    private static void AssertFrozenAndExactly(IReadOnlySet<string> set, params string[] expected)
    {
        set.Should().BeAssignableTo<FrozenSet<string>>("uac-r2: never a mutable set anyone can add to at run time");
        ((FrozenSet<string>)set).Comparer.Should().BeSameAs(StringComparer.OrdinalIgnoreCase, "the BFF lists were OrdinalIgnoreCase");
        set.Should().BeEquivalentTo(expected);
        set.Count.Should().Be(expected.Length, "no duplicate or extra member");
        foreach (var column in expected)
            set.Contains(column.ToUpperInvariant()).Should().BeTrue($"{column} matches in any case");
    }
}
