using Microsoft.Xrm.Sdk;
using Spaarke.Dataverse;
using Sprk.Bff.Api.Tests.TestInfrastructure;

namespace Sprk.Bff.Api.Tests.Shared.Ip;

/// <summary>
/// spaarke-ip-module-r1 task 061 (uac-r2 conditions §1, §3c, §4): one patent family over <see cref="InMemoryEntityWorld"/>, for the fact read's
/// access tests and its route tests. Family <see cref="FamilyId"/> holds the open right <see cref="Open"/> (a US national stage with two
/// claimed priority links) and a right behind the wall, <see cref="Walled"/>; the links point at <see cref="ReadableTarget"/> (another family,
/// readable) and <see cref="WalledTarget"/> (another family, behind the wall, claimed LATER than the readable one so the right's earliest
/// priority is the same for an insider and an outsider).
/// </summary>
public sealed class IpFactsScenario
{
    public static readonly Guid FamilyId = Guid.Parse("a0610000-0000-4000-8000-0000000000f1");
    public static readonly Guid OtherFamilyId = Guid.Parse("a0610000-0000-4000-8000-0000000000f2");
    public static readonly Guid ClientId = Guid.Parse("a0610000-0000-4000-8000-0000000000c1");
    public static readonly Guid Open = Guid.Parse("a0610000-0000-4000-8000-0000000000a1");
    public static readonly Guid Walled = Guid.Parse("a0610000-0000-4000-8000-0000000000a2");
    public static readonly Guid ReadableTarget = Guid.Parse("a0610000-0000-4000-8000-0000000000a3");
    public static readonly Guid WalledTarget = Guid.Parse("a0610000-0000-4000-8000-0000000000a4");
    public static readonly Guid Unknown = Guid.Parse("a0610000-0000-4000-8000-0000000000ff");
    public static readonly Guid ReadableLink = Guid.Parse("a0610000-0000-4000-8000-0000000000b1");
    public static readonly Guid WalledLink = Guid.Parse("a0610000-0000-4000-8000-0000000000b2");
    public static readonly Guid PriorityType = Guid.Parse("a0610000-0000-4000-8000-0000000000d1");
    public static readonly Guid FilingType = Guid.Parse("a0610000-0000-4000-8000-0000000000d2");
    public static readonly Guid Office = Guid.Parse("a0610000-0000-4000-8000-0000000000d3");
    public static readonly Guid Stage = Guid.Parse("a0610000-0000-4000-8000-0000000000d4");
    public static readonly Guid Owner = Guid.Parse("a0610000-0000-4000-8000-0000000000e1");
    public static readonly Guid OwnerRow = Guid.Parse("a0610000-0000-4000-8000-0000000000e2");

    /// <summary>The caller's Entra object id and their Dataverse systemuser.</summary>
    public static readonly Guid CallerOid = Guid.Parse("a0610000-0000-4000-8000-0000000000aa");
    public static readonly Guid CallerSystemUser = Guid.Parse("a0610000-0000-4000-8000-0000000000ab");

    private const string RightSet = "sprk_iprights";

    public InMemoryEntityWorld World { get; } = new();

    public IpFactsScenario()
    {
        var w = World;
        w.Add("systemuser", CallerSystemUser, ("azureactivedirectoryobjectid", CallerOid), ("isdisabled", false));
        w.Add("sprk_countryregion_ref", Office, ("sprk_st3code", "US"), ("sprk_officekind", InMemoryEntityWorld.Opt(100000000)),
            ("sprk_treatypct", true), ("sprk_treatyparis", true), ("sprk_oneclassperapplication", false), ("sprk_onedesignperapplication", false));
        w.Add("sprk_ipfilingtype_ref", FilingType, ("sprk_code", "US-PAT-NS"), ("sprk_route", InMemoryEntityWorld.Opt(659490002)),
            ("sprk_filingkind", InMemoryEntityWorld.Opt(659490000)), ("sprk_subtype", InMemoryEntityWorld.Opt(659490000)),
            ("sprk_iptype", InMemoryEntityWorld.Opt(659490000)), ("sprk_contentversion", "ip-ref-test.1"));
        w.Add("sprk_ipstage_ref", Stage, ("sprk_code", "FILED"), ("sprk_lifecycle", InMemoryEntityWorld.Opt(659490001)),
            ("sprk_st27state", InMemoryEntityWorld.Opt(659490000)), ("sprk_contentversion", "ip-ref-test.1"));
        w.Add("sprk_iplinktype_ref", PriorityType, ("sprk_code", "PRIORITY"), ("sprk_affectsfilingdeadline", true),
            ("sprk_contentversion", "ip-ref-test.1"));
        w.Add("sprk_ipfamily", FamilyId, ("sprk_iptype", InMemoryEntityWorld.Opt(659490000)), ("sprk_clientid", InMemoryEntityWorld.Ref("sprk_organization", ClientId)),
            ("sprk_firstfilingrightid", InMemoryEntityWorld.Ref("sprk_ipright", ReadableTarget)));
        w.Add("sprk_ipfamily", OtherFamilyId, ("sprk_iptype", InMemoryEntityWorld.Opt(659490000)));

        AddRight(Open, FamilyId, "2026-07-15");
        AddRight(Walled, FamilyId, "2026-08-01");
        AddRight(ReadableTarget, OtherFamilyId, "2024-01-15");
        AddRight(WalledTarget, OtherFamilyId, "2024-06-01");

        w.Add("sprk_iprightlink", ReadableLink, ("sprk_fromrightid", InMemoryEntityWorld.Ref("sprk_ipright", Open)),
            ("sprk_torightid", InMemoryEntityWorld.Ref("sprk_ipright", ReadableTarget)),
            ("sprk_linktypeid", InMemoryEntityWorld.Ref("sprk_iplinktype_ref", PriorityType)), ("sprk_claimed", true));
        w.Add("sprk_iprightlink", WalledLink, ("sprk_fromrightid", InMemoryEntityWorld.Ref("sprk_ipright", Open)),
            ("sprk_torightid", InMemoryEntityWorld.Ref("sprk_ipright", WalledTarget)),
            ("sprk_linktypeid", InMemoryEntityWorld.Ref("sprk_iplinktype_ref", PriorityType)), ("sprk_claimed", true));
        w.Add("sprk_ipownership", OwnerRow, ("sprk_familyid", InMemoryEntityWorld.Ref("sprk_ipfamily", FamilyId)),
            ("sprk_organizationid", InMemoryEntityWorld.Ref("sprk_organization", Owner)), ("sprk_ownershiprole", InMemoryEntityWorld.Opt(100000000)),
            ("sprk_sharepercent", 100m), ("sprk_fromdate", InMemoryEntityWorld.Day("2024-01-15")));
    }

    /// <summary>The right to read the renewal table, as Dataverse names it.</summary>
    public const string ReadRenewals = "prvReadsprk_iprenewal";

    /// <summary>An insider: Read on every right of the scenario, and on every renewal row and Decision Record that is stored when this is called.</summary>
    public CallerRecordAccessProbeDouble Insider() => ProbeFor(Open, Walled, ReadableTarget, WalledTarget);

    /// <summary>An outsider: Read on the open right and the readable target; no access to the walled right or the walled target. As the insider, Read on the
    /// renewal rows and Decision Records that are stored.</summary>
    public CallerRecordAccessProbeDouble Outsider()
    {
        var probe = ProbeFor(Open, ReadableTarget);
        probe.AnswerAppOnly(CallerSystemUser, RightSet, Walled, AccessRights.None);
        probe.AnswerAppOnly(CallerSystemUser, RightSet, WalledTarget, AccessRights.None);
        return probe;
    }

    private CallerRecordAccessProbeDouble ProbeFor(params Guid[] readable)
    {
        var probe = new CallerRecordAccessProbeDouble();
        probe.AnswerAppOnly(CallerSystemUser, "sprk_ipfamilies", FamilyId, AccessRights.Read);
        probe.AnswerAppOnly(CallerSystemUser, "sprk_ipfamilies", OtherFamilyId, AccessRights.Read);
        foreach (var id in readable)
            probe.AnswerAppOnly(CallerSystemUser, RightSet, id, AccessRights.Read);
        return WithRenewals(probe);
    }

    /// <summary>Gives the caller Read on the renewal table, and on every renewal row and Decision Record that is stored now.</summary>
    public CallerRecordAccessProbeDouble WithRenewals(CallerRecordAccessProbeDouble probe)
    {
        probe.HoldsAppOnly(CallerSystemUser, ReadRenewals);
        foreach (var (table, set) in new[] { ("sprk_iprenewal", "sprk_iprenewals"), ("sprk_decisionrecord", "sprk_decisionrecords") })
        {
            foreach (var id in World.IdsOf(table))
                probe.AnswerAppOnly(CallerSystemUser, set, id, AccessRights.Read);
        }

        return probe;
    }

    /// <summary>Adds a Pending US national-stage right with a filing date; an extra column set is applied after.</summary>
    public Entity AddRight(Guid id, Guid family, string filingDate, params (string Column, object? Value)[] more)
    {
        var row = World.Add("sprk_ipright", id,
            ("sprk_familyid", InMemoryEntityWorld.Ref("sprk_ipfamily", family)),
            ("sprk_filingtypeid", InMemoryEntityWorld.Ref("sprk_ipfilingtype_ref", FilingType)),
            ("sprk_officeid", InMemoryEntityWorld.Ref("sprk_countryregion_ref", Office)),
            ("sprk_stageid", InMemoryEntityWorld.Ref("sprk_ipstage_ref", Stage)),
            ("sprk_lifecycle", InMemoryEntityWorld.Opt(659490001)),
            ("sprk_filingdate", InMemoryEntityWorld.Day(filingDate)),
            ("sprk_identitydiscriminator", "BASE"));
        foreach (var (column, value) in more)
        {
            if (value is not null)
                row[column] = value;
        }

        return row;
    }
}
