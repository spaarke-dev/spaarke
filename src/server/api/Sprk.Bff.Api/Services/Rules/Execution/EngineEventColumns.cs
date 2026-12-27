using Microsoft.Xrm.Sdk;
using NodaTime;
using NodaTime.TimeZones;
using Spaarke.Rules;

namespace Sprk.Bff.Api.Services.Rules.Execution;

/// <summary>
/// The engine's columns on <c>sprk_event</c> (spaarke-rules-engine-r1 task 300 schema, task 305 invariants; FR-14): the one place the BFF
/// names them. <see cref="WriterOnly"/> is the set <c>RecordTableRule.WriterOnlyColumns</c> of <c>sprk_event</c> refuses, so every generic
/// writer (the Update Record node, a playbook's output mapping, the action seam, the chat tools, the field-mapping push, the browser child
/// routes, the record-creation service) refuses a payload naming one; only <see cref="EngineEventWriter"/> writes them. <see cref="WriterOnly"/>
/// has a shared copy, <c>RecordColumnSets.EventWriterOnlyColumns</c> (<c>Spaarke.Dataverse</c>, added by PR #4380), which <c>RecordTableRules</c>
/// now registers as the rule's <c>WriterOnlyColumns</c>; <c>R1TableColumnPoliciesTests.TheEventWriterOnlySet_EqualsEngineEventColumns</c> pins the
/// two equal, so a stamp added to one side only fails there.
/// </summary>
/// <remarks>
/// <para><b>Decided here (task 300's open item).</b> <c>sprk_completionoutcome</c>, <c>sprk_intakechannel</c> and <c>sprk_confidenceband</c>
/// are writer-only too: a completion outcome is written by the engine's close (403) and closure routes (409), and the two intake columns by
/// the intake gate (500), all through <see cref="EngineEventWriter"/>. No person route writes them, so no route is lost.</para>
/// <para><b>Engine origin.</b> <c>sprk_source</c> = <see cref="EngineSourceValue"/> is set only by the engine route. The column itself is
/// fixed after create on every BFF update path (<c>RecordTableRule.FixedAfterCreateColumns</c>) and mapping-protected; a reader of
/// "is this an engine Task" asks <see cref="IsEngineStamped"/>, which also needs the writer-only stamps, so an origin of 5 alone
/// grants nothing.</para>
/// </remarks>
internal static class EngineEventColumns
{
    /// <summary>The table.</summary>
    internal const string Table = "sprk_event";

    /// <summary>The event's origin choice (0 User, 1 System, 2 Workflow, 3 External, 4 Migration (onboarding), 5 Engine).</summary>
    internal const string Source = Spaarke.Dataverse.Invariants.RecordColumnSets.EventSourceColumn;

    /// <summary><c>sprk_source</c> Engine (task 300; never 4, which is onboarding's Migration).</summary>
    internal const int EngineSourceValue = 5;

    /// <summary>The statutory bar (Date Only). Path A (ontology D-27 / D-63, spec ADR Tensions row 3): the engine writes it only through
    /// <c>EngineEventWriter</c>; the user due-date route never names it. A generic person writer can still set it as a manual value (owner question Q-305-2).</summary>
    internal const string FinalDueDate = "sprk_finalduedate";

    /// <summary>The base date (Date Only): a system Action's own date at create (task 403), and an allow-listed <c>UpdateField</c> column of the engine route (task 404; anchor-date recalculation, task 413).</summary>
    internal const string BaseDate = "sprk_basedate";

    // ── Provenance stamps ──
    internal const string RuleKey = "sprk_rulekey";
    internal const string RuleVersion = "sprk_ruleversion";
    internal const string ReleaseId = "sprk_releaseid";
    internal const string ContentHash = "sprk_contenthash";
    internal const string EngineVersion = "sprk_engineversion";
    internal const string CalendarVersion = "sprk_calendarversion";
    internal const string SourceAction = "sprk_sourceaction";
    internal const string RunId = "sprk_runid";
    internal const string FieldProvenance = "sprk_fieldprovenance";

    /// <summary>
    /// Task 411-pre (owner 2026-12-14; task 411 design decision 1): the IANA zone id of the office calendar an engine Task was created under
    /// (text, <see cref="OfficeTimeZoneMaxLength"/>). Writer-only on BFF paths: only the engine stamps it at create. The miss sweep (task 411)
    /// reads it only through <see cref="ReadOfficeTimeZone"/>, which trusts it only on a verified engine row (task 405h:
    /// <see cref="EngineRowSeal.Verify"/>). An identity stamp: set at create and never rewritten.
    /// </summary>
    internal const string OfficeTimeZone = "sprk_officetimezone";

    /// <summary>
    /// Task 411c R3 (owner decision 2026-12-15; uac-r2 rulings A and C): the engine's own lookup from an engine row to the right it is about
    /// (<c>sprk_ipright</c>; task 411c S1 schema, <c>scripts/rules/Deploy-RulesEventSchema.ps1</c>). Set once, at create, by
    /// <see cref="EngineEventCreator.BodyOf"/> only (an empty right throws there); an identity stamp, so no engine update rewrites it, and
    /// writer-only, so no BFF generic writer names it. Never a filing, ownership, family or membership edge: the row stays filed under its
    /// source Action and the right is read, never followed (ArchTest <c>EngineRightStampGuardTests</c>). Never <c>sprk_regardingipright</c>,
    /// which people write and which follows a re-file. Read only through <see cref="ReadEngineRight"/>, which trusts it only on a verified engine
    /// row (task 405h: <see cref="EngineRowSeal.Verify"/>). Recalculation refuses a Task whose right is not its Action's trusted run right
    /// (<c>rules.recalc.task_engine_right_mismatch</c>), as the completion enqueuer and the evaluate job refuse a right that differs from the Task's
    /// or the Action's; a refused write is logged and counted, never silently made under another right.
    /// </summary>
    internal const string EngineRight = "sprk_engineright";

    /// <summary>The table <see cref="EngineRight"/> targets (the IP module's right).</summary>
    internal const string EngineRightTable = "sprk_ipright";

    /// <summary>
    /// Task 405h: the seal over the row's id and its stamps (text 100, field-secured: only this application reads or writes it). The creator writes it in the
    /// one create and <see cref="EngineEventWriter"/> in the conditional write that changes a stamp; everything else only asks <see cref="EngineRowSeal"/>
    /// whether it matches. Selected only through <see cref="EngineRowSeal.ReadColumns"/>, never in a read as a person (ArchTest
    /// <c>EngineRowSealGuardTests</c>), and never logged or returned.
    /// </summary>
    internal const string EngineSeal = "sprk_engineseal";

    // ── Block ──
    internal const string BlockId = "sprk_blockid";
    internal const string MemberKey = "sprk_memberkey";
    internal const string ClosureGroup = "sprk_closuregroup";
    internal const string FamilyStatus = "sprk_familystatus";

    // ── Outcome, claim and intake ──
    internal const string CompletionOutcome = "sprk_completionoutcome";
    internal const string IntentKey = "sprk_intentkey";
    internal const string IntakeChannel = "sprk_intakechannel";
    internal const string ConfidenceBand = "sprk_confidenceband";
    internal const string CandidateId = "sprk_candidateid";
    internal const string SourceDocument = "sprk_sourcedocument";
    internal const string ConfirmationState = "sprk_confirmationstate";

    /// <summary>
    /// The docket candidate as JSON (task 500b-1; Memo, 100,000 = <c>CandidatePayload.MaxLength</c>), the extracted fact values among it. Field-secured
    /// (task 500b): only this application reads and writes it. Writer-only like the other intake columns (task 305): only the intake gate's store
    /// (<c>Execution/Intake</c>) writes it.
    /// </summary>
    internal const string CandidatePayload = "sprk_candidatepayload";

    /// <summary>
    /// Whether the candidate in <see cref="CandidatePayload"/> is finished (task 500b; Yes/No, field-secured like the payload). No at the create, Yes in the
    /// update that stores the finished payload, never No again; an empty one says "not finished". The payload decides: a row where the two differ is refused
    /// (<c>CandidateRow.Check</c>). The list of open candidates leaves out the rows where it is Yes.
    /// </summary>
    internal const string CandidateFinished = "sprk_candidatefinished";

    /// <summary>Text lengths of the stamp columns (task 300 script): a longer value would be refused by Dataverse after the read.</summary>
    internal const int RuleKeyMaxLength = 200;
    internal const int VersionMaxLength = 50;
    internal const int ReleaseIdMaxLength = 100;
    internal const int ContentHashMaxLength = 100;

    /// <summary>
    /// The width of <see cref="OfficeTimeZone"/> (task 411-pre script): the calendar loader's own limit on a calendar's <c>timeZone</c>
    /// (<c>CalendarLoader.ReadTimeZone</c>, 1 to 64), so every zone a release can carry fits; the longest IANA id is 32 characters.
    /// </summary>
    internal const int OfficeTimeZoneMaxLength = 64;

    /// <summary>
    /// Task 411-pre: why <see cref="ReadOfficeTimeZone"/> gave no zone. Stable codes for a counted diagnostic; never the stored value. This one:
    /// the row is not an engine Task this application created for nobody.
    /// </summary>
    internal const string OfficeZoneNotEngineTaskCode = "office_zone.not_engine_task";

    /// <summary>The row is an engine Task and carries no zone (a Task created before the column, or one whose zone was unknown at create).</summary>
    internal const string OfficeZoneMissingCode = "office_zone.missing";

    /// <summary>The stored value is not shaped as a zone id: too long, padded, or holding a character no IANA id has.</summary>
    internal const string OfficeZoneInvalidCode = "office_zone.invalid";

    /// <summary>The stored value is shaped as a zone id but is not one of the pinned TZDB (<see cref="PinnedTimeZoneData"/>).</summary>
    internal const string OfficeZoneUnknownCode = "office_zone.unknown";

    /// <summary>
    /// Task 411c R3: why <see cref="ReadEngineRight"/> gave no right. Stable codes for a counted diagnostic; ids only. This one: the row is not
    /// an engine row this application created for nobody (uac-r2 K3), so its stamp is not trusted.
    /// </summary>
    internal const string EngineRightNotEngineRowCode = "engine_right.not_engine_row";

    /// <summary>The row is a trusted engine row and carries no <see cref="EngineRight"/> (never another lookup in its place).</summary>
    internal const string EngineRightMissingCode = "engine_right.missing";

    /// <summary>
    /// Every column only the engine route writes (task 300's list plus the three decided above, plus task 500b's candidate payload and finished marker, task
    /// 411-pre's office zone, task 411c's engine right and task 405h's seal). Lower case, as <c>SecureRootInheritance.NormalizeColumn</c> compares them.
    /// </summary>
    internal static readonly IReadOnlyList<string> WriterOnly =
    [
        RuleKey, RuleVersion, ReleaseId, ContentHash, EngineVersion, CalendarVersion, SourceAction, RunId, FieldProvenance, OfficeTimeZone,
        EngineRight, EngineSeal,
        BlockId, MemberKey, ClosureGroup, FamilyStatus,
        IntentKey, CandidateId, SourceDocument, ConfirmationState,
        CompletionOutcome, IntakeChannel, ConfidenceBand, CandidatePayload, CandidateFinished,
    ];

    /// <summary>The stamps every engine write must carry (FR-14: "an engine write without rule key, rule version, release and content hash fails").</summary>
    internal static readonly IReadOnlyList<string> RequiredStamps = [RuleKey, RuleVersion, ReleaseId, ContentHash];

    /// <summary>
    /// The identity stamps: set by the engine at create and never changed afterwards, not even by the engine (the intent key holds the
    /// executor's atomic claim as an alternate key; the rule key, block id and member key say which rule and family member the row is; task
    /// 411c: the engine right says which right, frozen at create, so a re-file never moves an engine row; task 405h: the source Action, the
    /// closure group and the office zone never change either).
    /// </summary>
    internal static readonly IReadOnlyList<string> IdentityStamps =
        [RuleKey, IntentKey, BlockId, MemberKey, EngineRight, SourceAction, ClosureGroup, OfficeTimeZone];

    /// <summary>
    /// Whether a stored row is an engine Task: origin Engine AND every required stamp present. Only the engine route writes the stamps,
    /// so an origin of 5 set some other way is not enough. A row read without the columns answers <see langword="false"/> (fail closed). A
    /// shape test: it never decides on its own that a row is trusted (task 405h: <see cref="EngineRowSeal.Verify"/> does).
    /// </summary>
    internal static bool IsEngineStamped(Entity row)
    {
        ArgumentNullException.ThrowIfNull(row);
        return row.GetAttributeValue<OptionSetValue>(Source)?.Value == EngineSourceValue
               && RequiredStamps.All(column => row.GetAttributeValue<string>(column) is { Length: > 0 } value && !string.IsNullOrWhiteSpace(value));
    }

    /// <summary>
    /// Task 411-pre (for the miss sweep, task 411; uac-r2 condition 2026-12-11): the office zone of a stored engine Task, or no zone and why.
    /// Only a verified row (task 405h: <see cref="EngineRowSeal.Verify"/>; the read selects <see cref="EngineRowSeal.ReadColumns"/>) is read: one
    /// that is not an engine row this application created for nobody is <see cref="OfficeZoneNotEngineTaskCode"/>, and one whose seal is missing or
    /// different is <see cref="Core.ExecutorCodes.SealRefused"/>. The value is taken exactly as stored (no trim, no case fold) and must be a zone id of the pinned TZDB. It fails closed: an empty, malformed
    /// or unknown id gives no zone with a reason code, and NEVER UTC or the server's zone in its place; the caller skips the row and counts the
    /// code.
    /// </summary>
    /// <remarks>
    /// <para><b>Component justification (CLAUDE.md section 11).</b> (1) Existing: <see cref="IsEngineStamped"/> (is this an engine Task) and
    /// <c>CalendarLoader.ReadTimeZone</c> (a calendar file's zone, private to the content loader). (2) Extension: this sits beside
    /// <see cref="IsEngineStamped"/> and asks it first; the loader reads content JSON, not a Dataverse row, and reports through a content
    /// reader, so it cannot be reused for a row. (3) Cost of doing nothing: each reader of the column (task 411 first) would choose its own
    /// fallback for a bad value, and the uac-r2 condition (no UTC or server-zone fallback) would rest on each of them.</para>
    /// </remarks>
    internal static OfficeZoneRead ReadOfficeTimeZone(Entity row, Guid app)
    {
        ArgumentNullException.ThrowIfNull(row);
        var verdict = EngineRowSeal.Verify(row, app);
        if (verdict.Verified is not { } verified)
            return new OfficeZoneRead(null, verdict.IsSealReason ? Core.ExecutorCodes.SealRefused : OfficeZoneNotEngineTaskCode);

        var id = verified.OfficeTimeZone;
        if (string.IsNullOrEmpty(id))
            return new OfficeZoneRead(null, OfficeZoneMissingCode);
        if (ZoneIdProblem(id) is { } problem)
            return new OfficeZoneRead(null, problem);
        return new OfficeZoneRead(PinnedTimeZoneData.Zones.GetZoneOrNull(id), null);
    }

    /// <summary>
    /// Task 411c R3 (uac-r2 rulings A and C, 2026-12-15): the right a stored engine row is about, from its own <see cref="EngineRight"/>, or no
    /// right and why. Trusted only on a verified row (task 405h: <see cref="EngineRowSeal.Verify"/>; the read selects
    /// <see cref="EngineRightReadColumns"/>): one that is not an engine row this application created for nobody is
    /// <see cref="EngineRightNotEngineRowCode"/>, and one whose seal is missing or different is <see cref="Core.ExecutorCodes.SealRefused"/>. A trusted row with no stamp gives
    /// <see cref="EngineRightMissingCode"/>. It fails closed and NEVER falls back to <c>sprk_regardingipright</c> or any other lookup; the
    /// caller refuses with the code. The same read ReadOfficeTimeZone makes for the zone.
    /// </summary>
    internal static EngineRightRead ReadEngineRight(Entity row, Guid app)
    {
        ArgumentNullException.ThrowIfNull(row);
        var verdict = EngineRowSeal.Verify(row, app);
        if (verdict.Verified is not { } verified)
        {
            return verdict.IsSealReason
                ? new EngineRightRead(null, Core.ExecutorCodes.SealRefused, verdict.Reason)
                : new EngineRightRead(null, EngineRightNotEngineRowCode);
        }

        return verified.RightId is { } right && right != Guid.Empty
            ? new EngineRightRead(right, null)
            : new EngineRightRead(null, EngineRightMissingCode);
    }

    /// <summary>The columns <see cref="ReadEngineRight"/> reads: the check's own list (task 405h).</summary>
    internal static string[] EngineRightReadColumns => EngineRowSeal.ReadColumns;

    /// <summary>
    /// Task 405h: whether <paramref name="row"/>, as it is, still names the source Action and the right a caller was checked on (null: not asked). A
    /// comparison that only refuses: it says nothing about whether the row is verified, which the writer asks in the same read.
    /// </summary>
    internal static bool StillNames(Entity row, Guid? sourceAction, Guid? right)
    {
        ArgumentNullException.ThrowIfNull(row);
        return (sourceAction is null || row.GetAttributeValue<EntityReference>(SourceAction)?.Id == sourceAction)
               && (right is null || row.GetAttributeValue<EntityReference>(EngineRight)?.Id == right);
    }

    /// <summary>
    /// Task 411-pre: the ONE check of an office zone id, asked by the engine before it writes <see cref="OfficeTimeZone"/>
    /// (<c>EngineEventWriter.CreateStampColumns</c>, <c>PlanExecutor.OfficeZoneOf</c>) and by <see cref="ReadOfficeTimeZone"/> when it reads one:
    /// <see langword="null"/> for an exact id of the pinned TZDB (canonical or alias), else <see cref="OfficeZoneInvalidCode"/> (empty, too long,
    /// padded, a character no IANA id has) or <see cref="OfficeZoneUnknownCode"/> (well formed, not a pinned zone).
    /// </summary>
    internal static string? ZoneIdProblem(string? id)
    {
        if (string.IsNullOrEmpty(id) || id.Length > OfficeTimeZoneMaxLength || !id.All(IsZoneIdCharacter))
            return OfficeZoneInvalidCode;

        // An id of the pinned TZDB, canonical or alias. GetZoneOrNull alone would also accept a fixed-offset id ("UTC+01"), which is not an
        // IANA zone and no calendar can carry.
        return TzdbDateTimeZoneSource.Default.CanonicalIdMap.ContainsKey(id) && PinnedTimeZoneData.Zones.GetZoneOrNull(id) is not null
            ? null
            : OfficeZoneUnknownCode;
    }

    /// <summary>The characters of an IANA zone id: ASCII letters and digits, and <c>/ _ + -</c>.</summary>
    private static bool IsZoneIdCharacter(char c) => char.IsAsciiLetterOrDigit(c) || c is '/' or '_' or '+' or '-';
}

/// <summary>
/// Task 411-pre: what <see cref="EngineEventColumns.ReadOfficeTimeZone"/> read. Exactly one of <paramref name="Zone"/> and
/// <paramref name="ReasonCode"/> is set: a zone, or the stable code of why there is none.
/// </summary>
internal sealed record OfficeZoneRead(DateTimeZone? Zone, string? ReasonCode);

/// <summary>
/// Task 411c R3: what <see cref="EngineEventColumns.ReadEngineRight"/> read. Exactly one of <paramref name="RightId"/> and
/// <paramref name="ReasonCode"/> is set: the right, or the stable code of why there is none. <paramref name="SealReason"/> is the check's own reason, with
/// <see cref="Core.ExecutorCodes.SealRefused"/> only: the caller that refuses the row logs it (<see cref="EngineRowSeal.LogRefused"/>).
/// </summary>
internal sealed record EngineRightRead(Guid? RightId, string? ReasonCode, string? SealReason = null);
