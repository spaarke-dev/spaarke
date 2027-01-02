// -----------------------------------------------------------------------------
// SecureRecordSetupRejectionCodes.cs
//
// T256 (H7b) — the rejection codes of the Secure Record setup handler. The secure_setup.* codes are the ones
// unified-access-control-r2 proposed in INCOMING-145 §2.4, verbatim, plus the ones the steps it added later need
// (§6 T2/T4, §4 item 2's S10–S14, the sprk_noaccessentry prerequisite, the dry run, and S15–S18 — the contact
// identity-binding profiles' memberships, INCOMING-141 / T255). The infrastructure codes are the
// shared ones H7 uses (EnvVarValuesRejectionCodes) — one code for one condition across the Dataverse handlers.
//
// §4C CLASS (INCOMING-145 §2.3): every failure is Resumable except where an owner decision is needed before anything
// can change — users in the business unit, members of the owner team, a business unit under the wrong parent, a root
// default team that reaches the secure unit by depth, a field-security writer nobody named (on sprk_issecure or on
// an identity-binding column), and (T259, §6 T1/T3) a customer business unit that is missing or not under the root, or a
// BFF application user outside it, and (task 267, S24) an ontology writer unit that is missing, misplaced, shared or not
// the writer's, and (S25) a "Spaarke Basic User" copy that would reach the Secure Record unit. Those are
// QuarantineRequired: a retry cannot fix them, and the handler never moves a user, a team member or a business unit.
// -----------------------------------------------------------------------------

using Sprk.Provisioning.ControlPlane.Handlers.EnvVarValues;

namespace Sprk.Provisioning.ControlPlane.Handlers.SecureRecordSetup;

/// <summary>Rejection codes returned by <see cref="H7bSecureRecordSetupHandler"/>.</summary>
public static class SecureRecordSetupRejectionCodes
{
    // ---- INCOMING-145 §2.4 (verbatim) ----

    /// <summary>S0: <c>organization.sharetopreviousowneronassign</c> is on — an org-wide operator decision (Resumable).</summary>
    public const string OrgShareToPreviousOwnerOn = "secure_setup.org_sharetopreviousowner_on";

    /// <summary>S1: more than one business unit carries the Secure Record name (Resumable).</summary>
    public const string BusinessUnitAmbiguous = "secure_setup.bu_ambiguous";

    /// <summary>S2: the Secure Record business unit holds a user (QuarantineRequired — moving users is an owner decision).</summary>
    public const string BusinessUnitHasUsers = "secure_setup.bu_has_users";

    /// <summary>S3: more than one named owner team (Resumable).</summary>
    public const string OwnerTeamAmbiguous = "secure_setup.owner_team_ambiguous";

    /// <summary>S3: the named owner team has a member of any kind (QuarantineRequired).</summary>
    public const string OwnerTeamHasMembers = "secure_setup.owner_team_has_members";

    /// <summary>S4: more than one <c>Secure Record Owner</c> role in the unit (Resumable).</summary>
    public const string RoleAmbiguous = "secure_setup.role_ambiguous";

    /// <summary>S4: the role found in the unit is a replica of a role created in an ancestor unit (Resumable).</summary>
    public const string RoleIsReplica = "secure_setup.role_is_replica";

    /// <summary>S5: metadata names a table's Read privilege differently from the file, or has none (Resumable).</summary>
    public const string PrivilegeNameMismatch = "secure_setup.privilege_name_mismatch";

    /// <summary>S5: a listed privilege is held at a depth other than Basic — never widened or narrowed (Resumable).</summary>
    public const string PrivilegeWrongDepth = "secure_setup.privilege_wrong_depth";

    /// <summary>S9: the re-read end state is not the codified one (Resumable).</summary>
    public const string VerifyFailed = "secure_setup.verify_failed";

    // ---- Steps added after §2.4 ----

    /// <summary>
    /// Prerequisite (UAC-r2 audit, #1364): the environment has no readable <c>sprk_noaccessentry</c> table with the
    /// columns the BFF's deny-list reader selects. The BFF fails closed on every read there, so the BFF deploy (H9, which
    /// waits for H7b) must not happen. The table ships in SpaarkeMaster ≥ 1.2.0.0 (H6) (Resumable).
    /// </summary>
    public const string NoAccessEntryMissing = "secure_setup.noaccessentry_missing";

    /// <summary>The environment does not report exactly one root business unit (Resumable).</summary>
    public const string RootBusinessUnitUnresolved = "secure_setup.root_bu_unresolved";

    /// <summary>§6 T2: the Secure Record unit exists under a parent other than the root (QuarantineRequired).</summary>
    public const string BusinessUnitWrongParent = "secure_setup.bu_wrong_parent";

    /// <summary>
    /// §6 T4: the root business unit's default team holds a role with Deep or Global Read on a table of the codified set,
    /// so every root-unit user reads every secure record by depth (QuarantineRequired).
    /// </summary>
    public const string RootDefaultTeamReachesSecureUnit = "secure_setup.root_default_team_reaches_secure_bu";

    /// <summary>
    /// T259 (§6 T1, ISS-010): the customer's business unit H10 recorded (InterStepState.CustomerBusinessUnitId) does not
    /// exist. H10 created it and the BFF's application users in it; something removed it since — an operator must find out
    /// what before anything is configured (QuarantineRequired).
    /// </summary>
    public const string CustomerBusinessUnitMissing = "secure_setup.customer_bu_missing";

    /// <summary>
    /// T259 (§6 T1, ISS-010): the customer's business unit is not a DIRECT child of the root (or is the root). Only as a
    /// sibling of the Secure Record unit does Deep depth there stop short of every secure record (QuarantineRequired).
    /// </summary>
    public const string CustomerBusinessUnitWrongParent = "secure_setup.customer_bu_wrong_parent";

    /// <summary>
    /// S1: the unit Dataverse finds for the Secure Record name has the customer's business-unit id (H10's
    /// InterStepState.CustomerBusinessUnitId) — the names differ only by case or accents, which Dataverse ignores. The
    /// customer's unit holds the BFF's users and can never be the Secure Record unit (QuarantineRequired).
    /// </summary>
    public const string BusinessUnitIsCustomerUnit = "secure_setup.bu_is_customer_bu";

    /// <summary>
    /// T259 (§6 T3, ISS-010): one of H10's two BFF application users is not in the customer's business unit (or does not
    /// exist). Moving it strips its roles — an owner decision (QuarantineRequired).
    /// </summary>
    public const string AppUserOutsideCustomerBusinessUnit = "secure_setup.app_user_outside_customer_bu";

    /// <summary>
    /// S10/S15: a field-security profile H7b maintains memberships of (the two BFF-managed profiles, the two identity-link
    /// profiles) is missing or ambiguous — every one ships in SpaarkeMaster (Resumable).
    /// </summary>
    public const string FieldProfileUnresolved = "secure_setup.field_profile_unresolved";

    /// <summary>S12: the writer profile has a member other than the BFF's application users (QuarantineRequired).</summary>
    public const string FieldWriterHasOtherMember = "secure_setup.field_writer_has_other_member";

    /// <summary>S14: the shipped lock on <c>sprk_issecure</c> is incomplete — not secured, or a profile grant missing (Resumable).</summary>
    public const string FieldLockIncomplete = "secure_setup.field_lock_incomplete";

    /// <summary>
    /// S14: a profile other than the BFF writer profile (and System Administrator) may write <c>sprk_issecure</c> — the
    /// reader profile included: every default team is its member (QuarantineRequired).
    /// </summary>
    public const string FieldLockOtherWriter = "secure_setup.field_lock_other_writer";

    // ---- Contact identity binding (unified-access-control-r2 INCOMING-141 / task 141; T255) ----

    /// <summary>
    /// S17: "Spaarke Identity Link Writers" has a member other than the BFF's application users. Every member could bind
    /// any contact to any identity, or point any systemuser at any contact — whose grants a caller inherits
    /// (QuarantineRequired — nothing is removed here).
    /// </summary>
    public const string IdentityLinkWriterHasOtherMember = "secure_setup.identity_link_writer_has_other_member";

    /// <summary>
    /// S18: the shipped lock on a column of <see cref="SecureRecordSetupProcedure.IdentityLinkColumns"/> is incomplete — a
    /// column not secured, or a reader / writer grant missing (Resumable: import SpaarkeMaster 1.2.4.0 or later, H6, or run
    /// scripts/Set-ExternalAccessContactSecuritySchema.ps1 -Apply in an existing environment).
    /// </summary>
    public const string IdentityLinkLockIncomplete = "secure_setup.identity_link_lock_incomplete";

    /// <summary>
    /// S18: a profile other than "Spaarke Identity Link Writers" (and System Administrator) may create or update a binding
    /// column — the reader profile included (QuarantineRequired).
    /// </summary>
    public const string IdentityLinkLockOtherWriter = "secure_setup.identity_link_lock_other_writer";

    // ---- Invoice amounts and firm (ebilling-r1 task 166, owner decision EB-D-200) ----

    /// <summary>
    /// S26: the shipped lock on a column of <see cref="SecureRecordSetupProcedure.InvoiceMoneyColumns"/> is incomplete — the
    /// column absent or not secured, or the BFF-managed Readers (read 4) / Writers (4/4/4) grant missing (Resumable: import a
    /// SpaarkeMaster release ABOVE 1.3.0.0 carrying ebilling task 166, H6 — the published 1.3.0.0 predates it — or, only where
    /// H7b completed before, run scripts/ebilling/Set-EbillingInvoiceMoneyFieldSecurity.ps1 on the environment).
    /// </summary>
    public const string InvoiceMoneyLockIncomplete = "secure_setup.invoice_money_lock_incomplete";

    /// <summary>
    /// S26: a profile other than "Spaarke BFF-Managed Field Writers" (and System Administrator) may create or update an
    /// invoice amount or the firm — the Readers profile included: every default team is its member (QuarantineRequired).
    /// </summary>
    public const string InvoiceMoneyLockOtherWriter = "secure_setup.invoice_money_lock_other_writer";

    // ---- Invoice-family links (unified-access-control-r2 #2799; task 270) ----

    /// <summary>
    /// S27: the shipped lock on a column of <see cref="SecureRecordSetupProcedure.InvoiceFamilyLinkColumns"/> is incomplete —
    /// the column absent or not secured, or the BFF-managed Readers (read 4) / Writers (4/4/4) grant missing (Resumable: import a
    /// SpaarkeMaster 1.3.2.0 or later, which carries the #2799 lock (#2859) — 1.3.1.0 and earlier do not — or, only where H7b completed before,
    /// run scripts/Set-InvoiceFamilyFieldSecurity.ps1 on the environment).
    /// </summary>
    public const string InvoiceFamilyLockIncomplete = "secure_setup.invoice_family_lock_incomplete";

    /// <summary>
    /// S27: a profile other than "Spaarke BFF-Managed Field Writers" (and System Administrator) may create or update an
    /// invoice-family link — the Readers profile included (QuarantineRequired).
    /// </summary>
    public const string InvoiceFamilyLockOtherWriter = "secure_setup.invoice_family_lock_other_writer";

    // ---- Message-access columns (field-mapping-server-write-path-r1 task 054b; task 270) ----

    /// <summary>
    /// S28: a column of <see cref="SecureRecordSetupProcedure.MessageAccessColumns"/> is absent, or its shipped lock is
    /// incomplete (Resumable: on a SpaarkeMaster older than 1.3.7.0, which creates and locks all nine (eight from 1.3.6.0,
    /// #3729; the document-filing retry marker from 1.3.7.0), import it by hand with the owner's OK and resume the same run —
    /// or, where this Worker's procedure 15 was deployed before that release is published, roll the Worker back below
    /// procedure 15 until it is, then resume the same run — a resume never re-runs H6, and never start a new run; on 1.3.7.0 or later remove the unmanaged layer, or, only where
    /// H7b completed before, run scripts/Set-ThreadFlagFieldSecurity.ps1, and resume — see MessageAccessLockRemedy).
    /// </summary>
    public const string MessageAccessLockIncomplete = "secure_setup.message_access_lock_incomplete";

    /// <summary>
    /// S28: a profile other than "Spaarke BFF-Managed Field Writers" (and System Administrator) may create or update a
    /// message-access column — the Readers profile included (QuarantineRequired).
    /// </summary>
    public const string MessageAccessLockOtherWriter = "secure_setup.message_access_lock_other_writer";

    /// <summary>
    /// S19 (ISS-020 / #1565): <c>contact.sprk_standinggrant</c> is not secured, or the "Standing Grant Administrators" profile
    /// does not grant read/create/update (4/4/4) on it (Resumable: import SpaarkeMaster, H6).
    /// </summary>
    public const string StandingGrantLockIncomplete = "secure_setup.standing_grant_lock_incomplete";

    /// <summary>
    /// S19: a profile other than Standing Grant Administrators (and System Administrator) may create or update
    /// <c>contact.sprk_standinggrant</c> — the Readers profile included: every default team is its member (QuarantineRequired).
    /// </summary>
    public const string StandingGrantLockOtherWriter = "secure_setup.standing_grant_lock_other_writer";

    /// <summary>
    /// S19 (#2317): <c>contact.sprk_accesspermissiongrant</c> is absent or not secured, or its lock is not the shipped one —
    /// Standing Grant Administrators 4/4/4, Readers read 4, Writers read and update 4 (Resumable: import SpaarkeMaster 1.2.4.0
    /// or later, H6, or run scripts/Set-ExternalAccessContactSecuritySchema.ps1 -Apply in an existing environment).
    /// </summary>
    public const string AccessLevelLockIncomplete = "secure_setup.access_level_lock_incomplete";

    /// <summary>
    /// S19 (#2317): a profile other than Standing Grant Administrators and "Spaarke BFF-Managed Field Writers" (and System
    /// Administrator) may create or update <c>contact.sprk_accesspermissiongrant</c> — the Readers profile included: every
    /// default team is its member (QuarantineRequired).
    /// </summary>
    public const string AccessLevelLockOtherWriter = "secure_setup.access_level_lock_other_writer";

    /// <summary>
    /// S21 (ISS-020 / #1565): the task-154 role split is not in place — the Access Administrator or Core User role is missing
    /// from the root unit, the former lacks Read on <c>sprk_noaccessentry</c> at Global, or the latter holds it (Resumable:
    /// re-import SpaarkeMaster or run scripts/Set-NoAccessEntryRolePrivileges.ps1).
    /// </summary>
    public const string NoAccessEntryRolesIncomplete = "secure_setup.no_access_entry_roles_incomplete";

    // ---- External-invite columns (ISS-025 / #1803; unified-access-control-r2 tasks 184 and 185) ----

    /// <summary>
    /// S22: <c>contact.sprk_externalinvitedon</c> (ships in SpaarkeMaster 1.2.2.0) is absent or not secured, the Readers profile
    /// does not hold Read on it (read != 4), or the Writers profile does not hold 4/4/4 (Resumable: import SpaarkeMaster, H6).
    /// A Readers row that can create or update the column is <see cref="InviteMarkerLockOtherWriter"/> instead.
    /// </summary>
    public const string InviteMarkerLockIncomplete = "secure_setup.invite_marker_lock_incomplete";

    /// <summary>
    /// S22: a profile other than "Spaarke BFF-Managed Field Writers" (and System Administrator) may create or update
    /// <c>contact.sprk_externalinvitedon</c> — the Readers profile included: every default team is its member
    /// (QuarantineRequired).
    /// </summary>
    public const string InviteMarkerLockOtherWriter = "secure_setup.invite_marker_lock_other_writer";

    /// <summary>
    /// S22: <c>contact.sprk_externalinvitecodehash</c> exists (it ships in a later SpaarkeMaster release; ABSENT is the expected
    /// state until then and is not a failure) but is not secured, or the Writers profile does not hold 4/4/4 (Resumable:
    /// import SpaarkeMaster, H6).
    /// </summary>
    public const string InviteCodeHashLockIncomplete = "secure_setup.invite_code_hash_lock_incomplete";

    /// <summary>
    /// S22: a profile other than "Spaarke BFF-Managed Field Writers" (and System Administrator) can read, create or update
    /// <c>contact.sprk_externalinvitecodehash</c> — the Readers profile included, which must hold no row or a 0/0/0 row
    /// (QuarantineRequired: who is granted access is an operator decision; nothing is removed here).
    /// </summary>
    public const string InviteCodeHashLockOtherAccess = "secure_setup.invite_code_hash_lock_other_access";

    /// <summary>
    /// S22 (ISS-025 / #1803): <c>contact.sprk_externalinvitecodehash</c> is secured and locked, but auditing or Advanced Find is
    /// ON for it (the package ships both off; Resumable: run <c>scripts/Set-ExternalInviteCodeHashSchema.ps1 -Apply</c>, then
    /// resume — a SpaarkeMaster re-import does not clear a hand-set value). H7b only verifies; it changes no column setting.
    /// </summary>
    public const string InviteCodeHashExposureOn = "secure_setup.invite_code_hash_audit_or_find_on";

    /// <summary>
    /// S22 (#2317): a BFF-only column (<c>contact.sprk_externalinvitedemailhash</c>, <c>contact.sprk_externalinvitedtenantid</c>)
    /// exists (ABSENT is the expected state until the SpaarkeMaster release that carries it) but is not secured, or the
    /// Writers profile does not hold 4/4/4 (Resumable: import SpaarkeMaster, H6).
    /// </summary>
    public const string BffOnlyColumnLockIncomplete = "secure_setup.bff_only_column_lock_incomplete";

    /// <summary>
    /// S22 (#2317): a profile other than "Spaarke BFF-Managed Field Writers" (and System Administrator) can read, create or
    /// update a BFF-only column — the Readers profile included, which must hold no row or a 0/0/0 row (QuarantineRequired).
    /// </summary>
    public const string BffOnlyColumnLockOtherAccess = "secure_setup.bff_only_column_lock_other_access";

    /// <summary>
    /// S22 (#2317): <c>contact.sprk_externalaccessremovedon</c> exists (ABSENT is expected until the SpaarkeMaster release that
    /// carries it) but is not secured, the Readers profile does not hold Read on it, or the Writers profile does not hold
    /// 4/4/4 (Resumable: import SpaarkeMaster, H6).
    /// </summary>
    public const string AccessRemovedOnLockIncomplete = "secure_setup.access_removed_on_lock_incomplete";

    /// <summary>
    /// S22 (#2317): a profile other than "Spaarke BFF-Managed Field Writers" (and System Administrator) may create or update
    /// <c>contact.sprk_externalaccessremovedon</c> — the Readers profile included (QuarantineRequired).
    /// </summary>
    public const string AccessRemovedOnLockOtherWriter = "secure_setup.access_removed_on_lock_other_writer";

    /// <summary>
    /// S23: the BFF's runtime Dataverse identity (H10's <c>SystemUserId</c>, the managed identity's application user) is not
    /// known, or the "Spaarke Ontology Service" role cannot be resolved to exactly one copy in that user's business unit
    /// (Resumable: H10's output is missing, or import SpaarkeMaster, H6).
    /// </summary>
    public const string OntologyServiceRoleUnresolved = "secure_setup.ontology_service_role_unresolved";

    /// <summary>
    /// S23: the runtime user's business unit is not the customer's business unit, so the customer-unit copy of the role
    /// cannot be assigned to it (QuarantineRequired: moving a user strips its roles - an owner decision).
    /// </summary>
    public const string OntologyServiceRoleUserOutsideCustomerBusinessUnit = "secure_setup.ontology_service_role_user_outside_customer_bu";

    /// <summary>
    /// S23: a team, or a systemuser with no application id (an interactive user), holds a copy of "Spaarke Ontology Service"
    /// (QuarantineRequired: nothing is removed here; who holds the role is an operator decision).
    /// </summary>
    public const string OntologyServiceRoleHumanOrTeamHolder = "secure_setup.ontology_service_role_human_or_team_holder";

    /// <summary>
    /// S29 (ebilling-r1 DEF-059): "Spaarke Decision Record Reader" is not exactly one role in the root unit and in the customer's
    /// unit (Resumable). It ships in SpaarkeMaster 1.3.1.0: import SpaarkeMaster (H6), then resume.
    /// </summary>
    public const string DecisionRecordReaderRoleUnresolved = "secure_setup.decision_record_reader_role_unresolved";

    /// <summary>
    /// S29: the role in the root unit does not hold exactly <c>prvReadsprk_DecisionRecord</c> at Global plus only the
    /// platform-added privileges (<c>DecisionRecordReaderPlatformAddedPrivileges</c>, reported and accepted). Verified, never
    /// written: Resumable. Remedy for a privilege outside that set: <c>scripts/ebilling/Set-BffDecisionRecordReaderRole.ps1 -Apply</c>,
    /// which strips only those. A declared privilege that is missing or at another depth is not something the script repairs
    /// (it exits 2): restore the role from SpaarkeMaster.
    /// </summary>
    public const string DecisionRecordReaderRoleDrift = "secure_setup.decision_record_reader_role_drift";

    /// <summary>
    /// S29: a team, or a user that is not one of the BFF's two application users (a person or another application user), holds a
    /// copy of the role (QuarantineRequired: nothing is removed here; who holds the role is an operator decision).
    /// </summary>
    public const string DecisionRecordReaderRoleForeignHolder = "secure_setup.decision_record_reader_role_foreign_holder";

    /// <summary>S29: the re-read shows a BFF application user does not hold the role after the association (Resumable).</summary>
    public const string DecisionRecordReaderRoleNotHeld = "secure_setup.decision_record_reader_role_not_held";

    /// <summary>S23: the re-read shows the runtime identity does not hold the role after the association (Resumable).</summary>
    public const string OntologyServiceRoleNotHeld = "secure_setup.ontology_service_role_not_held";

    // ---- S24 (#2605): the ontology writer's application user ----

    /// <summary>
    /// S24: the ontology writer's application user (H10's <c>ontologyWriterSystemUserId</c>) is not known. A run whose H10
    /// completed before task 266 never created it (Resumable: start a new run).
    /// </summary>
    public const string OntologyWriterUnresolved = "secure_setup.ontology_writer_unresolved";

    /// <summary>
    /// S24: the ontology writer's application user is one of the BFF's own application users, which hold System
    /// Administrator (QuarantineRequired: the writer must be its own identity - FR-21).
    /// </summary>
    public const string OntologyWriterIsBffIdentity = "secure_setup.ontology_writer_is_bff_identity";

    /// <summary>
    /// S24 (task 267): the ontology writer's application user is not in its own business unit (H10's
    /// <c>ontologyWriterBusinessUnitId</c>), or does not exist (QuarantineRequired: moving a user strips its roles - H10
    /// moves the writer, H7b never does).
    /// </summary>
    public const string OntologyWriterOutsideItsBusinessUnit = "secure_setup.ontology_writer_outside_its_bu";

    /// <summary>
    /// S24 (task 267): the ontology writer's business unit (H10's <c>ontologyWriterBusinessUnitId</c>) is not known - a run
    /// whose H10 completed before task 267 never recorded it (Resumable: start a new run) - or Dataverse reports other than
    /// one default team for it (Resumable).
    /// </summary>
    public const string OntologyWriterBusinessUnitUnresolved = "secure_setup.ontology_writer_bu_unresolved";

    /// <summary>S24 (task 267): the ontology writer's business unit H10 recorded does not exist (QuarantineRequired).</summary>
    public const string OntologyWriterBusinessUnitMissing = "secure_setup.ontology_writer_bu_missing";

    /// <summary>
    /// S24 (task 267): the ontology writer's business unit is not a DIRECT child of the root (QuarantineRequired:
    /// re-parenting a unit is an owner decision).
    /// </summary>
    public const string OntologyWriterBusinessUnitWrongParent = "secure_setup.ontology_writer_bu_wrong_parent";

    /// <summary>
    /// S24 (task 267): the ontology writer's business unit IS the customer's unit or the Secure Record unit (compared by id)
    /// (QuarantineRequired: the writer must be alone in its own unit).
    /// </summary>
    public const string OntologyWriterBusinessUnitIsReserved = "secure_setup.ontology_writer_bu_is_reserved";

    /// <summary>
    /// S24 (task 267): the ontology writer's business unit holds a user other than the writer (QuarantineRequired: moving
    /// users is an owner decision).
    /// </summary>
    public const string OntologyWriterBusinessUnitHasOtherUsers = "secure_setup.ontology_writer_bu_has_other_users";

    /// <summary>
    /// S24 (task 267): "Spaarke Ontology Service" does not resolve to exactly one copy in the ontology writer's unit
    /// (Resumable: Dataverse copies a root role into a new unit asynchronously; or import SpaarkeMaster, H6).
    /// </summary>
    public const string OntologyWriterRoleUnresolved = "secure_setup.ontology_writer_role_unresolved";

    /// <summary>
    /// S24: the ontology writer's application user holds a role other than the writer-unit copy of "Spaarke Ontology
    /// Service" (QuarantineRequired: nothing is removed here).
    /// </summary>
    public const string OntologyWriterHoldsOtherRole = "secure_setup.ontology_writer_holds_other_role";

    /// <summary>
    /// S24: an ontology-writer field-security profile is missing or ambiguous. All ship in SpaarkeMaster; "Spaarke Ontology
    /// Writer Firm Reason Writers" first in 1.3.0.0, "Spaarke Ontology Writer IP Right Writers" first in
    /// 1.5.0.0 (Resumable: upgrade SpaarkeMaster, H6).
    /// </summary>
    public const string OntologyWriterProfileUnresolved = "secure_setup.ontology_writer_profile_unresolved";

    /// <summary>
    /// S24: an ontology-writer profile has a member other than the ontology writer's application user, or any team
    /// (QuarantineRequired: nothing is removed here).
    /// </summary>
    public const string OntologyWriterProfileHasOtherMember = "secure_setup.ontology_writer_profile_has_other_member";

    /// <summary>
    /// S24: the ontology writer is in a team other than its business unit's default team, or that default team holds a role
    /// - the writer would inherit it (QuarantineRequired: nothing is removed here).
    /// </summary>
    public const string OntologyWriterTeamAccess = "secure_setup.ontology_writer_team_access";

    /// <summary>
    /// S24: the ontology writer is a direct member of a field-security profile other than the three ontology-writer profiles
    /// and (S32) the monitoring-flag Reader,
    /// or (task 267) its unit's default team is a member of ANY field-security profile (QuarantineRequired: nothing is
    /// removed here).
    /// </summary>
    public const string OntologyWriterHoldsOtherProfile = "secure_setup.ontology_writer_holds_other_profile";

    // ---- S32 (spaarke-data-onboarding-r1 task 041): the monitoring-flag profiles ----

    /// <summary>
    /// S32: a monitoring-flag profile is missing or ambiguous, a table lacks the secured column, or a profile lacks a right
    /// (Resumable: import the SpaarkeMaster release that ships them, H6).
    /// </summary>
    public const string MonitoringFlagProfilesIncomplete = "secure_setup.monitoring_flag_profiles_incomplete";

    /// <summary>
    /// S32: a monitoring-flag profile grants more than its codified rights, or another profile may create or update the column
    /// (QuarantineRequired: nothing is removed here).
    /// </summary>
    public const string MonitoringFlagProfileGrantsMore = "secure_setup.monitoring_flag_profile_grants_more";

    /// <summary>S32: an expected application user is missing, found twice, or not the one H10 recorded (Resumable).</summary>
    public const string MonitoringFlagUserUnresolved = "secure_setup.monitoring_flag_user_unresolved";

    /// <summary>S32: the Reader or Writer profile has a member that is not expected (QuarantineRequired: nothing is removed here).</summary>
    public const string MonitoringFlagProfileHasOtherMember = "secure_setup.monitoring_flag_profile_has_other_member";

    /// <summary>S32: the Stamp profile has a member: an import window seems to be open (Resumable: its closing step ends it).</summary>
    public const string MonitoringFlagStampHasMember = "secure_setup.monitoring_flag_stamp_has_member";

    /// <summary>S32: a membership is not visible after it was added (Resumable).</summary>
    public const string MonitoringFlagNotConfigured = "secure_setup.monitoring_flag_not_configured";

    // ---- S24 (#3780, owner decision OQ-1 (a), 2026-12-06): the External Collaborators unit's default team ----

    /// <summary>
    /// S24: two or more business units carry the External Collaborators name, or the one unit reports other than one default
    /// team (Resumable: which unit is reserved is not guessable — resolve the duplicate by hand, then resume). No such unit
    /// is normal and refuses nothing.
    /// </summary>
    public const string ExternalCollaboratorsBusinessUnitUnresolved = "secure_setup.external_collaborators_bu_unresolved";

    /// <summary>
    /// S24: the unit Dataverse finds for the External Collaborators name is the customer's own unit (by id; names match
    /// without case or accents) (QuarantineRequired, as <see cref="OntologyWriterBusinessUnitIsReserved"/> and
    /// <see cref="BusinessUnitIsCustomerUnit"/>: renaming a unit is an owner decision).
    /// </summary>
    public const string ExternalCollaboratorsBusinessUnitIsCustomerUnit = "secure_setup.external_collaborators_bu_is_customer_bu";

    /// <summary>
    /// S24: the External Collaborators unit is not a DIRECT child of the root, or is the root (QuarantineRequired, as
    /// <see cref="OntologyWriterBusinessUnitWrongParent"/>: re-parenting a unit is an owner decision).
    /// </summary>
    public const string ExternalCollaboratorsBusinessUnitWrongParent = "secure_setup.external_collaborators_bu_wrong_parent";

    /// <summary>
    /// S24: the External Collaborators unit's default team is a member of ANY field-security profile, reader or writer, at
    /// the read or at the post-write re-check (QuarantineRequired, as <see cref="OntologyWriterHoldsOtherProfile"/>: nothing
    /// is removed here; the operator removes it, owner OK).
    /// </summary>
    public const string ExternalCollaboratorsTeamHoldsProfile = "secure_setup.external_collaborators_team_holds_profile";

    // ---- S30 (owner decision 2026-12-08): H7b creates the External Collaborators unit, team and role on every stamp ----
    // Ported from scripts/Set-ExternalCollaboratorRole.ps1. H7b creates only what is missing; every wrong shape below refuses
    // at a manual gate (QuarantineRequired) and is never repaired in place.

    /// <summary>
    /// S30: the External Collaborators unit is the Secure Record unit or the ontology writer's unit (by id). Neither can hold
    /// flagged users (QuarantineRequired; renaming a unit is an owner decision).
    /// </summary>
    public const string ExternalCollaboratorsBusinessUnitIsReservedUnit = "secure_setup.external_collaborators_bu_is_reserved_bu";

    /// <summary>
    /// S30 (the script's DEFAULT TEAM ROLE): the unit's default team holds a role. Every member would get its privileges;
    /// the team holds none (QuarantineRequired; nothing is removed here).
    /// </summary>
    public const string ExternalCollaboratorsTeamHoldsRole = "secure_setup.external_collaborators_team_holds_role";

    /// <summary>
    /// S30 (the script's ROLE PLACE): a role of the External Collaborator name exists outside the unit and is not a copy of
    /// the unit's role, or two roles of the name were created in the unit (QuarantineRequired).
    /// </summary>
    public const string ExternalCollaboratorRoleMisplaced = "secure_setup.external_collaborator_role_misplaced";

    /// <summary>S30 (the script's ROLE INHERITANCE): the role's <c>isinherited</c> is not 1 (QuarantineRequired; never set here).</summary>
    public const string ExternalCollaboratorRoleWrongInheritance = "secure_setup.external_collaborator_role_wrong_inheritance";

    /// <summary>
    /// S30 (the script's ROLE HOLDER): a team holds the role, or a user homed outside the unit does (QuarantineRequired; no
    /// association is removed here).
    /// </summary>
    public const string ExternalCollaboratorRoleWrongHolder = "secure_setup.external_collaborator_role_wrong_holder";

    /// <summary>
    /// S30 (the script's PRIVILEGE MISSING / PRIVILEGE DEPTH / PRIVILEGE OUTSIDE THE FILE): a role H7b did not create in this
    /// run differs from config/external-collaborator-role.json (QuarantineRequired; never repaired in place).
    /// </summary>
    public const string ExternalCollaboratorRolePrivilegesDiffer = "secure_setup.external_collaborator_role_privileges_differ";

    /// <summary>
    /// S30 (the script's NEVER-TABLE PRIVILEGE / WRITE USER): the role holds a privilege on a never table (procedure, stored
    /// file, rule, communication-content or invoice tables) or prvWriteUser, or the file would grant one (QuarantineRequired).
    /// </summary>
    public const string ExternalCollaboratorRoleForbiddenPrivilege = "secure_setup.external_collaborator_role_forbidden_privilege";

    /// <summary>
    /// S30: the environment's metadata cannot carry the definition — a lineage or catalog table is missing, a privilege is not
    /// there exactly once or cannot be granted at its declared depth, a catalog is not organization-owned, or a platform depth
    /// is not the lowest the privilege supports (Resumable: import the package or fix the file, then resume).
    /// </summary>
    public const string ExternalCollaboratorRoleMetadataMismatch = "secure_setup.external_collaborator_role_metadata_mismatch";

    // ---- S31 (rules-engine-r1 Q-700-1): the product content owner team in the root business unit ----
    // Ported from scripts/rules/Deploy-RulesProductContentOwnerTeam.ps1. H7b creates only what is missing; a team or role that
    // was already there is never stripped of a member, a privilege or a holder: it refuses instead. A stamp whose metadata has
    // no Read privilege for a declared table (SpaarkeMaster predates it) is not a refusal: the step is deferred.

    /// <summary>
    /// S31: metadata has more than one Read privilege for a declared table, or names it differently from
    /// config/product-content-owner-role.json — matched case-sensitively (Resumable: correct the file or import the package).
    /// </summary>
    public const string ProductContentPrivilegeNameMismatch = "secure_setup.product_content_privilege_name_mismatch";

    /// <summary>S31 (the script's TEAM PLACE): a team of the name sits in a business unit other than the root (QuarantineRequired).</summary>
    public const string ProductContentTeamMisplaced = "secure_setup.product_content_team_misplaced";

    /// <summary>S31 (the script's TEAM DUPLICATE): more than one team of the name in the root (Resumable).</summary>
    public const string ProductContentTeamAmbiguous = "secure_setup.product_content_team_ambiguous";

    /// <summary>S31 (the script's TEAM TYPE / TEAM DEFAULT): the team is not an Owner team, or is a default team (QuarantineRequired).</summary>
    public const string ProductContentTeamWrongShape = "secure_setup.product_content_team_wrong_shape";

    /// <summary>S31 (the script's TEAM MEMBERS): the team has a member of any kind (QuarantineRequired; never removed from a team H7b did not just create).</summary>
    public const string ProductContentTeamHasMembers = "secure_setup.product_content_team_has_members";

    /// <summary>S31 (the script's TEAM ROLE): the team holds a role other than the root "Product Content Owner" role (QuarantineRequired).</summary>
    public const string ProductContentTeamHoldsOtherRole = "secure_setup.product_content_team_holds_other_role";

    /// <summary>S31 (the script's ROLE DUPLICATE): more than one role of the name in the root business unit (Resumable).</summary>
    public const string ProductContentRoleAmbiguous = "secure_setup.product_content_role_ambiguous";

    /// <summary>
    /// S31 (the script's PRIVILEGE OUTSIDE THE FILE, and PRIVILEGE DEPTH on a role H7b did not create): the role holds a privilege
    /// outside the file or a declared one at another depth — e.g. a run that stopped between creating the role and stripping
    /// what the platform injected (QuarantineRequired; never taken off a role that was already there).
    /// </summary>
    public const string ProductContentRolePrivilegesDiffer = "secure_setup.product_content_role_privileges_differ";

    /// <summary>
    /// S31 (the script's ROLE HELD BY USER / ROLE HELD BY OTHER TEAM): a user, or a team other than the product content owner
    /// team, holds the root role or a business-unit copy of it (QuarantineRequired; an assignment is never removed here).
    /// </summary>
    public const string ProductContentRoleWrongHolder = "secure_setup.product_content_role_wrong_holder";

    /// <summary>
    /// S31: the team H7b just created still has a member after the creator's membership was removed. The role is NOT associated
    /// (Resumable; the next run sees a pre-existing team with a member and refuses product_content_team_has_members).
    /// </summary>
    public const string ProductContentCreatorNotRemoved = "secure_setup.product_content_creator_not_removed";

    /// <summary>
    /// S31: after this run's writes the role still holds a privilege outside the file, so the role is NOT associated to the team
    /// (Resumable: a removal not yet visible; the next run refuses product_content_role_privileges_differ if it stuck).
    /// </summary>
    public const string ProductContentStripIncomplete = "secure_setup.product_content_strip_incomplete";

    /// <summary>S31 verify: the re-read shows the team, the role, a declared privilege or the association missing (Resumable: a write not yet visible).</summary>
    public const string ProductContentNotConfigured = "secure_setup.product_content_not_configured";

    // ---- S25 (task 267, #2618): "Spaarke Basic User" on the customer unit's default team ----

    /// <summary>
    /// S25: the customer unit reports other than one default team, or "Spaarke Basic User" does not resolve to exactly one
    /// copy in the customer unit (Resumable: it ships in SpaarkeMaster - import it, H6 - and Dataverse copies a root role
    /// into a unit asynchronously).
    /// </summary>
    public const string BasicUserRoleUnresolved = "secure_setup.basic_user_role_unresolved";

    /// <summary>
    /// S25: the customer-unit copy of "Spaarke Basic User" holds Read at Global depth on a table of
    /// config/secure-record-owner-role.json - every customer user would read every secure record (QuarantineRequired: the
    /// role ships in SpaarkeMaster; changing it is an owner decision).
    /// </summary>
    public const string BasicUserRoleReachesSecureUnit = "secure_setup.basic_user_role_reaches_secure_unit";

    /// <summary>
    /// S24: the re-read after the writes shows the ontology writer without its role or a profile membership (Resumable: a
    /// write not yet visible), or holding more than them - another role, another member, a team or another profile
    /// (QuarantineRequired: nothing is removed here).
    /// </summary>
    public const string OntologyWriterNotConfigured = "secure_setup.ontology_writer_not_configured";

    /// <summary>
    /// Dry run finished: the plan is in the <see cref="H7bSecureRecordSetupHandler.PlanGateId"/> gate evidence and nothing
    /// was written. The run stops here so no later handler runs against an environment the dry run left unconfigured.
    /// </summary>
    public const string DryRunComplete = "secure_setup.dry_run";

    /// <summary>
    /// The intake value <c>secureRecordSetupDryRun</c> is not <c>true</c> or <c>false</c>. POST /api/runs refuses it with
    /// this code (SecureRecordSetupIntake); the handler keeps the check as defence in depth (Resumable).
    /// </summary>
    public const string DryRunInvalid = "secure_setup.dry_run_invalid";

    /// <summary>The embedded codified set is missing or invalid — a build defect (Resumable after a fixed Worker deploy).</summary>
    public const string RoleSetInvalid = "secure_setup.role_set_invalid";

    // ---- Shared with H7 (EnvVarValuesRejectionCodes) ----

    /// <summary>The run row is not in the customer's partition.</summary>
    public const string RunNotFound = EnvVarValuesRejectionCodes.RunNotFound;

    /// <summary>A required upstream value (intake or another handler's output) is absent.</summary>
    public const string MissingUpstreamState = EnvVarValuesRejectionCodes.MissingUpstreamState;

    /// <summary>The FR-39 chain needs the BFF app-registration secret and none is configured.</summary>
    public const string MissingClientSecret = EnvVarValuesRejectionCodes.MissingClientSecret;

    /// <summary>Token acquisition failed, or Dataverse answered 401/403.</summary>
    public const string DataverseAuthFailure = EnvVarValuesRejectionCodes.DataverseAuthFailure;

    /// <summary>Dataverse answered 429.</summary>
    public const string RateLimited = EnvVarValuesRejectionCodes.RateLimited;

    /// <summary>Any other Dataverse or transport fault.</summary>
    public const string DataverseInvocationFailed = EnvVarValuesRejectionCodes.WriterInvocationFailed;

    /// <summary>A concurrent writer advanced the run between H7b's read and its state write.</summary>
    public const string ConcurrentWriteConflict = EnvVarValuesRejectionCodes.ConcurrentWriteConflict;

    /// <summary>The run row was deleted while H7b was in flight.</summary>
    public const string RunDeletedDuringWrite = EnvVarValuesRejectionCodes.RunDeletedDuringWrite;
}
