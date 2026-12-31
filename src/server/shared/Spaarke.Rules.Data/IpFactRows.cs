using Microsoft.Xrm.Sdk;

namespace Spaarke.Rules.Data;

/// <summary>
/// The columns the facts of an IP right are read with, table by table, each next to the function that makes the fact from a stored row. Names, lists and pure
/// functions: nothing here reads anything.
/// </summary>
/// <remarks>
/// <para><b>A list and its function belong together.</b> Dataverse reports no error for a column that was not asked for: its value is null, like an empty one.
/// <c>IpFactRowsTests</c> holds each pair to the same columns.</para>
/// </remarks>
internal static class IpFactRows
{
    internal const string RightIdColumn = "sprk_iprightid";
    internal const string FamilyIdColumn = "sprk_ipfamilyid";
    internal const string LinkTable = "sprk_iprightlink";
    internal const string OfficeTable = "sprk_countryregion_ref";
    internal const string OfficeIdColumn = "sprk_countryregion_refid";
    internal const string StageTable = "sprk_ipstage_ref";
    internal const string StageIdColumn = "sprk_ipstage_refid";
    internal const string ClosedReasonTable = "sprk_ipclosedreason_ref";
    internal const string ClosedReasonIdColumn = "sprk_ipclosedreason_refid";
    internal const string LinkTypeTable = "sprk_iplinktype_ref";
    internal const string LinkTypeIdColumn = "sprk_iplinktype_refid";
    internal const string FilingTypeTable = "sprk_ipfilingtype_ref";
    internal const string FilingTypeIdColumn = "sprk_ipfilingtype_refid";
    internal const string ClassTable = "sprk_iptrademarkclass";
    internal const string DesignItemTable = "sprk_ipdesignitem";
    internal const string OwnershipTable = "sprk_ipownership";

    /// <summary>The right's next renewal date.</summary>
    internal const string NextRenewalDateColumn = "sprk_nextrenewaldate";

    /// <summary>Whether a link is claimed.</summary>
    internal const string ClaimedColumn = "sprk_claimed";

    /// <summary>The day a renewal was paid.</summary>
    private const string PaidOnColumn = "sprk_paidon";

    /// <summary>What every right that is judged is read with, its ancestors, children and linked rights too.</summary>
    internal static readonly IReadOnlyList<string> RightColumns =
    [
        "sprk_familyid", "sprk_parentrightid", "sprk_filingtypeid", "sprk_officeid", "sprk_stageid", "sprk_closedreasonid", "sprk_lifecycle",
        "sprk_filingdate", "sprk_publicationdate", "sprk_grantdate", "sprk_allowancedate", "sprk_nationalphaseentrydate", "sprk_registrationdate",
        "sprk_designationdate", "sprk_expirydate", NextRenewalDateColumn, "sprk_entitysize", "sprk_markform", "sprk_kindofmark",
        "sprk_languagecode", "sprk_claimscount", "sprk_applicationnumbernorm", "sprk_publicationnumbernorm", "sprk_registrationnumbernorm",
        "sprk_internationalnumbernorm", "sprk_identitynumbernorm", "sprk_identitydiscriminator", "sprk_annuityproviderid",
        "sprk_approvedbyuserid", "sprk_approvedbycontactid", "sprk_approvedtofileon", "sprk_filingbatchid", "sprk_targetfilingdate",
        "sprk_renewalinstruction", "sprk_renewalinstructionfromperiod", "sprk_renewalservicestartdate", "sprk_renewalscope", "sprk_priorityclaim",
    ];

    /// <summary>
    /// What a right is read with that serves only as the origin of another right's filing date (<see cref="IpFactFilingDateParents"/>). <see cref="RightOf"/> of such
    /// a row leaves every other fact null because it was not read, so it never goes into <see cref="IpFactWorld.Rights"/> or <see cref="IpFactWorld.Children"/>.
    /// </summary>
    internal static readonly IReadOnlyList<string> FilingDateParentColumns = ["sprk_filingtypeid", "sprk_filingdate"];

    internal static IpFactRight RightOf(Entity e) => new()
    {
        Id = e.Id,
        FamilyId = Ref(e, "sprk_familyid"),
        ParentId = Ref(e, "sprk_parentrightid"),
        FilingTypeId = Ref(e, "sprk_filingtypeid"),
        OfficeId = Ref(e, "sprk_officeid"),
        StageId = Ref(e, "sprk_stageid"),
        ClosedReasonId = Ref(e, "sprk_closedreasonid"),
        Lifecycle = Opt(e, "sprk_lifecycle"),
        FilingDate = Date(e, "sprk_filingdate"),
        PublicationDate = Date(e, "sprk_publicationdate"),
        GrantDate = Date(e, "sprk_grantdate"),
        AllowanceDate = Date(e, "sprk_allowancedate"),
        NationalPhaseEntryDate = Date(e, "sprk_nationalphaseentrydate"),
        RegistrationDate = Date(e, "sprk_registrationdate"),
        DesignationDate = Date(e, "sprk_designationdate"),
        ExpiryDate = Date(e, "sprk_expirydate"),
        NextRenewalDate = Date(e, NextRenewalDateColumn),
        EntitySize = Opt(e, "sprk_entitysize"),
        MarkForm = Opt(e, "sprk_markform"),
        KindOfMark = Opt(e, "sprk_kindofmark"),
        Language = Str(e, "sprk_languagecode"),
        ClaimsCount = Int(e, "sprk_claimscount"),
        ApplicationNumberNorm = Str(e, "sprk_applicationnumbernorm"),
        PublicationNumberNorm = Str(e, "sprk_publicationnumbernorm"),
        RegistrationNumberNorm = Str(e, "sprk_registrationnumbernorm"),
        InternationalNumberNorm = Str(e, "sprk_internationalnumbernorm"),
        IdentityNumberNorm = Str(e, "sprk_identitynumbernorm"),
        IdentityDiscriminator = Str(e, "sprk_identitydiscriminator"),
        AnnuityProviderId = Ref(e, "sprk_annuityproviderid"),
        ApprovedByUserId = Ref(e, "sprk_approvedbyuserid"),
        ApprovedByContactId = Ref(e, "sprk_approvedbycontactid"),
        ApprovedOn = Date(e, "sprk_approvedtofileon"),
        FilingBatchId = Str(e, "sprk_filingbatchid"),
        TargetFilingDate = Date(e, "sprk_targetfilingdate"),
        RenewalInstruction = Opt(e, "sprk_renewalinstruction"),
        RenewalInstructionFromPeriod = Int(e, "sprk_renewalinstructionfromperiod"),
        RenewalServiceStartDate = Date(e, "sprk_renewalservicestartdate"),
        RenewalScope = Opt(e, "sprk_renewalscope"),
        PriorityClaim = Opt(e, "sprk_priorityclaim"),
    };

    /// <summary>A link between two rights, or to a right outside the portfolio.</summary>
    internal static readonly IReadOnlyList<string> LinkColumns =
    [
        "sprk_fromrightid", "sprk_torightid", "sprk_linktypeid", ClaimedColumn, "sprk_outsideofficeid", "sprk_outsidenumbernorm",
        "sprk_outsidedate",
    ];

    internal static IpFactLink LinkOf(Entity e) => new(
        e.Id, Ref(e, "sprk_fromrightid"), Ref(e, "sprk_torightid"), Ref(e, "sprk_linktypeid"), e.GetAttributeValue<bool?>(ClaimedColumn) ?? false,
        Ref(e, "sprk_outsideofficeid"), Str(e, "sprk_outsidenumbernorm"), Date(e, "sprk_outsidedate"));

    /// <summary>An office and the treaties it belongs to.</summary>
    internal static readonly IReadOnlyList<string> OfficeColumns =
    [
        "sprk_st3code", "sprk_officekind", "sprk_oneclassperapplication", "sprk_onedesignperapplication", "sprk_maxclasses", "sprk_treatypct",
        "sprk_treatyepc", "sprk_treatyup", "sprk_treatymadrid", "sprk_treatyhague", "sprk_treatyparis", "sprk_treatyeu",
    ];

    internal static IpFactOffice OfficeOf(Entity e) => new(e.Id, Str(e, "sprk_st3code"), Opt(e, "sprk_officekind"),
        IpFactCodes.Treaties(Flag(e, "sprk_treatypct"), Flag(e, "sprk_treatyepc"), Flag(e, "sprk_treatyup"), Flag(e, "sprk_treatymadrid"),
            Flag(e, "sprk_treatyhague"), Flag(e, "sprk_treatyparis"), Flag(e, "sprk_treatyeu")),
        Flag(e, "sprk_oneclassperapplication"), Int(e, "sprk_maxclasses"), Flag(e, "sprk_onedesignperapplication"));

    /// <summary>A stage of the catalog.</summary>
    internal static readonly IReadOnlyList<string> StageColumns =
    [
        "sprk_code", "sprk_lifecycle", "sprk_st27state", "sprk_contentversion",
    ];

    internal static IpFactStage StageOf(Entity e) => new(
        e.Id, Str(e, "sprk_code"), Opt(e, "sprk_lifecycle"), Opt(e, "sprk_st27state"), Str(e, "sprk_contentversion"));

    /// <summary>A reason a right is closed for.</summary>
    internal static readonly IReadOnlyList<string> ClosedReasonColumns =
    [
        "sprk_code", "sprk_continuedinlaterfilings", "sprk_st27state", "sprk_contentversion",
    ];

    internal static IpFactClosedReason ClosedReasonOf(Entity e) => new(e.Id, Str(e, "sprk_code"), e.GetAttributeValue<bool?>("sprk_continuedinlaterfilings"),
        Opt(e, "sprk_st27state"), Str(e, "sprk_contentversion"));

    /// <summary>A link type and its four flags.</summary>
    internal static readonly IReadOnlyList<string> LinkTypeColumns =
    [
        "sprk_code", "sprk_affectsterm", "sprk_affectsfilingdeadline", "sprk_inheritsdatesfromparent", "sprk_renewalhandledatparent",
        "sprk_contentversion",
    ];

    internal static IpFactLinkType LinkTypeOf(Entity e) => new(e.Id, Str(e, "sprk_code"), Flag(e, "sprk_affectsterm"), Flag(e, "sprk_affectsfilingdeadline"),
        Flag(e, "sprk_inheritsdatesfromparent"), Flag(e, "sprk_renewalhandledatparent"), Str(e, "sprk_contentversion"));

    /// <summary>A filing type.</summary>
    internal static readonly IReadOnlyList<string> FilingTypeColumns =
    [
        "sprk_code", "sprk_route", "sprk_filingkind", "sprk_subtype", "sprk_iptype", "sprk_contentversion",
    ];

    internal static IpFactFilingType FilingTypeOf(Entity e) => new(e.Id, Str(e, "sprk_code"), Opt(e, "sprk_route"), Opt(e, "sprk_filingkind"), Opt(e, "sprk_subtype"),
        Opt(e, "sprk_iptype"), Str(e, "sprk_contentversion"));

    /// <summary>The family of a right.</summary>
    internal static readonly IReadOnlyList<string> FamilyColumns =
    [
        "sprk_iptype", "sprk_firstfilingrightid", "sprk_earliestprioritydate", "sprk_clientid", "sprk_renewalinstruction",
        "sprk_renewalinstructionfromperiod", "sprk_renewalservicestartdate", "sprk_renewalscope",
    ];

    internal static IpFactFamily FamilyOf(Entity e) => new(e.Id, Opt(e, "sprk_iptype"), Ref(e, "sprk_firstfilingrightid"), Date(e, "sprk_earliestprioritydate"),
        Ref(e, "sprk_clientid"), Opt(e, "sprk_renewalinstruction"), Int(e, "sprk_renewalinstructionfromperiod"),
        Date(e, "sprk_renewalservicestartdate"), Opt(e, "sprk_renewalscope"));

    /// <summary>A class of a trademark.</summary>
    internal static readonly IReadOnlyList<string> ClassColumns =
    [
        "sprk_niceclass", "sprk_niceedition", "sprk_filingbasis", "sprk_status", "sprk_firstusedate", "sprk_firstuseincommercedate",
    ];

    internal static IpFactClass ClassOf(Entity e) => new(e.Id, Int(e, "sprk_niceclass"), Str(e, "sprk_niceedition"), Opt(e, "sprk_filingbasis"), Opt(e, "sprk_status"),
        Date(e, "sprk_firstusedate"), Date(e, "sprk_firstuseincommercedate"));

    /// <summary>An item of a design.</summary>
    internal static readonly IReadOnlyList<string> DesignItemColumns =
    [
        "sprk_itemnumber", "sprk_locarnoclass", "sprk_status",
    ];

    internal static IpFactDesignItem DesignItemOf(Entity e) => new(e.Id, Int(e, "sprk_itemnumber"), Str(e, "sprk_locarnoclass"), Opt(e, "sprk_status"));

    /// <summary>A renewal row: what the history is judged by (<see cref="IpRenewalHistorySource.Columns"/>), and the paid date.</summary>
    internal static readonly IReadOnlyList<string> RenewalColumns = [.. IpRenewalHistorySource.Columns, PaidOnColumn];

    internal static IpFactRenewal RenewalOf(Entity e) => new(Ref(e, IpRenewalRowColumns.RightColumn), Int(e, IpRenewalRowColumns.PeriodColumn),
        Opt(e, IpRenewalRowColumns.OutcomeColumn), Date(e, PaidOnColumn), Int(e, IpRenewalRowColumns.PeriodsCoveredColumn))
    {
        Id = e.Id,
        DesignItemId = Ref(e, IpRenewalRowColumns.DesignItemColumn),
        CreatedBy = Ref(e, IpRenewalRowColumns.CreatedByColumn),
        CreatedOnBehalfBy = Ref(e, IpRenewalRowColumns.CreatedOnBehalfByColumn),
    };

    /// <summary>An owner of a right or of a family.</summary>
    internal static readonly IReadOnlyList<string> OwnershipColumns =
    [
        "sprk_familyid", "sprk_rightid", "sprk_organizationid", "sprk_contactid", "sprk_ownershiprole", "sprk_sharepercent", "sprk_fromdate",
        "sprk_todate", "sprk_recordedatofficedate", "sprk_inheritedfromfamily",
    ];

    internal static IpOwnership.OwnershipRow OwnershipOf(Entity e) => new(
        e.Id, Ref(e, "sprk_organizationid"), Ref(e, "sprk_contactid"), Opt(e, "sprk_ownershiprole"), e.GetAttributeValue<decimal?>("sprk_sharepercent"),
        Date(e, "sprk_fromdate"), Date(e, "sprk_todate"), Date(e, "sprk_recordedatofficedate"), Ref(e, "sprk_familyid"), Ref(e, "sprk_rightid"),
        e.GetAttributeValue<bool?>("sprk_inheritedfromfamily") ?? false);

    private static Guid? Ref(Entity e, string column) => e.GetAttributeValue<EntityReference>(column)?.Id is { } id && id != Guid.Empty ? id : null;

    private static long? Opt(Entity e, string column) => e.GetAttributeValue<OptionSetValue>(column)?.Value;

    private static DateOnly? Date(Entity e, string column) =>
        e.GetAttributeValue<DateTime?>(column) is { } value ? DateOnly.FromDateTime(value) : null;

    private static string? Str(Entity e, string column) => e.GetAttributeValue<string>(column);

    private static int? Int(Entity e, string column) => e.GetAttributeValue<int?>(column);

    private static bool Flag(Entity e, string column) => e.GetAttributeValue<bool?>(column) ?? false;
}
