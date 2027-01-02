using System.Globalization;
using System.Security.Cryptography;
using System.ServiceModel;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Logging;
using Microsoft.Xrm.Sdk;

namespace Spaarke.Dataverse.Onboarding;

/// <summary>What became of one status transition (<see cref="ImportBatchStore.TransitionAsync(Guid, ImportBatchStatus, string?, IReadOnlyDictionary{string, object}?, CancellationToken)"/>).</summary>
public enum ImportBatchTransitionOutcome
{
    /// <summary>The status and its fields were written.</summary>
    Applied,

    /// <summary>The batch already is in the target status with the same inputs (a repeated, completed transition); nothing was written.</summary>
    NoOp,

    /// <summary>The batch does not exist.</summary>
    NotFound,

    /// <summary>The state machine refuses the move, or the stored status names no known status; nothing was written.</summary>
    WrongState,

    /// <summary>The row changed between the read and the write (a lost race); nothing was written.</summary>
    Changed,

    /// <summary>The acting person may not make this write (task 048: a Draft batch's policy request is its creator's); nothing was written.</summary>
    PersonNotPermitted,
}

/// <summary>The result of one transition. <see cref="Code"/> is the stable error code (ADR-019) when it did not succeed.</summary>
/// <param name="Outcome">What became of it.</param>
/// <param name="From">The status the batch was read in; null when it does not exist or its stored status is unknown.</param>
/// <param name="To">The status asked for.</param>
public sealed record ImportBatchTransitionResult(ImportBatchTransitionOutcome Outcome, ImportBatchStatus? From, ImportBatchStatus To)
{
    /// <summary>True for <see cref="ImportBatchTransitionOutcome.Applied"/> and <see cref="ImportBatchTransitionOutcome.NoOp"/>.</summary>
    public bool Succeeded => Outcome is ImportBatchTransitionOutcome.Applied or ImportBatchTransitionOutcome.NoOp;

    /// <summary>The stable error code of a failed outcome; null on success.</summary>
    public string? Code => Outcome switch
    {
        ImportBatchTransitionOutcome.NotFound => ImportBatchStore.NotFoundCode,
        ImportBatchTransitionOutcome.WrongState => ImportBatchStateMachine.WrongStateCode,
        ImportBatchTransitionOutcome.Changed => ImportBatchStore.ChangedCode,
        _ => null,
    };

    /// <summary>The <c>sprk_statuschangedon</c> this move wrote, UTC, in the whole seconds the row keeps: set by an applied
    /// <see cref="ImportBatchStore.StageForRunAsync"/> or <see cref="ImportBatchStore.StageForStartAsync"/> only. A later read of the batch that gives another value saw another move.</summary>
    public DateTime? StatusChangedOn { get; init; }
}

/// <summary>A batch and the identity that loads it, from one read
/// (<see cref="ImportBatchStore.ReadWithLoaderAsync(Guid, IReadOnlyCollection{string}, CancellationToken)"/>).</summary>
/// <param name="Batch">The batch.</param>
/// <param name="LoaderId">The <c>systemuser</c> that claimed the batch; null when the column came back empty, or when the value is not
/// readable. Empty is "nobody claimed it" only for a caller that has proven its read of the secured column.</param>
/// <param name="LoaderIsReadable">False when the column holds something other than a reference to a <c>systemuser</c>. True for an empty
/// column, which this read cannot tell from a hidden one.</param>
public sealed record ImportBatchLoaderRead(ImportBatchSnapshot Batch, Guid? LoaderId, bool LoaderIsReadable);

/// <summary>
/// A batch row as the store read it, with the row version a later conditional write is conditioned on.
/// </summary>
/// <remarks>
/// Only <see cref="ImportBatchStore.ReadAsync"/> builds one: the constructor and every setter are internal, so a caller outside this
/// assembly cannot build a snapshot or change one it was given (<c>snapshot with { Status = ... }</c> does not compile there). The
/// store's state check, run on the snapshot, is therefore always a check of what was read at the row version the write is conditioned on.
/// </remarks>
public sealed record ImportBatchSnapshot
{
    internal ImportBatchSnapshot()
    {
    }

    /// <summary><c>sprk_importbatchid</c>.</summary>
    public Guid Id { get; internal init; }

    /// <summary>The stored status; null when the column is empty or holds a value outside the choice (the store then refuses every move).</summary>
    public ImportBatchStatus? Status { get; internal init; }

    /// <summary><c>sprk_statuschangedon</c>, UTC.</summary>
    public DateTime? StatusChangedOn { get; internal init; }

    /// <summary><c>sprk_failurecode</c>.</summary>
    public string? FailureCode { get; internal init; }

    /// <summary><c>sprk_mappingversion</c>; null means "not set", never 0.</summary>
    public int? MappingVersion { get; internal init; }

    /// <summary><c>sprk_reporthash</c>.</summary>
    public string? ReportHash { get; internal init; }

    /// <summary><c>sprk_approvedmappingversion</c>; null means "not set", never 0.</summary>
    public int? ApprovedMappingVersion { get; internal init; }

    /// <summary><c>sprk_approvedreporthash</c>.</summary>
    public string? ApprovedReportHash { get; internal init; }

    /// <summary><c>sprk_approval</c>: the approval's Decision Record, when set.</summary>
    public Guid? ApprovalId { get; internal init; }

    /// <summary><c>sprk_triggerpolicy</c>: the canonical expanded trigger policy the job wrote at validate (D-ON-23).</summary>
    public string? TriggerPolicy { get; internal init; }

    /// <summary><c>sprk_triggerpolicyhash</c>: the hash of the policy the approval covered; set at approval, cleared when a stage starts.</summary>
    public string? TriggerPolicyHash { get; internal init; }

    /// <summary><c>sprk_baselinepasscompletedon</c>, UTC: when the baseline pass finished; null until it has.</summary>
    public DateTime? BaselinePassCompletedOn { get; internal init; }

    /// <summary><c>sprk_baselinedcount</c> (N): rows the baseline pass baselined; null means "not set", never 0.</summary>
    public int? BaselinedCount { get; internal init; }

    /// <summary><c>sprk_willraisecount</c> (M): rows that will raise after release; null means "not set", never 0.</summary>
    public int? WillRaiseCount { get; internal init; }

    /// <summary><c>sprk_stagedby</c>: the person of the last move into Staged.</summary>
    public Guid? StagedById { get; internal init; }

    /// <summary><c>sprk_releasedby</c>: the person who released the batch.</summary>
    public Guid? ReleasedById { get; internal init; }

    /// <summary><c>sprk_rolledbackby</c>: the person who rolled the batch back.</summary>
    public Guid? RolledBackById { get; internal init; }

    /// <summary>The row version (<c>versionnumber</c>) the read saw; null when the read returned none.</summary>
    public string? RowVersion { get; internal init; }

    /// <summary>The extra columns the caller asked <see cref="ImportBatchStore.ReadAsync"/> for, by logical name, as stored (lookups as ids,
    /// choices as option values). A fallback team column that names no record of its own table is the empty id, never null.</summary>
    public IReadOnlyDictionary<string, object?> Extra { get; internal init; } = new Dictionary<string, object?>();

    /// <summary><c>sprk_fallbackteam</c>: the chosen fallback team; null when the column came back empty or was not read
    /// (<see cref="FallbackTeamsWereRead"/>); the empty id when it holds anything but a reference to a <c>team</c>.</summary>
    public Guid? FallbackTeamId => ExtraId(ImportBatchStore.FallbackTeamColumn);

    /// <summary><c>sprk_fallbackteamby</c>: who chose or cleared the team, read as <see cref="FallbackTeamId"/> is, of the <c>systemuser</c> table.</summary>
    public Guid? FallbackTeamById => ExtraId(ImportBatchStore.FallbackTeamByColumn);

    /// <summary><c>sprk_approvedfallbackteam</c>: the team as approved, read as <see cref="FallbackTeamId"/> is.</summary>
    public Guid? ApprovedFallbackTeamId => ExtraId(ImportBatchStore.ApprovedFallbackTeamColumn);

    /// <summary>Whether the read asked for the chosen and the approved team. A read asks for them only when its caller needs them.</summary>
    public bool FallbackTeamsWereRead =>
        Extra.ContainsKey(ImportBatchStore.FallbackTeamColumn) && Extra.ContainsKey(ImportBatchStore.ApprovedFallbackTeamColumn);

    /// <summary>
    /// True when the batch's approval is linked and its approved mapping version, report hash, trigger policy and fallback team still equal
    /// its own (<see cref="ImportBatchStateMachine.ApprovedFieldsMatch"/>). False when the two teams were not read.
    /// </summary>
    public bool ApprovedFieldsMatch =>
        FallbackTeamsWereRead
        && ImportBatchStateMachine.ApprovedFieldsMatch(
            MappingVersion, ApprovedMappingVersion, ReportHash, ApprovedReportHash, TriggerPolicy, TriggerPolicyHash, ApprovalId,
            FallbackTeamId, ApprovedFallbackTeamId);

    /// <summary>
    /// True when one of the approval columns (<see cref="ImportBatchStore.ApprovalColumns"/>) came back with a value. False says "no
    /// approval" only to a caller that asked for <see cref="ImportBatchStore.ApprovedFallbackTeamColumn"/> and has proven its read of those
    /// columns: a hidden column comes back empty.
    /// </summary>
    public bool HoldsAnApprovalValue =>
        ApprovalId is not null || ApprovedMappingVersion is not null || ApprovedReportHash is not null || TriggerPolicyHash is not null
        || ApprovedFallbackTeamId is not null;

    private Guid? ExtraId(string column) => Extra.TryGetValue(column, out var value) ? value as Guid? : null;
}

/// <summary>
/// The one writer of an onboarding batch's status (spec FR-02, ADR-017). Every transition is one conditional update on the row
/// version (<c>ConcurrencyBehavior.IfRowVersionMatches</c>) that sets the status and <c>sprk_statuschangedon</c> together, so two
/// writers cannot both move the same batch, and a lost race is reported, never overwritten.
/// </summary>
/// <remarks>
/// <para><b>Rules.</b> The move must be allowed by <see cref="ImportBatchStateMachine"/>. A repeated, completed transition whose
/// inputs (the <c>fields</c>, or the failure code of a move to Failed) equal what is stored, an empty set included, is a no-op success
/// (<see cref="ImportBatchTransitionOutcome.NoOp"/>, ADR-017: Approved to Approved with the same approved hash and version; a bare
/// retry of Loading to Loaded). A repeat of a CLAIM (<see cref="ImportBatchStateMachine.IsClaim"/>: Loading) is never a no-op,
/// whatever its inputs: it is refused, so two runners can never both claim the load. A self-move the machine allows (Staged to
/// Staged, Validated to Validated) is a real move and is written. A row that changed since it was read gives
/// <see cref="ImportBatchTransitionOutcome.Changed"/> (<see cref="ChangedCode"/>); the store never retries a lost race, because the
/// caller's decision was made on the version it read.</para>
/// <para><b>Failure code.</b> A move to Failed requires a stable code (<c>sprk_failurecode</c>: a code, never a message). Leaving
/// Failed clears it. <b>Voiding.</b> A stage start (<see cref="StageForStartAsync"/>) clears what the last validation wrote and every
/// approval column in the same write as the status; the Decision Record itself is append-only and untouched.</para>
/// <para><b>Release (D-ON-23).</b> Baselining to Released needs the baseline pass to have completed and the caller to supply, in
/// <c>fields</c>, the counts it confirmed (<see cref="BaselinedCountColumn"/> N and <see cref="WillRaiseCountColumn"/> M); both must
/// equal the stored counts, else the move is refused as a wrong state and nothing is written. Verified to Baselining (a new pass,
/// also after a failed load re-ran) clears the pass time and both counts in the same write, so a release can never confirm against
/// an earlier pass.</para>
/// <para><b>Writer split (task 011, D-ON-23).</b> The status and its time are the only columns this store writes by itself. The caller adds
/// the columns its own role writes through <c>fields</c>, each only on the move whose ALLOW-list names it (<see cref="AllowedColumnsFor"/>,
/// compared case-insensitively): the mapping version, the report hash and the stored trigger policy only on a move into Validated (the
/// job at validate); the approved mapping version, the approved report hash, the approval link, the approved policy hash and the approved
/// fallback team only on Validated to Approved and its repeat (the BFF at approve); the confirmed counts only on a release. Every other column — the status,
/// its time, the failure code, <c>ownerid</c>, the policy request (written by its own route, task 048), the chosen fallback team
/// (<see cref="SetFallbackTeamAsync"/>), what a baseline pass counted (<see cref="RecordBaselinePassAsync"/>) and every person column — is
/// refused before any I/O. A column supplied on a move it does not belong to throws, and nothing is written. No content: only ids,
/// codes, hashes and counts reach a column (ADR-015).</para>
/// <para><b>Approval (uac-r2 gate review).</b> Validated to Approved is written only when the row as written carries the approval link and
/// an approved mapping version, report hash, policy hash and fallback team equal to the batch's own (the move always states the approved
/// team, an explicit null included); Approved to Loading only while that still holds
/// on the stored row (<see cref="ImportBatchStateMachine.ApprovedFieldsMatch"/>). For each of those moves (and Failed to Loading) the
/// linked Decision Record is also read: it must exist, be regarding THIS batch (<c>sprk_regardingimportbatch</c>) and record an approval
/// (<see cref="ApprovalActionCode"/>, outcome Authorized), so an approval recorded for another batch, or any other decision about this
/// batch (a rejection), never approves or loads it.</para>
/// <para><b>Persons.</b> <c>sprk_stagedby</c>, <c>sprk_releasedby</c> and <c>sprk_rolledbackby</c> are written only from the typed acting
/// person of the move that owns them (the <c>actingPersonId</c> overloads and <see cref="StageForStartAsync"/>, the id the BFF resolved from
/// the authenticated caller); never from <c>fields</c>. A move into Released or Rolled back REQUIRES the acting person: without one it is
/// refused before any I/O, and every such move that writes also writes the person. A repeat of a
/// completed Released or Rolled back move is a no-op only for the person already recorded; another person's repeat is a wrong state and
/// writes nothing, so the recorded person is never replaced by a retry. <c>sprk_createdbyperson</c> is not written by any status move.</para>
/// <para><b>Into Staged.</b> Two methods, and <c>TransitionAsync</c> refuses that target. <see cref="StageForStartAsync"/> is the BFF's: it writes
/// the person and clears the validation and the approval. <see cref="StageForRunAsync"/> is the job's: it takes no person and writes none; the
/// person already stands on the row, and must be the one the adopted run records.</para>
/// </remarks>
public class ImportBatchStore
{
    /// <summary>The stable code of a batch that does not exist (ADR-019).</summary>
    public const string NotFoundCode = "ONBOARDING_BATCH_NOT_FOUND";

    /// <summary>The stable code of a lost race: the row changed between the read and the write (ADR-019).</summary>
    public const string ChangedCode = "ONBOARDING_BATCH_CHANGED";

    /// <summary>The batch table.</summary>
    public const string EntityName = "sprk_importbatch";

    /// <summary><c>sprk_batchstatus</c>.</summary>
    public const string StatusColumn = "sprk_batchstatus";

    /// <summary><c>sprk_statuschangedon</c>.</summary>
    public const string StatusChangedOnColumn = "sprk_statuschangedon";

    /// <summary><c>sprk_failurecode</c> (text, 100).</summary>
    public const string FailureCodeColumn = "sprk_failurecode";

    /// <summary><c>sprk_mappingversion</c>.</summary>
    public const string MappingVersionColumn = "sprk_mappingversion";

    /// <summary><c>sprk_reporthash</c>.</summary>
    public const string ReportHashColumn = "sprk_reporthash";

    /// <summary><c>sprk_approvedmappingversion</c>.</summary>
    public const string ApprovedMappingVersionColumn = "sprk_approvedmappingversion";

    /// <summary><c>sprk_approvedreporthash</c>.</summary>
    public const string ApprovedReportHashColumn = "sprk_approvedreporthash";

    /// <summary><c>sprk_approval</c>.</summary>
    public const string ApprovalColumn = "sprk_approval";

    /// <summary><c>sprk_triggerpolicy</c> (D-ON-23).</summary>
    public const string TriggerPolicyColumn = "sprk_triggerpolicy";

    /// <summary><c>sprk_triggerpolicyhash</c> (D-ON-23).</summary>
    public const string TriggerPolicyHashColumn = "sprk_triggerpolicyhash";

    /// <summary><c>sprk_triggerpolicyrequest</c> (D-ON-23): the operator's policy request (canonical <see cref="TriggerPolicyRequest"/>), written by task 048's routes only while Draft (its creator) or Staged, always with its author in <see cref="TriggerPolicyRequestedByColumn"/>; never with a status move (<see cref="SetTriggerPolicyRequestAsync"/>).</summary>
    public const string TriggerPolicyRequestColumn = "sprk_triggerpolicyrequest";

    /// <summary><c>ownerid</c>: never written by a status move (the owner is the resolver's, set at create).</summary>
    public const string OwnerColumn = "ownerid";

    /// <summary><c>sprk_baselinepasscompletedon</c> (D-ON-23).</summary>
    public const string BaselinePassCompletedOnColumn = "sprk_baselinepasscompletedon";

    /// <summary><c>sprk_baselinedcount</c> (N, D-ON-23).</summary>
    public const string BaselinedCountColumn = "sprk_baselinedcount";

    /// <summary><c>sprk_willraisecount</c> (M, D-ON-23).</summary>
    public const string WillRaiseCountColumn = "sprk_willraisecount";

    /// <summary>The longest failure code the column holds.</summary>
    public const int MaxFailureCodeLength = 100;

    private const string RowVersionColumn = "versionnumber";

    /// <summary>The ObjectDoesNotExist fault code (0x80040217) as a signed 32-bit integer.</summary>
    internal const int ObjectDoesNotExistErrorCode = -2147220969;

    private static readonly string[] CoreColumns =
    [
        StatusColumn, StatusChangedOnColumn, FailureCodeColumn, MappingVersionColumn, ReportHashColumn,
        ApprovedMappingVersionColumn, ApprovedReportHashColumn, ApprovalColumn, TriggerPolicyColumn, TriggerPolicyHashColumn,
        BaselinePassCompletedOnColumn, BaselinedCountColumn, WillRaiseCountColumn, StagedByColumn, ReleasedByColumn,
        RolledBackByColumn, RowVersionColumn,
    ];

    /// <summary>The table an approval (<see cref="ApprovalColumn"/>) points at.</summary>
    internal const string DecisionRecordEntityName = "sprk_decisionrecord";

    /// <summary><c>sprk_regardingimportbatch</c>: the batch a Decision Record is regarding. An approval counts only for that batch.</summary>
    internal const string DecisionRecordRegardingBatchColumn = "sprk_regardingimportbatch";

    /// <summary><c>sprk_actioncode</c>: the catalog code of the action a Decision Record records.</summary>
    internal const string DecisionRecordActionCodeColumn = "sprk_actioncode";

    /// <summary><c>sprk_decisionoutcome</c>: what the person decided (Authorized, Denied, Dismissed).</summary>
    internal const string DecisionRecordOutcomeColumn = "sprk_decisionoutcome";

    /// <summary><c>sprk_factsnapshot</c>: the record's facts (<c>{ "facts": { ... } }</c>); a batch approval states there what it approved.</summary>
    internal const string DecisionRecordFactSnapshotColumn = "sprk_factsnapshot";

    /// <summary>The fact (in <c>sprk_factsnapshot</c>'s <c>facts</c>) under which a batch approval states the report hash it approved
    /// (lowercase hex). The BFF's Decision Record writer writes the facts under these names; the store reads them back (uac-r2 gate K-b).</summary>
    public const string ApprovalFactReportHash = "reportHash";

    /// <summary>The fact under which a batch approval states the mapping version it approved (a JSON number).</summary>
    public const string ApprovalFactMappingVersion = "mappingVersion";

    /// <summary>The fact under which a batch approval states the trigger policy hash it approved (lowercase hex).</summary>
    public const string ApprovalFactTriggerPolicyHash = "triggerPolicyHash";

    /// <summary>The fact under which a batch approval states the validation cycle it approved: the batch's <c>sprk_statuschangedon</c>
    /// while Validated, UTC, round-trip (<c>"O"</c>) text.</summary>
    public const string ApprovalFactValidatedOn = "validatedOn";

    /// <summary>The fact under which a batch approval states the fallback team it approved: the team's id in lower-case "D" form, or a JSON
    /// null when there is none. A record without the fact states no team at all and approves nothing.</summary>
    public const string ApprovalFactFallbackTeam = "fallbackTeam";

    /// <summary>
    /// The action code of a batch approval's Decision Record (<c>onboarding.batch.approve</c>, the BFF catalog's code for it). An approval
    /// link counts only when its record carries this code: a record of any other decision about the batch never approves it.
    /// </summary>
    public const string ApprovalActionCode = "onboarding.batch.approve";

    /// <summary><c>sprk_decisionoutcome</c> Authorized (100000000): the only outcome an approval's Decision Record may carry.</summary>
    public const int ApprovalAuthorizedOutcome = 100000000;

    /// <summary><c>sprk_createdbyperson</c>: the person who asked for the batch. Never accepted in <c>fields</c>; no status move writes it.</summary>
    public const string CreatedByPersonColumn = "sprk_createdbyperson";

    /// <summary><c>sprk_stagedby</c>: written only from the acting person of a move into Staged.</summary>
    public const string StagedByColumn = "sprk_stagedby";

    /// <summary>
    /// <c>sprk_triggerpolicyrequestedby</c> (task 048, uac-r2 ruling F1(A) 2026-12-09): the person who wrote the batch's CURRENT trigger
    /// policy request, at create and at every request change (<see cref="SetTriggerPolicyRequestAsync"/>); field-secured, BFF-only, and
    /// never written by a status move, so no later stage start overwrites it. Four-eyes bars this person. Only the last writer is kept,
    /// which is sound because a request replaces the stored one whole.
    /// </summary>
    public const string TriggerPolicyRequestedByColumn = "sprk_triggerpolicyrequestedby";

    /// <summary><c>sprk_releasedby</c>: written only from the acting person of a move into Released.</summary>
    public const string ReleasedByColumn = "sprk_releasedby";

    /// <summary><c>sprk_rolledbackby</c>: written only from the acting person of a move into Rolled back.</summary>
    public const string RolledBackByColumn = "sprk_rolledbackby";

    /// <summary><c>sprk_loadedby</c> (task 049): the identity that claimed the batch for loading. Read only by
    /// <see cref="ReadWithLoaderAsync(Guid, IReadOnlyCollection{string}, CancellationToken)"/>, never by
    /// <see cref="ReadAsync"/>: an environment without the column still serves every other read.</summary>
    public const string LoadedByColumn = "sprk_loadedby";

    /// <summary><c>sprk_fallbackteam</c> (task 035): the team chosen while the batch is Staged. Written only by
    /// <see cref="SetFallbackTeamAsync"/>, always with <see cref="FallbackTeamByColumn"/>. <see cref="ReadAsync"/> reads the three fallback
    /// team columns only for a caller that names them: an environment without them still serves every other read.</summary>
    public const string FallbackTeamColumn = "sprk_fallbackteam";

    /// <summary><c>sprk_fallbackteamby</c> (task 035): who chose or last cleared the team. Four-eyes bars this person.</summary>
    public const string FallbackTeamByColumn = "sprk_fallbackteamby";

    /// <summary><c>sprk_approvedfallbackteam</c> (task 035): the team as approved; written by the approval, cleared when a stage starts.</summary>
    public const string ApprovedFallbackTeamColumn = "sprk_approvedfallbackteam";

    /// <summary>The table a person column points at.</summary>
    private const string PersonTable = "systemuser";

    /// <summary>The table a team column points at.</summary>
    private const string TeamTable = "team";

    /// <summary><c>sprk_name</c>: the operator's label for the batch, set at creation (task 048).</summary>
    public const string NameColumn = "sprk_name";

    /// <summary><c>sprk_customerid</c>: the customerId standard (<c>^[a-z][a-z0-9]{2,7}$</c>), set at creation.</summary>
    public const string CustomerIdColumn = "sprk_customerid";

    /// <summary><c>sprk_sourcesystem</c>: the source system's landing-key code, set at creation.</summary>
    public const string SourceSystemColumn = "sprk_sourcesystem";

    /// <summary><c>sprk_batchkind</c>: Pre-load, Main, Delta or Correction; set at creation and never changed.</summary>
    public const string BatchKindColumn = "sprk_batchkind";

    /// <summary><c>sprk_cutoverdate</c>: the customer's planned cutover date (date only), set at creation.</summary>
    public const string CutoverDateColumn = "sprk_cutoverdate";

    /// <summary>The longest operator label <see cref="NameColumn"/> holds.</summary>
    public const int MaxNameLength = 200;

    /// <summary>The longest request <see cref="TriggerPolicyRequestColumn"/> holds.</summary>
    public const int MaxTriggerPolicyRequestLength = 100_000;

    /// <summary>The columns an approval writes and every start of a stage clears: the approved fields, the approval link, the
    /// approved policy hash and the approved fallback team. Named here, not taken from <see cref="ImportBatchSecuredColumns.Approval"/>: that list says who may write a
    /// column and also holds the policy request, which outlives an approval and is never supplied to a status move.</summary>
    public static readonly IReadOnlyList<string> ApprovalColumns =
        [ApprovalColumn, ApprovedMappingVersionColumn, ApprovedReportHashColumn, TriggerPolicyHashColumn, ApprovedFallbackTeamColumn];

    /// <summary>The columns that name a person who acted on the batch. The onboarding routes write them, each from its resolved caller; no
    /// other writer does. Who loaded the batch and who chose its fallback team are in <see cref="ImportBatchSecuredColumns"/>.</summary>
    public static readonly IReadOnlyList<string> PersonColumns =
        [CreatedByPersonColumn, StagedByColumn, TriggerPolicyRequestedByColumn, ReleasedByColumn, RolledBackByColumn];

    /// <summary>The columns the job writes at validate: accepted only on a move into Validated (from Staged or Validated).</summary>
    private static readonly string[] ValidateColumns = [MappingVersionColumn, ReportHashColumn, TriggerPolicyColumn];

    /// <summary>The columns a new baseline pass starts from empty (Verified to Baselining clears them).</summary>
    private static readonly string[] BaselinePassColumns = [BaselinePassCompletedOnColumn, BaselinedCountColumn, WillRaiseCountColumn];

    /// <summary>The whole-number count columns: written as <see cref="int"/>, refused outside 0 to <see cref="int.MaxValue"/>.</summary>
    private static readonly string[] CountColumns = [BaselinedCountColumn, WillRaiseCountColumn];

    private static readonly HashSet<string> ValidateColumnSet = new(ValidateColumns, StringComparer.OrdinalIgnoreCase);
    private static readonly HashSet<string> ApprovalColumnSet = new(ApprovalColumns, StringComparer.OrdinalIgnoreCase);
    private static readonly HashSet<string> CountColumnSet = new(CountColumns, StringComparer.OrdinalIgnoreCase);
    private static readonly HashSet<string> NoColumns = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// Every column a caller may ever pass in <c>fields</c>: the union of the per-move allow-lists (<see cref="AllowedColumnsFor"/>),
    /// compared case-insensitively. Anything else (the status, its time, the failure code, <c>ownerid</c>, the policy request, the chosen
    /// fallback team, every person column, any other column) is refused before anything is read. Holds each column's canonical (lowercase) name.
    /// </summary>
    private static readonly HashSet<string> CallerColumns =
        new([.. ValidateColumns, .. ApprovalColumns, .. CountColumns], StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// The ALLOW-list of one move: the columns a caller may pass in <c>fields</c> on it, each only on the move that writes it. The
    /// validate columns on a move into Validated (from Staged or Validated, the job at validate); the approval columns on Validated to
    /// Approved and its repeat (the BFF at approve); the confirmed counts on Baselining to Released and its repeat, and on a repeated
    /// Baselining (compared, never written). Every other move accepts none.
    /// </summary>
    private static HashSet<string> AllowedColumnsFor(ImportBatchStatus from, ImportBatchStatus target) =>
        target == ImportBatchStatus.Validated && from is ImportBatchStatus.Staged or ImportBatchStatus.Validated ? ValidateColumnSet
        : target == ImportBatchStatus.Approved && from is ImportBatchStatus.Validated or ImportBatchStatus.Approved ? ApprovalColumnSet
        : target == ImportBatchStatus.Released && from is ImportBatchStatus.Baselining or ImportBatchStatus.Released ? CountColumnSet
        : target == ImportBatchStatus.Baselining && from == ImportBatchStatus.Baselining ? CountColumnSet
        : NoColumns;

    /// <summary>
    /// The person column a move into <paramref name="target"/> writes from its acting person: Released (<see cref="ReleasedByColumn"/>),
    /// Rolled back (<see cref="RolledBackByColumn"/>); null for every other target. The move into Staged writes its own
    /// (<see cref="StageForStartAsync"/>).
    /// </summary>
    public static string? PersonColumnFor(ImportBatchStatus target) => target switch
    {
        ImportBatchStatus.Released => ReleasedByColumn,
        ImportBatchStatus.RolledBack => RolledBackByColumn,
        _ => null,
    };

    private readonly IGenericEntityService _entities;
    private readonly TimeProvider _time;
    private readonly ILogger<ImportBatchStore> _logger;

    /// <param name="entities">The Dataverse seam. It must model row versions: <see cref="IGenericEntityService.UpdateIfRowVersionMatchesAsync"/>.</param>
    /// <param name="time">The clock <c>sprk_statuschangedon</c> is stamped from.</param>
    /// <param name="logger">Logs ids and statuses only.</param>
    public ImportBatchStore(IGenericEntityService entities, TimeProvider time, ILogger<ImportBatchStore> logger)
    {
        _entities = entities ?? throw new ArgumentNullException(nameof(entities));
        _time = time ?? throw new ArgumentNullException(nameof(time));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
    }

    /// <summary>
    /// Reads the batch, with the row version a later <see cref="TransitionAsync(ImportBatchSnapshot, ImportBatchStatus, string?, IReadOnlyDictionary{string, object}?, CancellationToken)"/>
    /// is conditioned on. Null when the batch does not exist; any other read fault propagates.
    /// </summary>
    /// <param name="batchId">The batch.</param>
    /// <param name="extraColumns">Further columns to read (for example the ones a repeated transition is compared on).</param>
    /// <param name="ct">Cancellation.</param>
    public virtual async Task<ImportBatchSnapshot?> ReadAsync(Guid batchId, IEnumerable<string>? extraColumns, CancellationToken ct)
    {
        var extras = (extraColumns ?? []).Where(c => !string.IsNullOrWhiteSpace(c)).Distinct(StringComparer.Ordinal).ToList();
        var columns = CoreColumns.Concat(extras.Where(c => !CoreColumns.Contains(c, StringComparer.Ordinal))).ToArray();
        return await ReadRowAsync(batchId, columns, ct).ConfigureAwait(false) is { } row ? SnapshotOf(batchId, row, extras) : null;
    }

    /// <summary>
    /// The batch, who loads it (<see cref="LoadedByColumn"/>), the chosen and the approved fallback team, and
    /// <paramref name="extraColumns"/> (on <see cref="ImportBatchSnapshot.Extra"/>), in ONE read, for the gate of the owner-answers and person-answers routes. Null when the
    /// batch does not exist; any other fault propagates, one naming a column that does not exist included. Dataverse leaves out of a row
    /// both an empty column and a field-secured one the reader may not read, so a row without the column says only that no value was
    /// returned: whoever decides on "no loader" proves the read of <see cref="LoadedByColumn"/> first.
    /// </summary>
    /// <remarks>Component justification (CLAUDE.md §11): Existing — <see cref="ReadAsync"/>. Extension — its extra columns come back as
    /// bare ids, so the table a lookup names cannot be told; this shares its row read and its snapshot. Cost of doing nothing — a value
    /// that is no user reference would be compared as if it were one.</remarks>
    public virtual async Task<ImportBatchLoaderRead?> ReadWithLoaderAsync(
        Guid batchId, IReadOnlyCollection<string> extraColumns, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(extraColumns);
        string[] extras = [.. extraColumns.Union([FallbackTeamColumn, ApprovedFallbackTeamColumn], StringComparer.Ordinal)];
        if (await ReadRowAsync(batchId, [.. CoreColumns, LoadedByColumn, .. extras], ct).ConfigureAwait(false) is not { } row)
        {
            return null;
        }

        var held = row.Contains(LoadedByColumn) ? row[LoadedByColumn] : null;
        var loader = PersonIn(row, LoadedByColumn);
        return new ImportBatchLoaderRead(SnapshotOf(batchId, row, extras), loader, LoaderIsReadable: held is null || loader is not null);
    }

    /// <summary>The <c>systemuser</c> that <paramref name="column"/> of <paramref name="row"/> names; null when the row does not hold the
    /// column (empty, or hidden from the reader) or holds anything else.</summary>
    internal static Guid? PersonIn(Entity row, string column) =>
        row.Contains(column)
        && row[column] is EntityReference reference
        && string.Equals(reference.LogicalName, PersonTable, StringComparison.OrdinalIgnoreCase)
        && reference.Id != Guid.Empty
            ? reference.Id
            : null;

    private async Task<Entity?> ReadRowAsync(Guid batchId, string[] columns, CancellationToken ct)
    {
        try
        {
            return await _entities.RetrieveAsync(EntityName, batchId, columns, ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (IsRecordNotFound(ex))
        {
            return null;
        }
    }

    private static ImportBatchSnapshot SnapshotOf(Guid batchId, Entity row, IReadOnlyCollection<string> extras)
    {
        var statusValue = row.GetAttributeValue<OptionSetValue>(StatusColumn)?.Value;
        return new ImportBatchSnapshot
        {
            Id = batchId,
            Status = ImportBatchStatuses.TryFromOptionValue(statusValue, out var status) ? status : null,
            StatusChangedOn = row.GetAttributeValue<DateTime?>(StatusChangedOnColumn),
            FailureCode = row.GetAttributeValue<string>(FailureCodeColumn),
            MappingVersion = row.GetAttributeValue<int?>(MappingVersionColumn),
            ReportHash = row.GetAttributeValue<string>(ReportHashColumn),
            ApprovedMappingVersion = row.GetAttributeValue<int?>(ApprovedMappingVersionColumn),
            ApprovedReportHash = row.GetAttributeValue<string>(ApprovedReportHashColumn),
            ApprovalId = row.GetAttributeValue<EntityReference>(ApprovalColumn)?.Id,
            TriggerPolicy = row.GetAttributeValue<string>(TriggerPolicyColumn),
            TriggerPolicyHash = row.GetAttributeValue<string>(TriggerPolicyHashColumn),
            BaselinePassCompletedOn = row.GetAttributeValue<DateTime?>(BaselinePassCompletedOnColumn),
            BaselinedCount = row.GetAttributeValue<int?>(BaselinedCountColumn),
            WillRaiseCount = row.GetAttributeValue<int?>(WillRaiseCountColumn),
            StagedById = row.GetAttributeValue<EntityReference>(StagedByColumn)?.Id,
            ReleasedById = row.GetAttributeValue<EntityReference>(ReleasedByColumn)?.Id,
            RolledBackById = row.GetAttributeValue<EntityReference>(RolledBackByColumn)?.Id,
            RowVersion = row.RowVersion
                ?? (row.Contains(RowVersionColumn) ? Convert.ToString(row[RowVersionColumn], CultureInfo.InvariantCulture) : null),
            Extra = extras.ToDictionary(c => c, c => row.Contains(c) ? Comparable(c, row[c]) : null, StringComparer.Ordinal),
        };
    }

    /// <summary>
    /// Moves the batch to <paramref name="target"/>: reads it, then writes conditionally on the version that read saw. A write
    /// that follows a decision the caller made on an earlier read uses the snapshot overload instead.
    /// </summary>
    /// <param name="batchId">The batch.</param>
    /// <param name="target">The status asked for.</param>
    /// <param name="failureCode">The stable code for a move to Failed (required there, refused elsewhere).</param>
    /// <param name="fields">Further columns written in the same update, each only on the move it belongs to (see the class remarks);
    /// never the status, its time, the failure code, the owner or the policy request.</param>
    /// <param name="ct">Cancellation.</param>
    /// <exception cref="ArgumentException">The move is into Staged (<see cref="StageForStartAsync"/>), or into Released or Rolled back: those
    /// record the acting person and go through the <c>actingPersonId</c> overload. Refused before any I/O.</exception>
    public virtual Task<ImportBatchTransitionResult> TransitionAsync(
        Guid batchId, ImportBatchStatus target, string? failureCode, IReadOnlyDictionary<string, object>? fields, CancellationToken ct) =>
        TransitionAsync(batchId, target, failureCode, fields, actingPersonId: null, ct);

    /// <summary>
    /// <see cref="TransitionAsync(Guid, ImportBatchStatus, string?, IReadOnlyDictionary{string, object}?, CancellationToken)"/> with the
    /// acting person: the <c>systemuserid</c> the BFF resolved from the authenticated caller. It is written to the person column of the
    /// move (<see cref="PersonColumnFor"/>) in the same update as the status.
    /// </summary>
    /// <param name="actingPersonId">The resolved caller. Required (refused before any I/O when null) for a move into Released or
    /// Rolled back; refused when it is empty, or when the move writes no person column.</param>
    public virtual async Task<ImportBatchTransitionResult> TransitionAsync(
        Guid batchId, ImportBatchStatus target, string? failureCode, IReadOnlyDictionary<string, object>? fields, Guid? actingPersonId,
        CancellationToken ct)
    {
        ValidateInputs(target, failureCode, fields, actingPersonId);
        var extras = (fields?.Keys ?? []).Select(Canonical);
        if (ImportBatchStateMachine.NeedsApproval(target))
        {
            extras = extras.Concat([FallbackTeamColumn, ApprovedFallbackTeamColumn]);
        }

        var snapshot = await ReadAsync(batchId, extras, ct).ConfigureAwait(false);
        return snapshot is null
            ? new ImportBatchTransitionResult(ImportBatchTransitionOutcome.NotFound, null, target)
            : await TransitionAsync(snapshot, target, failureCode, fields, actingPersonId, ct).ConfigureAwait(false);
    }

    /// <summary>
    /// Moves the batch to <paramref name="target"/> only while its row version is still <paramref name="snapshot"/>'s: the write
    /// the caller's decision was made on. A snapshot read with <c>fields</c>' columns in <c>extraColumns</c> lets a repeated,
    /// completed transition be recognised.
    /// </summary>
    /// <exception cref="InvalidOperationException">The snapshot carries no row version: the write cannot be conditional, and is never made unconditionally.</exception>
    public virtual Task<ImportBatchTransitionResult> TransitionAsync(
        ImportBatchSnapshot snapshot, ImportBatchStatus target, string? failureCode, IReadOnlyDictionary<string, object>? fields, CancellationToken ct) =>
        TransitionAsync(snapshot, target, failureCode, fields, actingPersonId: null, ct);

    /// <summary>
    /// <see cref="TransitionAsync(ImportBatchSnapshot, ImportBatchStatus, string?, IReadOnlyDictionary{string, object}?, CancellationToken)"/>
    /// with the acting person (see <see cref="TransitionAsync(Guid, ImportBatchStatus, string?, IReadOnlyDictionary{string, object}?, Guid?, CancellationToken)"/>).
    /// A repeated, completed transition (a no-op) writes no person, and is a no-op only for the person already recorded on the row.
    /// </summary>
    public virtual async Task<ImportBatchTransitionResult> TransitionAsync(
        ImportBatchSnapshot snapshot, ImportBatchStatus target, string? failureCode, IReadOnlyDictionary<string, object>? fields,
        Guid? actingPersonId, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        ValidateInputs(target, failureCode, fields, actingPersonId);

        if (snapshot.Status is not { } from)
        {
            _logger.LogWarning("Import batch {BatchId}: stored status is empty or unknown; move to {Target} refused", snapshot.Id, target);
            return new ImportBatchTransitionResult(ImportBatchTransitionOutcome.WrongState, null, target);
        }

        // The approval must hold: for the approval itself on the row as this move writes it, for a load on the row as stored.
        var approvalHolds = target == ImportBatchStatus.Approved
            ? ApprovalAsWrittenMatches(snapshot, fields)
            : snapshot.ApprovedFieldsMatch;
        if (approvalHolds && ImportBatchStateMachine.NeedsApproval(from, target))
        {
            // The approval link names a Decision Record; it counts only when that record exists and is regarding this batch. For the
            // approval itself (Validated to Approved) the record must also state the values this move writes and the validation cycle
            // read (uac-r2 gate K-b).
            var approvalId = target == ImportBatchStatus.Approved ? ApprovalIdAsWritten(snapshot, fields) : snapshot.ApprovalId;
            var binding = from == ImportBatchStatus.Validated && target == ImportBatchStatus.Approved
                ? ApprovalBindingAsWritten(snapshot, fields)
                : null;
            approvalHolds = approvalId is { } id && await ApprovalIsForThisBatchAsync(id, snapshot.Id, binding, ct).ConfigureAwait(false);
            if (!approvalHolds)
            {
                _logger.LogInformation(
                    "Import batch {BatchId}: the approval {ApprovalId} is not a Decision Record regarding this batch that states the approved values; move {From} to {Target} refused",
                    snapshot.Id, approvalId, from, target);
            }
        }

        var check = ImportBatchStateMachine.Check(from, target, approvalHolds, BaselineConfirmed(snapshot, fields));
        var isRepeat = from == target && !check.Allowed;
        if (!check.Allowed && !isRepeat)
        {
            _logger.LogInformation("Import batch {BatchId}: move {From} to {Target} refused ({Code})", snapshot.Id, from, target, check.Code);
            return new ImportBatchTransitionResult(ImportBatchTransitionOutcome.WrongState, from, target);
        }

        if (isRepeat && (!ImportBatchStateMachine.IsEnterable(target) || ImportBatchStateMachine.IsClaim(target)))
        {
            // Nothing moves a batch into this status (Draft), or it is a claim (Loading): there is no completed transition to repeat,
            // whatever the inputs.
            return new ImportBatchTransitionResult(ImportBatchTransitionOutcome.WrongState, from, target);
        }

        // A column that is not on this move's allow-list is refused before anything is decided on it, a repeat's no-op included.
        ValidateColumnsForMove(from, target, fields);

        if (isRepeat)
        {
            // A completed transition, repeated: the same inputs are a success that writes nothing; different inputs, or a repeated
            // claim, are a wrong state. A move that records a person repeats only for the person already recorded.
            return RepeatsCompletedTransition(snapshot, target, failureCode, fields, actingPersonId)
                ? new ImportBatchTransitionResult(ImportBatchTransitionOutcome.NoOp, from, target)
                : new ImportBatchTransitionResult(ImportBatchTransitionOutcome.WrongState, from, target);
        }

        if (string.IsNullOrWhiteSpace(snapshot.RowVersion))
        {
            throw new InvalidOperationException(
                $"Import batch {snapshot.Id}: no row version was read; the status is never written unconditionally.");
        }

        var write = BuildWrite(from, target, failureCode, fields, actingPersonId);
        try
        {
            await _entities.UpdateIfRowVersionMatchesAsync(EntityName, snapshot.Id, snapshot.RowVersion, write, ct).ConfigureAwait(false);
        }
        catch (System.Data.DBConcurrencyException)
        {
            _logger.LogInformation("Import batch {BatchId}: changed since it was read; move {From} to {Target} not applied", snapshot.Id, from, target);
            return new ImportBatchTransitionResult(ImportBatchTransitionOutcome.Changed, from, target);
        }

        _logger.LogInformation("Import batch {BatchId}: {From} to {Target}", snapshot.Id, from, target);
        return new ImportBatchTransitionResult(ImportBatchTransitionOutcome.Applied, from, target);
    }

    /// <summary>
    /// Whether an extract that adopted <paramref name="run"/> may move the batch to Staged (<see cref="StageForRunAsync"/>): the run is
    /// this batch's; the run's person and the batch's stager (<see cref="StagedByColumn"/>) are there and are the same; every column of
    /// <see cref="ApprovalColumns"/> is in <paramref name="provenColumns"/> and is empty (<paramref name="snapshot"/> was read with
    /// <see cref="ApprovedFallbackTeamColumn"/> among its extra columns); the status is Staged, where the start put it; and the read gave a row
    /// version. Anything missing is false (fail closed).
    /// </summary>
    public static bool MayStageForRun(ImportBatchSnapshot snapshot, ImportBatchAdoptedRun run, IReadOnlySet<string> provenColumns)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        ArgumentNullException.ThrowIfNull(run);
        ArgumentNullException.ThrowIfNull(provenColumns);

        return run.BatchId == snapshot.Id
            && run.PersonId is { } person
            && person != Guid.Empty
            && person == snapshot.StagedById
            && ApprovalColumns.All(provenColumns.Contains)
            && snapshot.Extra.ContainsKey(ApprovedFallbackTeamColumn)
            && !snapshot.HoldsAnApprovalValue
            && snapshot.Status == ImportBatchStatus.Staged
            && !string.IsNullOrWhiteSpace(snapshot.RowVersion);
    }

    /// <summary>
    /// The extract's move into Staged (task 031, agreed with uac-r2 2026-12-26), only while the row version is still
    /// <paramref name="snapshot"/>'s. It always writes, Staged to Staged included, and writes the status and its time only: no person, no
    /// approval column. What <see cref="MayStageForRun"/> refuses is <see cref="ImportBatchTransitionOutcome.WrongState"/>, a lost race
    /// <see cref="ImportBatchTransitionOutcome.Changed"/>; nothing is written then.
    /// </summary>
    /// <param name="snapshot">The batch the caller's decision was made on.</param>
    /// <param name="run">The run this execution adopted, as <see cref="ImportBatchStageRuns.ReadAdoptedAsync"/> read it.</param>
    /// <param name="provenColumns">The batch columns this identity is proven able to read (<see cref="ColumnReadProof"/>).</param>
    /// <param name="ct">Cancellation.</param>
    /// <returns>When applied, <see cref="ImportBatchTransitionResult.StatusChangedOn"/> tells this move from every other one of its kind:
    /// it is in whole seconds, as Dataverse keeps them, and later than the time the batch had.</returns>
    /// <remarks>
    /// <para>Only the extract stage calls it. Enforced by: <c>StageForRunCallerGuardTests</c>.</para>
    /// <para>Component justification (CLAUDE.md §11): Existing: the <c>actingPersonId</c> overloads. Extension: they take the person from
    /// the caller and write it; the job has none to give and may not write one. Cost of doing nothing: the extract cannot void a
    /// validation before it replaces the rows that were validated.</para>
    /// </remarks>
    public virtual async Task<ImportBatchTransitionResult> StageForRunAsync(
        ImportBatchSnapshot snapshot, ImportBatchAdoptedRun run, IReadOnlySet<string> provenColumns, CancellationToken ct)
    {
        if (!MayStageForRun(snapshot, run, provenColumns))
        {
            _logger.LogWarning(
                "Import batch {BatchId}: move {From} to Staged refused for run {RunId} (its status, its approval columns, its person or the run do not allow it)",
                snapshot.Id, snapshot.Status, run.RunId);
            return new ImportBatchTransitionResult(ImportBatchTransitionOutcome.WrongState, snapshot.Status, ImportBatchStatus.Staged);
        }

        var now = TimeOfMoveAfter(snapshot);
        var write = new Dictionary<string, object>(StringComparer.Ordinal)
        {
            [StatusColumn] = new OptionSetValue((int)ImportBatchStatus.Staged),
            [StatusChangedOnColumn] = now,
        };
        try
        {
            await _entities.UpdateIfRowVersionMatchesAsync(EntityName, snapshot.Id, snapshot.RowVersion!, write, ct).ConfigureAwait(false);
        }
        catch (System.Data.DBConcurrencyException)
        {
            _logger.LogInformation("Import batch {BatchId}: changed since it was read; not staged for run {RunId}", snapshot.Id, run.RunId);
            return new ImportBatchTransitionResult(ImportBatchTransitionOutcome.Changed, snapshot.Status, ImportBatchStatus.Staged);
        }

        _logger.LogInformation("Import batch {BatchId}: {From} to Staged for run {RunId}", snapshot.Id, snapshot.Status, run.RunId);
        return new ImportBatchTransitionResult(ImportBatchTransitionOutcome.Applied, snapshot.Status, ImportBatchStatus.Staged) { StatusChangedOn = now };
    }

    /// <summary>
    /// A stage start's move into Staged (task 042, agreed with uac-r2 2026-12-30), only while the row version is still
    /// <paramref name="snapshot"/>'s. One write, the same on every start, Staged to Staged included: the status, its time, the person, and
    /// cleared: what the last validation wrote (the report hash, the mapping version, the expanded policy) and every column of
    /// <see cref="ApprovalColumns"/>. The policy request and the chosen fallback team stay.
    /// </summary>
    /// <param name="snapshot">The batch the caller's decision was made on.</param>
    /// <param name="stage">The stage to start.</param>
    /// <param name="starter">The authorized caller.</param>
    /// <param name="voidApproval">The person said that the approval may be lost.</param>
    /// <param name="ct">Cancellation.</param>
    /// <returns>What <see cref="ImportBatchStageStarts.Check"/> refuses is <see cref="ImportBatchTransitionOutcome.WrongState"/>, whatever the
    /// reason: a caller that answers each reason differently asks that check first. A lost race is
    /// <see cref="ImportBatchTransitionOutcome.Changed"/>, which can also follow a write of this call that did land and was sent again: it does
    /// not say that the batch is unchanged.</returns>
    /// <exception cref="ArgumentException">The starter names nobody; refused before any I/O.</exception>
    /// <exception cref="InvalidOperationException">The snapshot carries no row version: nothing is written unconditionally.</exception>
    /// <remarks>
    /// <para>The onboarding job never calls it. Enforced by: <c>StageStartCallerGuardTests</c>.</para>
    /// <para>Component justification (CLAUDE.md §11): Existing: the <c>actingPersonId</c> overloads. Extension: they know no stage and clear by the
    /// status a batch leaves. Cost of doing nothing: a validation could outlive the rows it judged.</para>
    /// </remarks>
    public virtual async Task<ImportBatchTransitionResult> StageForStartAsync(
        ImportBatchSnapshot snapshot, string stage, IImportBatchStageStarter starter, bool voidApproval, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        ArgumentNullException.ThrowIfNull(starter);
        var person = starter.SystemUserId;
        if (person == Guid.Empty)
        {
            throw new ArgumentException("A stage start records who started it.", nameof(starter));
        }

        var check = ImportBatchStageStarts.Check(stage, snapshot.Status, voidApproval);
        if (check != ImportBatchStageStartCheck.Allowed)
        {
            _logger.LogInformation("Import batch {BatchId}: a stage start on {From} refused ({Check})", snapshot.Id, snapshot.Status, check);
            return new ImportBatchTransitionResult(ImportBatchTransitionOutcome.WrongState, snapshot.Status, ImportBatchStatus.Staged);
        }

        if (string.IsNullOrWhiteSpace(snapshot.RowVersion))
        {
            throw new InvalidOperationException(
                $"Import batch {snapshot.Id}: no row version was read; the status is never written unconditionally.");
        }

        var now = TimeOfMoveAfter(snapshot);
        var write = new Dictionary<string, object>(StringComparer.Ordinal)
        {
            [StatusColumn] = new OptionSetValue((int)ImportBatchStatus.Staged),
            [StatusChangedOnColumn] = now,
            [StagedByColumn] = new EntityReference(PersonTable, person),
        };
        foreach (var column in ValidateColumns.Concat(ApprovalColumns))
        {
            write[column] = DBNull.Value;
        }

        try
        {
            await _entities.UpdateIfRowVersionMatchesAsync(EntityName, snapshot.Id, snapshot.RowVersion, write, ct).ConfigureAwait(false);
        }
        catch (System.Data.DBConcurrencyException)
        {
            _logger.LogInformation("Import batch {BatchId}: changed since it was read; not staged for a start of {Stage}", snapshot.Id, stage);
            return new ImportBatchTransitionResult(ImportBatchTransitionOutcome.Changed, snapshot.Status, ImportBatchStatus.Staged);
        }

        _logger.LogInformation("Import batch {BatchId}: {From} to Staged for a start of {Stage}", snapshot.Id, snapshot.Status, stage);
        return new ImportBatchTransitionResult(ImportBatchTransitionOutcome.Applied, snapshot.Status, ImportBatchStatus.Staged) { StatusChangedOn = now };
    }

    /// <summary>Now in whole seconds, as Dataverse keeps it, and later than the time the batch had: it tells this move from every other one.</summary>
    private DateTime TimeOfMoveAfter(ImportBatchSnapshot snapshot)
    {
        var now = WholeSeconds(_time.GetUtcNow().UtcDateTime)!.Value;
        return WholeSeconds(snapshot.StatusChangedOn) is { } before && now <= before ? before.AddSeconds(1) : now;
    }

    /// <summary><paramref name="value"/> as UTC in whole seconds, which is what Dataverse keeps of a date and time. A value without a kind
    /// is UTC. Compare a stored time with <see cref="ImportBatchTransitionResult.StatusChangedOn"/> through it.</summary>
    public static DateTime? WholeSeconds(DateTime? value)
    {
        if (value is not { } time)
        {
            return null;
        }

        var utc = time.Kind == DateTimeKind.Local ? time.ToUniversalTime() : DateTime.SpecifyKind(time, DateTimeKind.Utc);
        return utc.AddTicks(-(utc.Ticks % TimeSpan.TicksPerSecond));
    }

    private Dictionary<string, object> BuildWrite(
        ImportBatchStatus from, ImportBatchStatus target, string? failureCode, IReadOnlyDictionary<string, object>? fields,
        Guid? actingPersonId)
    {
        var write = new Dictionary<string, object>(StringComparer.Ordinal)
        {
            [StatusColumn] = new OptionSetValue((int)target),
            [StatusChangedOnColumn] = _time.GetUtcNow().UtcDateTime,
        };

        if (target == ImportBatchStatus.Failed)
        {
            write[FailureCodeColumn] = failureCode!;
        }
        else if (from == ImportBatchStatus.Failed)
        {
            write[FailureCodeColumn] = DBNull.Value;
        }

        if (from == ImportBatchStatus.Verified && target == ImportBatchStatus.Baselining)
        {
            // A new baseline pass starts from nothing: a release confirms only the counts of the pass that ran after this move.
            foreach (var column in BaselinePassColumns)
            {
                write[column] = DBNull.Value;
            }
        }

        if (fields is not null)
        {
            foreach (var (supplied, value) in fields)
            {
                var column = Canonical(supplied);
                write[column] = CountColumns.Contains(column, StringComparer.Ordinal) ? WholeNumberCount(column, value) : value;
            }
        }

        if (actingPersonId is { } person && PersonColumnFor(target) is { } personColumn)
        {
            write[personColumn] = new EntityReference(PersonTable, person);
        }

        return write;
    }

    /// <summary>
    /// Refuses (throws) a column that is not on the move's allow-list (<see cref="AllowedColumnsFor"/>), compared case-insensitively.
    /// Nothing is written then.
    /// </summary>
    private static void ValidateColumnsForMove(ImportBatchStatus from, ImportBatchStatus target, IReadOnlyDictionary<string, object>? fields)
    {
        if (fields is not { Count: > 0 })
        {
            return;
        }

        var allowed = AllowedColumnsFor(from, target);
        foreach (var column in fields.Keys)
        {
            if (!allowed.Contains(column))
            {
                throw new ArgumentException(
                    $"The column {column} is not written by a move from {from} to {target}; it cannot be supplied there.", nameof(fields));
            }
        }
    }

    /// <summary>The canonical (lowercase) name of a column a caller may pass (<see cref="CallerColumns"/>); any other name as given.</summary>
    private static string Canonical(string column) => CallerColumns.TryGetValue(column, out var canonical) ? canonical : column;

    /// <summary>
    /// For Validated to Approved: whether the approval holds on the row as this move writes it — each approval column as supplied in
    /// <paramref name="fields"/>, else as stored — against the batch's current mapping version, report hash and stored trigger
    /// policy (<see cref="ImportBatchStateMachine.ApprovedFieldsMatch"/>). The approval link, the approved mapping version, the
    /// approved report hash and the approved policy hash must all be present and equal; anything missing is false (fail closed). The move
    /// must state the approved fallback team itself, a null included, and the chosen team must have been read.
    /// </summary>
    private static bool ApprovalAsWrittenMatches(ImportBatchSnapshot snapshot, IReadOnlyDictionary<string, object>? fields)
    {
        var approvalId = ApprovalIdAsWritten(snapshot, fields);
        var approved = ApprovalBindingAsWritten(snapshot, fields);

        return snapshot.FallbackTeamsWereRead
            && Supplied(fields).ContainsKey(ApprovedFallbackTeamColumn)
            && ImportBatchStateMachine.ApprovedFieldsMatch(
                snapshot.MappingVersion, approved.MappingVersion, snapshot.ReportHash, approved.ReportHash,
                snapshot.TriggerPolicy, approved.TriggerPolicyHash, approvalId, snapshot.FallbackTeamId, approved.FallbackTeamId);
    }

    /// <summary>
    /// The values an approval binds, as this move writes them: the approved mapping version, approved report hash, approved policy hash and
    /// approved fallback team each as supplied in <paramref name="fields"/>, else as stored, and the validation cycle (<c>sprk_statuschangedon</c> as read).
    /// </summary>
    private static ApprovalBinding ApprovalBindingAsWritten(ImportBatchSnapshot snapshot, IReadOnlyDictionary<string, object>? fields)
    {
        var supplied = Supplied(fields);
        int? approvedMappingVersion = supplied.TryGetValue(ApprovedMappingVersionColumn, out var version)
            ? (version is long number and >= int.MinValue and <= int.MaxValue ? (int?)number : null)
            : snapshot.ApprovedMappingVersion;
        var approvedReportHash = supplied.TryGetValue(ApprovedReportHashColumn, out var hash)
            ? hash as string
            : snapshot.ApprovedReportHash;
        var approvedPolicyHash = supplied.TryGetValue(TriggerPolicyHashColumn, out var policyHash)
            ? policyHash as string
            : snapshot.TriggerPolicyHash;
        var approvedTeam = supplied.TryGetValue(ApprovedFallbackTeamColumn, out var team)
            ? team as Guid?
            : snapshot.ApprovedFallbackTeamId;
        return new ApprovalBinding(approvedMappingVersion, approvedReportHash, approvedPolicyHash, snapshot.StatusChangedOn, approvedTeam);
    }

    /// <summary>What an approval's Decision Record must state for Validated to Approved (<see cref="RecordStatesTheApproval"/>).</summary>
    private sealed record ApprovalBinding(
        int? MappingVersion, string? ReportHash, string? TriggerPolicyHash, DateTime? ValidatedOn, Guid? FallbackTeamId);

    /// <summary>The caller's fields by canonical column name, each in its comparable form (<see cref="Comparable"/>).</summary>
    private static Dictionary<string, object?> Supplied(IReadOnlyDictionary<string, object>? fields) =>
        (fields ?? new Dictionary<string, object>()).ToDictionary(f => Canonical(f.Key), f => Comparable(Canonical(f.Key), f.Value), StringComparer.Ordinal);

    /// <summary>The approval link as this move writes it: as supplied in <paramref name="fields"/>, else as stored.</summary>
    private static Guid? ApprovalIdAsWritten(ImportBatchSnapshot snapshot, IReadOnlyDictionary<string, object>? fields) =>
        Supplied(fields).TryGetValue(ApprovalColumn, out var approval) ? approval as Guid? : snapshot.ApprovalId;

    /// <summary>
    /// Whether the approval's Decision Record exists, is regarding <paramref name="batchId"/> (<see cref="DecisionRecordRegardingBatchColumn"/>)
    /// and IS an approval: its action code is <see cref="ApprovalActionCode"/> and its outcome <see cref="ApprovalAuthorizedOutcome"/>
    /// (uac-r2 re-check, 2026-12-08). A record that does not exist, is regarding nothing or another batch, records another action (a
    /// rejection, say) or another outcome, is false (fail closed). Any other read fault propagates.
    /// uac-r2 gate (2026-12-09, K-b): with a <paramref name="binding"/> (Validated to Approved), the record must also STATE what is being
    /// approved — its facts' report hash, mapping version, trigger policy hash, fallback team and validation cycle equal the approved columns this move
    /// writes and the batch's <c>sprk_statuschangedon</c> as read (<see cref="RecordStatesTheApproval"/>). An approval of an earlier cycle,
    /// or of other values, of this same batch is false.
    /// </summary>
    private async Task<bool> ApprovalIsForThisBatchAsync(Guid approvalId, Guid batchId, ApprovalBinding? binding, CancellationToken ct)
    {
        if (approvalId == Guid.Empty)
        {
            return false;
        }

        Entity record;
        try
        {
            record = await _entities.RetrieveAsync(
                    DecisionRecordEntityName, approvalId,
                    binding is null
                        ? [DecisionRecordRegardingBatchColumn, DecisionRecordActionCodeColumn, DecisionRecordOutcomeColumn]
                        : [DecisionRecordRegardingBatchColumn, DecisionRecordActionCodeColumn, DecisionRecordOutcomeColumn, DecisionRecordFactSnapshotColumn],
                    ct)
                .ConfigureAwait(false);
        }
        catch (Exception ex) when (IsRecordNotFound(ex))
        {
            return false;
        }

        return record?.GetAttributeValue<EntityReference>(DecisionRecordRegardingBatchColumn) is { } regarding
            && regarding.Id == batchId
            && string.Equals(record.GetAttributeValue<string>(DecisionRecordActionCodeColumn), ApprovalActionCode, StringComparison.Ordinal)
            && record.GetAttributeValue<OptionSetValue>(DecisionRecordOutcomeColumn)?.Value == ApprovalAuthorizedOutcome
            && (binding is null || RecordStatesTheApproval(record, binding));
    }

    /// <summary>
    /// Whether the record's facts (<c>sprk_factsnapshot</c> → <c>facts</c>, as the BFF's Decision Record writer stores them) state
    /// exactly <paramref name="binding"/>: <see cref="ApprovalFactReportHash"/> and <see cref="ApprovalFactTriggerPolicyHash"/> equal
    /// (case-insensitive hex), <see cref="ApprovalFactMappingVersion"/> the same whole number, <see cref="ApprovalFactValidatedOn"/>
    /// the same instant as the cycle, and <see cref="ApprovalFactFallbackTeam"/> present with the same id, or null for no team. A value missing on either side, of another type, or facts that do not parse, are false (fail closed).
    /// </summary>
    private static bool RecordStatesTheApproval(Entity record, ApprovalBinding binding)
    {
        if (binding.MappingVersion is not { } version
            || string.IsNullOrEmpty(binding.ReportHash)
            || string.IsNullOrEmpty(binding.TriggerPolicyHash)
            || binding.ValidatedOn is not { } cycle)
        {
            return false;
        }

        try
        {
            using var snapshot = JsonDocument.Parse(record.GetAttributeValue<string>(DecisionRecordFactSnapshotColumn) ?? "{}");
            return snapshot.RootElement.ValueKind == JsonValueKind.Object
                && snapshot.RootElement.TryGetProperty("facts", out var facts) && facts.ValueKind == JsonValueKind.Object
                && facts.TryGetProperty(ApprovalFactReportHash, out var hash) && hash.ValueKind == JsonValueKind.String
                && string.Equals(hash.GetString(), binding.ReportHash, StringComparison.OrdinalIgnoreCase)
                && facts.TryGetProperty(ApprovalFactMappingVersion, out var stated) && stated.ValueKind == JsonValueKind.Number
                && stated.TryGetInt32(out var statedVersion) && statedVersion == version
                && facts.TryGetProperty(ApprovalFactTriggerPolicyHash, out var policyHash) && policyHash.ValueKind == JsonValueKind.String
                && string.Equals(policyHash.GetString(), binding.TriggerPolicyHash, StringComparison.OrdinalIgnoreCase)
                && facts.TryGetProperty(ApprovalFactValidatedOn, out var validatedOn) && validatedOn.ValueKind == JsonValueKind.String
                && DateTime.TryParseExact(validatedOn.GetString(), "O", CultureInfo.InvariantCulture,
                    DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal, out var statedCycle)
                && statedCycle == (cycle.Kind == DateTimeKind.Local ? cycle.ToUniversalTime() : cycle)
                && facts.TryGetProperty(ApprovalFactFallbackTeam, out var team)
                && (binding.FallbackTeamId is { } approvedTeam
                    ? team.ValueKind == JsonValueKind.String && string.Equals(team.GetString(), approvedTeam.ToString("D"), StringComparison.Ordinal)
                    : team.ValueKind == JsonValueKind.Null);
        }
        catch (JsonException)
        {
            return false;
        }
    }

    /// <summary>A count as the whole-number column holds it (<see cref="int"/>); anything else, or a value outside 0 to int.MaxValue, throws.</summary>
    private static int WholeNumberCount(string column, object value) =>
        Normalize(value) is long count and >= 0 and <= int.MaxValue
            ? (int)count
            : throw new ArgumentException($"The column {column} holds a whole number from 0 to {int.MaxValue}.", nameof(value));

    /// <summary>
    /// For Baselining to Released: whether the pass completed and the counts the caller supplied in <paramref name="fields"/>
    /// (<see cref="BaselinedCountColumn"/> N, <see cref="WillRaiseCountColumn"/> M) equal the stored ones. A count that is absent or
    /// not a whole number is not confirmed.
    /// </summary>
    private static bool BaselineConfirmed(ImportBatchSnapshot snapshot, IReadOnlyDictionary<string, object>? fields) =>
        ImportBatchStateMachine.BaselineConfirmed(
            snapshot.BaselinePassCompletedOn, snapshot.BaselinedCount, snapshot.WillRaiseCount,
            SuppliedCount(fields, BaselinedCountColumn), SuppliedCount(fields, WillRaiseCountColumn));

    private static int? SuppliedCount(IReadOnlyDictionary<string, object>? fields, string column) =>
        fields?.FirstOrDefault(f => string.Equals(f.Key, column, StringComparison.OrdinalIgnoreCase)) is { Key: not null } supplied
        && Normalize(supplied.Value) is long count and >= 0 and <= int.MaxValue
            ? (int)count
            : null;

    private static bool RepeatsCompletedTransition(
        ImportBatchSnapshot snapshot, ImportBatchStatus target, string? failureCode, IReadOnlyDictionary<string, object>? fields,
        Guid? actingPersonId)
    {
        if (!ImportBatchStateMachine.IsEnterable(target))
        {
            return false; // nothing moves a batch into this status (Draft), so there is no completed transition to repeat
        }

        if (PersonColumnFor(target) is not null && (StoredPersonFor(snapshot, target) is not { } recorded || recorded != actingPersonId))
        {
            // The completed move recorded who made it. Another person's repeat (or one against a row with no recorded person) is not
            // that move repeated: it is refused, and the recorded person stays.
            return false;
        }

        if (ImportBatchStateMachine.IsClaim(target))
        {
            // Loading to Loading is a second claim of the load, not a retry, whatever it carries: two runners must never both
            // believe they own the load.
            return false;
        }

        if (target == ImportBatchStatus.Failed && !string.Equals(snapshot.FailureCode, failureCode, StringComparison.Ordinal))
        {
            return false;
        }

        if (fields is not { Count: > 0 })
        {
            // Nothing to compare, and the batch already is where the move leads: a bare retry (Loading to Loaded) converges.
            return true;
        }

        foreach (var (column, value) in fields)
        {
            var stored = StoredValue(snapshot, Canonical(column), out var known);
            if (!known || !Equals(stored, Comparable(Canonical(column), value)))
            {
                return false;
            }
        }

        return true;
    }

    /// <summary>The person the row records for the move into <paramref name="target"/> (<see cref="PersonColumnFor"/>); null when none.</summary>
    private static Guid? StoredPersonFor(ImportBatchSnapshot snapshot, ImportBatchStatus target) => target switch
    {
        ImportBatchStatus.Released => snapshot.ReleasedById,
        ImportBatchStatus.RolledBack => snapshot.RolledBackById,
        _ => null,
    };

    private static object? StoredValue(ImportBatchSnapshot snapshot, string column, out bool known)
    {
        known = true;
        switch (column)
        {
            case MappingVersionColumn: return Normalize(snapshot.MappingVersion);
            case ReportHashColumn: return snapshot.ReportHash;
            case ApprovedMappingVersionColumn: return Normalize(snapshot.ApprovedMappingVersion);
            case ApprovedReportHashColumn: return snapshot.ApprovedReportHash;
            case ApprovalColumn: return snapshot.ApprovalId;
            case TriggerPolicyColumn: return snapshot.TriggerPolicy;
            case TriggerPolicyHashColumn: return snapshot.TriggerPolicyHash;
            case BaselinedCountColumn: return Normalize(snapshot.BaselinedCount);
            case WillRaiseCountColumn: return Normalize(snapshot.WillRaiseCount);
        }

        if (snapshot.Extra.TryGetValue(column, out var extra))
        {
            return extra;
        }

        known = false;
        return null;
    }

    /// <summary>One comparable form of a stored or supplied value: choices as option values, lookups as ids, integers as long, nulls as null.</summary>
    private static object? Normalize(object? value) => value switch
    {
        null or DBNull => null,
        OptionSetValue option => (long)option.Value,
        EntityReference reference => reference.Id,
        int or short or byte or long or uint or ushort => Convert.ToInt64(value, CultureInfo.InvariantCulture),
        _ => value,
    };

    /// <summary>A stored or supplied value of <paramref name="column"/> in its comparable form (<see cref="Normalize"/>). A fallback team
    /// column that holds anything but a reference to a record of its own table is the empty id: it is not empty, and equals no record.</summary>
    private static object? Comparable(string column, object? value) => column switch
    {
        FallbackTeamColumn or ApprovedFallbackTeamColumn => ReferenceTo(TeamTable, value),
        FallbackTeamByColumn => ReferenceTo(PersonTable, value),
        _ => Normalize(value),
    };

    private static Guid? ReferenceTo(string table, object? value) => value switch
    {
        null or DBNull => null,
        EntityReference reference when string.Equals(reference.LogicalName, table, StringComparison.OrdinalIgnoreCase) => reference.Id,
        _ => Guid.Empty,
    };

    private static void ValidateInputs(
        ImportBatchStatus target, string? failureCode, IReadOnlyDictionary<string, object>? fields, Guid? actingPersonId)
    {
        if (!Enum.IsDefined(target))
        {
            throw new ArgumentOutOfRangeException(nameof(target), "Not an onboarding batch status.");
        }

        if (target == ImportBatchStatus.Staged)
        {
            throw new ArgumentException($"A batch is moved to Staged by {nameof(StageForStartAsync)} or {nameof(StageForRunAsync)} only.", nameof(target));
        }

        if (target == ImportBatchStatus.Failed)
        {
            if (string.IsNullOrWhiteSpace(failureCode) || failureCode.Length > MaxFailureCodeLength)
            {
                throw new ArgumentException(
                    $"A move to Failed needs a stable failure code of 1 to {MaxFailureCodeLength} characters.", nameof(failureCode));
            }
        }
        else if (failureCode is not null)
        {
            throw new ArgumentException("A failure code goes only with a move to Failed.", nameof(failureCode));
        }

        if (fields is not null)
        {
            // An allow-list, not a deny-list: only a column some move accepts from a caller passes here (case-insensitive), so the
            // status, its time, the failure code, the owner, the policy request, the chosen fallback team and every person column are
            // refused before any I/O.
            if (fields.Keys.FirstOrDefault(column => !CallerColumns.Contains(column)) is { } refused)
            {
                throw new ArgumentException($"The column {refused} is never supplied to a status move.", nameof(fields));
            }

            if (fields.Keys.Count() != fields.Keys.Distinct(StringComparer.OrdinalIgnoreCase).Count())
            {
                throw new ArgumentException("A column is supplied twice, in different casings.", nameof(fields));
            }
        }

        if (actingPersonId is null && PersonColumnFor(target) is not null)
        {
            // Released and Rolled back record who made the move; without the person the earlier one would stay on the row.
            throw new ArgumentException($"A move to {target} records the acting person; it is required.", nameof(actingPersonId));
        }

        if (actingPersonId is { } person)
        {
            if (person == Guid.Empty)
            {
                throw new ArgumentException("The acting person is the empty id.", nameof(actingPersonId));
            }

            if (PersonColumnFor(target) is null)
            {
                throw new ArgumentException($"A move to {target} records no person.", nameof(actingPersonId));
            }
        }
    }

    /// <summary>
    /// The id of the batch <paramref name="name"/> of customer <paramref name="customerId"/> (task 048): a name-based Guid (SHA-256,
    /// version 5 layout, as <see cref="ImportBatchStageRuns.RunIdFor"/>), so a repeated create names the same row. Ordinal: the caller
    /// validates both values first (a customer id is lowercase by its standard; the name is compared as written).
    /// </summary>
    public static Guid BatchIdFor(string customerId, string name)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(customerId);
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        var hash = SHA256.HashData(Encoding.UTF8.GetBytes($"onboarding-batch|{customerId}|{name}"));
        var bytes = hash.AsSpan(0, 16).ToArray();
        bytes[7] = (byte)((bytes[7] & 0x0F) | 0x50); // version 5 (name-based) in the Guid byte layout
        bytes[8] = (byte)((bytes[8] & 0x3F) | 0x80); // RFC 4122 variant
        return new Guid(bytes);
    }

    /// <summary>
    /// The statuses in which the trigger policy request may be changed (D-ON-23 §1; task 048, uac-r2 ruling 2026-12-09 condition 4):
    /// Draft and Staged only. A Validated batch is refused: the operator re-stages it first, so no change ever lands after validation.
    /// </summary>
    public static bool AcceptsTriggerPolicyRequest(ImportBatchStatus? status) =>
        status is ImportBatchStatus.Draft or ImportBatchStatus.Staged;

    /// <summary>
    /// Stores the operator's trigger policy request (<see cref="TriggerPolicyRequestColumn"/>, the one writer of that column; task 048)
    /// in ONE conditional update on the row version <paramref name="snapshot"/> was read at, together with the acting person as
    /// <see cref="TriggerPolicyRequestedByColumn"/> (uac-r2 ruling F1(A), 2026-12-09). That column is written only here and at create, never
    /// by a stage start, so four-eyes bars the request's author however often the batch is staged afterwards. The request REPLACES the
    /// stored one whole (nothing of an earlier request survives), so only the last writer needs barring:
    /// <list type="bullet">
    /// <item>Draft: only the batch's creator (<see cref="CreatedByPersonColumn"/>) may write it; anyone else, or an unknown creator, is
    /// <see cref="ImportBatchTransitionOutcome.PersonNotPermitted"/>.</item>
    /// <item>Staged: anyone the route lets through. The batch stays Staged and needs a validation run before it can be approved.</item>
    /// <item>Every other status is <see cref="ImportBatchTransitionOutcome.WrongState"/>.</item>
    /// </list>
    /// <see cref="StagedByColumn"/> is NOT written here: the stage start (task 042) is its only writer.
    /// A request equal (ordinal) to the stored one is a <see cref="ImportBatchTransitionOutcome.NoOp"/> (it changes no content, so it records
    /// no person). A lost race is <see cref="ImportBatchTransitionOutcome.Changed"/>, never a partial write. Never writes the expanded
    /// policy (the job's, at validate) nor its hash (the approval's).
    /// </summary>
    /// <param name="snapshot">The batch as read, with <see cref="TriggerPolicyRequestColumn"/> and <see cref="CreatedByPersonColumn"/> among
    /// its extra columns.</param>
    /// <param name="requestJson">The canonical request (the caller validates it); at most <see cref="MaxTriggerPolicyRequestLength"/>.</param>
    /// <param name="actingPersonId">The caller's systemuser id, from their own token.</param>
    /// <param name="ct">Cancellation.</param>
    public virtual async Task<ImportBatchTransitionResult> SetTriggerPolicyRequestAsync(
        ImportBatchSnapshot snapshot, string requestJson, Guid actingPersonId, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        ArgumentException.ThrowIfNullOrWhiteSpace(requestJson);
        if (requestJson.Length > MaxTriggerPolicyRequestLength)
        {
            throw new ArgumentException($"A trigger policy request is at most {MaxTriggerPolicyRequestLength} characters.", nameof(requestJson));
        }

        if (actingPersonId == Guid.Empty)
        {
            throw new ArgumentException("The request records the acting person; it is required.", nameof(actingPersonId));
        }

        if (!snapshot.Extra.TryGetValue(TriggerPolicyRequestColumn, out var stored))
        {
            throw new ArgumentException($"The snapshot was read without {TriggerPolicyRequestColumn}; the request is never compared unread.", nameof(snapshot));
        }

        if (!snapshot.Extra.TryGetValue(CreatedByPersonColumn, out var created))
        {
            throw new ArgumentException($"The snapshot was read without {CreatedByPersonColumn}; a Draft request is never written unchecked.", nameof(snapshot));
        }

        var from = snapshot.Status;
        var target = from ?? ImportBatchStatus.Draft;
        if (!AcceptsTriggerPolicyRequest(from))
        {
            _logger.LogInformation("Import batch {BatchId}: the trigger policy request is not changed in status {Status}", snapshot.Id, from);
            return new ImportBatchTransitionResult(ImportBatchTransitionOutcome.WrongState, from, target);
        }

        if (from == ImportBatchStatus.Draft && !(created is Guid creator && creator != Guid.Empty && creator == actingPersonId))
        {
            _logger.LogInformation("Import batch {BatchId}: a Draft batch's trigger policy request is its creator's; not stored", snapshot.Id);
            return new ImportBatchTransitionResult(ImportBatchTransitionOutcome.PersonNotPermitted, from, target);
        }

        if (string.Equals(stored as string, requestJson, StringComparison.Ordinal))
        {
            return new ImportBatchTransitionResult(ImportBatchTransitionOutcome.NoOp, from, from!.Value);
        }

        if (string.IsNullOrWhiteSpace(snapshot.RowVersion))
        {
            throw new InvalidOperationException(
                $"Import batch {snapshot.Id}: no row version was read; the trigger policy request is never written unconditionally.");
        }

        var write = new Dictionary<string, object>(StringComparer.Ordinal)
        {
            [TriggerPolicyRequestColumn] = requestJson,
            [TriggerPolicyRequestedByColumn] = new EntityReference(PersonTable, actingPersonId),
        };

        try
        {
            await _entities.UpdateIfRowVersionMatchesAsync(EntityName, snapshot.Id, snapshot.RowVersion, write, ct).ConfigureAwait(false);
        }
        catch (System.Data.DBConcurrencyException)
        {
            _logger.LogInformation("Import batch {BatchId}: changed since it was read; the trigger policy request was not stored", snapshot.Id);
            return new ImportBatchTransitionResult(ImportBatchTransitionOutcome.Changed, from, target);
        }

        _logger.LogInformation("Import batch {BatchId}: trigger policy request stored ({From} to {Target})", snapshot.Id, from, target);
        return new ImportBatchTransitionResult(ImportBatchTransitionOutcome.Applied, from, target);
    }

    /// <summary>
    /// Stores the batch's fallback team (task 035) and who chose it, in ONE update on the row version <paramref name="snapshot"/> was read
    /// at. The one writer of <see cref="FallbackTeamColumn"/> and <see cref="FallbackTeamByColumn"/>. Clearing the team is a choice too and
    /// records the person who cleared it.
    /// </summary>
    /// <param name="snapshot">The batch as read, with <see cref="FallbackTeamColumn"/> among its extra columns. An empty column is taken as
    /// "no team": the caller has proven its read of it.</param>
    /// <param name="teamId">The team, which the caller has checked; null clears it. The empty id is refused.</param>
    /// <param name="chosenBy">The caller's systemuser id, from their own token.</param>
    /// <param name="ct">Cancellation.</param>
    /// <returns><see cref="ImportBatchTransitionOutcome.WrongState"/> unless the batch is Staged;
    /// <see cref="ImportBatchTransitionOutcome.NoOp"/> for the stored value again, which keeps the recorded person;
    /// <see cref="ImportBatchTransitionOutcome.Changed"/> for a lost race.</returns>
    /// <remarks>Component justification (CLAUDE.md §11): Existing: <see cref="SetTriggerPolicyRequestAsync"/>. Extension: it writes another
    /// column under another status rule. Cost of doing nothing: no writer stores the team with the person four-eyes bars.</remarks>
    public virtual async Task<ImportBatchTransitionResult> SetFallbackTeamAsync(
        ImportBatchSnapshot snapshot, Guid? teamId, Guid chosenBy, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        if (chosenBy == Guid.Empty)
        {
            throw new ArgumentException("The choice records the acting person; it is required.", nameof(chosenBy));
        }

        if (teamId == Guid.Empty)
        {
            throw new ArgumentException("The team is the empty id; null clears the team.", nameof(teamId));
        }

        if (!snapshot.Extra.ContainsKey(FallbackTeamColumn))
        {
            throw new ArgumentException($"The snapshot was read without {FallbackTeamColumn}; the team is never compared unread.", nameof(snapshot));
        }

        var from = snapshot.Status;
        if (from != ImportBatchStatus.Staged)
        {
            _logger.LogInformation("Import batch {BatchId}: the fallback team is not changed in status {Status}", snapshot.Id, from);
            return new ImportBatchTransitionResult(ImportBatchTransitionOutcome.WrongState, from, ImportBatchStatus.Staged);
        }

        if (snapshot.FallbackTeamId == teamId)
        {
            return new ImportBatchTransitionResult(ImportBatchTransitionOutcome.NoOp, from, ImportBatchStatus.Staged);
        }

        if (string.IsNullOrWhiteSpace(snapshot.RowVersion))
        {
            throw new InvalidOperationException(
                $"Import batch {snapshot.Id}: no row version was read; the fallback team is never written unconditionally.");
        }

        var write = new Dictionary<string, object>(StringComparer.Ordinal)
        {
            [FallbackTeamColumn] = teamId is { } team ? new EntityReference(TeamTable, team) : DBNull.Value,
            [FallbackTeamByColumn] = new EntityReference(PersonTable, chosenBy),
        };

        try
        {
            await _entities.UpdateIfRowVersionMatchesAsync(EntityName, snapshot.Id, snapshot.RowVersion, write, ct).ConfigureAwait(false);
        }
        catch (System.Data.DBConcurrencyException)
        {
            _logger.LogInformation("Import batch {BatchId}: changed since it was read; the fallback team was not stored", snapshot.Id);
            return new ImportBatchTransitionResult(ImportBatchTransitionOutcome.Changed, from, ImportBatchStatus.Staged);
        }

        _logger.LogInformation("Import batch {BatchId}: fallback team {Change}", snapshot.Id, teamId is null ? "cleared" : "stored");
        return new ImportBatchTransitionResult(ImportBatchTransitionOutcome.Applied, from, ImportBatchStatus.Staged);
    }

    /// <summary>
    /// Stores what a baseline pass counted: N, M and the time, in ONE update on the row version <paramref name="snapshot"/> was read at, which
    /// must be the version the pass counted for. Besides the move into Baselining, which clears them, the one writer of the three columns. The
    /// batch stays in Baselining.
    /// </summary>
    /// <param name="snapshot">The batch as read.</param>
    /// <param name="baselined">N (<see cref="BaselinedCountColumn"/>).</param>
    /// <param name="willRaise">M (<see cref="WillRaiseCountColumn"/>).</param>
    /// <param name="ct">Cancellation.</param>
    /// <returns><see cref="ImportBatchTransitionOutcome.WrongState"/> unless the batch is Baselining;
    /// <see cref="ImportBatchTransitionOutcome.Changed"/> for a lost race. Nothing is stored then.</returns>
    /// <remarks>Component justification (CLAUDE.md §11): Existing: <see cref="SetFallbackTeamAsync"/>. Extension: it writes other columns under
    /// another status rule, and no status move takes these. Cost of doing nothing: a release has no counts to confirm.</remarks>
    public virtual async Task<ImportBatchTransitionResult> RecordBaselinePassAsync(
        ImportBatchSnapshot snapshot, int baselined, int willRaise, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        ArgumentOutOfRangeException.ThrowIfNegative(baselined);
        ArgumentOutOfRangeException.ThrowIfNegative(willRaise);

        var from = snapshot.Status;
        if (from != ImportBatchStatus.Baselining)
        {
            _logger.LogInformation("Import batch {BatchId}: a baseline pass is not recorded in status {Status}", snapshot.Id, from);
            return new ImportBatchTransitionResult(ImportBatchTransitionOutcome.WrongState, from, ImportBatchStatus.Baselining);
        }

        if (string.IsNullOrWhiteSpace(snapshot.RowVersion))
        {
            throw new InvalidOperationException(
                $"Import batch {snapshot.Id}: no row version was read; a baseline pass is never recorded unconditionally.");
        }

        var write = new Dictionary<string, object>(StringComparer.Ordinal)
        {
            [BaselinedCountColumn] = baselined,
            [WillRaiseCountColumn] = willRaise,
            [BaselinePassCompletedOnColumn] = WholeSeconds(_time.GetUtcNow().UtcDateTime)!.Value,
        };

        try
        {
            await _entities.UpdateIfRowVersionMatchesAsync(EntityName, snapshot.Id, snapshot.RowVersion, write, ct).ConfigureAwait(false);
        }
        catch (System.Data.DBConcurrencyException)
        {
            _logger.LogInformation("Import batch {BatchId}: changed since it was counted; the baseline pass was not recorded", snapshot.Id);
            return new ImportBatchTransitionResult(ImportBatchTransitionOutcome.Changed, from, ImportBatchStatus.Baselining);
        }

        _logger.LogInformation("Import batch {BatchId}: baseline pass recorded (N={Baselined}, M={WillRaise})", snapshot.Id, baselined, willRaise);
        return new ImportBatchTransitionResult(ImportBatchTransitionOutcome.Applied, from, ImportBatchStatus.Baselining);
    }

    /// <summary>
    /// <see cref="IsRecordNotFound"/> for the BFF's batch reads (task 048: the operate capability's ownership read), so "does not exist"
    /// is decided by one test, not a second copy.
    /// </summary>
    public static bool IsRecordNotFoundFault(Exception ex) => IsRecordNotFound(ex);

    /// <summary>True for Dataverse's ObjectDoesNotExist fault, or an exception wrapping it. A timeout or an authorization fault is not "not found".</summary>
    internal static bool IsRecordNotFound(Exception ex)
    {
        for (var current = ex; current is not null; current = current.InnerException)
        {
            if (current is FaultException<OrganizationServiceFault> fault && fault.Detail?.ErrorCode == ObjectDoesNotExistErrorCode)
            {
                return true;
            }
        }

        return false;
    }
}
