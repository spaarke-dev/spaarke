namespace Spaarke.Dataverse.Ip;

/// <summary>
/// spaarke-ip-module-r1 task 021 (FR-07, ADR-019): the ONE list of stable refusal and warning codes the IP write path returns.
/// Every IP refusal is ProblemDetails with one of these as its <c>errorCode</c>. The values are a client contract: they never
/// change, and a code is never reused for another meaning.
/// </summary>
/// <remarks>
/// <para><b>Owned by task 021 only.</b> Tasks 022 to 026 and later use these codes and never edit this file, so tasks that run
/// in parallel never touch it. A task that needs a new code escalates (task 021 step 2).</para>
/// <para><b>Shared (task 029a, DEF-24).</b> Moved from the BFF's <c>IpErrorCodes</c> so the BFF and onboarding's import (task 070)
/// refuse with the same values; <c>IpErrorCodes</c> keeps its names and only forwards here. A code's value is written once, in this
/// file: <c>IpRuleCoreGuardTests</c> fails when one is written as a literal in <c>Sprk.Bff.Api</c>.</para>
/// <para>Test fixtures name them too: <c>tests/fixtures/ip-module/negative-cases.json</c>.</para>
/// <para>ADR-010: constants only; no DI registration.</para>
/// </remarks>
public static class IpRefusalCodes
{
    /// <summary>The prefix every IP code carries.</summary>
    public const string Prefix = "ip_";

    // ── Identity and duplicates (FR-10; design §5.3, §8) ───────────────────────────────────────────────────────────────

    /// <summary>Another right holds the same office, IP type, identity number and identity discriminator. 409.</summary>
    public const string IdentityDuplicate = "ip_identity_duplicate";

    /// <summary>A family-member create matches an open member of the same family (design §8). Refused.</summary>
    public const string MemberDuplicateOpen = "ip_member_duplicate_open";

    /// <summary>A family-member create may duplicate a member (design §8 v0.4.2). A WARNING: the create stands.</summary>
    public const string MemberPossibleDuplicate = "ip_member_possible_duplicate";

    /// <summary>Task 036 (FR-19): a family-wizard member's office has more than one office-specific filing type for the action, so the
    /// reference data cannot decide the member's filing type. The member cannot be created.</summary>
    public const string MemberFilingTypeAmbiguous = "ip_member_filingtype_ambiguous";

    /// <summary>Task 036 (FR-19): a family-wizard request is malformed (no basis right, an unknown action, no offices, a bad run id or
    /// member fact). 400.</summary>
    public const string WizardRequestInvalid = "ip_wizard_request_invalid";

    /// <summary>Task 036: the family-wizard commit is not available yet (task 037 implements it). Nothing was written. 501.</summary>
    public const string WizardCommitNotAvailable = "ip_wizard_commit_not_available";

    // ── Family (FR-09) ────────────────────────────────────────────────────────────────────────────────────────────────

    /// <summary>A right names no family (or a write would clear it). Every right belongs to exactly one family.</summary>
    public const string FamilyMissing = "ip_family_missing";

    // ── Filing type (FR-08) ───────────────────────────────────────────────────────────────────────────────────────────

    /// <summary>The filing type is not valid at the right's office.</summary>
    public const string FilingTypeInvalidAtOffice = "ip_filingtype_office_invalid";

    /// <summary>The filing type is a generic one (code <c>XX-</c>) at an office that has its own filing type for the same filing; the
    /// rules engine matches the office's own code, so a right saved with the generic one would get no engine deadlines. 400.
    /// Added by task 022 on the coordinator's instruction (2026-12-08).</summary>
    public const string FilingTypeGenericShadowed = "ip_filingtype_generic_shadowed";

    /// <summary>The filing type belongs to another IP type than the right's.</summary>
    public const string IpTypeMismatch = "ip_filingtype_iptype_mismatch";

    /// <summary>The filing type needs a procedural parent and the right names none.</summary>
    public const string ParentMissing = "ip_parent_missing";

    /// <summary>The procedural parent's filing type or IP type is not one the filing type allows.</summary>
    public const string ParentNotAllowed = "ip_parent_not_allowed";

    /// <summary>A right would be filed under itself or under a right that is filed below it. 400.</summary>
    public const string ParentNotPossible = "ip_parent_not_possible";

    /// <summary>A right would leave the family that names it as its first filing right. That family gets another first filing right, or none, first. Nothing
    /// was written. 409.</summary>
    public const string FirstFilingOfFamily = "ip_first_filing_of_family";

    /// <summary>The right chosen as a family's first filing right belongs to another family. Said only of a right the person can read. Nothing was written. 400.</summary>
    public const string FirstFilingOtherFamily = "ip_first_filing_other_family";

    /// <summary>A right would get a second procedural parent (one hierarchical parent only).</summary>
    public const string SecondParent = "ip_second_parent";

    /// <summary>A link type the filing type requires is missing (unless the right is Planned).</summary>
    public const string RequiredLinkMissing = "ip_required_link_missing";

    /// <summary>A fact the filing type requires is missing (unless the right is Planned).</summary>
    public const string RequiredFactMissing = "ip_required_fact_missing";

    // ── Links (FR-11) ─────────────────────────────────────────────────────────────────────────────────────────────────

    /// <summary>The link type does not apply to the right's IP type.</summary>
    public const string LinkTypeNotApplicable = "ip_link_type_not_applicable";

    /// <summary>A link names neither a target right nor a complete outside reference.</summary>
    public const string LinkTargetIncomplete = "ip_link_target_incomplete";

    /// <summary>A link from a right to itself.</summary>
    public const string SelfLink = "ip_self_link";

    // ── Parties (FR-13) ───────────────────────────────────────────────────────────────────────────────────────────────

    /// <summary>A party row names a target that is not a right or family of the module, or names both or neither.</summary>
    public const string PartyRowTargetInvalid = "ip_party_row_target_invalid";

    /// <summary>Two inventors of one right hold the same order.</summary>
    public const string InventorOrderDuplicate = "ip_inventor_order_duplicate";

    /// <summary>An ownership share outside 0 to 100, or shares that exceed 100 together.</summary>
    public const string ShareOutOfRange = "ip_share_out_of_range";

    /// <summary>An end date before its start date.</summary>
    public const string DateRangeInvalid = "ip_date_range_invalid";

    // ── Status (FR-14, FR-06) ─────────────────────────────────────────────────────────────────────────────────────────

    /// <summary>A write names the lifecycle, which is derived from the stage and never written directly.</summary>
    public const string LifecycleWrittenDirectly = "ip_lifecycle_written_directly";

    /// <summary>A close with no closed reason.</summary>
    public const string CloseWithoutReason = "ip_close_without_reason";

    /// <summary>A closed reason on a right whose stage is not a closing one: the reason would describe a close that did not happen.
    /// 400. Added by task 023 (the second half of FR-14's "closing needs a closed reason").</summary>
    public const string ClosedReasonWithoutClose = "ip_closed_reason_without_close";

    /// <summary>The stage belongs to another IP type than the right's (a stage row is per IP type, FR-06). 400. Added by task 023.</summary>
    public const string StageIpTypeMismatch = "ip_stage_iptype_mismatch";

    // ── Reference data (FR-04) ────────────────────────────────────────────────────────────────────────────────────────

    /// <summary>A create of an IP reference row (filing type, link type, stage, closed reason), or a change to a column of one
    /// that only Spaarke maintains.</summary>
    public const string ReferenceRowProtected = "ip_reference_row_protected";

    // ── Classes and designs (FR-12) ───────────────────────────────────────────────────────────────────────────────────

    /// <summary>A second class row on a right at a one-class-per-application office.</summary>
    public const string SingleClassExceeded = "ip_single_class_exceeded";

    /// <summary>A second design item on a right at a one-design-per-application office.</summary>
    public const string SingleDesignExceeded = "ip_single_design_exceeded";

    /// <summary>Task 051: a class row carries a filing basis (1(a), 1(b), 44(d), 44(e), 66(a)) but its right is not at the US office,
    /// where alone those bases exist. 400.</summary>
    public const string FilingBasisInvalidAtOffice = "ip_filing_basis_invalid_at_office";

    /// <summary>Task 051: a second class row with the same class number on one right (the alternate key <c>sprk_iptrademarkclass_rightclass</c>). 409.</summary>
    public const string ClassNumberDuplicate = "ip_class_number_duplicate";

    /// <summary>Task 051: a second design item with the same item number on one right (the alternate key <c>sprk_ipdesignitem_rightitem</c>). 409.</summary>
    public const string DesignItemNumberDuplicate = "ip_design_item_number_duplicate";

    /// <summary>Task 051 (registry path only): a class row or design item could not be decided because a fact it reads was not loaded.
    /// The BFF answers the same faults with <see cref="CheckFailed"/>.</summary>
    public const string ClassDesignUndecided = "ip_class_design_undecided";

    // ── Numbers (FR-15) ───────────────────────────────────────────────────────────────────────────────────────────────

    /// <summary>A reference number another family or right already holds.</summary>
    public const string NumberCollision = "ip_number_collision";

    /// <summary>Task 029a (registry path only): a reference number the row names cannot be kept (blank, too long, no letter or
    /// digit, or its key copy does not match it), or the pattern cannot number the row. The BFF answers the same faults with
    /// <c>record_creation.invalid_payload</c>.</summary>
    public const string NumberInvalid = "ip_number_invalid";

    /// <summary>Task 029a (registry path only): the firm's family numbering setting is not usable. The BFF answers it with
    /// <c>record_creation.check_failed</c>.</summary>
    public const string NumberSettingUnusable = "ip_number_setting_unusable";

    /// <summary>Task 029a (registry path only): a right's family has no reference number to build the right's from. The BFF
    /// answers it with <c>record_number_unavailable</c>.</summary>
    public const string NumberUnavailable = "ip_number_unavailable";

    /// <summary>Task 029a (registry path only): a fact the numbering cores read was not loaded, so they cannot decide; the row is
    /// refused, never accepted (contract §2.2).</summary>
    public const string NumberUndecided = "ip_number_undecided";

    /// <summary>Task 029b (registry path): a right's identity could not be derived because a fact it reads was not loaded.</summary>
    public const string IdentityUndecided = "ip_identity_undecided";

    /// <summary>Task 029b (registry path): a row supplies an identity column that differs from the one its numbers and office derive.</summary>
    public const string IdentityInvalid = "ip_identity_invalid";

    /// <summary>Task 029b (registry path): a right's classification could not be decided because a fact it reads was not loaded.</summary>
    public const string ClassificationUndecided = "ip_classification_undecided";

    /// <summary>Task 029c (registry path): a link could not be decided because a fact it reads was not loaded.</summary>
    public const string LinkUndecided = "ip_link_undecided";

    /// <summary>Task 029c (registry path): a link row supplies an outside number key copy that differs from its outside number's.</summary>
    public const string OutsideNumberInvalid = "ip_outside_number_invalid";

    /// <summary>Task 029c (registry path): an inventor link's order could not be checked because a fact it reads was not loaded.</summary>
    public const string PartyUndecided = "ip_party_undecided";

    /// <summary>
    /// Task 029d (registry path; uac-r2 ruling, design-4043 §7 (a)): a migration write lands a right closed, but the row lacks a
    /// landing column, names another batch, or its batch is not Released. Only a Released batch's own rows may land closed.
    /// </summary>
    public const string ImportCloseNotAllowed = "ip_import_close_not_allowed";

    /// <summary>Task 029d (registry path): a right's status could not be decided because a fact it reads was not loaded.</summary>
    public const string StatusUndecided = "ip_status_undecided";

    // ── Renewals (FR-21) ──────────────────────────────────────────────────────────────────────────────────────────────

    /// <summary>A renewal column that only the rules engine's schedule writes.</summary>
    public const string RenewalColumnNotUserEditable = "ip_renewal_column_not_user_editable";

    /// <summary>A renewal decision on a period that is not open.</summary>
    public const string RenewalPeriodNotOpen = "ip_renewal_period_not_open";

    // Closing a renewal period by hand.

    /// <summary>The request to close a renewal period is not one the route takes. Nothing was written. 400.</summary>
    public const string RenewalCloseInvalid = "ip_renewal_close_invalid";

    /// <summary>The reason is empty or too long, for a close, a stated mistake or a true outcome. Nothing was written. 400.</summary>
    public const string RenewalCloseReasonRequired = "ip_renewal_close_reason_required";

    /// <summary>Closing a period by hand, or this answer, is not available in this environment. Nothing was written. 503.</summary>
    public const string RenewalCloseNotAvailable = "ip_renewal_close_not_available";

    /// <summary>Whether the caller may use the right could not be checked. Nothing was written. A retry may succeed. 503.</summary>
    public const string RenewalAccessNotChecked = "ip_renewal_access_not_checked";

    /// <summary>The renewal is of a design item, which is not closed by hand. Nothing was written. 409.</summary>
    public const string RenewalCloseDesignItem = "ip_renewal_close_design_item";

    /// <summary>The renewal has no due date. Nothing was written. 409.</summary>
    public const string RenewalCloseNoDueDate = "ip_renewal_close_no_due_date";

    /// <summary>Somebody is closing a Task of the period, and that close is not finished. Nothing was written. 409.</summary>
    public const string RenewalTaskCloseInProgress = "ip_renewal_task_close_in_progress";

    /// <summary>Whether a Task of the period is being closed could not be read. Nothing was written. A retry may succeed. 503.</summary>
    public const string RenewalTasksUnreadable = "ip_renewal_tasks_unreadable";

    /// <summary>The period is already closed: by another person, with another reason, or with another answer. Nothing was written. 409.</summary>
    public const string RenewalAlreadyClosed = "ip_renewal_already_closed";

    /// <summary>The change was sent and its outcome is not known: the period MAY already be changed. Send the identical request again: it is never recorded
    /// twice. 500.</summary>
    public const string RenewalCloseNotConfirmed = "ip_renewal_close_not_confirmed";

    /// <summary>The statement of a mistake, or the true outcome, is not one the route takes. Nothing was written. 400.</summary>
    public const string RenewalCorrectionInvalid = "ip_renewal_correction_invalid";

    /// <summary>The period is not one that a person closed, so no mistake can be stated about it. Nothing was written. 409.</summary>
    public const string RenewalMistakeNotApplicable = "ip_renewal_mistake_not_applicable";

    /// <summary>The mistake is already stated: by another person, or with another reason. Nothing was written. 409.</summary>
    public const string RenewalMistakeAlreadyStated = "ip_renewal_mistake_already_stated";

    /// <summary>No statement <c>closed by mistake</c> is in force for the period, so there is no true outcome to record. Nothing was written. 409.</summary>
    public const string RenewalMistakeNotStated = "ip_renewal_mistake_not_stated";

    /// <summary>The Decision Record of the statement cannot be used. The period counts as not settled until an administrator records its true outcome. 500.</summary>
    public const string RenewalMistakeNotTrusted = "ip_renewal_mistake_not_trusted";

    /// <summary>The administrator's way was asked for a statement whose record is in order. Nothing was written. 409.</summary>
    public const string RenewalMistakeTrusted = "ip_renewal_mistake_trusted";

    /// <summary>Whether the period is stated as closed by mistake could not be read. A retry may succeed. 503.</summary>
    public const string RenewalMistakeUnreadable = "ip_renewal_mistake_unreadable";

    /// <summary>The period cannot become Abandoned while the right has a later period. Nothing was written. 409.</summary>
    public const string RenewalAbandonLaterPeriod = "ip_renewal_abandon_later_period";

    /// <summary>The true outcome of the period is already recorded. Nothing was written. 409.</summary>
    public const string RenewalTrueOutcomeRecorded = "ip_renewal_true_outcome_recorded";

    // Changing the decision on a renewal period.

    /// <summary>A payment of the period is under way, so the decision cannot become Hold or Abandon. Nothing was written. 409.</summary>
    public const string RenewalPaymentUnderWay = "ip_renewal_payment_under_way";

    /// <summary>The period already has this decision, made by a person. Nothing was written. 409.</summary>
    public const string RenewalDecisionSame = "ip_renewal_decision_same";

    /// <summary>The right has a later renewal period, so the decision on this one is not changed. Nothing was written. 409.</summary>
    public const string RenewalDecisionLaterPeriod = "ip_renewal_decision_later_period";

    /// <summary>Registry path (<see cref="IpRenewalRowIdCheck"/>): a renewal create names no right, or no period from 1 to
    /// <see cref="IpRenewalRowId.MaxPeriod"/>.</summary>
    public const string RenewalIdentityIncomplete = "ip_renewal_identity_incomplete";

    /// <summary>Registry path (<see cref="IpRenewalRowIdCheck"/>): a renewal create is not at the id computed from its right, design item and
    /// period (<see cref="IpRenewalRowId.RowIdOf"/>), or its id column holds another id.</summary>
    public const string RenewalRowIdInvalid = "ip_renewal_row_id_invalid";

    /// <summary>Registry path (<see cref="IpRenewalRowIdCheck"/>): a renewal update names the right, design item or period, and the stored
    /// row does not show the same value. The three are fixed at create.</summary>
    public const string RenewalIdentityFixed = "ip_renewal_identity_fixed";

    /// <summary>Registry path (<see cref="IpRenewalRowIdCheck"/>): a registry host creates or updates a renewal. Imports of renewals open only
    /// with the evidence that identifies the importing application (one renewal history, slice 4).</summary>
    public const string RenewalImportNotOpen = "ip_renewal_import_not_open";

    // ── The write path's own (task 021) ───────────────────────────────────────────────────────────────────────────────

    /// <summary>An IP check could not decide (a read it needed failed): nothing was written (fail closed). 500.</summary>
    public const string CheckFailed = "ip_check_failed";

    /// <summary>A change was sent and its outcome is not known: it MAY already be saved. Reload the record to see it before trying again. The status is the
    /// route's own (500 or 503). An answer that says nothing was changed never carries this code.</summary>
    public const string SaveNotConfirmed = "ip_save_not_confirmed";

    /// <summary>A change of a right's filing date, parent or filing type can't be recorded for the follow-up, because the application's own records have
    /// no owner team here, or more than one. Nothing was written. 503.</summary>
    public const string ChangeNotAvailable = "ip_change_not_available";

    /// <summary>A stored filing date of a PCT application or a European patent can't be replaced or cleared in this environment now; a first date can be set.
    /// Nothing was written. 503.</summary>
    public const string PctFilingDateNotAvailable = "ip_pct_filing_date_not_available";

    /// <summary>A key-field change names a column the change operation does not take, or a value of the wrong shape. 400.</summary>
    public const string KeyChangeInvalid = "ip_key_change_invalid";

    /// <summary>The record changed between the key-field change's read and its write: nothing was written. 409.</summary>
    public const string ChangeConflict = "ip_change_conflict";

    /// <summary>The record does not exist or the caller cannot see it (one uniform answer). 404.</summary>
    public const string RecordNotFound = "ip_record_not_found";

    /// <summary>Task 062 (owner decision 2026-12-17): a routine move out of Planned, or a create straight into an active stage (owner decision
    /// 2026-12-17, dateless active create), for a right without the base date its filing type's creating Action code names. The date is the base
    /// date the rules engine runs deadlines from. Nothing was written. 400.</summary>
    public const string BaseDateRequired = "ip_base_date_required";

    // ── The filing date of a right that takes it from its parent (IpInternationalFilingDate) ──────────────────────────────

    /// <summary>The filing date is cleared or is not the one recorded on the right's PCT application. Nothing was written. 400.</summary>
    public const string FilingDateNotPct = "ip_filing_date_not_pct";

    /// <summary>The filing date of a validation or a unitary patent is cleared or is not the one recorded on its European patent. Nothing was written. 400.</summary>
    public const string FilingDateNotEuropean = "ip_filing_date_not_european";

    /// <summary>No filing date is recorded on a PCT application, and the filing date given is the national-phase entry date. Nothing was written. 400.</summary>
    public const string FilingDateIsEntryDate = "ip_filing_date_is_entry_date";

    /// <summary>No filing date is recorded on a PCT application, and the filing date given is after the national-phase entry date. Nothing was
    /// written. 400.</summary>
    public const string FilingDateAfterEntry = "ip_filing_date_after_entry";

    /// <summary>A change of the filing date, the parent or the filing type of a right on a phase route, by a person who can't open its parent.
    /// Nothing was written. 400.</summary>
    public const string FilingDateFromPct = "ip_filing_date_from_pct";

    /// <summary>A change of the filing date, the parent or the filing type of a validation or a unitary patent, by a person who can't open its parent.
    /// Nothing was written. 400.</summary>
    public const string FilingDateFromEuropean = "ip_filing_date_from_european";

    /// <summary>A filing type change after which the filing date comes from another kind of parent, or from the right itself, on a right that holds a filing
    /// date, does not name the filing date. Nothing was written. 400.</summary>
    public const string FilingDateRequiredWithType = "ip_filing_date_required_with_type";

    /// <summary>A filing type or parent change would change the filing date that the right's creating Action runs from. The filing date is changed
    /// first, on its own route, which changes both. Nothing was written. 400.</summary>
    public const string FilingDateHasAction = "ip_filing_date_has_action";

    /// <summary>A filing type change to a type with another creating Action code, on a right that has the Action of the earlier type: that Action is
    /// deleted first. Nothing was written. 409.</summary>
    public const string FilingTypeHasAction = "ip_filing_type_has_action";

    /// <summary>Task 062 (uac-r2 pass 2): a routine move out of Planned (or a first move into an active stage), or a create straight into an
    /// active stage, for a right with no filing type.
    /// The filing type's creating Action code decides which base date the move needs, so the right must name its filing type first
    /// (<c>sprk_filingtypeid</c> is not required on a right). Nothing was written. 400.</summary>
    public const string FilingTypeRequired = "ip_filing_type_required";

    /// <summary>Task 023 criterion 4 (slice C): a right written ALREADY closed for a non-routine reason (abandoned, withdrawn,
    /// surrendered, stop prosecution) on a path that cannot record the Decision (the create). Create the right open, then close it
    /// through <c>PATCH /api/ip/rights/{id}/stage</c>, which writes the close and its Decision Record together. Nothing was written. 400.</summary>
    public const string NonRoutineCloseNeedsStageChange = "ip_nonroutine_close_needs_stage_change";

    /// <summary>Task 023 criterion 4 (uac-r2 review item 7): the close's Decision Record id is already taken while the right is unchanged
    /// since it was read, so a record that existed before this change (not a retry of it) blocks the close. Retrying cannot help; an
    /// administrator must resolve the existing record. Nothing was written. 500.</summary>
    public const string CloseBlockedByExistingRecord = "ip_close_blocked_by_existing_record";

    // ── Reinstatement (task 064, slice R1a) ───────────────────────────────────────────────────────────────────────────

    /// <summary>Task 064: a right closed as lapsed is moved to a stage that does not close, or given another closed reason although
    /// its renewals show a lapse. A reinstatement comes first, once it is available. Nothing was written. 400.</summary>
    public const string ReinstatementRequired = "ip_stage.reinstatement_required";

    /// <summary>Task 064: reinstating a right is not available yet, because the rules engine does not take a reinstatement. Asked after the caller's access to the
    /// right and before anything else, for a repeat too. Nothing was read of its renewals or records, and nothing was written. 409.</summary>
    public const string ReinstatementNotAvailable = "ip_reinstatement.not_available";

    /// <summary>Task 064: a reinstatement names an unknown property, leaves out a required one, gives a value of the wrong shape or a date
    /// that is in the future, before the right started or before the lapsed period was due. Nothing was written. 400.</summary>
    public const string ReinstatementInvalid = "ip_reinstatement.invalid";

    /// <summary>Task 064: a reinstatement is asked for a right that is not closed as lapsed. Nothing was written. 400.</summary>
    public const string ReinstatementNotLapsed = "ip_reinstatement.not_lapsed";

    /// <summary>Task 064: a reinstatement names a stage that is Planned, Closed or "Will lapse". Nothing was written. 400.</summary>
    public const string ReinstatementStageNotActive = "ip_reinstatement.stage_not_active";

    /// <summary>Task 064: the lapsed period found now is not the one the person was shown. Nothing was written. 409.</summary>
    public const string ReinstatementPeriodChanged = "ip_reinstatement.period_changed";

    /// <summary>Task 064: this version of the right was already reinstated, by another person or with other answers. Nothing was written. 409.</summary>
    public const string AlreadyReinstated = "ip_reinstatement.already_reinstated";

    /// <summary>Task 064: the reinstatement's Decision Record id is taken by a record that is not its own while the
    /// right is unchanged. Retrying cannot help; an administrator must resolve the record. Nothing was written. 500.</summary>
    public const string ReinstatementBlockedByExistingRecord = "ip_reinstatement.blocked_by_existing_record";

    /// <summary>Task 064: the right's renewal history could not be read, so what lapsed is not known. A retry may succeed. Nothing was written. 503.</summary>
    public const string RenewalHistoryUnreadable = "ip_reinstatement.history_unreadable";

    /// <summary>Task 064: whether the reinstatement is already recorded could not be read. A retry may succeed. This request wrote nothing; an
    /// earlier try of it may have. 503.</summary>
    public const string ReinstatementRecordUnreadable = "ip_reinstatement.record_unreadable";

    /// <summary>Task 064: the reinstatement was sent and its outcome is not known: the right MAY already be reinstated. Send the identical request
    /// again (the same row version and answers): it is never recorded twice. 500.</summary>
    public const string ReinstatementNotConfirmed = "ip_reinstatement.not_confirmed";

    /// <summary>Whether <paramref name="code"/> is an IP code (carries <see cref="Prefix"/>).</summary>
    public static bool IsIpCode(string? code) => code is not null && code.StartsWith(Prefix, StringComparison.Ordinal);
}
