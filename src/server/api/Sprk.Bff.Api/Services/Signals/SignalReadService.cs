using System.Collections.Frozen;
using System.Globalization;
using System.Security.Claims;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using System.Xml.Linq;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Query;
using Spaarke.Dataverse;
using Sprk.Bff.Api.Api.Filters;
using Sprk.Bff.Api.Infrastructure.Dataverse;
using Sprk.Bff.Api.Services.Access;
using Sprk.Bff.Api.Services.Ai.Context;
using Sprk.Bff.Api.Services.Ai.Membership;
using Sprk.Bff.Api.Services.Dataverse;
using Sprk.Bff.Api.Services.Finance;
using Sprk.Bff.Api.Services.Identity;
using Sprk.Bff.Api.Services.Signals.Actions;

namespace Sprk.Bff.Api.Services.Signals;

// =====================================================================================================================
// Ontology platform R1 task 038 (D-15, FR-24, FR-54; D-34..D-36, D-42, D-44; D-129/D-137): the ONE way the worklist
// reads Signals. It runs the worklist configuration's FetchXML AS THE CALLER, drops every row whose core record the
// caller cannot read, keeps a Do-lane row only when its subject is the caller's own work, and orders each lane by D-42.
//
// COMPONENT JUSTIFICATION (CLAUDE.md section 11).
//   Existing: SignalCoreRecordAccess (task 036) decides ONE Signal (a Signal-keyed route); RecordRouteAccessAuthorizationFilter
//     (uac-r2) authorizes one record id per route. Neither filters a LIST by each row's core record. EventOwnershipScope
//     (task 097) is "my events" as an OData clause; OwnedChildWrite.ForPersonColumns names the person column per table.
//   Extension: SignalCoreRecordAccess answers per id with two reads each (Signal + core); calling it per row is one query per
//     row, which the POML's escalation trigger forbids. This service applies the SAME rules (caller-identity reads, the
//     catalog-named core table, uac-r2's core taxonomy, no-core = Do lane + caller reads the subject) as ONE batched read per
//     core type per 100 ids, and reuses the two existing person mechanisms for "mine".
//   Cost of doing nothing: no route reads sprk_signal, and reading as the caller alone shows every Console User in the BU
//     tree the Signals (sentence and evidence) on matters they cannot open and every colleague's overdue work (#17).
// =====================================================================================================================

/// <summary>Which worklist set the route returns (task 050's row: the two lanes, or one of the three secondary sets).</summary>
public enum WorklistSet
{
    /// <summary>The Decide and Do lanes: open and acknowledged, not suppressed. Ordered by D-42.</summary>
    Lanes,

    /// <summary>Resolved today in each item's own time zone (D-25 as amended by D-129).</summary>
    ClosedToday,

    /// <summary>Open or acknowledged Signals whose suppression date is in the future.</summary>
    Suppressed,

    /// <summary>Resolved within the configured window but not today in the item's own time zone.</summary>
    ClosedEarlier,

    /// <summary>
    /// Task 045 (D-47), read record first since task 226 (D-231, #2015): the Decision Record tab. Every Decision Record the ontology
    /// writer created (<see cref="WriterCreatedRecord"/>) and the caller's own read returns, decided within
    /// <see cref="SignalReadService.DecidedWindowDays"/> days (<c>sprk_decidedon</c>), newest first on the client. A record that resolved
    /// Signals is listed once under each of them the caller's worklist read admits (the configuration's <c>closedEarlier</c> query, narrowed
    /// to those Signals, under every rule of the other sets), so each review of a Signal reviewed twice is its own row; a record none of
    /// whose Signals is admitted is absent. An email-gate record (it resolves none) is in its group's <see cref="WorklistGroup.Records"/>,
    /// and so, since task 235 (D-234), is a Record Procedure, invoice-level billing (D-236: not a line decision) or assign-firm record that
    /// resolved none, under its core record only;
    /// any other record that resolved no Signal is not listed.
    /// </summary>
    Decided,
}

/// <summary>What <see cref="SignalReadService.ReadAsync"/> decided.</summary>
public enum SignalReadOutcome
{
    /// <summary>The caller's visible Signals (possibly none).</summary>
    Ok,

    /// <summary>The caller could not be resolved to a Dataverse user: #1312's single 403 (D-29).</summary>
    CallerUnresolved,

    /// <summary>A fault (configuration, Dataverse, volume cap): 503. Never a partial list and never the empty list.</summary>
    Unavailable,
}

/// <summary>The route's answer.</summary>
/// <param name="Outcome">The decision.</param>
/// <param name="Response">The body when <see cref="Outcome"/> is <see cref="SignalReadOutcome.Ok"/>.</param>
/// <param name="Reason">A short machine reason for an <see cref="SignalReadOutcome.Unavailable"/> answer (logged, not row data).</param>
public sealed record SignalReadResult(SignalReadOutcome Outcome, WorklistResponse? Response, string? Reason = null)
{
    public static readonly SignalReadResult CallerUnresolved = new(SignalReadOutcome.CallerUnresolved, null);

    public static SignalReadResult Unavailable(string reason) => new(SignalReadOutcome.Unavailable, null, reason);
}

/// <summary>The worklist body: always both lanes, each a list of core-record groups (task 051's <c>WorklistCore</c> cards).</summary>
/// <param name="Waiting">spaarke-intake-pipeline-r1 (owner, 2026-12-11): the <c>lanes</c> set's open Decide items the caller cannot act on
/// now, taken OUT of the Decide lane so "To decide" and its counts list only what the caller can decide: an item whose core table has a
/// claim handler (<see cref="IWorkItemClaimHandler"/>) and whose claim is someone else's, or unclaimed and not claimable by the caller.
/// Grouped by core record as the Decide lane is, each row with its <c>claim</c>, so a record's own page (Record Decisions) can say the item
/// is pending and who holds it without offering it as a decision. Every row here passed the same read rules as a lane row (the caller
/// read it before this change; nothing new is exposed). Null, and not serialized, in every other set, on a one-Work-Item read, and when
/// there is none.</param>
public sealed record WorklistResponse(
    string Set,
    IReadOnlyList<WorklistLaneGroups> Lanes,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] IReadOnlyList<WorklistGroup>? Waiting = null);

/// <summary>One lane's groups, in display order.</summary>
public sealed record WorklistLaneGroups(string Lane, IReadOnlyList<WorklistGroup> Groups);

/// <summary>A core record's items (D-34/D-36), or the caller's "Not filed" items (D-35) when <see cref="Core"/> is null.</summary>
/// <param name="Records">Task 226 (D-231): <see cref="WorklistSet.Decided"/> only. The email-gate Decision Records in this group (D-139:
/// they resolve no Signal), each listed with its summary and no Open: there is no Work Item behind it to reopen. Read AS THE CALLER, only
/// when the caller's own read returns the communication the record was made on, and kept by the record's own core-record stamp (the
/// caller's read of the core returns it); with no core record, in a Not filed group. Task 235 (D-234): also the Record Procedure,
/// invoice-level billing (D-236: never a line decision) and assign-firm Decision Records that resolved no Signal, read AS THE CALLER only
/// when the caller's own read returns their core record, kept by the same core-record rule, and never in a Not filed group. Carried
/// without its steps or follow-ons.
/// Null, and not serialized, in every other set and when the group has none.</param>
public sealed record WorklistGroup(
    WorklistCoreRecord? Core,
    bool NotFiled,
    IReadOnlyList<WorklistItemRow> Items,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] IReadOnlyList<WorklistDecisionRecord>? Records = null);

/// <summary>The catalog-driven identity of a core record (task 051's <c>WorklistCore</c>). No field is type-specific (D-36).</summary>
public sealed record WorklistCoreRecord(string RecordType, Guid RecordId, string? TypeLabel, string? Name, string? Number);

/// <summary>One Work Item: display columns only (D-23, task 051 #1513, task 052 #1536 F4).</summary>
/// <param name="EvidenceRefs">The stored witness lines (a JSON array, as <see cref="SignalWriter"/> writes them) after the read-time
/// witness rules (D-123, D-142): a line whose witness the caller cannot read, or whose witness is not in the Signal's own known secure
/// family, has no <c>text</c> or <c>source</c> and carries <c>"withheld": true</c>, so the UI can say the detail is withheld rather
/// than absent. A billing Duplicate whose earlier invoice the caller cannot read (D-176, task 157) also loses every
/// <c>duplicateOf.*</c> line, and every other line is withheld. Null when nothing is stored or the
/// stored value is not a JSON array.</param>
/// <param name="Sentence">The Signal's stored rule sentence (<c>sprk_sentence</c>), returned as stored. FR-48/D-23 bind what it may
/// assert when it is written: the rule's literal text, with its tokens filled from the subject's own tested fields
/// (<c>SignalWriter.RenderSentence</c>), never a witness value. It adds nothing beyond the caller's own read of the Signal row (the
/// column is not field-secured); a non-core subject the caller cannot read is DI-89 (#1913). Null when empty. Task 154 (#1959 item 1).
/// Exception (D-176, task 157): a billing Duplicate whose earlier invoice the caller cannot read carries
/// <see cref="EarlierInvoiceReadability.WithheldSentence"/> instead.</param>
/// <param name="SubjectRecordType">Do lane only (task 154, #1958): the subject's table (logical name), the table whose caller-scoped
/// "mine" read returned it (<see cref="SignalReadService.DoLaneMineRules"/>), so the caller has already been proven to read it. Null on
/// a Decide-lane row.</param>
/// <param name="SubjectRecordId">Do lane only: the subject's id, with <see cref="SubjectRecordType"/>. Null on a Decide-lane row.</param>
/// <param name="Decision">Closed today, Closed earlier and Decided sets only (task 045, #1959 item 2): the Decision Record that closed
/// the item, read AS THE CALLER. Null when the item was closed by the system (no record), or when the caller cannot read the record
/// (omitted, never withheld by name). In the Decided set (task 226, D-231) the set is read record-first: an item comes back once per
/// record that resolved it, each row carrying its own record, so an item reviewed twice is two rows.</param>
/// <param name="InvoiceReview">Task 174 (D-207): set only on a billing item, an item whose subject is an invoice or an invoice line, so
/// the Console can open Invoice Review on the right invoice (billing decisions are made there, never through the commit route).
/// Null on every other item, and on a billing item whose invoice cannot be named (the caller cannot read the line, the line has no
/// invoice, or the read of the lines faulted): never an <c>invoiceId</c> that is not known.</param>
/// <param name="Claim">spaarke-intake-pipeline-r1 task 025: set only on an open Decide-lane item whose core record needs a claim before
/// it is decided (today an intake request), as the caller sees it: unclaimed, mine, or other (with the claimer's display text only as the
/// caller's own read returned it). The same fact as the decision plan's <c>prerequisites</c> (<see cref="IWorkItemClaimHandler"/>).
/// Omitted on every other item, and when the claim read faulted (never a guessed state).</param>
public sealed record WorklistItemRow(
    Guid SignalId,
    string Lane,
    string? Status,
    string? Title,
    string? SubjectName,
    string? RuleShortName,
    string? WorkType,
    string PastDueWording,
    DateTimeOffset? RaisedOn,
    string? DueDate,
    string? EvidenceRefs,
    Guid? PolicyVersionId,
    DateTimeOffset? ResolvedOn = null,
    int? ResolutionType = null,
    DateTimeOffset? SuppressedUntil = null,
    string? Sentence = null,
    string? SubjectRecordType = null,
    Guid? SubjectRecordId = null,
    WorklistDecisionRecord? Decision = null,
    WorklistInvoiceReview? InvoiceReview = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] WorklistClaim? Claim = null);

/// <summary>Task 174 (D-207): the invoice a billing Work Item is decided on. <paramref name="LineId"/> is the subject when it is an
/// invoice line (its <paramref name="InvoiceId"/> is the line's parent invoice), and null when the subject is the invoice itself.</summary>
public sealed record WorklistInvoiceReview(Guid InvoiceId, Guid? LineId);

/// <summary>D-42's item rank keys: severity rank (Critical 0, unknown 3), the subject's high-priority flag, and when the Signal was first
/// detected. They order items within a group and, through the group's best item, the groups.</summary>
public readonly record struct RankKey(int SeverityRank, bool HighPriority, DateTimeOffset? FirstDetected);

/// <summary>What <see cref="SignalReadService"/> knows about a returned Signal that <see cref="WorklistItemRow"/> deliberately does not carry
/// (the Console's REST response gains no member, task 015): the rank keys the Decide-lane page's cursor orders by, and what its privilege flag
/// is derived from (FR-04 as amended 2026-11-08, task 018: <see cref="WorkItemPrivilege.SourcesOf"/> over the subject and the STORED evidence;
/// the page reads the classification once, <see cref="WorkItemPrivilege.FlaggedAsync{TKey}"/>).</summary>
/// <param name="PolicyId">ebilling-r1 task 201 (ontology-r1 C2): the Signal's own policy (<c>_sprk_policy_value</c>), so a narrowed reader can
/// map the row to its policy without a field on <see cref="WorklistItemRow"/> (the worklist contract and its baselines). Null when the row
/// names none.</param>
public sealed record WorklistItemExtras(RankKey Rank, WorkItemPrivilegeSources Privilege, Guid? PolicyId = null);

/// <summary>
/// What <see cref="SignalReadService.ReadAsync"/> narrows each of the set's saved fetches to (ontology task 222 B; ebilling-r1 task 201).
/// Every condition it carries is AND-ed with the configuration's own filters in ONE <c>&lt;filter type="and"&gt;</c>, so it can only remove
/// rows; every read rule still decides what is shown. A narrowed read lists no Decided signal-less record, no unbacked record and no Waiting
/// split. Never logged: it carries a record id and policy ids.
/// </summary>
/// <param name="SignalId">One Signal (<c>sprk_signalid eq</c>; task 222's one-Work-Item read).</param>
/// <param name="CoreRecord">One core record (<c>sprk_corerecordtype eq</c> + <c>sprk_corerecordid eq</c>).</param>
/// <param name="PolicyIds">These policies (<c>sprk_policy in (…)</c>). Set but empty means "nothing": the read answers the empty response
/// after the caller step and reads no Signal. It never means "no policy filter".</param>
public sealed record SignalReadNarrowing(Guid? SignalId = null, SignalCoreNarrowing? CoreRecord = null, IReadOnlyCollection<Guid>? PolicyIds = null);

/// <summary>A core record for <see cref="SignalReadNarrowing"/>: its <c>sprk_recordtype_ref</c> id (task 140, D-36) and its id.</summary>
public sealed record SignalCoreNarrowing(Guid CoreTypeRefId, Guid CoreId);

/// <summary>
/// The Signal read route's service (task 038). Every row-visibility question is asked AS THE CALLER through
/// <see cref="IDataverseUserClient"/>; only configuration and metadata (the worklist row, the record-type catalog, entity-set
/// names, time zones) are read with the BFF's own <see cref="IGenericEntityService"/>, and nothing read that way is returned
/// unless the caller's own read admitted the row it belongs to.
/// </summary>
/// <remarks>
/// <para><b>Membership and base order</b> are the worklist <c>sprk_gridconfiguration</c> row's (task 050, id
/// <see cref="WorklistConfigurationId"/>), executed verbatim except for paging attributes. The route never re-implements the
/// predicate and never adds a user filter to it.</para>
/// <para><b>Visibility, per row, by the row's OWN lane</b> (a configuration that puts a Do row in the Decide query cannot widen
/// anything): (1) Dataverse trims the Signal read itself (the Signal's business unit and secure-child shares). (2) A row with a
/// complete core pair is kept only when the caller's own batched read of the catalog-named core table returns its
/// <c>sprk_corerecordid</c>; the table must be in uac-r2's <see cref="CoreAncestorResolver.CoreRecordEntities"/> (K2, as in
/// <see cref="SignalCoreRecordAccess"/>). (3) A half pair is dropped. (4) A row with no core record is Do-lane only (D-35), and
/// (step 6b, ontology D-210) is kept only when the BFF's own batched read of the Signal's two pair columns returns the row with
/// neither half: a stored pair (whole or half) or a row that read does not return is dropped, as an unreadable core's row is.
/// (5) A Do-lane row is kept only when the caller's own read of its subject, filtered to "mine", returns it
/// (<see cref="DoLaneMineRules"/>); that read also proves the caller can read the subject (D-35 as amended by D-129). A dropped
/// row leaves no trace: no count, no placeholder, no group.</para>
/// <para><b>What a row carries (task 154).</b> Every returned value belongs to a row the caller's own reads admitted. The rule sentence
/// is a column of the Signal row the caller read. The subject reference (<see cref="WorklistItemRow.SubjectRecordType"/>,
/// <see cref="WorklistItemRow.SubjectRecordId"/>) is returned on Do-lane rows only, from the step (5) read that returned the subject to
/// the caller; a Decide-lane row has no such read and returns neither. Neither adds a request.</para>
/// <para><b>Group order.</b> The lanes follow D-42 and the secondary sets the configuration's order; in the Do lane the "Not filed"
/// group (D-35) is always emitted last (HANDOFF 1.2, task 154).</para>
/// <para><b>Fail closed, honestly.</b> A row the caller cannot read is dropped; a FAULT (a 5xx, throttling, an unparseable
/// configuration, more than <see cref="MaxPages"/> pages, a faulted step-6b pair read) is <see cref="SignalReadOutcome.Unavailable"/>,
/// never a shorter list presented as complete (uac-r2 F4-b: a fault is not a denial).</para>
/// <para><b>Bounded queries</b> (POML escalation trigger 2): per page of Signals, one caller read per core type per
/// <see cref="IdChunk"/> ids, one per Do-subject table per chunk, one per Decide-subject table per chunk, plus one
/// catalog query; one app-only read of the two pair columns per <see cref="IdChunk"/> Do-lane no-core rows (step 6b; none when
/// there are no such rows); and, only for returned rows whose evidence carries detail, one caller read per witness table per
/// <see cref="WitnessIdChunk"/> ids (D-142) and the app-only secure-family placement of those Signals and the witnesses the caller
/// reads (<see cref="SignalSuppressionService.WitnessDetailShownOnReadAsync"/>: it withholds, never adds); and, only for billing
/// Duplicate rows (D-176, task 157), at most one billing-event read and one read of those events' invoices' core records (same-invoice
/// repeats, DEF-043) and one earlier-invoice read per chunk of 200 invoice ids (<see cref="EarlierInvoiceReadability"/>: it withholds,
/// never adds; #2294: no submission is read and no tracking number is looked up).
/// Nothing is cached across callers.</para>
/// </remarks>
public sealed class SignalReadService
{
    /// <summary>The worklist <c>sprk_gridconfiguration</c> row (task 050; live on spaarkedev1 per D-138).</summary>
    internal static readonly Guid WorklistConfigurationId = Guid.Parse("00000000-0000-4000-8000-000000005010");

    /// <summary>Pages of Signals read per set before the route refuses (fails loudly) rather than ranking a partial list.</summary>
    internal const int MaxPages = 5;

    /// <summary>How far back the <see cref="WorklistSet.Decided"/> set reaches (task 045). One number; the set is refused (503) past
    /// <see cref="MaxPages"/> pages rather than truncated.</summary>
    internal const int DecidedWindowDays = 90;

    /// <summary>The Decision Record table's entity set.</summary>
    internal const string DecisionRecordEntitySet = "sprk_decisionrecords";

    /// <summary>Ids per batched caller read (keeps the GET URL well under Dataverse's limit).</summary>
    internal const int IdChunk = 100;

    /// <summary>Witness ids per batched caller read (task 151, D-142: In lists of at most 200 ids).</summary>
    internal const int WitnessIdChunk = 200;

    /// <summary>
    /// Ontology task 222 (D): the most Dataverse requests one read has in flight at once. Its independent reads (the caller and the
    /// configuration, the saved fetches, the per-type and per-chunk core and subject reads, the witness chunks, the pair check, the
    /// policy columns) share one per-read <see cref="DataverseConcurrencyGate"/> of this many permits. Small and fixed: Dataverse's
    /// service protection allows about 52 concurrent requests per user, and the caller may have other requests in flight.
    /// </summary>
    internal const int DefaultMaxConcurrentReads = 4;

    /// <summary>The permits of each read's gate (<see cref="DefaultMaxConcurrentReads"/>). Settable by tests only: 1 sends one request
    /// at a time, as before task 222.</summary>
    internal int MaxConcurrentReads { get; set; } = DefaultMaxConcurrentReads;

    internal const string SignalEntitySet = "sprk_signals";

    internal const string HighPriorityColumn = "sprk_highpriority";

    /// <summary><c>sprk_todo.sprk_notes</c>: it carries the inquiry hint of an inquiry-outcome To Do (task 071, task 154).</summary>
    internal const string TodoNotesColumn = "sprk_notes";

    /// <summary><c>sprk_todo</c>'s matter lookup as a Web API name: the inquiry-outcome To Do's matter fallback reads that matter's
    /// open inquiries (task 154, pass 2 F1).</summary>
    internal const string TodoMatterColumn = "_sprk_regardingmatter_value";
    private const string RecordTypeRefEntity = "sprk_recordtype_ref";
    private const string ConfigurationEntity = "sprk_gridconfiguration";
    private const string PolicyEntity = "sprk_policy";

    /// <summary>A Do-lane subject table's "mine" rule. Each part is OR-ed, each compared with the caller.</summary>
    /// <param name="Table">The subject table.</param>
    /// <param name="OwnerIsCaller">The row's <c>ownerid</c> is the caller (a user-owned personal record).</param>
    /// <param name="PersonColumn">The contact lookup naming who the record is FOR (<see cref="OwnedChildWrite.ForPersonColumns"/>),
    /// compared with the caller's linked contact.</param>
    /// <param name="CreatorIsCaller"><c>sprk_createdbyperson</c> is the caller.</param>
    internal sealed record DoLaneMineRule(string Table, bool OwnerIsCaller, string PersonColumn, bool CreatorIsCaller);

    /// <summary>
    /// "The caller's own work" per Do-lane subject (D-15 as amended by D-44; D-129, D-137). A subject table not listed has no
    /// "mine" and its Do rows are never returned.
    /// <list type="bullet">
    /// <item><c>sprk_event</c>: task 097 owner decision B, the same three parts as <see cref="EventOwnershipScope"/> (owner,
    /// assigned to the caller's contact via <c>sprk_assignedto</c> per D-137 Q22, or created by the caller).</item>
    /// <item><c>sprk_todo</c>: the POML's owner rule (a personal To Do stays user-owned, D-130) OR its Assigned To
    /// (<c>sprk_assignedto</c>; D-129: a team-owned To Do names its person there).</item>
    /// <item><c>sprk_workassignment</c>: D-44, both the assigner (<c>sprk_createdbyperson</c>) and the assignee, the Assigned To
    /// Internal contact (<c>sprk_assignedtointernal</c>, D-129; the column <see cref="OwnedChildWrite.ForPersonColumns"/> names).</item>
    /// </list>
    /// </summary>
    internal static readonly FrozenDictionary<string, DoLaneMineRule> DoLaneMineRules = new[]
    {
        new DoLaneMineRule("sprk_event", OwnerIsCaller: true, OwnedChildWrite.ForPersonColumns["sprk_event"].Column, CreatorIsCaller: true),
        new DoLaneMineRule("sprk_todo", OwnerIsCaller: true, OwnedChildWrite.ForPersonColumns["sprk_todo"].Column, CreatorIsCaller: false),
        new DoLaneMineRule("sprk_workassignment", OwnerIsCaller: false, OwnedChildWrite.ForPersonColumns["sprk_workassignment"].Column, CreatorIsCaller: true),
    }.ToFrozenDictionary(r => r.Table, StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// Subject tables that carry <c>sprk_highpriority</c>, D-42's second key (spec Q1: the flag on the SUBJECT; the same seven
    /// tables the Daily Briefing reads it from). Pinned to the solution source by the route's tests. A subject table not listed
    /// ranks as not flagged.
    /// </summary>
    internal static readonly FrozenSet<string> HighPriorityTables = new[]
    {
        "sprk_matter", "sprk_project", "sprk_workassignment", "sprk_event", "sprk_todo", "sprk_document", "sprk_invoice",
    }.ToFrozenSet(StringComparer.OrdinalIgnoreCase);

    /// <summary><c>sprk_policy.sprk_worktype</c> option → the camelCase key <c>WorklistItem.workType</c> expects (task 052 F4).</summary>
    internal static readonly FrozenDictionary<int, string> WorkTypeKeys = new Dictionary<int, string>
    {
        [100000000] = "askOutsideCounsel",
        [100000001] = "approveOrRebudget",
        [100000002] = "chaseReply",
        [100000003] = "finishOrReschedule",
        [100000004] = "comingDue",
        [100000005] = "chaseResponse",
        // spaarke-intake-pipeline-r1 task 019: intake approval and triage items (Decide lane).
        [100000006] = "reviewIntake",
    }.ToFrozenDictionary();

    /// <summary>The work type whose past-due wording is "late" (a work assignment's response, v4 W-3); every other is "overdue".</summary>
    internal const string LateWorkType = "chaseResponse";

    /// <summary><c>sprk_policy.sprk_severity</c> (D-30): Critical first.</summary>
    internal const int SeverityCritical = 100000002;
    internal const int SeverityWarning = 100000001;
    internal const int SeverityInfo = 100000000;

    private static readonly FrozenDictionary<int, string> StatusLabels = new Dictionary<int, string>
    {
        [100000000] = "Open",
        [100000001] = "Acknowledged",
        [100000002] = "Resolved",
    }.ToFrozenDictionary();

    private readonly IDataverseUserClient _user;
    private readonly IGenericEntityService _entities;
    private readonly IIdentityNormalizationService _identity;
    private readonly TimeProvider _clock;
    private readonly ILogger<SignalReadService> _logger;
    private readonly SignalSuppressionService _families;
    private readonly DecisionRecordWriter _records;
    private readonly EarlierInvoiceReadability _earlierInvoices;
    private readonly ICallerSystemUserResolver _callerResolver;
    private readonly ISystemUserIdentityResolver _systemUsers;
    private readonly IReadOnlyList<IWorkItemClaimHandler> _claimHandlers;
    private readonly IHttpContextAccessor _requests;

    /// <summary>Builds the reader.</summary>
    /// <remarks><paramref name="requests"/> (#4155): the request whose services hold THE internal plane's document narrowing seam, which
    /// <see cref="InternalPlaneDocumentNarrowing.NarrowForExternalCallerAsync"/> resolves from it. Component justification (CLAUDE.md
    /// section 11). Existing: <c>IHttpContextAccessor</c> is already registered unconditionally by <c>AddSignals</c> (for the intake claim
    /// handler) and is how the other request services that reach a narrowing helper get their request. Extension: the narrowing helper
    /// takes an <c>HttpContext</c> and this reader is called with a principal only, by three hosts (the worklist route, the MCP tools,
    /// the finance alert reader), so passing the context through every caller would change three call chains for one read. Cost of doing
    /// nothing: a caller who is not an internal systemuser reads the label of a worklist evidence line whose document the document routes
    /// hide from them. Required: every construction supplies it (DI, and the tests that build the reader directly). An accessor with no
    /// current request (a host that reads outside one) is still possible: then a narrowed caller's document witnesses, and the analysis
    /// witnesses that derive from a document, are withheld (fail closed). An analysis on no service request and with no document link
    /// needs no document decision and is kept, as <see cref="AnalysisAuthorizationFilter.IsAnalysisDocumentHiddenFromCallerAsync"/>
    /// keeps it. An internal caller is unaffected.</remarks>
    public SignalReadService(
        IDataverseUserClient user,
        IGenericEntityService entities,
        IIdentityNormalizationService identity,
        SignalSuppressionService families,
        DecisionRecordWriter records,
        EarlierInvoiceReadability earlierInvoices,
        ICallerSystemUserResolver callerResolver,
        ISystemUserIdentityResolver systemUsers,
        TimeProvider clock,
        ILogger<SignalReadService> logger,
        IHttpContextAccessor requests,
        IEnumerable<IWorkItemClaimHandler>? claimHandlers = null)
    {
        _claimHandlers = claimHandlers?.ToList() ?? [];
        _requests = requests ?? throw new ArgumentNullException(nameof(requests));
        _records = records ?? throw new ArgumentNullException(nameof(records));
        _earlierInvoices = earlierInvoices ?? throw new ArgumentNullException(nameof(earlierInvoices));
        _callerResolver = callerResolver ?? throw new ArgumentNullException(nameof(callerResolver));
        _systemUsers = systemUsers ?? throw new ArgumentNullException(nameof(systemUsers));
        _user = user ?? throw new ArgumentNullException(nameof(user));
        _entities = entities ?? throw new ArgumentNullException(nameof(entities));
        _identity = identity ?? throw new ArgumentNullException(nameof(identity));
        _families = families ?? throw new ArgumentNullException(nameof(families));
        _clock = clock ?? throw new ArgumentNullException(nameof(clock));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
    }

    /// <summary>
    /// The caller's visible Signals in <paramref name="set"/>, grouped and ordered. When <paramref name="extras"/> is given it is also
    /// filled with, for each returned Signal, what the row type does not carry (<see cref="WorklistItemExtras"/>: the D-42 rank keys and
    /// the privilege sources, task 018), for the slim Decide-lane page (spaarkeai-mcp-bff-api-r1 task 015). The pipeline, the read rules and the
    /// returned <see cref="WorklistResponse"/> are the same whether or not it is given. One method, not an overload pair: the task 167
    /// authorization guard credits a route only when every overload reaches the caller's Dataverse client in its own body.
    /// <para><b>Narrowed reads (ontology task 222, B; ebilling-r1 task 201).</b> When <paramref name="narrowing"/> is given, each of the
    /// set's saved fetches is narrowed by the conditions it carries (<see cref="NarrowedBy"/>; one Signal is <see cref="NarrowedToSignal"/>)
    /// and everything else is unchanged: the same caller read, the same rules, the same shaping. A Signal the set shows comes back as the
    /// row the set has for it, identical; a Signal any rule hides, or that does not exist, is not listed (no detail tells the two apart).
    /// A narrowed read lists no Decided signal-less record and no unbacked record, and the lanes are not split into Waiting. A set but
    /// empty <see cref="SignalReadNarrowing.PolicyIds"/> answers the empty response after the caller step, reading no Signal. The
    /// narrowing's ids are never logged.</para>
    /// <para><b>Concurrency (task 222, D).</b> Independent reads run at the same time through one per-read gate of
    /// <see cref="MaxConcurrentReads"/> permits; their answers are merged, and their failures judged, in the order the steps ran one after
    /// another before, so the response, and which failure answers, are as before. Every started read is awaited before this returns.</para>
    /// </summary>
    public async Task<SignalReadResult> ReadAsync(
        WorklistSet set, ClaimsPrincipal? user, CancellationToken ct, IDictionary<Guid, WorklistItemExtras>? extras = null,
        SignalReadNarrowing? narrowing = null)
    {
        var gate = new DataverseConcurrencyGate(MaxConcurrentReads);

        // (3) The configuration (task 050's row) is read app-only and needs nothing from the caller, so it is read beside (1) + (2).
        var fetchesRead = gate.RunAsync(c => ReadFetchesAsync(set, c), ct);

        // (1) + (2) Who the caller is and their linked contact: the inputs of the Do-lane "mine" rule.
        MineCaller caller;
        try
        {
            caller = await gate.RunAsync(c => ResolveMineCallerAsync(_user, _identity, _logger, c), ct).ConfigureAwait(false);
        }
        catch
        {
            await SettledAsync(fetchesRead).ConfigureAwait(false);
            throw;
        }

        if (caller.Failure is { } callerFailure)
        {
            await SettledAsync(fetchesRead).ConfigureAwait(false);
            return callerFailure;
        }

        // ebilling-r1 task 201 (ontology-r1 condition 2 and C1): no policy to narrow to is "nothing", never "no policy filter". Answered
        // only after the caller step, so a caller who cannot be resolved still gets the caller's failure, never an empty answer.
        if (narrowing?.PolicyIds is { Count: 0 })
        {
            await SettledAsync(fetchesRead).ConfigureAwait(false);
            return Ok(set, []);
        }

        var callerId = caller.CallerId;
        var contactId = caller.ContactId;

        // Reads started ahead of their step (6b, 11): each is awaited at its step, and always before this method returns.
        var started = new List<Task>();
        try
        {
            var fetches = await fetchesRead.ConfigureAwait(false);
            if (fetches is null)
            {
                return SignalReadResult.Unavailable("configuration_invalid");
            }

            if (narrowing is not null)
            {
                fetches = [.. fetches.Select(f => NarrowedBy(f, narrowing))];
            }

            // (3b) Task 226 (D-231, #2015): the Decided set is read RECORD FIRST. The caller's own read of the writer's Decision Records
            // that resolved Signals, decided in the window, names the Signals read at (4): exactly those the records resolved, through the
            // configuration's query narrowed to them, so every rule below still decides whether each Signal is shown. No record, no Signal
            // query. The gate records are read beside them (their own bound, only those whose email the caller reads), and so are the
            // Record Procedure, invoice-level billing and assign-firm records (task 235, D-234, D-236: a bound per kind and core table,
            // only those whose core record the caller reads; not for a one-Work-Item read, which lists none of them); all are admitted
            // at (10b).
            DecidedRecords? decided = null;
            if (set == WorklistSet.Decided)
            {
                decided = await ReadDecidedRecordsAsync(gate, withSignalLess: narrowing is null, ct).ConfigureAwait(false);
                if (decided.Outcome is { } decidedFailure)
                {
                    return decidedFailure;
                }

                var template = fetches.Single();
                fetches = [.. decided.Records.SelectMany(r => r.SignalIds).Distinct()
                    .Where(id => narrowing?.SignalId is not { } only || id == only)
                    .Chunk(IdChunk).Select(chunk => NarrowedToSignals(template, chunk))];
            }

            // (4) The Signals, AS THE CALLER. Dataverse trims by the Signal's own business unit and shares first. The saved fetches are
            // read at the same time; their pages are taken in the configuration's order, and the first fetch that failed answers.
            var pages = fetches.Select(f => gate.RunAsync(c => FetchAllAsCallerAsync(f, c), ct)).ToList();
            await SettledAsync(pages).ConfigureAwait(false);
            var rows = new List<SignalRow>();
            var seen = new HashSet<Guid>();
            foreach (var pageRead in pages)
            {
                var page = await pageRead.ConfigureAwait(false);
                if (page.Outcome is { } failure)
                {
                    return failure;
                }

                foreach (var raw in page.Rows)
                {
                    if (SignalRow.TryParse(raw, out var row) && seen.Add(row.SignalId))
                    {
                        rows.Add(row);
                    }
                }
            }

            if (rows.Count == 0)
            {
                // Task 226: a Decided answer can still list the records that resolved no Signal (10b).
                var recordsOnly = await ListUnbackedRecordsAsync(decided, narrowed: narrowing is not null, gate, ct).ConfigureAwait(false);
                if (recordsOnly.Outcome is { } recordsOnlyFailure)
                {
                    return recordsOnlyFailure;
                }

                return recordsOnly.Listed.Count == 0
                    ? Ok(set, [])
                    : Ok(set, Shape(set, [], new Dictionary<(Guid, Guid), (string?, string?)>(), new Dictionary<Guid, CatalogRow>(),
                        new Dictionary<Guid, WorklistDecisionRecord>(), recordsOnly.Listed));
            }

            // (6b) reads only the rows, so it runs beside (5) and (6); it is judged after (6), as before.
            var pairChecked = gate.RunAsync(c => NoCoreRowsWithAStoredPairAsync(rows, c), ct);
            started.Add(pairChecked);

            // (5) The record-type catalog rows the page names (core and subject types), one app-only query.
            var catalog = await gate.RunAsync(c => ReadCatalogAsync(rows, c), ct).ConfigureAwait(false);

            // (6) Core-record access: one caller read per core type per chunk. Unreadable, malformed or non-core: dropped.
            var cores = await ReadReadableCoresAsync(rows, catalog, gate, ct).ConfigureAwait(false);
            if (cores.Outcome is { } coreFailure)
            {
                return coreFailure;
            }

            // (6b) The no-core rows the caller's read returned are confirmed by the BFF's own batched read of the pair. A fault is 503.
            var pairCheck = await pairChecked.ConfigureAwait(false);
            if (pairCheck.Outcome is { } pairFailure)
            {
                return pairFailure;
            }

            var noCoreLeftOut = pairCheck.LeftOut;

            var candidates = new List<SignalRow>();
            foreach (var row in rows)
            {
                if (row.Lane is not { } lane)
                {
                    continue;
                }

                if (row.HasNoCore)
                {
                    // D-35: no core record → Do lane only (and then only if the subject is the caller's, step 7). A row whose stored
                    // pair the app-only read returned, or that the read did not return, is left out (6b), as an unreadable core is.
                    if (lane == DecisionLane.Do && !noCoreLeftOut.Contains(row.SignalId))
                    {
                        candidates.Add(row);
                    }

                    continue;
                }

                if (row.CoreTypeId is { } typeId && row.CoreId is { } coreId && cores.Readable.ContainsKey((typeId, coreId)))
                {
                    candidates.Add(row);
                }
            }

            // (7) Do lane: the caller's own work only (also proves the caller reads the subject). Also the subject flag and,
            // for the closed sets, the assignee whose day decides "today".
            var subjects = await ReadSubjectsAsync(candidates, catalog, callerId, contactId, gate, ct).ConfigureAwait(false);
            if (subjects.Outcome is { } subjectFailure)
            {
                return subjectFailure;
            }

            var visible = new List<VisibleRow>();
            foreach (var row in candidates)
            {
                var key = (row.SubjectId ?? Guid.Empty);
                if (row.Lane == DecisionLane.Do)
                {
                    if (key == Guid.Empty || !subjects.MineDo.TryGetValue(key, out var mine))
                    {
                        continue;
                    }

                    visible.Add(new VisibleRow(row, mine.HighPriority, mine.AssigneeContact, mine.Table));
                }
                else
                {
                    // No subject reference on a Decide row: no caller read of its subject admitted it (task 154).
                    var decide = key != Guid.Empty && subjects.Decide.TryGetValue(key, out var found) ? found : null;
                    visible.Add(new VisibleRow(row, decide?.HighPriority == true, decide?.AssigneeContact, SubjectTable: null));
                }
            }

            // (8) Closed sets: each item in exactly one of today / earlier, by its own today (D-25 as amended by D-129).
            if (set is WorklistSet.ClosedToday or WorklistSet.ClosedEarlier)
            {
                visible = await PartitionClosedAsync(visible, set == WorklistSet.ClosedToday, ct).ConfigureAwait(false);
            }

            // (9) The witness rules at read time (D-123; task 145 review F1, option B; D-142, task 151): a stored line keeps its subject
            // and sender only when the caller's own read returns its witness AND the witness is in the Signal's own known secure family.
            // D-176 (task 157): a billing Duplicate's earlier-invoice references are taken from the STORED evidence first, because (9)
            // removes the text of every line whose ref is not a witness, which is every billing line.
            // (11), started here: for every set but Decided the policy ids of the returned rows are fixed from here on (steps 9 to 10 change
            // no row's policy and drop none), so the BFF's policy read runs beside them. Applied, and its fault judged, at (11), as before.
            // #4155: whether the caller is external or unknown is asked at most ONCE per request: (11)'s enrichment and (9)'s external
            // narrowing of the witnesses share the one answer (so an internal caller costs no second lookup). (11) judges a fault as before.
            var callerIsExternalOrUnknown = new Lazy<Task<bool>>(
                () => IsExternalOrUnknownCallerAsync(_callerResolver, _systemUsers, user, _logger, ct));
            var admitted = visible;
            Task<Dictionary<Guid, PolicyColumns>?>? policyRead = null;
            if (set != WorklistSet.Decided)
            {
                policyRead = gate.RunAsync(c => ReadPolicyColumnsAsync(admitted, callerIsExternalOrUnknown, c), ct);
                started.Add(policyRead);
            }

            // (9a) Task 174 (D-207): the parent invoice of every invoice-line subject, read ONCE as the caller. The Duplicate rule below
            // (D-176, the same read of the same lines) and the invoiceReview member (12) both use it, so a response never reads it twice.
            // It reads only the subjects, which (9) does not change, so it runs beside (9).
            var lineInvoicesRead = gate.RunAsync(c => ReadLineInvoicesAsync(admitted, catalog, c), ct);
            started.Add(lineInvoicesRead);

            var duplicates = DuplicateQuotesOf(visible);
            visible = await ApplyWitnessRuleAsync(visible, callerIsExternalOrUnknown, gate, ct).ConfigureAwait(false);
            var lineInvoices = await lineInvoicesRead.ConfigureAwait(false);

            // (9b) D-176 (task 157): a Duplicate keeps its earlier-invoice detail only when the caller's own read returns that invoice;
            // otherwise it is shaped as ebilling withholds it at write time. Runs after (9); both rules must keep.
            if (duplicates.Count > 0)
            {
                visible = await ApplyDuplicateRuleAsync(visible, duplicates, catalog, lineInvoices, ct).ConfigureAwait(false);
            }

            // (10) Task 045 (#1959 item 2, D-47): the Decision Record of each closed item, read AS THE CALLER. A record the caller
            // cannot read is omitted. Task 226: the Decided set already holds its records (3b); each is listed once under every one of its
            // Signals that (4) to (9b) kept, so a Signal reviewed twice is two rows, and a record none of whose Signals was kept is not listed.
            var decisions = new Dictionary<Guid, WorklistDecisionRecord>();
            if (decided is not null)
            {
                visible = ListedUnderTheirSignals(visible, decided);
            }
            else if (set is WorklistSet.ClosedToday or WorklistSet.ClosedEarlier)
            {
                var records = await ReadDecisionRecordsAsync(visible.Select(v => v.Row.DecisionRecordId), ct).ConfigureAwait(false);
                if (records.Outcome is { } recordFailure)
                {
                    return recordFailure;
                }

                foreach (var v in visible)
                {
                    if (v.Row.DecisionRecordId is { } recordId && records.ByRecord.TryGetValue(recordId, out var found))
                    {
                        decisions[v.Row.SignalId] = found;
                    }
                }
            }

            // (11) D-185 (task 163, #2285): the policy short name, work type and severity of the rows that are returned, read as the
            // BFF. A read fault is caught below as "fault" (503): severity ranks the list, so rows are never returned without it.
            var policies = policyRead is null
                ? await ReadPolicyColumnsAsync(visible, callerIsExternalOrUnknown, ct).ConfigureAwait(false)
                : await policyRead.ConfigureAwait(false);
            visible = WithPolicyColumns(visible, policies);

            // (12) Task 174 (D-207): the invoice each billing item is decided on, one batched read for the lines' parent invoices.
            // Never fails the response: a fault leaves the lines without the member.
            visible = ApplyInvoiceReview(visible, catalog, lineInvoices);

            // (13) spaarke-intake-pipeline-r1 task 025: the claim state of each Decide-lane item whose core table has a claim handler,
            // from the handler's one fact (the same answer the decision plan's prerequisite gives). Open lanes only. Never fails the
            // response: a fault leaves those items without the member.
            if (set == WorklistSet.Lanes && _claimHandlers.Count > 0)
            {
                visible = await ApplyClaimsAsync(visible, catalog, gate, ct).ConfigureAwait(false);
            }

            // (13b) Owner 2026-12-11: "To decide" lists only what the caller can act on. An item whose claim (13) is someone else's, or
            // unclaimed and not claimable by the caller, moves out of the lanes into the response's Waiting member, so the counts follow.
            // A list read only: a one-Work-Item read (the plan route, the wizard) still returns it, so its "Claimed by" prerequisite shows.
            // An item with no claim member stays: no handler (unchanged), no claim needed, or a claim read that FAULTED (fail visible: an
            // item is never hidden on a state nobody could read).
            List<VisibleRow>? waiting = null;
            if (set == WorklistSet.Lanes && narrowing is null && _claimHandlers.Count > 0)
            {
                waiting = visible.Where(v => IsWaitingOnOthers(v.Claim)).ToList();
                if (waiting.Count > 0)
                {
                    visible = visible.Where(v => !IsWaitingOnOthers(v.Claim)).ToList();
                    _logger.LogInformation("Signal read: {Count} Decide item(s) another person holds or the caller cannot claim are listed as waiting.", waiting.Count);
                }
            }

            // (10b) Task 226 (D-231): the Decided set's records with no Signal (email-gate records; task 235, D-234: Record Procedure,
            // billing and assign-firm records), each kept only when the caller's own read returns its core record (or, for a gate record
            // with none, by the communication read that returned it). Listed with no Open.
            var unbacked = await ListUnbackedRecordsAsync(decided, narrowed: narrowing is not null, gate, ct).ConfigureAwait(false);
            if (unbacked.Outcome is { } unbackedFailure)
            {
                return unbackedFailure;
            }

            _logger.LogInformation(
                "Signal read: set {Set}, {Read} Signals read as the caller, {Visible} returned.", set, rows.Count, visible.Count);

            if (extras is not null)
            {
                // Task 018 (FR-04): the privilege sources from the subject and the evidence AS STORED (steps 9 and 9b reshape the returned
                // lines; a reference they drop must still count). No read here: the page reads the classification once, for its own items.
                var stored = rows.ToDictionary(r => r.SignalId, r => r.EvidenceRefs);
                foreach (var v in visible)
                {
                    // ebilling-r1 task 201 (ontology-r1 C2): the Signal's own policy, beside the rank keys.
                    extras[v.Row.SignalId] = new WorklistItemExtras(
                        RankOf(v), WorkItemPrivilege.SourcesOf(SubjectTable(v.Row, catalog), v.Row.SubjectId, stored.GetValueOrDefault(v.Row.SignalId)),
                        v.Row.PolicyId);
                }
            }

            var response = Ok(set, Shape(set, visible, cores.Readable, catalog, decisions, unbacked.Listed));
            return waiting is { Count: > 0 }
                ? response with
                {
                    Response = response.Response! with
                    {
                        Waiting = Shape(set, waiting, cores.Readable, catalog, decisions)
                            .Single(l => l.Lane == LaneName(DecisionLane.Decide)).Groups,
                    },
                }
                : response;
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            // Type only, never the message (it can echo row content).
            _logger.LogError("Signal read: faulted ({ExceptionType}); unavailable.", ex.GetType().Name);
            return SignalReadResult.Unavailable("fault");
        }
        finally
        {
            // No read outlives the answer: a step that answered early (a failure, or an empty list) still waits for the reads it started.
            await SettledAsync(started).ConfigureAwait(false);
        }
    }

    /// <summary>
    /// Task 222 (D): waits until every one of <paramref name="reads"/> has finished, whatever it answered. It never throws: the caller
    /// then awaits each read again, in the order the steps used to run one after another, so the first failure the serial read would
    /// have met (an exception, rethrown as it was, or a failure outcome) is the one that answers.
    /// </summary>
    private static async Task SettledAsync(IEnumerable<Task> reads)
    {
        try
        {
            await Task.WhenAll(reads).ConfigureAwait(false);
        }
        catch (Exception)
        {
            // Judged by the caller, read by read, in serial order.
        }
    }

    private static Task SettledAsync(Task read) => SettledAsync([read]);

    /// <summary>
    /// Task 222 (B): <paramref name="fetchXml"/> narrowed to one Signal. The root entity's top-level filters and the condition
    /// <c>sprk_signalid eq <paramref name="signalId"/></c> are wrapped in ONE <c>&lt;filter type="and"&gt;</c>, so the id can only narrow
    /// the configuration's own predicate, never widen it (whatever type its filters have). Attributes, link-entities and orders are untouched.
    /// </summary>
    internal static string NarrowedToSignal(string fetchXml, Guid signalId) => Narrowed(fetchXml, SignalIdCondition(signalId));

    /// <summary>
    /// ebilling-r1 task 201 (ontology-r1 answer 1, C3): <paramref name="fetchXml"/> narrowed by every condition <paramref name="narrowing"/>
    /// carries, the same way as <see cref="NarrowedToSignal"/>: all of them and the configuration's own filters in ONE
    /// <c>&lt;filter type="and"&gt;</c>, so they only narrow. In order: <c>sprk_signalid eq</c>; <c>sprk_corerecordtype eq</c> (a lookup: a
    /// plain guid) and <c>sprk_corerecordid eq</c> (TEXT: written lowercase "D", as <see cref="SignalWriter"/> writes it); <c>sprk_policy in
    /// (…)</c>. A narrowing with only <see cref="SignalReadNarrowing.SignalId"/> gives exactly <see cref="NarrowedToSignal"/>'s text.
    /// </summary>
    internal static string NarrowedBy(string fetchXml, SignalReadNarrowing narrowing)
    {
        var conditions = new List<XElement>();
        if (narrowing.SignalId is { } signalId)
        {
            conditions.Add(SignalIdCondition(signalId));
        }

        if (narrowing.CoreRecord is { } core)
        {
            conditions.Add(new XElement("condition", new XAttribute("attribute", "sprk_corerecordtype"), new XAttribute("operator", "eq"),
                new XAttribute("value", core.CoreTypeRefId.ToString("D"))));
            conditions.Add(new XElement("condition", new XAttribute("attribute", "sprk_corerecordid"), new XAttribute("operator", "eq"),
                new XAttribute("value", core.CoreId.ToString("D", CultureInfo.InvariantCulture).ToLowerInvariant())));
        }

        if (narrowing.PolicyIds is { } policyIds)
        {
            conditions.Add(new XElement("condition", new XAttribute("attribute", "sprk_policy"), new XAttribute("operator", "in"),
                policyIds.Select(id => new XElement("value", id.ToString("D")))));
        }

        return Narrowed(fetchXml, [.. conditions]);
    }

    private static XElement SignalIdCondition(Guid signalId) =>
        new("condition", new XAttribute("attribute", "sprk_signalid"), new XAttribute("operator", "eq"),
            new XAttribute("value", signalId.ToString("D")));

    /// <summary>
    /// Task 226 (D-231): <paramref name="fetchXml"/> narrowed to <paramref name="signalIds"/> (at most <see cref="IdChunk"/>), the same way as
    /// <see cref="NarrowedToSignal"/>: the condition <c>sprk_signalid in (…)</c> and the configuration's own filters in ONE
    /// <c>&lt;filter type="and"&gt;</c>, so the ids only narrow.
    /// </summary>
    internal static string NarrowedToSignals(string fetchXml, IReadOnlyCollection<Guid> signalIds) =>
        Narrowed(fetchXml, new XElement("condition", new XAttribute("attribute", "sprk_signalid"), new XAttribute("operator", "in"),
            signalIds.Select(id => new XElement("value", id.ToString("D")))));

    private static string Narrowed(string fetchXml, params XElement[] conditions)
    {
        var doc = XDocument.Parse(fetchXml);
        var entity = doc.Root!.Element("entity")!;
        var filters = entity.Elements("filter").ToList();
        filters.ForEach(f => f.Remove());
        var narrowed = new XElement("filter", new XAttribute("type", "and"), conditions, filters);
        var lastAttribute = entity.Elements("attribute").LastOrDefault();
        if (lastAttribute is null) entity.AddFirst(narrowed); else lastAttribute.AddAfterSelf(narrowed);
        return doc.ToString(SaveOptions.DisableFormatting);
    }

    private static SignalReadResult Ok(WorklistSet set, IReadOnlyList<WorklistLaneGroups> lanes) =>
        new(SignalReadOutcome.Ok, new WorklistResponse(SetName(set), lanes.Count == 0 ? EmptyLanes() : lanes));

    internal static string SetName(WorklistSet set) => set switch
    {
        WorklistSet.Lanes => "lanes",
        WorklistSet.ClosedToday => "closedToday",
        WorklistSet.Suppressed => "suppressed",
        WorklistSet.ClosedEarlier => "closedEarlier",
        WorklistSet.Decided => "decided",
        _ => throw new ArgumentOutOfRangeException(nameof(set)),
    };

    private static IReadOnlyList<WorklistLaneGroups> EmptyLanes() =>
        [new WorklistLaneGroups(LaneName(DecisionLane.Decide), []), new WorklistLaneGroups(LaneName(DecisionLane.Do), [])];

    private static string LaneName(DecisionLane lane) => lane == DecisionLane.Decide ? "Decide" : "Do";

    // ---------------------------------------------------------------------------------------------------------------
    // (3) configuration
    // ---------------------------------------------------------------------------------------------------------------

    /// <summary>The FetchXML(s) the set runs, or null when the row is missing, inactive or not a Signal worklist.</summary>
    private async Task<IReadOnlyList<string>?> ReadFetchesAsync(WorklistSet set, CancellationToken ct)
    {
        var query = new QueryExpression(ConfigurationEntity) { ColumnSet = new ColumnSet("sprk_configjson", "statecode"), TopCount = 1 };
        query.Criteria.AddCondition($"{ConfigurationEntity}id", ConditionOperator.Equal, WorklistConfigurationId);
        var found = await _entities.RetrieveMultipleAsync(query, ct).ConfigureAwait(false);
        var row = found.Entities.FirstOrDefault();
        if (row is null || row.GetAttributeValue<OptionSetValue>("statecode") is { Value: not 0 })
        {
            _logger.LogError("Signal read: the worklist configuration row {RowId} is missing or inactive.", WorklistConfigurationId);
            return null;
        }

        var fetches = ParseFetches(row.GetAttributeValue<string>("sprk_configjson"), set);
        if (fetches is null)
        {
            _logger.LogError("Signal read: the worklist configuration row {RowId} is not a valid sprk_signal worklist for set {Set}.",
                WorklistConfigurationId, set);
        }

        return fetches;
    }

    /// <summary>Parses task 050's definition. Every FetchXML must be a <c>sprk_signal</c> query; anything else is null.</summary>
    internal static IReadOnlyList<string>? ParseFetches(string? configJson, WorklistSet set)
    {
        if (string.IsNullOrWhiteSpace(configJson))
        {
            return null;
        }

        try
        {
            using var doc = JsonDocument.Parse(configJson);
            var root = doc.RootElement;
            if (ReadString(root, "kind") != "worklist" || ReadString(root, "entity") != "sprk_signal")
            {
                return null;
            }

            (string Section, string Key)[] paths = set switch
            {
                WorklistSet.Lanes => [("lanes", "decide"), ("lanes", "do")],
                WorklistSet.ClosedToday => [("secondary", "closedToday")],
                WorklistSet.Suppressed => [("secondary", "suppressed")],
                WorklistSet.ClosedEarlier => [("secondary", "closedEarlier")],
                // Task 045: the Decision Record tab derives from closedEarlier (same columns, same order), see DecidedFetch.
                WorklistSet.Decided => [("secondary", "closedEarlier")],
                _ => [],
            };

            var fetches = new List<string?>();
            foreach (var (section, key) in paths)
            {
                if (!root.TryGetProperty(section, out var s) || !s.TryGetProperty(key, out var entry)
                    || ReadString(entry, "fetchXml") is not { Length: > 0 } fetch)
                {
                    return null;
                }

                var entity = XDocument.Parse(fetch).Root?.Element("entity");
                if (entity?.Attribute("name")?.Value != "sprk_signal")
                {
                    return null;
                }

                fetches.Add(set switch
                {
                    WorklistSet.ClosedToday or WorklistSet.ClosedEarlier => WithDecisionRecordColumn(fetch),
                    WorklistSet.Decided => DecidedFetch(fetch),
                    // Task 018 (FR-04): the privilege sources need the stored evidence; the live configuration already selects it, so this is a
                    // no-op today and keeps a configuration edit from silently dropping the witness communications.
                    WorklistSet.Lanes => WithColumn(fetch, "sprk_evidencerefs"),
                    _ => fetch,
                });
            }

            return fetches.Count == 0 || fetches.Any(f => f is null) ? null : fetches.Select(f => f!).ToList();
        }
        catch (Exception ex) when (ex is JsonException or System.Xml.XmlException)
        {
            return null;
        }
    }

    /// <summary>The query with <c>sprk_decisionrecord</c> selected (a no-op when the configuration already selects it), so a closed
    /// item can be joined to its record whatever version of the configuration row is live (task 045).</summary>
    private static string WithDecisionRecordColumn(string fetchXml) => WithColumn(fetchXml, "sprk_decisionrecord");

    /// <summary>
    /// The query with <paramref name="column"/> selected (a no-op when the configuration already selects it), whatever version of the
    /// configuration row is live. Only a selected column is added: no filter, order or link changes, so membership and order are the
    /// configuration's.
    /// </summary>
    private static string WithColumn(string fetchXml, string column)
    {
        var doc = XDocument.Parse(fetchXml);
        var entity = doc.Root!.Element("entity")!;
        if (!entity.Elements("attribute").Any(a => a.Attribute("name")?.Value == column))
        {
            var last = entity.Elements("attribute").LastOrDefault();
            var attribute = new XElement("attribute", new XAttribute("name", column));
            if (last is null) entity.AddFirst(attribute); else last.AddAfterSelf(attribute);
        }

        return doc.ToString(SaveOptions.DisableFormatting);
    }

    /// <summary>
    /// The <see cref="WorklistSet.Decided"/> query TEMPLATE: the configuration's closedEarlier query (its columns, its other conditions, its
    /// order) without its resolved-on window and its status condition. Task 226 (D-231): the window is the Decision Record's own
    /// <c>sprk_decidedon</c> (<see cref="DecidedRecordsFetch"/>), and a Signal is read because a record in that window resolved it, whatever
    /// its status now (a Signal still Acknowledged after an inquiry has no resolved-on date at all). The template is never run as it is:
    /// <see cref="ReadAsync"/> runs it only narrowed to the records' Signals (<see cref="NarrowedToSignals"/>). Null when the query has no
    /// resolved-on window or status condition to take out (a configuration this build does not understand fails closed, 503).
    /// </summary>
    private static string? DecidedFetch(string closedEarlierFetch)
    {
        var doc = XDocument.Parse(WithDecisionRecordColumn(closedEarlierFetch));
        var filter = doc.Root!.Element("entity")!.Elements("filter").FirstOrDefault();
        var window = filter?.Elements("condition").FirstOrDefault(c => c.Attribute("attribute")?.Value == "sprk_resolvedon");
        var status = filter?.Elements("condition").FirstOrDefault(c => c.Attribute("attribute")?.Value == "sprk_signalstatus");
        if (filter is null || window is null || status is null)
        {
            return null;
        }

        window.Remove();
        status.Remove();
        return doc.ToString(SaveOptions.DisableFormatting);
    }

    // ---------------------------------------------------------------------------------------------------------------
    // (4) the Signals, as the caller, paged
    // ---------------------------------------------------------------------------------------------------------------

    private sealed record FetchPages(List<JsonElement> Rows, SignalReadResult? Outcome);

    private async Task<FetchPages> FetchAllAsCallerAsync(string fetchXml, CancellationToken ct)
    {
        var fetch = XDocument.Parse(fetchXml);
        var root = fetch.Root!;
        var rows = new List<JsonElement>();
        for (var page = 1; ; page++)
        {
            if (page > MaxPages)
            {
                _logger.LogError("Signal read: more than {MaxPages} pages of Signals for one caller; refusing rather than ranking a partial list.", MaxPages);
                return new FetchPages(rows, SignalReadResult.Unavailable("too_many_signals"));
            }

            var response = await _user.GetAsync(
                $"{SignalEntitySet}?fetchXml={Uri.EscapeDataString(fetch.ToString(SaveOptions.DisableFormatting))}", ct).ConfigureAwait(false);
            if (!response.IsSuccess)
            {
                if (IsCallerUnresolved(response.ErrorCode))
                {
                    return new FetchPages(rows, SignalReadResult.CallerUnresolved);
                }

                if (response.ErrorCode == DataverseUserClientErrorCodes.AccessDenied && page > 1)
                {
                    // Page 1 was readable, so this is not "no Read on sprk_signal": never rank the pages already read as the list.
                    _logger.LogWarning("Signal read: page {Page} of the Signal query was refused after page 1 was read; unavailable.", page);
                    return new FetchPages(rows, SignalReadResult.Unavailable("signal_query_failed"));
                }

                if (response.ErrorCode == DataverseUserClientErrorCodes.AccessDenied)
                {
                    // No Read on sprk_signal at all: the caller reads nothing, which is an empty list, not an error (FR-54).
                    // Warning (task 149, uac-r2 K3 on #1891): an empty worklist from a refused read looks exactly like "no work", so the
                    // refusal must be visible at the level an operator filters on. No behaviour change.
                    _logger.LogWarning("Signal read: the caller has no read on sprk_signal; nothing to return.");
                    return new FetchPages([], null);
                }

                _logger.LogWarning("Signal read: the Signal query failed ({ErrorCode}); unavailable.", response.ErrorCode);
                return new FetchPages(rows, SignalReadResult.Unavailable("signal_query_failed"));
            }

            if (response.Body is not { } body || !body.TryGetProperty("value", out var value) || value.ValueKind != JsonValueKind.Array)
            {
                return new FetchPages(rows, SignalReadResult.Unavailable("signal_query_unparseable"));
            }

            rows.AddRange(value.EnumerateArray().Select(e => e.Clone()));

            if (!HasMoreRecords(body))
            {
                return new FetchPages(rows, null);
            }

            var cookie = PagingCookieOf(body);
            if (cookie is null)
            {
                return new FetchPages(rows, SignalReadResult.Unavailable("paging_cookie_missing"));
            }

            root.SetAttributeValue("page", (page + 1).ToString(CultureInfo.InvariantCulture));
            root.SetAttributeValue("paging-cookie", cookie);
        }
    }

    /// <summary>
    /// Whether another page exists. The caller-identity client sends no <c>Prefer: odata.include-annotations</c>, and then
    /// Dataverse omits <c>@Microsoft.Dynamics.CRM.morerecords</c> and returns <c>@Microsoft.Dynamics.CRM.fetchxmlpagingcookie</c>
    /// only when more rows exist (verified live on spaarkedev1, 2026-10-14). An explicit <c>morerecords</c> wins when present.
    /// </summary>
    internal static bool HasMoreRecords(JsonElement body)
    {
        if (body.TryGetProperty("@Microsoft.Dynamics.CRM.morerecords", out var more))
        {
            return more.ValueKind == JsonValueKind.True;
        }

        return body.TryGetProperty("@Microsoft.Dynamics.CRM.fetchxmlpagingcookie", out var cookie) && cookie.ValueKind == JsonValueKind.String;
    }

    /// <summary>
    /// The paging cookie for the next page: the Web API returns <c>&lt;cookie pagingcookie="…" /&gt;</c> whose attribute is
    /// URL-encoded twice; FetchXML's <c>paging-cookie</c> takes the decoded XML.
    /// </summary>
    internal static string? PagingCookieOf(JsonElement body)
    {
        if (!body.TryGetProperty("@Microsoft.Dynamics.CRM.fetchxmlpagingcookie", out var c) || c.ValueKind != JsonValueKind.String)
        {
            return null;
        }

        try
        {
            var encoded = XElement.Parse(c.GetString()!).Attribute("pagingcookie")?.Value;
            return string.IsNullOrEmpty(encoded) ? null : Uri.UnescapeDataString(Uri.UnescapeDataString(encoded));
        }
        catch (System.Xml.XmlException)
        {
            return null;
        }
    }

    // ---------------------------------------------------------------------------------------------------------------
    // (11) policy columns, as the BFF (D-185)
    // ---------------------------------------------------------------------------------------------------------------

    /// <summary>The three <c>sprk_policy</c> columns the worklist shows and ranks by.</summary>
    private sealed record PolicyColumns(string? ShortName, int? WorkType, int? Severity);

    /// <summary>
    /// D-185 (task 163, #2285): the rule short name, work type and severity come from ONE batched BFF read of <c>sprk_policy</c> by id
    /// (<see cref="IdChunk"/> ids per query), not from a caller-run join, so a user needs no Read on <c>sprk_policy</c>. This is
    /// configuration, not matter data, so the read is the BFF's own (as <c>DecisionPlanService</c>). Only the rows that are already
    /// visible to the caller are enriched, and the read reveals nothing beyond the three columns the worklist already shows. It runs
    /// whether or not the configuration still carries the old <c>policy</c> link, so the new BFF works with either configuration. The
    /// reverse does not hold: an old BFF with the new configuration (no <c>policy</c> link) loses names and severity. Deploy order is
    /// BFF, then configuration, then roles last (roles first empties the worklist while the old link is still configured).
    /// A row with no policy id, or whose policy no longer exists, keeps what its Signal row carried (today's missing-alias behaviour:
    /// no short name or work type, severity unknown, ranked last). A faulted read, or a fault resolving the caller, throws to the caller's catch (unavailable).
    /// A caller who is external or unknown (<see cref="IsExternalOrUnknownCallerAsync"/>) gets no BFF enrichment and no query: they get only
    /// what their own read returned (the same blanks as the caller-run link gave), so the BFF read never shows them more than their own read did.
    /// </summary>
    /// <remarks>Task 222 (D): read (<see cref="ReadPolicyColumnsAsync"/>) and applied (<see cref="WithPolicyColumns"/>) in two halves, so
    /// the read can run beside steps (9) to (10); the rule is unchanged. #4155: <paramref name="callerIsExternalOrUnknown"/> is the
    /// request's one <see cref="IsExternalOrUnknownCallerAsync"/> call, shared with step (9)'s external narrowing of the witnesses; its
    /// answer, and the fault it throws here, are unchanged.</remarks>
    private async Task<Dictionary<Guid, PolicyColumns>?> ReadPolicyColumnsAsync(
        IReadOnlyList<VisibleRow> visible, Lazy<Task<bool>> callerIsExternalOrUnknown, CancellationToken ct)
    {
        var ids = visible.Select(v => v.Row.PolicyId).Where(id => id is { } g && g != Guid.Empty).Select(id => id!.Value).Distinct().ToArray();
        if (ids.Length == 0)
        {
            return null;
        }

        // D-185 (uac-r2 condition): a caller who is external or unknown gets no enrichment and no sprk_policy query. Their rows keep what
        // the caller-run read carried (blank name and work type, severity unknown, ranked last), as when the link was caller-run.
        if (await callerIsExternalOrUnknown.Value.ConfigureAwait(false))
        {
            return null;
        }

        var found = new Dictionary<Guid, PolicyColumns>();
        foreach (var chunk in ids.Chunk(IdChunk))
        {
            var query = new QueryExpression(PolicyEntity) { ColumnSet = new ColumnSet("sprk_shortname", "sprk_worktype", "sprk_severity") };
            query.Criteria.AddCondition("sprk_policyid", ConditionOperator.In, chunk.Cast<object>().ToArray());
            var result = await _entities.RetrieveMultipleAsync(query, ct).ConfigureAwait(false);
            foreach (var policy in result.Entities.Where(e => chunk.Contains(e.Id)))
            {
                found[policy.Id] = new PolicyColumns(
                    policy.GetAttributeValue<string>("sprk_shortname"),
                    policy.GetAttributeValue<OptionSetValue>("sprk_worktype")?.Value,
                    policy.GetAttributeValue<OptionSetValue>("sprk_severity")?.Value);
            }
        }

        return found;
    }

    /// <summary>Each row whose policy <paramref name="found"/> names takes its three columns; every other row keeps what its Signal row
    /// carried. Null <paramref name="found"/> (no policy ids, or an external or unknown caller): the rows unchanged.</summary>
    private static List<VisibleRow> WithPolicyColumns(List<VisibleRow> visible, Dictionary<Guid, PolicyColumns>? found) =>
        found is null
            ? visible
            : [.. visible.Select(v => v.Row.PolicyId is { } id && found.TryGetValue(id, out var p)
                ? v with { Row = v.Row with { RuleShortName = p.ShortName, WorkType = p.WorkType, Severity = p.Severity } }
                : v)];

    /// <summary>
    /// True when the caller is external or unknown: <c>ISystemUserIdentityResolver.IsExternalAsync</c> is true, the resolver cannot match
    /// the caller (<c>no-claims-principal</c>, <c>no-oid-claim</c>, <c>no-matching-systemuser</c>, <c>resolver-not-registered</c>), or the
    /// resolved id is not a GUID. Those are answers, not faults: the rows are returned without enrichment.
    /// A Dataverse fault is NOT an answer: the resolver's <c>lookup-failed</c>, or any exception from either resolver, is thrown to
    /// <c>ReadAsync</c>'s catch (503 worklist unavailable), because severity ranks every row and an internal user must never get a
    /// 200 whose rule names, work types and severities are silently blank. Cancellation propagates unchanged.
    /// </summary>
    // Deliberate deviation from InternalPlaneDocumentNarrowing.IsExternalOrUnknownCallerAsync (master): there a fault only narrows
    // documents (fail closed); here it would re-rank every row. The externality test itself is kept in step with it.
    internal static async Task<bool> IsExternalOrUnknownCallerAsync(
        ICallerSystemUserResolver callerResolver, ISystemUserIdentityResolver systemUsers, ClaimsPrincipal? user, ILogger logger, CancellationToken ct)
    {
        var resolution = await callerResolver.ResolveAsync(user, ct).ConfigureAwait(false);
        if (!resolution.IsResolved)
        {
            if (string.Equals(resolution.UnresolvedReason, CallerLookupFailedReason, StringComparison.Ordinal))
            {
                logger.LogWarning("Signal read: the caller could not be resolved ({Reason}); unavailable.", CallerLookupFailedReason);
                throw new InvalidOperationException("The caller's systemuser lookup failed.");
            }

            return true;
        }

        if (!Guid.TryParse(resolution.SystemUserId, out var systemUserId))
        {
            return true;
        }

        return await systemUsers.IsExternalAsync(systemUserId, ct).ConfigureAwait(false);
    }

    /// <summary><see cref="CallerSystemUserResolution.UnresolvedReason"/> of a Dataverse fault in <c>CallerSystemUserResolver</c>.</summary>
    internal const string CallerLookupFailedReason = "lookup-failed";

    // ---------------------------------------------------------------------------------------------------------------
    // (5) catalog
    // ---------------------------------------------------------------------------------------------------------------

    /// <summary>One <c>sprk_recordtype_ref</c> row: the table it names and the field names its catalog entry declares.</summary>
    internal sealed record CatalogRow(string LogicalName, string? Label, string? DisplayField, string? NumberField);

    private Task<Dictionary<Guid, CatalogRow>> ReadCatalogAsync(IReadOnlyList<SignalRow> rows, CancellationToken ct) =>
        ReadCatalogAsync(rows.SelectMany(r => new[] { r.CoreTypeId, r.SubjectTypeId }), ct);

    /// <summary>
    /// ebilling-r1 task 201 (ontology-r1 condition 3): the <c>sprk_recordtype_ref</c> id of the core table <paramref name="coreEntity"/>, for a
    /// <see cref="SignalCoreNarrowing"/>. The same app-only catalog metadata as step (5), looked up by logical name: exactly one active row,
    /// as <see cref="SignalWriter"/> requires when it writes the pair (D-36). Null when the table is not one of uac-r2's
    /// <see cref="CoreAncestorResolver.CoreRecordEntities"/> or the catalog does not have exactly one active row; the caller then reads
    /// nothing. A read fault throws.
    /// </summary>
    /// <remarks>Component justification (CLAUDE.md section 11). Existing: step (5)'s catalog read (by id) and <c>SignalWriter</c>'s private
    /// lookup by name. Extension: step (5) reads by id, which a narrowed reader does not have before its read, and the writer's lookup is
    /// private to the writer's client and escalates on a miss; this is the read side's own lookup, on the read's metadata client.
    /// Cost of doing nothing: no core-record narrowing can be built, so no matter-scoped Signal read as the caller exists.</remarks>
    internal async Task<Guid?> CoreRecordTypeRefIdAsync(string coreEntity, CancellationToken ct)
    {
        if (!CoreAncestorResolver.CoreRecordEntities.Contains(coreEntity, StringComparer.OrdinalIgnoreCase))
        {
            return null;
        }

        var query = new QueryExpression(RecordTypeRefEntity) { ColumnSet = new ColumnSet("sprk_recordlogicalname"), TopCount = 2 };
        query.Criteria.AddCondition("sprk_recordlogicalname", ConditionOperator.Equal, coreEntity);
        query.Criteria.AddCondition("statecode", ConditionOperator.Equal, 0);
        var found = await _entities.RetrieveMultipleAsync(query, ct).ConfigureAwait(false);
        return found.Entities.Count == 1 && found.Entities[0].Id != Guid.Empty ? found.Entities[0].Id : null;
    }

    /// <summary>The catalog rows of <paramref name="typeIds"/> (task 226: also the core types of the Decided set's records with no Signal).</summary>
    private async Task<Dictionary<Guid, CatalogRow>> ReadCatalogAsync(IEnumerable<Guid?> typeIds, CancellationToken ct)
    {
        var ids = typeIds.Where(id => id is { } g && g != Guid.Empty).Select(id => id!.Value).Distinct().ToArray();
        var catalog = new Dictionary<Guid, CatalogRow>();
        if (ids.Length == 0)
        {
            return catalog;
        }

        var query = new QueryExpression(RecordTypeRefEntity)
        {
            ColumnSet = new ColumnSet("sprk_recordlogicalname", "sprk_recorddisplayname", "sprk_recorddisplaynamefield", "sprk_regardingrecordnumberfield"),
        };
        query.Criteria.AddCondition("sprk_recordtype_refid", ConditionOperator.In, ids.Cast<object>().ToArray());
        var found = await _entities.RetrieveMultipleAsync(query, ct).ConfigureAwait(false);
        foreach (var entity in found.Entities)
        {
            var logical = entity.GetAttributeValue<string>("sprk_recordlogicalname")?.Trim().ToLowerInvariant();
            if (string.IsNullOrEmpty(logical) || !IsLogicalName(logical))
            {
                continue;
            }

            catalog[entity.Id] = new CatalogRow(
                logical,
                entity.GetAttributeValue<string>("sprk_recorddisplayname"),
                Field(entity, "sprk_recorddisplaynamefield"),
                Field(entity, "sprk_regardingrecordnumberfield"));
        }

        return catalog;

        static string? Field(Entity row, string column) =>
            row.GetAttributeValue<string>(column)?.Trim() is { Length: > 0 } f && IsLogicalName(f) ? f : null;
    }

    // ---------------------------------------------------------------------------------------------------------------
    // (6) core-record access, batched, as the caller
    // ---------------------------------------------------------------------------------------------------------------

    private sealed record CoreAccess(Dictionary<(Guid TypeId, Guid CoreId), (string? Name, string? Number)> Readable, SignalReadResult? Outcome);

    /// <summary>
    /// Task 222 (D): one table's batched caller reads, started together. <see cref="EntitySet"/> is read first (app-only metadata); each
    /// chunk's read waits for it, then for a gate permit. Null <see cref="EntitySet"/>: the table is not read (a K2-dropped core type).
    /// </summary>
    private sealed record TableReads(Task<string>? EntitySet, IReadOnlyList<(Guid[] Chunk, Task<DataverseUserResponse> Read)> Chunks);

    /// <summary>Task 222 (D): <paramref name="table"/>'s entity set name, then one caller read per chunk of <paramref name="ids"/>,
    /// all started now through <paramref name="gate"/>. <paramref name="path"/> builds a chunk's request from the entity set name.</summary>
    private TableReads StartTableReads(
        string table, IEnumerable<Guid> ids, int chunkSize, Func<string, Guid[], string> path, DataverseConcurrencyGate gate, CancellationToken ct)
    {
        var entitySet = gate.RunAsync(c => _entities.GetEntitySetNameAsync(table, c), ct);
        var chunks = ids.Chunk(chunkSize).Select(chunk => (chunk, ReadAfterAsync(entitySet, chunk))).ToList();
        return new TableReads(entitySet, chunks);

        async Task<DataverseUserResponse> ReadAfterAsync(Task<string> set, Guid[] chunk)
        {
            var name = await set.ConfigureAwait(false);
            return await gate.RunAsync(c => _user.GetAsync(path(name, chunk), c), ct).ConfigureAwait(false);
        }
    }

    /// <summary>Every task <paramref name="reads"/> started (to settle them all before they are judged).</summary>
    private static IEnumerable<Task> AllOf(IEnumerable<TableReads> reads) =>
        reads.SelectMany(r => (r.EntitySet is null ? Enumerable.Empty<Task>() : new Task[] { r.EntitySet }).Concat(r.Chunks.Select(c => (Task)c.Read)));

    private Task<CoreAccess> ReadReadableCoresAsync(
        IReadOnlyList<SignalRow> rows, IReadOnlyDictionary<Guid, CatalogRow> catalog, DataverseConcurrencyGate gate, CancellationToken ct) =>
        ReadReadableCoresAsync(
            [.. rows.Where(r => r.CoreTypeId is not null && r.CoreId is not null).Select(r => (r.CoreTypeId!.Value, r.CoreId!.Value))],
            catalog, gate, "Signals", ct);

    /// <summary>The core records of <paramref name="pairs"/> (one per row that names them) the caller's own read returns, by
    /// (type, id). <paramref name="what"/> names the rows in the log (task 226: "Decision Records" for the Decided set's records with no
    /// Signal, which use the same rule).</summary>
    private async Task<CoreAccess> ReadReadableCoresAsync(
        IReadOnlyList<(Guid TypeId, Guid CoreId)> pairs, IReadOnlyDictionary<Guid, CatalogRow> catalog, DataverseConcurrencyGate gate,
        string what, CancellationToken ct)
    {
        var readable = new Dictionary<(Guid, Guid), (string?, string?)>();

        // Task 222 (D): every core type's reads start together; they are judged below in the serial order (type by first appearance,
        // then chunk), so the dictionary, the logs and the failure that answers are those of the serial loop.
        var types = new List<(Guid TypeId, int Count, CatalogRow? Type, string Pk, TableReads Reads)>();
        foreach (var byType in pairs.GroupBy(p => p.TypeId))
        {
            if (!catalog.TryGetValue(byType.Key, out var type)
                || !CoreAncestorResolver.CoreRecordEntities.Contains(type.LogicalName, StringComparer.OrdinalIgnoreCase))
            {
                types.Add((byType.Key, byType.Count(), null, string.Empty, new TableReads(null, [])));
                continue;
            }

            var pk = $"{type.LogicalName}id";
            var select = new List<string> { pk };
            if (type.DisplayField is { } d && d != pk) select.Add(d);
            if (type.NumberField is { } n && n != pk && !select.Contains(n)) select.Add(n);
            var columns = string.Join(',', select);
            types.Add((byType.Key, byType.Count(), type, pk, StartTableReads(
                type.LogicalName, byType.Select(p => p.CoreId).Distinct(), IdChunk,
                (entitySet, chunk) => $"{entitySet}?$select={columns}&$filter={InFilter(pk, chunk)}", gate, ct)));
        }

        await SettledAsync(AllOf(types.Select(t => t.Reads))).ConfigureAwait(false);
        foreach (var (typeId, count, type, pk, reads) in types)
        {
            if (type is null)
            {
                // K2 (as SignalCoreRecordAccess): a type that does not resolve, or is not one of uac-r2's core types, is a forged or
                // stale pointer. The rows are dropped; the route is never a probe of an arbitrary table.
                _logger.LogWarning("Signal read: {Count} {What} name a core record type that is not an access-control core type; dropped.",
                    count, what);
                continue;
            }

            await reads.EntitySet!.ConfigureAwait(false);
            foreach (var (chunk, read) in reads.Chunks)
            {
                var response = await read.ConfigureAwait(false);
                var result = ReadAccessRows(response, "core record");
                if (result.Outcome is { } failure)
                {
                    return new CoreAccess(readable, failure);
                }

                foreach (var core in result.Rows)
                {
                    if (TryReadGuid(core, pk, out var id) && chunk.Contains(id))
                    {
                        readable[(typeId, id)] = (
                            type.DisplayField is { } df ? ReadDisplay(core, df) : null,
                            type.NumberField is { } nf ? ReadDisplay(core, nf) : null);
                    }
                }
            }
        }

        return new CoreAccess(readable, null);
    }

    /// <summary>
    /// (6b) Ontology D-210: the Do-lane rows the caller's read returned with neither half of the core-record pair, re-read app-only in one batched
    /// <c>in</c> query on <c>sprk_signalid</c> (<see cref="IdChunk"/> ids per query), selecting only the two pair columns. Returns the
    /// rows to leave out when every query succeeds: a row whose stored pair is present (whole or half) and a row the app-only read did
    /// not return. The same rule as <see cref="SignalCoreRecordAccess.AuthorizeAsync"/>: only an app-only read that succeeds with neither
    /// half is "no core record". Each left-out row logs <see cref="SignalAccessEvents.CorePairPresentAppOnly"/> or
    /// <see cref="SignalAccessEvents.CorePairAppOnlyReadFailed"/> with the Signal id and lane as scope fields only. When a query faults
    /// (a timeout, throttling, a 5xx: anything but a requested cancellation, which propagates), the outcome is
    /// <see cref="SignalReadOutcome.Unavailable"/> (503) with ONE warning carrying the count of rows it could not confirm, as the
    /// worklist's other steps answer a fault: never a shorter list presented as complete (uac-r2 F4-b). A query that succeeds but returns
    /// NONE of the ids it asked for gets the same answer (the service read cannot see the rows); a query that returns some of them drops
    /// only the missing ones, as a row deleted between the two reads. Decide-lane no-core rows are
    /// never candidates (D-35), so they are not re-read.
    /// </summary>
    private async Task<NoCorePairCheck> NoCoreRowsWithAStoredPairAsync(IReadOnlyList<SignalRow> rows, CancellationToken ct)
    {
        var leftOut = new HashSet<Guid>();
        var noCore = rows.Where(r => r.HasNoCore && r.Lane == DecisionLane.Do).Select(r => r.SignalId).Distinct().ToArray();
        if (noCore.Length == 0)
        {
            return new NoCorePairCheck(leftOut, null);
        }

        var confirmed = new HashSet<Guid>();
        try
        {
            foreach (var chunk in noCore.Chunk(IdChunk))
            {
                var query = new QueryExpression(SignalCoreRecordAccess.SignalTable)
                {
                    ColumnSet = new ColumnSet(SignalCoreRecordAccess.CoreRecordTypeColumn, SignalCoreRecordAccess.CoreRecordIdColumn),
                };
                query.Criteria.AddCondition("sprk_signalid", ConditionOperator.In, chunk.Cast<object>().ToArray());
                var result = await _entities.RetrieveMultipleAsync(query, ct).ConfigureAwait(false);
                var returned = result.Entities.Where(e => chunk.Contains(e.Id)).ToList();
                if (returned.Count == 0)
                {
                    // A whole chunk missing means the service read cannot see these rows (it is not the delete race a single missing id
                    // among returned ones is), so a list without them would be incomplete: the same 503 a faulted query answers, with the
                    // same reason. One summary warning, counts only. A chunk of one id whose Signal was deleted between the two reads lands
                    // here too; that is accepted, because it is transient and the next read succeeds. Some-but-not-all returned stays a
                    // dropped row (below), so one deletion race never blanks the Worklist.
                    _logger.LogWarning(SignalAccessEvents.CorePairAppOnlyReadFailed,
                        "Signal read: the app-only read of the core-record pair returned none of {ChunkCount} requested rows ({Count} no-core rows in all); unavailable.",
                        chunk.Length, noCore.Length);
                    return new NoCorePairCheck(leftOut, SignalReadResult.Unavailable("core_pair_read_failed"));
                }

                foreach (var stored in returned)
                {
                    if (SignalCoreRecordAccess.HasAnyPairHalf(stored))
                    {
                        leftOut.Add(stored.Id);
                        using (_logger.BeginScope(SignalAccessEvents.Fields(stored.Id, DecisionLane.Do)))
                        {
                            _logger.LogWarning(SignalAccessEvents.CorePairPresentAppOnly,
                                "Signal read: the caller's read returned no core-record pair and the app-only read returned one; left out.");
                        }
                    }
                    else
                    {
                        confirmed.Add(stored.Id);
                    }
                }
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            // One summary warning, never one per row; type only, never the message (it can echo row content).
            _logger.LogWarning(SignalAccessEvents.CorePairAppOnlyReadFailed,
                "Signal read: the app-only read of the core-record pair faulted ({ExceptionType}) for {Count} no-core rows; unavailable.",
                ex.GetType().Name, noCore.Length);
            return new NoCorePairCheck(leftOut, SignalReadResult.Unavailable("core_pair_read_failed"));
        }

        foreach (var id in noCore.Where(id => !confirmed.Contains(id) && !leftOut.Contains(id)))
        {
            leftOut.Add(id);
            using (_logger.BeginScope(SignalAccessEvents.Fields(id, DecisionLane.Do)))
            {
                _logger.LogWarning(SignalAccessEvents.CorePairAppOnlyReadFailed,
                    "Signal read: the app-only read of the core-record pair did not return the row; left out.");
            }
        }

        return new NoCorePairCheck(leftOut, null);
    }

    /// <summary>Step (6b)'s answer: the no-core rows to leave out, or the 503 a faulted query produces.</summary>
    private sealed record NoCorePairCheck(HashSet<Guid> LeftOut, SignalReadResult? Outcome);

    // ---------------------------------------------------------------------------------------------------------------
    // (7) subjects: Do-lane "mine", the D-42 flag, the closed sets' assignee
    // ---------------------------------------------------------------------------------------------------------------

    /// <param name="Table">The table whose caller read returned the subject (task 154: the Do-lane row's subject reference).</param>
    private sealed record MineSubject(bool HighPriority, Guid? AssigneeContact, string Table);

    private sealed record SubjectReads(Dictionary<Guid, MineSubject> MineDo, Dictionary<Guid, MineSubject> Decide, SignalReadResult? Outcome);

    private async Task<SubjectReads> ReadSubjectsAsync(
        IReadOnlyList<SignalRow> rows, IReadOnlyDictionary<Guid, CatalogRow> catalog, Guid callerId, Guid? contactId,
        DataverseConcurrencyGate gate, CancellationToken ct)
    {
        var mine = new Dictionary<Guid, MineSubject>();
        var decide = new Dictionary<Guid, MineSubject>();

        // Task 222 (D): every Do rule table's and every Decide table's reads start together; they are judged below in the serial order
        // (the Do rules, then the Decide tables by first appearance; chunk by chunk), so the dictionaries, the logs and the failure that
        // answers are those of the serial loop.
        // Do lane: per rule table, the subject ids typed to it, plus every untyped id (a GUID matches in its own table only).
        var doRows = rows.Where(r => r.Lane == DecisionLane.Do && r.SubjectId is not null).ToList();
        var doReads = new List<(DoLaneMineRule Rule, TableReads Reads)>();
        foreach (var rule in DoLaneMineRules.Values)
        {
            var ids = doRows
                .Where(r => SubjectTable(r, catalog) is not { } t || string.Equals(t, rule.Table, StringComparison.OrdinalIgnoreCase))
                .Select(r => r.SubjectId!.Value).Distinct().ToArray();
            if (ids.Length == 0)
            {
                continue;
            }

            doReads.Add((rule, StartTableReads(rule.Table, ids, IdChunk,
                (entitySet, chunk) => MineSubjectQuery(rule, entitySet, chunk, callerId, contactId), gate, ct)));
        }

        // Decide lane: the flag and, for the closed sets' per-item day (D-25 as amended by D-129), the subject's individual (its
        // Assigned To contact, OwnedChildWrite.ForPersonColumns). A subject the caller cannot read is simply not flagged and has no
        // assignee (its day is UTC); the row stays (D-15 checks the core).
        var decideReads = new List<(string Table, string? Person, TableReads Reads)>();
        foreach (var byTable in rows.Where(r => r.Lane == DecisionLane.Decide && r.SubjectId is not null)
                     .GroupBy(r => SubjectTable(r, catalog))
                     .Where(g => g.Key is { } t && HighPriorityTables.Contains(t)))
        {
            var table = byTable.Key!;
            var pk = $"{table}id";
            var person = OwnedChildWrite.ForPersonColumns.TryGetValue(table, out var column)
                && string.Equals(column.RelatedTable, "contact", StringComparison.Ordinal) ? column.Column : null;
            var select = $"{pk},{HighPriorityColumn}" + (person is null ? string.Empty : $",_{person}_value");
            decideReads.Add((table, person, StartTableReads(table, byTable.Select(r => r.SubjectId!.Value).Distinct(), IdChunk,
                (entitySet, chunk) => $"{entitySet}?$select={select}&$filter={InFilter(pk, chunk)}", gate, ct)));
        }

        await SettledAsync(AllOf(doReads.Select(r => r.Reads).Concat(decideReads.Select(r => r.Reads)))).ConfigureAwait(false);

        foreach (var (rule, reads) in doReads)
        {
            await reads.EntitySet!.ConfigureAwait(false);
            var pk = $"{rule.Table}id";
            foreach (var (chunk, read) in reads.Chunks)
            {
                var response = await read.ConfigureAwait(false);
                var result = ReadAccessRows(response, "Do-lane subject");
                if (result.Outcome is { } failure)
                {
                    return new SubjectReads(mine, decide, failure);
                }

                foreach (var subject in result.Rows)
                {
                    if (TryReadGuid(subject, pk, out var id) && chunk.Contains(id))
                    {
                        mine[id] = new MineSubject(
                            subject.TryGetProperty(HighPriorityColumn, out var hp) && hp.ValueKind == JsonValueKind.True,
                            TryReadGuid(subject, $"_{rule.PersonColumn}_value", out var person) ? person : null,
                            rule.Table);
                    }
                }
            }
        }

        foreach (var (table, person, reads) in decideReads)
        {
            await reads.EntitySet!.ConfigureAwait(false);
            var pk = $"{table}id";
            foreach (var (chunk, read) in reads.Chunks)
            {
                var response = await read.ConfigureAwait(false);
                var result = ReadAccessRows(response, "Decide-lane subject");
                if (result.Outcome is { } failure)
                {
                    return new SubjectReads(mine, decide, failure);
                }

                foreach (var subject in result.Rows)
                {
                    if (TryReadGuid(subject, pk, out var id) && chunk.Contains(id))
                    {
                        decide[id] = new MineSubject(
                            subject.TryGetProperty(HighPriorityColumn, out var hp) && hp.ValueKind == JsonValueKind.True,
                            person is not null && TryReadGuid(subject, $"_{person}_value", out var assignee) ? assignee : null,
                            table);
                    }
                }
            }
        }

        return new SubjectReads(mine, decide, null);
    }

    /// <summary>The subject's table from its <c>sprk_regardingrecordtype</c> catalog row; null when untyped or not cataloged.</summary>
    private static string? SubjectTable(SignalRow row, IReadOnlyDictionary<Guid, CatalogRow> catalog) =>
        row.SubjectTypeId is { } t && catalog.TryGetValue(t, out var type) ? type.LogicalName : null;

    /// <summary>The caller and their linked contact, as the Do-lane "mine" rule compares them; or why they could not be resolved.</summary>
    /// <param name="Failure">Null when resolved; otherwise the single 403 (<see cref="SignalReadOutcome.CallerUnresolved"/>) or a
    /// 503 (<see cref="SignalReadOutcome.Unavailable"/>).</param>
    /// <param name="CallerId">The caller's <c>systemuserid</c>; set only when resolved.</param>
    /// <param name="ContactId">The caller's linked contact, or null when they have none (never null because a read faulted).</param>
    internal sealed record MineCaller(SignalReadResult? Failure, Guid CallerId, Guid? ContactId);

    /// <summary>
    /// The inputs of the Do-lane "mine" rule, read AS THE CALLER: who they are (<c>WhoAmI</c>) and their linked contact (the person
    /// columns are contact lookups). Shared by the worklist and the per-Signal gate (<see cref="SignalCoreRecordAccess"/>, task 150,
    /// D-141) so both resolve "the caller" the same way. An unresolvable caller is the single 403; a fault reading their identity or
    /// contact is 503 (under D-129 records are team-owned, so most of the caller's own work matches only on an assignee column: a
    /// contact that cannot be READ, as opposed to a user with no linked contact, never reads as "no contact").
    /// </summary>
    internal static async Task<MineCaller> ResolveMineCallerAsync(
        IDataverseUserClient user, IIdentityNormalizationService identity, ILogger logger, CancellationToken ct)
    {
        var who = await user.GetAsync("WhoAmI()", ct).ConfigureAwait(false);
        if (!who.IsSuccess || !TryReadGuid(who.Body, "UserId", out var callerId))
        {
            if (who.IsSuccess || IsCallerUnresolved(who.ErrorCode) || who.ErrorCode == DataverseUserClientErrorCodes.AccessDenied)
            {
                logger.LogWarning("Do-lane mine: the caller could not be resolved ({ErrorCode}); single 403.", who.ErrorCode ?? "no-user-id");
                return new MineCaller(SignalReadResult.CallerUnresolved, Guid.Empty, null);
            }

            logger.LogWarning("Do-lane mine: the caller's identity could not be checked ({ErrorCode}); unavailable.", who.ErrorCode);
            return new MineCaller(SignalReadResult.Unavailable("caller_identity_fault"), Guid.Empty, null);
        }

        try
        {
            var person = await identity.ResolveAsync(callerId, ct).ConfigureAwait(false);
            if (person.ContactUnreadable)
            {
                logger.LogWarning("Do-lane mine: the caller's linked contact could not be read; unavailable.");
                return new MineCaller(SignalReadResult.Unavailable("caller_contact_fault"), Guid.Empty, null);
            }

            return new MineCaller(null, callerId, person.ContactId is { } c && c != Guid.Empty ? c : null);
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            logger.LogWarning("Do-lane mine: the caller's linked contact could not be resolved ({ExceptionType}); unavailable.",
                ex.GetType().Name);
            return new MineCaller(SignalReadResult.Unavailable("caller_contact_fault"), Guid.Empty, null);
        }
    }

    /// <summary>
    /// THE Do-lane "mine" read (task 150, D-141): the caller's own read of <paramref name="ids"/> in <paramref name="rule"/>'s table,
    /// filtered to the rows <see cref="MineFilter"/> admits. A row comes back only when the caller can read it AND it is their own
    /// work. The worklist (a chunk of ids) and the per-Signal gate (<see cref="SignalCoreRecordAccess"/>, one id) both send this
    /// request; neither builds the predicate itself.
    /// </summary>
    /// <param name="includeTodoNotes">The per-Signal gate's single-id read only (task 154, D-111): a To Do's notes (the inquiry hint)
    /// and its matter (the fallback, pass 2 F1), so the plan route identifies an inquiry-outcome To Do exactly as the commit route does
    /// with no To Do request of its own. Columns, never a predicate. The worklist's chunked read leaves them out (adversarial pass 1
    /// K3: an unused ntext column on up to 100 rows).</param>
    internal static string MineSubjectQuery(
        DoLaneMineRule rule, string entitySet, IEnumerable<Guid> ids, Guid callerId, Guid? contactId, bool includeTodoNotes = false)
    {
        var pk = $"{rule.Table}id";
        var select = $"{pk},_{rule.PersonColumn}_value" + (HighPriorityTables.Contains(rule.Table) ? $",{HighPriorityColumn}" : string.Empty)
            + (includeTodoNotes && string.Equals(rule.Table, "sprk_todo", StringComparison.OrdinalIgnoreCase) ? $",{TodoNotesColumn},{TodoMatterColumn}" : string.Empty);
        return $"{entitySet}?$select={select}&$filter={InFilter(pk, ids)} and ({MineFilter(rule, callerId, contactId)})";
    }

    /// <summary>The OData "mine" clause: the rule's parts OR-ed, each compared with the caller (never widened, only narrowed).</summary>
    internal static string MineFilter(DoLaneMineRule rule, Guid callerId, Guid? contactId)
    {
        var parts = new List<string>();
        if (rule.OwnerIsCaller)
        {
            parts.Add(string.Format(CultureInfo.InvariantCulture, "_ownerid_value eq {0:D}", callerId));
        }

        if (contactId is { } contact && contact != Guid.Empty)
        {
            parts.Add(string.Format(CultureInfo.InvariantCulture, "_{0}_value eq {1:D}", rule.PersonColumn, contact));
        }

        if (rule.CreatorIsCaller)
        {
            parts.Add(string.Format(CultureInfo.InvariantCulture, "_{0}_value eq {1:D}", RecordCreatorPersonColumn.LogicalName, callerId));
        }

        // Every rule has an owner or creator part, so the clause is never empty (an empty clause would mean "everything").
        return parts.Count > 0
            ? string.Join(" or ", parts)
            : throw new InvalidOperationException($"The Do-lane rule for {rule.Table} has no part that names the caller.");
    }

    // ---------------------------------------------------------------------------------------------------------------
    // (8) closed sets: today per item
    // ---------------------------------------------------------------------------------------------------------------

    private async Task<List<VisibleRow>> PartitionClosedAsync(List<VisibleRow> rows, bool wantToday, CancellationToken ct)
    {
        var now = _clock.GetUtcNow();
        var days = new DataverseRecipientDays(_entities, now);
        var zones = new Dictionary<Guid, TimeZoneInfo?>();
        var kept = new List<VisibleRow>();
        foreach (var row in rows)
        {
            if (row.Row.ResolvedOn is not { } resolvedOn)
            {
                continue;
            }

            // D-25 as amended by D-129: the assignee's linked user's zone, else UTC; never the owner (records are owned by teams).
            var recipient = await days.ForAsync(row.AssigneeContact, owner: null, ct).ConfigureAwait(false);
            if (recipient.Error is { } dayError)
            {
                _logger.LogWarning("Signal read: the assignee's day could not be read ({Reason}, {ExceptionType}); the UTC date is used for this item.",
                    recipient.FallbackReason, dayError.GetType().Name);
            }
            TimeZoneInfo? zone = null;
            if (recipient.Source == RecipientDaySource.Assignee && recipient.SystemUserId is { } user)
            {
                if (!zones.TryGetValue(user, out zone))
                {
                    zone = (await DataverseUserTimeZone.UserDayForUserAsync(_entities, user, now, ct).ConfigureAwait(false)).Zone;
                    zones[user] = zone;
                }
            }

            var today = zone is null ? DataverseUserTimeZone.LocalDate(now, null) : recipient.Today;
            var resolvedToday = DataverseUserTimeZone.LocalDate(resolvedOn, zone) == today;
            if (resolvedToday == wantToday)
            {
                kept.Add(row);
            }
        }

        return kept;
    }

    // ---------------------------------------------------------------------------------------------------------------
    // (10) the Decision Records of the closed items, as the caller (task 045)
    // ---------------------------------------------------------------------------------------------------------------

    private sealed record DecisionRecordReads(Dictionary<Guid, WorklistDecisionRecord> ByRecord, SignalReadResult? Outcome);

    /// <summary>
    /// One caller read per <see cref="IdChunk"/> record ids (a FetchXML <c>in</c>, with an outer link to the confirming user's name).
    /// Dataverse trims the answer by the caller's own security: a secure child reaches only its family's members through the mirrored
    /// shares (D-33/D-123), an owner-only record (D-35/D-39) only its owner. A service identity is never used. No Read on the table at
    /// all is an empty answer (the records are omitted); any other failure is a fault (503), never a shorter list.
    /// </summary>
    private async Task<DecisionRecordReads> ReadDecisionRecordsAsync(IEnumerable<Guid?> recordIds, CancellationToken ct)
    {
        var found = new Dictionary<Guid, WorklistDecisionRecord>();
        var ids = recordIds.Where(id => id is { } g && g != Guid.Empty).Select(id => id!.Value).Distinct().ToArray();
        if (ids.Length == 0)
        {
            return new DecisionRecordReads(found, null);
        }

        // Only a record the ontology writer itself created is a Decision Record here (the condition DecisionCommitService.FindRecordAsync
        // uses): Console User can Create a row and Write a Signal's lookup, and no field is secured, so any other row could be a forgery
        // ("Judgement, decided by <partner>"). Such a row is treated like an unreadable one. A WhoAmI fault throws to ReadAsync's catch (503).
        var writerUserId = await _records.WriterUserIdAsync(ct).ConfigureAwait(false);
        foreach (var chunk in ids.Chunk(IdChunk))
        {
            var fetch = new XElement("fetch",
                new XElement("entity", new XAttribute("name", "sprk_decisionrecord"),
                    WorklistDecisionRecordReader.Columns.Select(c => new XElement("attribute", new XAttribute("name", c))),
                    ConfirmedByNameLink(),
                    new XElement("filter", new XAttribute("type", "and"),
                        new XElement("condition", new XAttribute("attribute", "sprk_decisionrecordid"), new XAttribute("operator", "in"),
                            chunk.Select(id => new XElement("value", id.ToString("D")))),
                        // Task 223 (DI-144): the one rule, WriterCreatedRecord (createdby the writer AND createdonbehalfby empty).
                        WriterCreatedRecord.FetchXmlFilter(writerUserId))));

            var response = await _user.GetAsync(
                $"{DecisionRecordEntitySet}?fetchXml={Uri.EscapeDataString(fetch.ToString(SaveOptions.DisableFormatting))}", ct).ConfigureAwait(false);
            if (!response.IsSuccess && response.ErrorCode == DataverseUserClientErrorCodes.AccessDenied)
            {
                if (response.StatusCode == 401)
                {
                    // The same mapped code, but the caller's token failed mid-request: a fault, not a verdict (as the witness read).
                    _logger.LogWarning("Signal read: the Decision Record read was answered 401; unavailable.");
                    return new DecisionRecordReads(found, SignalReadResult.Unavailable("decision record read unauthorized"));
                }

                // A 403 is "no Read on the table (or on the confirming user the query links to)": the records are omitted. Warning, not Debug:
                // an empty tab from a refused read looks exactly like "no decisions".
                _logger.LogWarning("Signal read: the caller's Decision Record read was refused (403); the records are omitted.");
                return new DecisionRecordReads(found, null);
            }

            var result = ReadAccessRows(response, "decision record");
            if (result.Outcome is { } failure)
            {
                return new DecisionRecordReads(found, failure);
            }

            foreach (var raw in result.Rows)
            {
                if (WorklistDecisionRecordReader.TryParse(raw, out var record) && chunk.Contains(record.RecordId))
                {
                    found[record.RecordId] = record;
                }
            }
        }

        return new DecisionRecordReads(found, null);
    }

    /// <summary>The outer link to the confirming user's name (<c>by.fullname</c>): the record's OWN <c>sprk_confirmedby</c>, never its
    /// owner (D-129).</summary>
    private static XElement ConfirmedByNameLink() =>
        new("link-entity", new XAttribute("name", "systemuser"), new XAttribute("from", "systemuserid"),
            new XAttribute("to", "sprk_confirmedby"), new XAttribute("link-type", "outer"), new XAttribute("alias", "by"),
            new XElement("attribute", new XAttribute("name", "fullname")));

    // ---------------------------------------------------------------------------------------------------------------
    // (3b, 10, 10b) the Decided set, record first (task 226, D-231, #2015)
    // ---------------------------------------------------------------------------------------------------------------

    /// <summary>The communication table: an email-gate record's subject (D-139), joined by <see cref="GateRecordsFetch"/>.</summary>
    private const string GateSubjectTable = "sprk_communication";

    /// <summary>
    /// The <c>sprk_steps</c> LIKE pattern of a record that resolved no Signal: the envelope the writer serializes compactly
    /// (<c>"resolvedSignalIds":[]</c>, pinned by the gate writer's tests). The pattern needs no escape (fix round 2): <c>_</c> is the one
    /// <c>[</c>, and a lone <c>]</c> is literal in a Dataverse LIKE. Only the empty array has a single character between the key's colon
    /// and a <c>]</c> (a listed id starts with a quote, then 36 characters). The record query asks for its negation (a record that resolved
    /// Signals), the gate query for it.
    /// </summary>
    internal const string NoResolvedSignalsLike = "%\"resolvedSignalIds\":_]%";

    /// <summary>The literal text <see cref="NoResolvedSignalsLike"/> matches in a stored envelope.</summary>
    internal const string NoResolvedSignalsText = "\"resolvedSignalIds\":[]";

    /// <summary>The columns of the gate record read: what the tab shows (no <c>sprk_steps</c>, <c>sprk_followons</c> or confirmer, which a
    /// gate record has none of to show) and the core-record stamp (D-34/D-36).</summary>
    internal static readonly string[] GateRecordColumns =
        [.. WorklistDecisionRecordReader.Columns.Where(c => c is not ("sprk_steps" or "sprk_followons" or "sprk_confirmedby")),
            "sprk_corerecordtype", "sprk_corerecordid"];

    /// <summary>One record of the Decided set as the caller's read returned it.</summary>
    /// <param name="SignalIds">The Signals it resolved (its <c>sprk_steps</c> <c>resolvedSignalIds</c>, as the writer stored them); empty for an
    /// email-gate, Record Procedure, invoice-level billing or assign-firm record that resolved none. Never the Signal's own <c>sprk_decisionrecord</c> lookup, which a user can write and a later review overwrites.</param>
    /// <param name="CoreTypeId">The record's core-record stamp type, with <paramref name="CoreId"/>; both null for a half pair or none.</param>
    /// <param name="HasNoCore">Neither half of the stamp is present.</param>
    private sealed record DecidedRecord(WorklistDecisionRecord Record, IReadOnlyList<Guid> SignalIds, Guid? CoreTypeId, Guid? CoreId, bool HasNoCore);

    private sealed record DecidedRecords(List<DecidedRecord> Records, SignalReadResult? Outcome);

    /// <summary>The window and authorship conditions both Decided reads share: decided in the last <see cref="DecidedWindowDays"/> days
    /// (<c>sprk_decidedon</c>) and created by the ontology writer (<see cref="WriterCreatedRecord"/>).</summary>
    private static IEnumerable<XElement> DecidedRecordConditions(Guid writerUserId) =>
    [
        new XElement("condition", new XAttribute("attribute", "sprk_decidedon"), new XAttribute("operator", "last-x-days"),
            new XAttribute("value", DecidedWindowDays.ToString(CultureInfo.InvariantCulture))),
        WriterCreatedRecord.FetchXmlFilter(writerUserId),
    ];

    private static IEnumerable<XElement> DecidedRecordOrder() =>
    [
        new XElement("order", new XAttribute("attribute", "sprk_decidedon"), new XAttribute("descending", "true")),
        new XElement("order", new XAttribute("attribute", "sprk_decisionrecordid"), new XAttribute("descending", "false")),
    ];

    /// <summary>
    /// The Decided set's record query (task 226, D-231): every <c>sprk_decisionrecord</c> the ontology writer created
    /// (<see cref="WriterCreatedRecord"/>) decided in the last <see cref="DecidedWindowDays"/> days (<c>sprk_decidedon</c>) that resolved a
    /// Signal (its <c>sprk_steps</c> does not list none), newest first, with the confirming user's name through the record's own
    /// <c>sprk_confirmedby</c>. Gate records and the other records that resolved no Signal are not read here, so they never count toward
    /// its <see cref="MaxPages"/> bound (fix round 1, F1).
    /// </summary>
    internal static string DecidedRecordsFetch(Guid writerUserId) =>
        new XElement("fetch",
            new XElement("entity", new XAttribute("name", "sprk_decisionrecord"),
                WorklistDecisionRecordReader.Columns.Select(c => new XElement("attribute", new XAttribute("name", c))),
                ConfirmedByNameLink(),
                new XElement("filter", new XAttribute("type", "and"),
                    DecidedRecordConditions(writerUserId),
                    new XElement("condition", new XAttribute("attribute", "sprk_steps"), new XAttribute("operator", "not-like"),
                        new XAttribute("value", NoResolvedSignalsLike))),
                DecidedRecordOrder()))
            .ToString(SaveOptions.DisableFormatting);

    /// <summary>
    /// The Decided set's gate record query (task 226, D-231; fix round 1, F1): the ontology writer's email-gate records (D-139) decided in the
    /// window, as the writer itself finds one (<c>DecisionRecordWriter.FindGateRecordAsync</c>): filed under a communication, no confirming
    /// user, no policy version, and no Signal resolved. A gate record whose communication lookup was cleared is in neither query (fails closed). The communication is an INNER join, so Dataverse returns only the records whose email the CALLER can
    /// read (its owner, a person it is shared with, or a member of its core record's family): the bound counts only what the caller could be
    /// shown, never the business unit's every assessed email. Only the columns the tab shows (<see cref="GateRecordColumns"/>).
    /// </summary>
    internal static string GateRecordsFetch(Guid writerUserId) =>
        new XElement("fetch",
            new XElement("entity", new XAttribute("name", "sprk_decisionrecord"),
                GateRecordColumns.Select(c => new XElement("attribute", new XAttribute("name", c))),
                new XElement("link-entity", new XAttribute("name", GateSubjectTable), new XAttribute("from", $"{GateSubjectTable}id"),
                    new XAttribute("to", "sprk_regardingcommunication"), new XAttribute("link-type", "inner"), new XAttribute("alias", "email")),
                new XElement("filter", new XAttribute("type", "and"),
                    DecidedRecordConditions(writerUserId),
                    new XElement("condition", new XAttribute("attribute", "sprk_regardingcommunication"), new XAttribute("operator", "not-null")),
                    new XElement("condition", new XAttribute("attribute", "sprk_confirmedby"), new XAttribute("operator", "null")),
                    // The gate writes no policy version; a person's review always carries one (fix round 2: one more guard).
                    new XElement("condition", new XAttribute("attribute", "sprk_policyversion"), new XAttribute("operator", "null")),
                    new XElement("condition", new XAttribute("attribute", "sprk_steps"), new XAttribute("operator", "like"),
                        new XAttribute("value", NoResolvedSignalsLike))),
                DecidedRecordOrder()))
            .ToString(SaveOptions.DisableFormatting);

    /// <summary>
    /// Task 235 (D-234, #3283): a kind of writer record that resolves no Signal and is listed under its core record, told apart by the
    /// catalog code the writer stores in <c>sprk_actioncode</c> (written only by the writer, from the catalog definition; trusted only on a
    /// <see cref="WriterCreatedRecord"/> row). The writer's entries take disjoint code sets (its P1 check).
    /// </summary>
    /// <param name="Name">The kind, as logged.</param>
    /// <param name="TooMany">The 503 reason when its read passes <see cref="MaxPages"/>.</param>
    /// <param name="Codes">Its <c>sprk_actioncode</c> values, ordinal order.</param>
    internal sealed record SignalLessKind(string Name, string TooMany, IReadOnlyList<string> Codes);

    /// <summary>Task 235 (D-234): the Record Procedure decisions (<c>DecisionRecordWriter.WriteRecordProcedureDecisionAsync</c>, which always
    /// writes <c>resolvedSignalIds: []</c>), the INVOICE-level billing decisions other than Set firm (<c>WriteBillingDecisionAsync</c>,
    /// through <c>BillingDecisionRecorder</c>), and Set firm (<see cref="InvoiceAssignFirmService.AssignFirmActionCode"/>, a billing code
    /// that never resolves a Signal), each its own read so one kind's volume never fills another's bound. D-236 (owner, option a of the
    /// review's F1): a billing code the writer files under the LINE (<see cref="DecisionRecordWriter.BillingSubjectEntityOf"/> is
    /// <see cref="DecisionRecordWriter.BillingLineEntity"/>: accept, reduce, disallow, add line) is not listed. The line entry writes one
    /// record per line, so listing them would let a few large invoices pass the read's bound and 503 the whole tab; the invoice-level
    /// codes grow with invoices, not lines.</summary>
    internal static readonly IReadOnlyList<SignalLessKind> SignalLessKinds =
    [
        new("Record Procedure", "too_many_procedure_decision_records",
            [.. DecisionActionCatalog.RecordProcedureActions.Select(d => d.Code).Order(StringComparer.Ordinal)]),
        new("billing", "too_many_billing_decision_records",
            [.. DecisionActionCatalog.BillingActions.Select(d => d.Code)
                .Where(c => c != InvoiceAssignFirmService.AssignFirmActionCode
                    && DecisionRecordWriter.BillingSubjectEntityOf(c) == DecisionRecordWriter.BillingInvoiceEntity)
                .Order(StringComparer.Ordinal)]),
        new("assign-firm", "too_many_assign_firm_decision_records", [InvoiceAssignFirmService.AssignFirmActionCode]),
    ];

    /// <summary>The columns of a <see cref="SignalLessKind"/> read: what the tab shows, the confirming user (named through
    /// <see cref="ConfirmedByNameLink"/>) and the core-record stamp (D-34/D-36); no <c>sprk_steps</c> or <c>sprk_followons</c>, which nothing
    /// replays for a record with no Open.</summary>
    internal static readonly string[] SignalLessRecordColumns =
        [.. WorklistDecisionRecordReader.Columns.Where(c => c is not ("sprk_steps" or "sprk_followons")), "sprk_corerecordtype", "sprk_corerecordid"];

    /// <summary>
    /// Task 235 (D-234): one <see cref="SignalLessKind"/>'s records on one filing core table: the writer's records
    /// (<see cref="WriterCreatedRecord"/>) decided in the window, with one of the kind's codes, that resolved no Signal (so a record that
    /// resolved one stays only in <see cref="DecidedRecordsFetch"/> and is listed once, under its Signal). The core table is an INNER link
    /// on the record's typed lineage lookup (<see cref="DecisionRecordWriter.LineageColumnByCoreEntity"/>, written at create from the same
    /// core as the core pair), so Dataverse returns only the records whose core record the CALLER can read: the bound counts only what the
    /// caller could be shown, never the business unit's every record (the Deep read of D-144; the #3277 F1 lesson).
    /// </summary>
    internal static string SignalLessRecordsFetch(Guid writerUserId, SignalLessKind kind, string coreTable) =>
        new XElement("fetch",
            new XElement("entity", new XAttribute("name", "sprk_decisionrecord"),
                SignalLessRecordColumns.Select(c => new XElement("attribute", new XAttribute("name", c))),
                ConfirmedByNameLink(),
                new XElement("link-entity", new XAttribute("name", coreTable), new XAttribute("from", $"{coreTable}id"),
                    new XAttribute("to", DecisionRecordWriter.LineageColumnByCoreEntity[coreTable]), new XAttribute("link-type", "inner"),
                    new XAttribute("alias", "core")),
                new XElement("filter", new XAttribute("type", "and"),
                    DecidedRecordConditions(writerUserId),
                    new XElement("condition", new XAttribute("attribute", "sprk_actioncode"), new XAttribute("operator", "in"),
                        kind.Codes.Select(code => new XElement("value", code))),
                    new XElement("condition", new XAttribute("attribute", "sprk_steps"), new XAttribute("operator", "like"),
                        new XAttribute("value", NoResolvedSignalsLike))),
                DecidedRecordOrder()))
            .ToString(SaveOptions.DisableFormatting);

    /// <summary>Every (kind, filing core table) read of <see cref="SignalLessRecordsFetch"/>, in a fixed order.</summary>
    private static readonly IReadOnlyList<(SignalLessKind Kind, string CoreTable)> SignalLessReads =
        [.. SignalLessKinds.SelectMany(k => DecisionRecordWriter.LineageColumnByCoreEntity.Keys.Order(StringComparer.Ordinal).Select(t => (k, t)))];

    /// <summary>
    /// (3b) The Decided set's records, AS THE CALLER: the records that resolved Signals (<see cref="DecidedRecordsFetch"/>), the gate
    /// records (<see cref="GateRecordsFetch"/>) and, unless <paramref name="withSignalLess"/> is false, each <see cref="SignalLessKind"/>'s
    /// records per filing core table (<see cref="SignalLessRecordsFetch"/>, task 235, D-234), read at the same time, each paged within its own
    /// <see cref="MaxPages"/> bound (then 503 rather than a shorter history). Dataverse trims every one by the caller's own security: a secure
    /// child reaches only its family's members through the mirrored shares (D-33/D-123). Only the writer's own records are asked for (a
    /// person's forged row is never listed, task 223). A writer record that resolved no Signal and is none of these (no kind's code, and not a
    /// gate record) is read by none and not listed. The first read that failed answers, in the order above.
    /// </summary>
    private async Task<DecidedRecords> ReadDecidedRecordsAsync(DataverseConcurrencyGate gate, bool withSignalLess, CancellationToken ct)
    {
        // A WhoAmI fault throws to ReadAsync's catch (503), as in ReadDecisionRecordsAsync.
        var writerUserId = await _records.WriterUserIdAsync(ct).ConfigureAwait(false);
        var backed = gate.RunAsync(c => ReadRecordPagesAsync(DecidedRecordsFetch(writerUserId), "Decision Record", "too_many_decision_records", TryReadSignalBackedRecord, c), ct);
        var gated = gate.RunAsync(c => ReadRecordPagesAsync(GateRecordsFetch(writerUserId), "gate Decision Record", "too_many_gate_decision_records", TryReadGateRecord, c), ct);
        List<Task<DecidedRecords>> reads = [backed, gated];
        if (withSignalLess)
        {
            reads.AddRange(SignalLessReads.Select(r => gate.RunAsync(
                c => ReadRecordPagesAsync(SignalLessRecordsFetch(writerUserId, r.Kind, r.CoreTable), $"{r.Kind.Name} Decision Record",
                    r.Kind.TooMany, TryReadSignalLessRecord, c), ct)));
        }

        await SettledAsync(reads).ConfigureAwait(false);
        var records = new List<DecidedRecord>();
        foreach (var read in reads)
        {
            var result = await read.ConfigureAwait(false);
            if (result.Outcome is not null)
            {
                return result;
            }

            records.AddRange(result.Records);
        }

        return new DecidedRecords(records, null);
    }

    /// <summary>
    /// One Decided read's pages, AS THE CALLER, at most <see cref="MaxPages"/> (then <paramref name="tooMany"/>, 503). No Read on the table is
    /// an empty set (the records are omitted, with a warning); a 401, a refused later page or any other failure is a fault (503). A row
    /// <paramref name="parse"/> cannot classify is not listed, with a warning count.
    /// </summary>
    private async Task<DecidedRecords> ReadRecordPagesAsync(
        string fetchXml, string what, string tooMany, DecidedRecordParser parse, CancellationToken ct)
    {
        var found = new List<DecidedRecord>();
        var fetch = XDocument.Parse(fetchXml);
        var root = fetch.Root!;
        var unclassified = 0;
        for (var page = 1; ; page++)
        {
            if (page > MaxPages)
            {
                _logger.LogError("Signal read: more than {MaxPages} pages of {What}s for one caller; refusing rather than listing a partial history.", MaxPages, what);
                return new DecidedRecords(found, SignalReadResult.Unavailable(tooMany));
            }

            var response = await _user.GetAsync(
                $"{DecisionRecordEntitySet}?fetchXml={Uri.EscapeDataString(fetch.ToString(SaveOptions.DisableFormatting))}", ct).ConfigureAwait(false);
            if (!response.IsSuccess && response.ErrorCode == DataverseUserClientErrorCodes.AccessDenied)
            {
                if (response.StatusCode == 401 || page > 1)
                {
                    // A token that failed mid-request, or a page refused after page 1 was read: a fault, not a verdict.
                    _logger.LogWarning("Signal read: the {What} read was refused ({StatusCode}, page {Page}); unavailable.", what, response.StatusCode, page);
                    return new DecidedRecords(found, SignalReadResult.Unavailable("decision record read unauthorized"));
                }

                _logger.LogWarning("Signal read: the caller's {What} read was refused (403); the records are omitted.", what);
                return new DecidedRecords([], null);
            }

            var result = ReadAccessRows(response, "decision record");
            if (result.Outcome is { } failure)
            {
                return new DecidedRecords(found, failure);
            }

            foreach (var raw in result.Rows)
            {
                if (parse(raw, out var record))
                {
                    found.Add(record);
                }
                else
                {
                    unclassified++;
                }
            }

            if (response.Body is not { } body || !HasMoreRecords(body))
            {
                break;
            }

            var cookie = PagingCookieOf(body);
            if (cookie is null)
            {
                return new DecidedRecords(found, SignalReadResult.Unavailable("paging_cookie_missing"));
            }

            root.SetAttributeValue("page", (page + 1).ToString(CultureInfo.InvariantCulture));
            root.SetAttributeValue("paging-cookie", cookie);
        }

        if (unclassified > 0)
        {
            _logger.LogWarning("Signal read: {Count} {What}s could not be classified; not listed.", unclassified, what);
        }

        return new DecidedRecords(found, null);
    }

    private delegate bool DecidedRecordParser(JsonElement raw, out DecidedRecord record);

    /// <summary>A record that resolved Signals: listed only under them (step 10). One whose <c>sprk_steps</c> cannot say which Signals it
    /// resolved, or says none, is not classified (no rule could decide who sees it).</summary>
    private static bool TryReadSignalBackedRecord(JsonElement raw, out DecidedRecord record)
    {
        record = null!;
        if (!WorklistDecisionRecordReader.TryParse(raw, out var row)
            || DecisionCommitService.ResolvedSignalIdsOf(ReadString(raw, "sprk_steps")) is not { } signals
            || signals.Where(id => id != Guid.Empty).Distinct().ToList() is not { Count: > 0 } ids)
        {
            return false;
        }

        record = new DecidedRecord(row, ids, null, null, false);
        return true;
    }

    /// <summary>A gate record: listed by its own core-record stamp (step 10b). As SignalRow, a half pair (type without id, or id without
    /// type) is neither "no core" nor a core to check, so it is never listed.</summary>
    private static bool TryReadGateRecord(JsonElement raw, out DecidedRecord record)
    {
        record = null!;
        if (!WorklistDecisionRecordReader.TryParse(raw, out var row))
        {
            return false;
        }

        var hasType = TryReadGuid(raw, "_sprk_corerecordtype_value", out var coreType);
        var coreText = ReadString(raw, "sprk_corerecordid");
        var hasCoreId = Guid.TryParse(coreText, out var coreId) && coreId != Guid.Empty;
        record = new DecidedRecord(
            row,
            [],
            hasType && hasCoreId ? coreType : null,
            hasType && hasCoreId ? coreId : null,
            !hasType && string.IsNullOrWhiteSpace(coreText));
        return true;
    }

    /// <summary>Task 235 (D-234): a <see cref="SignalLessKind"/> record, listed only under its core record (step 10b): never Not filed
    /// (<c>HasNoCore</c> is false, whatever the stamp), and a half pair is no core to check, so neither is ever listed.</summary>
    private static bool TryReadSignalLessRecord(JsonElement raw, out DecidedRecord record)
    {
        if (!TryReadGateRecord(raw, out record))
        {
            return false;
        }

        record = record with { HasNoCore = false };
        return true;
    }

    /// <summary>
    /// (10) Each record of <paramref name="decided"/> once under every one of its Signals in <paramref name="visible"/> (the rows steps 4 to
    /// 9b kept), carrying that record, in the records' order (newest decision first). A Signal two records resolved is two rows; a record
    /// none of whose Signals is visible is not listed.
    /// </summary>
    private static List<VisibleRow> ListedUnderTheirSignals(List<VisibleRow> visible, DecidedRecords decided)
    {
        var bySignal = new Dictionary<Guid, VisibleRow>();
        foreach (var v in visible)
        {
            bySignal.TryAdd(v.Row.SignalId, v);
        }

        var listed = new List<VisibleRow>();
        foreach (var record in decided.Records)
        {
            foreach (var signalId in record.SignalIds)
            {
                if (bySignal.TryGetValue(signalId, out var row))
                {
                    listed.Add(row with { Decision = record.Record });
                }
            }
        }

        return listed;
    }

    /// <summary>A Decided-set record with no Signal, as listed, and the core record it is grouped under (null: Not filed).</summary>
    private sealed record ListedRecord(WorklistCoreRecord? Core, WorklistDecisionRecord Record);

    private sealed record UnbackedRecords(List<ListedRecord> Listed, SignalReadResult? Outcome);

    /// <summary>
    /// (10b) Task 226 (D-231): the records of <paramref name="decided"/> that resolved no Signal: the gate records (D-139), each back through
    /// the caller's own read of its communication (<see cref="GateRecordsFetch"/>'s inner join), and, task 235 (D-234), the Record Procedure,
    /// invoice-level billing (D-236) and assign-firm records, each back through the caller's own read of its core record
    /// (<see cref="SignalLessRecordsFetch"/>'s inner join). Each is then kept by the record's OWN core stamp, as the worklist keeps a Signal: with a core record (D-34/D-36), only
    /// when the caller's own batched read of that core returns it (a type outside uac-r2's core taxonomy is dropped); with a half pair, never;
    /// with no core record (D-35/D-39), a gate record is listed Not filed (the communication read above is its rule) and no other is. Each is
    /// listed once (by id), newest decision first (stable: records decided at the same time keep the order they were read in), with no steps
    /// or follow-ons (there is no Open to replay them). None for a narrowed read (<paramref name="narrowed"/>: one Work Item, or task
    /// 201's finance read). A fault
    /// is 503, never a shorter list.
    /// </summary>
    private async Task<UnbackedRecords> ListUnbackedRecordsAsync(
        DecidedRecords? decided, bool narrowed, DataverseConcurrencyGate gate, CancellationToken ct)
    {
        var listed = new List<ListedRecord>();
        var records = decided is null || narrowed
            ? []
            : decided.Records.Where(r => r.SignalIds.Count == 0).DistinctBy(r => r.Record.RecordId)
                .OrderByDescending(r => r.Record.DecidedOn).ToList();
        if (records.Count == 0)
        {
            return new UnbackedRecords(listed, null);
        }

        var catalog = await gate.RunAsync(c => ReadCatalogAsync(records.Select(r => r.CoreTypeId), c), ct).ConfigureAwait(false);
        var cores = await ReadReadableCoresAsync(
            [.. records.Where(r => r.CoreTypeId is not null && r.CoreId is not null).Select(r => (r.CoreTypeId!.Value, r.CoreId!.Value))],
            catalog, gate, "Decision Records", ct).ConfigureAwait(false);
        if (cores.Outcome is { } coreFailure)
        {
            return new UnbackedRecords(listed, coreFailure);
        }

        foreach (var r in records)
        {
            var shown = r.Record with { Steps = null, FollowOns = [] };
            if (r.HasNoCore)
            {
                listed.Add(new ListedRecord(null, shown));
                continue;
            }

            if (r.CoreTypeId is { } typeId && r.CoreId is { } coreId && cores.Readable.TryGetValue((typeId, coreId), out var display))
            {
                var type = catalog[typeId];
                listed.Add(new ListedRecord(new WorklistCoreRecord(type.LogicalName, coreId, type.Label, display.Name, display.Number), shown));
            }
        }

        return new UnbackedRecords(listed, null);
    }

    // ---------------------------------------------------------------------------------------------------------------
    // (9) the witness rule at read time (D-123)
    // ---------------------------------------------------------------------------------------------------------------

    /// <summary>
    /// Each returned row's stored witness lines, judged now (<see cref="SignalSuppressionService.WitnessDetailShownOnReadAsync"/>): a
    /// line that carries a <c>text</c> or <c>source</c> keeps them only when the caller's own read returns its witness
    /// (<see cref="WitnessesTheCallerReadsAsync"/>, D-142) AND its witness is in the Signal's own known secure family (D-123);
    /// otherwise both are removed and the line carries <c>"withheld": true</c> (kind, ref, tier, as-of and clause stay). A context line
    /// (a witness-table ref with no clause) in that case is left out of the response instead, in the order of the rest. A fault in
    /// either judgement withholds every such line (fail closed; the list itself is unchanged). Stored evidence that is not a JSON array
    /// is returned as null: what it holds cannot be judged line by line. #4155: for a caller who is not an internal systemuser, a witness
    /// the external narrowing hides counts as one the caller's read did not return (<see cref="NarrowedForExternalCallerAsync"/>).
    /// </summary>
    private async Task<List<VisibleRow>> ApplyWitnessRuleAsync(
        List<VisibleRow> rows, Lazy<Task<bool>> callerIsExternalOrUnknown, DataverseConcurrencyGate gate, CancellationToken ct)
    {
        var parsed = new Dictionary<Guid, JsonArray?>();
        var asked = new List<(Guid SignalId, IReadOnlyList<string> References)>();
        foreach (var row in rows)
        {
            if (string.IsNullOrWhiteSpace(row.Row.EvidenceRefs) || parsed.ContainsKey(row.Row.SignalId))
            {
                continue;
            }

            var lines = ParseEvidence(row.Row.EvidenceRefs);
            parsed[row.Row.SignalId] = lines;
            var references = lines?.OfType<JsonObject>().Where(HasDetail).Select(RefOf).OfType<string>().ToList();
            if (references is { Count: > 0 })
            {
                asked.Add((row.Row.SignalId, references));
            }
        }

        if (parsed.Count == 0)
        {
            return rows;
        }

        // D-142 (task 151): the caller's own read of the witness rows first; a fault there withholds every detail on the page.
        IReadOnlyDictionary<Guid, IReadOnlySet<string>>? shown = new Dictionary<Guid, IReadOnlySet<string>>();
        if (asked.Count > 0)
        {
            var readable = await WitnessesTheCallerReadsAsync(asked.SelectMany(a => a.References), callerIsExternalOrUnknown, gate, ct)
                .ConfigureAwait(false);
            shown = readable is null
                ? null
                : await gate.RunAsync(c => _families.WitnessDetailShownOnReadAsync(asked, readable, c), ct).ConfigureAwait(false);
        }

        var withheld = 0;
        var dropped = 0;
        var result = new List<VisibleRow>(rows.Count);
        foreach (var row in rows)
        {
            if (!parsed.TryGetValue(row.Row.SignalId, out var lines))
            {
                result.Add(row);
                continue;
            }

            if (lines is null)
            {
                result.Add(row with { Row = row.Row with { EvidenceRefs = null } });
                continue;
            }

            var keep = shown is not null && shown.TryGetValue(row.Row.SignalId, out var set) ? set : null;
            var copy = (JsonArray)lines.DeepClone();
            for (var i = copy.Count - 1; i >= 0; i--)
            {
                if (copy[i] is not JsonObject line || !HasDetail(line))
                {
                    continue;
                }

                if (keep is not null && RefOf(line) is { } reference && keep.Contains(reference))
                {
                    continue;
                }

                // A context line (a witness row's ref, no clause: the intake approval's documents and clause table) whose detail the
                // reader cannot see is left out of the response; its bare ref would still name a row the reader may not see. A line
                // with a clause keeps the withheld shape (D-142).
                if (IsContextLine(line))
                {
                    copy.RemoveAt(i);
                    dropped++;
                    continue;
                }

                line.Remove("text");
                line.Remove("source");
                line["withheld"] = true;
                withheld++;
            }

            result.Add(row with { Row = row.Row with { EvidenceRefs = copy.ToJsonString() } });
        }

        if (withheld > 0 || dropped > 0)
        {
            _logger.LogInformation("Signal read: the detail of {Count} witness line(s) is withheld and {Dropped} context line(s) are left out (a witness the caller cannot read, or another or an undetermined secure family; D-142, D-123).", withheld, dropped);
        }

        return result;

        static bool HasDetail(JsonObject line) => line["text"] is not null || line["source"] is not null;

        // No clause and a witness-table ref ({table}:{id}). Billing lines (refs that name no witness row) are not context lines.
        static bool IsContextLine(JsonObject line) =>
            (line["clause"] is null || (line["clause"] is JsonValue c && c.TryGetValue<string>(out var text) && string.IsNullOrWhiteSpace(text)))
            && SignalSuppressionService.WitnessOf(RefOf(line)) is not null;

        static string? RefOf(JsonObject line) => line["ref"] is JsonValue value && value.TryGetValue<string>(out var text) ? text : null;
    }

    /// <summary>
    /// D-142 (task 151): the witnesses (<see cref="SignalSuppressionService.WitnessOf"/>) the CALLER's own read returns. One batched
    /// read per witness table per request, in lists of at most <see cref="WitnessIdChunk"/> ids, never one per witness. The table's
    /// entity set and key come from uac-r2's lineage (<see cref="SecureChildLineage"/>), the only tables a witness can name. A table
    /// the caller has no Read on (403) returns none of its rows. Any other failure (a 5xx, throttling, an unparseable body, an
    /// exception) returns null: the caller then withholds every detail on the page, and the list itself is unchanged (fail closed,
    /// logged at Warning with the table and the error code only). #4155: the rows it returns are then narrowed for a caller who is not an
    /// internal systemuser (<see cref="NarrowedForExternalCallerAsync"/>); an internal caller's set is returned as read.
    /// </summary>
    /// <remarks>Component justification (CLAUDE.md section 11). Existing: the core-record and subject reads above (batched caller
    /// reads through <see cref="IDataverseUserClient"/>, <see cref="InFilter"/>). Extension: they read core and subject tables, never
    /// the rows a Signal's evidence quotes, so this applies the same caller read to the witness rows. Cost of doing nothing: a reader
    /// sees the subject and sender of a communication they cannot open (re-filed to another business unit's matter, or unfiled and
    /// privately owned), contrary to D-142.</remarks>
    private async Task<IReadOnlySet<(string Table, Guid Id)>?> WitnessesTheCallerReadsAsync(
        IEnumerable<string> references, Lazy<Task<bool>> callerIsExternalOrUnknown, DataverseConcurrencyGate gate, CancellationToken ct)
    {
        var readable = new HashSet<(string Table, Guid Id)>();

        // Task 222 (D): every (table, chunk) read starts together; they are judged below in the serial order, so the first failure the
        // serial loop met is the one logged and answered (null), as before.
        var reads = references.Select(SignalSuppressionService.WitnessOf).OfType<(string Table, Guid Id)>().Distinct()
            .GroupBy(w => w.Table, StringComparer.Ordinal)
            .Select(byTable =>
            {
                var lineage = SecureChildLineage.Children[byTable.Key];
                var pk = lineage.IdColumn;
                return (Table: byTable.Key, Pk: pk, Chunks: byTable.Select(w => w.Id).Chunk(WitnessIdChunk)
                    .Select(chunk => (Chunk: chunk, Read: gate.RunAsync(
                        c => _user.GetAsync($"{lineage.EntitySet}?$select={pk}&$filter={InFilter(pk, chunk)}", c), ct)))
                    .ToList());
            })
            .ToList();
        await SettledAsync(reads.SelectMany(t => t.Chunks.Select(c => (Task)c.Read))).ConfigureAwait(false);

        foreach (var (table, pk, chunks) in reads)
        {
            foreach (var (chunk, read) in chunks)
            {
                DataverseUserResponse response;
                try
                {
                    response = await read.ConfigureAwait(false);
                }
                catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
                {
                    _logger.LogWarning(SuppressionEvents.WitnessReadFailed,
                        "Signal read: the caller's read of {Table} witnesses faulted ({ExceptionType}); every witness line is shown without its detail (D-142, fail closed).",
                        table, ex.GetType().Name);
                    return null;
                }

                if (response.IsSuccess
                    && response.Body is { } body && body.TryGetProperty("value", out var value) && value.ValueKind == JsonValueKind.Array)
                {
                    foreach (var row in value.EnumerateArray())
                    {
                        if (TryReadGuid(row, pk, out var id) && chunk.Contains(id))
                        {
                            readable.Add((table, id));
                        }
                    }

                    continue;
                }

                // A 403 is "no Read on the table": none of its witnesses is readable. A 401 is the same mapped code but means the
                // caller's token failed mid-request, which is a fault (every detail on the page is withheld), not a verdict.
                if (!response.IsSuccess && response.ErrorCode == DataverseUserClientErrorCodes.AccessDenied && response.StatusCode != 401)
                {
                    continue;
                }

                _logger.LogWarning(SuppressionEvents.WitnessReadFailed,
                    "Signal read: the caller's read of {Table} witnesses failed ({ErrorCode}); every witness line is shown without its detail (D-142, fail closed).",
                    table, response.IsSuccess ? "unparseable" : response.ErrorCode);
                return null;
            }
        }

        return await NarrowedForExternalCallerAsync(readable, callerIsExternalOrUnknown, gate, ct).ConfigureAwait(false);
    }

    /// <summary>#4155: what a witness table's rows need, beyond the caller's own read, before a caller who is not an internal systemuser
    /// keeps their detail (<see cref="ExternalWitnessRules"/>).</summary>
    internal enum ExternalWitnessRule
    {
        /// <summary>Never kept for such a caller: no decision of the internal plane can show it to them.</summary>
        Withheld = 0,

        /// <summary>THE internal plane's document narrowing (<see cref="InternalPlaneDocumentNarrowing.NarrowForExternalCallerAsync"/>)
        /// returns the document as visible.</summary>
        DocumentNarrowing = 1,

        /// <summary>The analysis routes' withholding (<see cref="AnalysisAuthorizationFilter.IsAnalysisDocumentHiddenFromCallerAsync"/>):
        /// not on a service request, and every document it derives from shown by the document narrowing.</summary>
        AnalysisWithholding = 2,
    }

    /// <summary>#4155: the explicit entries of <see cref="ExternalWitnessRules"/>. Declared BEFORE it: static fields are initialised in
    /// textual order, so this one is set when <see cref="BuildExternalWitnessRules"/> runs for it. Internal so a test can report a listed
    /// table that the registry marks <see cref="ExternalMarkerKind.Never"/> or <see cref="ExternalMarkerKind.HardDeny"/>.</summary>
    internal static readonly IReadOnlyDictionary<string, ExternalWitnessRule> ListedExternalWitnessRules =
        new Dictionary<string, ExternalWitnessRule>(StringComparer.Ordinal)
        {
            ["sprk_document"] = ExternalWitnessRule.DocumentNarrowing,
            ["sprk_analysis"] = ExternalWitnessRule.AnalysisWithholding,

            // Predicate: an own-row rule not reused here.
            ["sprk_communication"] = ExternalWitnessRule.Withheld,
            ["sprk_communicationthread"] = ExternalWitnessRule.Withheld,
            ["sprk_invoice"] = ExternalWitnessRule.Withheld,

            // Document text with no reusable decision of its own.
            ["sprk_analysisoutput"] = ExternalWitnessRule.Withheld,

            // None: inherited taint (Restricted roots, hidden lineage parents) applies, which the caller's own read does not.
            ["sprk_agreement"] = ExternalWitnessRule.Withheld,
            ["sprk_billingevent"] = ExternalWitnessRule.Withheld,
            ["sprk_budget"] = ExternalWitnessRule.Withheld,
            ["sprk_budgetrevision"] = ExternalWitnessRule.Withheld,
            ["sprk_budgetbucket"] = ExternalWitnessRule.Withheld,
            ["sprk_communicationattachment"] = ExternalWitnessRule.Withheld,
            ["sprk_communicationparticipant"] = ExternalWitnessRule.Withheld,
            ["sprk_decisionrecord"] = ExternalWitnessRule.Withheld,
            ["sprk_event"] = ExternalWitnessRule.Withheld,
            ["sprk_eventlog"] = ExternalWitnessRule.Withheld,
            ["sprk_fileversion"] = ExternalWitnessRule.Withheld,
            ["sprk_invoicesubmission"] = ExternalWitnessRule.Withheld,
            ["sprk_invoiceapproval"] = ExternalWitnessRule.Withheld,
            ["sprk_externalidentifier"] = ExternalWitnessRule.Withheld,
            ["sprk_invoicecorrection"] = ExternalWitnessRule.Withheld,
            ["sprk_kpiassessment"] = ExternalWitnessRule.Withheld,
            ["sprk_memo"] = ExternalWitnessRule.Withheld,
            ["sprk_reportcard"] = ExternalWitnessRule.Withheld,
            ["sprk_signal"] = ExternalWitnessRule.Withheld,
            ["sprk_spendsignal"] = ExternalWitnessRule.Withheld,
            ["sprk_spendsnapshot"] = ExternalWitnessRule.Withheld,
            ["sprk_todo"] = ExternalWitnessRule.Withheld,
        };

    /// <summary>
    /// #4155 (agreed with unified-access-control-r2): the CLOSED map from every witness table (every <see cref="SecureChildLineage.Children"/>
    /// key, the only tables <see cref="SignalSuppressionService.WitnessOf"/> can name) to the internal plane's existing decision for a
    /// caller who is not an internal systemuser. A table with no entry is withheld; a test fails when a lineage table has none. The
    /// <see cref="ExternalMarkerKind.Never"/> and <see cref="ExternalMarkerKind.HardDeny"/> entries are taken from the registry's own
    /// markers, never named again here (uac-r2 191b: the registry is the one table-to-marker map). Precedence fails closed: such a
    /// registry marking overrides any listed entry, so a listed table the registry marks Never or HardDeny is withheld.
    /// <list type="bullet">
    /// <item><c>sprk_document</c>: THE document narrowing, as the document routes apply it.</item>
    /// <item><c>sprk_analysis</c>: the analysis routes' withholding (its documents, its service request).</item>
    /// <item>Every other table is withheld. <see cref="ExternalMarkerKind.Never"/> and <see cref="ExternalMarkerKind.HardDeny"/> tables are
    /// never externally visible. The <see cref="ExternalMarkerKind.Predicate"/> tables other than the document (the communication, its
    /// thread, the invoice) have an own-row rule this read does not reuse here. The <see cref="ExternalMarkerKind.None"/> tables are NOT
    /// "the caller's read decides": the external plane hides such a row when a root it is filed under is Restricted or a lineage parent
    /// is hidden (<c>ExternalVisibility</c>, the taint closure), which the caller's own read does not apply. The analysis output
    /// carries a document's text with no reusable decision of its own.</item>
    /// </list>
    /// </summary>
    /// <remarks>Known limit: a <see cref="ExternalMarkerKind.None"/> lineage table is withheld from every caller who is not an internal
    /// systemuser, even where the external plane would show its row. If a future external need for such a table arises, that table is
    /// added here explicitly, through <c>AppOnlyExternalVisibility</c>'s decision for it, with its own access review; it is never
    /// opened by default.</remarks>
    internal static readonly FrozenDictionary<string, ExternalWitnessRule> ExternalWitnessRules =
        BuildExternalWitnessRules(SecureChildLineage.Children.Values.Select(t => (t.LogicalName, t.External.Kind)));

    /// <summary>
    /// #4155: <see cref="ExternalWitnessRules"/> from the explicit entries and the registry's markers (<paramref name="registryMarkers"/>:
    /// each lineage table and its <see cref="ExternalMarkerKind"/>). Every <see cref="ExternalMarkerKind.Never"/> or
    /// <see cref="ExternalMarkerKind.HardDeny"/> table is set to <see cref="ExternalWitnessRule.Withheld"/>, OVERRIDING any listed entry
    /// (fail closed: the registry's never-show marking wins over a listed narrowing). The build never throws at type initialisation;
    /// a test reports a listed narrowed table so marked, so the conflict is seen rather than silently resolved.
    /// </summary>
    internal static FrozenDictionary<string, ExternalWitnessRule> BuildExternalWitnessRules(
        IEnumerable<(string Table, ExternalMarkerKind Kind)> registryMarkers)
    {
        var rules = new Dictionary<string, ExternalWitnessRule>(ListedExternalWitnessRules, StringComparer.Ordinal);
        foreach (var (table, kind) in registryMarkers)
        {
            // Never / HardDeny: never externally visible, by the registry's own markers; overrides a listed entry (fail closed).
            if (kind is ExternalMarkerKind.Never or ExternalMarkerKind.HardDeny)
            {
                rules[table] = ExternalWitnessRule.Withheld;
            }
        }

        return rules.ToFrozenDictionary(StringComparer.Ordinal);
    }

    /// <summary>The document narrowing's log label for the worklist's witnesses (no ids).</summary>
    private const string WitnessNarrowingSurface = "worklist-witnesses";

    /// <summary>
    /// #4155: <paramref name="readable"/> (the witnesses the caller's own read returned) narrowed for a caller who is not an internal
    /// systemuser, by the internal plane's EXISTING decisions (<see cref="ExternalWitnessRules"/>); nothing of those rules is copied here.
    /// A witness it removes is then judged exactly as one the caller cannot read (NFR-01: the same withheld clause line, the same left-out
    /// context line; nothing tells the two apart).
    /// <list type="bullet">
    /// <item>Who: <see cref="IsExternalOrUnknownCallerAsync"/>'s answer, the one the policy enrichment uses. A lookup that FAILS counts as
    /// external here (fail closed, as <see cref="InternalPlaneDocumentNarrowing"/>). An internal caller's set is returned unchanged and
    /// nothing more is read; an empty set asks nothing.</item>
    /// <item>Analyses: ONE app-only read of their <see cref="AnalysisAuthorizationFilter.AnalysisWithholdingColumns"/> (in lists of at most
    /// <see cref="WitnessIdChunk"/> ids), judged by the analysis routes' own pieces. A row that does not come back is withheld.</item>
    /// <item>Documents: ONE narrowing call over the document witnesses and the analyses' documents together.</item>
    /// <item>A fault in either withholds every witness that depends on it (fail closed), logged at Warning with the table and the error
    /// type only (ADR-015: no ids, no text); the list itself is unchanged.</item>
    /// </list>
    /// </summary>
    private async Task<IReadOnlySet<(string Table, Guid Id)>> NarrowedForExternalCallerAsync(
        HashSet<(string Table, Guid Id)> readable, Lazy<Task<bool>> callerIsExternalOrUnknown, DataverseConcurrencyGate gate,
        CancellationToken ct)
    {
        if (readable.Count == 0)
        {
            return readable;
        }

        bool narrowed;
        try
        {
            narrowed = await callerIsExternalOrUnknown.Value.ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            _logger.LogWarning(SuppressionEvents.WitnessReadFailed,
                "Signal read: the caller's external flag could not be read ({ExceptionType}); the witnesses are narrowed as for an external caller (#4155, fail closed).",
                ex.GetType().Name);
            narrowed = true;
        }

        if (!narrowed)
        {
            return readable;
        }

        var documents = new HashSet<Guid>();
        var analyses = new HashSet<Guid>();
        foreach (var (table, id) in readable)
        {
            switch (ExternalWitnessRules.GetValueOrDefault(table, ExternalWitnessRule.Withheld))
            {
                case ExternalWitnessRule.DocumentNarrowing:
                    documents.Add(id);
                    break;
                case ExternalWitnessRule.AnalysisWithholding:
                    analyses.Add(id);
                    break;
            }
        }

        var analysisDocuments = analyses.Count == 0
            ? new Dictionary<Guid, IReadOnlyList<Guid>>()
            : await gate.RunAsync(c => AnalysisDocumentsAsync(analyses, c), ct).ConfigureAwait(false);
        var asked = documents.Concat(analysisDocuments.Values.SelectMany(d => d)).ToHashSet();
        var shown = asked.Count == 0
            ? new HashSet<Guid>()
            : await gate.RunAsync(c => VisibleWitnessDocumentsAsync(asked, c), ct).ConfigureAwait(false);

        var kept = new HashSet<(string Table, Guid Id)>();
        foreach (var witness in readable)
        {
            var keep = ExternalWitnessRules.GetValueOrDefault(witness.Table, ExternalWitnessRule.Withheld) switch
            {
                ExternalWitnessRule.DocumentNarrowing => shown.Contains(witness.Id),
                ExternalWitnessRule.AnalysisWithholding =>
                    analysisDocuments.TryGetValue(witness.Id, out var derivedFrom) && derivedFrom.All(shown.Contains),
                _ => false,
            };
            if (keep)
            {
                kept.Add(witness);
            }
        }

        if (kept.Count != readable.Count)
        {
            _logger.LogInformation(
                "Signal read: {Count} of {Total} witness(es) the caller reads are withheld from a caller who is not an internal systemuser (#4155).",
                readable.Count - kept.Count, readable.Count);
        }

        return kept;
    }

    /// <summary>
    /// #4155: each analysis of <paramref name="analysisIds"/> the analysis routes would NOT withhold for its service request, with the
    /// documents it derives from (<see cref="AnalysisAuthorizationFilter.IsOnServiceRequest"/>,
    /// <see cref="AnalysisAuthorizationFilter.DocumentIdsOf"/>). One app-only read of
    /// <see cref="AnalysisAuthorizationFilter.AnalysisWithholdingColumns"/>, as those routes read them. An analysis that is on a service
    /// request or does not come back is absent (withheld); a read fault returns none (every analysis withheld).
    /// </summary>
    private async Task<Dictionary<Guid, IReadOnlyList<Guid>>> AnalysisDocumentsAsync(IReadOnlyCollection<Guid> analysisIds, CancellationToken ct)
    {
        var found = new Dictionary<Guid, IReadOnlyList<Guid>>();
        try
        {
            foreach (var chunk in analysisIds.Chunk(WitnessIdChunk))
            {
                var query = new QueryExpression(AnalysisAuthorizationFilter.AnalysisEntityLogicalName)
                {
                    ColumnSet = new ColumnSet(AnalysisAuthorizationFilter.AnalysisWithholdingColumns),
                };
                query.Criteria.AddCondition(
                    $"{AnalysisAuthorizationFilter.AnalysisEntityLogicalName}id", ConditionOperator.In, chunk.Cast<object>().ToArray());
                var rows = await _entities.RetrieveMultipleAsync(query, ct).ConfigureAwait(false);
                foreach (var row in rows.Entities.Where(e => chunk.Contains(e.Id)))
                {
                    if (!AnalysisAuthorizationFilter.IsOnServiceRequest(row))
                    {
                        found[row.Id] = AnalysisAuthorizationFilter.DocumentIdsOf(row);
                    }
                }
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            _logger.LogWarning(SuppressionEvents.WitnessReadFailed,
                "Signal read: the external narrowing of {Table} witnesses faulted ({ExceptionType}); those witnesses are withheld (#4155, fail closed).",
                AnalysisAuthorizationFilter.AnalysisEntityLogicalName, ex.GetType().Name);
            return new();
        }

        return found;
    }

    /// <summary>
    /// #4155: the documents of <paramref name="documentIds"/> THE internal plane's document narrowing shows a caller who is not an internal
    /// systemuser (<see cref="InternalPlaneDocumentNarrowing.NarrowForExternalCallerAsync"/>: ONE call). No request to resolve the seam
    /// from, or a narrowing that could not decide, shows none.
    /// </summary>
    private async Task<HashSet<Guid>> VisibleWitnessDocumentsAsync(IReadOnlyCollection<Guid> documentIds, CancellationToken ct)
    {
        if (_requests.HttpContext is not { } request)
        {
            _logger.LogWarning(SuppressionEvents.WitnessReadFailed,
                "Signal read: the external narrowing of {Table} witnesses could not run ({ErrorCode}); those witnesses are withheld (#4155, fail closed).",
                "sprk_document", "no-request");
            return [];
        }

        var visibility = await InternalPlaneDocumentNarrowing.NarrowForExternalCallerAsync(
            request, documentIds.Select(id => (string?)id.ToString("D")), WitnessNarrowingSurface, _logger, ct).ConfigureAwait(false);
        if (visibility.Faulted)
        {
            _logger.LogWarning(SuppressionEvents.WitnessReadFailed,
                "Signal read: the external narrowing of {Table} witnesses failed ({ErrorCode}); those witnesses are withheld (#4155, fail closed).",
                "sprk_document", "narrowing-faulted");
            return [];
        }

        return [.. documentIds.Where(id => visibility.IsShown(id.ToString("D")))];
    }

    // ---------------------------------------------------------------------------------------------------------------
    // (9b) a billing Duplicate's earlier invoice (D-176, task 157)
    // ---------------------------------------------------------------------------------------------------------------

    /// <summary>Evidence kind of a billing reference value (ebilling's <c>BillingFindingSignalMapper.ReferenceEvidenceKind</c>).</summary>
    internal const string BillingReferenceKind = "billing.reference";

    /// <summary>The prefix of every Duplicate reason code (ebilling's <c>BillingReasonCodes</c>: <c>duplicate.invoice_number</c>, ...).</summary>
    private const string DuplicateReasonPrefix = "duplicate.";

    /// <summary>The ref prefix of every evidence line that quotes the earlier submission (ebilling's <c>DuplicateHandler</c>).</summary>
    internal const string DuplicateOfPrefix = "duplicateOf.";

    internal const string DuplicateOfInvoiceIdRef = "duplicateOf.invoiceId";
    internal const string DuplicateOfTrackingNumberRef = "duplicateOf.trackingNumber";

    /// <summary><c>sprk_billingevent</c>'s entity set (live on spaarkedev1, 2026-10-21): a line-level Duplicate's subject.</summary>
    internal const string BillingEventEntitySet = "sprk_billingevents";

    /// <summary>Evidence kind of a merged reason (ebilling's <c>BillingFindingSignalMapper.ReasonEvidenceKind</c>): <c>Ref</c> is its reason code.</summary>
    internal const string BillingReasonKind = "billing.reason";

    /// <summary>What a stored Duplicate quotes about its earlier invoice: the <c>duplicateOf.invoiceId</c> values that are GUIDs, and
    /// whether it is a same-invoice repeat (#2294): a <c>billing.reason</c> line names <c>duplicate.line_same_invoice</c> and no other
    /// <c>duplicate.*</c> reason does (<see cref="EarlierInvoiceReadability.IsSameInvoiceRepeat"/>).</summary>
    private sealed record DuplicateQuote(IReadOnlyList<Guid> InvoiceIds, bool SameInvoiceRepeat);

    /// <summary>
    /// D-176: the rows whose STORED evidence has a <c>billing.reference</c> line (kind and ref matched case-insensitively) with ref
    /// <c>duplicateOf.invoiceId</c> or <c>duplicateOf.trackingNumber</c>, with what those lines quote. No other row is a Duplicate.
    /// Evidence that is not a JSON array cannot be judged and is returned as null by (9) anyway.
    /// </summary>
    private static Dictionary<Guid, DuplicateQuote> DuplicateQuotesOf(IEnumerable<VisibleRow> rows)
    {
        var quotes = new Dictionary<Guid, DuplicateQuote>();
        foreach (var row in rows)
        {
            if (string.IsNullOrWhiteSpace(row.Row.EvidenceRefs) || ParseEvidence(row.Row.EvidenceRefs) is not { } lines)
            {
                continue;
            }

            var duplicate = false;
            var ids = new List<Guid>();
            var reasons = new List<string>();
            foreach (var line in lines.OfType<JsonObject>())
            {
                if (string.Equals(StringOf(line["kind"]), BillingReasonKind, StringComparison.OrdinalIgnoreCase)
                    && StringOf(line["ref"]) is { } reason)
                {
                    reasons.Add(reason);
                    continue;
                }

                if (!string.Equals(StringOf(line["kind"]), BillingReferenceKind, StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                var reference = StringOf(line["ref"]);
                var text = StringOf(line["text"]);
                if (string.Equals(reference, DuplicateOfInvoiceIdRef, StringComparison.OrdinalIgnoreCase))
                {
                    duplicate = true;
                    if (Guid.TryParse(text, out var id) && id != Guid.Empty)
                    {
                        ids.Add(id);
                    }
                }
                else if (string.Equals(reference, DuplicateOfTrackingNumberRef, StringComparison.OrdinalIgnoreCase))
                {
                    duplicate = true;
                }
            }

            if (duplicate)
            {
                var sameInvoice = reasons.Any(EarlierInvoiceReadability.IsSameInvoiceRepeat)
                    && reasons.Where(r => r.StartsWith(DuplicateReasonPrefix, StringComparison.Ordinal)).All(EarlierInvoiceReadability.IsSameInvoiceRepeat);
                quotes[row.Row.SignalId] = new DuplicateQuote([.. ids.Distinct()], sameInvoice);
            }
        }

        return quotes;
    }

    /// <summary>
    /// D-176: each Duplicate row keeps its earlier-invoice detail only when the caller's own read returns every earlier invoice it
    /// quotes (<see cref="EarlierInvoiceReadability"/>). Otherwise the row takes ebilling's write-time withheld shape: no
    /// <c>duplicateOf.*</c> line, every other line without <c>text</c> or <c>source</c> and marked <c>"withheld": true</c>, and the
    /// sentence <see cref="EarlierInvoiceReadability.WithheldSentence"/>. The title is unchanged (ebilling's headlines are static
    /// text). A fault in any read withholds every Duplicate row on the page; no other row is touched and the list is unchanged.
    /// </summary>
    private async Task<List<VisibleRow>> ApplyDuplicateRuleAsync(
        List<VisibleRow> rows,
        IReadOnlyDictionary<Guid, DuplicateQuote> duplicates,
        IReadOnlyDictionary<Guid, CatalogRow> catalog,
        Dictionary<Guid, Guid>? invoiceOfLine,
        CancellationToken ct)
    {
        var shown = await DuplicatesShownAsync(rows, duplicates, catalog, invoiceOfLine, ct).ConfigureAwait(false);
        var withheld = 0;
        var result = new List<VisibleRow>(rows.Count);
        foreach (var row in rows)
        {
            if (!duplicates.ContainsKey(row.Row.SignalId) || shown.Contains(row.Row.SignalId))
            {
                result.Add(row);
                continue;
            }

            result.Add(row with
            {
                Row = row.Row with
                {
                    EvidenceRefs = WithheldDuplicateEvidence(row.Row.EvidenceRefs),
                    Sentence = EarlierInvoiceReadability.WithheldSentence,
                },
            });
            withheld++;
        }

        if (withheld > 0)
        {
            _logger.LogInformation(
                "Signal read: the earlier-invoice detail of {Count} Duplicate Signal(s) is withheld (an earlier invoice the caller cannot read, a number-only finding, or a fault; D-176).",
                withheld);
        }

        return result;
    }

    /// <summary>
    /// The Duplicate rows whose earlier invoice(s) the caller reads, by the ONE rule (<see cref="EarlierInvoiceReadability.ReferencesOf"/>,
    /// #2294 / DEF-043). An id quoted as <c>duplicateOf.invoiceId</c> is judged directly (unchanged). A same-invoice repeat
    /// (<c>duplicate.line_same_invoice</c>) is judged by its line's OWN current invoice: the subject billing event's invoice, read as the
    /// caller, which counts only when it is filed under the Signal's FROZEN core record (DEF-043); no number is looked up. Any other
    /// Duplicate (identified only by a tracking number, an invoice subject among them) is withheld with the generic sentence, whatever
    /// the number would resolve to. Withheld also: a same-invoice repeat whose subject is not a billing event, whose event the caller
    /// cannot read or has no invoice, or whose invoice the caller cannot read, has no single core record, or is on another core record
    /// than the Signal's. Reads per request: at most one billing-event read and one read of those events' invoices' core records (In
    /// lists of at most <see cref="WitnessIdChunk"/> ids), then <see cref="EarlierInvoiceReadability.ShownAsync{TKey}"/>, which owns the
    /// combining rule (at least one reference, every one readable; none shown on a fault). A fault in any read here shows nothing.
    /// </summary>
    private async Task<HashSet<Guid>> DuplicatesShownAsync(
        List<VisibleRow> rows,
        IReadOnlyDictionary<Guid, DuplicateQuote> duplicates,
        IReadOnlyDictionary<Guid, CatalogRow> catalog,
        Dictionary<Guid, Guid>? invoiceOfLine,
        CancellationToken ct)
    {
        var shown = new HashSet<Guid>();
        var referencesOf = new Dictionary<Guid, IReadOnlyCollection<EarlierInvoiceReadability.Reference>>();
        var eventOf = new Dictionary<Guid, Guid>();
        foreach (var row in rows)
        {
            if (!duplicates.TryGetValue(row.Row.SignalId, out var quote))
            {
                continue;
            }

            // Every Duplicate gets an entry: withheld unless its references are all readable (EarlierInvoiceReadability.ShownAsync).
            referencesOf[row.Row.SignalId] = EarlierInvoiceReadability.ReferencesOf(quote.InvoiceIds, quote.SameInvoiceRepeat, currentInvoiceId: null);
            if (quote.InvoiceIds.Count == 0 && quote.SameInvoiceRepeat && row.Row.SubjectId is { } subject
                && SubjectTable(row.Row, catalog) == BillingEventTable)
            {
                eventOf[row.Row.SignalId] = subject;
            }
        }

        if (eventOf.Count > 0)
        {
            // Task 174: read once for every line subject in the response (ReadLineInvoicesAsync), not here; null is a fault, as before.
            var invoiceOfEvent = invoiceOfLine;
            if (invoiceOfEvent is null)
            {
                return shown;
            }

            // UAC review F4 / DEF-043 (#2294): the line's invoice counts only when it is filed under the Signal's FROZEN core record
            // (sprk_corerecordtype + sprk_corerecordid, refused to app-only generic writers). sprk_billingevent.sprk_invoice is not
            // refused as a column. Through the BFF no write detaches a line or moves an invoice (EB-D-231 rules 1 and 3), and a line may
            // only name an invoice of its own core record (rule 2); but a native edit by a user with Write, or a row filed before those
            // rules, can still re-point a line, so a line re-pointed to an invoice of another core record would otherwise be judged by
            // that invoice. No
            // invoice, an invoice the caller cannot read or with no single core record, a Signal with no core record, or a
            // mismatch: withheld.
            var lineInvoices = eventOf.Values.Where(invoiceOfEvent.ContainsKey).Select(e => invoiceOfEvent[e]).Distinct().ToList();
            if (lineInvoices.Count > 0)
            {
                var coreOfInvoice = await InvoiceCoreRecordAsync(lineInvoices, ct).ConfigureAwait(false);
                if (coreOfInvoice is null)
                {
                    return shown;
                }

                var rowOf = rows.DistinctBy(r => r.Row.SignalId).ToDictionary(r => r.Row.SignalId, r => r.Row);
                foreach (var (signalId, billingEvent) in eventOf)
                {
                    if (invoiceOfEvent.TryGetValue(billingEvent, out var invoice)
                        && coreOfInvoice.TryGetValue(invoice, out var core)
                        && rowOf[signalId] is { CoreTypeId: { } coreType, CoreId: { } coreId }
                        && catalog.TryGetValue(coreType, out var frozenType)
                        && string.Equals(frozenType.LogicalName, core.Table, StringComparison.OrdinalIgnoreCase)
                        && coreId == core.Id)
                    {
                        referencesOf[signalId] = EarlierInvoiceReadability.ReferencesOf([], sameInvoiceRepeat: true, invoice);
                    }
                }
            }
        }

        return (await _earlierInvoices.ShownAsync(_user, referencesOf, ct).ConfigureAwait(false)).ToHashSet();
    }

    /// <summary>The table of a line-level Duplicate's subject (a same-invoice repeat is always about a line).</summary>
    private const string BillingEventTable = "sprk_billingevent";

    /// <summary>
    /// UAC review F4 / DEF-043: each invoice's core record (table, id), from the invoice's typed core lookups
    /// (<see cref="InvoiceFamilyCoreRecordGuard.CoreRecordLookups"/>) as the CALLER's batched read returns them (In lists of at most
    /// <see cref="WitnessIdChunk"/> ids). An invoice the caller cannot read, or one with no core lookup or more than one (FR-05
    /// refuses both), is absent. Null on a fault (<see cref="EarlierInvoiceReadability.ReadAsCallerAsync"/>).
    /// </summary>
    private async Task<Dictionary<Guid, (string Table, Guid Id)>?> InvoiceCoreRecordAsync(IEnumerable<Guid> invoices, CancellationToken ct)
    {
        var lookups = InvoiceFamilyCoreRecordGuard.CoreRecordLookups[InvoiceCoreRecordTable];
        var select = string.Join(',', lookups.Select(l => $"_{l.Column}_value"));
        var found = new Dictionary<Guid, (string Table, Guid Id)>();
        foreach (var chunk in invoices.Distinct().Chunk(WitnessIdChunk))
        {
            var rows = await _earlierInvoices.ReadAsCallerAsync(
                _user,
                $"{EarlierInvoiceReadability.InvoiceEntitySet}?$select={EarlierInvoiceReadability.InvoiceKey},{select}"
                + $"&$filter={InFilter(EarlierInvoiceReadability.InvoiceKey, chunk)}",
                InvoiceCoreRecordTable,
                ct).ConfigureAwait(false);
            if (rows is null)
            {
                return null;
            }

            foreach (var row in rows)
            {
                if (EarlierInvoiceReadability.ReadGuid(row, EarlierInvoiceReadability.InvoiceKey) is not { } invoice || !chunk.Contains(invoice))
                {
                    continue;
                }

                var cores = lookups
                    .Select(l => (Table: l.CoreEntity, Id: EarlierInvoiceReadability.ReadGuid(row, $"_{l.Column}_value")))
                    .Where(c => c.Id is not null)
                    .ToList();
                if (cores.Count == 1)
                {
                    found[invoice] = (cores[0].Table, cores[0].Id!.Value);
                }
            }
        }

        return found;
    }

    /// <summary>The invoice table whose core lookups <see cref="InvoiceCoreRecordAsync"/> reads.</summary>
    private const string InvoiceCoreRecordTable = "sprk_invoice";

    /// <summary>One lookup column of the rows the CALLER's batched read returns (In lists of at most <see cref="WitnessIdChunk"/> ids):
    /// id → the lookup's value; a row without it is absent. Null on a fault (<see cref="EarlierInvoiceReadability.ReadAsCallerAsync"/>).</summary>
    private async Task<Dictionary<Guid, Guid>?> CallerLookupAsync(
        string entitySet, string key, string lookup, IEnumerable<Guid> ids, string table, CancellationToken ct,
        string check = EarlierInvoiceReadability.DuplicateCheck, string consequence = EarlierInvoiceReadability.DuplicateConsequence)
    {
        var found = new Dictionary<Guid, Guid>();
        foreach (var chunk in ids.Distinct().Chunk(WitnessIdChunk))
        {
            var rows = await _earlierInvoices.ReadAsCallerAsync(
                _user, $"{entitySet}?$select={key},{lookup}&$filter={InFilter(key, chunk)}", table, ct, check, consequence).ConfigureAwait(false);
            if (rows is null)
            {
                return null;
            }

            foreach (var row in rows)
            {
                if (EarlierInvoiceReadability.ReadGuid(row, key) is { } id && chunk.Contains(id)
                    && EarlierInvoiceReadability.ReadGuid(row, lookup) is { } value)
                {
                    found[id] = value;
                }
            }
        }

        return found;
    }

    /// <summary>ebilling's write-time withheld shape for a Duplicate's evidence, applied to the lines (9) returned: every
    /// <c>duplicateOf.*</c> line removed; every other line without <c>text</c> or <c>source</c> and marked <c>"withheld": true</c>.
    /// Null stays null; evidence that cannot be parsed is returned as null.</summary>
    private static string? WithheldDuplicateEvidence(string? evidence)
    {
        if (string.IsNullOrWhiteSpace(evidence))
        {
            return evidence;
        }

        if (ParseEvidence(evidence) is not { } lines)
        {
            return null;
        }

        for (var i = lines.Count - 1; i >= 0; i--)
        {
            var line = (JsonObject)lines[i]!;
            if (StringOf(line["ref"]) is { } reference && reference.StartsWith(DuplicateOfPrefix, StringComparison.OrdinalIgnoreCase))
            {
                lines.RemoveAt(i);
                continue;
            }

            line.Remove("text");
            line.Remove("source");
            line["withheld"] = true;
        }

        return lines.ToJsonString();
    }

    private static string? StringOf(JsonNode? node) => node is JsonValue value && value.TryGetValue<string>(out var text) ? text : null;

    /// <summary>The stored evidence as a JSON array of lines, or null when it is not one (never judged, never shown).</summary>
    /// <remarks>Property names are matched case-insensitively (a <c>Text</c> or <c>SOURCE</c> is detail too). A line whose names
    /// collide under that rule (<c>text</c> and <c>Text</c>) cannot be judged, so the Signal's whole evidence is withheld (null).</remarks>
    private static JsonArray? ParseEvidence(string json)
    {
        try
        {
            if (JsonNode.Parse(json, new JsonNodeOptions { PropertyNameCaseInsensitive = true }) is not JsonArray lines
                || !lines.All(l => l is JsonObject))
            {
                return null;
            }

            // JsonObject builds its property table lazily; build it now so a duplicate name fails here, for this Signal only.
            foreach (var line in lines.OfType<JsonObject>())
            {
                _ = line.Count;
            }

            return lines;
        }
        catch (Exception ex) when (ex is JsonException or ArgumentException)
        {
            return null;
        }
    }

    // ---------------------------------------------------------------------------------------------------------------
    // (9a) and (12) task 174 (D-207): the invoice a billing Work Item is decided on
    // ---------------------------------------------------------------------------------------------------------------

    /// <summary>
    /// Task 174 (D-207): the parent invoice (<c>sprk_billingevent.sprk_invoice</c>) of every invoice-LINE subject among
    /// <paramref name="rows"/>, in ONE batched read as the caller (<see cref="CallerLookupAsync"/>: In lists of at most
    /// <see cref="WitnessIdChunk"/> ids, so a response of more lines than that reads one more per chunk). A line the caller cannot read, or
    /// that has no invoice, is absent from the answer. No line subjects: an empty answer and no read. Null on a fault, logged ONCE by the
    /// read helper (the table, the error code and what it costs: no invoiceReview on any line and no line-level Duplicate detail), which the
    /// Duplicate rule treats as before (D-176) and <see cref="ApplyInvoiceReview"/> as "no invoiceReview on any line". Never fails the worklist.
    /// </summary>
    private async Task<Dictionary<Guid, Guid>?> ReadLineInvoicesAsync(
        IEnumerable<VisibleRow> rows, IReadOnlyDictionary<Guid, CatalogRow> catalog, CancellationToken ct)
    {
        var lines = rows
            .Where(r => r.Row.SubjectId is not null && SubjectTable(r.Row, catalog) == BillingEventTable)
            .Select(r => r.Row.SubjectId!.Value)
            .Distinct()
            .ToList();
        if (lines.Count == 0)
        {
            return [];
        }

        // ReadAsCallerAsync never throws (it logs a fault once, with this label) and answers null for any fault.
        return await CallerLookupAsync(
            BillingEventEntitySet, "sprk_billingeventid", EarlierInvoiceReadability.InvoiceColumn, lines, BillingEventTable, ct,
            check: "Worklist invoice-line read",
            consequence: "invoiceReview is omitted on invoice-line items and a line-level Duplicate's earlier-invoice detail is withheld (D-207, D-176, fail closed)")
            .ConfigureAwait(false);
    }

    /// <summary>
    /// Task 174 (D-207): gives each billing item (a Signal whose subject, by its catalog type, is an invoice or an invoice line) the
    /// invoice Invoice Review opens on. An invoice subject names itself. A line subject's parent invoice comes from
    /// <paramref name="invoiceOfLine"/> (<see cref="ReadLineInvoicesAsync"/>). A line with no known parent (not returned, no invoice) is left
    /// without the member and named once, by id, at Warning (the caller cannot read the line, or the line has no invoice); when the read faulted (<paramref name="invoiceOfLine"/> is null) every line is
    /// left without it. The member is never emitted without an invoice id.
    /// </summary>
    private List<VisibleRow> ApplyInvoiceReview(
        List<VisibleRow> rows, IReadOnlyDictionary<Guid, CatalogRow> catalog, Dictionary<Guid, Guid>? invoiceOfLine)
    {
        var result = new List<VisibleRow>(rows.Count);
        var orphans = new HashSet<Guid>();
        foreach (var row in rows)
        {
            WorklistInvoiceReview? review = null;
            if (row.Row.SubjectId is { } subject)
            {
                var table = SubjectTable(row.Row, catalog);
                if (table == InvoiceCoreRecordTable)
                {
                    review = new WorklistInvoiceReview(subject, LineId: null);
                }
                else if (table == BillingEventTable && invoiceOfLine is not null)
                {
                    if (invoiceOfLine.TryGetValue(subject, out var invoice))
                    {
                        review = new WorklistInvoiceReview(invoice, subject);
                    }
                    else
                    {
                        orphans.Add(subject);
                    }
                }
            }

            result.Add(review is null ? row : row with { InvoiceReview = review });
        }

        if (orphans.Count > 0)
        {
            _logger.LogWarning("Signal read: {Count} invoice line item(s) have no invoiceReview (D-207): the caller cannot read the line, or the line has no invoice: {LineIds}.",
                orphans.Count, string.Join(',', orphans.Select(l => l.ToString("D"))));
        }

        return result;
    }

    /// <summary>
    /// spaarke-intake-pipeline-r1 task 025: the claim state of each open Decide-lane item whose core table has an
    /// <see cref="IWorkItemClaimHandler"/>, from the handler's <see cref="IWorkItemClaimHandler.DescribeAsync"/> (THE one fact the decision
    /// plan's prerequisite also comes from), one call per handler for all of its items, AS THE CALLER, through <paramref name="gate"/>.
    /// A handler that answers null (a fault) or throws leaves its items without the member, logged once with the table and the count;
    /// it never fails the worklist. An item the handler does not describe (no claim needed) is left without it too.
    /// </summary>
    private async Task<List<VisibleRow>> ApplyClaimsAsync(
        List<VisibleRow> rows, IReadOnlyDictionary<Guid, CatalogRow> catalog, DataverseConcurrencyGate gate, CancellationToken ct)
    {
        var groups = rows
            .Where(r => r.Row.CoreId is not null && r.Row.CoreTypeId is { } typeId && catalog.ContainsKey(typeId))
            .Select(r => (Row: r, Handler: WorkItemClaims.HandlerFor(_claimHandlers, r.Row.Lane, catalog[r.Row.CoreTypeId!.Value].LogicalName)))
            .Where(x => x.Handler is not null)
            .GroupBy(x => x.Handler!)
            .Select(g => (Handler: g.Key, Ids: (IReadOnlyCollection<Guid>)g.Select(x => x.Row.Row.CoreId!.Value).Distinct().ToArray()))
            .ToList();
        if (groups.Count == 0)
        {
            return rows;
        }

        var reads = groups
            .Select(g => (g.Handler, g.Ids, Read: gate.RunAsync(c => g.Handler.DescribeAsync(_user, g.Ids, c), ct)))
            .ToList();
        await SettledAsync(reads.Select(r => (Task)r.Read)).ConfigureAwait(false);

        var claims = new Dictionary<(string Table, Guid CoreId), WorklistClaim>();
        foreach (var (handler, ids, read) in reads)
        {
            IReadOnlyDictionary<Guid, WorklistClaim>? described = null;
            if (read.IsCompletedSuccessfully)
            {
                described = read.Result;
            }
            else if (read.IsCanceled && ct.IsCancellationRequested)
            {
                ct.ThrowIfCancellationRequested();
            }

            if (described is null)
            {
                _logger.LogWarning("Signal read: the claim state of {Count} {Table} item(s) could not be read; claim is omitted on them (fail closed).",
                    ids.Count, handler.CoreTable);
                continue;
            }

            foreach (var (coreId, claim) in described)
            {
                claims[(handler.CoreTable, coreId)] = claim;
            }
        }

        if (claims.Count == 0)
        {
            return rows;
        }

        var result = new List<VisibleRow>(rows.Count);
        foreach (var row in rows)
        {
            WorklistClaim? claim = null;
            if (row.Row.CoreId is { } coreId && row.Row.CoreTypeId is { } typeId && catalog.TryGetValue(typeId, out var type)
                && WorkItemClaims.HandlerFor(_claimHandlers, row.Row.Lane, type.LogicalName) is { } handler)
            {
                claims.TryGetValue((handler.CoreTable, coreId), out claim);
            }

            // An unknown claimability (a faulted team read or rights probe) is no answer: the row carries no claim member (the existing
            // claim-read-fault rule), so it stays in the Decide lane. The plan route reads the same fact itself and keeps its claim gate.
            result.Add(claim is null || claim.ClaimabilityUnknown ? row : row with { Claim = claim });
        }

        return result;
    }

    /// <summary>
    /// Step (13b), owner 2026-12-11: whether an item's claim says the caller cannot act on it now: someone else holds it, or nobody does and
    /// the caller could not claim it. Null (no handler, no claim needed, or the claim read faulted) and an unknown claimability (a faulted team read or rights probe) are never waiting: such an item stays
    /// listed, so a fault shows the item rather than hiding it.
    /// </summary>
    internal static bool IsWaitingOnOthers(WorklistClaim? claim) =>
        claim is { ClaimabilityUnknown: false } c
        && (string.Equals(c.State, WorkItemClaimStates.Other, StringComparison.Ordinal)
            || (string.Equals(c.State, WorkItemClaimStates.Unclaimed, StringComparison.Ordinal) && !c.CanClaim));

    // ---------------------------------------------------------------------------------------------------------------
    // shaping and D-42 order
    // ---------------------------------------------------------------------------------------------------------------

    /// <param name="SubjectTable">Do lane: the table whose caller-scoped "mine" read returned the subject; null on a Decide row.</param>
    /// <param name="InvoiceReview">Task 174: the invoice a billing item is decided on; null otherwise.</param>
    /// <param name="Decision">Task 226: the Decided set's record this row lists (one row per record per Signal); null in every other set,
    /// whose record comes from the Signal's own lookup (step 10).</param>
    private sealed record VisibleRow(
        SignalRow Row, bool HighPriority, Guid? AssigneeContact, string? SubjectTable, WorklistInvoiceReview? InvoiceReview = null,
        WorklistDecisionRecord? Decision = null, WorklistClaim? Claim = null);

    /// <summary>One group as it is built: its items and (Decided set only, task 226) its records with no Signal.</summary>
    private sealed class GroupBuilder(WorklistCoreRecord? core, List<WorklistItemRow> items)
    {
        public WorklistCoreRecord? Core { get; } = core;

        public List<WorklistItemRow> Items { get; } = items;

        public List<WorklistDecisionRecord>? Records { get; set; }
    }

    private static IReadOnlyList<WorklistLaneGroups> Shape(
        WorklistSet set,
        IReadOnlyList<VisibleRow> rows,
        IReadOnlyDictionary<(Guid TypeId, Guid CoreId), (string? Name, string? Number)> cores,
        IReadOnlyDictionary<Guid, CatalogRow> catalog,
        IReadOnlyDictionary<Guid, WorklistDecisionRecord> decisions,
        IReadOnlyList<ListedRecord>? records = null)
    {
        var lanes = new List<WorklistLaneGroups>();
        foreach (var lane in new[] { DecisionLane.Decide, DecisionLane.Do })
        {
            var groups = rows.Where(r => r.Row.Lane == lane)
                .GroupBy(r => r.Row.HasNoCore ? (Guid.Empty, Guid.Empty) : (r.Row.CoreTypeId!.Value, r.Row.CoreId!.Value))
                .Select(g =>
                {
                    WorklistCoreRecord? core = null;
                    if (g.Key != (Guid.Empty, Guid.Empty))
                    {
                        var type = catalog[g.Key.Item1];
                        var (name, number) = cores[g.Key];
                        core = new WorklistCoreRecord(type.LogicalName, g.Key.Item2, type.Label, name, number);
                    }

                    return (Core: core, Rows: g.ToList());
                })
                .ToList();

            if (set == WorklistSet.Lanes)
            {
                // D-42: severity, then the subject's sprk_highpriority, then oldest, then record number; a core record's items stay
                // together at its best-ranked item. Deterministic: ties end on the record and Signal ids. No model input.
                foreach (var group in groups)
                {
                    group.Rows.Sort(CompareItems);
                }

                groups.Sort((a, b) =>
                {
                    var byBest = CompareRankKeys(a.Rows[0], b.Rows[0]);
                    if (byBest != 0) return byBest;
                    var byNumber = CompareNullableOrdinal(a.Core?.Number, b.Core?.Number);
                    if (byNumber != 0) return byNumber;
                    var byType = string.CompareOrdinal(a.Core?.RecordType ?? "~", b.Core?.RecordType ?? "~");
                    if (byType != 0) return byType;
                    var byCore = (a.Core?.RecordId ?? Guid.Empty).CompareTo(b.Core?.RecordId ?? Guid.Empty);
                    return byCore != 0 ? byCore : a.Rows[0].Row.SignalId.CompareTo(b.Rows[0].Row.SignalId);
                });
            }

            // Secondary sets keep the configuration's order (membership and order come from the row, FR-24), grouped by first
            // appearance; the closed and suppressed queries already order by the core pair first.

            if (lane == DecisionLane.Do)
            {
                // HANDOFF 1.2 (task 154, #1959 item 3): in every set, the Do lane's "Not filed" group (D-35) comes last; every other
                // group keeps its order above. Stable, so nothing else moves. The Decide lane has no Not filed group of ITEMS (no-core
                // rows are Do-only); in the Decided set it can have one of records (task 226: a gate record with no core record, below).
                groups = [.. groups.Where(g => g.Core is not null), .. groups.Where(g => g.Core is null)];
            }

            var built = groups.Select(g => new GroupBuilder(g.Core, [.. g.Rows.Select(r => ToItem(r, decisions))])).ToList();
            if (lane == DecisionLane.Decide && records is { Count: > 0 })
            {
                // Task 226 (D-231): the Decided set's records with no Signal join their core record's Decide group (a new group after the
                // others when it has no item), in the records' order; those with no core record (gate records only) form a Not filed
                // group, last. Task 235 (D-234, D-236): Record Procedure, invoice-level billing and assign-firm records join their core's
                // group the same way.
                foreach (var listed in records)
                {
                    var group = built.FirstOrDefault(b => SameCore(b.Core, listed.Core));
                    if (group is null)
                    {
                        group = new GroupBuilder(listed.Core, []);
                        built.Add(group);
                    }

                    (group.Records ??= []).Add(listed.Record);
                }

                built = [.. built.Where(b => b.Core is not null), .. built.Where(b => b.Core is null)];
            }

            lanes.Add(new WorklistLaneGroups(LaneName(lane), built
                .Select(b => new WorklistGroup(b.Core, b.Core is null, b.Items, b.Records))
                .ToList()));
        }

        return lanes;
    }

    private static bool SameCore(WorklistCoreRecord? a, WorklistCoreRecord? b) =>
        a is null
            ? b is null
            : b is not null && a.RecordId == b.RecordId && string.Equals(a.RecordType, b.RecordType, StringComparison.OrdinalIgnoreCase);

    private static int CompareItems(VisibleRow a, VisibleRow b)
    {
        var byRank = CompareRankKeys(a, b);
        return byRank != 0 ? byRank : a.Row.SignalId.CompareTo(b.Row.SignalId);
    }

    private static RankKey RankOf(VisibleRow v) => new(SeverityRank(v.Row.Severity), v.HighPriority, v.Row.FirstDetected);

    private static int CompareRankKeys(VisibleRow a, VisibleRow b) => CompareRankKeys(RankOf(a), RankOf(b));

    /// <summary>D-42's item keys: severity (Critical first, unknown last), flagged first, oldest first (undated last).</summary>
    internal static int CompareRankKeys(RankKey a, RankKey b)
    {
        var bySeverity = a.SeverityRank.CompareTo(b.SeverityRank);
        if (bySeverity != 0) return bySeverity;
        var byFlag = (a.HighPriority ? 0 : 1).CompareTo(b.HighPriority ? 0 : 1);
        if (byFlag != 0) return byFlag;
        return (a.FirstDetected ?? DateTimeOffset.MaxValue).CompareTo(b.FirstDetected ?? DateTimeOffset.MaxValue);
    }


    internal static int SeverityRank(int? severity) => severity switch
    {
        SeverityCritical => 0,
        SeverityWarning => 1,
        SeverityInfo => 2,
        _ => 3,
    };

    private static int CompareNullableOrdinal(string? a, string? b) =>
        a is null ? (b is null ? 0 : 1) : b is null ? -1 : string.CompareOrdinal(a, b);

    private static WorklistItemRow ToItem(VisibleRow visible, IReadOnlyDictionary<Guid, WorklistDecisionRecord> decisions)
    {
        var row = visible.Row;
        var workType = row.WorkType is { } w && WorkTypeKeys.TryGetValue(w, out var key) ? key : null;

        // Task 154 (#1958): the subject reference only where the caller's own "mine" read returned the subject (Do lane).
        var subjectTable = row.Lane == DecisionLane.Do ? visible.SubjectTable : null;
        return new WorklistItemRow(
            row.SignalId,
            LaneName(row.Lane!.Value),
            row.Status is { } s && StatusLabels.TryGetValue(s, out var label) ? label : null,
            row.Title,
            row.SubjectName,
            row.RuleShortName,
            workType,
            workType == LateWorkType ? "late" : "overdue",
            row.FirstDetected,
            row.DueDate,
            row.EvidenceRefs,
            row.PolicyVersionId,
            row.ResolvedOn,
            row.ResolutionType,
            row.SuppressedUntil,
            row.Sentence,
            subjectTable,
            subjectTable is null ? null : row.SubjectId,
            visible.Decision ?? decisions.GetValueOrDefault(row.SignalId),
            visible.InvoiceReview,
            visible.Claim);
    }

    // ---------------------------------------------------------------------------------------------------------------
    // helpers
    // ---------------------------------------------------------------------------------------------------------------

    private sealed record AccessRows(IReadOnlyList<JsonElement> Rows, SignalReadResult? Outcome);

    /// <summary>
    /// A batched caller read: success = the rows the caller may read; 403 (no Read on the table at all) = none; an unresolved
    /// caller = the single 403; anything else is a fault (503), never "none".
    /// </summary>
    private AccessRows ReadAccessRows(DataverseUserResponse response, string what)
    {
        if (response.IsSuccess)
        {
            return response.Body is { } body && body.TryGetProperty("value", out var value) && value.ValueKind == JsonValueKind.Array
                ? new AccessRows(value.EnumerateArray().Select(e => e.Clone()).ToList(), null)
                : new AccessRows([], SignalReadResult.Unavailable($"{what} read unparseable"));
        }

        if (IsCallerUnresolved(response.ErrorCode))
        {
            return new AccessRows([], SignalReadResult.CallerUnresolved);
        }

        if (response.ErrorCode == DataverseUserClientErrorCodes.AccessDenied)
        {
            _logger.LogDebug("Signal read: the caller has no read on the {What} table; those rows are dropped.", what);
            return new AccessRows([], null);
        }

        _logger.LogWarning("Signal read: the {What} read failed ({ErrorCode}); unavailable.", what, response.ErrorCode);
        return new AccessRows([], SignalReadResult.Unavailable($"{what} read failed"));
    }

    private static bool IsCallerUnresolved(string? code) =>
        code is DataverseUserClientErrorCodes.UserContextRequired
            or DataverseUserClientErrorCodes.OboExchangeFailed
            or DataverseUserClientErrorCodes.OboNotConfigured;

    /// <summary><c>Microsoft.Dynamics.CRM.In(PropertyName='pk',PropertyValues=['…',…])</c> — one batched read for many ids.</summary>
    internal static string InFilter(string primaryKey, IEnumerable<Guid> ids)
    {
        var values = string.Join(',', ids.Select(id => $"'{id:D}'"));
        return $"Microsoft.Dynamics.CRM.In(PropertyName='{primaryKey}',PropertyValues=[{values}])";
    }

    private static string? ReadDisplay(JsonElement row, string column)
    {
        if (row.TryGetProperty(column, out var v))
        {
            return v.ValueKind switch
            {
                JsonValueKind.String => v.GetString(),
                JsonValueKind.Number => v.GetRawText(),
                _ => null,
            };
        }

        // A lookup display field comes back as its formatted value only when annotations are asked for; not here.
        return null;
    }

    private static bool IsLogicalName(string value) =>
        value.Length > 0 && char.IsAsciiLetterLower(value[0]) && value.All(c => char.IsAsciiLetterLower(c) || char.IsAsciiDigit(c) || c == '_');

    private static string? ReadString(JsonElement row, string name) =>
        row.ValueKind == JsonValueKind.Object && row.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;

    private static bool TryReadGuid(JsonElement? row, string name, out Guid id)
    {
        id = Guid.Empty;
        return row is { ValueKind: JsonValueKind.Object } r
            && r.TryGetProperty(name, out var value)
            && value.ValueKind == JsonValueKind.String
            && Guid.TryParse(value.GetString(), out id)
            && id != Guid.Empty;
    }

    /// <summary>One Signal row as the worklist FetchXML returns it through the Web API.</summary>
    internal sealed record SignalRow(
        Guid SignalId,
        DecisionLane? Lane,
        int? Status,
        string? Title,
        DateTimeOffset? FirstDetected,
        string? DueDate,
        Guid? SubjectTypeId,
        Guid? SubjectId,
        string? SubjectName,
        Guid? CoreTypeId,
        Guid? CoreId,
        bool HasNoCore,
        Guid? PolicyVersionId,
        Guid? PolicyId,
        string? EvidenceRefs,
        string? RuleShortName,
        int? WorkType,
        int? Severity,
        DateTimeOffset? ResolvedOn,
        int? ResolutionType,
        DateTimeOffset? SuppressedUntil,
        string? Sentence,
        Guid? DecisionRecordId)
    {
        internal static bool TryParse(JsonElement raw, out SignalRow row)
        {
            row = null!;
            if (!TryReadGuid(raw, "sprk_signalid", out var id))
            {
                return false;
            }

            var hasType = TryReadGuid(raw, "_sprk_corerecordtype_value", out var coreType);
            var coreText = ReadString(raw, "sprk_corerecordid");
            var hasCoreId = Guid.TryParse(coreText, out var coreId) && coreId != Guid.Empty;
            var noCore = !hasType && string.IsNullOrWhiteSpace(coreText);

            row = new SignalRow(
                id,
                Int(raw, "sprk_lane") is { } lane && Enum.IsDefined(typeof(DecisionLane), lane) ? (DecisionLane)lane : null,
                Int(raw, "sprk_signalstatus"),
                ReadString(raw, "sprk_name"),
                Instant(raw, "sprk_firstdetected"),
                ReadString(raw, "sprk_duedate"),
                TryReadGuid(raw, "_sprk_regardingrecordtype_value", out var subjectType) ? subjectType : null,
                Guid.TryParse(ReadString(raw, "sprk_regardingrecordid"), out var subjectId) && subjectId != Guid.Empty ? subjectId : null,
                ReadString(raw, "sprk_regardingrecordname"),
                // A half pair (type without id, or id without type) is malformed: neither "no core" nor a core to check, so the
                // row is dropped by both paths (never treated as owner-only, as in SignalCoreRecordAccess).
                hasType && hasCoreId ? coreType : null,
                hasType && hasCoreId ? coreId : null,
                noCore,
                TryReadGuid(raw, "_sprk_policyversion_value", out var version) ? version : null,
                TryReadGuid(raw, "_sprk_policy_value", out var policyId) ? policyId : null,
                ReadString(raw, "sprk_evidencerefs"),
                AsString(Aliased(raw, "sprk_shortname")),
                Int(Aliased(raw, "sprk_worktype")),
                Int(Aliased(raw, "sprk_severity")),
                Instant(raw, "sprk_resolvedon"),
                Int(raw, "sprk_resolutiontype"),
                Instant(raw, "sprk_suppresseduntil"),
                // Task 154: as stored; an empty or blank sentence is null (selected by the worklist configuration's queries).
                ReadString(raw, "sprk_sentence") is { } sentence && !string.IsNullOrWhiteSpace(sentence) ? sentence : null,
                // Task 045: the Decision Record that closed it (closed and decided sets select the column).
                TryReadGuid(raw, "_sprk_decisionrecord_value", out var decisionRecord) ? decisionRecord : null);
            return true;
        }

        /// <summary>The <c>policy</c> link-entity column, present only under the pre-D-185 configuration: the Web API names it
        /// <c>policy.{column}</c> (verified live on spaarkedev1, 2026-10-14); the OData-escaped <c>policy_x002e_{column}</c> is accepted
        /// too. Since D-185 the BFF reads these columns itself (<c>ReadPolicyColumnsAsync</c>) and the configuration has no link.</summary>
        private static JsonElement? Aliased(JsonElement raw, string column) =>
            raw.TryGetProperty($"policy.{column}", out var v) || raw.TryGetProperty($"policy_x002e_{column}", out v) ? v : null;

        private static string? AsString(JsonElement? value) => value is { ValueKind: JsonValueKind.String } v ? v.GetString() : null;

        private static int? Int(JsonElement raw, string name) => raw.TryGetProperty(name, out var v) ? Int(v) : null;

        private static int? Int(JsonElement? value) =>
            value is { ValueKind: JsonValueKind.Number } v && v.TryGetInt32(out var i) ? i : null;

        private static DateTimeOffset? Instant(JsonElement raw, string name) =>
            ReadString(raw, name) is { } text
            && DateTimeOffset.TryParse(text, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out var at)
                ? at
                : null;
    }
}
