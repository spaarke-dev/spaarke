using Spaarke.Dataverse.Ip;
using Sprk.Bff.Api.Services.Ip;

namespace Sprk.Bff.Api.Services.RecordCreation;

/// <summary>
/// spaarke-ip-module-r1 task 021 (FR-07, FR-09, FR-10, FR-04): the IP tables' entries in the ONE create-rules registry, in their
/// own declaration of the same static class so the IP module's tables sit together and the main file stays unchanged apart from
/// the one line that takes them in (<see cref="All"/>).
/// </summary>
/// <remarks>
/// <para><b>Built by a method, not a field.</b> The order in which static fields of a partial class are initialised across its
/// files is not defined, so <see cref="All"/> calls <see cref="IpTableRules"/> rather than reading a field of this file. Every
/// value it uses is a constant or a field of another class (each rule seam initialises on first use).</para>
/// <para><b>The family is a root (task 030).</b> The family is the IP module's core record (D-IP-05, FR-16) and a secure root
/// (<c>SecureChildLineage.NonGrantRoots</c>, uac-r2 conditions §3a); every other IP table is a child, and the right, its links,
/// inventor links and ownership rows carry the family stamp (<c>CoreAncestorResolver</c>). A family is always created ordinary:
/// walls are task 031's.</para>
/// <para><b>Edits (owner 2026-12-08, E1).</b> The key fields of a right — office, IP type, filing type, the application,
/// international and identity numbers, and the family — are <see cref="RecordTableRule.FixedAfterCreateColumns"/>: the create
/// takes them (the family-less create, the identity derive) and every generic update path refuses them
/// (<see cref="RefuseFixedAfterCreateColumns"/>, ArchTest <c>CoreRecordPairUpdateCheckGuardTests</c>), which also makes the family
/// not clearable there. The lifecycle and the reference number are <see cref="RecordTableRule.WriterOnlyColumns"/>: no caller
/// or generic writer sets them on create or update. The typed key-field change (<see cref="IpKeyFieldChange"/>, in
/// <c>IpEndpoints</c>) changes the key fields and runs the IP checks. The owner's "writer-only columns" wording for the key
/// fields is met by the fixed-after-create set: a writer-only column is refused on create too, which would make a right's
/// office or number impossible to set at all (task 021 notes).</para>
/// <para><b>Reference tables (FR-04).</b> Filing types, link types, stages and closed reasons are Spaarke reference data: a
/// create through the write path is refused with <see cref="IpErrorCodes.ReferenceRowProtected"/>, and every column a firm may
/// not change is fixed after create (a firm may rename, hide or re-suffix a filing type only). Repair never touches them
/// (<c>RecordCreationService.NotCreatedHereTables</c>).</para>
/// <para><b>Landing columns (task 029d; uac-r2 ruling, design-4043 §7 (c) and (d)).</b> Onboarding's landing columns
/// (<see cref="IpLanding.Columns"/>: the import batch, source system, source id, source etag and source as-of) are the import
/// writer's alone: they are <see cref="RecordTableRule.WriterOnlyColumns"/> and mapping-protected on every IP record table here, so
/// no user request body and no mapping sets them, and nothing on the user path reads them (<c>IpLandingColumnGuardTests</c>).</para>
/// <para><b>System principals (owner 2026-12-08).</b> Every IP table carries pre-write rules, so a system-principal create is
/// refused (<c>record_creation.system_principal_unsupported</c>): every BFF create of an IP row in R1 is a user request.
/// Onboarding's bulk path calls the same caller-independent cores (<see cref="IpRuleRow"/>).</para>
/// </remarks>
internal static partial class RecordTableRules
{
    /// <summary>The IP reference tables (FR-04): created only by Spaarke's seed, never through this registry's write path.</summary>
    internal static IReadOnlyList<string> IpReferenceTables => IpRuleHolder.ReferenceTables;

    /// <summary>
    /// FR-04: an IP reference row is never created through the write path (Spaarke's seed writes them). Caller-independent and
    /// reads nothing.
    /// </summary>
    internal static PreWriteRule IpReferenceRowProtected => IpRuleHolder.ReferenceRowProtected;

    /// <summary>Task 037b (b1): why no field mapping is applied to a wizard run row (a property, as the other named rules).</summary>
    private static NamedRule IpWizardRunIsNotMapped => new(
        "IpWizardRunIsNotMapped",
        "spaarke-ip-module-r1 task 037b: a family wizard run row holds the server's validated inputs and results only; it is written " +
        "by IpWizardRunWriter alone and no field mapping is applied to it.");

    /// <summary>
    /// The IP tables' entries, built on each call (see the remarks: never a field of this file). Each entry spells its table as a
    /// string literal: the registry parsers (the census ArchTest and <c>noClientRegistryCreate.test.ts</c>) read that text.
    /// </summary>
    private static IEnumerable<RecordTableRule> IpTableRules()
    {
        // The reference number trio (design 5.7): assigned in the create write by the allocator (task 024), never changed by a caller.
        // A right's trio is writer-only; a family's number may be typed at create (see the family entry).
        string[] referenceNumber = ["sprk_referencenumber", "sprk_referencenumbernorm", "sprk_referencenumberalias"];

        // Task 029d (uac-r2 ruling, design-4043 §7 (d)): the landing columns are the import writer's on every IP record table.
        IReadOnlyList<string> landing = IpLanding.Columns;

        // Task 064a (uac-r2 review 1, F4): the standing instruction, from-period and scope (task 064: and the service start date and who
        // set it, and when) decide what W5 writes on every open period they reach (a family's DO_NOT_RENEW abandons them all). On the
        // family and the right they are the typed instruction path's alone (task 064c): refused to every generic create and update (an
        // Update Record node, an output mapping, Repair, a caller's body) and never mapped (create-time mapping skips them; a
        // field-mapping push refuses a rule aimed at one).
        string[] renewalInstruction = Sprk.Bff.Api.Services.Ip.Renewals.IpRenewalDecisionWriter.InstructionColumns;

        // Task 030 (uac-r2 conditions §3a): the family is a secure ROOT (SecureChildLineage.NonGrantRoots). Its secure flag and
        // access columns are Spaarke's: refused in a caller's create (walls are task 031's typed writer) and never mapped; a
        // root's kind refuses them to the generic update writers (ParentLineage.SecureRootColumns); field-secured in Dataverse
        // like a matter's. SecureRootAccessColumns is a field of the main file declared before All, so it is set here.
        yield return new RecordTableRule
        {
            Table = "sprk_ipfamily",
            Kind = RecordTableKind.Root,
            TableServerOwnedColumns = Columns([.. SecureRootAccessColumns]),
            // Task 024 (FR-15): a user may type the family's number when creating it (it must be unique: the key refuses a held
            // one), so the display number is fixed after create instead of writer-only; its key copy and the alias stay the server's.
            // The first filing right is chosen through the typed key-field change (IpKeyFieldChange), which checks that the right belongs to the
            // family: refused to every generic create and update and never mapped.
            WriterOnlyColumns = Columns(
                [IpReferenceNumberAllocator.NormColumn, IpReferenceNumberAllocator.AliasColumn, .. landing, .. renewalInstruction, IpKeyFieldChange.FirstFilingColumn]),
            MappingProtectedColumns = Columns(
                ["ownerid", .. referenceNumber, .. SecureRootAccessColumns, .. landing, .. renewalInstruction, IpKeyFieldChange.FirstFilingColumn]),
            FixedAfterCreateColumns = Columns([IpIdentity.IpTypeColumn, IpReferenceNumberAllocator.NumberColumn]),
            PreWriteRules = [IpReferenceNumberAllocator.Rule],
        };

        // Task 030: the family stamp (CoreAncestorResolver.CoreCopyColumns / StampSourceColumns) is the server's on every IP
        // table that carries it: never in a caller's create, never mapped, never changed on a generic update. The create binds
        // it (steps 6½ and 10), the restamper and the key-field change keep it equal to the family.
        string familyStamp = IpFamilyInvariant.StampColumn;

        // Task 030 fix (uac-r2 review K1, 2026-12-09): the right carries a secure flag, Access Permission and security business
        // unit (docs/data-model/sprk_ipright.md; no sprk_accessinheritance), the family's access columns. They are Spaarke's as on
        // the family (walls and their cascade are task 031's typed writer): refused in a caller's create (server-owned, so never
        // mapped either) and on every generic update (fixed after create). The right is a child, so the root kind's update refusal
        // (ParentLineage.SecureRootColumns) does not cover it.
        string[] rightAccessColumns = [.. SecureRootAccessColumns.Where(c =>
            !string.Equals(c, Sprk.Bff.Api.Services.Access.AccessInheritance.Column, StringComparison.OrdinalIgnoreCase))];

        yield return new RecordTableRule
        {
            Table = "sprk_ipright",
            Kind = RecordTableKind.Child,
            TableServerOwnedColumns = Columns([familyStamp, .. rightAccessColumns]),
            // FR-14 (task 023): the lifecycle and the ST.27 state and stage are derived from the stage, never written directly.
            // DEF-31: the record of the values its family gave it (IpFamilyValues) is the application's alone: a caller's create or update never
            // sets or clears it, and a mapping rule never targets it.
            // Task 037b (uac-r2 b2b pass 1, F4 (b)): the family wizard's run key (IpWizardRunKeyRoute.Columns) is the member writer's alone:
            // refused to every generic create and update and never mapped; the member create reaches it through the typed route only.
            // Task 063 (uac-r2 pass 1 F3): the next renewal date is the W3 renewal writer's alone (IpRenewalPeriodWriter, with the period's row
            // in one transaction): refused to every generic create and update and never mapped. A native edit is restored by the engine's
            // next re-send of the open period.
            // DEF-40 (c): the closed reason is the stage change's alone (IpStageChange): a right is created open and then closed there.
            // "Last changed by" (uac-r2 2026-12-23): the person is the server's checked caller (IpKeyChangePerson), never a request or mapped value.
            WriterOnlyColumns = Columns(
            [
                .. IpStatusRules.DerivedColumns, IpStatusRules.ClosedReasonColumn, .. referenceNumber, IpFamilyValues.Column, .. landing, .. IpWizardRunKeyRoute.Columns,
                Sprk.Bff.Api.Services.Ip.Renewals.IpRenewalPeriodWriter.NextRenewalDateColumn, .. renewalInstruction, IpKeyChangePerson.Column,
            ]),
            MappingProtectedColumns = Columns(
            [
                .. IpStatusRules.DerivedColumns, IpStatusRules.ClosedReasonColumn, familyStamp, .. referenceNumber, .. IpIdentity.DerivedColumns,
                IpFamilyValues.Column, .. landing, .. IpWizardRunKeyRoute.Columns, Sprk.Bff.Api.Services.Ip.Renewals.IpRenewalPeriodWriter.NextRenewalDateColumn,
                .. renewalInstruction, IpKeyChangePerson.Column,
                // The two base dates are the right's own (the filing date possibly its parent's, IpInternationalFilingDateRule), and so are its filing
                // type, its parent and its family: never filled by a mapping rule. A create by a person or the family wizard still takes them.
                .. IpBaseDateRule.BaseDateColumns, IpIdentity.FilingTypeColumn, IpClassificationRules.ParentColumn, IpFamilyInvariant.FamilyColumn,
                // The priority claim is what a person or an import states about the right: a mapping rule never states it.
                IpKeyFieldChange.PriorityClaimColumn,
            ]),
            // Task 023 (DEF-8, decided 2026-12-08 on the owner's E1 pattern: lock + typed change, no generic update hook): the stage and
            // closed reason move only through the typed stage change; the procedural parent and the fact columns the classification reads
            // change only through the typed key-field change. The create takes them all but the closed reason (writer-only, above).
            // B4 (owner rule 2026-12-17, uac-r2 option (b)): the two base dates (IpBaseDateRule) change only through the typed base-date
            // change (IpBaseDateChange), which refuses clearing the date an active right's filing type needs; the create takes them.
            // The priority claim is a key detail no rule reads: the create takes it, and it changes only through the typed key-field change.
            FixedAfterCreateColumns = Columns(
            [
                IpIdentity.OfficeColumn, IpIdentity.IpTypeColumn, IpIdentity.FilingTypeColumn,
                IpIdentity.ApplicationNumberColumn, IpIdentity.InternationalNumberColumn, .. IpIdentity.DerivedColumns,
                IpFamilyInvariant.FamilyColumn, familyStamp, .. rightAccessColumns,
                IpClassificationRules.StageColumn, IpStatusRules.ClosedReasonColumn, IpClassificationRules.ParentColumn,
                .. IpClassificationRules.FactColumns.Values, .. IpBaseDateRule.BaseDateColumns, IpKeyFieldChange.PriorityClaimColumn,
            ]),
            // The right's checks in their one order (IpRightChecks: the key-field change runs the same list), then the filing date of a right that
            // takes it from its parent (IpInternationalFilingDateRule; the parent was checked before it), then the create-only base-date
            // rule (owner decision 2026-12-17: a right created straight into an active stage needs its base date), then the create-only
            // approval rule (a right created at Approved to file carries the approval a move there stamps), then the allocator.
            PreWriteRules =
            [
                .. IpRightChecks.All.Select(c => c.Rule), IpInternationalFilingDateRule.CreateRule, IpBaseDateRule.CreateRule, IpCreateApprovalRule.Rule, IpReferenceNumberAllocator.Rule,
            ],
        };

        yield return new RecordTableRule
        {
            Table = "sprk_iprightlink",
            Kind = RecordTableKind.Child,
            TableServerOwnedColumns = Columns(familyStamp),
            // Task 025: the normalised outside number is the BFF's (a caller's value is replaced, as on the right's derived identity columns).
            WriterOnlyColumns = Columns([.. landing]),
            MappingProtectedColumns = Columns([familyStamp, IpLinkRules.OutsideNumberNormColumn, .. landing]),
            // Task 025 (owner 2026-12-08, E1): the columns the link rules decide on are set at create and refused to every generic update, so
            // a stored link is never moved, retyped or re-targeted without them; a typed change runs the rules (DEF-8).
            FixedAfterCreateColumns = Columns([familyStamp, .. IpLinkRules.RuleColumns]),
            PreWriteRules = [IpLinkRules.Rule],
            // Task 025: a link is removed only by the typed route, which keeps the links a filing type requires (IpLinkChange).
            GenericDeleteOnlyRefused = true,
        };
        yield return new RecordTableRule
        {
            Table = "sprk_ipinventor",
            Kind = RecordTableKind.Child,
            WriterOnlyColumns = Columns([.. landing]),
            MappingProtectedColumns = Columns([.. landing]),
            PreWriteRules = [IpPartyRules.Rule],
        };

        // A row on the family copies the family (CoreCopyColumns); a row on a right takes its right's family (one hop). The family
        // lookup is fixed after create: a moved row would keep the old family's stamp, since nothing is filed under the row to
        // cascade from (a right change re-stamps through the restamper's source rule).
        yield return new RecordTableRule
        {
            Table = "sprk_ipinventorlink",
            Kind = RecordTableKind.Child,
            TableServerOwnedColumns = Columns(familyStamp),
            WriterOnlyColumns = Columns([.. landing]),
            MappingProtectedColumns = Columns([familyStamp, .. landing]),
            // Task 035 (DEF-6, owner's E1 pattern): the columns the party rules decide on (the target, the order, the share) and the
            // inherited flag are set at create and refused to every generic update; the typed party change (IpPartyChange) changes
            // them and runs the rules on the row as it will be. A row is never moved to another right or family: it is deleted and
            // created again, so the family stamp never has to follow it.
            FixedAfterCreateColumns = Columns([familyStamp, .. IpPartyRules.InventorLinkRuleColumns, IpFieldOwnership.InheritedFromFamilyColumn]),
            PreWriteRules = [IpPartyRules.Rule],
        };
        yield return new RecordTableRule
        {
            Table = "sprk_ipownership",
            Kind = RecordTableKind.Child,
            TableServerOwnedColumns = Columns(familyStamp),
            WriterOnlyColumns = Columns([.. landing]),
            MappingProtectedColumns = Columns([familyStamp, .. landing]),
            FixedAfterCreateColumns = Columns([familyStamp, .. IpPartyRules.OwnershipRuleColumns, IpFieldOwnership.InheritedFromFamilyColumn]),
            PreWriteRules = [IpPartyRules.Rule],
        };

        // Task 051 (FR-12; design §5.5.6): the trademark class rows and the design items, children of a right. The family stamp
        // is the server's (stamped from the right's family in one hop, CoreAncestorResolver.StampSourceColumns), the landing
        // columns the import writer's. The columns the class and design rules decide on (the right, the class or item number and a
        // class row's filing basis) are set at create and refused to every generic update, so a stored row is never moved or given
        // a basis the office does not allow without the rules (owner's E1 pattern; a typed change is not built). Every other column
        // (status, goods and services, use dates, the design's number, class and representation) stays editable.
        yield return new RecordTableRule
        {
            Table = "sprk_iptrademarkclass",
            Kind = RecordTableKind.Child,
            TableServerOwnedColumns = Columns(familyStamp),
            WriterOnlyColumns = Columns([.. landing]),
            MappingProtectedColumns = Columns([familyStamp, .. landing]),
            FixedAfterCreateColumns = Columns([familyStamp, .. IpClassDesignRules.ClassRuleColumns]),
            PreWriteRules = [IpClassDesignRules.Rule],
            PostCreateRules = [IpClassDesignRules.PostCreateRule],
            AlternateKeyDuplicate = new AlternateKeyConflict(IpRefusalCodes.ClassNumberDuplicate,
                "This right already has a class row with that class number, so the new class row was not created."),
        };
        yield return new RecordTableRule
        {
            Table = "sprk_ipdesignitem",
            Kind = RecordTableKind.Child,
            TableServerOwnedColumns = Columns(familyStamp),
            // The normalised design number is the BFF's (derived from the item number with the shared number normaliser, FR-10): no
            // caller or mapping sets it.
            WriterOnlyColumns = Columns([.. landing, IpClassDesignRules.DesignNumberNormColumn]),
            MappingProtectedColumns = Columns([familyStamp, .. landing, IpClassDesignRules.DesignNumberNormColumn]),
            FixedAfterCreateColumns = Columns([familyStamp, .. IpClassDesignRules.DesignItemRuleColumns]),
            PreWriteRules = [IpClassDesignRules.Rule],
            PostCreateRules = [IpClassDesignRules.PostCreateRule],
            AlternateKeyDuplicate = new AlternateKeyConflict(IpRefusalCodes.DesignItemNumberDuplicate,
                "This right already has a design item with that item number, so the new design item was not created."),
        };

        // Task 063 (slice 063b; FR-21; owner decision 2026-12-17, question A; uac-r2 rulings 2026-12-17 (2) and (3)): a renewal period. Its rows
        // come only from the BFF's app-only writers (W3, IpRenewalPeriodWriter; onboarding's import writer, task 070), so the generic create is
        // refused (GenericCreateOnlyRefused: record_creation.table_unsupported, as for sprk_procedureversion and sprk_playbookrun) and so is
        // the generic delete (GenericDeleteOnlyRefused: record_delete.changed_only_by_its_writer). The generic update stays open, as the user,
        // for the closed allow-list of IpRenewalRules (payer, money, agent confirmation, basis facts), asked first in
        // RefuseFixedAfterCreateColumns: every other column is refused with ip_renewal_column_not_user_editable. The right and the family stamp
        // are fixed after create (declared here too, as on the other IP children); the stamp is the server's; the landing columns are the
        // import writer's; who decided (sprk_decidedbyid) is W5's (uac-r2 060 condition 2). Repair never touches a renewal: its writers set the
        // owner (RecordOwnershipResolver) and the stamp (RecordCreationService.NotCreatedHereTables).
        yield return new RecordTableRule
        {
            Table = "sprk_iprenewal",
            Kind = RecordTableKind.Child,
            TableServerOwnedColumns = Columns(familyStamp),
            // Task 064a (uac-r2 U5): all eight W5 columns (decision, actor, decided by and on, reason, outcome, pipeline, paid on) are the W5
            // writer's alone, and never mapped (IpRenewalW5ColumnGuardTests).
            // Task 064h: the office zone, and (task 064, uac-r2) the period's dates, coverage and identity, are W3's alone: writer-only, never mapped.
            WriterOnlyColumns = Columns(
                [.. landing, .. Sprk.Bff.Api.Services.Ip.Renewals.IpRenewalDecisionRules.W5Columns, Sprk.Bff.Api.Services.Ip.Renewals.IpRenewalPeriodWriter.OfficeZoneColumn,
                    .. Sprk.Bff.Api.Services.Ip.Renewals.IpRenewalPeriodWriter.WriterOnlyPeriodColumns]),
            MappingProtectedColumns = Columns(
            [
                familyStamp, .. landing, .. Sprk.Bff.Api.Services.Ip.Renewals.IpRenewalDecisionRules.W5Columns,
                Sprk.Bff.Api.Services.Ip.Renewals.IpRenewalPeriodWriter.OfficeZoneColumn,
                .. Sprk.Bff.Api.Services.Ip.Renewals.IpRenewalPeriodWriter.WriterOnlyPeriodColumns,
            ]),
            FixedAfterCreateColumns = Columns([familyStamp, Sprk.Bff.Api.Services.Ip.Renewals.IpRenewalRules.RightColumn]),
            GenericCreateOnlyRefused = true,
            GenericDeleteOnlyRefused = true,
        };

        // Task 037b (slice b1; coordinator decision 1, 2026-12-11): a family wizard commit run, the commit's audit anchor (uac-r2 037b
        // condition 1). Created and changed only by its writer (IpWizardRunWriter, as the application): the generic create, update
        // and delete paths refuse the table, Repair never sweeps it, and no field mapping is applied to it. A child of the family:
        // the family stamp is its parent lookup (SecureChildLineage), set by the writer from the family the run is bound to. No
        // column lists: no generic path writes the table at all (as sprk_budgetrevision).
        yield return new RecordTableRule
        {
            Table = "sprk_ipwizardrun",
            Kind = RecordTableKind.Child,
            MappingExclusion = IpWizardRunIsNotMapped,
            CreatedOnlyByItsWriter = true,
        };

        // ── Reference tables (FR-04) ──────────────────────────────────────────────────────────────────────────────────
        // The Spaarke-maintained columns of each (docs/data-model/<table>.md). A filing type's firm columns
        // (sprk_firmnameoverride, sprk_ishidden, sprk_firmsuffixoverride) stay editable.
        string[] content = ["sprk_contentversion", "sprk_sourcenote"];

        yield return new RecordTableRule
        {
            Table = "sprk_ipfilingtype_ref",
            Kind = RecordTableKind.Child,
            FixedAfterCreateColumns = Columns(
            [
                "sprk_name", "sprk_code", "sprk_iptype", "sprk_officecodes", "sprk_treatygroup", "sprk_route", "sprk_filingkind",
                "sprk_subtype", "sprk_parentrule", "sprk_allowedparentcodes", "sprk_parentsameoffice", "sprk_requiredlinktypes",
                "sprk_requiredfacts", "sprk_expectedchildrows", "sprk_formsections", "sprk_numbersuffix",
                "sprk_identitydiscriminator", .. content,
            ]),
            PreWriteRules = [IpReferenceRowProtected],
        };

        yield return new RecordTableRule
        {
            Table = "sprk_iplinktype_ref",
            Kind = RecordTableKind.Child,
            FixedAfterCreateColumns = Columns(
            [
                "sprk_name", "sprk_code", "sprk_affectsterm", "sprk_affectsfilingdeadline", "sprk_inheritsdatesfromparent",
                "sprk_renewalhandledatparent", "sprk_applicablerighttypes", .. content,
            ]),
            PreWriteRules = [IpReferenceRowProtected],
        };

        yield return new RecordTableRule
        {
            Table = "sprk_ipstage_ref",
            Kind = RecordTableKind.Child,
            FixedAfterCreateColumns = Columns(
                ["sprk_name", "sprk_code", "sprk_iptype", "sprk_lifecycle", "sprk_st27state", "sprk_st27stage", "sprk_order", .. content]),
            PreWriteRules = [IpReferenceRowProtected],
        };

        yield return new RecordTableRule
        {
            Table = "sprk_ipclosedreason_ref",
            Kind = RecordTableKind.Child,
            FixedAfterCreateColumns = Columns(
                ["sprk_name", "sprk_code", "sprk_nonroutine", "sprk_st27state", "sprk_continuedinlaterfilings", .. content]),
            PreWriteRules = [IpReferenceRowProtected],
        };
    }

    /// <summary>
    /// The IP values the registry reads, in a nested class so they initialise on first use: a static field of this partial file
    /// could still be unset when <see cref="All"/> (another file) is built.
    /// </summary>
    private static class IpRuleHolder
    {
        internal static readonly IReadOnlyList<string> ReferenceTables =
            ["sprk_ipfilingtype_ref", "sprk_iplinktype_ref", "sprk_ipstage_ref", "sprk_ipclosedreason_ref"];

        internal static readonly PreWriteRule ReferenceRowProtected = new(
            new NamedRule("IpReferenceRowProtected",
                "spaarke-ip-module-r1 FR-04: filing types, link types, stages and closed reasons are Spaarke reference data, created " +
                "only by Spaarke's seed; a create through the write path is refused."),
            (_, _) => Task.FromResult(PreWriteResult.Refuse(PreWriteRefusal.Refused(IpErrorCodes.ReferenceRowProtected,
                "IP reference data (filing types, link types, stages and closed reasons) is maintained by Spaarke and is not created here"))));
    }
}
