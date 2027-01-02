using System.Text.Json;
using System.Xml.Linq;
using Sprk.Bff.Api.Services.RecordCreation;
using Xunit;

namespace Spaarke.ArchTests;

/// <summary>
/// field-mapping-server-write-path-r1 task 046 (owner decision 1, 2026-11-04: "ensure our security roles are correctly set up and
/// aligned with the required permissions &lt;&gt; functionality"): every product feature's required privileges are held by the roles
/// meant for that feature. <see cref="Requirements"/> is the ONE declared feature permission table; the "Feature permission matrix"
/// section of <c>docs/architecture/DATAVERSE-WRITE-PATH-ARCHITECTURE.md</c> cites it, so the two stay one list.
/// </summary>
/// <remarks>
/// <para><b>What a row says.</b> A feature, the role set a user of the feature holds (a base role — Spaarke Core User or Spaarke
/// Basic User — plus the add-on role the feature is meant for, if any; the roles combine, as Dataverse combines every role a user
/// holds), one privilege the feature's code asks of the caller, the least depth that serves the feature, and the code that asks it
/// (file:line). A row is met when ANY role in its set holds the privilege at that depth or deeper.</para>
/// <para><b>Depths.</b> <c>Basic</c> where the BFF asks a privilege by name at any depth (the Create and Append checks,
/// <c>RetrieveUserSetOfPrivilegesByNames</c>) or the target table is organization-owned (any depth reaches every row,
/// <c>CallerWriteAuthorization.CallerMayAppendToOrganizationOwnedAsync</c>). <c>Deep</c> where the caller's right on a business record
/// is asked (<c>RetrievePrincipalAccess</c>): those rows are owned by business-unit default owner teams (I-6), which a user-depth
/// grant does not reach. <c>Global</c> where the rows are owned outside the user's business units (the event types, ISS-042: Read and AppendTo are both Global,
/// <c>config/product-configuration-read-role.json</c> and <c>config/core-user-wizard-linking-role.json</c>; the analysis playbooks, skills, knowledge and tools, user-owned by their authors in
/// any business unit).</para>
/// <para><b>Not repeated here.</b> Spaarke Core User's AppendTo on every target the create wizards bind is guarded by
/// <see cref="CoreUserWizardLinkingGuardTests"/>; the ontology writer role's AppendTo on Signal and Decision Record lookup targets by
/// <see cref="OntologyWriterAppendToGuardTests"/>; role depths per table belong to task 060's ownership matrix.</para>
/// <para><b>Not guarded: tables chosen at run time.</b> The chat create, update and delete tools act on whatever table the caller
/// names, and the push writes the child tables its mapping profile names; no row can fix those tables, so the doc marks them
/// "not guarded". Their fixed halves (the push source's Read) are rows here.</para>
/// <para><b>The ratchet.</b> <see cref="KnownGaps"/> holds exactly today's gaps, each with the depth the role set holds today (the
/// deepest of its roles, or "none") and the change it waits on (proposed to unified-access-control-r2, which applies role changes with
/// the owner's go; or another project's merge). A gap not listed fails; a listed gap whose held depth differs from the baseline fails
/// (it got worse, got better without closing, or the baseline is wrong); a listed gap the role files no longer reproduce fails, so it
/// is removed. A role file that is missing, unparsable or empty fails, and so does evidence naming a file not in the repo.</para>
/// <para><b>Standalone add-ons (task 046b; owner, 2026-11-05).</b> An add-on role may be held without a base role, so each add-on
/// must meet its own features alone. <see cref="RoleClasses"/> classifies every role file in the folder (base, add-on, app users'
/// role); a file it does not list fails. For each add-on it names the declared features the add-on exists for, and
/// <see cref="Requirements"/> repeats their rows with the add-on as the only role ("… [role alone]"). The gaps those rows find wait on
/// one owner decision through unified-access-control-r2; no role file changes for them here.</para>
/// <para><b>Must not hold (task 046b).</b> <see cref="MustNotHold"/> lists privileges no person role holds at any depth (every role
/// file except the app users' role), each with its exceptions: the writer-only tables, and Create on the invoice line.</para>
/// <para><b>The ruled changes (task 046b).</b> <c>config/feature-role-privileges.json</c> lists the role changes the owner ruled on
/// task 046's gaps; <c>scripts/Set-FeatureRolePrivileges.ps1</c> applies it to an environment. The role files hold each change at
/// its declared depth, and putting any one back to its earlier level fails this guard.</para>
/// <para><b>Pinned whole sets (ebilling-r1 DEF-059).</b> <see cref="ExactPrivilegeSets"/> lists roles whose entire privilege set is
/// fixed: Spaarke Decision Record Reader holds Read on <c>sprk_decisionrecord</c> at Global and nothing else, and Spaarke System Alert
/// Administrator holds the rights to work with <c>sprk_systemalert</c> and nothing else. An added privilege, a depth change or a table
/// change fails.</para>
/// <para><b>The System alerts table (admin-monitoring-list-r1 task 002, FR-18).</b> <see cref="SystemAlertRights"/> names the two roles
/// that hold a right on <c>sprk_systemalert</c>, each with its whole set on that table. Any other role file that names the table fails.</para>
/// <para><b>Basic User is read-only on Spaarke tables (task 046c; owner, 2026-11-06).</b> Spaarke Basic User holds Read and nothing else on
/// every <c>sprk_*</c> table; its other privileges are the platform privileges listed by name in
/// <see cref="BasicUserPlatformPrivileges"/>. <see cref="BasicUserIsReadOnlyOnSpaarkeTables"/> checks the role file against that rule.
/// The privileges taken off are the config's "removals" (R3), which the apply script removes from an environment. Core User gains
/// AppendTo on the agreement-type, organization-type and document-type reference tables first (the config's G17 changes); the other
/// features that relied on Basic User's privileges were ruled to require Core User (G11, G12, G14 to G16 in the baseline).</para>
/// </remarks>
public class FeatureRolePrivilegeGuardTests
{
    internal sealed record Requirement(string Feature, string[] Roles, string Privilege, string MinDepth, string Evidence);

    /// <summary>A known gap: the feature row, the depth the row's role set holds today (the deepest, or "none"), and its change.</summary>
    internal sealed record KnownGap(string Feature, string Privilege, string Held, string WaitsOn);

    private const string Core = "Spaarke Core User";
    private const string Basic = "Spaarke Basic User";
    private const string Office = "Spaarke Office Add In User";
    private const string Console = "Spaarke Console User";
    private const string AiUser = "Spaarke AI Analysis User";
    private const string Writer = "Spaarke Ontology Service";
    private const string BillingAdmin = "Spaarke Billing Administrator";
    private const string OntologyAdmin = "Spaarke Ontology Administrator";
    private const string AiAdmin = "Spaarke AI Analysis Admin";
    private const string DecisionRecordReader = "Spaarke Decision Record Reader";
    private const string SystemAlertAdmin = "Spaarke System Alert Administrator";

    private const string Bff = "src/server/api/Sprk.Bff.Api/";
    private const string ChildCreate = Bff + "Api/ChildRecordEndpoints.cs:70-85,279-286; " + Bff + "Services/Dataverse/CallerWriteAuthorization.cs:63-90";

    /// <summary>The typed event route's regarding check: Read and AppendTo (event.attach_regarding; Read since #3181, because the create
    /// copies the record's name and number) on the record the body names, which is one of the eight regarding types.</summary>
    private const string EventRegarding = Bff + "Api/Events/EventEndpoints.cs:131,378-405; src/server/shared/Spaarke.Dataverse/Models.cs:1439-1449; "
        + "src/server/shared/Spaarke.Core/Auth/OperationAccessPolicy.cs:255";

    private static readonly string[] EventRegardingAppendTo =
    [
        "prvAppendTosprk_Project", "prvAppendTosprk_Matter", "prvAppendTosprk_Invoice", "prvAppendTosprk_analysis", "prvAppendToAccount",
        "prvAppendToContact", "prvAppendTosprk_WorkAssignment", "prvAppendTosprk_Budget",
    ];

    /// <summary>The Read half of the same check (#3181, owner D-3181), on the same eight tables.</summary>
    private static readonly string[] EventRegardingRead =
    [
        "prvReadsprk_Project", "prvReadsprk_Matter", "prvReadsprk_Invoice", "prvReadsprk_analysis", "prvReadAccount",
        "prvReadContact", "prvReadsprk_WorkAssignment", "prvReadsprk_Budget",
    ];

    /// <summary>The playbook Read (RetrievePrincipalAccess on the row, unless public) and the scope Reads (a Record-path Read on each
    /// skill, knowledge and tool row). Playbooks and scopes are user-owned by their authors in any business unit, so Global.</summary>
    private const string AnalysisPlaybookRead = Bff + "Api/Filters/PlaybookAuthorizationFilter.cs:307-330; "
        + Bff + "Services/RecordCreation/RecordCreationService.RouteAuthorized.cs:150-165";
    private const string AnalysisScopeRead = Bff + "Api/Filters/AnalysisAuthorizationFilter.cs:833-835,881-892";

    /// <summary>The agreement-type bind on an analysis: the wizard's create through the child-records route, and the classifier's update.</summary>
    private const string AgreementTypeBind = "src/client/shared/Spaarke.AI.Widgets/src/widgets/workspace/CreateAnalysisWizardWidget.tsx:857-875,924-925; "
        + "src/solutions/SpaarkeAi/src/components/conversation/agreementTypeLookupWrite.ts:87-110; " + ChildCreate;

    /// <summary>The model-driven form lookups on the organization-type and document-type reference tables (no BFF route asks them;
    /// Dataverse asks AppendTo on the referenced row when the form sets the lookup).</summary>
    private const string OrganizationTypeBind = "src/dataverse/solutions/SpaarkeMaster/Other/Relationships/sprk_OrganizationType_Ref.xml:3-18,38-53";
    private const string DocumentTypeBind = "src/dataverse/solutions/SpaarkeMaster/Other/Relationships/sprk_documenttype_ref.xml:3-18";

    /// <summary>The model-driven form lookups on the contact-type reference table, from a contact and from a contact-organization row
    /// (no BFF route asks them; Dataverse asks AppendTo on the referenced row when the form sets the lookup).</summary>
    private const string ContactTypeBind = "src/dataverse/solutions/SpaarkeMaster/Other/Relationships/sprk_ContactType_Ref.xml:3-18,38-53";

    /// <summary>The quick create's source Read (one of EntityAccessFilter's tables; contact is the assignee row's).</summary>
    private const string QuickCreateSource = Bff + "Api/Filters/QuickCreateSourceAccessFilter.cs:246-260; " + Bff + "Api/Filters/EntityAccessFilter.cs:115-155";

    /// <summary>A project created from a matter or project is filed under it: the ADR-024 pair names it, and AppendTo is asked on it.</summary>
    private const string QuickCreateFiledUnder = Bff + "Services/Office/OfficeService.cs:2396-2413,2627-2632; "
        + Bff + "Services/Dataverse/CallerWriteAuthorization.cs:115-131";

    /// <summary>The Office To Do's payload (task 030a): the record regarding, its record type, the carriers and the Assigned To contact.</summary>
    private const string OfficeTodoCreate = Bff + "Services/Office/OfficeService.cs:2918-2980,2984-2996; ";

    /// <summary>#4177: the outbox row's owner is its recipient (OutboxService), and the three producers that write one: the Daily
    /// Briefing suggestion (its caller), communication-arrived (each fan-out recipient) and the comms RI action (each recipient: participants, parent assignees, a user owner; #4240).</summary>
    private const string NotificationRecipient = Bff + "Services/Notifications/OutboxService.cs:135; "
        + Bff + "Services/Ai/Narrators/DailyBriefingSuggestionProducer.cs:161; " + Bff + "Services/Communication/CommunicationArrivedProducer.cs:202,287; "
        + Bff + "Services/Communication/CommunicationRiActionService.cs:358";

    /// <summary>The Office "Save as version" offer needs Read on the colliding document, asked of the caller.</summary>
    private const string VersionOfferRead = Bff + "Api/Office/OfficeEndpoints.cs:547-605";

    /// <summary>Every regarding table a communication can be filed under (<c>RegardingFieldMap.All</c>, which the send filter's association
    /// allow-list <c>RegardingNameFields.EntitySetName</c> matches): AppendTo is asked on each, as the caller.</summary>
    private static readonly string[] CommunicationRegardingAppendTo =
    [
        "prvAppendTosprk_Matter", "prvAppendTosprk_Project", "prvAppendTosprk_Invoice", "prvAppendTosprk_ServiceRequest",
        "prvAppendTosprk_WorkAssignment", "prvAppendTosprk_Event", "prvAppendTosprk_Budget", "prvAppendTosprk_ReportCard",
        "prvAppendTosprk_analysis", "prvAppendTosprk_Organization", "prvAppendToAccount", "prvAppendToContact",
    ];

    /// <summary>Read on every regarding table a communication task can be filed under (the twelve of
    /// <see cref="CommunicationRegardingAppendTo"/>): the create-task routes ask Read with AppendTo (#3317).</summary>
    private static readonly string[] CommunicationRegardingRead =
    [
        "prvReadsprk_Matter", "prvReadsprk_Project", "prvReadsprk_Invoice", "prvReadsprk_ServiceRequest",
        "prvReadsprk_WorkAssignment", "prvReadsprk_Event", "prvReadsprk_Budget", "prvReadsprk_ReportCard",
        "prvReadsprk_analysis", "prvReadsprk_Organization", "prvReadAccount", "prvReadContact",
    ];

    private const string CommCreateTaskRegarding = Bff + "Api/Filters/CommunicationRecordAuthorizationFilter.cs:720-733; "
        + Bff + "Services/Ai/Nodes/ActionCore/TaskActionCore.cs:225,397-410";

    private const string CommSendRegarding = Bff + "Api/Filters/CommunicationRecordAuthorizationFilter.cs:650-706,779-787; "
        + Bff + "Services/Communication/Engine/RegardingFieldMap.cs:14-27; " + Bff + "Services/Communication/RegardingNameFields.cs:70-85";

    private const string CommSendReplyRead = Bff + "Api/Filters/CommunicationRecordAuthorizationFilter.cs:687-696; "
        + Bff + "Services/Communication/CommunicationThreadReadService.cs:1311-1335";

    /// <summary>The send reads the thread it is stamped into, and the thread's regarding record, as the caller (an impersonated query,
    /// so Dataverse asks Read on <c>sprk_communicationthread</c>). Basic is the depth (owner-directed, G13 closed). Basic suffices for
    /// record threads owned by their record's team: those created by the current code (<c>ThreadResolver.CreateThreadAsync</c>,
    /// <c>CreateRecordThreadAsync</c>), and older ones once the thread filing sweep has been applied
    /// (<c>CommunicationThreadFilingSweepJob</c>). A thread the sweep skips keeps its owner. Basic is the depth; a deeper Read is not
    /// needed. Thread privacy for Direct threads is by ownership and share; this Read stays at Basic (<see cref="MustNotExceed"/> pins
    /// the ceiling). A share also needs the privilege at Basic, which both roles hold.</summary>
    private const string CommSendThreadRead = Bff + "Api/Filters/CommunicationRecordAuthorizationFilter.cs:647,672,767; "
        + Bff + "Services/Communication/CommunicationThreadReadService.cs:1260-1275";

    /// <summary>The re-file sets a lookup on <c>sprk_communication</c> in the caller's own PATCH, and Dataverse asks Append on the row
    /// that carries the lookup as well as AppendTo on the target.</summary>
    private const string CommRefileAppend = Bff + "Api/CommunicationEndpoints.cs:63-95; " + Bff + "Api/ChildRecordEndpoints.cs:685-687";

    private const string CommRefileOwn = Bff + "Api/Filters/CommunicationRecordAuthorizationFilter.cs:218,536-540; " + Bff + "Api/ChildRecordEndpoints.cs:685-687";

    private const string CommRefileRegarding = Bff + "Api/CommunicationEndpoints.cs:128-153; " + Bff + "Services/Dataverse/OwnedChildWrite.cs:803,832-836,897";

    private static readonly string[] EntityAccessTablesRead =
        ["prvReadsprk_Matter", "prvReadsprk_Project", "prvReadsprk_Invoice", "prvReadsprk_WorkAssignment", "prvReadsprk_Event", "prvReadsprk_Todo", "prvReadContact"];

    private static readonly string[] EntityAccessTablesAppendTo =
    [
        "prvAppendTosprk_Matter", "prvAppendTosprk_Project", "prvAppendTosprk_Invoice", "prvAppendTosprk_WorkAssignment", "prvAppendTosprk_Event",
        "prvAppendTosprk_Todo", "prvAppendToContact",
    ];

    private static Requirement[] Wizard(string feature, string create, string append) =>
    [
        new(feature, [Core], create, "Basic", ChildCreate),
        new(feature, [Core], append, "Basic", ChildCreate),
    ];

    private static Requirement[] For(string feature, string[] roles, string minDepth, string evidence, params string[] privileges) =>
        privileges.Select(p => new Requirement(feature, roles, p, minDepth, evidence)).ToArray();

    /// <summary>The declared feature permission table (task 046). Add a row when a feature asks a new privilege of its caller.
    /// <see cref="Requirements"/> is this table plus each add-on's rows alone (<see cref="RoleClasses"/>), except the ruled exceptions
    /// (<see cref="StandaloneExceptions"/>).</summary>
    private static readonly IReadOnlyList<Requirement> Declared =
    [
        // Create wizards, through POST /api/v1/child-records/{table} (RecordCreationService as the caller). AppendTo on bind targets:
        // CoreUserWizardLinkingGuardTests.
        .. Wizard("Matter wizard", "prvCreatesprk_Matter", "prvAppendsprk_Matter"),
        .. Wizard("Project wizard", "prvCreatesprk_Project", "prvAppendsprk_Project"),
        .. Wizard("Event wizard", "prvCreatesprk_Event", "prvAppendsprk_Event"),
        .. Wizard("To Do wizard", "prvCreatesprk_Todo", "prvAppendsprk_Todo"),
        // Invoice (ebilling-r1 task 096b, EB-D-201): the Create Invoice wizard no longer creates through the child-records route (an
        // invoice is created only by submission, by the application). Create stays held, and this row stays, until the role change
        // (096b notes, D3), for the reason that still asks it of the caller: R4 (the wizard launcher's Mscrm.CreateSelectedEntityPermission
        // display rule, sprk_Invoice RibbonDiff). R1, the confirm route's own ask of the caller's Create, is closed (ebilling-r1 task 050c,
        // EB-D-264: confirm asks what the manual submission asks, finance.submit_invoice and finance.attach_invoice, and no table privilege).
        // R2, the Office quick-create's invoice Create ask, is closed (ebilling-r1 task 096: the route refuses an invoice before any privilege
        // question). Append: no create route asks it for an invoice; it is not removed here (D3, R5).
        .. For("The Create Invoice wizard launcher's display rule (R4; R1, the confirm route, closed by 050c)", [Core], "Basic",
            "src/dataverse/solutions/SpaarkeMaster/Entities/sprk_Invoice/RibbonDiff.xml:162-167 (sprk.SecureChild.sprk_invoice.New.Command DisplayRules)", "prvCreatesprk_Invoice"),
        .. For("Invoice Append (not removed by 096b; the role change is D3, see the 096b notes R5)", [Core], "Basic",
            Bff + "Api/ChildRecordEndpoints.cs:116 (RefileTables: the one child-records route that still names the invoice)", "prvAppendsprk_Invoice"),
        .. Wizard("Work Assignment wizard", "prvCreatesprk_WorkAssignment", "prvAppendsprk_WorkAssignment"),
        .. Wizard("Report Card wizard", "prvCreatesprk_ReportCard", "prvAppendsprk_ReportCard"),
        .. Wizard("Document upload (wizard document rows)", "prvCreatesprk_Document", "prvAppendsprk_Document"),
        // KPI assessment (the secure-record ribbon's "New KPI Assessment" on a report card, through the same route): the row is
        // filed under the report card, so AppendTo is asked on it as the caller (G1, owner 2026-11-05: Deep).
        .. Wizard("KPI assessment (filed under a report card)", "prvCreatesprk_KPIAssessment", "prvAppendsprk_KPIAssessment"),
        .. For("KPI assessment (filed under a report card)", [Core], "Deep",
            ChildCreate + "; " + Bff + "Services/Access/SecureChildLineage.cs:302-303", "prvAppendTosprk_ReportCard"),

        // Analysis from a playbook: POST /api/ai/analysis/create. The playbook is route-authorised (task 031): Read is asked, AppendTo
        // is not (RecordCreationService.RouteAuthorized.cs:36-40,131-170).
        .. For("Analysis from a playbook", [Core], "Basic",
            Bff + "Api/Filters/AnalysisAuthorizationFilter.cs:159; " + Bff + "Services/Dataverse/CallerWriteAuthorization.cs:63-77",
            "prvCreatesprk_analysis", "prvAppendsprk_analysis"),
        .. For("Analysis from a playbook", [Core], "Global", AnalysisPlaybookRead, "prvReadsprk_analysisplaybook"),
        .. For("Analysis from a playbook", [Core], "Global", AnalysisScopeRead,
            "prvReadsprk_analysisskill", "prvReadsprk_analysisknowledge", "prvReadsprk_analysistool"),
        .. For("Analysis from a playbook", [Core], "Deep", Bff + "Api/Filters/AnalysisAuthorizationFilter.cs:152,781-788 (analysis.attach)",
            "prvReadsprk_Document", "prvAppendTosprk_Document"),
        // The AI Analysis User add-on is held with a base role (fix round 1 K4): the same asks, met by either role of the set.
        .. For("Analysis from a playbook (Basic User + AI Analysis User)", [Basic, AiUser], "Basic",
            Bff + "Api/Filters/AnalysisAuthorizationFilter.cs:159; " + Bff + "Services/Dataverse/CallerWriteAuthorization.cs:63-77",
            "prvCreatesprk_analysis", "prvAppendsprk_analysis"),
        .. For("Analysis from a playbook (Basic User + AI Analysis User)", [Basic, AiUser], "Global", AnalysisPlaybookRead, "prvReadsprk_analysisplaybook"),
        .. For("Analysis from a playbook (Basic User + AI Analysis User)", [Basic, AiUser], "Global", AnalysisScopeRead,
            "prvReadsprk_analysisskill", "prvReadsprk_analysisknowledge", "prvReadsprk_analysistool"),
        .. For("Analysis from a playbook (Basic User + AI Analysis User)", [Basic, AiUser], "Deep",
            Bff + "Api/Filters/AnalysisAuthorizationFilter.cs:152,781-788 (analysis.attach)", "prvReadsprk_Document", "prvAppendTosprk_Document"),
        // Agent profile tables (specialist-legal-agents-contracts-r2 task 040, gap CR2-AGENTPROFILE): owner 2026-12-07 "User/Basic". Users
        // could read only rows they own (User depth follows ownerid), but the writer never sets ownerid and never assigns: every Person and
        // Matter row stays owned by the BFF application user, so User depth grants an attorney no profile row directly (the safer state;
        // the profile page reads through the BFF). Every write is the BFF's. Read only, never Global, never Create/Write/Delete/Assign/Share.
        .. For("Agent profile tables, Read at User depth (Core User)", [Core], "Basic",
            "docs/data-model/sprk_agentprofile.md:82,87 (Security-role intent: Read at User depth only, owner 2026-12-07)",
            "prvReadsprk_agentprofile", "prvReadsprk_agentprofileversion"),
        .. For("Agent profile tables, Read at User depth (Basic User)", [Basic], "Basic",
            "docs/data-model/sprk_agentprofile.md:82,87 (Security-role intent: Read at User depth only, owner 2026-12-07)",
            "prvReadsprk_agentprofile", "prvReadsprk_agentprofileversion"),
        // Agreement type on an analysis (task 046c): the Create Analysis wizard binds the agreement-type row on the create it posts to the
        // child-records route (RecordCreationService as the caller), and the Console classifier sets it on an existing analysis. AppendTo
        // is asked on the row, which is organization-owned: any depth reaches it. Core User holds it from task 046c (owner, 2026-11-06),
        // before Basic User loses it.
        .. For("Analysis agreement type", [Core], "Basic", AgreementTypeBind, "prvAppendTosprk_AgreementType"),
        .. For("Analysis agreement type (Basic User + AI Analysis User)", [Basic, AiUser], "Basic", AgreementTypeBind, "prvAppendTosprk_AgreementType"),
        // Organization type and document type (task 046c, owner 2026-11-06): model-driven form lookups on organization-owned reference
        // tables. Core User holds AppendTo on them, before Basic User loses it.
        .. For("Organization type on an organization (model-driven form)", [Core], "Basic", OrganizationTypeBind, "prvAppendTosprk_OrganizationType_Ref"),
        .. For("Document type on a practice area matrix row (model-driven form)", [Core], "Basic", DocumentTypeBind, "prvAppendTosprk_documenttype_ref"),
        // ISS-043 (owner 2026-11-25): the same for the contact type; sprk_contacttype_ref is organization-owned (OrgOwned in its Entity.xml), so Basic is the least depth that serves it.
        .. For("Contact type on a contact (model-driven form)", [Core], "Basic", ContactTypeBind, "prvAppendTosprk_ContactType_Ref"),

        // Events, typed route: POST /api/v1/events (Create privilege in the route filter; the rest in the service as the caller).
        .. For("Event (typed route)", [Core], "Basic", Bff + "Api/Events/EventEndpoints.cs:66,131", "prvCreatesprk_Event"),
        .. For("Event (typed route)", [Core], "Basic", Bff + "Services/Dataverse/CallerWriteAuthorization.cs:72-77", "prvAppendsprk_Event"),
        .. For("Event (typed route)", [Core], "Global",
            Bff + "Api/Events/EventEndpoints.cs:928; config/core-user-wizard-linking-role.json (sprk_eventtype_ref appendToDepth)",
            "prvAppendTosprk_EventType_Ref"),
        .. For("Event (typed route)", [Core], "Basic", Bff + "Api/Events/EventEndpoints.cs:949; " + Bff + "Services/Dataverse/CallerWriteAuthorization.cs:390-409",
            "prvAppendTosprk_RecordType_Ref"),
        // A created budget binds its currency (transactioncurrencyid@odata.bind), so AppendTo on the currency is asked as the
        // caller. transactioncurrency is organization-owned: any depth reaches it.
        .. For("Decision actions (Console)", [Core, Console], "Basic",
            Bff + "Services/Signals/Actions/DecisionActionExecutors.cs:700", "prvAppendToTransactionCurrency"),
        .. For("Event (typed route, Office Add In User)", [Basic, Office], "Basic", Bff + "Api/Events/EventEndpoints.cs:66,131",
            "prvCreatesprk_Event", "prvAppendsprk_Event"),
        .. For("Event (typed route, Office Add In User)", [Basic, Office], "Global",
            Bff + "Api/Events/EventEndpoints.cs:928; config/core-user-wizard-linking-role.json (sprk_eventtype_ref appendToDepth)",
            "prvAppendTosprk_EventType_Ref"),
        .. For("Event (typed route, Office Add In User)", [Basic, Office], "Basic",
            Bff + "Api/Events/EventEndpoints.cs:949; " + Bff + "Services/Dataverse/CallerWriteAuthorization.cs:390-409", "prvAppendTosprk_RecordType_Ref"),
        // ISS-042 (owner 2026-11-25): the event types are user-owned rows that provisioning creates as the control-plane app user in a
        // stamp's root business unit, while the stamp's users sit in a child unit, so Read below Global hides every event type. Core and
        // Basic User hold the Read through config/product-configuration-read-role.json (ProductConfigurationReadRoleGuardTests holds the
        // role files to it); Office Add In User through config/feature-role-privileges.json (gap ISS-042). Basic is its own row (a
        // [Basic, Office] row would be met by Office alone); Office Add In User is ruled not standalone and is held with a base role, so
        // it has no row of its own (the put-back proof puts its change back together with the base roles' Read, PutBackGroup).
        .. For("Event types readable on stamps (Create Event wizard picker)", [Core], "Global", "src/client/shared/Spaarke.UI.Components/src/components/CreateEventWizard/eventService.ts:106-125; config/product-configuration-read-role.json", "prvReadsprk_EventType_Ref"),
        .. For("Event types readable on stamps (Create Event wizard picker, Basic User)", [Basic], "Global", "src/client/shared/Spaarke.UI.Components/src/components/CreateEventWizard/eventService.ts:106-125; config/product-configuration-read-role.json", "prvReadsprk_EventType_Ref"),
        // AppendTo on the regarding record (fix round 1): the route takes any of the eight regarding types from any caller; no
        // Office add-in path posts it, so both role sets the doc names are held to every type.
        .. For("Event (typed route)", [Core], "Deep", EventRegarding, EventRegardingAppendTo),
        .. For("Event (typed route, Office Add In User)", [Basic, Office], "Deep", EventRegarding, EventRegardingAppendTo),
        // Read on the regarding record (#3181, owner D-3181): the create copies its name and number, so the check asks Read as well.
        .. For("Event (typed route, regarding Read)", [Core], "Deep", EventRegarding, EventRegardingRead),
        .. For("Event (typed route, Office Add In User, regarding Read)", [Basic, Office], "Deep", EventRegarding, EventRegardingRead),

        // Office add-in: save (POST /api/office/save) asks AppendTo on the target record; the document is created by the service.
        .. For("Office save", [Core], "Deep", Bff + "Api/Office/OfficeEndpoints.cs:185-194; " + Bff + "Api/Filters/EntityAccessFilter.cs:94,115-155,273-282",
            "prvAppendTosprk_Matter", "prvAppendTosprk_Project", "prvAppendTosprk_Invoice", "prvAppendTosprk_WorkAssignment",
            "prvAppendTosprk_Event", "prvAppendTosprk_Todo", "prvAppendToContact"),
        .. For("Office save (Basic User)", [Basic], "Deep", Bff + "Api/Office/OfficeEndpoints.cs:185-194; " + Bff + "Api/Filters/EntityAccessFilter.cs:94,115-155,273-282",
            "prvAppendTosprk_Matter", "prvAppendTosprk_Project", "prvAppendTosprk_Invoice", "prvAppendTosprk_WorkAssignment",
            "prvAppendTosprk_Event", "prvAppendTosprk_Todo", "prvAppendToContact"),
        // A version save (Word, FR-11) writes a new version of an existing document: Write on its row, as the caller. The owner put
        // that Write on Office Add In User, not Basic User (G6, 2026-11-05), so a Basic User saves versions with the add-on.
        .. For("Office version save", [Core], "Deep",
            Bff + "Api/Office/OfficeEndpoints.cs:194; " + Bff + "Api/Filters/OfficeVersionSaveAuthorizationFilter.cs:53,89", "prvWritesprk_Document"),
        .. For("Office version save (Basic User + Office Add In User)", [Basic, Office], "Deep",
            Bff + "Api/Office/OfficeEndpoints.cs:194; " + Bff + "Api/Filters/OfficeVersionSaveAuthorizationFilter.cs:53,89", "prvWritesprk_Document"),
        // K4 (fix round 1): the version save itself reads the row app-only (OfficeDocumentPersistence.cs:633-646), but the "Save as
        // version" offer on a name collision is made only to a caller who holds Read on the colliding document, asked as the caller
        // (OfficeEndpoints.cs:547-605, GetCallerAccessAsync). After G6 the Write is on Office Add In User and the Read is not, so the
        // add-on alone shows the gap below.
        .. For("Office version save", [Core], "Deep", VersionOfferRead, "prvReadsprk_Document"),
        .. For("Office version save (Basic User + Office Add In User)", [Basic, Office], "Deep", VersionOfferRead, "prvReadsprk_Document"),

        // Office quick create (POST /api/office/quickcreate/{entityType}): Create in the filter; Matter and Project through the service.
        .. For("Office quick create", [Core], "Basic", Bff + "Api/Filters/QuickCreateSourceAccessFilter.cs:100-122 (an invoice is refused first, ebilling-r1 task 096: no Create row)",
            "prvCreatesprk_Matter", "prvCreatesprk_Project"),
        .. For("Office quick create", [Core], "Basic", Bff + "Services/Office/OfficeService.cs:2422-2439",
            "prvAppendsprk_Matter", "prvAppendsprk_Project"),
        .. For("Office quick create", [Core], "Deep", Bff + "Api/Filters/QuickCreateSourceAccessFilter.cs:310-345; " + Bff + "Services/Office/OfficeService.cs:2431-2449",
            "prvReadContact", "prvAppendToContact"),
        .. For("Office quick create", [Core], "Basic", Bff + "Services/Office/OfficeService.cs:2402-2413", "prvAppendTosprk_RecordType_Ref"),
        .. For("Office quick create (Office Add In User)", [Basic, Office], "Basic",
            Bff + "Api/Filters/QuickCreateSourceAccessFilter.cs:100-122 (an invoice is refused first, ebilling-r1 task 096: no Create row)",
            "prvCreatesprk_Matter", "prvCreatesprk_Project"),
        .. For("Office quick create (Office Add In User)", [Basic, Office], "Basic", Bff + "Services/Office/OfficeService.cs:2422-2439",
            "prvAppendsprk_Matter", "prvAppendsprk_Project"),
        .. For("Office quick create (Office Add In User)", [Basic, Office], "Deep",
            Bff + "Api/Filters/QuickCreateSourceAccessFilter.cs:310-345; " + Bff + "Services/Office/OfficeService.cs:2431-2449",
            "prvReadContact", "prvAppendToContact"),
        .. For("Office quick create (Office Add In User)", [Basic, Office], "Basic", Bff + "Services/Office/OfficeService.cs:2402-2413",
            "prvAppendTosprk_RecordType_Ref"),
        // Read on the named source (fix round 1; contact is the assignee row above), and AppendTo on the matter or project a new
        // project is filed under.
        .. For("Office quick create", [Core], "Deep", QuickCreateSource, EntityAccessTablesRead.Where(p => p != "prvReadContact").ToArray()),
        .. For("Office quick create (Office Add In User)", [Basic, Office], "Deep", QuickCreateSource,
            EntityAccessTablesRead.Where(p => p != "prvReadContact").ToArray()),
        .. For("Office quick create", [Core], "Deep", QuickCreateFiledUnder, "prvAppendTosprk_Matter", "prvAppendTosprk_Project"),
        .. For("Office quick create (Office Add In User)", [Basic, Office], "Deep", QuickCreateFiledUnder, "prvAppendTosprk_Matter", "prvAppendTosprk_Project"),

        // Office To Do (POST /api/office/todo): Create and Read in the filter; the row is created by the service. Core-only (owner,
        // 2026-11-05): no Basic User or Office Add In User row.
        .. For("Office To Do", [Core], "Basic", Bff + "Api/Filters/TodoSourceAccessFilter.cs:206-249", "prvCreatesprk_Todo"),
        .. For("Office To Do", [Core], "Deep", Bff + "Api/Filters/TodoSourceAccessFilter.cs:180-203",
            "prvReadsprk_Matter", "prvReadsprk_Project", "prvReadsprk_Invoice", "prvReadsprk_Document", "prvReadsprk_Communication", "prvReadContact"),
        // Field mapping task 030a: the row is created through RecordCreationService as the caller, which asks Append on the To Do and
        // AppendTo on every record its lookups name (the record regarding, the document and email carriers, the Assigned To contact)
        // and on the record type it is stamped with (organization-owned: any depth).
        .. For("Office To Do", [Core], "Basic", OfficeTodoCreate + Bff + "Services/Dataverse/CallerWriteAuthorization.cs:95-112",
            "prvAppendsprk_Todo"),
        .. For("Office To Do", [Core], "Deep", OfficeTodoCreate + Bff + "Services/Dataverse/CallerWriteAuthorization.cs:160-175",
            "prvAppendTosprk_Matter", "prvAppendTosprk_Project", "prvAppendTosprk_Invoice", "prvAppendTosprk_Document",
            "prvAppendTosprk_Communication", "prvAppendToContact"),
        .. For("Office To Do", [Core], "Basic", OfficeTodoCreate + Bff + "Services/Dataverse/CallerWriteAuthorization.cs:494-500",
            "prvAppendTosprk_RecordType_Ref"),
        // The service reads the pair's record-type catalog row as the caller; a caller who cannot read it is refused with the To Do
        // route's uniform 403 (OfficeTodoCreateThroughServiceContractTests), so the role set is held to that Read.
        .. For("Office To Do", [Core], "Basic", Bff + "Services/RecordCreation/RecordCreationService.Mapping.cs:266,990-1000",
            "prvReadsprk_RecordType_Ref"),

        // Communication send / reply (POST /api/communications/send and /send-bulk, fix round 3): the route filter asks AppendTo, as the
        // caller, on every association and on every regarding record copied from the email being replied to (RegardingFieldMap.All, all
        // twelve tables), and a reply reads the email it inherits from as the caller. The communication itself is written app-only, so no
        // Create is asked. Communications and the regarding records are team-owned (I-6): Deep. Base roles are the sets: Basic User
        // files and reads.
        .. For("Communication send / reply", [Core], "Deep", CommSendRegarding, CommunicationRegardingAppendTo),
        .. For("Communication send / reply", [Core], "Deep", CommSendReplyRead, "prvReadsprk_Communication"),
        .. For("Communication send / reply", [Core], "Basic", CommSendThreadRead, "prvReadsprk_CommunicationThread"),
        .. For("Communication send / reply (Basic User)", [Basic], "Deep", CommSendRegarding, CommunicationRegardingAppendTo),
        .. For("Communication send / reply (Basic User)", [Basic], "Deep", CommSendReplyRead, "prvReadsprk_Communication"),
        .. For("Communication send / reply (Basic User)", [Basic], "Basic", CommSendThreadRead, "prvReadsprk_CommunicationThread"),

        // Communication re-file (PATCH /api/communications/{id}/filing): the route filter asks Write on the communication, the re-file core
        // reads the row and asks AppendTo on every record it is moved under, as the caller (Dataverse asks it on the lookups of the
        // caller's own PATCH for the rest).
        .. For("Communication re-file", [Core], "Deep", CommRefileOwn, "prvWritesprk_Communication", "prvReadsprk_Communication"),
        .. For("Communication re-file", [Core], "Deep", CommRefileRegarding, CommunicationRegardingAppendTo),
        .. For("Communication re-file", [Core], "Deep", CommRefileAppend, "prvAppendsprk_Communication"),
        .. For("Communication re-file (Basic User)", [Basic], "Deep", CommRefileOwn, "prvWritesprk_Communication", "prvReadsprk_Communication"),
        .. For("Communication re-file (Basic User)", [Basic], "Deep", CommRefileRegarding, CommunicationRegardingAppendTo),
        .. For("Communication re-file (Basic User)", [Basic], "Deep", CommRefileAppend, "prvAppendsprk_Communication"),

        // The Needs Review list (PR #5205): its query reads the email review log as the signed-in user, beside the email itself. Dataverse refuses
        // the whole query without Read on a table it names. Deep, as the email itself. Owner 2027-01-02.
        .. For("Needs Review list", [Core], "Deep",
            "src/client/shared/Spaarke.Communication.Components/src/components/ReconciliationGrid/needs-review.gridconfiguration.json:5",
            "prvReadsprk_EmailReviewLog", "prvReadsprk_Communication"),

        // Communication create-task (POST /api/communications/{id}/create-task and .../proposals/{reviewLogId}/create-task/apply):
        // the filter asks Read AND AppendTo on the regarding record as the caller (#3317, the owner's D-3181 rule: the create copies
        // the record's name onto the task app-only), then Create on sprk_event. Regarding records are team-owned (I-6): Deep.
        .. For("Communication create-task", [Core], "Deep", CommCreateTaskRegarding, CommunicationRegardingRead),
        .. For("Communication create-task", [Core], "Deep", CommCreateTaskRegarding, CommunicationRegardingAppendTo),
        .. For("Communication create-task", [Core], "Basic", Bff + "Api/Filters/CommunicationRecordAuthorizationFilter.cs:732", "prvCreatesprk_Event"),

        // Summarize Files, an unfiled document (POST /api/v1/documents, unified-access-control-r2 PR #2577): the endpoint asks Create on
        // sprk_document as the caller before the app-only write. The new row is owned by the caller's business-unit team, and Core User
        // holds Create at Deep. The create binds no record, so there is no AppendTo row. Known limit: the probe
        // (CallerRecordAccessProbe.CallerHoldsPrivilegeAsync) accepts the privilege at ANY depth, so the endpoint would let a caller
        // holding it at Basic through; the guard asks Deep because that is what the role should hold.
        .. For("Summarize Files (unfiled document)", [Core], "Deep", Bff + "Api/DataverseDocumentsEndpoints.cs:1074", "prvCreatesprk_document"),

        // Mapping-source reads (every create that maps; the push's source): Read on the source, as the caller.
        .. For("Mapping-source read", [Core], "Deep",
            Bff + "Services/Dataverse/FieldMapping/MappingSourceReadProbe.cs:119,141-171; " + Bff + "Api/Filters/EntityAccessFilter.cs:115-155",
            "prvReadsprk_Matter", "prvReadsprk_Project", "prvReadsprk_Invoice", "prvReadsprk_WorkAssignment", "prvReadsprk_Event",
            "prvReadsprk_Todo", "prvReadContact"),

        // Push (POST /api/v1/field-mappings/push): Read on the source, as the caller, before anything is read app-only. The child
        // writes are the caller's own (MSCRMCallerID) on the tables the mapping profile names: chosen at run time, not guarded here.
        .. For("Push", [Core], "Deep",
            Bff + "Api/FieldMappings/FieldMappingEndpoints.cs:814-840; " + Bff + "Api/Filters/EntityAccessFilter.cs:115-155", EntityAccessTablesRead),

        // Record-keyed upload (PUT /api/obo/records/{entityLogicalName}/{recordId}/files, POST .../upload-session): AppendTo on the
        // owning record (entity.associate_document), one of EntityAccessFilter's tables.
        .. For("Document upload (record-keyed)", [Core], "Deep",
            Bff + "Api/OBOEndpoints.cs:102,225,397,500; " + Bff + "Api/Filters/RecordRouteAccessAuthorizationFilter.cs:188; "
            + Bff + "Api/Filters/EntityAccessFilter.cs:115-155",
            EntityAccessTablesAppendTo),

        // Analysis run (POST /api/ai/analysis/execute, fix round 2 F1-1): when the run can write (the document-profile playbook, or
        // a playbook with a node that writes documents), Write is asked on every document in addition to Read (AddAnalysisExecuteAuthorizationFilter asks Read first, then AddAnalysisRunAuthorizationFilter adds Write). Documents are team-owned
        // (I-6): Deep.
        .. For("Analysis run (writing playbook)", [Core], "Deep",
            Bff + "Api/Ai/AnalysisEndpoints.cs:118-120; " + Bff + "Api/Filters/AnalysisAuthorizationFilter.cs:922-952,970", "prvWritesprk_Document"),
        // G9 dropped (owner 2026-11-05, decisions.md:836): Basic User with AI Analysis User is not meant for a run that can write documents,
        // so there is no row for that set. The run is not limited to one role: it asks Write on sprk_document as the caller, so any role set
        // that holds it can run one.
        // Any other run: Read on every document, and the playbook-use decision (Read on the playbook unless it is public).
        .. For("Analysis run", [Core], "Deep",
            Bff + "Api/Ai/AnalysisEndpoints.cs:115-120; " + Bff + "Api/Filters/AnalysisAuthorizationFilter.cs:26-28,943-952", "prvReadsprk_Document"),
        .. For("Analysis run", [Core], "Global",
            Bff + "Api/Filters/AnalysisAuthorizationFilter.cs:930-931; " + Bff + "Api/Filters/PlaybookAuthorizationFilter.cs:307-345", "prvReadsprk_analysisplaybook"),
        .. For("Analysis run (Basic User + AI Analysis User)", [Basic, AiUser], "Deep",
            Bff + "Api/Ai/AnalysisEndpoints.cs:115-120; " + Bff + "Api/Filters/AnalysisAuthorizationFilter.cs:26-28,943-952", "prvReadsprk_Document"),
        .. For("Analysis run (Basic User + AI Analysis User)", [Basic, AiUser], "Global",
            Bff + "Api/Filters/AnalysisAuthorizationFilter.cs:930-931; " + Bff + "Api/Filters/PlaybookAuthorizationFilter.cs:307-345", "prvReadsprk_analysisplaybook"),

        // Decision commit in the Console (POST /api/v1/signals/{signalId}/decision): every Signal and its core record read as the
        // caller, AppendTo on the core record, Write on the subject. Signals are owned by the writer identity, their owning business
        // unit set to the matter's (I-18); core records by business-unit default owner teams (I-6): Deep.
        .. For("Decision commit (Console)", [Core, Console], "Deep",
            Bff + "Services/Signals/SignalCoreRecordAccess.cs:191-193; " + Bff + "Services/Signals/DecisionCommitService.cs:456-466",
            "prvReadsprk_Signal"),
        .. For("Decision commit (Console)", [Core, Console], "Deep",
            Bff + "Services/Signals/SignalCoreRecordAccess.cs:239-247; " + "src/server/shared/Spaarke.Dataverse/CoreAncestorTaxonomy.cs:32-38",
            "prvReadsprk_Matter", "prvReadsprk_Project", "prvReadsprk_WorkAssignment", "prvReadsprk_ServiceRequest"),
        .. For("Decision commit (Console)", [Core, Console], "Deep",
            Bff + "Services/Signals/DecisionCallerRights.cs:61; " + "src/server/shared/Spaarke.Dataverse/CoreAncestorTaxonomy.cs:32-38",
            "prvAppendTosprk_Matter", "prvAppendTosprk_Project", "prvAppendTosprk_WorkAssignment", "prvAppendTosprk_ServiceRequest"),
        // Write on each Signal's subject, in every lane (fix round 2 F3-1): the subject is one of SignalWriter.VerifiedSubjects. The
        // Do-lane actions ask the same Write on an event, To Do or work assignment subject. No row for an invoice line
        // (sprk_billingevent): no role change; invoice-line Signals are decided in the invoice review, and the Console route will
        // refuse them (#2572, ontology DI-139; owner 2026-11-05).
        .. For("Decision commit (Console)", [Core, Console], "Deep",
            Bff + "Services/Signals/DecisionCallerRights.cs:42,67-83; " + Bff + "Services/Signals/SignalWriter.cs:503-507; "
            + Bff + "Services/Signals/Actions/DecisionActionExecutors.cs:774,787",
            "prvWritesprk_Matter", "prvWritesprk_Project", "prvWritesprk_Communication", "prvWritesprk_Event", "prvWritesprk_Todo",
            "prvWritesprk_WorkAssignment", "prvWritesprk_Invoice"),

        // The decision actions, asked as the caller before anything is written (fix round 2 F3-2). Create by name, at any depth; the
        // row is created through the child-records core (RecordCreationService as the caller), which asks Append on the table (the
        // row is filed under the core record) and AppendTo on the record type of the ADR-024 pair (organization-owned).
        .. For("Decision actions (Console)", [Core, Console], "Basic",
            Bff + "Services/Signals/Actions/DecisionActionExecutors.cs:217,588,1247,1321,1355,1386,1449; " + Bff + "Api/Filters/CommunicationRecordAuthorizationFilter.cs:158",
            "prvCreatesprk_Todo", "prvCreatesprk_Event", "prvCreatesprk_WorkAssignment", "prvCreatesprk_Budget"),
        .. For("Decision actions (Console)", [Core, Console], "Basic",
            Bff + "Services/Signals/Actions/DecisionActionExecutors.cs:1278-1281,1299; " + Bff + "Services/Signals/Actions/DecisionRouteCores.cs:74-85; "
            + Bff + "Services/Dataverse/CallerWriteAuthorization.cs:63-90",
            "prvAppendsprk_Todo", "prvAppendsprk_Event", "prvAppendsprk_WorkAssignment", "prvAppendsprk_Budget"),
        .. For("Decision actions (Console)", [Core, Console], "Basic",
            Bff + "Services/Signals/Actions/DecisionActionExecutors.cs:1281; " + Bff + "Services/Signals/Actions/BudgetInquiryExecutor.cs:348; "
            + Bff + "Services/Dataverse/CallerWriteAuthorization.cs:390-409",
            "prvAppendTosprk_RecordType_Ref"),
        // Revise budget: Write on the chosen budget (the revision itself is the writer's).
        .. For("Decision actions (Console)", [Core, Console], "Deep", Bff + "Services/Signals/Actions/DecisionActionExecutors.cs:523", "prvWritesprk_Budget"),
        // Add To Do, assign work, assign task (an assignee) and reassign: AppendTo on the contact.
        .. For("Decision actions (Console)", [Core, Console], "Deep", Bff + "Services/Signals/Actions/DecisionActionExecutors.cs:880,1254-1255,1323,1399,1451",
            "prvAppendToContact"),
        // Assign task: AppendTo on the Task event type (the type rows are owned outside the users' business units).
        .. For("Decision actions (Console)", [Core, Console], "Global", Bff + "Services/Signals/Actions/DecisionActionExecutors.cs:1462-1463",
            "prvAppendTosprk_EventType_Ref"),
        // Budget inquiry: a service request created as the caller through RecordCreationService (its step-5 Create/AppendTo
        // checks as the caller), filed under the matter (the core AppendTo row above) and naming the outside firm when the caller
        // picks one. DI-010 (#2484): the preflight asks the same checks without writing (RecordCreationService.DecideOnlyAsync,
        // steps 1-10), so a caller without these privileges is refused before the decision is recorded.
        .. For("Decision actions (Console)", [Core, Console], "Basic",
            Bff + "Services/Signals/Actions/BudgetInquiryExecutor.cs:146,181,276-282; " + Bff + "Services/Dataverse/CallerWriteAuthorization.cs:63-90",
            "prvCreatesprk_ServiceRequest", "prvAppendsprk_ServiceRequest"),
        .. For("Decision actions (Console)", [Core, Console], "Deep",
            Bff + "Services/Signals/Actions/BudgetInquiryExecutor.cs:181,352; " + Bff + "Services/Dataverse/CallerWriteAuthorization.cs:116-131",
            "prvAppendTosprk_Organization"),

        // #4177 (uac-r2 ruling 1): a notice's outbox row is owned by its recipient, and Dataverse refuses an owner with no Read on
        // the table (0x80040299), so each role that receives notices holds Read, at least at Basic (MustNotExceed caps it: Basic User
        // at Basic, Core User at Deep by the owner's decision of 2026-12-17). The two base roles are
        // every recipient's: the Daily Briefing caller, each internal participant of the communication fan-out and the assessed
        // communication's owner (add-ons are held with a base role, or open no surface a producer targets; Matter Management, the
        // app that hosts the briefing and communications, admits only these two Spaarke roles).
        .. For("Notification recipient owns the outbox row", [Core], "Basic", NotificationRecipient, "prvReadsprk_notificationoutbox"),
        .. For("Notification recipient owns the outbox row (Basic User)", [Basic], "Basic", NotificationRecipient, "prvReadsprk_notificationoutbox"),

        // Signal, Decision Record and Budget Revision writers (the app users' role; D-204: only they create these rows).
        .. For("Signal and Decision Record writers", [Writer], "Global",
            Bff + "Services/Signals/SignalWriter.cs:526,653,720; " + Bff + "Services/Signals/DecisionRecordWriter.cs:511,559; "
            + Bff + "Services/Signals/Actions/DecisionActionExecutors.cs:390,455",
            "prvCreatesprk_Signal", "prvWritesprk_Signal", "prvCreatesprk_DecisionRecord", "prvCreatesprk_BudgetRevision"),
        // The writers read the rows they close, link and verify, and set lookups on what they create and update (fix round 2 K2).
        .. For("Signal and Decision Record writers", [Writer], "Global",
            Bff + "Services/Signals/SignalWriter.cs:1046,1168; " + Bff + "Services/Signals/DecisionRecordWriter.cs:2722",
            "prvReadsprk_Signal", "prvReadsprk_DecisionRecord"),
        .. For("Signal and Decision Record writers", [Writer], "Global",
            Bff + "Services/Signals/SignalWriter.cs:1083,1197; " + Bff + "Services/Signals/DecisionRecordWriter.cs:2163,2946; "
            + Bff + "Services/Signals/Actions/DecisionActionExecutors.cs:433,455",
            "prvAppendsprk_Signal", "prvAppendsprk_DecisionRecord", "prvAppendsprk_BudgetRevision"),

        // Playbook administration (task 046b, the AI Analysis Admin add-on's feature): creating or cloning a playbook asks the caller's
        // Create privilege on the table, sharing or unsharing its Share privilege, at any depth, before anything runs (owner
        // 2026-10-30: only playbook administrators do these).
        .. For("Playbook administration (create, clone, share, unshare)", [AiAdmin], "Basic",
            Bff + "Api/Ai/PlaybookEndpoints.cs:27,107,120,176; " + Bff + "Api/Filters/PlaybookAuthorizationFilter.cs:55-75,166,172",
            "prvCreatesprk_analysisplaybook", "prvSharesprk_analysisplaybook"),
        // Editing a playbook (fix round 2 F3-1): the update, canvas save and node create / update / delete / scopes routes ask the caller's
        // Write privilege on the table before anything else (the services write app-only), then ownership of the row (own row: Basic is
        // enough, the table is user-owned).
        .. For("Playbook administration (update, canvas, nodes)", [AiAdmin], "Basic",
            Bff + "Api/Ai/PlaybookEndpoints.cs:41,155; " + Bff + "Api/Ai/NodeEndpoints.cs:34,59,73,89; " + Bff + "Api/Filters/PlaybookAuthorizationFilter.cs:55-75,166-172",
            "prvWritesprk_analysisplaybook"),
        // Cloning also reads the playbook being copied (the playbook-use decision, OwnerOrSharedOrPublic): a public playbook needs no
        // Read; any other is the caller's own Dataverse Read on a user-owned row, which for another owner's playbook is the role depth.
        // Global, as the other rows that read a playbook (analysis from a playbook, analysis run).
        .. For("Playbook administration (clone: read the source playbook)", [AiAdmin], "Global",
            Bff + "Api/Ai/PlaybookEndpoints.cs:177; " + Bff + "Api/Filters/PlaybookAuthorizationFilter.cs:307-330",
            "prvReadsprk_analysisplaybook"),

        // Billing (ebilling-r1 task 089e, owner-approved): removing or previewing a Procedure override asks Read on the Procedure.
        // The route (ProcedureAssignmentEndpoints.cs) comes with ebilling-r1 089e; on this branch the requirement is its task.
        // ebilling-r1 task 121 (D-76, uac-r2 agreement e876f5b6ff) raised it to Global: Procedure rows are written as the application, so
        // the caller's Record-path checks below reach them only at Global.
        .. For("Billing: Procedure override remove / preview", [BillingAdmin], "Global",
            "projects/ebilling-r1/tasks/089-assignment-override-service.poml:40,113 (the route comes with ebilling-r1 089e)", "prvReadsprk_procedure"),
        // Billing (ebilling-r1 task 121, D-76): creating a Procedure asks Create on it; changing one asks the caller's Record-path Write on
        // the row; the record lists (084, EB-D-218) check the caller's Read on every exposed Procedure Version.
        .. For("Billing: Procedure create", [BillingAdmin], "Global",
            Bff + "Api/Finance/BillingAdminAuthorization.cs:107-111", "prvCreatesprk_procedure"),
        .. For("Billing: Procedure change (Record-path Write)", [BillingAdmin], "Global",
            Bff + "Api/Finance/BillingAdminAuthorization.cs:121,334", "prvWritesprk_procedure"),
        .. For("Billing: Procedure Version read (record lists)", [BillingAdmin], "Global",
            Bff + "Services/Finance/Procedures/RecordProcedureReadService.cs:568,783,1114", "prvReadsprk_procedureversion"),
        // Billing (ebilling-r1 ISS-084, #4466, uac-r2 ruling 2026-12-22): the rate card routes ask Create on the three tables, as markers at
        // any depth. The rows are written as the application; nobody holds Write (RateCardRolePrivilegeGuardTests).
        .. For("Billing: rate card template, import and publish", [BillingAdmin], "Basic",
            Bff + "Api/Finance/RateCardImportEndpoints.cs:54-56,94-97,130-134", "prvCreatesprk_ratecard", "prvCreatesprk_ratecardrate", "prvCreatesprk_Timekeeper"),
    ];

    internal enum RoleKind { Base, AddOn, AppUsers }

    /// <summary>A role file's kind. For an add-on: the declared features it exists for (repeated with the add-on alone), the
    /// privileges of those features it is not meant to meet alone, and, when no feature in this matrix is its own, why.</summary>
    internal sealed record RoleClass(string Role, RoleKind Kind, string[] AloneFrom, string[] AloneExcept, string? NotInMatrix);

    private const string NoBffFeature = "No feature in this matrix is its own: ";

    /// <summary>The roles classified <see cref="RoleKind.AppUsers"/>: exactly these, and no more. <see cref="PersonRoles"/> leaves
    /// every AppUsers role out of the person-role set, so what has that kind decides which roles the writer-only rules cover.</summary>
    internal static readonly string[] ExpectedAppUsersRoles = [Writer];

    /// <summary>What is wrong with the AppUsers classification: a role with the kind that is not expected, or an expected role without it.</summary>
    internal static List<string> AppUsersProblems(IReadOnlyList<RoleClass> classes, IReadOnlyCollection<string> expected)
    {
        var actual = classes.Where(c => c.Kind == RoleKind.AppUsers).Select(c => c.Role).ToList();
        var problems = new List<string>();
        problems.AddRange(actual.Where(r => !expected.Contains(r, StringComparer.Ordinal))
            .Select(r => $"{r}: classified AppUsers, which leaves it out of the person-role set; only {string.Join(", ", expected)} may have that kind"));
        problems.AddRange(expected.Where(r => !actual.Contains(r, StringComparer.Ordinal))
            .Select(r => $"{r}: expected to be classified AppUsers, but is not"));
        return problems;
    }

    /// <summary>Every role file under the Roles folder (task 046b). A role file not listed here fails
    /// <see cref="EveryRoleFileIsClassifiedAndEachAddOnIsCheckedAlone"/>, so a new role is classified before it ships.</summary>
    internal static readonly IReadOnlyList<RoleClass> RoleClasses =
    [
        new(Core, RoleKind.Base, [], [], null),
        new(Basic, RoleKind.Base, [], [], null),
        new(Writer, RoleKind.AppUsers, [], [], null),
        // The Office add-in's features: save, version save (G6 put its Write on this role), quick create, and the typed event route
        // the doc names for it. Office To Do is Core-only (owner 2026-11-05).
        new(Office, RoleKind.AddOn,
            ["Office save", "Office version save", "Office quick create (Office Add In User)", "Event (typed route, Office Add In User)"], [], null),
        new(AiUser, RoleKind.AddOn,
            ["Analysis from a playbook (Basic User + AI Analysis User)", "Analysis run (Basic User + AI Analysis User)"], [], null),
        // The Console's Decide lane. The Do lane stays Core-only (owner 2026-11-05): its subjects are events, To Dos and work
        // assignments (src/server/api/Sprk.Bff.Api/Services/Signals/SignalReadService.cs:229-234), so Write on them is not asked
        // of Console User alone.
        new(Console, RoleKind.AddOn, ["Decision commit (Console)", "Decision actions (Console)"],
            ["prvWritesprk_Event", "prvWritesprk_Todo", "prvWritesprk_WorkAssignment"], null),
        // Their feature rows are declared for them alone (the Billing and playbook administration rows above).
        new(BillingAdmin, RoleKind.AddOn, [], [], null),
        new(AiAdmin, RoleKind.AddOn, [], [], null),
        new(OntologyAdmin, RoleKind.AddOn, [], [],
            NoBffFeature + "ontology administration writes run as the user on its own routes, so Dataverse asks each right itself "
            + "(OntologyAdminCallerBoundaryGuardTests); it is also the cleanup role for the writer-only tables: Delete, and Budget Revision Write, never Create or Write on a Signal or Decision Record (MustNotHold)."),
        new("Spaarke Access Administrator", RoleKind.AddOn, [], [],
            NoBffFeature + "contact-organization membership writes, whose privileges ContactOrganizationMembershipWriterGuardTests pins "
            + "against config/contact-organization-membership-role.json."),
        new("Spaarke Reporting Access Admin", RoleKind.AddOn, [], [], NoBffFeature + ReportingByRole),
        new("Spaarke Reporting Access Author", RoleKind.AddOn, [], [], NoBffFeature + ReportingByRole),
        new("Spaarke Reporting Access Viewer", RoleKind.AddOn, [], [], NoBffFeature + ReportingByRole),
        // ebilling-r1 DEF-059: held by the BFF application identity only, never by people. Not AppUsers on purpose: AppUsers leaves a
        // role out of the person-role set, and so out of the writer-only must-not-hold rules, which must keep binding this role (the
        // server writer alone creates Decision Records). Its whole privilege set is pinned by ExactPrivilegeSets.
        // spaarke-data-onboarding-r1 036c, owner D-ON-24 (2026-12-09): held by the configured batch approver team.
        new("Spaarke Onboarding Approver", RoleKind.AddOn, [], [],
            NoBffFeature + "the batch approve route admits a caller by approver-team membership (ImportBatchAuthorizationFilter) and then asks "
            + "only the caller's own Read on the batch (OnboardingApprovalService); every write is app-only. The role adds Read at Basic (User; uac-r2 agreed Basic on the stored file, 2026-12-09) on "
            + "the import batch, its stage runs and its stored report, and no write (scripts/onboarding/Deploy-OnboardingApproverRole.ps1)."),
        new(DecisionRecordReader, RoleKind.AddOn, [], [],
            NoBffFeature + "the BFF reads Decision Records app-only as its own application identity (counted spend, firm findings), "
            + "not as a caller; this role gives that identity the one read, and ExactPrivilegeSets pins it."),
        // admin-monitoring-list-r1 task 002 (FR-18): an add-on for administrators. Its whole privilege set is pinned by ExactPrivilegeSets.
        new(SystemAlertAdmin, RoleKind.AddOn, [], [],
            NoBffFeature + "the holder reads and edits System Alert rows in the model-driven form, so Dataverse asks each right itself "
            + "(projects/admin-monitoring-list-r1/design.md section 5); the BFF writes the rows as the application."),
        // spaarke-ip-module-r1 task 046: the two IP roles join SpaarkeMaster. Both are held with Spaarke Core User; their privileges are
        // the IP tables' record rights (task 014), which scripts/Set-IpPartySchema.ps1 -Verify checks on the live roles.
        new("Spaarke IP User", RoleKind.AddOn, [], [],
            NoBffFeature + "the role is the record rights on the IP tables (Create, Read, Write, Append and AppendTo at Deep on the record "
            + "tables, Read at Global on the reference tables, owner decision DEF-3, 2026-12-08); the matrix declares no IP feature yet."),
        new("Spaarke IP Administrator", RoleKind.AddOn, [], [],
            NoBffFeature + "the IP administration routes admit a caller by holding this role itself "
            + "(src/server/api/Sprk.Bff.Api/Api/Filters/IpAdministratorAuthorizationFilter.cs), not by a privilege asked of the caller; "
            + "its rights are the IP User set."),
    ];

    private const string ReportingByRole =
        "the reporting routes admit a caller by the role itself (src/server/api/Sprk.Bff.Api/Api/Reporting/ReportingAuthorizationFilter.cs), "
        + "not by a privilege asked of the caller.";

    /// <summary>The feature name of a declared feature's rows repeated for an add-on alone.</summary>
    internal static string AloneFeature(string feature, string role) => $"{feature} [{role} alone]";

    /// <summary>The add-ons ruled NOT standalone (owner 2026-11-05): each is not meant to be held alone, so its features are not repeated
    /// with it as the only role. An explicit list, pinned by <see cref="TheStandaloneExceptionsArePinned"/>; every other add-on stays
    /// checked alone. Role to reason.</summary>
    internal static readonly IReadOnlyDictionary<string, string> StandaloneExceptions = new Dictionary<string, string>(StringComparer.Ordinal)
    {
        [Office] = "Ruled not standalone (owner 2026-11-05): not meant to be held alone; a base role is held with it.",
        [AiUser] = "Ruled not standalone (owner 2026-11-05): not meant to be held alone; a base role is held with it.",
        [Console] = "Ruled not standalone (owner 2026-11-05): needs Spaarke Core User.",
    };

    /// <summary>The exception list as the owner ruled it, literal so that adding or dropping an exception fails the pin.</summary>
    internal static readonly string[] ExpectedStandaloneExceptions =
        ["Spaarke Office Add In User", "Spaarke AI Analysis User", "Spaarke Console User"];

    /// <summary>What is wrong with the exception list: a role in it that is not expected, an expected role missing, a role that is not an
    /// add-on with features to repeat, or no reason.</summary>
    internal static List<string> StandaloneExceptionProblems(
        IReadOnlyDictionary<string, string> exceptions, IReadOnlyCollection<string> expected, IReadOnlyList<RoleClass> classes)
    {
        var problems = new List<string>();
        problems.AddRange(exceptions.Keys.Where(r => !expected.Contains(r, StringComparer.Ordinal))
            .Select(r => $"{r}: ruled not standalone in the code, but not in the owner's list ({string.Join(", ", expected)})"));
        problems.AddRange(expected.Where(r => !exceptions.ContainsKey(r)).Select(r => $"{r}: ruled not standalone, but is checked alone"));
        foreach (var (role, reason) in exceptions)
        {
            var c = classes.FirstOrDefault(x => x.Role == role);
            if (c is null || c.Kind != RoleKind.AddOn) problems.Add($"{role}: a standalone exception names a role that is not a classified add-on");
            else if (c.AloneFrom.Length == 0) problems.Add($"{role}: a standalone exception for an add-on with no features to repeat");
            if (string.IsNullOrWhiteSpace(reason)) problems.Add($"{role}: a standalone exception has no reason");
        }

        return problems;
    }

    /// <summary>Each add-on's features repeated with the add-on as the only role (standalone add-ons, owner 2026-11-05), except the add-ons
    /// in <paramref name="exceptions"/>.</summary>
    internal static IEnumerable<Requirement> AloneRows(
        IReadOnlyList<Requirement> declared, IReadOnlyList<RoleClass> classes, IReadOnlyCollection<string> exceptions) =>
        from c in classes
        where c.Kind == RoleKind.AddOn && !exceptions.Contains(c.Role, StringComparer.Ordinal)
        from feature in c.AloneFrom
        from r in declared
        where r.Feature == feature && !c.AloneExcept.Contains(r.Privilege, StringComparer.OrdinalIgnoreCase)
        select r with { Feature = AloneFeature(feature, c.Role), Roles = [c.Role] };

    /// <summary>The declared table plus each add-on's rows alone: what the guard checks.</summary>
    internal static readonly IReadOnlyList<Requirement> Requirements = [.. Declared, .. AloneRows(Declared, RoleClasses, StandaloneExceptions.Keys.ToArray())];

    /// <summary>A rule that no person role holds any of <paramref name="Privileges"/> at any depth, except the roles named. With
    /// <paramref name="Only"/> set, the rule covers just those roles.</summary>
    internal sealed record MustNotHoldRule(string Rule, string[] Privileges, string[] Except, string Evidence, string[]? Only = null);

    /// <summary>Each rule whose <c>Only</c> is set but could never fire: an empty list covers no role, and a role that is both in
    /// <c>Only</c> and in <c>Except</c> is excepted from the very rule that names it (fix round 3 K).</summary>
    internal static List<string> VacuousOnly(IReadOnlyList<MustNotHoldRule> rules) =>
        (from rule in rules
         where rule.Only is not null
         let only = rule.Only!
         let empty = only.Length == 0
         let overlap = only.Intersect(rule.Except, StringComparer.Ordinal).ToArray()
         where empty || overlap.Length > 0
         select $"{rule.Rule}: " + (empty ? "Only is empty, so the rule covers no role" : $"Only and Except both name {string.Join(", ", overlap)}")).ToList();

    /// <summary>What no person role holds (task 046b). A person role is every role file but the app users' role.</summary>
    internal static readonly IReadOnlyList<MustNotHoldRule> MustNotHold =
    [
        // Task 044 (ontology D-204, D-210): Create and Write on a Signal or Decision Record are the rights that can set the core pair,
        // so no person role holds them, with no exception (SignalWriterRoleGuardTests pins the exact allow-list over every role file).
        new("Writer-only tables, Create and Write (owner 2026-11-05; ontology D-204, D-210): no person role creates or writes a Signal "
            + "or Decision Record, with no exception",
            [
                "prvCreatesprk_Signal", "prvWritesprk_Signal",
                "prvCreatesprk_DecisionRecord", "prvWritesprk_DecisionRecord",
            ],
            [],
            "projects/field-mapping-server-write-path-r1/notes/decisions.md:830; docs/architecture/DATAVERSE-WRITE-PATH-ARCHITECTURE.md:186"),
        new("Writer-only tables, cleanup (owner 2026-11-05; ontology D-160, D-204): no person role deletes a Signal or Decision Record, "
            + "or writes or deletes a Budget Revision; Spaarke Ontology Administrator is the designated cleanup role",
            [
                "prvDeletesprk_Signal", "prvDeletesprk_DecisionRecord",
                "prvWritesprk_BudgetRevision", "prvDeletesprk_BudgetRevision",
            ],
            [OntologyAdmin],
            "projects/field-mapping-server-write-path-r1/notes/decisions.md:830; docs/architecture/DATAVERSE-WRITE-PATH-ARCHITECTURE.md:186"),
        // Fix round 2 (owner 2026-11-05, decisions.md:836): the cleanup role writes and deletes a Budget Revision but does not create one.
        new("Budget Revision create: only the writer creates one; the cleanup role writes and deletes (owner 2026-11-05)",
            ["prvCreatesprk_BudgetRevision"], [],
            "projects/field-mapping-server-write-path-r1/notes/decisions.md:836; docs/architecture/DATAVERSE-WRITE-PATH-ARCHITECTURE.md:186"),
        // R2 (Basic User: no AppendTo on sprk_reportcard) was not applied in 046b. Task 046c covers it and every other non-Read privilege
        // on a Spaarke table: Basic User is read-only there (BasicUserIsReadOnlyOnSpaarkeTables), so there is no rule here for it.
        new("Invoice line (sprk_billingevent) create: none, by design (BFF-written, ebilling D-18)",
            ["prvCreatesprk_BillingEvent"], [], "projects/ebilling-r1/notes/decisions-log.md:24"),
        // #3245 (owner 2026-11-26): the BFF sets a record's owner as the app (D-11), so a person role's own Assign has no product use;
        // its only effect is a hand reassignment off the team owner, which the reconciler reports but does not move back. The kept
        // Assign grants are AI Analysis Admin (admin-trusted, UAC rounds 124/127), Core User on sprk_Event (the rule below) and the
        // Ontology Administrator's Signal Assign (ontology D-160, kept by the owner); the writer's are not person-role grants.
        new("Assign on Spaarke tables: no person role reassigns these records by hand; the BFF sets owners as the app (#3245, owner 2026-11-26)",
            [
                "prvAssignsprk_Agreement", "prvAssignsprk_analysis", "prvAssignsprk_billingexport", "prvAssignsprk_Budget",
                "prvAssignsprk_Communication", "prvAssignsprk_CommunicationAccount", "prvAssignsprk_CommunicationAttachment",
                "prvAssignsprk_CommunicationChannelRef", "prvAssignsprk_CommunicationParticipant", "prvAssignsprk_CommunicationThread",
                "prvAssignsprk_Document", "prvAssignsprk_externalidentifier", "prvAssignsprk_Invoice", "prvAssignsprk_invoiceapproval",
                "prvAssignsprk_invoicesubmission", "prvAssignsprk_KPIAssessment", "prvAssignsprk_Matter", "prvAssignsprk_Memo",
                "prvAssignsprk_NavItem", "prvAssignsprk_notificationoutbox", "prvAssignsprk_Project", "prvAssignsprk_Report",
                "prvAssignsprk_ServiceRequest", "prvAssignsprk_Todo", "prvAssignsprk_WorkAssignment",
                "prvAssignsprk_AttachmentArtifact", "prvAssignsprk_EmailArtifact", "prvAssignsprk_ProcessingJob",
                "prvAssignsprk_analysischatmessage", "prvAssignsprk_analysisemailmetadata", "prvAssignsprk_analysisworkingversion",
            ],
            [AiAdmin],
            "projects/unified-access-control-r2/notes/assign-privilege-audit-2026-11-26.md"),
        // The one person-role Assign with a product use: naming someone else as a communication task's owner asks the caller's
        // Assign on sprk_event (CommunicationRecordAuthorizationFilter.AuthorizeTaskCreateAsync). Core User carries it.
        new("Assign on sprk_event: Core User only, for the communication create-task routes (#3245, owner 2026-11-26)",
            ["prvAssignsprk_Event"], [Core],
            "src/server/api/Sprk.Bff.Api/Api/Filters/CommunicationRecordAuthorizationFilter.cs:721; "
            + "projects/unified-access-control-r2/notes/assign-privilege-audit-2026-11-26.md"),
        // #4013 (uac-r2 2026-12-09): the AI run and chat tables are read and written by the BFF as the app only, and no client reads
        // them, so no person role holds any privilege on them (removals gap APPONLY-AI-4013). AppOnlyAiTableRoleGuardTests pins the
        // same 32 names over every role file.
        new("App-only AI tables (sprk_playbookrun, sprk_playbooknoderun, sprk_AIChatMessage, sprk_AIChatSummary): no person role holds "
            + "any privilege; the BFF reads and writes them as the app (#4013, uac-r2 2026-12-09)",
            [.. AppOnlyAiTableRoleGuardTests.AppOnlyTablePrivileges], [],
            "tests/Spaarke.ArchTests/AppOnlyAiTableRoleGuardTests.cs"),
        // #4025 (uac-r2 2026-12-09): processing job rows are written by the BFF as the app only; end users keep Read (removals gap
        // PROCESSINGJOB-4025). Assign is in the Assign rule above; ProcessingJobRoleGuardTests pins all seven non-Read names.
        new("Processing job (sprk_processingjob) Create, Write, Delete, Share, Append and AppendTo: no person role; the BFF writes the rows "
            + "as the app and end users keep Read (#4025, uac-r2 2026-12-09)",
            [
                "prvCreatesprk_ProcessingJob", "prvWritesprk_ProcessingJob", "prvDeletesprk_ProcessingJob",
                "prvSharesprk_ProcessingJob", "prvAppendsprk_ProcessingJob", "prvAppendTosprk_ProcessingJob",
            ],
            [],
            "tests/Spaarke.ArchTests/ProcessingJobRoleGuardTests.cs"),
        // #4168: notification outbox rows are written by the BFF as the app only (removals gap NOTIFICATIONOUTBOX-4168), so no person
        // role holds a write on the table, with no exception (Assign is also in the Assign rule above, which excepts AI Analysis Admin).
        new("Notification outbox (sprk_notificationoutbox) Create, Write, Delete, Append, AppendTo, Assign and Share: no person role; "
            + "the BFF writes the rows as the app (#4168)",
            [
                "prvCreatesprk_notificationoutbox", "prvWritesprk_notificationoutbox", "prvDeletesprk_notificationoutbox",
                "prvAppendsprk_notificationoutbox", "prvAppendTosprk_notificationoutbox", "prvAssignsprk_notificationoutbox",
                "prvSharesprk_notificationoutbox",
            ],
            [],
            "src/server/api/Sprk.Bff.Api/Services/Notifications/OutboxService.cs"),
        // #4177 (uac-r2 ruling 2): Read on the outbox is no longer limited to Core User. OutboxService sets the recipient as the row's
        // owner, and Dataverse refuses an owner with no Read on the table, so each role that receives notices holds Read, never above
        // Basic (MustNotExceed below, over every person role).
    ];

    /// <summary>A rule that the named roles hold <paramref name="Privileges"/> at no more than <paramref name="MaxDepth"/> (a ceiling;
    /// holding less, or not at all, passes: the requirement rows ask for the floor).</summary>
    internal sealed record MustNotExceedRule(string Rule, string[] Privileges, string MaxDepth, string[] Roles, string Evidence);

    /// <summary>Every classified role but the app users' role: the person roles a rule over "no person role" covers (#4177). A role file
    /// that is not classified fails <see cref="EveryRoleFileIsClassifiedAndEachAddOnIsCheckedAlone"/>, so this list cannot miss one.
    /// Declared before <see cref="MustNotExceed"/>, which reads it: static fields initialize in textual order.</summary>
    internal static readonly string[] PersonRoleNames =
        RoleClasses.Where(c => c.Kind != RoleKind.AppUsers).Select(c => c.Role).ToArray();

    /// <summary>The depth ceilings (task 046b, K2).</summary>
    internal static readonly IReadOnlyList<MustNotExceedRule> MustNotExceed =
    [
        // Thread privacy for Direct threads is by ownership and share; this Read stays at Basic.
        new("Thread Read stays at Basic: record threads are read through the record's team, Direct threads are private by ownership and share",
            ["prvReadsprk_CommunicationThread"], "Basic", [Core, Basic],
            "docs/architecture/DATAVERSE-WRITE-PATH-ARCHITECTURE.md:180; " + Bff + "Services/Communication/CommunicationThreadReadService.cs:1260-1275"),
        // #4168, #4177 (uac-r2 ruling 2): Read Basic is what the recipient needs to own the row; deeper would let a user read other
        // users' notices. The ceiling binds EVERY person role but Core User, not only the roles that hold the Read today.
        new("Notification outbox Read stays at Basic: Read Basic is required for the recipient to own the row, and only Core User reads "
            + "its unit's notices (#4168, #4177)",
            ["prvReadsprk_notificationoutbox"], "Basic", PersonRoleNames.Where(r => r != Core).ToArray(),
            Bff + "Services/Notifications/OutboxService.cs"),
        // Owner decision 2026-12-17: Core User keeps Read at Deep (its business unit and the units below it), so core users read and
        // reply to the notices of their unit. Replies are sprk_communication rows, and only the BFF writes the outbox (the writes stay
        // forbidden on every person role: MustNotHold), so this ceiling is Deep, not Basic. Global fails; the expectations files pin the
        // exact depth (NotificationOutboxReadExpectationProblems).
        new("Notification outbox Read stays at Deep for Core User: core users read their unit's notices (owner decision 2026-12-17)",
            ["prvReadsprk_notificationoutbox"], "Deep", [Core],
            Bff + "Services/Notifications/OutboxService.cs"),
    ];

    /// <summary>Each (role, privilege) of a rule's roles that is held deeper than the rule's ceiling (an unknown level counts as deeper).</summary>
    internal static List<string> ExceededDepth(IReadOnlyDictionary<string, IReadOnlyDictionary<string, string>> personRoles, IReadOnlyList<MustNotExceedRule> rules) =>
        (from rule in rules
         from role in rule.Roles
         where personRoles.ContainsKey(role)
         from privilege in rule.Privileges
         where personRoles[role].TryGetValue(privilege, out var held) && (Rank(held) < 0 || Rank(held) > Rank(rule.MaxDepth))
         select $"{role}: {privilege} at {personRoles[role][privilege]} exceeds {rule.MaxDepth} — {rule.Rule}").ToList();

    /// <summary>The ratchet: today's gaps (tasks 046 and 046b), each with the change it waits on. Remove an entry when its change
    /// lands. G1, G2 and G4-G8 were applied to the role files by task 046b (owner rulings 2026-11-05); G10 was withdrawn (no role
    /// change: invoice-line Signals are decided in the invoice review, #2572); G9 and the standalone gaps of Office Add In User, AI
    /// Analysis User and Console User are not gaps (those three are ruled not standalone, <see cref="StandaloneExceptions"/>).</summary>
    internal static readonly IReadOnlyList<KnownGap> KnownGaps =
    [
        new("Office save (Basic User)", "prvAppendToContact", "Basic",
            "G3. Accepted, not applied (owner 2026-11-05): Spaarke Basic User is unchanged; Office Add In User carries it (G4)."),

        // G11 and G12 (fix round 3; the final round adds Append on sprk_communication to G12): the communication send / reply and re-file rows
        // for Basic User. Owner ruled 2026-11-06 (decisions.md, "Communication send, reply and re-file need Core User"): not granted. Basic
        // User is not raised; these features need Core User. The entries stay as the ratchet baseline, so a change to them is deliberate.
        new("Communication send / reply (Basic User)", "prvAppendTosprk_ServiceRequest", "none", CommunicationBasicWait("G11")),
        new("Communication send / reply (Basic User)", "prvAppendTosprk_Budget", "none", CommunicationBasicWait("G11")),
        new("Communication send / reply (Basic User)", "prvAppendToAccount", "Basic", CommunicationBasicWait("G11")),
        new("Communication send / reply (Basic User)", "prvAppendToContact", "Basic", CommunicationBasicWait("G11")),
        new("Communication send / reply (Basic User)", "prvReadsprk_Communication", "Basic", CommunicationBasicWait("G11")),
        new("Communication re-file (Basic User)", "prvWritesprk_Communication", "none", CommunicationBasicWait("G12")),
        new("Communication re-file (Basic User)", "prvReadsprk_Communication", "Basic", CommunicationBasicWait("G12")),
        new("Communication re-file (Basic User)", "prvAppendsprk_Communication", "none", CommunicationBasicWait("G12")),
        new("Communication re-file (Basic User)", "prvAppendTosprk_ServiceRequest", "none", CommunicationBasicWait("G12")),
        new("Communication re-file (Basic User)", "prvAppendTosprk_Budget", "none", CommunicationBasicWait("G12")),
        new("Communication re-file (Basic User)", "prvAppendToAccount", "Basic", CommunicationBasicWait("G12")),
        new("Communication re-file (Basic User)", "prvAppendToContact", "Basic", CommunicationBasicWait("G12")),
        // Task 046c: Basic User is read-only on Spaarke tables (owner 2026-11-06), so it holds no AppendTo on a Spaarke regarding table.
        .. new[] { "Communication send / reply (Basic User)", "Communication re-file (Basic User)" }.SelectMany(feature =>
            new[]
            {
                "prvAppendTosprk_Matter", "prvAppendTosprk_Project", "prvAppendTosprk_Invoice", "prvAppendTosprk_WorkAssignment",
                "prvAppendTosprk_Event", "prvAppendTosprk_ReportCard", "prvAppendTosprk_analysis", "prvAppendTosprk_Organization",
            }.Select(p => new KnownGap(feature, p, "none", CommunicationBasicWait(feature.StartsWith("Communication send", StringComparison.Ordinal) ? "G11" : "G12")))),

        // G14-G16 (task 046c): with Basic User read-only on Spaarke tables, these rows lose a privilege that no other role of their set
        // holds. Owner ruled (2026-11-06): the features require Core User, as 046b ruled for the add-ons (StandaloneExceptions); no
        // privilege is added to Office Add In User or AI Analysis User. Core User meets each of these features.
        new("Event (typed route, Office Add In User)", "prvAppendTosprk_RecordType_Ref", "none", RequiresCoreUser("G14")),
        new("Event (typed route, Office Add In User)", "prvAppendTosprk_analysis", "none", RequiresCoreUser("G14")),
        new("Office quick create (Office Add In User)", "prvAppendTosprk_RecordType_Ref", "none", RequiresCoreUser("G14")),
        new("Analysis from a playbook (Basic User + AI Analysis User)", "prvAppendTosprk_Document", "none", RequiresCoreUser("G15")),
        new("Analysis agreement type (Basic User + AI Analysis User)", "prvAppendTosprk_AgreementType", "none", RequiresCoreUser("G15")),
        .. new[] { "prvAppendTosprk_Matter", "prvAppendTosprk_Project", "prvAppendTosprk_Invoice", "prvAppendTosprk_WorkAssignment", "prvAppendTosprk_Event", "prvAppendTosprk_Todo" }
            .Select(p => new KnownGap("Office save (Basic User)", p, "none", RequiresCoreUser("G16"))),
    ];

    private static string CommunicationBasicWait(string gap) =>
        $"{gap}. Owner ruled: not granted (Core User required), 2026-11-06: Spaarke Basic User holds less than the depth the communication route asks of the caller and is not raised.";

    private static string RequiresCoreUser(string gap) =>
        $"{gap}. Owner ruled: not granted (Core User required), 2026-11-06: Basic User is read-only on Spaarke tables (task 046c) and the add-ons are not given the privilege.";

    private static readonly string[] DepthOrder = ["Basic", "Local", "Deep", "Global"];

    /// <summary>Every <c>Roles</c> folder under here is scanned for the person-role set, as <see cref="ProcedureRolePrivilegeGuardTests"/> does.</summary>
    private static string SolutionsDirectory => Path.Combine(SourceScan.RepoRoot, "src", "dataverse", "solutions");

    private static string RolesDirectory => Path.Combine(SourceScan.RepoRoot, "src", "dataverse", "solutions", "SpaarkeMaster", "Roles");

    [Fact(DisplayName = "046: every feature's required privileges are held by the roles meant for it, or the gap is in the ratchet baseline")]
    public void FeatureRequirementsAreHeldByTheirRoles()
    {
        var roles = LoadRoles(RolesDirectory, Requirements.SelectMany(r => r.Roles));
        var (unlisted, stale, changed) = Ratchet(Gaps(Requirements, roles), KnownGaps);

        Assert.True(unlisted.Count == 0,
            "A role meant for a feature lacks a privilege the feature's code asks of the caller (task 046 feature permission matrix). "
            + "Propose the role change to unified-access-control-r2 (it applies role changes with the owner's go), or correct the "
            + "declared row with its code evidence:\n  " + string.Join("\n  ", unlisted));
        Assert.True(changed.Count == 0,
            "A known gap's held depth is not the depth the ratchet baseline records (the gap got worse, narrowed without closing, or "
            + "the baseline is wrong). Correct the role file, or update the KnownGaps entry and the doc's gap table:\n  "
            + string.Join("\n  ", changed));
        Assert.True(stale.Count == 0,
            "A ratchet baseline entry no longer reproduces (the role now holds the privilege, or the row changed) — remove it from "
            + "KnownGaps:\n  " + string.Join("\n  ", stale));
    }

    [Fact(DisplayName = "046 ratchet controls: a gap not in the baseline is unlisted; a baseline entry with no gap is stale; a listed gap is neither")]
    public void RatchetReportsUnlistedAndStale()
    {
        var found = new List<Gap>
        {
            new("F-listed", "prvA", "Basic", "none", ["R"]),
            new("F-new", "prvB", "Deep", "Basic", ["R"]),
        };
        var baseline = new KnownGap[] { new("F-listed", "PRVA", "NONE", "x"), new("F-fixed", "prvC", "none", "x") };

        var (unlisted, stale, changed) = Ratchet(found, baseline);

        Assert.Equal(new[] { "F-new: prvB at Deep or deeper in [R] — held: Basic" }, unlisted);
        Assert.Equal(new[] { "F-fixed: prvC" }, stale);
        Assert.Empty(changed); // the listed gap's held depth matches (other casing)
    }

    [Fact(DisplayName = "046 ratchet must-fire (K1): a listed gap whose held depth differs from the baseline — worse, narrower, or a bogus level — is reported")]
    public void RatchetFiresOnAChangedHeldDepth()
    {
        var found = new List<Gap>
        {
            new("F-worse", "prvA", "Deep", "none", ["R"]),     // baseline says Basic: the grant was removed
            new("F-narrower", "prvB", "Global", "Deep", ["R"]), // baseline says Basic: deeper, still short of Global
            new("F-bogus", "prvC", "Deep", "Basic", ["R"]),     // baseline names a level that does not exist
            new("F-same", "prvD", "Deep", "Basic", ["R"]),      // must-not-fire: held as recorded
        };
        var baseline = new KnownGap[]
        {
            new("F-worse", "prvA", "Basic", "x"), new("F-narrower", "prvB", "Basic", "x"), new("F-bogus", "prvC", "Deeep", "x"),
            new("F-same", "prvD", "basic", "x"),
        };

        var (unlisted, stale, changed) = Ratchet(found, baseline);

        Assert.Empty(unlisted);
        Assert.Empty(stale);
        Assert.Equal(
            new[] { "F-worse: prvA — held: none, baseline: Basic", "F-narrower: prvB — held: Deep, baseline: Basic", "F-bogus: prvC — held: Basic, baseline: Deeep" },
            changed);
    }

    [Fact(DisplayName = "046 ratchet must-fire (K1): a seeded copy of Spaarke Basic User with G3's partial grant removed reports G3's held depth as changed")]
    public void RatchetFiresOnASeededRoleFileWhoseGapGotWorse()
    {
        var dir = Path.Combine(Path.GetTempPath(), "sprk-feature-roles-" + Guid.NewGuid().ToString("N"));
        try
        {
            Directory.CreateDirectory(dir);
            var doc = XDocument.Parse(File.ReadAllText(Path.Combine(RolesDirectory, Basic + ".xml")));
            doc.Descendants().Where(e => e.Name.LocalName == "RolePrivilege"
                                         && Same((string?)e.Attribute("name") ?? "", "prvAppendToContact")).Remove();
            doc.Save(Path.Combine(dir, Basic + ".xml"));

            var rows = Requirements.Where(r => r.Feature == "Office save (Basic User)").ToArray();
            var (unlisted, _, changed) = Ratchet(Gaps(rows, LoadRoles(dir, rows.SelectMany(r => r.Roles))), KnownGaps);

            Assert.Empty(unlisted);
            Assert.Equal(new[] { "Office save (Basic User): prvAppendToContact — held: none, baseline: Basic" }, changed);
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }

    /// <summary>The gaps the baseline does not list, the baseline entries no gap reproduces, and the listed gaps whose held depth is
    /// not the baseline's.</summary>
    internal static (List<string> Unlisted, List<string> Stale, List<string> Changed) Ratchet(IReadOnlyList<Gap> found, IReadOnlyList<KnownGap> baseline)
    {
        KnownGap? Listed(Gap g) => baseline.FirstOrDefault(k => k.Feature == g.Feature && Same(k.Privilege, g.Privilege));
        return (
            found.Where(g => Listed(g) is null).Select(g => g.Describe()).ToList(),
            baseline.Where(k => !found.Any(g => g.Feature == k.Feature && Same(k.Privilege, g.Privilege))).Select(k => $"{k.Feature}: {k.Privilege}").ToList(),
            found.Where(g => Listed(g) is { } k && !Same(k.Held, g.Held))
                .Select(g => $"{g.Feature}: {g.Privilege} — held: {g.Held}, baseline: {Listed(g)!.Held}").ToList());
    }

    [Fact(DisplayName = "046: the declared table and the baseline are well formed (known roles and depths, evidence in the repo, no duplicate, every gap has a row)")]
    public void DeclaredTableIsWellFormed()
    {
        Assert.All(Requirements, r =>
        {
            Assert.Contains(r.MinDepth, DepthOrder);
            Assert.NotEmpty(r.Roles);
            Assert.StartsWith("prv", r.Privilege, StringComparison.Ordinal);
            Assert.Matches(@":\d", r.Evidence); // file:line
        });
        var missingEvidence = Requirements.SelectMany(r => MissingEvidencePaths(r.Evidence, SourceScan.RepoRoot).Select(p => $"{r.Feature} / {r.Privilege}: {p}"))
            .Distinct().ToArray();
        Assert.True(missingEvidence.Length == 0,
            "A row's evidence names a file that is not in the repo (renamed, moved, or on another branch):\n  " + string.Join("\n  ", missingEvidence));
        var duplicates = Requirements.GroupBy(r => (r.Feature, r.Privilege.ToLowerInvariant())).Where(g => g.Count() > 1).Select(g => g.Key).ToArray();
        Assert.Empty(duplicates);
        Assert.All(KnownGaps, k =>
        {
            var row = Assert.Single(Requirements, r => r.Feature == k.Feature && Same(r.Privilege, k.Privilege));
            Assert.False(string.IsNullOrWhiteSpace(k.WaitsOn));
            Assert.True(Same(k.Held, "none") || Rank(k.Held) >= 0, $"{k.Feature}: {k.Privilege} — baseline held '{k.Held}' is not a depth or 'none'.");
            Assert.True(Rank(k.Held) < Rank(row.MinDepth), $"{k.Feature}: {k.Privilege} — baseline held '{k.Held}' meets the row's {row.MinDepth}: no gap.");
        });
        Assert.Equal(KnownGaps.Count, KnownGaps.Select(k => (k.Feature, k.Privilege.ToLowerInvariant())).Distinct().Count());
    }

    [Fact(DisplayName = "046 evidence controls (K2): a path not in the repo or a segment with no path is reported; a path in the repo is not")]
    public void EvidencePathCheckFires()
    {
        var root = Path.Combine(Path.GetTempPath(), "sprk-feature-evidence-" + Guid.NewGuid().ToString("N"));
        try
        {
            Directory.CreateDirectory(Path.Combine(root, "src", "a"));
            File.WriteAllText(Path.Combine(root, "src", "a", "Present.cs"), "");

            Assert.Empty(MissingEvidencePaths("src/a/Present.cs:1-2; src/a/Present.cs:9 (note: with a colon)", root)); // must-not-fire
            Assert.Equal(new[] { "src/a/Gone.cs" }, MissingEvidencePaths("src/a/Present.cs:1; src/a/Gone.cs:4", root));  // must-fire
            Assert.Equal(new[] { "(no path)" }, MissingEvidencePaths("src/a/Present.cs:1; :12", root));                 // must-fire
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }

        // Seeded drift against the real repo: evidence naming a file that exists on no branch is reported. (The seed used to be
        // ProcedureAssignmentEndpoints.cs, absent on master but present once ebilling-r1 merges, so the seed now names a file that never exists.)
        Assert.Equal(new[] { Bff + "Api/Finance/SeededDriftNoSuchEndpoints.cs" },
            MissingEvidencePaths(Bff + "Api/Finance/SeededDriftNoSuchEndpoints.cs:114-133,310-380", SourceScan.RepoRoot));
    }

    /// <summary>Each "; "-separated evidence segment starts with a repo-relative path (up to its first ':', ' ' or '('); the paths that
    /// do not exist under <paramref name="root"/>, and "(no path)" for a segment that names none.</summary>
    internal static List<string> MissingEvidencePaths(string evidence, string root) =>
        evidence.Split(';', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries)
            .Select(segment => segment[..IndexOfAnyOrLength(segment, ':', ' ', '(')])
            .Where(path => path.Length == 0 || !File.Exists(Path.Combine(root, path.Replace('/', Path.DirectorySeparatorChar))))
            .Select(path => path.Length == 0 ? "(no path)" : path)
            .Distinct()
            .ToList();

    private static int IndexOfAnyOrLength(string s, params char[] chars) => s.IndexOfAny(chars) is var i and >= 0 ? i : s.Length;

    [Fact(DisplayName = "046 must-fire: a role missing a required privilege, holding it below the declared depth, or a new feature row whose role lacks it, is a gap")]
    public void GuardFires()
    {
        var roles = new Dictionary<string, IReadOnlyDictionary<string, string>>
        {
            ["R1"] = Privileges(("prvCreatesprk_Matter", "Deep"), ("prvAppendToContact", "Basic")),
        };
        var requirements = new Requirement[]
        {
            new("F-missing", ["R1"], "prvAppendsprk_Matter", "Basic", "x.cs:1"),       // missing
            new("F-shallow", ["R1"], "prvAppendToContact", "Deep", "x.cs:2"),         // held below depth
            new("F-new", ["R1"], "prvCreatesprk_ReportCard", "Basic", "x.cs:3"),     // a seeded new feature row
        };

        var found = Gaps(requirements, roles);

        Assert.Equal(new[] { "F-missing", "F-new", "F-shallow" }, found.Select(g => g.Feature).Order(StringComparer.Ordinal));
        Assert.Contains(found, g => g.Feature == "F-shallow" && g.Describe().Contains("Basic", StringComparison.Ordinal));
    }

    [Fact(DisplayName = "046 must-fire: a source role file with a required privilege removed is reported (seeded copy of Spaarke Core User)")]
    public void GuardFiresOnASeededRoleFile()
    {
        var dir = Path.Combine(Path.GetTempPath(), "sprk-feature-roles-" + Guid.NewGuid().ToString("N"));
        try
        {
            Directory.CreateDirectory(dir);
            var doc = XDocument.Parse(File.ReadAllText(Path.Combine(RolesDirectory, Core + ".xml")));
            doc.Descendants().Where(e => e.Name.LocalName == "RolePrivilege"
                                         && Same((string?)e.Attribute("name") ?? "", "prvCreatesprk_Matter")).Remove();
            doc.Save(Path.Combine(dir, Core + ".xml"));

            var rows = Requirements.Where(r => r.Feature == "Matter wizard").ToArray();
            var found = Gaps(rows, LoadRoles(dir, rows.SelectMany(r => r.Roles)));

            Assert.Equal(new[] { "Matter wizard: prvCreatesprk_Matter" }, found.Select(g => $"{g.Feature}: {g.Privilege}"));
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }

    [Fact(DisplayName = "046 must-not-fire: held at the declared depth or deeper, held by another role of the set, and a privilege no feature declares")]
    public void GuardDoesNotFire()
    {
        var roles = new Dictionary<string, IReadOnlyDictionary<string, string>>
        {
            ["Base"] = Privileges(("PRVAPPENDTOCONTACT", "Deep"), ("prvDeletesprk_Matter", "Global")),
            ["AddOn"] = Privileges(("prvAppendTosprk_EventType_Ref", "Global")),
        };
        var requirements = new Requirement[]
        {
            new("F-equal", ["Base"], "prvAppendToContact", "Deep", "x.cs:1"),             // exact depth, other casing
            new("F-deeper", ["AddOn"], "prvAppendTosprk_EventType_Ref", "Deep", "x.cs:2"), // deeper than declared
            new("F-union", ["Base", "AddOn"], "prvAppendTosprk_EventType_Ref", "Global", "x.cs:3"), // another role of the set
        };

        Assert.Empty(Gaps(requirements, roles)); // prvDeletesprk_Matter is declared by no row and is not reported
    }

    [Fact(DisplayName = "046 controls: a missing, unparsable or empty role file fails the load")]
    public void RoleFileLoadFailsClosed()
    {
        var dir = Path.Combine(Path.GetTempPath(), "sprk-feature-roles-" + Guid.NewGuid().ToString("N"));
        try
        {
            Directory.CreateDirectory(dir);
            File.WriteAllText(Path.Combine(dir, "Unparsable.xml"), "<Role name=\"Unparsable\"><RolePrivileges>");
            File.WriteAllText(Path.Combine(dir, "Empty.xml"), "<Role name=\"Empty\"><RolePrivileges /></Role>");
            File.WriteAllText(Path.Combine(dir, "Renamed.xml"), "<Role name=\"Other\"><RolePrivileges><RolePrivilege name=\"prvReadContact\" level=\"Deep\" /></RolePrivileges></Role>");

            Assert.Contains("missing", Assert.Throws<InvalidOperationException>(() => LoadRoles(dir, ["Missing"])).Message, StringComparison.Ordinal);
            Assert.Contains("unparsable", Assert.Throws<InvalidOperationException>(() => LoadRoles(dir, ["Unparsable"])).Message, StringComparison.Ordinal);
            Assert.Contains("no privileges", Assert.Throws<InvalidOperationException>(() => LoadRoles(dir, ["Empty"])).Message, StringComparison.Ordinal);
            Assert.Contains("names role", Assert.Throws<InvalidOperationException>(() => LoadRoles(dir, ["Renamed"])).Message, StringComparison.Ordinal);
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }

    // ── Standalone add-ons (task 046b) ──────────────────────────────────────────────────────────────────────────────────

    [Fact(DisplayName = "046b: every role file is classified, and each add-on is checked alone against its features or says why none is in the matrix")]
    public void EveryRoleFileIsClassifiedAndEachAddOnIsCheckedAlone()
    {
        var files = RoleFileNames(RolesDirectory);
        Assert.True(files.Count >= 14, $"Found only {files.Count} role files under {RolesDirectory} (expected >= 14).");
        _ = LoadRoles(RolesDirectory, files); // each file parses, holds privileges and names its own role

        var problems = ClassificationProblems(files, RoleClasses, Declared, Requirements, StandaloneExceptions.Keys.ToArray());
        problems.AddRange(StandaloneExceptionProblems(StandaloneExceptions, ExpectedStandaloneExceptions, RoleClasses));
        Assert.True(problems.Count == 0,
            "Classify every role file in RoleClasses (base, add-on or the app users' role). An add-on may be held without a base role "
            + "(owner, 2026-11-05), so it names the declared features it exists for (checked with it alone) or says why no feature in "
            + "this matrix is its own:\n  " + string.Join("\n  ", problems));
    }

    [Fact(DisplayName = "046b fix round 1: the AppUsers role set is exactly {Spaarke Ontology Service}; any other role marked AppUsers, or that role marked otherwise, fails")]
    public void TheAppUsersSetIsPinned()
    {
        Assert.Equal(new[] { "Spaarke Ontology Service" }, ExpectedAppUsersRoles); // the pin itself is literal
        Assert.Empty(AppUsersProblems(RoleClasses, ExpectedAppUsersRoles)); // must-not-fire: the real set

        // must-fire: another role marked AppUsers (it would drop out of every must-not-hold rule)
        var seeded = RoleClasses.Select(c => c.Role == Console ? c with { Kind = RoleKind.AppUsers } : c).ToList();
        Assert.Equal(
            new[] { $"{Console}: classified AppUsers, which leaves it out of the person-role set; only {Writer} may have that kind" },
            AppUsersProblems(seeded, ExpectedAppUsersRoles));

        // must-fire: the expected role no longer has the kind
        var dropped = RoleClasses.Select(c => c.Role == Writer ? c with { Kind = RoleKind.AddOn } : c).ToList();
        Assert.Equal(new[] { $"{Writer}: expected to be classified AppUsers, but is not" }, AppUsersProblems(dropped, ExpectedAppUsersRoles));
    }

    [Fact(DisplayName = "046b classification controls: an unclassified role file, a classified role with no file, an add-on with no row alone and no reason, a stale feature or exception are reported; the real set is not")]
    public void ClassificationCheckFires()
    {
        var declared = new Requirement[]
        {
            new("F-base", ["B"], "prvA", "Basic", "x.cs:1"),
            new("F-base", ["B"], "prvB", "Basic", "x.cs:2"),
        };
        var classes = new RoleClass[]
        {
            new("B", RoleKind.Base, [], [], null),
            new("A1", RoleKind.AddOn, ["F-base"], ["prvB"], null),            // must-not-fire: checked alone, a live exception
            new("A2", RoleKind.AddOn, [], [], null),                         // must-fire: no row alone, no reason
            new("A3", RoleKind.AddOn, ["F-gone"], [], null),                 // must-fire: names a feature no row has
            new("A4", RoleKind.AddOn, ["F-base"], ["prvZ"], null),            // must-fire: an exception no row of its features asks
            new("A5", RoleKind.AddOn, [], [], "no feature of its own"),      // must-not-fire: says why
            new("Gone", RoleKind.AddOn, [], [], "x"),                        // must-fire: no file
        };
        var all = declared.Concat(AloneRows(declared, classes, [])).ToArray();

        var problems = ClassificationProblems(["B", "A1", "A2", "A3", "A4", "A5", "New"], classes, declared, all, []);

        Assert.Equal(
            new[]
            {
                "New: role file not classified in RoleClasses",
                "Gone: classified, but no role file defines it",
                "A2: add-on with no feature row alone and no NotInMatrix reason",
                "A3: AloneFrom names 'F-gone', which no declared row has",
                "A3: add-on with no feature row alone and no NotInMatrix reason",
                "A4: AloneExcept names prvZ, which none of its AloneFrom features asks",
            },
            problems);
        Assert.Single(all, r => r.Feature == AloneFeature("F-base", "A1")); // prvB is excepted for A1
        Assert.Empty(ClassificationProblems(RoleFileNames(RolesDirectory), RoleClasses, Declared, Requirements, StandaloneExceptions.Keys.ToArray())); // must-not-fire

        // A ruled exception is not checked alone, and needs no row alone and no NotInMatrix reason (A1 as an exception).
        var excepted = new RoleClass[] { new("B", RoleKind.Base, [], [], null), new("A1", RoleKind.AddOn, ["F-base"], [], null) };
        Assert.Empty(AloneRows(declared, excepted, ["A1"]));
        Assert.Empty(ClassificationProblems(["B", "A1"], excepted, declared, declared, ["A1"]));
        Assert.NotEmpty(AloneRows(declared, excepted, [])); // must-fire: without the exception the rows alone are there
    }

    [Fact(DisplayName = "046b fix round 2: the add-ons ruled not standalone are exactly Office Add In User, AI Analysis User and Console User; any other, or one dropped, fails")]
    public void TheStandaloneExceptionsArePinned()
    {
        Assert.Equal(new[] { "Spaarke Office Add In User", "Spaarke AI Analysis User", "Spaarke Console User" }, ExpectedStandaloneExceptions); // the pin is literal
        Assert.Empty(StandaloneExceptionProblems(StandaloneExceptions, ExpectedStandaloneExceptions, RoleClasses)); // must-not-fire: the real list

        // must-fire: another add-on added to the list (it would escape the alone check)
        var more = new Dictionary<string, string>(StandaloneExceptions) { [BillingAdmin] = "x" };
        Assert.Contains(StandaloneExceptionProblems(more, ExpectedStandaloneExceptions, RoleClasses),
            p => p.StartsWith($"{BillingAdmin}: ruled not standalone in the code", StringComparison.Ordinal));
        // must-fire: an exception dropped
        var fewer = StandaloneExceptions.Where(kv => kv.Key != Console).ToDictionary(kv => kv.Key, kv => kv.Value);
        Assert.Equal(new[] { $"{Console}: ruled not standalone, but is checked alone" }, StandaloneExceptionProblems(fewer, ExpectedStandaloneExceptions, RoleClasses));
        // must-fire: no reason; a base role as an exception
        Assert.Contains(StandaloneExceptionProblems(new Dictionary<string, string>(StandaloneExceptions) { [Office] = " " }, ExpectedStandaloneExceptions, RoleClasses),
            p => p == $"{Office}: a standalone exception has no reason");
        Assert.Contains(StandaloneExceptionProblems(new Dictionary<string, string>(StandaloneExceptions) { [Core] = "x" }, ExpectedStandaloneExceptions, RoleClasses),
            p => p == $"{Core}: a standalone exception names a role that is not a classified add-on");
    }

    [Fact(DisplayName = "046b fix round 2: taking an exception away brings that add-on's gaps back (Office Add In User, AI Analysis User, Console User); with the exceptions there are none")]
    public void RemovingAStandaloneExceptionBringsItsGapsBack()
    {
        var roles = LoadRoles(RolesDirectory, Declared.SelectMany(r => r.Roles).Concat(RoleClasses.Select(c => c.Role)));

        // must-not-fire: with the exceptions, the three are not checked alone, and the real requirements have no gap outside the baseline
        Assert.DoesNotContain(Requirements, r => r.Roles.Length == 1 && StandaloneExceptions.ContainsKey(r.Roles[0]));
        Assert.Empty(Ratchet(Gaps(Requirements, roles), KnownGaps).Unlisted);

        // must-fire: take each exception away in turn
        foreach (var role in StandaloneExceptions.Keys)
        {
            var without = StandaloneExceptions.Keys.Where(k => k != role).ToArray();
            var rows = AloneRows(Declared, RoleClasses, without).ToArray();
            Assert.NotEmpty(rows);
            var gaps = Gaps(rows, roles);
            Assert.True(gaps.Count > 0, $"{role}: no gap came back with its exception removed.");
            Assert.All(gaps, g => Assert.Equal(new[] { role }, g.Roles));
        }
    }

    /// <summary>What is wrong with the role classification: files not classified, classes with no file, add-ons neither checked
    /// alone nor explained, features or exceptions that name nothing.</summary>
    internal static List<string> ClassificationProblems(
        IReadOnlyCollection<string> roleFiles, IReadOnlyList<RoleClass> classes, IReadOnlyList<Requirement> declared, IReadOnlyList<Requirement> all,
        IReadOnlyCollection<string> exceptions)
    {
        var problems = new List<string>();
        problems.AddRange(roleFiles.Where(f => !classes.Any(c => c.Role == f)).Select(f => $"{f}: role file not classified in RoleClasses"));
        problems.AddRange(classes.Where(c => !roleFiles.Contains(c.Role)).Select(c => $"{c.Role}: classified, but no role file defines it"));
        problems.AddRange(classes.GroupBy(c => c.Role).Where(g => g.Count() > 1).Select(g => $"{g.Key}: classified more than once"));
        foreach (var c in classes)
        {
            if (c.Kind != RoleKind.AddOn)
            {
                if (c.AloneFrom.Length > 0 || c.AloneExcept.Length > 0 || c.NotInMatrix is not null)
                    problems.Add($"{c.Role}: only an add-on names features alone, exceptions or a reason");
                continue;
            }

            problems.AddRange(c.AloneFrom.Where(f => !declared.Any(r => r.Feature == f)).Select(f => $"{c.Role}: AloneFrom names '{f}', which no declared row has"));
            problems.AddRange(c.AloneExcept
                .Where(p => !declared.Any(r => c.AloneFrom.Contains(r.Feature) && Same(r.Privilege, p)))
                .Select(p => $"{c.Role}: AloneExcept names {p}, which none of its AloneFrom features asks"));
            if (exceptions.Contains(c.Role, StringComparer.Ordinal))
                continue; // ruled not standalone: no row alone, no reason in the matrix (StandaloneExceptionProblems checks the exception)
            var alone = all.Any(r => r.Roles.Length == 1 && r.Roles[0] == c.Role);
            var reason = !string.IsNullOrWhiteSpace(c.NotInMatrix);
            if (!alone && !reason)
                problems.Add($"{c.Role}: add-on with no feature row alone and no NotInMatrix reason");
            if (alone && reason)
                problems.Add($"{c.Role}: has feature rows alone; drop its NotInMatrix reason");
        }

        return problems;
    }

    private static List<string> RoleFileNames(string directory) =>
        Directory.EnumerateFiles(directory, "*.xml", SearchOption.TopDirectoryOnly).Select(p => Path.GetFileNameWithoutExtension(p)!).Order(StringComparer.Ordinal).ToList();

    // ── Must not hold (task 046b) ──────────────────────────────────────────────────────────────────────────────────────

    [Fact(DisplayName = "046b: no person role holds a privilege it must not (writer-only tables: Create/Write with no exception, Delete and Budget Revision writes except the Ontology Administrator cleanup role; invoice line Create)")]
    public void PersonRolesHoldNothingTheyMustNot()
    {
        var personRoles = PersonRoles(SolutionsDirectory);
        Assert.Empty(VacuousOnly(MustNotHold));
        Assert.All(MustNotHold, rule =>
        {
            Assert.NotEmpty(rule.Privileges);
            Assert.All(rule.Privileges, p => Assert.StartsWith("prv", p, StringComparison.Ordinal));
            Assert.All(rule.Except, role => Assert.True(personRoles.ContainsKey(role), $"'{role}' is excepted from a rule but is not a person role file."));
            Assert.All(rule.Only ?? [], role => Assert.True(personRoles.ContainsKey(role), $"'{role}' is named by a rule but is not a person role file."));
            Assert.Empty(MissingEvidencePaths(rule.Evidence, SourceScan.RepoRoot));
        });

        var held = ForbiddenHeld(personRoles, MustNotHold);
        Assert.True(held.Count == 0,
            "A person role holds a privilege no person role may hold (task 046b; owner rulings 2026-11-05). Remove it from the role file "
            + "and raise it with unified-access-control-r2:\n  " + string.Join("\n  ", held));
    }

    private static readonly string[] PrivilegeVerbs = ["AppendTo", "Append", "Create", "Read", "Write", "Delete", "Assign", "Share"];

    /// <summary>The table of a privilege name (<c>prv</c> + verb + table), or null when the name does not start with <c>prv</c> and a known verb.</summary>
    internal static string? PrivilegeTable(string privilege)
    {
        if (!privilege.StartsWith("prv", StringComparison.OrdinalIgnoreCase)) return null;
        var rest = privilege[3..];
        // AppendTo is listed before Append, so the longer verb wins.
        var verb = PrivilegeVerbs.FirstOrDefault(v => rest.StartsWith(v, StringComparison.OrdinalIgnoreCase));
        return verb is null || rest.Length == verb.Length ? null : rest[verb.Length..];
    }

    /// <summary>Every entity folder name under any <c>Entities</c> folder of any solution under <paramref name="root"/>.</summary>
    internal static HashSet<string> EntityNames(string root) =>
        Directory.EnumerateDirectories(root, "*", SearchOption.AllDirectories)
            .Where(d => string.Equals(Path.GetFileName(Path.GetDirectoryName(d)), "Entities", StringComparison.OrdinalIgnoreCase))
            .Select(d => Path.GetFileName(d)!)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

    /// <summary>Each rule privilege whose name has no known verb, or whose table is not an entity in <paramref name="entities"/> (case-insensitive):
    /// a misspelt name would match no role and so keep the rule quiet for ever (fix round 2 K3).</summary>
    internal static List<string> UnknownMustNotHoldTables(IReadOnlyList<MustNotHoldRule> rules, ISet<string> entities) =>
        (from rule in rules
         from privilege in rule.Privileges
         let table = PrivilegeTable(privilege)
         where table is null || !entities.Contains(table)
         select $"{privilege} ({rule.Rule}): " + (table is null ? "not 'prv' + a known verb + a table" : $"no entity '{table}' under src/dataverse/solutions/**/Entities")).ToList();

    [Fact(DisplayName = "046b must-not-hold names: every rule privilege names a real table (an entity under src/dataverse/solutions/**/Entities); a misspelt name fails")]
    public void MustNotHoldNamesRealTables()
    {
        var entities = EntityNames(SolutionsDirectory);
        Assert.NotEmpty(entities);

        // must-not-fire: the real list
        Assert.Empty(UnknownMustNotHoldTables(MustNotHold, entities));
        // must-not-fire: other casing of a real table
        Assert.Empty(UnknownMustNotHoldTables([new("R", ["PRVCREATESPRK_SIGNAL", "prvAppendTosprk_BILLINGEVENT"], [], "x")], entities));

        // must-fire: a misspelt table, a misspelt verb, no prefix, a verb with no table
        var misspelt = UnknownMustNotHoldTables(
            [new("R", ["prvCreatesprk_Signall", "prvCreatesprk_DecisonRecord", "prvMakesprk_Signal", "sprk_Signal", "prvCreate"], [], "x")], entities);
        Assert.Equal(5, misspelt.Count);
        Assert.Contains(misspelt, m => m.StartsWith("prvCreatesprk_Signall", StringComparison.Ordinal));
        Assert.Contains(misspelt, m => m.StartsWith("prvCreatesprk_DecisonRecord", StringComparison.Ordinal));
    }

    [Fact(DisplayName = "046b must-not-hold controls: a forbidden privilege at any depth or casing is reported; an excepted role, the app users' role and other privileges are not")]
    public void MustNotHoldFires()
    {
        var rules = new MustNotHoldRule[] { new("R-writer", ["prvCreatesprk_Signal", "prvDeletesprk_DecisionRecord"], ["Cleanup"], "x.md:1") };
        var personRoles = new Dictionary<string, IReadOnlyDictionary<string, string>>
        {
            ["Person"] = Privileges(("PRVCREATESPRK_SIGNAL", "Basic"), ("prvReadsprk_Signal", "Global")), // must-fire (other casing); Read is not
            ["Other"] = Privileges(("prvDeletesprk_DecisionRecord", "Global")),                         // must-fire
            ["Cleanup"] = Privileges(("prvCreatesprk_Signal", "Deep"), ("prvDeletesprk_DecisionRecord", "Deep")), // must-not-fire: excepted
        };

        Assert.Equal(
            new[] { "Other: prvDeletesprk_DecisionRecord at Global — R-writer", "Person: prvCreatesprk_Signal at Basic — R-writer" },
            ForbiddenHeld(personRoles, rules));
    }

    [Fact(DisplayName = "046b K2: Core User and Basic User hold Read on the communication thread at no more than Basic (the real role files pass)")]
    public void ThreadReadStaysAtBasic()
    {
        var personRoles = PersonRoles(SolutionsDirectory);
        Assert.All(MustNotExceed, rule =>
        {
            Assert.NotEmpty(rule.Privileges);
            Assert.True(Rank(rule.MaxDepth) >= 0, $"'{rule.MaxDepth}' is not a depth.");
            Assert.All(rule.Roles, role => Assert.True(personRoles.ContainsKey(role), $"'{role}' is named by a ceiling but is not a person role file."));
            Assert.Empty(MissingEvidencePaths(rule.Evidence, SourceScan.RepoRoot));
        });
        // the ceiling is not vacuous: both roles hold the privilege (at Basic)
        Assert.All(new[] { Core, Basic }, role => Assert.Equal("Basic", personRoles[role]["prvReadsprk_CommunicationThread"], ignoreCase: true));

        var exceeded = ExceededDepth(personRoles, MustNotExceed);
        Assert.True(exceeded.Count == 0, "A role holds Read on the communication thread deeper than Basic:\n  " + string.Join("\n  ", exceeded));
    }

    [Fact(DisplayName = "046b K2 controls: a seeded copy of Core User or Basic User with the thread Read at Local, Deep or Global fails the ceiling; Basic, an absent privilege and other roles do not")]
    public void ThreadReadCeilingFires()
    {
        var real = PersonRoles(SolutionsDirectory);
        Assert.Empty(ExceededDepth(real, MustNotExceed)); // must-not-fire: the real files

        foreach (var role in new[] { Core, Basic })
        {
            foreach (var depth in new[] { "Local", "Deep", "Global" })
            {
                var seeded = new Dictionary<string, IReadOnlyDictionary<string, string>>(real)
                {
                    [role] = new Dictionary<string, string>(real[role], StringComparer.OrdinalIgnoreCase) { ["prvReadsprk_CommunicationThread"] = depth },
                };
                var found = ExceededDepth(seeded, MustNotExceed); // must-fire
                Assert.Single(found);
                Assert.StartsWith($"{role}: prvReadsprk_CommunicationThread at {depth} exceeds Basic", found[0], StringComparison.Ordinal);
            }
        }

        // must-not-fire: Basic is the ceiling, not over it; a privilege the role lacks; a role the rule does not name
        var rule = new MustNotExceedRule("R", ["prvReadsprk_X"], "Basic", ["A", "B"], "x.md:1");
        var roles = new Dictionary<string, IReadOnlyDictionary<string, string>>
        {
            ["A"] = Privileges(("prvReadsprk_X", "Basic")),
            ["B"] = Privileges(("prvReadsprk_Y", "Global")),
            ["C"] = Privileges(("prvReadsprk_X", "Global")),
        };
        Assert.Empty(ExceededDepth(roles, [rule]));
        Assert.Single(ExceededDepth(new Dictionary<string, IReadOnlyDictionary<string, string>>(roles) { ["A"] = Privileges(("prvReadsprk_X", "Local")) }, [rule]));
    }

    [Fact(DisplayName = "#4177 controls: Core User holds Read on sprk_notificationoutbox at Deep at most (owner decision 2026-12-17), every other person role at Basic at most, and no person role holds any write on it; Core User at Global, another person role at Local, Deep or Global, or any write, fails the guard")]
    public void NotificationOutboxPersonRolesReadCeilingAndNoWrite()
    {
        const string read = "prvReadsprk_notificationoutbox";
        var real = PersonRoles(SolutionsDirectory);

        // must-not-fire: the real files; the roles that receive notices hold the Read the recipient needs to own the row (the rules are
        // not vacuous): Core User at Deep, Basic User at Basic; the ceilings cover every person role file
        Assert.Equal("Deep", real[Core][read], ignoreCase: true);
        Assert.Equal("Basic", real[Basic][read], ignoreCase: true);
        Assert.Equal(real.Keys.Order(StringComparer.Ordinal), PersonRoleNames.Order(StringComparer.Ordinal));
        Assert.Empty(ForbiddenHeld(real, MustNotHold));
        Assert.Empty(ExceededDepth(real, MustNotExceed));

        IReadOnlyDictionary<string, IReadOnlyDictionary<string, string>> Seed(string role, string privilege, string depth) =>
            new Dictionary<string, IReadOnlyDictionary<string, string>>(real)
            {
                [role] = new Dictionary<string, string>(real[role], StringComparer.OrdinalIgnoreCase) { [privilege] = depth },
            };

        foreach (var role in real.Keys)
        {
            // must-fire: Read above the role's ceiling: Local, Deep or Global on any person role but Core User; Global on Core User
            var above = role == Core ? new[] { "Global" } : ["Local", "Deep", "Global"];
            var ceiling = role == Core ? "Deep" : "Basic";
            foreach (var depth in above)
            {
                var found = ExceededDepth(Seed(role, read, depth), MustNotExceed);
                Assert.Single(found);
                Assert.StartsWith($"{role}: {read} at {depth} exceeds {ceiling} — Notification outbox", found[0], StringComparison.Ordinal);
            }

            // must-fire: each write on any person role, even at Basic
            foreach (var verb in new[] { "Create", "Write", "Delete", "Append", "AppendTo", "Assign", "Share" })
            {
                var privilege = $"prv{verb}sprk_notificationoutbox";
                Assert.Contains(ForbiddenHeld(Seed(role, privilege, "Basic"), MustNotHold),
                    f => f.StartsWith($"{role}: {privilege} at Basic — Notification outbox", StringComparison.Ordinal));
            }

            // must-not-fire: Read at Basic on any person role, held today or not
            var atBasic = Seed(role, read, "Basic");
            Assert.Empty(ForbiddenHeld(atBasic, MustNotHold));
            Assert.Empty(ExceededDepth(atBasic, MustNotExceed));
        }

        // must-not-fire: Core User at Deep (the owner's decision); must-fire: another person role at Deep, Basic User among them
        Assert.Empty(ExceededDepth(Seed(Core, read, "Deep"), MustNotExceed));
        Assert.Single(ExceededDepth(Seed(Basic, read, "Deep"), MustNotExceed));
        Assert.All(real.Keys.Where(r => r != Core), role => Assert.Single(ExceededDepth(Seed(role, read, "Deep"), MustNotExceed)));

        // must-not-fire: the Read absent from a role that holds it
        var withoutRead = new Dictionary<string, IReadOnlyDictionary<string, string>>(real)
        {
            [Basic] = real[Basic].Where(p => !string.Equals(p.Key, read, StringComparison.OrdinalIgnoreCase))
                .ToDictionary(p => p.Key, p => p.Value, StringComparer.OrdinalIgnoreCase),
        };
        Assert.Empty(ForbiddenHeld(withoutRead, MustNotHold));
        Assert.Empty(ExceededDepth(withoutRead, MustNotExceed));
    }

    private const string NotificationOutboxRead = "prvReadsprk_notificationoutbox";

    /// <summary>The first release whose expectations file carries Core User's outbox Read at Deep (owner decision 2026-12-17).</summary>
    internal static readonly Version NotificationOutboxReadDeepFrom = new(1, 4, 0, 1);

    /// <summary>Owner decision 2026-12-17: Spaarke Core User keeps <c>prvReadsprk_notificationoutbox</c> at Deep (its business unit and the
    /// units below it), so core users read their unit's notices. #4168 had lowered it to Basic: the 1.4.0.0 file says Basic, and
    /// 1.4.0.0 is superseded by 1.4.0.1 before any stamp imported it. The rule: every expectations file from
    /// <see cref="NotificationOutboxReadDeepFrom"/> on (so the newest, and each later release, which cannot silently go back to Basic) carries Core
    /// User's Read present at exactly Deep; files before it are not checked (1.4.0.0 legitimately says Basic and is never checked
    /// again; a release's file is not edited after it is cut). The rule is not vacuous: with no file at or after that release it
    /// reports one. Basic User's Read at Basic is pinned by the role-file ceiling, not here.</summary>
    internal static List<string> NotificationOutboxReadExpectationProblems(IReadOnlyList<ExpectationsRelease> releases)
    {
        var checkedReleases = releases.Where(r => r.Version >= NotificationOutboxReadDeepFrom).OrderBy(r => r.Version).ToList();
        var problems = new List<string>();
        if (checkedReleases.Count == 0)
            problems.Add($"no expectations file at or after {NotificationOutboxReadDeepFrom}: Core User's {NotificationOutboxRead} must be present at Deep in the newest file");

        foreach (var release in checkedReleases)
        {
            if (!release.Roles.TryGetValue(Core, out var e)) problems.Add($"{release.Version}: {Core}: no entry in the expectations file");
            else if (!e.Present.TryGetValue(NotificationOutboxRead, out var depth))
                problems.Add($"{release.Version}: {Core}: {NotificationOutboxRead} is not in the present list; it must be present at Deep (owner decision 2026-12-17)");
            else if (!string.Equals(depth, "Deep", StringComparison.OrdinalIgnoreCase))
                problems.Add($"{release.Version}: {Core}: {NotificationOutboxRead} is expected at {depth}; it must be present at Deep (owner decision 2026-12-17)");
        }

        return problems;
    }

    [Fact(DisplayName = "Owner decision 2026-12-17: every expectations file from 1.4.0.1 on carries Core User's Read on sprk_notificationoutbox present at Deep (1.4.0.0, which says Basic, is superseded)")]
    public void NotificationOutboxReadDeepIsInTheReleaseExpectations()
    {
        Assert.Empty(NotificationOutboxReadExpectationProblems(LoadAllExpectations(ExpectationsDirectory)));
    }

    [Fact(DisplayName = "Owner decision 2026-12-17 controls: an expectations file from 1.4.0.1 on with Core User's outbox Read at Basic, Local, Global, missing, or no Core User entry fails, and so does having no such file; Deep (any casing) passes, and files before 1.4.0.1 are not checked")]
    public void NotificationOutboxReadExpectationFires()
    {
        static ExpectationsRelease Release(string version, string? readDepth, bool withCore = true)
        {
            var present = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase) { ["prvReadsprk_Matter"] = "Deep" };
            if (readDepth is not null) present[NotificationOutboxRead] = readDepth;
            var roles = new Dictionary<string, RoleExpectation>(StringComparer.Ordinal)
            {
                [Basic] = new(new HashSet<string>(StringComparer.OrdinalIgnoreCase), new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)),
            };
            if (withCore) roles[Core] = new(new HashSet<string>(StringComparer.OrdinalIgnoreCase), present);
            return new ExpectationsRelease(Version.Parse(version), roles);
        }

        var superseded = Release("1.4.0.0", "Basic"); // the superseded release: not checked

        // must-fire: the file at 1.4.0.1 with Read at Basic, Local or Global, without Read, without a Core User entry
        foreach (var wrong in new[] { "Basic", "Local", "Global" })
            Assert.Equal(new[] { $"1.4.0.1: {Core}: {NotificationOutboxRead} is expected at {wrong}; it must be present at Deep (owner decision 2026-12-17)" },
                NotificationOutboxReadExpectationProblems([superseded, Release("1.4.0.1", wrong)]));
        Assert.Equal(new[] { $"1.4.0.1: {Core}: {NotificationOutboxRead} is not in the present list; it must be present at Deep (owner decision 2026-12-17)" },
            NotificationOutboxReadExpectationProblems([superseded, Release("1.4.0.1", null)]));
        Assert.Single(NotificationOutboxReadExpectationProblems([superseded, Release("1.4.0.1", null, withCore: false)]));
        // must-fire: every file from 1.4.0.1 on is checked, not only the newest (a later release cannot go back to Basic)
        Assert.Single(NotificationOutboxReadExpectationProblems([superseded, Release("1.4.0.1", "Deep"), Release("1.4.0.2", "Basic")]));
        Assert.Single(NotificationOutboxReadExpectationProblems([superseded, Release("1.4.0.1", "Basic"), Release("1.4.0.2", "Deep")]));
        // must-fire: no file at or after 1.4.0.1 (the rule would be vacuous)
        Assert.Single(NotificationOutboxReadExpectationProblems([superseded]));
        Assert.Single(NotificationOutboxReadExpectationProblems([]));

        // must-not-fire: Deep (any casing), alone or in a series; older files at any depth, with or without Core User
        Assert.Empty(NotificationOutboxReadExpectationProblems([superseded, Release("1.4.0.1", "Deep")]));
        Assert.Empty(NotificationOutboxReadExpectationProblems([superseded, Release("1.4.0.1", "deep"), Release("1.4.0.2", "Deep")]));
        Assert.Empty(NotificationOutboxReadExpectationProblems([Release("1.3.9.0", null, withCore: false), Release("1.4.0.0", "Local"), Release("1.4.0.1", "Deep")]));
    }

    [Fact(DisplayName = "046b fix round 3 K: a must-not-hold rule with a vacuous Only (empty, or overlapping Except) is reported; Only unset or naming one other role is not; Only limits a rule to the roles it names")]
    public void MustNotHoldRejectsAVacuousOnly()
    {
        // must-fire: empty Only; a role in both Only and Except
        var rules = new MustNotHoldRule[]
        {
            new("R-empty", ["prvCreatesprk_Signal"], [], "x.md:1", []),
            new("R-overlap", ["prvCreatesprk_Signal"], ["A", "B"], "x.md:1", ["B", "C"]),
            new("R-null", ["prvCreatesprk_Signal"], ["A"], "x.md:1"),                      // must-not-fire: Only unset
            new("R-only", ["prvCreatesprk_Signal"], ["A"], "x.md:1", ["B"]),               // must-not-fire: Only names a role Except does not
        };
        Assert.Equal(
            new[] { "R-empty: Only is empty, so the rule covers no role", "R-overlap: Only and Except both name B" },
            VacuousOnly(rules));
        Assert.Empty(VacuousOnly(MustNotHold));

        // Only limits the rule: it fires on the role it names and on no other
        var roles = new Dictionary<string, IReadOnlyDictionary<string, string>>
        {
            ["B"] = Privileges(("prvCreatesprk_Signal", "Basic")),
            ["D"] = Privileges(("prvCreatesprk_Signal", "Basic")),
        };
        Assert.Equal(new[] { "B: prvCreatesprk_Signal at Basic — R-only" }, ForbiddenHeld(roles, [rules[3]]));
    }

    [Fact(DisplayName = "046c: putting AppendTo on sprk_reportcard back on a copy of Basic User fails the read-only rule and leaves the communication send and re-file baseline entries stale")]
    public void ReportCardAppendToBackOnBasicUserFailsTheGuard()
    {
        var dir = Path.Combine(Path.GetTempPath(), "sprk-feature-roles-" + Guid.NewGuid().ToString("N"));
        try
        {
            Directory.CreateDirectory(dir);
            foreach (var file in Directory.EnumerateFiles(RolesDirectory, "*.xml"))
                File.Copy(file, Path.Combine(dir, Path.GetFileName(file)));
            var roleNames = Requirements.SelectMany(r => r.Roles).ToArray();

            // must-not-fire: the copy as it is passes both checks
            var before = Ratchet(Gaps(Requirements, LoadRoles(dir, roleNames)), KnownGaps);
            Assert.Empty(before.Unlisted.Concat(before.Stale).Concat(before.Changed));
            Assert.Empty(ReadOnlyProblems(LoadRoles(dir, [Basic])[Basic], BasicUserPlatformPrivileges));

            // must-fire: with it back, the read-only rule names it, and both Basic User baseline entries no longer reproduce
            AddPrivilege(dir, Basic, "prvAppendTosprk_ReportCard", "Deep");
            Assert.Equal(new[] { "prvAppendTosprk_ReportCard at Deep: Basic User holds only Read on a Spaarke table (sprk_ReportCard)" },
                ReadOnlyProblems(LoadRoles(dir, [Basic])[Basic], BasicUserPlatformPrivileges));
            var after = Ratchet(Gaps(Requirements, LoadRoles(dir, roleNames)), KnownGaps);
            Assert.Equal(
                new[] { "Communication send / reply (Basic User): prvAppendTosprk_ReportCard", "Communication re-file (Basic User): prvAppendTosprk_ReportCard" },
                after.Stale);
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }

    /// <summary>Takes <paramref name="privilege"/> off a copy of <paramref name="role"/> and returns the ratchet's unlisted gaps; the copy
    /// as it is must pass first.</summary>
    private static List<string> UnlistedAfterRemovingFromCopy(string role, string privilege)
    {
        var dir = Path.Combine(Path.GetTempPath(), "sprk-feature-roles-" + Guid.NewGuid().ToString("N"));
        try
        {
            Directory.CreateDirectory(dir);
            foreach (var file in Directory.EnumerateFiles(RolesDirectory, "*.xml"))
                File.Copy(file, Path.Combine(dir, Path.GetFileName(file)));
            var roleNames = Requirements.SelectMany(r => r.Roles).ToArray();

            var before = Ratchet(Gaps(Requirements, LoadRoles(dir, roleNames)), KnownGaps);
            Assert.Empty(before.Unlisted.Concat(before.Stale).Concat(before.Changed)); // must-not-fire: the copy as it is

            var path = Path.Combine(dir, role + ".xml");
            var doc = XDocument.Load(path);
            doc.Descendants().Single(e => e.Name.LocalName == "RolePrivilege" && Same((string?)e.Attribute("name") ?? "", privilege)).Remove();
            doc.Save(path);
            return Ratchet(Gaps(Requirements, LoadRoles(dir, roleNames)), KnownGaps).Unlisted.ToList();
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }

    [Fact(DisplayName = "046b final round: taking Create on sprk_document off a copy of Core User fails the guard through the Summarize Files row")]
    public void RemovingDocumentCreateFromCoreUserFailsTheSummarizeFilesRow() =>
        Assert.Contains(UnlistedAfterRemovingFromCopy(Core, "prvCreatesprk_Document"),
            u => u.StartsWith("Summarize Files (unfiled document): prvCreatesprk_document", StringComparison.OrdinalIgnoreCase));

    [Fact(DisplayName = "046b final round: taking Append on sprk_communication off a copy of Core User fails the guard through the re-file row")]
    public void RemovingCommunicationAppendFromCoreUserFailsTheRefileRow() =>
        Assert.Contains(UnlistedAfterRemovingFromCopy(Core, "prvAppendsprk_Communication"),
            u => u.StartsWith("Communication re-file: prvAppendsprk_Communication", StringComparison.OrdinalIgnoreCase));

    [Fact(DisplayName = "046b G13 closed: taking Read on sprk_communicationthread off a copy of Core User fails the guard through the send row")]
    public void RemovingThreadReadFromCoreUserFailsTheSendRow() =>
        Assert.Contains(UnlistedAfterRemovingFromCopy(Core, "prvReadsprk_CommunicationThread"),
            u => u.StartsWith("Communication send / reply: prvReadsprk_CommunicationThread", StringComparison.OrdinalIgnoreCase));

    [Fact(DisplayName = "046b must-not-hold seeded drift: each forbidden privilege given to any person role but the excepted one is reported")]
    public void MustNotHoldFiresForEverySeededPersonRole()
    {
        var real = PersonRoles(SolutionsDirectory);
        var misses = new List<string>();
        var seededCount = 0;
        foreach (var rule in MustNotHold)
        {
            foreach (var role in real.Keys)
            {
                foreach (var privilege in rule.Privileges)
                {
                    var seeded = new Dictionary<string, IReadOnlyDictionary<string, string>>(real)
                    {
                        [role] = new Dictionary<string, string>(real[role], StringComparer.OrdinalIgnoreCase) { [privilege.ToLowerInvariant()] = "Basic" },
                    };
                    var found = ForbiddenHeld(seeded, [rule]);
                    var expected = rule.Except.Contains(role, StringComparer.Ordinal) || (rule.Only is not null && !rule.Only.Contains(role, StringComparer.Ordinal))
                        ? Array.Empty<string>()
                        : new[] { $"{role}: {privilege} at Basic — {rule.Rule}" };
                    if (!found.SequenceEqual(expected))
                        misses.Add($"{role} + {privilege}: found [{string.Join("; ", found)}]");
                    seededCount++;
                }
            }
        }

        Assert.True(seededCount >= 100, $"Only {seededCount} seeded cases ran.");
        Assert.Empty(misses);
    }

    [Fact(DisplayName = "046b must-not-hold seeded drift through the role files: seeded copies of Console User and Basic User are reported; the Ontology Administrator and the app users' role are not")]
    public void MustNotHoldFiresOnSeededRoleFiles()
    {
        var root = Path.Combine(Path.GetTempPath(), "sprk-feature-roles-" + Guid.NewGuid().ToString("N"));
        try
        {
            var dir = Path.Combine(root, "SpaarkeMaster", "Roles");
            Directory.CreateDirectory(dir);
            foreach (var file in Directory.EnumerateFiles(RolesDirectory, "*.xml"))
                File.Copy(file, Path.Combine(dir, Path.GetFileName(file)));
            // must-not-fire: the copy is the real set
            Assert.Equal(PersonRoles(SolutionsDirectory).Keys.Order(StringComparer.Ordinal), PersonRoles(root).Keys.Order(StringComparer.Ordinal));
            Assert.Empty(ForbiddenHeld(PersonRoles(root), MustNotHold));

            AddPrivilege(dir, Console, "prvwritesprk_signal", "Deep");
            AddPrivilege(dir, Basic, "prvCreatesprk_BillingEvent", "Basic");
            AddPrivilege(dir, OntologyAdmin, "prvCreatesprk_Signal", "Global"); // task 044: Create/Write on Signal has no exception
            AddPrivilege(dir, OntologyAdmin, "prvDeletesprk_Signal", "Global"); // must-not-fire: Delete is the cleanup role's exception
            AddPrivilege(dir, Writer, "prvDeletesprk_Signal", "Global");         // the app users' role is not a person role
            AddPrivilege(dir, OntologyAdmin, "prvCreatesprk_BudgetRevision", "Deep"); // fix round 2: the cleanup role does not create one

            // K1 (fix round 1): a role file in ANY other solution's Roles folder is a person role too.
            var other = Path.Combine(root, "SomeOtherSolution", "src", "Roles");
            Directory.CreateDirectory(other);
            File.WriteAllText(Path.Combine(other, "Spaarke Added Elsewhere.xml"),
                "<Role name=\"Spaarke Added Elsewhere\"><RolePrivileges><RolePrivilege name=\"prvDeletesprk_DecisionRecord\" level=\"Basic\" /></RolePrivileges></Role>");
            File.WriteAllText(Path.Combine(root, "SomeOtherSolution", "Not A Role.xml"),                  // must-not-fire: not in a Roles folder
                "<Role name=\"Not A Role\"><RolePrivileges><RolePrivilege name=\"prvDeletesprk_DecisionRecord\" level=\"Basic\" /></RolePrivileges></Role>");

            var found = ForbiddenHeld(PersonRoles(root), MustNotHold).Order(StringComparer.Ordinal).ToList();

            Assert.Equal(5, found.Count);
            Assert.StartsWith("Spaarke Added Elsewhere: prvDeletesprk_DecisionRecord at Basic", found[0], StringComparison.Ordinal);
            Assert.StartsWith("Spaarke Basic User: prvCreatesprk_BillingEvent at Basic", found[1], StringComparison.Ordinal);
            Assert.StartsWith("Spaarke Console User: prvWritesprk_Signal at Deep", found[2], StringComparison.Ordinal);
            Assert.StartsWith("Spaarke Ontology Administrator: prvCreatesprk_BudgetRevision at Deep", found[3], StringComparison.Ordinal);
            Assert.StartsWith("Spaarke Ontology Administrator: prvCreatesprk_Signal at Global", found[4], StringComparison.Ordinal);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    /// <summary>Every role file in any <c>Roles</c> folder under <paramref name="root"/> (<see cref="ProcedureRolePrivilegeGuardTests.RoleFiles"/>)
    /// but the app users' role (an unclassified file counts as a person role). A role named by two files fails.</summary>
    private static IReadOnlyDictionary<string, IReadOnlyDictionary<string, string>> PersonRoles(string root)
    {
        var result = new Dictionary<string, IReadOnlyDictionary<string, string>>(StringComparer.Ordinal);
        var files = ProcedureRolePrivilegeGuardTests.RoleFiles(root).Order(StringComparer.Ordinal).ToList();
        // Fix round 2 F3-2: the duplicate check runs over EVERY role file, before the app users' role is left out, so a second
        // file named for the app users' role fails too (it would otherwise be skipped by name and never read).
        var duplicates = DuplicateRoleFiles(files);
        if (duplicates.Count > 0)
            throw new InvalidOperationException("A role is named by two role files: " + string.Join("; ", duplicates));
        foreach (var file in files)
        {
            var name = Path.GetFileNameWithoutExtension(file);
            if (RoleClasses.Any(c => c.Role == name && c.Kind == RoleKind.AppUsers))
                continue;
            result[name] = LoadRoles(Path.GetDirectoryName(file)!, [name])[name];
        }

        return result;
    }

    /// <summary>The role names (file names, any casing) that more than one role file carries, each with its files.</summary>
    internal static List<string> DuplicateRoleFiles(IEnumerable<string> files) =>
        files.GroupBy(f => Path.GetFileNameWithoutExtension(f), StringComparer.OrdinalIgnoreCase)
            .Where(g => g.Count() > 1)
            .Select(g => $"'{g.Key}' in {string.Join(" and ", g.Order(StringComparer.Ordinal))}")
            .ToList();

    [Fact(DisplayName = "046b role-file duplicates: a second file named for ANY role, the app users' role included, fails; the repo's role files do not")]
    public void ASecondFileNamedForAnyRoleFails()
    {
        // must-not-fire: the repo as it is
        Assert.Empty(DuplicateRoleFiles(ProcedureRolePrivilegeGuardTests.RoleFiles(SolutionsDirectory)));
        Assert.NotEmpty(PersonRoles(SolutionsDirectory));

        var root = Path.Combine(Path.GetTempPath(), "sprk-feature-roles-dup-" + Guid.NewGuid().ToString("N"));
        try
        {
            var dir = Path.Combine(root, "SpaarkeMaster", "Roles");
            Directory.CreateDirectory(dir);
            foreach (var file in Directory.EnumerateFiles(RolesDirectory, "*.xml"))
                File.Copy(file, Path.Combine(dir, Path.GetFileName(file)));
            Assert.Empty(DuplicateRoleFiles(ProcedureRolePrivilegeGuardTests.RoleFiles(root)));
            Assert.NotEmpty(PersonRoles(root));

            // must-fire: a second file named for the app users' role, in another solution's Roles folder
            var other = Path.Combine(root, "SomeOtherSolution", "Roles");
            Directory.CreateDirectory(other);
            File.Copy(Path.Combine(RolesDirectory, Writer + ".xml"), Path.Combine(other, Writer + ".xml"));
            var duplicates = DuplicateRoleFiles(ProcedureRolePrivilegeGuardTests.RoleFiles(root));
            Assert.Single(duplicates);
            Assert.Contains($"'{Writer}'", duplicates[0], StringComparison.Ordinal);
            Assert.Throws<InvalidOperationException>(() => PersonRoles(root));
            File.Delete(Path.Combine(other, Writer + ".xml"));

            // must-fire: a second file named for a person role
            File.Copy(Path.Combine(RolesDirectory, Console + ".xml"), Path.Combine(other, Console + ".xml"));
            Assert.Throws<InvalidOperationException>(() => PersonRoles(root));
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    /// <summary>Each person role's held privilege that a rule forbids, unless the rule excepts the role.</summary>
    internal static List<string> ForbiddenHeld(IReadOnlyDictionary<string, IReadOnlyDictionary<string, string>> personRoles, IReadOnlyList<MustNotHoldRule> rules) =>
        (from rule in rules
         from role in personRoles.Keys.Order(StringComparer.Ordinal)
         where !rule.Except.Contains(role, StringComparer.Ordinal) && (rule.Only is null || rule.Only.Contains(role, StringComparer.Ordinal))
         from privilege in rule.Privileges
         where personRoles[role].ContainsKey(privilege)
         select $"{role}: {privilege} at {personRoles[role][privilege]} — {rule.Rule}").ToList();

    private static void AddPrivilege(string directory, string role, string privilege, string level)
    {
        var path = Path.Combine(directory, role + ".xml");
        var doc = XDocument.Parse(File.ReadAllText(path));
        var container = doc.Descendants().First(e => e.Name.LocalName == "RolePrivileges");
        container.Add(new XElement(container.Name.Namespace + "RolePrivilege", new XAttribute("name", privilege), new XAttribute("level", level)));
        doc.Save(path);
    }

    // ── Correction rows: native write hardening (ebilling-r1 iss028, EB-D-249) ─────────────────────────────────────────────

    /// <summary>The verbs no person role holds on a table <see cref="RecordTableRules"/> flags
    /// <see cref="RecordTableRule.CreatedOnlyByItsWriter"/>.</summary>
    internal static readonly string[] WriterOnlyNativeWriteVerbs = ["Create", "Write", "Delete", "Assign", "Share"];

    /// <summary>The writer-only tables, read from the same registry flag the generic create, update and delete refusals read.</summary>
    internal static IReadOnlySet<string> WriterOnlyTables() =>
        RecordTableRules.All.Where(r => r.CreatedOnlyByItsWriter).Select(r => r.Table).ToHashSet(StringComparer.OrdinalIgnoreCase);

    /// <summary>The ratchet baseline: (role, privilege, depth). A finding not listed at exactly its depth fails; a listed entry not found at
    /// exactly its depth fails as stale.</summary>
    internal static readonly IReadOnlyList<(string Role, string Privilege, string Depth)> WriterOnlyNativeWriteBaseline =
    [
        // Owner-ruled, ontology D-160/D-162, reaffirmed 2026-11-05 (designated cleanup role).
        (OntologyAdmin, "prvAssignsprk_Signal", "Deep"),
        (OntologyAdmin, "prvDeletesprk_Signal", "Deep"),
        // Owner-ruled, ontology D-160/D-162 and D-204, reaffirmed 2026-11-05 (designated cleanup role).
        (OntologyAdmin, "prvDeletesprk_BudgetRevision", "Deep"),
        (OntologyAdmin, "prvWritesprk_BudgetRevision", "Deep"),
        // sprk_notificationoutbox (see #4168, uac-r2 ruling): Spaarke Core User holds no write on it; OutboxService writes it app-only.
        // Core User keeps prvReadsprk_notificationoutbox at Deep (owner decision 2026-12-17: core users read their unit's notices).
    ];

    /// <summary>The gap of the config's removals for this section (<c>scripts/Set-FeatureRolePrivileges.ps1 -Remove -Gap ISS028</c>).</summary>
    internal const string WriterOnlyRemovalGap = "ISS028";

    private const string RoleFileSource = "role file";
    private const string RuledChangeSource = "config/feature-role-privileges.json";

    /// <summary>One finding: where it is (a role file, or a ruled change in the config), the role, the privilege and its depth.</summary>
    internal sealed record WriterOnlyHold(string Source, string Role, string Privilege, string Depth)
    {
        public override string ToString() => $"{Source}: {Role}: {Privilege} at {Depth}";
    }

    /// <summary>The verb of a privilege name (<c>prv</c> + verb + table), or null (as <see cref="PrivilegeTable"/>).</summary>
    internal static string? PrivilegeVerb(string privilege)
    {
        if (PrivilegeTable(privilege) is null) return null;
        var rest = privilege[3..];
        return PrivilegeVerbs.First(v => rest.StartsWith(v, StringComparison.OrdinalIgnoreCase));
    }

    private static bool IsWriterOnlyNativeWrite(string privilege, IReadOnlySet<string> tables) =>
        PrivilegeVerb(privilege) is { } verb && WriterOnlyNativeWriteVerbs.Contains(verb, StringComparer.OrdinalIgnoreCase)
        && PrivilegeTable(privilege) is { } table && tables.Contains(table);

    /// <summary>Each person role (role files) and each ruled change (config) that holds a <see cref="WriterOnlyNativeWriteVerbs"/>
    /// privilege on one of <paramref name="tables"/>. A ruled change for a role in <paramref name="appUsersRoles"/> is left out, as
    /// <see cref="PersonRoles"/> leaves out its role file.</summary>
    internal static List<WriterOnlyHold> WriterOnlyNativeWrites(
        IReadOnlyDictionary<string, IReadOnlyDictionary<string, string>> personRoles,
        IReadOnlyList<RuledChange> changes,
        IReadOnlySet<string> tables,
        IReadOnlyCollection<string> appUsersRoles)
    {
        var found = new List<WriterOnlyHold>();
        foreach (var role in personRoles.Keys.Order(StringComparer.Ordinal))
            foreach (var (privilege, depth) in personRoles[role].OrderBy(p => p.Key, StringComparer.OrdinalIgnoreCase))
                if (IsWriterOnlyNativeWrite(privilege, tables))
                    found.Add(new(RoleFileSource, role, privilege, depth));
        foreach (var c in changes)
            if (!appUsersRoles.Contains(c.Role, StringComparer.Ordinal) && IsWriterOnlyNativeWrite(c.Privilege, tables))
                found.Add(new(RuledChangeSource, c.Role, c.Privilege, c.Depth));
        return found;
    }

    /// <summary>The ratchet, on (role, privilege, depth): findings not in the baseline at exactly their depth (unlisted), and baseline
    /// entries with no finding at exactly their depth (stale). A depth change on a baseline entry is both.</summary>
    internal static (List<string> Unlisted, List<string> Stale) WriterOnlyRatchet(
        IReadOnlyList<WriterOnlyHold> found, IReadOnlyList<(string Role, string Privilege, string Depth)> baseline)
    {
        static bool Match(WriterOnlyHold f, (string Role, string Privilege, string Depth) b) =>
            f.Role == b.Role && Same(f.Privilege, b.Privilege) && Same(f.Depth, b.Depth);
        var unlisted = found.Where(f => !baseline.Any(b => Match(f, b))).Select(f => f.ToString()).ToList();
        var stale = baseline.Where(b => !found.Any(f => Match(f, b)))
            .Select(b => $"{b.Role}: {b.Privilege} at {b.Depth} — in the baseline but not found at that depth; correct or remove the entry").ToList();
        return (unlisted, stale);
    }

    /// <summary>Writer-only tables that are scripted but not in the solution yet. An entry fails once its table is exported: remove it then.</summary>
    private static readonly IReadOnlyDictionary<string, string> WriterOnlyTablesNotYetLive = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
    {
        ["sprk_docketreminder"] = "spaarke-rules-engine-r1: scripts/rules/Deploy-RulesReminderTable.ps1 creates it in task 700, with the owner's go.",
        ["sprk_renewalcheck"] = "spaarke-rules-engine-r1 task 405l: scripts/rules/Deploy-RenewalCheckTable.ps1 creates it, with the owner's go.",
    };

    /// <summary>Writer-only tables in the solution whose owner team's Read is not declared. <paramref name="ownedByTeam"/>: the ones the restricted-content team owns.</summary>
    internal static List<string> OwnerReadMissing(IEnumerable<string> ownedByTeam, ISet<string> entities, ISet<string> declared) =>
        [.. ownedByTeam.Where(t => entities.Contains(t) && !declared.Contains(t))];

    [Fact(DisplayName = "412: once the reminder table is in the solution source, its owner team's Read is declared (else no delivery can be logged)")]
    public void TheReminderTablesOwnerTeam_MayReadItOnceItIsLive()
    {
        var table = Sprk.Bff.Api.Services.Dataverse.RecordOwnershipResolver.RulesReminderTable;
        using var doc = JsonDocument.Parse(File.ReadAllText(Path.Combine(SourceScan.RepoRoot, "config", "restricted-content-owner-role.json")));
        var declared = doc.RootElement.GetProperty("tables").EnumerateArray().Select(t => t.GetProperty("logicalName").GetString()!)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

        Assert.Contains(table, WriterOnlyTables());
        Assert.Empty(OwnerReadMissing([table], EntityNames(SolutionsDirectory), declared));

        // Must fire once it is exported without the entry; must not fire with it.
        var live = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "sprk_DocketReminder" };
        Assert.Equal([table], OwnerReadMissing([table], live, declared.Where(t => t != table).ToHashSet(StringComparer.OrdinalIgnoreCase)));
        Assert.Empty(OwnerReadMissing([table], live, new HashSet<string>(StringComparer.OrdinalIgnoreCase) { table }));
    }

    [Fact(DisplayName = "Correction rows, native write hardening: the role files and the ruled changes agree with the writer-only registry, outside the baseline")]
    public void WriterOnlyTablesHaveNoNativeWritesOutsideTheBaseline()
    {
        var tables = WriterOnlyTables();
        Assert.Contains("sprk_invoicecorrection", tables);
        var entities = EntityNames(SolutionsDirectory);
        Assert.All(tables, t => Assert.True(entities.Contains(t) != WriterOnlyTablesNotYetLive.ContainsKey(t),
            $"Writer-only table '{t}' must be an entity under src/dataverse/solutions/**/Entities, or listed in WriterOnlyTablesNotYetLive, never both."));
        Assert.All(WriterOnlyTablesNotYetLive.Keys, t => Assert.Contains(t, tables));

        // The baseline is well formed: each entry is a person role, a forbidden verb on a writer-only table, and listed once.
        var personRoles = PersonRoles(SolutionsDirectory);
        Assert.All(WriterOnlyNativeWriteBaseline, b =>
        {
            Assert.True(personRoles.ContainsKey(b.Role), $"'{b.Role}' is in the baseline but is not a person role file.");
            Assert.True(IsWriterOnlyNativeWrite(b.Privilege, tables), $"{b.Privilege} is in the baseline but is not a forbidden verb on a writer-only table.");
        });
        Assert.Equal(WriterOnlyNativeWriteBaseline.Count,
            WriterOnlyNativeWriteBaseline.Select(b => (b.Role, b.Privilege.ToLowerInvariant())).Distinct().Count());
        Assert.All(WriterOnlyNativeWriteBaseline, b => Assert.True(Rank(b.Depth) >= 0, $"{b.Privilege}: baseline depth '{b.Depth}' is not a depth."));

        var found = WriterOnlyNativeWrites(personRoles, LoadRuledChanges(RuledChangesPath), tables, ExpectedAppUsersRoles);
        var (unlisted, stale) = WriterOnlyRatchet(found, WriterOnlyNativeWriteBaseline);
        Assert.True(unlisted.Count == 0,
            "A person role (or a ruled change for one) holds a privilege on a writer-only table (RecordTableRule.CreatedOnlyByItsWriter) "
            + "that only the table's writer may hold:\n  " + string.Join("\n  ", unlisted));
        Assert.True(stale.Count == 0, "The writer-only baseline lists entries not found at their depth:\n  " + string.Join("\n  ", stale));
    }

    [Fact(DisplayName = "Correction rows, native write hardening: must-fire and must-not-fire controls on synthetic roles and ruled changes")]
    public void WriterOnlyNativeWriteControls()
    {
        var tables = new HashSet<string>(["sprk_invoicecorrection", "sprk_signal"], StringComparer.OrdinalIgnoreCase);

        // must-fire: each forbidden verb, in any casing, on a writer-only table
        foreach (var verb in WriterOnlyNativeWriteVerbs)
        {
            var roles = new Dictionary<string, IReadOnlyDictionary<string, string>>
            {
                ["Person"] = Privileges(($"PRV{verb.ToUpperInvariant()}SPRK_INVOICECORRECTION", "Basic")),
            };
            var found = WriterOnlyNativeWrites(roles, [], tables, [Writer]);
            Assert.Equal(new[] { $"{RoleFileSource}: Person: PRV{verb.ToUpperInvariant()}SPRK_INVOICECORRECTION at Basic" }, found.Select(f => f.ToString()));
        }

        // must-not-fire: Read, Append and AppendTo on a writer-only table; a forbidden verb on another table
        var allowed = new Dictionary<string, IReadOnlyDictionary<string, string>>
        {
            ["Person"] = Privileges(
                ("prvReadsprk_invoicecorrection", "Deep"), ("prvAppendsprk_invoicecorrection", "Deep"), ("prvAppendTosprk_invoicecorrection", "Deep"),
                ("prvCreatesprk_Matter", "Deep"), ("prvWritesprk_Matter", "Deep"), ("prvDeletesprk_Matter", "Deep")),
        };
        Assert.Empty(WriterOnlyNativeWrites(allowed, [], tables, [Writer]));

        // must-fire: a ruled change that grants a forbidden verb to a person role; must-not-fire: the same for the writer's role,
        // and a ruled change on another table
        var changes = new RuledChange[]
        {
            new("X", "Person", "sprk_invoicecorrection", "prvSharesprk_invoicecorrection", "Deep", "None"),
            new("X", Writer, "sprk_invoicecorrection", "prvCreatesprk_invoicecorrection", "Global", "None"),
            new("X", "Person", "sprk_invoicecorrection", "prvAppendTosprk_invoicecorrection", "Deep", "None"),
            new("X", "Person", "sprk_matter", "prvCreatesprk_Matter", "Deep", "None"),
        };
        Assert.Equal(new[] { $"{RuledChangeSource}: Person: prvSharesprk_invoicecorrection at Deep" },
            WriterOnlyNativeWrites(new Dictionary<string, IReadOnlyDictionary<string, string>>(), changes, tables, [Writer]).Select(f => f.ToString()));

        // the verb parse: AppendTo is not Append, and a name with no known verb has none
        Assert.Equal("AppendTo", PrivilegeVerb("prvAppendTosprk_invoicecorrection"));
        Assert.Equal("Append", PrivilegeVerb("prvAppendsprk_invoicecorrection"));
        Assert.Null(PrivilegeVerb("prvMakesprk_invoicecorrection"));

        // the ratchet: a listed finding passes (any casing), an unlisted one fails, a listed entry with no finding is stale
        var finding = new List<WriterOnlyHold> { new(RoleFileSource, "Person", "prvDeletesprk_Signal", "Deep") };
        Assert.Equal((0, 0), Counts(WriterOnlyRatchet(finding, [("Person", "PRVDELETESPRK_SIGNAL", "deep")])));
        Assert.Equal((1, 0), Counts(WriterOnlyRatchet(finding, [])));
        Assert.Equal((0, 1), Counts(WriterOnlyRatchet([], [("Person", "prvDeletesprk_Signal", "Deep")])));
        // must-fire (K6): the same privilege at another depth than the baseline's, deeper or shallower, is unlisted and leaves the entry stale
        var deeper = new List<WriterOnlyHold> { new(RoleFileSource, "Person", "prvDeletesprk_Signal", "Global") };
        Assert.Equal((1, 1), Counts(WriterOnlyRatchet(deeper, [("Person", "prvDeletesprk_Signal", "Deep")])));
        Assert.Equal(new[] { $"{RoleFileSource}: Person: prvDeletesprk_Signal at Global" }, WriterOnlyRatchet(deeper, [("Person", "prvDeletesprk_Signal", "Deep")]).Unlisted);
        var shallower = new List<WriterOnlyHold> { new(RoleFileSource, "Person", "prvDeletesprk_Signal", "Basic") };
        Assert.Equal((1, 1), Counts(WriterOnlyRatchet(shallower, [("Person", "prvDeletesprk_Signal", "Deep")])));

        static (int, int) Counts((List<string> Unlisted, List<string> Stale) r) => (r.Unlisted.Count, r.Stale.Count);
    }

    [Fact(DisplayName = "Correction rows, native write hardening: a config removal entry is must-not-fire (it removes); the same entry as a change is must-fire")]
    public void WriterOnlyNativeWriteIgnoresConfigRemovals()
    {
        var tables = WriterOnlyTables();

        // The real config: its ISS028 removals name only writer-only tables and are not reported.
        var real = LoadRemovals(RuledChangesPath).Where(r => r.Gap == WriterOnlyRemovalGap).ToList();
        Assert.Equal(5, real.Count);
        Assert.All(real, r => Assert.True(IsWriterOnlyNativeWrite(r.Privilege, tables), $"{r.Privilege} is an ISS028 removal outside the writer-only rule."));
        Assert.Empty(WriterOnlyNativeWrites(new Dictionary<string, IReadOnlyDictionary<string, string>>(), LoadRuledChanges(RuledChangesPath), tables, ExpectedAppUsersRoles));

        // A seeded config: the entry in "removals" is not reported; moved to "changes" it is.
        var path = Path.Combine(Path.GetTempPath(), "sprk-writer-only-config-" + Guid.NewGuid().ToString("N") + ".json");
        try
        {
            const string benign = "{ \"gap\": \"X\", \"role\": \"Person\", \"table\": \"sprk_matter\", \"privilege\": \"prvReadsprk_Matter\", \"depth\": \"Deep\", \"from\": \"None\" }";
            const string entry = "\"gap\": \"ISS028\", \"role\": \"Person\", \"table\": \"sprk_invoicecorrection\", \"privilege\": \"prvCreatesprk_invoicecorrection\"";
            File.WriteAllText(path, "{ \"schemaVersion\": 1, \"changes\": [ " + benign + " ], \"removals\": [ { " + entry + ", \"expectedDepth\": \"Deep\" } ] }");
            Assert.Single(LoadRemovals(path));
            Assert.Empty(WriterOnlyNativeWrites(new Dictionary<string, IReadOnlyDictionary<string, string>>(), LoadRuledChanges(path), tables, [Writer]));

            File.WriteAllText(path, "{ \"schemaVersion\": 1, \"changes\": [ " + benign + ", { " + entry + ", \"depth\": \"Deep\", \"from\": \"None\" } ], \"removals\": [] }");
            Assert.Equal(new[] { $"{RuledChangeSource}: Person: prvCreatesprk_invoicecorrection at Deep" },
                WriterOnlyNativeWrites(new Dictionary<string, IReadOnlyDictionary<string, string>>(), LoadRuledChanges(path), tables, [Writer]).Select(f => f.ToString()));
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact(DisplayName = "Correction rows, native write hardening: seeded role files — a synthetic role document fails, the writer's role does not, a dropped or deepened baseline entry fails")]
    public void WriterOnlyNativeWriteFiresOnSeededRoleFiles()
    {
        var root = Path.Combine(Path.GetTempPath(), "sprk-writer-only-roles-" + Guid.NewGuid().ToString("N"));
        try
        {
            var dir = Path.Combine(root, "SpaarkeMaster", "Roles");
            Directory.CreateDirectory(dir);
            foreach (var file in Directory.EnumerateFiles(RolesDirectory, "*.xml"))
                File.Copy(file, Path.Combine(dir, Path.GetFileName(file)));
            var tables = WriterOnlyTables();
            var changes = LoadRuledChanges(RuledChangesPath);
            (List<string> Unlisted, List<string> Stale) Run() =>
                WriterOnlyRatchet(WriterOnlyNativeWrites(PersonRoles(root), changes, tables, ExpectedAppUsersRoles), WriterOnlyNativeWriteBaseline);

            // must-not-fire: the copy as it is
            var before = Run();
            Assert.Empty(before.Unlisted);
            Assert.Empty(before.Stale);

            // must-fire: a synthetic role document granting Create on a correction row
            File.WriteAllText(Path.Combine(dir, "Spaarke Synthetic.xml"),
                "<Role name=\"Spaarke Synthetic\"><RolePrivileges>"
                + "<RolePrivilege name=\"prvCreatesprk_invoicecorrection\" level=\"Deep\" />"
                + "<RolePrivilege name=\"prvReadsprk_invoicecorrection\" level=\"Deep\" />"
                + "<RolePrivilege name=\"prvAppendsprk_invoicecorrection\" level=\"Deep\" />"
                + "<RolePrivilege name=\"prvAppendTosprk_invoicecorrection\" level=\"Deep\" />"
                + "</RolePrivileges></Role>");
            // must-not-fire: the writer's role (AppUsers) holding the same
            AddPrivilege(dir, Writer, "prvCreatesprk_invoicecorrection", "Global");

            var after = Run();
            Assert.Equal(new[] { $"{RoleFileSource}: Spaarke Synthetic: prvCreatesprk_invoicecorrection at Deep" }, after.Unlisted);
            Assert.Empty(after.Stale);

            // must-fire: a baseline entry the role file no longer holds is stale
            var adminPath = Path.Combine(dir, OntologyAdmin + ".xml");
            var doc = XDocument.Parse(File.ReadAllText(adminPath));
            var (role, privilege, depth) = WriterOnlyNativeWriteBaseline[0];
            doc.Descendants().Single(e => e.Name.LocalName == "RolePrivilege" && Same((string?)e.Attribute("name") ?? "", privilege)).Remove();
            // must-fire (K6): another baseline entry raised to a deeper level is unlisted, and its entry is stale
            var (role2, privilege2, depth2) = WriterOnlyNativeWriteBaseline[1];
            doc.Descendants().Single(e => e.Name.LocalName == "RolePrivilege" && Same((string?)e.Attribute("name") ?? "", privilege2)).SetAttributeValue("level", "Global");
            doc.Save(adminPath);
            var dropped = Run();
            Assert.Equal(
                new[]
                {
                    $"{role}: {privilege} at {depth} — in the baseline but not found at that depth; correct or remove the entry",
                    $"{role2}: {privilege2} at {depth2} — in the baseline but not found at that depth; correct or remove the entry",
                },
                dropped.Stale);
            Assert.Equal(
                new[] { $"{RoleFileSource}: {role2}: {privilege2} at Global", $"{RoleFileSource}: Spaarke Synthetic: prvCreatesprk_invoicecorrection at Deep" },
                dropped.Unlisted);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    // ── Pinned whole privilege sets (ebilling-r1 DEF-059) ───────────────────────────────────────────────────────────────

    /// <summary>Roles whose WHOLE privilege set is pinned: the role file holds exactly these entries (privilege and depth), no other
    /// entry, and no entry twice. Spaarke Decision Record Reader gives the BFF application identity organization-wide Decision Record
    /// read and nothing else; Create stays with the server writer (Spaarke Ontology Service), so write provenance is unchanged.
    /// Spaarke System Alert Administrator reads and updates <c>sprk_systemalert</c> and sets its lookup to a user, and nothing else.</summary>
    internal static readonly IReadOnlyDictionary<string, (string Privilege, string Depth)[]> ExactPrivilegeSets =
        new Dictionary<string, (string Privilege, string Depth)[]>(StringComparer.Ordinal)
        {
            [DecisionRecordReader] = [("prvReadsprk_DecisionRecord", "Global")],
            [SystemAlertAdmin] =
            [
                ("prvReadsprk_systemalert", "Global"),
                ("prvWritesprk_systemalert", "Global"),
                // The lookup "Handled by" to a user: Append on the row, AppendTo and Read on the user.
                ("prvAppendsprk_systemalert", "Global"),
                ("prvAppendToUser", "Global"),
                ("prvReadUser", "Global"),
            ],
        };

    /// <summary>What differs between a role file's privilege entries and its pinned set: a count that is not the pinned count, an entry
    /// outside the set (another privilege, or a pinned privilege at another depth), or a pinned entry that is absent.</summary>
    internal static List<string> ExactPrivilegeSetProblems(string role, string roleXml, IReadOnlyList<(string Privilege, string Depth)> pinned)
    {
        var held = XDocument.Parse(roleXml).Descendants().Where(e => e.Name.LocalName == "RolePrivilege")
            .Select(e => (Privilege: (string?)e.Attribute("name") ?? string.Empty, Depth: (string?)e.Attribute("level") ?? string.Empty))
            .ToList();
        bool Pinned((string Privilege, string Depth) h) => pinned.Any(p => Same(p.Privilege, h.Privilege) && Same(p.Depth, h.Depth));
        var problems = new List<string>();
        if (held.Count != pinned.Count)
            problems.Add($"{role}: holds {held.Count} privilege entr{(held.Count == 1 ? "y" : "ies")}, pinned to exactly {pinned.Count}");
        problems.AddRange(held.Where(h => !Pinned(h)).Select(h => $"{role}: holds {h.Privilege} at {h.Depth}, which is not in its pinned set"));
        problems.AddRange(pinned.Where(p => !held.Any(h => Same(h.Privilege, p.Privilege) && Same(h.Depth, p.Depth)))
            .Select(p => $"{role}: lacks {p.Privilege} at {p.Depth}"));
        return problems;
    }

    [Fact(DisplayName = "DEF-059, FR-18: Spaarke Decision Record Reader (Read on sprk_decisionrecord) and Spaarke System Alert Administrator (sprk_systemalert) hold exactly their pinned sets, and stay person roles for the writer-only rules")]
    public void PinnedRolesHoldExactlyTheirSet()
    {
        // the pin itself is literal
        Assert.Equal(new[] { DecisionRecordReader, SystemAlertAdmin }, ExactPrivilegeSets.Keys);
        Assert.Equal(new[] { ("prvReadsprk_DecisionRecord", "Global") }, ExactPrivilegeSets[DecisionRecordReader]);
        Assert.Equal(
            new[]
            {
                ("prvReadsprk_systemalert", "Global"), ("prvWritesprk_systemalert", "Global"), ("prvAppendsprk_systemalert", "Global"),
                ("prvAppendToUser", "Global"), ("prvReadUser", "Global"),
            },
            ExactPrivilegeSets[SystemAlertAdmin]);

        foreach (var (role, pinned) in ExactPrivilegeSets)
        {
            Assert.Contains(RoleClasses, c => c.Role == role);
            _ = LoadRoles(RolesDirectory, [role]); // present, parsable, names its own role
            var problems = ExactPrivilegeSetProblems(role, File.ReadAllText(Path.Combine(RolesDirectory, role + ".xml")), pinned);
            Assert.True(problems.Count == 0,
                "A pinned role's privilege set changed (ebilling-r1 DEF-059; admin-monitoring-list-r1 FR-18). The role exists to give its "
                + "pinned set and nothing else; a change needs the owner's approval and unified-access-control-r2's review:\n  "
                + string.Join("\n  ", problems));
        }

        // Not exempt: each role is in the person-role set, so no writer-only privilege can be added to it unseen.
        var personRoles = PersonRoles(SolutionsDirectory);
        Assert.All(ExactPrivilegeSets.Keys, role =>
        {
            Assert.Contains(role, personRoles.Keys);
            Assert.DoesNotContain(role, ExpectedAppUsersRoles);
        });
    }

    [Theory(DisplayName = "DEF-059 must-fire: a seeded copy of Spaarke Decision Record Reader with an added privilege, another depth, another table, another verb, a duplicate or no grant fails the pin")]
    [InlineData("add-baseline", "holds prvReadUser at Basic, which is not in its pinned set")]
    [InlineData("add-signal-read", "holds prvReadsprk_Signal at Global, which is not in its pinned set")]
    [InlineData("add-create", "holds prvCreatesprk_DecisionRecord at Global, which is not in its pinned set")]
    [InlineData("depth-deep", "holds prvReadsprk_DecisionRecord at Deep, which is not in its pinned set")]
    [InlineData("depth-basic", "lacks prvReadsprk_DecisionRecord at Global")]
    [InlineData("table-signal", "holds prvReadsprk_Signal at Global, which is not in its pinned set")]
    [InlineData("verb-write", "holds prvWritesprk_DecisionRecord at Global, which is not in its pinned set")]
    [InlineData("duplicate", "holds 2 privilege entries, pinned to exactly 1")]
    [InlineData("removed", "lacks prvReadsprk_DecisionRecord at Global")]
    public void PinnedRoleSetFiresOnASeededCopy(string mutation, string expected)
    {
        var doc = XDocument.Parse(File.ReadAllText(Path.Combine(RolesDirectory, DecisionRecordReader + ".xml")));
        var container = doc.Descendants().Single(e => e.Name.LocalName == "RolePrivileges");
        var grant = container.Elements().Single(e => e.Name.LocalName == "RolePrivilege");
        XElement Grant(string name, string level) => new(grant.Name, new XAttribute("name", name), new XAttribute("level", level));
        switch (mutation)
        {
            case "add-baseline": container.Add(Grant("prvReadUser", "Basic")); break;
            case "add-signal-read": container.Add(Grant("prvReadsprk_Signal", "Global")); break;
            case "add-create": container.Add(Grant("prvCreatesprk_DecisionRecord", "Global")); break;
            case "depth-deep": grant.SetAttributeValue("level", "Deep"); break;
            case "depth-basic": grant.SetAttributeValue("level", "Basic"); break;
            case "table-signal": grant.SetAttributeValue("name", "prvReadsprk_Signal"); break;
            case "verb-write": grant.SetAttributeValue("name", "prvWritesprk_DecisionRecord"); break;
            case "duplicate": container.Add(Grant("prvReadsprk_DecisionRecord", "Global")); break;
            case "removed": grant.Remove(); break;
            default: throw new ArgumentOutOfRangeException(nameof(mutation), mutation, null);
        }

        var problems = ExactPrivilegeSetProblems(DecisionRecordReader, doc.ToString(), ExactPrivilegeSets[DecisionRecordReader]);

        Assert.Contains($"{DecisionRecordReader}: {expected}", problems);
    }

    [Fact(DisplayName = "DEF-059 must-not-fire: the exact set in other casing passes; must-fire: Create on a Decision Record given to the reader is also caught by the writer-only rule")]
    public void PinnedRoleSetControls()
    {
        const string otherCasing = """<Role name="R"><RolePrivileges><RolePrivilege name="PRVREADSPRK_DECISIONRECORD" level="global" /></RolePrivileges></Role>""";
        Assert.Empty(ExactPrivilegeSetProblems("R", otherCasing, [("prvReadsprk_DecisionRecord", "Global")]));

        // The writer-only must-not-hold rule binds the reader too (it is a person role here, not AppUsers).
        var real = PersonRoles(SolutionsDirectory);
        var seeded = new Dictionary<string, IReadOnlyDictionary<string, string>>(real)
        {
            [DecisionRecordReader] = new Dictionary<string, string>(real[DecisionRecordReader], StringComparer.OrdinalIgnoreCase) { ["prvCreatesprk_DecisionRecord"] = "Global" },
        };
        Assert.Empty(ForbiddenHeld(real, MustNotHold));
        Assert.Contains(ForbiddenHeld(seeded, MustNotHold), f => f.StartsWith($"{DecisionRecordReader}: prvCreatesprk_DecisionRecord at Global", StringComparison.Ordinal));
    }

    // ── The System alerts table (admin-monitoring-list-r1 task 002, FR-18) ──────────────────────────────────────────────

    private const string SystemAlertTable = "sprk_systemalert";

    /// <summary>The only roles that hold a right on <c>sprk_systemalert</c>, each with its whole set on that table: the administrators' role,
    /// and the application's own role, which creates, reads and updates the rows and deletes none
    /// (<c>projects/admin-monitoring-list-r1/notes/002-role-rights.md</c> names it with the evidence). A change needs the owner's approval
    /// and unified-access-control-r2's review.</summary>
    internal static readonly IReadOnlyDictionary<string, (string Privilege, string Depth)[]> SystemAlertRights =
        new Dictionary<string, (string Privilege, string Depth)[]>(StringComparer.Ordinal)
        {
            [SystemAlertAdmin] = [("prvReadsprk_systemalert", "Global"), ("prvWritesprk_systemalert", "Global"), ("prvAppendsprk_systemalert", "Global")],
            [Writer] =
            [
                ("prvCreatesprk_systemalert", "Global"), ("prvReadsprk_systemalert", "Global"),
                ("prvWritesprk_systemalert", "Global"), ("prvAppendsprk_systemalert", "Global"),
            ],
        };

    /// <summary>What differs between one role's privilege entries on <c>sprk_systemalert</c> and its set in <see cref="SystemAlertRights"/>
    /// (no entry at all for a role that is not listed). An entry names the table when its name ends with it, in any casing.</summary>
    internal static List<string> SystemAlertRightProblems(string role, string roleXml)
    {
        var onTable = XDocument.Parse(roleXml).Descendants()
            .Where(e => e.Name.LocalName == "RolePrivilege"
                        && ((string?)e.Attribute("name") ?? string.Empty).Trim().EndsWith(SystemAlertTable, StringComparison.OrdinalIgnoreCase));
        return ExactPrivilegeSetProblems(role, new XElement("RolePrivileges", onTable).ToString(),
            SystemAlertRights.TryGetValue(role, out var rights) ? rights : []);
    }

    [Fact(DisplayName = "FR-18: only Spaarke System Alert Administrator and the application's own role hold rights on sprk_systemalert, each exactly its set; no other role file names the table")]
    public void SystemAlertTableIsHeldByItsTwoRolesOnly()
    {
        // Every role file in any Roles folder, the application's role included (PersonRoles leaves that one out).
        var files = ProcedureRolePrivilegeGuardTests.RoleFiles(SolutionsDirectory);
        Assert.All(SystemAlertRights.Keys, role => Assert.Contains(Path.Combine(RolesDirectory, role + ".xml"), files));

        var problems = files.Order(StringComparer.Ordinal)
            .SelectMany(f => SystemAlertRightProblems(Path.GetFileNameWithoutExtension(f), File.ReadAllText(f))).ToList();
        Assert.True(problems.Count == 0,
            "The rights on sprk_systemalert differ from the agreed ones (admin-monitoring-list-r1 FR-18: one role for administrators and the "
            + "application's own role, no other). Remove the right from the role file, or raise it with unified-access-control-r2:\n  "
            + string.Join("\n  ", problems));
    }

    [Fact(DisplayName = "FR-18 controls: Delete added to the administrators' role fails its pin; another role that names sprk_systemalert, or Delete on the application's role, fails; the role files as they are and a role without the table do not")]
    public void SystemAlertRightsFireOnAnAddedRight()
    {
        static string With(string roleXml, string privilege, string level)
        {
            var doc = XDocument.Parse(roleXml);
            doc.Descendants().Single(e => e.Name.LocalName == "RolePrivileges")
                .Add(new XElement("RolePrivilege", new XAttribute("name", privilege), new XAttribute("level", level)));
            return doc.ToString();
        }

        string RoleXml(string role) => File.ReadAllText(Path.Combine(RolesDirectory, role + ".xml"));

        // must-not-fire: the administrators' role as written, against its whole pinned set
        Assert.Empty(ExactPrivilegeSetProblems(SystemAlertAdmin, RoleXml(SystemAlertAdmin), ExactPrivilegeSets[SystemAlertAdmin]));
        // must-fire: the same file with one added right
        Assert.Equal(
            new[]
            {
                $"{SystemAlertAdmin}: holds 6 privilege entries, pinned to exactly 5",
                $"{SystemAlertAdmin}: holds prvDeletesprk_systemalert at Global, which is not in its pinned set",
            },
            ExactPrivilegeSetProblems(SystemAlertAdmin, With(RoleXml(SystemAlertAdmin), "prvDeletesprk_systemalert", "Global"), ExactPrivilegeSets[SystemAlertAdmin]));

        // must-not-fire: another role as it is, which holds rights on other tables only
        Assert.Empty(SystemAlertRightProblems(Core, RoleXml(Core)));
        // must-fire: the same role with a right on the table, at any depth and in any casing
        Assert.Contains($"{Core}: holds PRVREADSPRK_SYSTEMALERT at Basic, which is not in its pinned set",
            SystemAlertRightProblems(Core, With(RoleXml(Core), "PRVREADSPRK_SYSTEMALERT", "Basic")));

        // must-not-fire and must-fire: the application's own role has the table, without Delete
        Assert.Empty(SystemAlertRightProblems(Writer, RoleXml(Writer)));
        Assert.Contains($"{Writer}: holds prvDeletesprk_systemalert at Global, which is not in its pinned set",
            SystemAlertRightProblems(Writer, With(RoleXml(Writer), "prvDeletesprk_systemalert", "Global")));
    }

    // ── The ruled changes (task 046b) ──────────────────────────────────────────────────────────────────────────────────

    internal sealed record RuledChange(string Gap, string Role, string Table, string Privilege, string Depth, string From);

    private static string RuledChangesPath => Path.Combine(SourceScan.RepoRoot, "config", "feature-role-privileges.json");

    [Fact(DisplayName = "046b: the role files hold each ruled change (config/feature-role-privileges.json) at exactly its declared depth")]
    public void RuledChangesAreInTheRoleFiles()
    {
        var changes = LoadRuledChanges(RuledChangesPath);
        var problems = RuledChangeProblems(changes, LoadRoles(RolesDirectory, changes.Select(c => c.Role)));
        Assert.True(problems.Count == 0,
            "config/feature-role-privileges.json and the role files disagree. The config is what scripts/Set-FeatureRolePrivileges.ps1 "
            + "applies; correct whichever is wrong:\n  " + string.Join("\n  ", problems));
    }

    [Fact(DisplayName = "046b ruled-change controls: held deeper, shallower or not at all, a 'from' not below 'depth', and a duplicate are reported; an exact hold in other casing is not")]
    public void RuledChangeCheckFires()
    {
        var roles = new Dictionary<string, IReadOnlyDictionary<string, string>>
        {
            ["R"] = Privileges(("PRVEXACT", "Deep"), ("prvDeeper", "Global"), ("prvShallower", "Basic"), ("prvBackwards", "Deep")),
        };
        var changes = new RuledChange[]
        {
            new("G", "R", "t", "prvExact", "Deep", "None"),       // must-not-fire
            new("G", "R", "t", "prvDeeper", "Deep", "Basic"),
            new("G", "R", "t", "prvShallower", "Deep", "None"),
            new("G", "R", "t", "prvMissing", "Deep", "None"),
            new("G", "R", "t", "prvBackwards", "Deep", "Global"),
            new("G", "R", "t", "prvexact", "Deep", "None"),       // duplicate
        };

        Assert.Equal(
            new[]
            {
                "R: prvDeeper — role file holds Global, declared Deep",
                "R: prvShallower — role file holds Basic, declared Deep",
                "R: prvMissing — role file holds none, declared Deep",
                "R: prvBackwards — 'from' Global is not below 'depth' Deep",
                "R: prvexact — declared more than once",
            },
            RuledChangeProblems(changes, roles));
    }

    /// <summary>The role files the seeded proof puts back together for one ruled change: the change itself, and, when its role is ruled
    /// not standalone (<see cref="StandaloneExceptions"/>; it is held with a base role, so the base role meets its rows), each base
    /// role's Read of the same privilege. A base role the same gap lists for that privilege is put back to that entry's 'from'; one the
    /// config does not list is put back to this change's 'from' when it holds the privilege at this change's depth (ISS-042: Core and
    /// Basic hold the Office Add In User's Read through config/product-configuration-read-role.json); one another gap lists for that
    /// privilege is left alone, because that gap's own entry puts it back.</summary>
    internal static List<(string Role, string Privilege, string From)> PutBackGroup(
        RuledChange change, IReadOnlyList<RuledChange> changes, IEnumerable<string> baseRoles, Func<string, string?> heldDepth)
    {
        var group = new List<(string Role, string Privilege, string From)> { (change.Role, change.Privilege, change.From) };
        if (!StandaloneExceptions.ContainsKey(change.Role))
            return group;

        foreach (var baseRole in baseRoles)
        {
            var listed = changes.Where(c => Same(c.Role, baseRole) && Same(c.Privilege, change.Privilege)).ToList();
            var sameGap = listed.FirstOrDefault(c => c.Gap == change.Gap);
            if (sameGap is not null)
                group.Add((baseRole, change.Privilege, sameGap.From));
            else if (listed.Count == 0 && heldDepth(baseRole) is { } depth && Same(depth, change.Depth))
                group.Add((baseRole, change.Privilege, change.From));
        }

        return group;
    }

    [Fact(DisplayName = "046b seeded proof control: a standalone-exception change is put back with the base roles of its own gap or unlisted ones at its depth, never with another gap's")]
    public void PutBackGroupIsKeyedOnTheGap()
    {
        const string priv = "prvReadsprk_EventType_Ref";
        RuledChange office = new("ISS-A", Office, "t", priv, "Global", "Deep");
        RuledChange coreSameGap = new("ISS-A", Core, "t", priv, "Global", "Basic");
        RuledChange coreOtherGap = new("ISS-B", Core, "t", priv, "Global", "Basic");
        string[] baseRoles = [Core, Basic];
        string? Held(string role) => role == Basic ? "Global" : null;

        // The same gap lists Core: it goes back to that entry's 'from'; Basic is unlisted and holds the depth, so it goes back to the change's.
        Assert.Equal(
            new[] { (Office, priv, "Deep"), (Core, priv, "Basic"), (Basic, priv, "Deep") },
            PutBackGroup(office, [office, coreSameGap], baseRoles, Held));

        // Another gap lists Core for the privilege: Core is left to that gap even though it holds the depth (the bug: a privilege-only\r\n        // key put it back with this one).
        Assert.Equal(
            new[] { (Office, priv, "Deep"), (Basic, priv, "Deep") },
            PutBackGroup(office, [office, coreOtherGap], baseRoles, _ => "Global")); // Core holds the depth too, through the other gap

        // An unlisted base role that holds another depth is not touched; a change on a role that is not an exception goes back alone.
        Assert.Equal(new[] { (Office, priv, "Deep") }, PutBackGroup(office, [office], baseRoles, _ => "Deep"));
        Assert.Equal(new[] { (Core, priv, "Basic") }, PutBackGroup(coreSameGap, [office, coreSameGap], baseRoles, Held));
    }
    [Fact(DisplayName = "046b seeded proof (AC1): putting any one ruled change back to its earlier level in a copy of its role file fails the feature guard")]
    public void PuttingARuledChangeBackFailsTheGuard()
    {
        var changes = LoadRuledChanges(RuledChangesPath);
        var dir = Path.Combine(Path.GetTempPath(), "sprk-feature-roles-" + Guid.NewGuid().ToString("N"));
        try
        {
            Directory.CreateDirectory(dir);
            foreach (var file in Directory.EnumerateFiles(RolesDirectory, "*.xml"))
                File.Copy(file, Path.Combine(dir, Path.GetFileName(file)));
            var roleNames = Requirements.SelectMany(r => r.Roles).ToArray();
            var (unlistedBefore, staleBefore, changedBefore) = Ratchet(Gaps(Requirements, LoadRoles(dir, roleNames)), KnownGaps);
            Assert.Empty(unlistedBefore.Concat(staleBefore).Concat(changedBefore)); // the copy passes before any change is put back

            var misses = new List<string>();
            foreach (var change in changes)
            {
                // A role ruled not standalone (StandaloneExceptions) is held with a base role, so the guard asks its rows of the base role
                // too: its change is put back together with the base roles' Read of the same privilege at the same depth, whether the
                // config lists them (the same gap, and only that gap) or not (ISS-042: Basic and Core hold the Read the Office Add In User
                // role is raised with, through config/product-configuration-read-role.json). Any other change is put back alone.
                var baseRoles = RoleClasses.Where(c => c.Kind == RoleKind.Base).Select(c => c.Role).ToArray();
                var group = PutBackGroup(change, changes, baseRoles,
                    role => LoadRoles(dir, [role])[role].TryGetValue(change.Privilege, out var depth) ? depth : null);
                var originals = new Dictionary<string, string>();
                foreach (var member in group)
                {
                    var path = Path.Combine(dir, member.Role + ".xml");
                    var original = File.ReadAllText(path);
                    originals[path] = original;
                    var doc = XDocument.Parse(original);
                    var element = doc.Descendants().Single(e => e.Name.LocalName == "RolePrivilege" && Same((string?)e.Attribute("name") ?? "", member.Privilege));
                    if (Same(member.From, "None"))
                        element.Remove();
                    else
                        element.SetAttributeValue("level", member.From);
                    doc.Save(path);
                }

                var (unlisted, _, changed) = Ratchet(Gaps(Requirements, LoadRoles(dir, roleNames)), KnownGaps);
                if (!unlisted.Concat(changed).Any(s => s.Contains(": " + change.Privilege + " ", StringComparison.OrdinalIgnoreCase)))
                    misses.Add($"{change.Gap} {change.Role}: {change.Privilege} back to {change.From} — the guard did not fail");
                foreach (var (path, original) in originals)
                    File.WriteAllText(path, original);
            }

            Assert.Empty(misses);
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }

    internal sealed record Removal(string Gap, string Role, string Table, string Privilege, string ExpectedDepth);

    /// <summary>The config's "removals" block (fix round 2): privileges the owner ruled off a role. Only <c>-Remove</c> reads it.</summary>
    internal static IReadOnlyList<Removal> LoadRemovals(string path)
    {
        using var doc = JsonDocument.Parse(File.ReadAllText(path));
        return doc.RootElement.GetProperty("removals").EnumerateArray().Select(c => new Removal(
            c.GetProperty("gap").GetString()!, c.GetProperty("role").GetString()!, c.GetProperty("table").GetString()!,
            c.GetProperty("privilege").GetString()!, c.GetProperty("expectedDepth").GetString()!)).ToList();
    }

    /// <summary>Each removal whose role file still holds the privilege, that names an unknown depth, or that is listed twice or also added.</summary>
    internal static List<string> RemovalProblems(
        IReadOnlyList<Removal> removals, IReadOnlyList<RuledChange> changes, IReadOnlyDictionary<string, IReadOnlyDictionary<string, string>> roles)
    {
        var problems = new List<string>();
        var seen = new HashSet<(string, string)>();
        foreach (var r in removals)
        {
            var key = (r.Role, r.Privilege.ToLowerInvariant());
            if (!seen.Add(key)) problems.Add($"{r.Role}: {r.Privilege} — removed more than once");
            if (changes.Any(c => c.Role == r.Role && Same(c.Privilege, r.Privilege))) problems.Add($"{r.Role}: {r.Privilege} — both added and removed");
            if (Rank(r.ExpectedDepth) < 0) problems.Add($"{r.Role}: {r.Privilege} — expectedDepth {r.ExpectedDepth} is not a depth");
            if (roles.TryGetValue(r.Role, out var held) && held.TryGetValue(r.Privilege, out var level))
                problems.Add($"{r.Role}: {r.Privilege} — role file still holds it at {level}, the config removes it");
        }

        return problems;
    }

    [Fact(DisplayName = "046b fix round 2: the config's removals are absent from the role files and forbidden by a must-not-hold rule; putting one back fails both")]
    public void RemovalsAreAbsentFromTheRoleFilesAndForbidden()
    {
        var removals = LoadRemovals(RuledChangesPath);
        var changes = LoadRuledChanges(RuledChangesPath);
        // R1 (046b), the 80 of R3 (046c: Basic User is read-only on Spaarke tables), the 5 of ISS028 (correction rows: native write
        // hardening), the 38 of ASSIGN-3245 (#3245: person roles' Assign with no product use, owner 2026-11-26), the 8 of
        // APPONLY-AI-4013 (#4013: Basic and Core User's Reads on the app-only AI tables), the 6 of PROCESSINGJOB-4025 (#4025:
        // Office Add In User's non-Read privileges on sprk_processingjob) and the 6 of NOTIFICATIONOUTBOX-4168 (#4168: Core User's
        // non-Read privileges on sprk_notificationoutbox; its Read stays, at Deep from 1.4.0.1)
        Assert.Equal(144, removals.Count);
        Assert.Equal(80, removals.Count(r => r.Gap == "R3" && r.Role == Basic));
        Assert.Equal(5, removals.Count(r => r.Gap == WriterOnlyRemovalGap));
        Assert.Equal(38, removals.Count(r => r.Gap == "ASSIGN-3245"));
        Assert.Equal(8, removals.Count(r => r.Gap == "APPONLY-AI-4013"));
        Assert.Equal(6, removals.Count(r => r.Gap == "PROCESSINGJOB-4025"));
        Assert.Equal(6, removals.Count(r => r.Gap == "NOTIFICATIONOUTBOX-4168"));
        var personRoles = PersonRoles(SolutionsDirectory);
        var roles = LoadRoles(RolesDirectory, removals.Select(r => r.Role));

        // must-not-fire: the repo as it is
        Assert.Empty(RemovalProblems(removals, changes, roles));
        Assert.Empty(ForbiddenHeld(personRoles, MustNotHold));
        Assert.Empty(ReadOnlyProblems(personRoles[Basic], BasicUserPlatformPrivileges));

        foreach (var r in removals)
        {
            // each removed privilege is covered by a must-not-hold rule for that role (or, for Basic User's non-Read privileges, by the
            // read-only rule; for the ISS028 entries, by the writer-only guard), so the role file cannot get it back unseen. The
            // read-only rule allows Read on a Spaarke table, so a removed Basic User Read (APPONLY-AI-4013) needs a must-not-hold rule.
            var seededRole = new Dictionary<string, string>(personRoles[r.Role], StringComparer.OrdinalIgnoreCase) { [r.Privilege] = r.ExpectedDepth };
            var seeded = new Dictionary<string, IReadOnlyDictionary<string, string>>(personRoles) { [r.Role] = seededRole };
            if (r.Role == Basic && !Same(r.Privilege, "prvRead" + PrivilegeTable(r.Privilege)))
                Assert.Contains(ReadOnlyProblems(seededRole, BasicUserPlatformPrivileges), f => f.StartsWith($"{r.Privilege} at {r.ExpectedDepth}: ", StringComparison.Ordinal));
            else if (r.Gap == WriterOnlyRemovalGap)
                Assert.Contains(
                    WriterOnlyRatchet(WriterOnlyNativeWrites(seeded, [], WriterOnlyTables(), ExpectedAppUsersRoles), WriterOnlyNativeWriteBaseline).Unlisted,
                    f => f == $"{RoleFileSource}: {r.Role}: {r.Privilege} at {r.ExpectedDepth}");
            else
                Assert.Contains(ForbiddenHeld(seeded, MustNotHold), f => f.StartsWith($"{r.Role}: {r.Privilege} at {r.ExpectedDepth}", StringComparison.Ordinal));

            // must-fire: the role file holds it again
            var seededRoles = new Dictionary<string, IReadOnlyDictionary<string, string>>(roles) { [r.Role] = seededRole };
            Assert.Single(RemovalProblems(removals, changes, seededRoles), p => p.StartsWith($"{r.Role}: {r.Privilege} — role file still holds it", StringComparison.Ordinal));
        }

        // must-fire: listed twice, also added, a bad depth
        var first = removals[0];
        Assert.Contains(RemovalProblems([first, first], changes, roles), p => p.EndsWith("removed more than once", StringComparison.Ordinal));
        var added = changes.Append(new RuledChange("X", first.Role, first.Table, first.Privilege, "Deep", "None")).ToList();
        Assert.Contains(RemovalProblems(removals, added, roles), p => p.EndsWith("both added and removed", StringComparison.Ordinal));
        Assert.Contains(RemovalProblems([first with { ExpectedDepth = "Everywhere" }], changes, roles), p => p.Contains("is not a depth", StringComparison.Ordinal));
    }

    internal static IReadOnlyList<RuledChange> LoadRuledChanges(string path)
    {
        if (!File.Exists(path))
            throw new InvalidOperationException($"Ruled-change config is missing: {path}");
        using var doc = JsonDocument.Parse(File.ReadAllText(path));
        if (doc.RootElement.GetProperty("schemaVersion").GetInt32() != 1)
            throw new InvalidOperationException($"Unsupported schemaVersion in {path}.");
        var changes = doc.RootElement.GetProperty("changes").EnumerateArray().Select(c => new RuledChange(
            c.GetProperty("gap").GetString()!, c.GetProperty("role").GetString()!, c.GetProperty("table").GetString()!,
            c.GetProperty("privilege").GetString()!, c.GetProperty("depth").GetString()!, c.GetProperty("from").GetString()!)).ToList();
        if (changes.Count == 0)
            throw new InvalidOperationException($"{path} declares no change.");
        return changes;
    }

    /// <summary>Each ruled change the role files do not hold at exactly its depth, or that is malformed or repeated.</summary>
    internal static List<string> RuledChangeProblems(IReadOnlyList<RuledChange> changes, IReadOnlyDictionary<string, IReadOnlyDictionary<string, string>> roles)
    {
        var problems = new List<string>();
        var seen = new HashSet<(string, string)>();
        foreach (var c in changes)
        {
            if (!seen.Add((c.Role, c.Privilege.ToLowerInvariant())))
            {
                problems.Add($"{c.Role}: {c.Privilege} — declared more than once");
                continue;
            }

            var held = roles.TryGetValue(c.Role, out var p) && p.TryGetValue(c.Privilege, out var level) ? level : "none";
            if (!Same(held, c.Depth))
                problems.Add($"{c.Role}: {c.Privilege} — role file holds {held}, declared {c.Depth}");
            if (Rank(c.Depth) < 0 || (!Same(c.From, "None") && Rank(c.From) < 0) || Rank(c.From) >= Rank(c.Depth))
                problems.Add($"{c.Role}: {c.Privilege} — 'from' {c.From} is not below 'depth' {c.Depth}");
        }

        return problems;
    }

    // ── The release's role-privilege expectations carry the ruled set (task 046c fix round 2) ────────────────────────────────

    internal sealed record RoleExpectation(IReadOnlySet<string> Absent, IReadOnlyDictionary<string, string> Present);

    private static string ExpectationsDirectory => Path.Combine(SourceScan.RepoRoot, "scripts", "provisioning", "role-privilege-expectations");

    /// <summary>The expectations file of the highest version (<c>spaarkemaster-{version}.json</c>, compared as versions, not as text). The files
    /// are cumulative, so the newest one is the one a customer upgrade is checked against.</summary>
    internal static string NewestExpectationsFile(string directory)
    {
        var files = Directory.Exists(directory) ? Directory.GetFiles(directory, "spaarkemaster-*.json") : [];
        var versioned = files
            .Select(f => (File: f, Ok: Version.TryParse(Path.GetFileNameWithoutExtension(f)["spaarkemaster-".Length..], out var v), Version: v))
            .Where(x => x.Ok)
            .OrderByDescending(x => x.Version)
            .ToList();
        if (versioned.Count == 0)
            throw new InvalidOperationException($"No spaarkemaster-{{version}}.json expectations file in {directory}.");
        return versioned[0].File;
    }

    internal static IReadOnlyDictionary<string, RoleExpectation> LoadExpectations(string path)
    {
        using var doc = JsonDocument.Parse(File.ReadAllText(path));
        var result = new Dictionary<string, RoleExpectation>(StringComparer.Ordinal);
        foreach (var role in doc.RootElement.GetProperty("roles").EnumerateObject())
        {
            var absent = role.Value.TryGetProperty("absent", out var a)
                ? a.EnumerateArray().Select(x => x.GetString()!).ToHashSet(StringComparer.OrdinalIgnoreCase)
                : new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var present = role.Value.TryGetProperty("present", out var pr)
                ? pr.EnumerateObject().ToDictionary(x => x.Name, x => x.Value.GetString()!, StringComparer.OrdinalIgnoreCase)
                : new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            result[role.Name] = new RoleExpectation(absent, present);
        }

        return result;
    }

    /// <summary>What the expectations leave out of the ruled set: every removal must be in its role's <c>absent</c> list, and every change in
    /// its role's <c>present</c> list at exactly its depth. Without them a managed upgrade that leaves a removed privilege behind (or misses
    /// an added one) passes <c>Test-RolePrivilegeExpectations.ps1</c>.</summary>
    internal static List<string> ExpectationProblems(
        IReadOnlyList<Removal> removals, IReadOnlyList<RuledChange> changes, IReadOnlyDictionary<string, RoleExpectation> expectations)
    {
        var problems = new List<string>();
        foreach (var r in removals)
        {
            if (!expectations.TryGetValue(r.Role, out var e)) problems.Add($"{r.Role}: no entry in the expectations file (removal {r.Gap} {r.Privilege})");
            else if (!e.Absent.Contains(r.Privilege)) problems.Add($"{r.Role}: {r.Privilege} — removal {r.Gap} is not in the expectations' absent list");
        }

        foreach (var c in changes)
        {
            if (!expectations.TryGetValue(c.Role, out var e)) problems.Add($"{c.Role}: no entry in the expectations file (change {c.Gap} {c.Privilege})");
            else if (!e.Present.TryGetValue(c.Privilege, out var depth)) problems.Add($"{c.Role}: {c.Privilege} — change {c.Gap} is not in the expectations' present list");
            else if (!Same(depth, c.Depth)) problems.Add($"{c.Role}: {c.Privilege} — change {c.Gap} is expected at {depth}, the config declares {c.Depth}");
        }

        return problems;
    }

    /// <summary>Removal gaps that no expectations file carries yet, each with the newest expectations version it was raised against. The
    /// next release's role-privilege expectations file must carry their entries (managed stage-and-upgrade); then the gap leaves this list.
    /// ISS028 (correction rows: native write hardening, raised against 1.3.1.0) is carried by 1.3.2.0 and left the list; ASSIGN-3245
    /// (#3245, raised against 1.3.3.0) is carried by 1.3.4.0 and left it. APPONLY-AI-4013 (#4013: Basic and Core User's Reads on the
    /// app-only AI run and chat tables) and PROCESSINGJOB-4025 (#4025: Office Add In User's Create, Write, Delete, Share, Append and
    /// AppendTo on sprk_processingjob), both raised against 1.3.8.0, are carried by 1.3.9.0 and left it. NOTIFICATIONOUTBOX-4168 (#4168:
    /// Core User's Create, Write, Delete, Share, Append and AppendTo on sprk_notificationoutbox; its Read present: at Basic in 1.4.0.0, at Deep from 1.4.0.1 by the owner's
    /// decision of 2026-12-17), raised against 1.3.9.0, is carried by 1.4.0.0 and left it. None now.</summary>
    internal static readonly IReadOnlyDictionary<string, Version> PendingNextReleaseRemovalGaps =
        new Dictionary<string, Version>(StringComparer.Ordinal)
        {
        };

    /// <summary>Change gaps that no expectations file carries yet, each with the newest expectations version it was raised against; the same
    /// rule as <see cref="PendingNextReleaseRemovalGaps"/> for the config's <c>changes</c>: the published files are not edited, so the next
    /// release's expectations file must carry each entry in its role's present list; then the gap leaves this list. ISS-042 (event types
    /// readable at Global, raised against 1.3.2.0) and ISS-043 (Core User's AppendTo on the contact type table) are carried by 1.3.3.0.
    /// G5 (the Billing Administrator's Procedure grants from ebilling-r1 task 121, D-76, uac-r2 agreement e876f5b6ff, raised against
    /// 1.3.7.0) is carried by 1.3.8.0 (Create, Read and Write on sprk_procedure and Read on sprk_procedureversion, all Global) and left the
    /// list. NOTIFICATIONOUTBOX-4177 (#4177: Basic User's Read on sprk_notificationoutbox at Basic), raised against 1.3.9.0, is carried by
    /// 1.4.0.0 with NOTIFICATIONOUTBOX-4168 and left the list. CR2-AGENTPROFILE
    /// (specialist-legal-agents-contracts-r2 task 040, owner 2026-12-07 "User/Basic": Core User and Basic User Read on sprk_agentprofile and
    /// sprk_agentprofileversion at Basic) and ISS-084 (#4466: the Billing Administrator's Create on the three rate card tables at Basic), both
    /// raised against 1.4.0.1, are carried by 1.5.0.0 and left the list. None now. Core User's Read on the Procedure tables is NOT
    /// in the role source and not in the expectations (uac-r2 e0d6279d0a, option A): Deploy-EbillingBillingAdminRole.ps1 applies it per
    /// environment after every release import.</summary>
    internal static readonly IReadOnlyDictionary<string, Version> PendingNextReleaseChangeGaps =
        new Dictionary<string, Version>(StringComparer.Ordinal)
        {
        };

    /// <summary>One expectations file: its version and its roles.</summary>
    internal sealed record ExpectationsRelease(Version Version, IReadOnlyDictionary<string, RoleExpectation> Roles);

    /// <summary>Every <c>spaarkemaster-{version}.json</c> in <paramref name="directory"/>, oldest first.</summary>
    internal static IReadOnlyList<ExpectationsRelease> LoadAllExpectations(string directory) =>
        Directory.GetFiles(directory, "spaarkemaster-*.json")
            .Select(f => (File: f, Ok: Version.TryParse(Path.GetFileNameWithoutExtension(f)["spaarkemaster-".Length..], out var v), Version: v))
            .Where(x => x.Ok)
            .OrderBy(x => x.Version)
            .Select(x => new ExpectationsRelease(x.Version!, LoadExpectations(x.File)))
            .ToList();

    /// <summary>The pending ratchet. Reported: a pending gap with no removal in the config; a raised-against version with no expectations
    /// file; each expectations file NEWER than the raised-against version that does not carry an entry of the gap in its role's absent list
    /// (that release must carry it); and each entry of the gap that the newest file carries (stale: the gap leaves the pending list).</summary>
    internal static List<string> PendingRemovalProblems(
        IReadOnlyList<Removal> removals, IReadOnlyDictionary<string, Version> pendingGaps, IReadOnlyList<ExpectationsRelease> releases)
    {
        var problems = new List<string>();
        var newest = releases.MaxBy(r => r.Version);
        foreach (var (gap, raised) in pendingGaps.OrderBy(p => p.Key, StringComparer.Ordinal))
        {
            var entries = removals.Where(r => r.Gap == gap).ToList();
            if (entries.Count == 0) problems.Add($"{gap}: a pending gap with no removal in the config");
            if (!releases.Any(r => r.Version == raised)) problems.Add($"{gap}: raised against expectations {raised}, but there is no such expectations file");

            foreach (var release in releases.Where(r => r.Version > raised).OrderBy(r => r.Version))
                foreach (var r in entries)
                    if (!(release.Roles.TryGetValue(r.Role, out var e) && e.Absent.Contains(r.Privilege)))
                        problems.Add($"{release.Version}: {r.Role}: {r.Privilege} — the next release's expectations must carry gap {gap} (raised against "
                            + $"{raised}) in the role's absent list; taking it off a managed role needs a managed stage-and-upgrade");

            if (newest is not null)
                foreach (var r in entries)
                    if (newest.Roles.TryGetValue(r.Role, out var e) && e.Absent.Contains(r.Privilege))
                        problems.Add($"{r.Role}: {r.Privilege} — removal {gap} is pending but the newest expectations file ({newest.Version}) carries it; take {gap} off the pending list");
        }

        return problems;
    }

    /// <summary>The pending-change ratchet, as <see cref="PendingRemovalProblems"/> for changes: a pending gap with no change in the config; a
    /// raised-against version with no expectations file; each expectations file NEWER than the raised-against version that does not carry an
    /// entry of the gap in its role's present list at the declared depth; and each entry of the gap that the newest file carries (stale: the
    /// gap leaves the pending list).</summary>
    internal static List<string> PendingChangeProblems(
        IReadOnlyList<RuledChange> changes, IReadOnlyDictionary<string, Version> pendingGaps, IReadOnlyList<ExpectationsRelease> releases)
    {
        var problems = new List<string>();
        var newest = releases.MaxBy(r => r.Version);
        bool Carries(ExpectationsRelease release, RuledChange c) =>
            release.Roles.TryGetValue(c.Role, out var e) && e.Present.TryGetValue(c.Privilege, out var depth) && Same(depth, c.Depth);

        foreach (var (gap, raised) in pendingGaps.OrderBy(p => p.Key, StringComparer.Ordinal))
        {
            var entries = changes.Where(c => c.Gap == gap).ToList();
            if (entries.Count == 0) problems.Add($"{gap}: a pending gap with no change in the config");
            if (!releases.Any(r => r.Version == raised)) problems.Add($"{gap}: raised against expectations {raised}, but there is no such expectations file");

            foreach (var release in releases.Where(r => r.Version > raised).OrderBy(r => r.Version))
                foreach (var c in entries.Where(c => !Carries(release, c)))
                    problems.Add($"{release.Version}: {c.Role}: {c.Privilege} — the next release's expectations must carry gap {gap} (raised against "
                        + $"{raised}) in the role's present list at {c.Depth}");

            if (newest is not null)
                foreach (var c in entries.Where(c => Carries(newest, c)))
                    problems.Add($"{c.Role}: {c.Privilege} — change {gap} is pending but the newest expectations file ({newest.Version}) carries it; take {gap} off the pending list");
        }

        return problems;
    }

    [Fact(DisplayName = "ISS-042 pending change gaps: a newer expectations file without a pending gap's entries fails; one with them passes and flags the entries stale; without the pending list the entries fail the carry check")]
    public void PendingChangeGapsAreARatchet()
    {
        var allChanges = LoadRuledChanges(RuledChangesPath);
        var allReleases = LoadAllExpectations(ExpectationsDirectory);

        // The real files and list are held by NewestExpectationsFileCarriesTheRuledSet (it fails once a newer file leaves a pending entry out,
        // and flags the entries stale once one carries them, which is the signal to take the gap off the list), so this test does not read
        // them: its controls stay valid after that. Only non-vacuity reads the config: every pending gap names a change in it.
        Assert.All(PendingNextReleaseChangeGaps.Keys, g => Assert.Contains(allChanges, c => c.Gap == g));

        // The controls below replay ISS-042's history on a local map, so they keep firing after the list changes: raised against
        // 1.3.2.0, before a later release carried it. Only the files up to the raised-against version count as the releases of that
        // moment. The entries are the three roles the gap first named, local too, so no control depends on the config's present entries.
        const string gap = "ISS-042";
        var raised = new Version(1, 3, 2, 0);
        var pendingGaps = new Dictionary<string, Version>(StringComparer.Ordinal) { [gap] = raised };
        var releases = allReleases.Where(r => r.Version <= raised).ToList();
        var newest = releases[^1];
        Assert.Equal(raised, newest.Version);
        RuledChange[] pending =
        [
            new(gap, Basic, "sprk_eventtype_ref", "prvReadsprk_EventType_Ref", "Global", "Deep"),
            new(gap, Core, "sprk_eventtype_ref", "prvReadsprk_EventType_Ref", "Global", "Deep"),
            new(gap, Office, "sprk_eventtype_ref", "prvReadsprk_EventType_Ref", "Global", "Deep"),
        ];
        var next = new Version(newest.Version.Major, newest.Version.Minor, newest.Version.Build + 1, 0);

        IReadOnlyDictionary<string, RoleExpectation> WithPresent(IEnumerable<RuledChange> entries, string? depthOverride = null)
        {
            var copy = newest.Roles.ToDictionary(x => x.Key, x => x.Value);
            foreach (var c in entries)
                copy[c.Role] = new RoleExpectation(copy[c.Role].Absent,
                    copy[c.Role].Present.Append(new(c.Privilege.ToUpperInvariant(), depthOverride ?? c.Depth.ToLowerInvariant())).ToDictionary(x => x.Key, x => x.Value, StringComparer.OrdinalIgnoreCase));
            return copy;
        }

        // must-not-fire: that moment's files with the gap pending
        Assert.Empty(PendingChangeProblems(pending, pendingGaps, releases));

        // must-fire: without the pending list, each pending change fails the carry check
        var carry = ExpectationProblems([], pending, newest.Roles);
        Assert.All(pending, c => Assert.Contains(carry, p => p.StartsWith($"{c.Role}: {c.Privilege} — change {c.Gap} is not in the expectations' present list", StringComparison.Ordinal)));

        // must-fire: a newer expectations file that does not carry the gap's entries
        var without = releases.Append(new ExpectationsRelease(next, newest.Roles)).ToList();
        var missing = PendingChangeProblems(pending, pendingGaps, without);
        Assert.Equal(pending.Length, missing.Count);
        Assert.All(pending, c => Assert.Contains(missing, p => p.StartsWith($"{next}: {c.Role}: {c.Privilege} — the next release's expectations must carry gap {gap}", StringComparison.Ordinal)));

        // must-fire: a newer file that carries only some of them (or one at another depth) still fails for the rest
        var partial = releases.Append(new ExpectationsRelease(next, WithPresent(pending.Take(2)))).ToList();
        Assert.Single(PendingChangeProblems(pending, pendingGaps, partial), p => p.StartsWith($"{next}: ", StringComparison.Ordinal));
        var wrongDepth = releases.Append(new ExpectationsRelease(next, WithPresent(pending, "Deep"))).ToList();
        Assert.Equal(pending.Length, PendingChangeProblems(pending, pendingGaps, wrongDepth).Count);

        // must-not-fire for the carry (other casing), must-fire stale: a newer file that carries all of them flags each pending entry
        var withThem = releases.Append(new ExpectationsRelease(next, WithPresent(pending))).ToList();
        Assert.Equal(
            pending.Select(c => $"{c.Role}: {c.Privilege} — change {gap} is pending but the newest expectations file ({next}) carries it; take {gap} off the pending list"),
            PendingChangeProblems(pending, pendingGaps, withThem));

        // must-fire stale: the raised-against file itself (the newest) carries an entry
        foreach (var c in pending)
        {
            var seeded = releases.Take(releases.Count - 1).Append(new ExpectationsRelease(newest.Version, WithPresent([c]))).ToList();
            Assert.Equal(
                new[] { $"{c.Role}: {c.Privilege} — change {gap} is pending but the newest expectations file ({newest.Version}) carries it; take {gap} off the pending list" },
                PendingChangeProblems(pending, pendingGaps, seeded));
        }

        // must-fire: a pending gap with no change, and a raised-against version with no file
        Assert.Equal(new[] { "NOPE: a pending gap with no change in the config" },
            PendingChangeProblems(pending, new Dictionary<string, Version>(StringComparer.Ordinal) { ["NOPE"] = newest.Version }, releases));
        var unknown = new Dictionary<string, Version>(StringComparer.Ordinal) { [gap] = new Version(9, 9, 9, 9) };
        Assert.Equal(new[] { $"{gap}: raised against expectations 9.9.9.9, but there is no such expectations file" },
            PendingChangeProblems(pending, unknown, releases));
    }

    [Fact(DisplayName = "046c fix 2: every removal of config/feature-role-privileges.json is in the newest role-privilege expectations file's absent list, every change in its present list")]
    public void NewestExpectationsFileCarriesTheRuledSet()
    {
        var allRemovals = LoadRemovals(RuledChangesPath);
        var allChanges = LoadRuledChanges(RuledChangesPath);
        var file = NewestExpectationsFile(ExpectationsDirectory);
        var expectations = LoadExpectations(file);

        // The pending gaps (the next release's expectations file takes them) are left out here, and held by their own ratchet, which
        // fails once a newer expectations file than the one a gap was raised against leaves the gap's entries out.
        // ISS028 left the list when 1.3.2.0 carried it; ASSIGN-3245 (#3245) left it when 1.3.4.0 carried it; APPONLY-AI-4013 (#4013)
        // and PROCESSINGJOB-4025 (#4025) left it when 1.3.9.0 carried them; NOTIFICATIONOUTBOX-4168 (#4168) left it when 1.4.0.0 carried it.
        // None pending now.
        Assert.Equal(Array.Empty<string>(), PendingNextReleaseRemovalGaps.Keys.Order(StringComparer.Ordinal).ToArray());
        var pendingProblems = PendingRemovalProblems(allRemovals, PendingNextReleaseRemovalGaps, LoadAllExpectations(ExpectationsDirectory));
        Assert.True(pendingProblems.Count == 0, "Pending removal gaps:\n  " + string.Join("\n  ", pendingProblems));
        var removals = allRemovals.Where(r => !PendingNextReleaseRemovalGaps.ContainsKey(r.Gap)).ToList();
        // The same for changes (ISS-042): held by PendingChangeProblems, which fails once a newer file leaves them out.
        var pendingChangeProblems = PendingChangeProblems(allChanges, PendingNextReleaseChangeGaps, LoadAllExpectations(ExpectationsDirectory));
        Assert.True(pendingChangeProblems.Count == 0, "Pending change gaps:\n  " + string.Join("\n  ", pendingChangeProblems));
        var changes = allChanges.Where(c => !PendingNextReleaseChangeGaps.ContainsKey(c.Gap)).ToList();

        // must-not-fire: the repo as it is
        Assert.Empty(ExpectationProblems(removals, changes, expectations));
        Assert.True(removals.Count > 0 && changes.Count > 0, "the check is vacuous without removals and changes");

        // must-fire: each removal dropped from absent, and each change dropped from present or moved to another depth, is reported
        foreach (var r in removals)
        {
            var seeded = expectations.ToDictionary(x => x.Key, x => x.Value);
            seeded[r.Role] = new RoleExpectation(expectations[r.Role].Absent.Where(a => !Same(a, r.Privilege)).ToHashSet(StringComparer.OrdinalIgnoreCase), expectations[r.Role].Present);
            Assert.Contains(ExpectationProblems(removals, changes, seeded), p => p.StartsWith($"{r.Role}: {r.Privilege} — removal", StringComparison.Ordinal));
        }

        foreach (var c in changes)
        {
            var dropped = expectations[c.Role].Present.Where(x => !Same(x.Key, c.Privilege)).ToDictionary(x => x.Key, x => x.Value, StringComparer.OrdinalIgnoreCase);
            var seeded = expectations.ToDictionary(x => x.Key, x => x.Value);
            seeded[c.Role] = new RoleExpectation(expectations[c.Role].Absent, dropped);
            Assert.Contains(ExpectationProblems(removals, changes, seeded), p => p.StartsWith($"{c.Role}: {c.Privilege} — change", StringComparison.Ordinal) && p.Contains("not in the expectations' present list", StringComparison.Ordinal));

            var moved = new Dictionary<string, string>(dropped, StringComparer.OrdinalIgnoreCase) { [c.Privilege] = Same(c.Depth, "Basic") ? "Deep" : "Basic" };
            seeded[c.Role] = new RoleExpectation(expectations[c.Role].Absent, moved);
            Assert.Contains(ExpectationProblems(removals, changes, seeded), p => p.StartsWith($"{c.Role}: {c.Privilege} — change", StringComparison.Ordinal) && p.Contains("is expected at", StringComparison.Ordinal));
        }

        // must-fire: a role with no entry at all
        var noRole = expectations.Where(x => x.Key != removals[0].Role).ToDictionary(x => x.Key, x => x.Value);
        Assert.Contains(ExpectationProblems(removals, changes, noRole), p => p.StartsWith($"{removals[0].Role}: no entry", StringComparison.Ordinal));

        // must-not-fire: other casing, and entries the config does not list
        var recased = expectations.ToDictionary(
            x => x.Key,
            x => new RoleExpectation(x.Value.Absent.Select(a => a.ToUpperInvariant()).ToHashSet(StringComparer.OrdinalIgnoreCase), x.Value.Present.ToDictionary(y => y.Key.ToLowerInvariant(), y => y.Value.ToUpperInvariant(), StringComparer.OrdinalIgnoreCase)));
        Assert.Empty(ExpectationProblems(removals, changes, recased));
        var extra = expectations.ToDictionary(
            x => x.Key,
            x => new RoleExpectation(x.Value.Absent.Append("prvReadsprk_NotInTheConfig").ToHashSet(StringComparer.OrdinalIgnoreCase), x.Value.Present.Append(new("prvReadsprk_AlsoNotInTheConfig", "Deep")).ToDictionary(y => y.Key, y => y.Value, StringComparer.OrdinalIgnoreCase)));
        Assert.Empty(ExpectationProblems(removals, changes, extra));
    }

    [Fact(DisplayName = "046c fix 2 pending gaps: a newer expectations file without a pending gap's entries fails; one with them passes and flags the entries stale; without the pending list the entries fail the carry check")]
    public void PendingRemovalGapsAreARatchet()
    {
        var allRemovals = LoadRemovals(RuledChangesPath);
        var changes = LoadRuledChanges(RuledChangesPath);
        var allReleases = LoadAllExpectations(ExpectationsDirectory);

        // must-not-fire: the real files and list (no gap is pending; 1.3.9.0 carries APPONLY-AI-4013 and PROCESSINGJOB-4025, 1.4.0.0
        // carries NOTIFICATIONOUTBOX-4168)
        Assert.Empty(PendingRemovalProblems(allRemovals, PendingNextReleaseRemovalGaps, allReleases));

        // The controls below replay ISS028's history, whatever gaps are pending now: raised against 1.3.1.0, before
        // 1.3.2.0 carried it. Only the files up to the raised-against version count as the releases of that moment.
        var raised = new Version(1, 3, 1, 0);
        var pendingGaps = new Dictionary<string, Version>(StringComparer.Ordinal) { [WriterOnlyRemovalGap] = raised };
        var releases = allReleases.Where(r => r.Version <= raised).ToList();
        var newest = releases[^1];
        var pending = allRemovals.Where(r => r.Gap == WriterOnlyRemovalGap).ToList();
        Assert.NotEmpty(pending);
        Assert.Equal(raised, newest.Version);

        // must-not-fire: that moment's files with the gap pending
        Assert.Empty(PendingRemovalProblems(allRemovals, pendingGaps, releases));

        // must-fire stale, on the real files: had ISS028 stayed pending, 1.3.2.0 (which carries it) flags each entry
        var newestReal = allReleases[^1];
        Assert.True(newestReal.Version > raised, "the real files have no release after the one ISS028 was raised against");
        Assert.Equal(
            pending.Select(r => $"{r.Role}: {r.Privilege} — removal {r.Gap} is pending but the newest expectations file ({newestReal.Version}) carries it; take {r.Gap} off the pending list"),
            PendingRemovalProblems(allRemovals, pendingGaps, allReleases));

        // must-fire: without the pending list, each pending removal fails the carry check
        foreach (var r in pending)
            Assert.Contains(ExpectationProblems(allRemovals, changes, newest.Roles), p => p.StartsWith($"{r.Role}: {r.Privilege} — removal {r.Gap} is not in", StringComparison.Ordinal));

        var next = new Version(newest.Version.Major, newest.Version.Minor, newest.Version.Build + 1, 0);
        IReadOnlyDictionary<string, RoleExpectation> WithPending(IReadOnlyDictionary<string, RoleExpectation> roles, IEnumerable<Removal> entries)
        {
            var copy = roles.ToDictionary(x => x.Key, x => x.Value);
            foreach (var r in entries)
                copy[r.Role] = new RoleExpectation(copy[r.Role].Absent.Append(r.Privilege.ToUpperInvariant()).ToHashSet(StringComparer.OrdinalIgnoreCase), copy[r.Role].Present);
            return copy;
        }

        // must-fire (F4): a newer expectations file (seeded in memory) that does not carry the gap's entries
        var withoutThem = releases.Append(new ExpectationsRelease(next, newest.Roles)).ToList();
        var missing = PendingRemovalProblems(allRemovals, pendingGaps, withoutThem);
        Assert.Equal(pending.Count, missing.Count);
        Assert.All(pending, r => Assert.Contains(missing, p => p.StartsWith($"{next}: {r.Role}: {r.Privilege} — the next release's expectations must carry gap {r.Gap}", StringComparison.Ordinal)
            && p.Contains("managed stage-and-upgrade", StringComparison.Ordinal)));

        // must-fire (F4): a newer file that carries only some of them still fails for the rest
        var partial = releases.Append(new ExpectationsRelease(next, WithPending(newest.Roles, pending.Take(1)))).ToList();
        Assert.Equal(pending.Count - 1, PendingRemovalProblems(allRemovals, pendingGaps, partial).Count(p => p.StartsWith($"{next}: ", StringComparison.Ordinal)));

        // must-not-fire for the carry, must-fire stale: a newer file that carries all of them passes and flags each pending entry stale
        var withThem = releases.Append(new ExpectationsRelease(next, WithPending(newest.Roles, pending))).ToList();
        Assert.Equal(
            pending.Select(r => $"{r.Role}: {r.Privilege} — removal {r.Gap} is pending but the newest expectations file ({next}) carries it; take {r.Gap} off the pending list"),
            PendingRemovalProblems(allRemovals, pendingGaps, withThem));

        // must-fire stale: the raised-against file itself (the newest) carries an entry
        foreach (var r in pending)
        {
            var seeded = releases.Take(releases.Count - 1).Append(new ExpectationsRelease(newest.Version, WithPending(newest.Roles, [r]))).ToList();
            Assert.Equal(
                new[] { $"{r.Role}: {r.Privilege} — removal {r.Gap} is pending but the newest expectations file ({newest.Version}) carries it; take {r.Gap} off the pending list" },
                PendingRemovalProblems(allRemovals, pendingGaps, seeded));
        }

        // must-fire: a pending gap with no removal, and a raised-against version with no file
        var none = new Dictionary<string, Version>(StringComparer.Ordinal) { ["NOPE"] = newest.Version };
        Assert.Equal(new[] { "NOPE: a pending gap with no removal in the config" }, PendingRemovalProblems(allRemovals, none, releases));
        var unknown = new Dictionary<string, Version>(StringComparer.Ordinal) { [WriterOnlyRemovalGap] = new Version(9, 9, 9, 9) };
        Assert.Equal(new[] { $"{WriterOnlyRemovalGap}: raised against expectations 9.9.9.9, but there is no such expectations file" },
            PendingRemovalProblems(allRemovals, unknown, releases));
    }

    [Fact(DisplayName = "046c fix 2: the newest expectations file is chosen by version, not by name; none is an error")]
    public void NewestExpectationsFileIsChosenByVersion()
    {
        var dir = Path.Combine(Path.GetTempPath(), "frp-expect-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            Assert.Throws<InvalidOperationException>(() => NewestExpectationsFile(dir));
            foreach (var v in new[] { "1.2.4.0", "1.10.0.0", "1.3.0.0" })
                File.WriteAllText(Path.Combine(dir, $"spaarkemaster-{v}.json"), "{}");
            File.WriteAllText(Path.Combine(dir, "spaarkemaster-notes.json"), "{}");
            Assert.Equal("spaarkemaster-1.10.0.0.json", Path.GetFileName(NewestExpectationsFile(dir)));
            Assert.Throws<InvalidOperationException>(() => NewestExpectationsFile(Path.Combine(dir, "missing")));
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }

        // the real folder resolves to a file whose name carries a version
        Assert.Matches(@"^spaarkemaster-\d+\.\d+\.\d+\.\d+\.json$", Path.GetFileName(NewestExpectationsFile(ExpectationsDirectory)));
    }

    // ── Basic User is read-only on Spaarke tables (task 046c) ──────────────────────────────────────────────────────────────

    /// <summary>Owner ruling 2026-11-06 (projects/field-mapping-server-write-path-r1/notes/decisions.md, "Basic User is read-only on
    /// Spaarke tables"): on every Spaarke table (<c>sprk_*</c>) Spaarke Basic User holds Read and nothing else. Creating, updating,
    /// deleting, filing, assigning or sharing Spaarke records needs Spaarke Core User. The platform privileges every user needs are out
    /// of scope; they are listed here by name, not inferred, so a privilege the rule does not recognise fails instead of passing as
    /// "platform". Change this list only for a platform (non-<c>sprk_</c>) privilege, in the same change as the role file.</summary>
    internal static readonly string[] BasicUserPlatformPrivileges =
        """
        prvActivateSynchronousWorkflow prvAddressBook prvAppendAccount prvAppendActionCard prvAppendActivity prvAppendAppUserSetting
        prvAppendArticle prvAppendCalendar prvAppendCategory prvAppendChannelPropertyGroup prvAppendConnection prvAppendContact
        prvAppendConvertRule prvAppendCustomerRelationship prvAppendEmailTemplate prvAppendEnvironmentVariableDefinition
        prvAppendExpiredProcess prvAppendFeedback prvAppendImport prvAppendImportFile prvAppendImportMap prvAppendKnowledgeArticle
        prvAppendKnowledgeArticleViews prvAppendKnowledgeBaseRecord prvAppendLanguageLocale prvAppendMailbox
        prvAppendMailboxTrackingFolder prvAppendMailMergeTemplate prvAppendmsdyn_AIBFeedbackLoop prvAppendmsdyn_AIEvent
        prvAppendmsdyn_dmsrequest prvAppendmsdyn_dmsrequeststatus prvAppendmsdyn_favoriteknowledgearticle prvAppendmsdyn_kbattachment
        prvAppendNewProcess prvAppendNote prvAppendPersonalDocumentTemplate prvAppendPost prvAppendPostFollow prvAppendReport
        prvAppendRoutingRule prvAppendSharePointData prvAppendSharePointDocument prvAppendSharePointDocumentLocation prvAppendSLA
        prvAppendSLAKPIInstance prvAppendSocialProfile prvAppendSyncError prvAppendToAccount prvAppendToActionCard prvAppendToActivity
        prvAppendToArticleTemplate prvAppendToAsyncOperation prvAppendToCalendar prvAppendtoCategory prvAppendToChannelPropertyGroup
        prvAppendToConnection prvAppendToContact prvAppendToConvertRule prvAppendToCustomerRelationship prvAppendToEmailServerProfile
        prvAppendToEnvironmentVariableDefinition prvAppendToExpanderEvent prvAppendToExpiredProcess prvAppendToFeedback
        prvAppendToImport prvAppendToImportFile prvAppendToImportMap prvAppendToKnowledgeArticle prvAppendToKnowledgeArticleViews
        prvAppendToKnowledgeBaseRecord prvAppendToLanguageLocale prvAppendToMailMergeTemplate prvAppendTomsdyn_aidocumenttemplate
        prvAppendTomsdyn_AIModel prvAppendTomsdyn_dmsrequest prvAppendTomsdyn_dmsrequeststatus
        prvAppendTomsdyn_favoriteknowledgearticle prvAppendTomsdyn_kbattachment prvAppendToNewProcess prvAppendToNote
        prvAppendToPersonalDocumentTemplate prvAppendToPost prvAppendToQueue prvAppendToReport prvAppendToRoutingRule
        prvAppendToSettingDefinition prvAppendToSharePointData prvAppendToSharePointDocument prvAppendToSharePointDocumentLocation
        prvAppendToSharePointSite prvAppendToSLA prvAppendToSLAKPIInstance prvAppendToSocialProfile prvAppendToSyncError
        prvAppendToTraceLog prvAppendToTransactionCurrency prvAppendToTranslationProcess prvAppendToUser prvAppendToUserSettings
        prvAppendToWorkflow prvAppendToWorkflowSession prvAppendTraceLog prvAppendTransactionCurrency prvAppendTranslationProcess
        prvAppendUser prvAppendWorkflow prvAppendWorkflowSession prvAssignAccount prvAssignActivity prvAssignAsyncOperation
        prvAssignCallbackRegistration prvAssignConnection prvAssignContact prvAssignConvertRule prvAssignCustomerRelationship
        prvAssignEmailSignature prvAssignEmailTemplate prvAssignImport prvAssignImportFile prvAssignImportMap prvAssignKnowledgeArticle
        prvAssignKnowledgeArticleViews prvAssignMailMergeTemplate prvAssignmsdyn_dmsrequest prvAssignmsdyn_dmsrequeststatus
        prvAssignmsdyn_kbattachment prvAssignNote prvAssignPersonalDocumentTemplate prvAssignReport prvAssignRoutingRule
        prvAssignSharePointDocument prvAssignSharePointDocumentLocation prvAssignSharePointSite prvAssignSLA prvAssignSLAKPIInstance
        prvAssignSocialProfile prvAssignSyncError prvAssignUserEntityInstanceData prvAssignUserForm prvAssignUserQuery
        prvAssignUserQueryVisualizations prvAssignWorkflow prvAssignWorkflowSession prvBulkEdit prvCreateAccount prvCreateActionCard
        prvCreateActionCardUserSettings prvCreateActivity prvCreateAppUserSetting prvCreateCallbackRegistration prvCreateConnection
        prvCreateContact prvCreateCustomerRelationship prvCreateEmailSignature prvCreateEmailTemplate prvCreateExchangeSyncIdMapping
        prvCreateExpiredProcess prvCreateImport prvCreateImportFile prvCreateImportMap prvCreateKnowledgeArticleViews
        prvCreateMailboxTrackingFolder prvCreateMailMergeTemplate prvCreatemsdyn_AIBFeedbackLoop prvCreatemsdyn_AIEvent
        prvCreatemsdyn_customcontrolextendedsettings prvCreatemsdyn_dmsrequest prvCreatemsdyn_dmsrequeststatus
        prvCreatemsdyn_favoriteknowledgearticle prvCreatemsdyn_richtextfile prvCreatemsdyn_timelinepin prvCreateNewProcess
        prvCreateNote prvCreatePersonalDocumentTemplate prvCreatePost prvCreatePostFollow prvCreateReport prvCreateSharePointData
        prvCreateSharePointDocument prvCreateSharePointDocumentLocation prvCreateSocialProfile prvCreateSyncError prvCreateTraceLog
        prvCreatetrait prvCreateTranslationProcess prvCreateUserApplicationMetadata prvCreateUserEntityInstanceData
        prvCreateUserEntityUISettings prvCreateUserForm prvCreateUserQuery prvCreateUserQueryVisualizations prvCreateUserSettings
        prvCreateWorkflow prvCreateWorkflowSession prvDeleteAccount prvDeleteActionCardUserSettings prvDeleteActivity
        prvDeleteCallbackRegistration prvDeleteConnection prvDeleteContact prvDeleteCustomerRelationship prvDeleteEmailSignature
        prvDeleteEmailTemplate prvDeleteExchangeSyncIdMapping prvDeleteExpiredProcess prvDeleteImport prvDeleteImportFile
        prvDeleteImportMap prvDeleteMailboxTrackingFolder prvDeleteMailMergeTemplate prvDeletemsdyn_AIEvent prvDeletemsdyn_dmsrequest
        prvDeletemsdyn_dmsrequeststatus prvDeletemsdyn_favoriteknowledgearticle prvDeletemsdyn_timelinepin prvDeleteNewProcess
        prvDeleteNote prvDeletePersonalDocumentTemplate prvDeletePostFollow prvDeleteReport prvDeleteSocialProfile prvDeleteSyncError
        prvDeleteTranslationProcess prvDeleteUserApplicationMetadata prvDeleteUserEntityInstanceData prvDeleteUserEntityUISettings
        prvDeleteUserForm prvDeleteUserQuery prvDeleteUserQueryVisualizations prvDeleteUserSettings prvDeleteWorkflow
        prvDeleteWorkflowSession prvDocumentGeneration prvExportToExcel prvFlow prvGoOffline prvMailMerge prvMerge prvOneDrive prvPrint
        prvReadAccount prvReadACIViewMapper prvReadActionCard prvReadActionCardUserSettings prvReadActivity prvReadAppConfigMaster
        prvReadApplicationFile prvReadAppModule prvReadappnotification prvReadAppUserSetting prvReadArticle prvReadArticleTemplate
        prvReadAsyncOperation prvReadAttribute prvReadAttributeMap prvReadAuthorizationServer prvReadAzureServiceConnection
        prvReadBusinessUnit prvReadCallbackRegistration prvReadCanvasAppExtendedMetadata prvReadCategory prvReadChannelAccessProfile
        prvReadChannelPropertyGroup prvReadComplexControl prvReadConnection prvReadConnectionRole prvReadconnector prvReadContact
        prvReadConvertRule prvReadCustomerRelationship prvReadCustomization prvReadDelveActionHub prvReaddesktopflowbinary
        prvReaddesktopflowmodule prvReadDocumentTemplate prvReadDuplicateRule prvReadEmailServerProfile prvReadEmailSignature
        prvReadEmailTemplate prvReadEntity prvReadEntityDataProvider prvReadEntityKey prvReadEntityMap
        prvReadEnvironmentVariableDefinition prvReadExchangeSyncIdMapping prvReadExpanderEvent prvReadExpiredProcess
        prvReadExternalParty prvReadFeedback prvReadflowsession prvReadGoal prvReadGoalRollupQuery prvReadHierarchyRule prvReadImport
        prvReadImportFile prvReadImportMap prvReadInteractionForEmail prvReadKnowledgeArticle prvReadKnowledgeArticleViews
        prvReadKnowledgeBaseRecord prvReadLanguageLocale prvReadLicense prvReadMailbox prvReadMailboxTrackingFolder
        prvReadMailMergeTemplate prvReadMCPServer prvReadMCPTool prvReadMetric prvReadMobileOfflineProfile
        prvReadmsdyn_AIBDatasetsContainer prvReadmsdyn_AIBFeedbackLoop prvReadmsdyn_AIEvent prvReadmsdyn_AIModel prvReadmsdyn_AIOdLabel
        prvReadmsdyn_AITemplate prvReadmsdyn_customcontrolextendedsettings prvReadmsdyn_dmsrequest prvReadmsdyn_dmsrequeststatus
        prvReadmsdyn_favoriteknowledgearticle prvReadmsdyn_kbattachment prvReadmsdyn_richtextfile prvReadmsdyn_timelinepin
        prvReadNewProcess prvReadNewsArticle prvReadNote prvReadOfficeGraphDocument prvReadOptionSet prvReadOrganization
        prvReadOrganizationSetting prvReadPartnerApplication prvReadPersonalDocumentTemplate prvReadPluginAssembly prvReadPluginType
        prvReadPosition prvReadPost prvReadPostFollow prvReadProfileRule prvReadQuery prvReadQueue prvReadRecommendedDocument
        prvReadRelationship prvReadRelationshipRole prvReadReport prvReadRole prvReadRoutingRule prvReadSavedQueryVisualizations
        prvReadSdkMessage prvReadSdkMessageProcessingStep prvReadSdkMessageProcessingStepImage prvReadSettingDefinition
        prvReadSharePointData prvReadSharePointDocument prvReadSharePointDocumentLocation prvReadSharePointSite prvReadSLA
        prvReadSLAKPIInstance prvReadSocialProfile prvReadSuggestionCardTemplate prvReadSyncError prvReadSystemApplicationMetadata
        prvReadSystemForm prvReadTeam prvReadTraceLog prvReadtrait prvReadTransactionCurrency prvReadTranslationProcess prvReadUser
        prvReadUserApplicationMetadata prvReadUserEntityInstanceData prvReadUserEntityUISettings prvReadUserForm prvReadUserQuery
        prvReadUserQueryVisualizations prvReadUserSettings prvReaduxagentcomponent prvReadWebResource prvReadWebWizard
        prvReadWizardAccessPrivilege prvReadWizardPage prvReadWorkflow prvReadworkflowbinary prvReadWorkflowMetadata
        prvReadWorkflowSession prvSearchAvailability prvShareAccount prvShareActionCardUserSettings prvShareActivity
        prvShareCallbackRegistration prvShareConnection prvShareContact prvShareConvertRule prvShareCustomerRelationship
        prvShareEmailTemplate prvShareImport prvShareImportFile prvShareImportMap prvShareKnowledgeArticle
        prvShareKnowledgeArticleViews prvShareMailMergeTemplate prvSharemsdyn_dmsrequest prvSharemsdyn_dmsrequeststatus
        prvSharemsdyn_kbattachment prvShareNote prvSharePersonalDocumentTemplate prvShareReport prvShareRoutingRule
        prvShareSharePointDocumentLocation prvShareSharePointSite prvShareSLA prvShareSLAKPIInstance prvShareSocialProfile
        prvShareSyncError prvShareUserEntityInstanceData prvShareUserEntityUISettings prvShareUserForm prvShareUserQuery
        prvShareUserQueryVisualizations prvShareWorkflow prvShareWorkflowSession prvSyncToOutlook prvUseOfficeApps prvUseTabletApp
        prvWebMailMerge prvWorkflowExecution prvWriteAccount prvWriteActionCard prvWriteActionCardUserSettings prvWriteActivity
        prvWriteAppUserSetting prvWriteArticle prvWriteAsyncOperation prvWriteCallbackRegistration prvWriteConnection prvWriteContact
        prvWriteCustomerRelationship prvWriteEmailSignature prvWriteEmailTemplate prvWriteExchangeSyncIdMapping prvWriteExpanderEvent
        prvWriteExpiredProcess prvWriteImport prvWriteImportFile prvWriteImportMap prvWriteKnowledgeArticle
        prvWriteKnowledgeArticleViews prvWriteMailbox prvWriteMailboxTrackingFolder prvWriteMailMergeTemplate
        prvWritemsdyn_customcontrolextendedsettings prvWritemsdyn_dmsrequest prvWritemsdyn_dmsrequeststatus
        prvWritemsdyn_favoriteknowledgearticle prvWritemsdyn_kbattachment prvWritemsdyn_richtextfile prvWriteNewProcess prvWriteNote
        prvWritePersonalDocumentTemplate prvWriteReport prvWriteSharePointData prvWriteSharePointDocument
        prvWriteSharePointDocumentLocation prvWriteSocialProfile prvWriteSyncError prvWritetrait prvWriteTranslationProcess
        prvWriteUserApplicationMetadata prvWriteUserEntityInstanceData prvWriteUserEntityUISettings prvWriteUserForm prvWriteUserQuery
        prvWriteUserQueryVisualizations prvWriteUserSettings prvWriteWorkflow prvWriteWorkflowSession
        """.Split(new[] { ' ', '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries);

    private static bool IsSpaarkeTable(string table) => table.StartsWith("sprk_", StringComparison.OrdinalIgnoreCase);

    /// <summary>What breaks the read-only rule in <paramref name="held"/> (a role's privileges, name to level): a privilege other than Read
    /// on a Spaarke table; a privilege that is neither Read on a Spaarke table nor in <paramref name="platform"/>; a platform entry that
    /// names a Spaarke table; a platform entry the role does not hold (the list stays exact).</summary>
    internal static List<string> ReadOnlyProblems(IReadOnlyDictionary<string, string> held, IReadOnlyCollection<string> platform)
    {
        var platformSet = new HashSet<string>(platform, StringComparer.OrdinalIgnoreCase);
        var problems = new List<string>();
        foreach (var (name, level) in held.OrderBy(kv => kv.Key, StringComparer.OrdinalIgnoreCase))
        {
            var table = PrivilegeTable(name);
            if (table is not null && IsSpaarkeTable(table))
            {
                if (!Same(name, "prvRead" + table))
                    problems.Add($"{name} at {level}: Basic User holds only Read on a Spaarke table ({table})");
            }
            else if (!platformSet.Contains(name))
            {
                problems.Add($"{name} at {level}: neither Read on a Spaarke table nor in the named platform list (add it to the list only if it is a platform privilege)");
            }
        }

        foreach (var p in platformSet.Order(StringComparer.OrdinalIgnoreCase))
        {
            if (p.Contains("sprk", StringComparison.OrdinalIgnoreCase))
                problems.Add($"{p}: the platform list names a Spaarke-table privilege");
            else if (!held.ContainsKey(p))
                problems.Add($"{p}: in the platform list but not held by the role (remove it from the list)");
        }

        return problems;
    }

    [Fact(DisplayName = "046c: Spaarke Basic User holds only Read on every Spaarke table; its other privileges are the named platform list")]
    public void BasicUserIsReadOnlyOnSpaarkeTables()
    {
        var held = LoadRoles(RolesDirectory, [Basic])[Basic];
        // the rule is not vacuous: the role reads Spaarke tables, and the list is the role's platform set
        Assert.True(held.Keys.Count(k => PrivilegeTable(k) is { } t && IsSpaarkeTable(t)) >= 100, "Basic User reads fewer than 100 Spaarke tables: wrong file?");
        Assert.True(BasicUserPlatformPrivileges.Length >= 400, "The platform list is too short to be the role's platform set.");
        Assert.Equal(BasicUserPlatformPrivileges.Length, BasicUserPlatformPrivileges.Distinct(StringComparer.OrdinalIgnoreCase).Count());

        var problems = ReadOnlyProblems(held, BasicUserPlatformPrivileges);
        Assert.True(problems.Count == 0,
            "Spaarke Basic User is read-only on Spaarke tables (owner 2026-11-06, task 046c). A feature that writes, files, assigns or shares "
            + "Spaarke records needs Spaarke Core User; raise a role change with unified-access-control-r2:\n  " + string.Join("\n  ", problems));
    }

    [Fact(DisplayName = "046c read-only controls: Create, Write, Delete, Append, AppendTo, Assign or Share on a Spaarke table, an unlisted or unparsable privilege, a list entry on a Spaarke table and a stale list entry are reported; Read at any depth and a listed platform privilege are not")]
    public void ReadOnlyRuleFires()
    {
        string[] platform = ["prvCreateAccount", "prvReadContact"];
        // must-not-fire: Read on a Spaarke table at every depth and in other casing; the listed platform privileges at any depth
        Assert.Empty(ReadOnlyProblems(
            Privileges(("prvReadsprk_Matter", "Global"), ("PRVREADSPRK_PROJECT", "Basic"), ("prvReadsprk_Event", "Deep"), ("prvCreateAccount", "Global"), ("prvreadcontact", "Basic")),
            platform));

        // must-fire: every non-Read verb on a Spaarke table, in any casing
        foreach (var verb in new[] { "Create", "Write", "Delete", "Append", "AppendTo", "Assign", "Share" })
        {
            var name = $"prv{verb}sprk_Matter";
            var found = ReadOnlyProblems(Privileges(("prvCreateAccount", "Basic"), ("prvReadContact", "Basic"), (name.ToUpperInvariant(), "Basic")), platform);
            Assert.Equal(new[] { $"{name.ToUpperInvariant()} at Basic: Basic User holds only Read on a Spaarke table (SPRK_MATTER)" }, found);
        }

        // must-fire: a privilege the rule cannot classify (unknown verb on a Spaarke table; an unlisted platform privilege)
        var unknown = ReadOnlyProblems(Privileges(("prvCreateAccount", "Basic"), ("prvReadContact", "Basic"), ("prvExportsprk_Matter", "Global"), ("prvWriteContact", "Basic")), platform);
        Assert.Equal(2, unknown.Count);
        Assert.StartsWith("prvExportsprk_Matter at Global: neither Read on a Spaarke table nor in the named platform list", unknown[0], StringComparison.Ordinal);
        Assert.StartsWith("prvWriteContact at Basic: neither Read on a Spaarke table nor in the named platform list", unknown[1], StringComparison.Ordinal);

        // must-fire: the list itself names a Spaarke-table privilege (it cannot carry one past the rule), or an entry the role does not hold
        var held = Privileges(("prvCreateAccount", "Basic"), ("prvReadContact", "Basic"), ("prvWritesprk_Matter", "Basic"));
        Assert.Equal(
            new[] { "prvWritesprk_Matter at Basic: Basic User holds only Read on a Spaarke table (sprk_Matter)", "prvWritesprk_Matter: the platform list names a Spaarke-table privilege" },
            ReadOnlyProblems(held, [.. platform, "prvWritesprk_Matter"]));
        Assert.Equal(new[] { "prvDeleteAccount: in the platform list but not held by the role (remove it from the list)" },
            ReadOnlyProblems(Privileges(("prvCreateAccount", "Basic"), ("prvReadContact", "Basic")), [.. platform, "prvDeleteAccount"]));
    }

    [Fact(DisplayName = "046c seeded proof: putting any one of the config's Basic User R3 removals back on a copy of the role file fails the read-only rule, and so does a new unlisted platform privilege")]
    public void ReadOnlyRuleFiresOnSeededRoleFiles()
    {
        // The R3 removals (046c: Basic User's non-Read privileges). Basic User's APPONLY-AI-4013 removals are Reads, which the read-only
        // rule allows; the must-not-hold rule covers them (RemovalsAreAbsentFromTheRoleFilesAndForbidden).
        var removals = LoadRemovals(RuledChangesPath).Where(r => r.Role == Basic && r.Gap == "R3").ToList();
        Assert.Equal(80, removals.Count);
        var dir = Path.Combine(Path.GetTempPath(), "sprk-feature-roles-" + Guid.NewGuid().ToString("N"));
        try
        {
            Directory.CreateDirectory(dir);
            var path = Path.Combine(dir, Basic + ".xml");
            var original = File.ReadAllText(Path.Combine(RolesDirectory, Basic + ".xml"));
            File.WriteAllText(path, original);
            Assert.Empty(ReadOnlyProblems(LoadRoles(dir, [Basic])[Basic], BasicUserPlatformPrivileges)); // must-not-fire: the copy as it is

            var misses = new List<string>();
            foreach (var r in removals)
            {
                AddPrivilege(dir, Basic, r.Privilege, r.ExpectedDepth);
                var found = ReadOnlyProblems(LoadRoles(dir, [Basic])[Basic], BasicUserPlatformPrivileges);
                if (found.Count != 1 || !found[0].StartsWith($"{r.Privilege} at {r.ExpectedDepth}: Basic User holds only Read on a Spaarke table", StringComparison.Ordinal))
                    misses.Add($"{r.Privilege}: [{string.Join("; ", found)}]");
                File.WriteAllText(path, original);
            }

            Assert.Empty(misses);

            AddPrivilege(dir, Basic, "prvWriteSomePlatformTable", "Basic"); // must-fire: not in the list, not a Spaarke-table Read
            Assert.Equal(new[] { "prvWriteSomePlatformTable at Basic: neither Read on a Spaarke table nor in the named platform list (add it to the list only if it is a platform privilege)" },
                ReadOnlyProblems(LoadRoles(dir, [Basic])[Basic], BasicUserPlatformPrivileges));
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }

    // ── G5: invoice readers are never wider than core readers (field-mapping-server-write-path-r1 task 032b-1, Q-U1) ──────

    private const string InvoiceRead = "prvReadsprk_invoice";
    private static readonly string[] CoreReads = ["prvReadsprk_matter", "prvReadsprk_project", "prvReadsprk_workassignment"];

    /// <summary>
    /// Every role whose Read on <c>sprk_invoice</c> is deeper than its shallowest Read on the three core tables (an absent core Read
    /// is shallower than any depth): such a role would show an invoice's copies of core-record values (its description, priority
    /// and attorney and paralegal display copies, design notes/task-032b-design.md §2) to people who cannot read the core record. An
    /// invoice Read at a level the scan does not know is reported too (fail closed).
    /// </summary>
    internal static List<string> InvoiceReaderProblems(IReadOnlyDictionary<string, IReadOnlyDictionary<string, string>> roles)
    {
        var problems = new List<string>();
        foreach (var (role, privileges) in roles.OrderBy(r => r.Key, StringComparer.Ordinal))
        {
            if (!privileges.TryGetValue(InvoiceRead, out var invoice))
                continue;
            if (Rank(invoice) < 0)
            {
                problems.Add($"{role}: {InvoiceRead} at an unknown level '{invoice}'");
                continue;
            }

            var shallowest = CoreReads
                .Select(p => (Privilege: p, Level: privileges.TryGetValue(p, out var l) ? l : "none"))
                .OrderBy(x => Rank(x.Level))
                .First();
            if (Rank(invoice) > Rank(shallowest.Level))
                problems.Add($"{role}: {InvoiceRead} at {invoice} is wider than {shallowest.Privilege} at {shallowest.Level}");
        }

        return problems;
    }

    [Fact(DisplayName = "032b-1 G5: no role reads invoices more widely than it reads matters, projects and work assignments")]
    public void InvoiceReadIsNeverWiderThanCoreRead()
    {
        var files = RoleFileNames(RolesDirectory);
        var roles = LoadRoles(RolesDirectory, files);
        Assert.Contains(roles, r => r.Value.ContainsKey(InvoiceRead)); // not vacuous: some role reads invoices

        var problems = InvoiceReaderProblems(roles);
        Assert.True(problems.Count == 0,
            "An invoice carries copies of core-record values, so its readers must be a subset of the core record's (task 032b, "
            + "Q-U1). Raise the core Read or lower the invoice Read with unified-access-control-r2:\n  " + string.Join("\n  ", problems));
    }

    [Fact(DisplayName = "032b-1 G5 controls: a seeded role with invoice Read at Global and matter Read at Local fails; equal depths and no invoice Read pass")]
    public void InvoiceReadCheckFires()
    {
        var dir = Path.Combine(Path.GetTempPath(), "sprk-feature-roles-" + Guid.NewGuid().ToString("N"));
        try
        {
            Directory.CreateDirectory(dir);
            void Seed(string name, params (string Privilege, string Level)[] privileges) => File.WriteAllText(
                Path.Combine(dir, name + ".xml"),
                new XDocument(new XElement("Role", new XAttribute("name", name),
                    new XElement("RolePrivileges", privileges.Select(p =>
                        new XElement("RolePrivilege", new XAttribute("name", p.Privilege), new XAttribute("level", p.Level)))))).ToString());

            Seed("Wide", ("prvReadsprk_Invoice", "Global"), ("prvReadsprk_matter", "Local"), ("prvReadsprk_project", "Global"), ("prvReadsprk_workassignment", "Global"));
            Seed("NoCore", ("prvReadsprk_invoice", "Basic"), ("prvReadsprk_matter", "Basic"), ("prvReadsprk_project", "Basic"));
            Seed("Unknown", ("prvReadsprk_invoice", "Org"), ("prvReadsprk_matter", "Global"), ("prvReadsprk_project", "Global"), ("prvReadsprk_workassignment", "Global"));
            Seed("Equal", ("prvReadsprk_invoice", "Deep"), ("prvReadsprk_matter", "Deep"), ("prvReadsprk_project", "Global"), ("prvReadsprk_workassignment", "Deep"));
            Seed("NoInvoice", ("prvReadsprk_matter", "Basic"));

            var problems = InvoiceReaderProblems(LoadRoles(dir, ["Wide", "NoCore", "Unknown", "Equal", "NoInvoice"]));

            Assert.Equal(new[]
            {
                "NoCore: prvReadsprk_invoice at Basic is wider than prvReadsprk_workassignment at none",
                "Unknown: prvReadsprk_invoice at an unknown level 'Org'",
                "Wide: prvReadsprk_invoice at Global is wider than prvReadsprk_matter at Local",
            }, problems);
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }

    // ── The scan ────────────────────────────────────────────────────────────────────────────────────────────────────────

    internal sealed record Gap(string Feature, string Privilege, string MinDepth, string Held, string[] Roles)
    {
        internal string Describe() =>
            $"{Feature}: {Privilege} at {MinDepth} or deeper in [{string.Join(" + ", Roles)}] — held: {Held}";
    }

    /// <summary>Every requirement that no role of its set holds at its depth or deeper, with the deepest depth the set holds ("none"
    /// when no role of the set holds the privilege).</summary>
    internal static List<Gap> Gaps(IEnumerable<Requirement> requirements, IReadOnlyDictionary<string, IReadOnlyDictionary<string, string>> roles)
    {
        var gaps = new List<Gap>();
        foreach (var r in requirements)
        {
            var deepest = r.Roles
                .Select(role => roles.TryGetValue(role, out var p) && p.TryGetValue(r.Privilege, out var level) ? level : null)
                .Where(level => level is not null)
                .Select(level => level!)
                .OrderByDescending(Rank)
                .FirstOrDefault();
            if (deepest is null || Rank(deepest) < Rank(r.MinDepth))
                gaps.Add(new Gap(r.Feature, r.Privilege, r.MinDepth, deepest ?? "none", r.Roles));
        }

        return gaps;
    }

    /// <summary>
    /// Each named role's privileges (name, case-insensitive → level) from <c>{directory}/{role}.xml</c>. A file that is missing,
    /// unparsable, names another role or holds no privilege throws: the guard never reads an absent role as "no gap".
    /// </summary>
    internal static IReadOnlyDictionary<string, IReadOnlyDictionary<string, string>> LoadRoles(string directory, IEnumerable<string> roleNames)
    {
        var result = new Dictionary<string, IReadOnlyDictionary<string, string>>(StringComparer.Ordinal);
        foreach (var name in roleNames.Distinct(StringComparer.Ordinal))
        {
            var path = Path.Combine(directory, name + ".xml");
            if (!File.Exists(path))
                throw new InvalidOperationException($"Role file for '{name}' is missing: {path}");
            XDocument doc;
            try
            {
                doc = XDocument.Parse(File.ReadAllText(path));
            }
            catch (System.Xml.XmlException ex)
            {
                throw new InvalidOperationException($"Role file for '{name}' is unparsable: {path} ({ex.Message})", ex);
            }

            var declared = (string?)doc.Root?.Attribute("name");
            if (!string.Equals(declared, name, StringComparison.Ordinal))
                throw new InvalidOperationException($"Role file {path} names role '{declared}', not '{name}'.");
            var privileges = doc.Descendants().Where(e => e.Name.LocalName == "RolePrivilege")
                .Select(e => ((string?)e.Attribute("name") ?? string.Empty, (string?)e.Attribute("level") ?? string.Empty))
                .ToArray();
            if (privileges.Length == 0)
                throw new InvalidOperationException($"Role file for '{name}' holds no privileges: {path}");
            result[name] = Privileges(privileges);
        }

        return result;
    }

    private static IReadOnlyDictionary<string, string> Privileges(params (string Name, string Level)[] privileges)
    {
        var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var (name, level) in privileges)
        {
            if (!map.TryGetValue(name, out var existing) || Rank(level) > Rank(existing))
                map[name] = level;
        }

        return map;
    }

    private static bool Same(string a, string b) => string.Equals(a, b, StringComparison.OrdinalIgnoreCase);

    /// <summary>The depth's rank; an unknown level ranks below Basic, so it never meets a requirement.</summary>
    private static int Rank(string level) => Array.FindIndex(DepthOrder, d => Same(d, level));
}
