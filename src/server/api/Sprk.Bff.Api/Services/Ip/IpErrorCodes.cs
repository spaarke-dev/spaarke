using Spaarke.Dataverse.Ip;

namespace Sprk.Bff.Api.Services.Ip;

/// <summary>
/// spaarke-ip-module-r1 task 021 (FR-07, ADR-019): the stable refusal and warning codes the IP write path returns, under their
/// BFF names. Task 029a moved the values to <see cref="IpRefusalCodes"/> (shared with onboarding's import, DEF-24); every constant
/// here only forwards to it, so a value is written once (pinned by <c>IpRuleCoreGuardTests</c>).
/// </summary>
/// <remarks>ADR-010: constants only; no DI registration.</remarks>
public static class IpErrorCodes
{
    /// <summary>The prefix every IP code carries.</summary>
    public const string Prefix = IpRefusalCodes.Prefix;

    // ── Identity and duplicates (FR-10; design §5.3, §8) ───────────────────────────────────────────────────────────────

    /// <summary>Another right holds the same office, IP type, identity number and identity discriminator. 409.</summary>
    public const string IdentityDuplicate = IpRefusalCodes.IdentityDuplicate;

    /// <summary>A family-member create matches an open member of the same family (design §8). Refused.</summary>
    public const string MemberDuplicateOpen = IpRefusalCodes.MemberDuplicateOpen;

    /// <summary>A family-member create may duplicate a member (design §8 v0.4.2). A WARNING: the create stands.</summary>
    public const string MemberPossibleDuplicate = IpRefusalCodes.MemberPossibleDuplicate;

    /// <summary>Task 036: a family-wizard member's office has more than one office-specific filing type for the action.</summary>
    public const string MemberFilingTypeAmbiguous = IpRefusalCodes.MemberFilingTypeAmbiguous;

    /// <summary>Task 036: a family-wizard request is malformed. 400.</summary>
    public const string WizardRequestInvalid = IpRefusalCodes.WizardRequestInvalid;

    /// <summary>Task 036: the family-wizard commit is not available yet (task 037). 501.</summary>
    public const string WizardCommitNotAvailable = IpRefusalCodes.WizardCommitNotAvailable;

    // ── Family (FR-09) ────────────────────────────────────────────────────────────────────────────────────────────────

    /// <summary>A right names no family (or a write would clear it). Every right belongs to exactly one family.</summary>
    public const string FamilyMissing = IpRefusalCodes.FamilyMissing;

    // ── Filing type (FR-08) ───────────────────────────────────────────────────────────────────────────────────────────

    /// <summary>The filing type is not valid at the right's office.</summary>
    public const string FilingTypeInvalidAtOffice = IpRefusalCodes.FilingTypeInvalidAtOffice;

    /// <summary>The filing type is a generic one (code <c>XX-</c>) at an office that has its own filing type for the same filing; the
    /// rules engine matches the office's own code, so a right saved with the generic one would get no engine deadlines. 400.
    /// Added by task 022 on the coordinator's instruction (2026-12-08).</summary>
    public const string FilingTypeGenericShadowed = IpRefusalCodes.FilingTypeGenericShadowed;

    /// <summary>The filing type belongs to another IP type than the right's.</summary>
    public const string IpTypeMismatch = IpRefusalCodes.IpTypeMismatch;

    /// <summary>The filing type needs a procedural parent and the right names none.</summary>
    public const string ParentMissing = IpRefusalCodes.ParentMissing;

    /// <summary>The procedural parent's filing type or IP type is not one the filing type allows.</summary>
    public const string ParentNotAllowed = IpRefusalCodes.ParentNotAllowed;

    /// <summary>A right would be filed under itself or under a right that is filed below it. 400.</summary>
    public const string ParentNotPossible = IpRefusalCodes.ParentNotPossible;

    /// <summary>A right would leave the family that names it as its first filing right. Nothing was written. 409.</summary>
    public const string FirstFilingOfFamily = IpRefusalCodes.FirstFilingOfFamily;

    /// <summary>The right chosen as a family's first filing right belongs to another family; said only of a right the person can read. Nothing was written. 400.</summary>
    public const string FirstFilingOtherFamily = IpRefusalCodes.FirstFilingOtherFamily;

    /// <summary>A right would get a second procedural parent (one hierarchical parent only).</summary>
    public const string SecondParent = IpRefusalCodes.SecondParent;

    /// <summary>A link type the filing type requires is missing (unless the right is Planned).</summary>
    public const string RequiredLinkMissing = IpRefusalCodes.RequiredLinkMissing;

    /// <summary>A fact the filing type requires is missing (unless the right is Planned).</summary>
    public const string RequiredFactMissing = IpRefusalCodes.RequiredFactMissing;

    // ── Links (FR-11) ─────────────────────────────────────────────────────────────────────────────────────────────────

    /// <summary>The link type does not apply to the right's IP type.</summary>
    public const string LinkTypeNotApplicable = IpRefusalCodes.LinkTypeNotApplicable;

    /// <summary>A link names neither a target right nor a complete outside reference.</summary>
    public const string LinkTargetIncomplete = IpRefusalCodes.LinkTargetIncomplete;

    /// <summary>A link from a right to itself.</summary>
    public const string SelfLink = IpRefusalCodes.SelfLink;

    // ── Parties (FR-13) ───────────────────────────────────────────────────────────────────────────────────────────────

    /// <summary>A party row names a target that is not a right or family of the module, or names both or neither.</summary>
    public const string PartyRowTargetInvalid = IpRefusalCodes.PartyRowTargetInvalid;

    /// <summary>Two inventors of one right hold the same order.</summary>
    public const string InventorOrderDuplicate = IpRefusalCodes.InventorOrderDuplicate;

    /// <summary>An ownership share outside 0 to 100, or shares that exceed 100 together.</summary>
    public const string ShareOutOfRange = IpRefusalCodes.ShareOutOfRange;

    /// <summary>An end date before its start date.</summary>
    public const string DateRangeInvalid = IpRefusalCodes.DateRangeInvalid;

    // ── Status (FR-14, FR-06) ─────────────────────────────────────────────────────────────────────────────────────────

    /// <summary>A write names the lifecycle, which is derived from the stage and never written directly.</summary>
    public const string LifecycleWrittenDirectly = IpRefusalCodes.LifecycleWrittenDirectly;

    /// <summary>A close with no closed reason.</summary>
    public const string CloseWithoutReason = IpRefusalCodes.CloseWithoutReason;

    /// <summary>A closed reason on a right whose stage is not a closing one: the reason would describe a close that did not happen.
    /// 400. Added by task 023 (the second half of FR-14's "closing needs a closed reason").</summary>
    public const string ClosedReasonWithoutClose = IpRefusalCodes.ClosedReasonWithoutClose;

    /// <summary>The stage belongs to another IP type than the right's (a stage row is per IP type, FR-06). 400. Added by task 023.</summary>
    public const string StageIpTypeMismatch = IpRefusalCodes.StageIpTypeMismatch;

    // ── Reference data (FR-04) ────────────────────────────────────────────────────────────────────────────────────────

    /// <summary>A create of an IP reference row (filing type, link type, stage, closed reason), or a change to a column of one
    /// that only Spaarke maintains.</summary>
    public const string ReferenceRowProtected = IpRefusalCodes.ReferenceRowProtected;

    // ── Classes and designs (FR-12) ───────────────────────────────────────────────────────────────────────────────────

    /// <summary>A second class row on a right at a one-class-per-application office.</summary>
    public const string SingleClassExceeded = IpRefusalCodes.SingleClassExceeded;

    /// <summary>A second design item on a right at a one-design-per-application office.</summary>
    public const string SingleDesignExceeded = IpRefusalCodes.SingleDesignExceeded;

    // ── Numbers (FR-15) ───────────────────────────────────────────────────────────────────────────────────────────────

    /// <summary>A reference number another family or right already holds.</summary>
    public const string NumberCollision = IpRefusalCodes.NumberCollision;

    // ── Renewals (FR-21) ──────────────────────────────────────────────────────────────────────────────────────────────

    /// <summary>A renewal column that only the rules engine's schedule writes.</summary>
    public const string RenewalColumnNotUserEditable = IpRefusalCodes.RenewalColumnNotUserEditable;

    /// <summary>A renewal decision on a period that is not open.</summary>
    public const string RenewalPeriodNotOpen = IpRefusalCodes.RenewalPeriodNotOpen;

    // ── The write path's own (task 021) ───────────────────────────────────────────────────────────────────────────────

    /// <summary>An IP check could not decide (a read it needed failed): nothing was written (fail closed). 500.</summary>
    public const string CheckFailed = IpRefusalCodes.CheckFailed;

    /// <summary>A change was sent and its outcome is not known: it MAY already be saved. Reload the record to see it before trying again. The status is the
    /// route's own (500 or 503). An answer that says nothing was changed never carries this code.</summary>
    public const string SaveNotConfirmed = IpRefusalCodes.SaveNotConfirmed;

    /// <summary>A change of a right's filing date, parent or filing type can't be recorded for the follow-up, because the application's own records have
    /// no owner team here, or more than one. Nothing was written. 503.</summary>
    public const string ChangeNotAvailable = IpRefusalCodes.ChangeNotAvailable;

    /// <summary>A stored filing date of a PCT application or a European patent can't be replaced or cleared in this environment now; a first date can be set.
    /// Nothing was written. 503.</summary>
    public const string PctFilingDateNotAvailable = IpRefusalCodes.PctFilingDateNotAvailable;

    /// <summary>A key-field change names a column the change operation does not take, or a value of the wrong shape. 400.</summary>
    public const string KeyChangeInvalid = IpRefusalCodes.KeyChangeInvalid;

    /// <summary>The record changed between the key-field change's read and its write: nothing was written. 409.</summary>
    public const string ChangeConflict = IpRefusalCodes.ChangeConflict;

    /// <summary>The record does not exist or the caller cannot see it (one uniform answer). 404.</summary>
    public const string RecordNotFound = IpRefusalCodes.RecordNotFound;

    /// <summary>Task 062 (owner decision 2026-12-17): a routine move out of Planned, or a create straight into an active stage
    /// (<see cref="IpBaseDateRule"/>), for a right without the base date its filing type's creating Action code names. Nothing was written. 400.</summary>
    public const string BaseDateRequired = IpRefusalCodes.BaseDateRequired;

    /// <summary>The filing date of a right on a phase route is not the one recorded on its PCT application. Nothing was written. 400.</summary>
    public const string FilingDateNotPct = IpRefusalCodes.FilingDateNotPct;

    /// <summary>The filing date of a validation or a unitary patent is not the one recorded on its European patent. Nothing was written. 400.</summary>
    public const string FilingDateNotEuropean = IpRefusalCodes.FilingDateNotEuropean;

    /// <summary>The filing date given is the national-phase entry date. Nothing was written. 400.</summary>
    public const string FilingDateIsEntryDate = IpRefusalCodes.FilingDateIsEntryDate;

    /// <summary>The filing date given is after the national-phase entry date. Nothing was written. 400.</summary>
    public const string FilingDateAfterEntry = IpRefusalCodes.FilingDateAfterEntry;

    /// <summary>The filing date comes from a PCT application the person can't open. Nothing was written. 400.</summary>
    public const string FilingDateFromPct = IpRefusalCodes.FilingDateFromPct;

    /// <summary>The filing date comes from a European patent the person can't open. Nothing was written. 400.</summary>
    public const string FilingDateFromEuropean = IpRefusalCodes.FilingDateFromEuropean;

    /// <summary>A filing type change after which the filing date comes from elsewhere does not name the filing date. Nothing was written. 400.</summary>
    public const string FilingDateRequiredWithType = IpRefusalCodes.FilingDateRequiredWithType;

    /// <summary>A filing type or parent change would change the filing date the right's creating Action runs from. Nothing was written. 400.</summary>
    public const string FilingDateHasAction = IpRefusalCodes.FilingDateHasAction;

    /// <summary>A filing type change to a type with another creating Action code, on a right that has the Action of the earlier type. Nothing was
    /// written. 409.</summary>
    public const string FilingTypeHasAction = IpRefusalCodes.FilingTypeHasAction;

    /// <summary>Task 062 (uac-r2 pass 2): a routine move out of Planned, or a create straight into an active stage, for a right with no filing
    /// type, which decides the base date it needs. Nothing was written. 400.</summary>
    public const string FilingTypeRequired = IpRefusalCodes.FilingTypeRequired;

    /// <summary>Task 023 criterion 4 (slice C): a right written ALREADY closed for a non-routine reason (abandoned, withdrawn,
    /// surrendered, stop prosecution) on a path that cannot record the Decision (the create). Create the right open, then close it
    /// through <c>PATCH /api/ip/rights/{id}/stage</c>, which writes the close and its Decision Record together. Nothing was written. 400.</summary>
    public const string NonRoutineCloseNeedsStageChange = IpRefusalCodes.NonRoutineCloseNeedsStageChange;

    /// <summary>Task 023 criterion 4 (uac-r2 review item 7): the close's Decision Record id is already taken while the right is unchanged
    /// since it was read, so a record that existed before this change (not a retry of it) blocks the close. Retrying cannot help; an
    /// administrator must resolve the existing record. Nothing was written. 500.</summary>
    public const string CloseBlockedByExistingRecord = IpRefusalCodes.CloseBlockedByExistingRecord;

    // ── Reinstatement (task 064, slice R1a) ───────────────────────────────────────────────────────────────────────────

    /// <summary>Task 064: a right closed as lapsed is moved to a stage that does not close, or given another closed reason although
    /// its renewals show a lapse. A reinstatement comes first, once it is available. Nothing was written. 400.</summary>
    public const string ReinstatementRequired = IpRefusalCodes.ReinstatementRequired;

    /// <summary>Task 064: reinstating a right is not available yet, because the rules engine does not take a reinstatement. Asked after the caller's access to the
    /// right and before anything else, for a repeat too. Nothing was read of its renewals or records, and nothing was written. 409.</summary>
    public const string ReinstatementNotAvailable = IpRefusalCodes.ReinstatementNotAvailable;

    /// <summary>Task 064: a reinstatement names an unknown property, leaves out a required one, gives a value of the wrong shape or a date
    /// that is in the future, before the right started or before the lapsed period was due. Nothing was written. 400.</summary>
    public const string ReinstatementInvalid = IpRefusalCodes.ReinstatementInvalid;

    /// <summary>Task 064: a reinstatement is asked for a right that is not closed as lapsed. Nothing was written. 400.</summary>
    public const string ReinstatementNotLapsed = IpRefusalCodes.ReinstatementNotLapsed;

    /// <summary>Task 064: a reinstatement names a stage that is Planned, Closed or "Will lapse". Nothing was written. 400.</summary>
    public const string ReinstatementStageNotActive = IpRefusalCodes.ReinstatementStageNotActive;

    /// <summary>Task 064: the lapsed period found now is not the one the person was shown. Nothing was written. 409.</summary>
    public const string ReinstatementPeriodChanged = IpRefusalCodes.ReinstatementPeriodChanged;

    /// <summary>Task 064: this version of the right was already reinstated, by another person or with other answers. Nothing was written. 409.</summary>
    public const string AlreadyReinstated = IpRefusalCodes.AlreadyReinstated;

    /// <summary>Task 064: the reinstatement's Decision Record id is taken by a record that is not its own while the
    /// right is unchanged. Retrying cannot help; an administrator must resolve the record. Nothing was written. 500.</summary>
    public const string ReinstatementBlockedByExistingRecord = IpRefusalCodes.ReinstatementBlockedByExistingRecord;

    /// <summary>Task 064: the right's renewal history could not be read, so what lapsed is not known. A retry may succeed. Nothing was written. 503.</summary>
    public const string RenewalHistoryUnreadable = IpRefusalCodes.RenewalHistoryUnreadable;

    /// <summary>Task 064: whether the reinstatement is already recorded could not be read. A retry may succeed. This request wrote nothing; an
    /// earlier try of it may have. 503.</summary>
    public const string ReinstatementRecordUnreadable = IpRefusalCodes.ReinstatementRecordUnreadable;

    /// <summary>Task 064: the reinstatement was sent and its outcome is not known: the right MAY already be reinstated. Send the identical request
    /// again (the same row version and answers): it is never recorded twice. 500.</summary>
    public const string ReinstatementNotConfirmed = IpRefusalCodes.ReinstatementNotConfirmed;

    // Closing a renewal period by hand.

    /// <summary>The request to close a renewal period is not one the route takes. Nothing was written. 400.</summary>
    public const string RenewalCloseInvalid = IpRefusalCodes.RenewalCloseInvalid;

    /// <summary>The reason is empty or too long, for a close, a stated mistake or a true outcome. Nothing was written. 400.</summary>
    public const string RenewalCloseReasonRequired = IpRefusalCodes.RenewalCloseReasonRequired;

    /// <summary>Closing a period by hand, or this answer, is not available in this environment. Nothing was written. 503.</summary>
    public const string RenewalCloseNotAvailable = IpRefusalCodes.RenewalCloseNotAvailable;

    /// <summary>Whether the caller may use the right could not be checked. Nothing was written. A retry may succeed. 503.</summary>
    public const string RenewalAccessNotChecked = IpRefusalCodes.RenewalAccessNotChecked;

    /// <summary>The renewal is of a design item, which is not closed by hand. Nothing was written. 409.</summary>
    public const string RenewalCloseDesignItem = IpRefusalCodes.RenewalCloseDesignItem;

    /// <summary>The renewal has no due date. Nothing was written. 409.</summary>
    public const string RenewalCloseNoDueDate = IpRefusalCodes.RenewalCloseNoDueDate;

    /// <summary>Somebody is closing a Task of the period, and that close is not finished. Nothing was written. 409.</summary>
    public const string RenewalTaskCloseInProgress = IpRefusalCodes.RenewalTaskCloseInProgress;

    /// <summary>Whether a Task of the period is being closed could not be read. Nothing was written. A retry may succeed. 503.</summary>
    public const string RenewalTasksUnreadable = IpRefusalCodes.RenewalTasksUnreadable;

    /// <summary>The period is already closed: by another person, with another reason, or with another answer. Nothing was written. 409.</summary>
    public const string RenewalAlreadyClosed = IpRefusalCodes.RenewalAlreadyClosed;

    /// <summary>The change was sent and its outcome is not known: the period MAY already be changed. Send the identical request again: it is never recorded
    /// twice. 500.</summary>
    public const string RenewalCloseNotConfirmed = IpRefusalCodes.RenewalCloseNotConfirmed;

    /// <summary>The statement of a mistake, or the true outcome, is not one the route takes. Nothing was written. 400.</summary>
    public const string RenewalCorrectionInvalid = IpRefusalCodes.RenewalCorrectionInvalid;

    /// <summary>The period is not one that a person closed, so no mistake can be stated about it. Nothing was written. 409.</summary>
    public const string RenewalMistakeNotApplicable = IpRefusalCodes.RenewalMistakeNotApplicable;

    /// <summary>The mistake is already stated: by another person, or with another reason. Nothing was written. 409.</summary>
    public const string RenewalMistakeAlreadyStated = IpRefusalCodes.RenewalMistakeAlreadyStated;

    /// <summary>No statement <c>closed by mistake</c> is in force for the period, so there is no true outcome to record. Nothing was written. 409.</summary>
    public const string RenewalMistakeNotStated = IpRefusalCodes.RenewalMistakeNotStated;

    /// <summary>The Decision Record of the statement cannot be used. The period counts as not settled until an administrator records its true outcome. 500.</summary>
    public const string RenewalMistakeNotTrusted = IpRefusalCodes.RenewalMistakeNotTrusted;

    /// <summary>The administrator's way was asked for a statement whose record is in order. Nothing was written. 409.</summary>
    public const string RenewalMistakeTrusted = IpRefusalCodes.RenewalMistakeTrusted;

    /// <summary>Whether the period is stated as closed by mistake could not be read. A retry may succeed. 503.</summary>
    public const string RenewalMistakeUnreadable = IpRefusalCodes.RenewalMistakeUnreadable;

    /// <summary>The period cannot become Abandoned while the right has a later period. Nothing was written. 409.</summary>
    public const string RenewalAbandonLaterPeriod = IpRefusalCodes.RenewalAbandonLaterPeriod;

    /// <summary>The true outcome of the period is already recorded. Nothing was written. 409.</summary>
    public const string RenewalTrueOutcomeRecorded = IpRefusalCodes.RenewalTrueOutcomeRecorded;

    /// <summary>A payment of the period is under way, so the decision cannot become Hold or Abandon. Nothing was written. 409.</summary>
    public const string RenewalPaymentUnderWay = IpRefusalCodes.RenewalPaymentUnderWay;

    /// <summary>The period already has this decision, made by a person. Nothing was written. 409.</summary>
    public const string RenewalDecisionSame = IpRefusalCodes.RenewalDecisionSame;

    /// <summary>The right has a later renewal period, so the decision on this one is not changed. Nothing was written. 409.</summary>
    public const string RenewalDecisionLaterPeriod = IpRefusalCodes.RenewalDecisionLaterPeriod;

    /// <summary>Whether <paramref name="code"/> is an IP code (carries <see cref="Prefix"/>).</summary>
    public static bool IsIpCode(string? code) => IpRefusalCodes.IsIpCode(code);
}
