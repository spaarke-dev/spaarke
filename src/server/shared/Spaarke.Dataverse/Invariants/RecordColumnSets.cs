using System.Collections.Frozen;
using System.Collections.Immutable;
using System.Collections.ObjectModel;

namespace Spaarke.Dataverse.Invariants;

/// <summary>
/// The column sets that both the BFF's single-record write path and the onboarding bulk invariants read
/// (spaarke-data-onboarding-r1 task 015 step 3b, part 1). This file is their one source. The BFF's
/// <c>RecordTableRules</c> and <c>InheritedAccessPermission</c> (<c>ParentLineage.cs</c>) point at these sets and keep
/// no copy of their own.
/// </summary>
/// <remarks>
/// <para><b>Data only.</b> Constants and immutable sets. There is no I/O and no logic. Who refuses what, and to which
/// identity, stays with the owners in the BFF: <c>RecordCreationService</c>, <c>InheritedAccessPermission.RefuseAppOnlyWrite</c>,
/// the secure predicate and every call site are where they were.</para>
/// <para><b>Owners.</b> The <c>RecordTableRules</c> sets belong to field-mapping-r1; the owner, creator, access and
/// communication sets belong to uac-r2. Any change to a set's members goes to that owner. <c>RecordColumnSetsTests</c>
/// pins each set's exact members, so an unreviewed edit fails the build.</para>
/// <para><b>Same as before the move.</b> Each set has the same members and the same comparer
/// (<see cref="StringComparer.OrdinalIgnoreCase"/>) as the BFF list it replaces. A frozen set cannot be added to at run time.
/// Where a member's name is also a BFF constant (for example <c>InheritedAccessPermission.Column</c>), a BFF test pins the
/// two equal, so neither can drift.</para>
/// <para><b>Component justification (CLAUDE.md §11).</b> Existing: the same lists, as literals and BFF constants, in
/// <c>RecordTableRules.cs</c> and <c>ParentLineage.cs</c>. Extension: <c>Spaarke.Dataverse</c> cannot reference the BFF,
/// so the onboarding job cannot read those lists where they are; moving the data (and only the data) is the extension.
/// Cost of doing nothing: the bulk checks would need a second copy of every list, and the two copies would drift.</para>
/// </remarks>
public static class RecordColumnSets
{
    // ── field-mapping-r1: RecordTableRules ──────────────────────────────────────────────────────────────────────

    /// <summary>
    /// The columns the server owns on every create, whatever the table: a caller's payload that sets one is refused, never
    /// honoured (<c>RecordTableRules.CommonServerOwnedColumns</c>). No code in <c>src/server</c> writes the
    /// createdon override column: <c>OverriddenCreatedOnWriteGuardTests</c> pins this mention as a refusal, and every other as a read.
    /// </summary>
    public static readonly FrozenSet<string> CommonServerOwnedColumns = Of(
        "ownerid", "owninguser", "owningteam", "owningbusinessunit",
        "createdby", "createdon", "createdonbehalfby",
        "modifiedby", "modifiedon", "modifiedonbehalfby",
        "overriddencreatedon", "importsequencenumber");

    /// <summary>
    /// The columns a caller may never name on a secure root (matter, project, work assignment): its SPE container, the secure
    /// business unit it is isolated in, its Access Permission, and its Don't Monitor flag (<see cref="MonitoringFlagColumn"/>)
    /// (<c>RecordTableRules</c> <c>TableServerOwnedColumns</c>).
    /// </summary>
    public static readonly FrozenSet<string> RootServerOwnedColumns = Of(
        "sprk_containerid", "sprk_securitybu", "sprk_accesspermission", MonitoringFlagColumn);

    /// <summary>
    /// A record's Don't Monitor flag (data-onboarding task 041), on ten tables: matter, project, communication, event, to-do, work
    /// assignment, invoice, service request, budget and budget revision. It is refused in a create's payload and as a field-mapping
    /// target (<c>RecordTableRule.TableServerOwnedColumns</c>), and in every generic update, as the application or as the person
    /// (<c>RecordTableRule.WriterOnlyColumns</c>). A refusal list only: a column on it need not exist in the environment, so
    /// nothing may read or select a column because it is on one of these lists. Signal evaluation reads it by its own list
    /// (<c>SignalGuardTerms</c>), after proving that it can.
    /// <c>scripts/dataverse/Setup-OnboardingLandingSchema.ps1 -IncludeDontMonitorFlag</c> creates and field-secures it.
    /// </summary>
    public const string MonitoringFlagColumn = "sprk_dontmonitor";

    /// <summary>
    /// The Don't Monitor flag (<see cref="MonitoringFlagColumn"/>) as a set: the list entry of a table that has no other column on that
    /// list. Declared before <see cref="R1TableColumnPolicies"/>, which reads it: static initialisers run in textual order.
    /// </summary>
    public static readonly FrozenSet<string> MonitoringFlagOnly = Of(MonitoringFlagColumn);

    /// <summary>
    /// A document's access record (<c>AccessInheritance.Column</c>): the BFF writes it, never a caller or a mapping rule
    /// (the document's <c>TableServerOwnedColumns</c>).
    /// </summary>
    public const string DocumentAccessRecordColumn = "sprk_accessinheritance";

    /// <summary>The matter's platform autonumber column (<c>MAT-{SEQNUM:6}</c>).</summary>
    public const string MatterNumberColumn = "sprk_matternumber";

    /// <summary>The project's platform autonumber column (<c>PRJ-{SEQNUM:6}</c>).</summary>
    public const string ProjectNumberColumn = "sprk_projectnumber";

    /// <summary>The event's platform autonumber column (<c>EVT-{SEQNUM:6}</c>).</summary>
    public const string EventNumberColumn = "sprk_eventnumber";

    /// <summary>The event's origin choice, which a field-mapping rule never writes (rules-engine-r1). The BFF's
    /// <c>EngineEventColumns.Source</c> is this constant.</summary>
    public const string EventSourceColumn = "sprk_source";

    /// <summary>
    /// A communication's access record (#4311; <c>AccessInheritance.Column</c>): the BFF binds it into the create itself, so a
    /// caller's payload never names it (the communication's <c>TableServerOwnedColumns</c>) and no update writes it (its
    /// <c>WriterOnlyColumns</c>). <c>RecordTableRules</c> is repointed to read it: the communication rule's
    /// <c>TableServerOwnedColumns</c> and <c>WriterOnlyColumns</c> name this constant. <c>AccessInheritance.Column</c> stays
    /// uac-r2's own constant, and a BFF test pins the two equal (data-onboarding task 015 step 4a).
    /// </summary>
    public const string CommunicationAccessRecordColumn = DocumentAccessRecordColumn;

    // ── rules-engine-r1: EngineEventColumns ─────────────────────────────────────────────────────────────────────

    /// <summary>
    /// The engine's stamps on an event, which only the engine route writes (the event's <c>WriterOnlyColumns</c>, spaarke-rules-engine-r1
    /// task 305, FR-14). Equal to the BFF's <c>EngineEventColumns.WriterOnly</c>, which stays rules-engine-r1's and is not
    /// repointed here; a BFF test pins the two equal (data-onboarding task 015 step 4a).
    /// </summary>
    public static readonly FrozenSet<string> EventWriterOnlyColumns = Of(
        "sprk_rulekey", "sprk_ruleversion", "sprk_releaseid", "sprk_contenthash", "sprk_engineversion", "sprk_calendarversion",
        "sprk_sourceaction", "sprk_runid", "sprk_fieldprovenance", "sprk_officetimezone",
        "sprk_engineright", "sprk_engineseal",
        "sprk_blockid", "sprk_memberkey", "sprk_closuregroup", "sprk_familystatus",
        "sprk_intentkey", "sprk_candidateid", "sprk_sourcedocument", "sprk_confirmationstate",
        "sprk_completionoutcome", "sprk_intakechannel", "sprk_confidenceband", "sprk_candidatepayload", "sprk_candidatefinished");


    // ── uac-r2: InheritedAccessPermission (ParentLineage.cs) ────────────────────────────────────────────────────

    /// <summary>
    /// The id half of the ADR-024 regarding pair. Equal to the BFF's <c>SecureRootInheritance.PairIdColumn</c>, which stays
    /// uac-r2's and is not repointed here; a BFF test pins the two equal.
    /// </summary>
    public const string RegardingPairIdColumn = "sprk_regardingrecordid";

    /// <summary>
    /// The type half of the ADR-024 regarding pair. Equal to the BFF's <c>SecureRootInheritance.PairTypeColumn</c>; a BFF
    /// test pins the two equal.
    /// </summary>
    public const string RegardingPairTypeColumn = "sprk_regardingrecordtype";

    /// <summary>
    /// A row's owner, in every column Dataverse names it by (<c>InheritedAccessPermission.OwnerColumns</c>, #2247). Only the
    /// BFF's typed writers write it.
    /// </summary>
    public static readonly FrozenSet<string> OwnerColumns = Of(
        "ownerid", "owninguser", "owningteam", "owningbusinessunit");

    /// <summary>
    /// A row's creator (<c>InheritedAccessPermission.CreatorColumns</c>, #2247): the creator person, the creator contact and
    /// a service request's requester. Only the create paths' typed stamps write them.
    /// </summary>
    public static readonly FrozenSet<string> CreatorColumns = Of(
        RecordCreatorPersonColumn.LogicalName, "sprk_createdbycontact", "sprk_requestedby");

    /// <summary>
    /// A contact's access columns (<c>InheritedAccessPermission.AccessColumns["contact"]</c>): its external identity binding,
    /// the identity-collision flag, and its standing grant and baseline. Only the BFF's typed writers write them.
    /// </summary>
    public static readonly FrozenSet<string> ContactAccessColumns = Of(
        "sprk_externalobjectid",
        "sprk_externalobjectidkey",
        "sprk_identityplane",
        "sprk_externaltenantid",
        "sprk_externalinvitedon",
        "sprk_externalinvitecodehash",
        "sprk_externalaccessremovedon",
        "sprk_externalinvitedemailhash",
        "sprk_externalinvitedtenantid",
        "sprk_identitycollisionon",
        "sprk_identitycollisionoid",
        "sprk_identitycollisionplane",
        "sprk_identitycollisionreason",
        "sprk_identitycollisionparties",
        "sprk_standinggrant",
        "sprk_accesspermissiongrant");

    /// <summary>
    /// A user's access columns (<c>InheritedAccessPermission.AccessColumns["systemuser"]</c>, #4409): its home and directory
    /// identity, its external flag, its linked contact, and the columns that decide its business unit, eligibility and hierarchy.
    /// Read by the field-mapping access-model source list too. <c>SharedSetCopyPinTests</c> pins it equal to the BFF's own column
    /// constants.
    /// </summary>
    public static readonly FrozenSet<string> SystemUserAccessColumns = Of([
        "sprk_hometenantid",
        "sprk_homeobjectid",
        "sprk_hometenantidkey",
        "sprk_homeobjectidkey",
        "sprk_primarycontact",
        "sprk_isexternal",
        "businessunitid",
        "azureactivedirectoryobjectid",
        "domainname",
        "isdisabled",
        "accessmode",
        "applicationid",
        "internalemailaddress",
        "parentsystemuserid",
        "positionid"]);

    /// <summary>
    /// An organization's access columns (<c>InheritedAccessPermission.AccessColumns["sprk_organization"]</c>): its standing
    /// grant and baseline.
    /// </summary>
    public static readonly FrozenSet<string> OrganizationAccessColumns = Of(
        "sprk_standinggrant", "sprk_accesspermissiongrant");

    /// <summary>
    /// The columns of a communication and of its thread that only the BFF's own typed writers write, per table
    /// (<c>InheritedAccessPermission.BffOwnedCommunicationColumns</c>, fm task 054b). Tables match in any case.
    /// <c>scripts/Set-ThreadFlagFieldSecurity.ps1</c> field-secures exactly these columns.
    /// </summary>
    public static readonly IReadOnlyDictionary<string, IReadOnlySet<string>> BffOwnedCommunicationColumns =
        new Dictionary<string, IReadOnlySet<string>>(StringComparer.OrdinalIgnoreCase)
        {
            ["sprk_communicationthread"] = Of("sprk_threadtype", "sprk_isdefaultthread"),
            ["sprk_communication"] = Of(
                "sprk_sentby",
                "sprk_directrecipient",
                "sprk_communicationthread",
                "sprk_privatecontextmatter",
                "sprk_privatecontextproject",
                "sprk_privatecontextworkassignment",
                "sprk_documentfilingpending"),
        }.ToFrozenDictionary(StringComparer.OrdinalIgnoreCase);

    // ── uac-r2: InheritedAccessPermission.RefuseAppOnlyWrite's column arms (data-onboarding task 015 slice 4b) ──────

    /// <summary>
    /// A record's Access Permission (<c>InheritedAccessPermission.Column</c>, which is this constant). On a document or a
    /// communication it is refused to the app-only generic writers with the narrowing record (<see cref="AppOnlyColumnRule"/>).
    /// </summary>
    public const string AccessPermissionColumn = "sprk_accesspermission";

    /// <summary>
    /// The invoice-submission marker on an .eml document (<c>InheritedAccessPermission.SubmissionMarkerColumn</c>, which is this
    /// constant; ebilling-r1 task 088). Only the invoice submission writes it, with the narrowing.
    /// </summary>
    public const string SubmissionMarkerColumn = "sprk_restrictedbysubmission";

    /// <summary>
    /// The document table, the one table the D7 link, BFF-owned document and submission-marker arms of
    /// <see cref="AppOnlyColumnRule"/> apply to. Equal to the BFF's <c>ExternalDocumentNarrowing.DocumentTable</c>; a BFF test pins
    /// the two equal.
    /// </summary>
    public const string DocumentTable = "sprk_document";

    /// <summary>
    /// The tables whose rows record their own narrowing in <see cref="DocumentAccessRecordColumn"/>
    /// (<c>InheritedAccessPermission.RecordTables</c>, task 189 and #4311): document and communication.
    /// </summary>
    public static readonly FrozenSet<string> NarrowingRecordTables = Of(DocumentTable, "sprk_communication");

    /// <summary>
    /// A document's D7 link columns (<c>InheritedAccessPermission.DocumentLinkColumns</c>, task 188 round 4e): its parent
    /// document and the communication it comes from. Equal to the BFF's <c>ExternalDocumentNarrowing</c> attributes; a BFF test
    /// pins them equal.
    /// </summary>
    public static readonly FrozenSet<string> DocumentLinkColumns = Of("sprk_parentdocument", "sprk_relatedcommunication");

    /// <summary>
    /// A document's BFF-owned columns (<c>InheritedAccessPermission.BffOwnedDocumentColumns</c>, #2240): its file pointer, binding
    /// and legacy item id, relocation record, file path and email-archive key. Only the BFF's typed writers write them.
    /// </summary>
    public static readonly FrozenSet<string> BffOwnedDocumentColumns = Of(
        "sprk_graphdriveid",
        "sprk_graphitemid",
        "sprk_graphitemidbound",
        "sprk_driveitemid",
        "sprk_relocationpending",
        "sprk_relocatedversions",
        "sprk_filepath",
        "sprk_emailmessageid",
        "sprk_isemailarchive");

    /// <summary>A secure root's secure flag. The BFF's <c>AccessFollowsParent.SecureFlagColumn</c> is this constant.</summary>
    public const string SecureFlagColumn = "sprk_issecure";

    /// <summary>
    /// A secure root's secure flag, access columns and SharePoint Embedded container (the value set of
    /// <c>InheritedAccessPermission.SecureRootColumns</c>, #2251): <c>RecordTableRules.SecureRootAccessColumns</c> plus
    /// <c>RecordContainerResolver.ContainerColumn</c>. Only the BFF's typed writers write them.
    /// </summary>
    public static readonly FrozenSet<string> SecureRootColumns = Of(
        SecureFlagColumn, AccessPermissionColumn, DocumentAccessRecordColumn, "sprk_securitybu", "sprk_containerid");

    // ── data-onboarding task 015 step 4a: contract row 1 per R1 table ───────────────────────────────────────────

    /// <summary>
    /// The server-owned column policy of each onboarding R1 table (contract row 1; <see cref="ServerOwnedColumnRule"/>), keyed by
    /// table in any case. Built from the sets and constants above, which <c>RecordTableRules</c> reads too, so neither holds a
    /// second literal. A BFF test pins each table's <c>RecordTableRule</c> equal to its policy. Six tables:
    /// <c>sprk_organization</c> is not here, because it has no <c>RecordTableRule</c> yet (field-mapping-r1 Q-F5); the registry
    /// therefore leaves it <see cref="RecordTableAdmission.Unregistered"/> until that rule lands and a policy is pinned to it.
    /// </summary>
    public static readonly FrozenDictionary<string, TableColumnPolicy> R1TableColumnPolicies =
        new Dictionary<string, TableColumnPolicy>(StringComparer.OrdinalIgnoreCase)
        {
            ["contact"] = TableColumnPolicy.None,
            ["sprk_matter"] = new(RootServerOwnedColumns, MatterNumberColumn, MonitoringFlagOnly),
            ["sprk_project"] = new(RootServerOwnedColumns, ProjectNumberColumn, MonitoringFlagOnly),
            ["sprk_event"] = new(MonitoringFlagOnly, EventNumberColumn, Of([.. EventWriterOnlyColumns, MonitoringFlagColumn])),
            ["sprk_communication"] = new(
                Of(CommunicationAccessRecordColumn, MonitoringFlagColumn), null, Of(CommunicationAccessRecordColumn, MonitoringFlagColumn)),
            ["sprk_document"] = new(Of(DocumentAccessRecordColumn), null, FrozenSet<string>.Empty),
        }.ToFrozenDictionary(StringComparer.OrdinalIgnoreCase);

    // ── data-onboarding task 015 slice 4b commit 4: contract row 2's per-table inputs for the R1 tables ───────────────

    /// <summary>
    /// A communication's access column (<c>InheritedAccessPermission.AccessColumns["sprk_communication"]</c>, uac-r2): its
    /// internal-only flag (<c>CommunicationInternalOnlyFloor.InternalOnlyField</c>), which decides whether the external plane may
    /// see it. Only the BFF's typed writers write it. The BFF keeps its own entry; <c>AccessColumnsCheckTests</c> pins the two
    /// equal (the conversion of the BFF entry to this set is follow-up #4408's).
    /// </summary>
    public static readonly FrozenSet<string> CommunicationAccessColumns = Of("sprk_isinternalonly");

    // ── the message columns of a communication ─────────────────────────────────────────────────────────────────

    /// <summary>The table that holds a message (<see cref="MessageColumns"/>).</summary>
    public const string MessageTable = "sprk_communication";

    /// <summary>
    /// The message columns of <see cref="MessageTable"/>: who sent the message to whom, its content, its times, its identifiers,
    /// its attachments and its state. Only the services that own message rows write them (the send, the capture and the draft);
    /// every general record writer refuses a write that names one (<c>RecordTableRules.RefuseMessageColumns</c>, in any key form
    /// and on every row), and create-time field mapping leaves them alone.
    /// </summary>
    /// <remarks>
    /// <para><b>Left out, with the reason:</b> <c>sprk_name</c> is a label of the record, and <c>sprk_privilegeclassification</c>
    /// is an assessment about the message; neither is the message. <c>sprk_sentby</c>, <c>sprk_directrecipient</c> and
    /// <c>sprk_communicationthread</c> are in <see cref="BffOwnedCommunicationColumns"/>, which every general writer refuses
    /// too.</para>
    /// <para><b>The onboarding load of history</b> writes these columns from a file, through its own writer
    /// (<c>BulkRecordWriter</c>). Its field mapping from the filing parent fills none of them
    /// (<see cref="FieldMappingFromFilingParentJudgment"/>).</para>
    /// <para><b>Component justification (CLAUDE.md §11).</b> Existing: <see cref="BffOwnedCommunicationColumns"/> and the
    /// communication rule's <c>WriterOnlyColumns</c>. Extension: a script field-secures exactly the first, and the create path
    /// that the draft writers use and the rule selection both read the second, so neither can hold these columns. Cost of doing
    /// nothing: the general writers and the create-time mapping would each need a list of their own.</para>
    /// <para><b>Enforced by:</b> ArchTest <c>MessageColumnsGuardTests</c> (the columns of
    /// <c>docs/data-model/sprk_communication.md</c>, and the writers that ask).</para>
    /// </remarks>
    public static readonly FrozenSet<string> MessageColumns = Of(
        "sprk_from", "sprk_to", "sprk_cc", "sprk_bcc",
        "sprk_subject", "sprk_body", "sprk_bodyformat",
        "sprk_sentat", "sprk_receiveddate", "overriddencreatedon",
        "sprk_direction", "sprk_communicationtype",
        "sprk_graphmessageid", "sprk_internetmessageid", "sprk_inreplyto", "sprk_acsmessageid", "sprk_acsthreadid", "sprk_correlationid",
        "sprk_hasattachments", "sprk_attachmentcount",
        "sprk_deliveredmailboxes", "sprk_savedbyusers",
        "sprk_errormessage", "sprk_retrycount",
        "sprk_isprivate", "sprk_isinternalonly",
        "statuscode", "statecode");

    /// <summary>
    /// The R1 tables that are secure roots (the BFF's <c>InheritedAccessPermission.SecureRootColumns</c> keys, which are the
    /// <c>RecordTableKind.Root</c> tables, restricted to <see cref="R1TableColumnPolicies"/>): matter and project. Contract row 2
    /// (<see cref="AccessColumnsCheck"/>) refuses their <see cref="SecureRootColumns"/>. <c>AccessColumnsCheckTests</c> pins it.
    /// </summary>
    public static readonly FrozenSet<string> R1SecureRootTables = Of("sprk_matter", "sprk_project");

    /// <summary>
    /// The access-column set of each R1 table (the BFF's <c>InheritedAccessPermission.AccessColumns[table]</c>, or the empty set
    /// when it has none), keyed by table in any case: contact's <see cref="ContactAccessColumns"/>, the communication's
    /// <see cref="CommunicationAccessColumns"/>, none on the others. <c>sprk_organization</c> is not here (no R1 policy, Q-F5).
    /// <c>AccessColumnsCheckTests</c> pins each entry equal to the BFF's.
    /// </summary>
    public static readonly FrozenDictionary<string, FrozenSet<string>> R1TableAccessColumns =
        new Dictionary<string, FrozenSet<string>>(StringComparer.OrdinalIgnoreCase)
        {
            ["contact"] = ContactAccessColumns,
            ["sprk_matter"] = FrozenSet<string>.Empty,
            ["sprk_project"] = FrozenSet<string>.Empty,
            ["sprk_event"] = FrozenSet<string>.Empty,
            ["sprk_communication"] = CommunicationAccessColumns,
            ["sprk_document"] = FrozenSet<string>.Empty,
        }.ToFrozenDictionary(StringComparer.OrdinalIgnoreCase);

    // ── data-onboarding task 015 slice 4c: contract rows 9 (search index) and 10 (record number) ────────────────────

    /// <summary>
    /// A search-indexed record's index lookup (to <c>sprk_aisearchindex</c>). The BFF's <c>SearchIndexNameResolver.LookupColumn</c>
    /// is this constant; a BFF test pins the two equal.
    /// </summary>
    public const string SearchIndexLookupColumn = "sprk_ai_search_index";

    /// <summary>
    /// A search-indexed record's deprecated index-name text column. The BFF's <c>SearchIndexNameResolver.LegacyTextColumn</c> is
    /// this constant; a BFF test pins the two equal.
    /// </summary>
    public const string SearchIndexLegacyTextColumn = "sprk_searchindexname";

    /// <summary>
    /// The search-index columns of a search-indexed table (FR-38, contract row 9): the index lookup and the legacy index-name text
    /// column. Only the indexing pipeline writes them. The BFF's single path drops a client or mapped value for either
    /// (<c>RecordTableRules.SearchIndexColumnOf</c> reads this set; <c>client_search_index_dropped</c>); the bulk path refuses it
    /// (<see cref="SearchIndexColumnsCheck"/>).
    /// </summary>
    public static readonly FrozenSet<string> SearchIndexColumns = Of(SearchIndexLookupColumn, SearchIndexLegacyTextColumn);

    /// <summary>
    /// The R1 tables whose search index is the server's (the BFF's <c>RecordTableRule.SearchIndexed</c> tables, restricted to
    /// <see cref="R1TableColumnPolicies"/>): matter, project, event and document. Contract row 9 (<see cref="SearchIndexColumnsCheck"/>)
    /// is registered for exactly these. <c>SearchIndexColumnsCheckTests</c> pins it against <c>RecordTableRules</c>.
    /// </summary>
    public static readonly FrozenSet<string> R1SearchIndexedTables = Of("sprk_matter", "sprk_project", "sprk_event", DocumentTable);

    /// <summary>
    /// The digit count of the platform autonumber on every R1 number table (<c>{SEQNUM:6}</c>).
    /// </summary>
    public const int PlatformNumberDigits = 6;

    /// <summary>
    /// The platform autonumber prefix of each R1 number table, keyed by table in any case: the table's
    /// <c>AutoNumberFormat</c> is the prefix followed by <c>{SEQNUM:</c><see cref="PlatformNumberDigits"/><c>}</c>. The one C# copy;
    /// <c>RecordNumberCheckTests</c> pins each against the SpaarkeMaster solution's <c>Entity.xml</c> (what deploys), on the
    /// table's <see cref="TableColumnPolicy.AutonumberColumn"/>. Contract row 10 (<see cref="RecordNumberCheck"/>) refuses a value
    /// in that shape, so a kept legacy number can never collide with a later sequence value (Q-F3).
    /// </summary>
    public static readonly FrozenDictionary<string, string> R1RecordNumberPrefixes =
        new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["sprk_matter"] = "MAT-",
            ["sprk_project"] = "PRJ-",
            ["sprk_event"] = "EVT-",
        }.ToFrozenDictionary(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// The R1 number tables with no alternate key on their number column, so nothing in Dataverse stops a second record taking a
    /// number: the event. Contract row 10 asks the <see cref="RecordNumberCheck.RecordNumberTaken"/> fact for these only; matter
    /// and project rely on their alternate keys (<c>sprk_MatterNumber</c>, <c>sprk_ProjectNumber</c>). <c>RecordNumberCheckTests</c>
    /// pins it against the SpaarkeMaster solution's <c>EntityKeys</c>.
    /// </summary>
    public static readonly FrozenSet<string> R1RecordNumberTablesWithoutKey = Of("sprk_event");

    // ── data-onboarding task 015 slice 4d-1: contract rows NEW-7 (type-only pair) and NEW-8 (regarding record URL) ──

    /// <summary>
    /// The regarding record URL, the ADR-024 pair's link column. Equal to the BFF's <c>RegardingPairWrite.RecordUrlColumn</c>; a BFF
    /// test pins the two equal.
    /// </summary>
    public const string RegardingRecordUrlColumn = "sprk_regardingrecordurl";

    /// <summary>
    /// The R1 tables that hold the whole ADR-024 regarding pair (the BFF's <c>OwnedChildWrite.RegardingPairTables</c>, restricted to
    /// <see cref="R1TableColumnPolicies"/>): event, communication and project. Not the matter, whose regarding type stands alone.
    /// Contract row NEW-7 (<see cref="TypeOnlyRegardingPairCheck"/>) is registered for exactly these.
    /// <c>TypeOnlyRegardingPairCheckTests</c> pins it.
    /// </summary>
    public static readonly FrozenSet<string> R1RegardingPairTables = Of("sprk_event", "sprk_communication", "sprk_project");

    /// <summary>
    /// The R1 tables whose regarding record URL must name the pair's record (those the BFF's
    /// <c>OwnedChildWrite.RegardingRecordUrlRuleApplies</c> answers for, restricted to <see cref="R1TableColumnPolicies"/>): event,
    /// communication and project. Contract row NEW-8 (<see cref="RegardingRecordUrlCheck"/>) is registered for exactly these. The
    /// same members as <see cref="R1RegardingPairTables"/> today, but the BFF's two sets differ (the invoice family, the thread),
    /// so each has its own pin; <c>RegardingRecordUrlCheckTests</c> holds this one.
    /// </summary>
    public static readonly FrozenSet<string> R1RegardingRecordUrlTables = Of("sprk_event", "sprk_communication", "sprk_project");

    // ── data-onboarding task 015 slice 4d-2: contract row 4 (I-1, the core ancestor stamp) and the private message ────

    /// <summary>
    /// The core ancestor columns (<c>CoreAncestorTaxonomy.CoreAncestorLookups</c>) that <c>sprk_event</c> holds: all four. Source:
    /// <c>src/dataverse/solutions/SpaarkeMaster/Entities/sprk_Event/Entity.xml</c>, and
    /// <c>docs/data-model/sprk_event-related-tables.md</c>. <c>RecordColumnSetsTests</c> pins it against the solution file.
    /// </summary>
    public static readonly FrozenSet<string> EventCoreAncestorColumns = Of(
        "sprk_regardingproject", "sprk_regardingmatter", "sprk_regardingworkassignment", "sprk_regardingservicerequest");

    /// <summary>
    /// The core ancestor columns that <c>sprk_communication</c> holds: all four. Source:
    /// <c>src/dataverse/solutions/SpaarkeMaster/Entities/sprk_Communication/Entity.xml</c>, and
    /// <c>docs/data-model/sprk_communication.md</c>. <c>RecordColumnSetsTests</c> pins it against the solution file.
    /// </summary>
    public static readonly FrozenSet<string> CommunicationCoreAncestorColumns = Of(
        "sprk_regardingproject", "sprk_regardingmatter", "sprk_regardingworkassignment", "sprk_regardingservicerequest");

    /// <summary>
    /// The R1 tables the core ancestor stamp is judged on (contract row 4: <see cref="CoreAncestorStampCheck"/> and
    /// <see cref="CoreAncestorStampDerivation"/>), each with the core columns it holds, keyed by table in any case. A core column a
    /// table lacks makes a stamp unstampable, which is refused.
    /// </summary>
    public static readonly FrozenDictionary<string, FrozenSet<string>> R1CoreAncestorColumns =
        new Dictionary<string, FrozenSet<string>>(StringComparer.OrdinalIgnoreCase)
        {
            ["sprk_event"] = EventCoreAncestorColumns,
            ["sprk_communication"] = CommunicationCoreAncestorColumns,
        }.ToFrozenDictionary(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// The regarding lookups of each stamped table that a load does not take, keyed by table in any case: the IP right and IP
    /// family lookups. Spaarke's own writers file under both (<see cref="RecordFilingLookups"/>, <see cref="CoreAncestorTaxonomy"/>);
    /// what a loaded row under one gets is a decision still to be made, and until then a row that holds one is refused
    /// (<c>invariant.I-1.regarding_table_unsupported</c>), never read as filed under nothing. <c>RecordColumnSetsTests</c> pins that
    /// every regarding lookup of each table's <c>Entity.xml</c> is a stamp source, a core column, a party column, the pair's type
    /// or a member of this set.
    /// </summary>
    public static readonly FrozenDictionary<string, FrozenSet<string>> R1UnsupportedRegardingLookups =
        new Dictionary<string, FrozenSet<string>>(StringComparer.OrdinalIgnoreCase)
        {
            ["sprk_event"] = Of("sprk_regardingipright", "sprk_regardingipfamily"),
            ["sprk_communication"] = Of("sprk_regardingipright", "sprk_regardingipfamily"),
        }.ToFrozenDictionary(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// The columns that file a <c>sprk_communication</c> under a record, which a private message never holds
    /// (<see cref="PrivateMessageNeverFiledCheck"/>): every typed regarding lookup, parties included, the regarding pair, and the
    /// pair's display columns. Not the thread lookup. Equal to the BFF's <c>DirectMessageOwnerStep.PrivateFilingColumns</c> and
    /// <c>PrivateDisplayColumns</c> together, which the BFF derives from its own registries; a test pins the two equal.
    /// </summary>
    public static readonly FrozenSet<string> CommunicationFilingColumns = Of(
        "sprk_regardingmatter", "sprk_regardingproject", "sprk_regardingworkassignment", "sprk_regardingservicerequest",
        "sprk_regardinganalysis", "sprk_regardingbudget", "sprk_regardingevent", "sprk_regardinginvoice",
        "sprk_regardingreportcard", "sprk_regardingipright", "sprk_regardingipfamily",
        "sprk_regardingperson", "sprk_regardingorganization", "sprk_regardingaccount",
        RegardingPairIdColumn, RegardingPairTypeColumn,
        "sprk_regardingrecordname", "sprk_regardingrecordnumber", RegardingRecordUrlColumn);

    // ── field-mapping-r1: display copies ────────────────────────────────────────────────────────────────────────

    /// <summary>
    /// The display copies of each table that has some, keyed by table in any case: columns that carry a value copied from the core
    /// record at create, as display text that confers no access. Only the create maps them. The BFF's
    /// <c>MembershipOptionsDefaults.DisplayCopyColumns</c>, which states the rule, is this map (task 032b-1).
    /// </summary>
    public static readonly IReadOnlyDictionary<string, IReadOnlySet<string>> DisplayCopyColumns =
        new Dictionary<string, IReadOnlySet<string>>(StringComparer.OrdinalIgnoreCase)
        {
            ["sprk_invoice"] = Of(
                "sprk_assignedtoattorney1", "sprk_assignedtoattorney2", "sprk_assignedtoparalegal1", "sprk_assignedtoparalegal2"),
        }.ToFrozenDictionary(StringComparer.OrdinalIgnoreCase);

    // ── uac-r2: the columns that give access ────────────────────────────────────────────────────────────────────

    private const string ContactIdentity = "Contact";

    private const string OrganizationIdentity = "Organization";

    /// <summary>
    /// The access-conferring columns of each table that has some, keyed by table in any case: a contact or organization named in one
    /// gets access to the row (ADR-034 Amendment A1, spec FR-24, unified-access-control-r2 task 041). It is the data of the BFF's
    /// <c>MembershipOptionsDefaults.CanonicalAccessConferringRegistry</c>, which is built from it, and what
    /// <see cref="FieldMapping.FilingParentMapping.PlanFill"/> holds its callers to. The order is part of it: a test pins tables,
    /// columns and identity types as they are written here. Cannot be changed at run time.
    /// </summary>
    /// <remarks>
    /// <para><b>Origin.</b> It reproduces the conferring set of the naming convention it replaced (<c>ConventionPrefix="sprk_assigned"</c>,
    /// contact lookups only) exactly, PLUS the organization lookups <c>sprk_assignedlawfirm1/2</c> per ADR-034 M4. It was enumerated
    /// against LIVE Dataverse metadata, not inherited from a document, over the core and child records of the access model: project,
    /// matter, work assignment, service request; invoice, communication, document, event, to-do, analysis.</para>
    /// <para><b>No entry for <c>sprk_servicerequest</c>, <c>sprk_document</c> and <c>sprk_communication</c>.</b> They had no
    /// <c>sprk_assigned*</c> lookup when it was enumerated, so they conferred nothing and still do. That reproduces what was, and is no
    /// judgment that it is right: <c>sprk_servicerequest</c> has plausible candidates (<c>sprk_requestedby</c>,
    /// <c>sprk_regardingcontact</c>). They are left out on purpose, because the change to a registry had to show no change of behavior,
    /// and are flagged for the owner in
    /// <c>projects/unified-access-control-r2/notes/task-041-access-conferring-registry-seed.md</c>.</para>
    /// <para><b>No <c>sprk_invoice</c> entry</b> (field-mapping-server-write-path-r1 task 032b-1; UAC-r2 U3 (c), owner-approved
    /// 2026-11-08): its attorney and paralegal columns are display copies of the core record's (<see cref="DisplayCopyColumns"/>) and
    /// confer no access; no membership caller resolved invoice access from them. <c>InvoiceDisplayCopyRegistryGuardTests</c> fails on a
    /// re-added entry.</para>
    /// <para><b><c>sprk_workassignment.sprk_assignedlawfirmattorney1</c></b> has no numbered "2" sibling. That is how the live column is
    /// named, not a transcription error; it is a contact lookup like the others.</para>
    /// <para><b>The canonical list only.</b> An environment can add columns in the BFF's <c>Membership</c> options; they are not
    /// here.</para>
    /// </remarks>
    public static readonly IReadOnlyDictionary<string, ImmutableArray<(string Column, string IdentityType)>> AccessConferringColumns =
        new ReadOnlyDictionary<string, ImmutableArray<(string Column, string IdentityType)>>(
            new Dictionary<string, ImmutableArray<(string Column, string IdentityType)>>(StringComparer.OrdinalIgnoreCase)
            {
                ["sprk_matter"] =
                [
                    ("sprk_assignedattorney1", ContactIdentity), ("sprk_assignedattorney2", ContactIdentity),
                    ("sprk_assignedparalegal1", ContactIdentity), ("sprk_assignedparalegal2", ContactIdentity),
                    ("sprk_assignedtoexternal", ContactIdentity), ("sprk_assignedtointernal", ContactIdentity),
                    ("sprk_assignedlawfirm1", OrganizationIdentity), ("sprk_assignedlawfirm2", OrganizationIdentity),
                ],
                ["sprk_project"] =
                [
                    ("sprk_assignedattorney1", ContactIdentity), ("sprk_assignedattorney2", ContactIdentity),
                    ("sprk_assignedparalegal1", ContactIdentity), ("sprk_assignedparalegal2", ContactIdentity),
                    ("sprk_assignedtoexternal", ContactIdentity), ("sprk_assignedtointernal", ContactIdentity),
                    ("sprk_assignedlawfirm1", OrganizationIdentity), ("sprk_assignedlawfirm2", OrganizationIdentity),
                ],
                ["sprk_workassignment"] =
                [
                    ("sprk_assignedattorney1", ContactIdentity), ("sprk_assignedattorney2", ContactIdentity),
                    ("sprk_assignedlawfirmattorney1", ContactIdentity), ("sprk_assignedparalegal1", ContactIdentity),
                    ("sprk_assignedparalegal2", ContactIdentity), ("sprk_assignedto", ContactIdentity),
                    ("sprk_assignedtoexternal", ContactIdentity), ("sprk_assignedtointernal", ContactIdentity),
                    ("sprk_assignedlawfirm1", OrganizationIdentity), ("sprk_assignedlawfirm2", OrganizationIdentity),
                ],
                ["sprk_event"] =
                [
                    ("sprk_assignedattorney1", ContactIdentity), ("sprk_assignedattorney2", ContactIdentity),
                    ("sprk_assignedparalegal1", ContactIdentity), ("sprk_assignedparalegal2", ContactIdentity),
                    ("sprk_assignedto", ContactIdentity), ("sprk_assignedto1", ContactIdentity),
                    ("sprk_assignedto2", ContactIdentity), ("sprk_assignedtoexternal", ContactIdentity),
                    ("sprk_assignedtointernal", ContactIdentity), ("sprk_assignedlawfirm1", OrganizationIdentity),
                    ("sprk_assignedlawfirm2", OrganizationIdentity),
                ],
                ["sprk_todo"] =
                [
                    ("sprk_assignedto", ContactIdentity),
                ],
                ["sprk_analysis"] =
                [
                    ("sprk_assignedattorney1", ContactIdentity), ("sprk_assignedattorney2", ContactIdentity),
                    ("sprk_assignedparalegal1", ContactIdentity), ("sprk_assignedparalegal2", ContactIdentity),
                ],
            });

    // ── uac-r2 pass 2 condition (a): the columns no derivation may propose ─────────────────────────────────────

    /// <summary>
    /// Every column no bulk-path derivation may propose, whatever it declares (uac-r2 pass 2 condition a;
    /// <c>IRowDerivation.DerivesServerOwnedColumns</c>): <see cref="RecordInvariantRegistry"/> refuses a derived key in this set,
    /// matched in any case on the normalised key, with <see cref="RecordInvariantRegistry.DerivedHardColumnCode"/>. A REFUSAL
    /// set, like the sets it is built from: <see cref="CommonServerOwnedColumns"/> (the platform's owner, audit and import
    /// columns, so the createdon override column keeps its one mention in <c>src/server</c>), the secure business unit, the state
    /// column, and every engine stamp (<see cref="EventWriterOnlyColumns"/>). Built in this class's static initializer, so the
    /// refusal-only guard on <see cref="EventWriterOnlyColumns"/> sees one reviewed read. Internal (uac-r2 pass 3): its one
    /// production reader is <c>RecordInvariantRegistry.DerivedKeyRefusal</c>, which an ArchTest IL pin holds exactly; tests reach
    /// it through <c>InternalsVisibleTo</c>.
    /// </summary>
    internal static readonly FrozenSet<string> NeverDerivedColumns = Of([.. CommonServerOwnedColumns, "sprk_securitybu", "statecode", .. EventWriterOnlyColumns]);

    private static FrozenSet<string> Of(params string[] columns) =>
        columns.ToFrozenSet(StringComparer.OrdinalIgnoreCase);
}
