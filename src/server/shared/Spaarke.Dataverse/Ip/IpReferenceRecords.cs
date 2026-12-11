namespace Spaarke.Dataverse.Ip;

/// <summary>
/// An office (<c>sprk_countryregion_ref</c>) as the classification rules read it: its code, kind and treaty flags (design §5.4). Task 051
/// adds the one-class and one-design flags (FR-12, <c>sprk_oneclassperapplication</c>, <c>sprk_onedesignperapplication</c>) as trailing
/// parameters that default to <c>false</c>: only the class and design rules read them, so a host that supplies an office without them
/// answers "no limit" to those rules alone.
/// </summary>
public sealed record IpOffice(
    Guid Id, string Code, long Kind, bool Pct, bool Epc, bool Madrid, bool Hague, bool Eu,
    bool OneClassPerApplication = false, bool OneDesignPerApplication = false)
{
    /// <summary>Office kind National (<c>sprk_officekind</c>); Regional is 100000001 and International 100000002.</summary>
    public const long NationalKind = 100000000;

    /// <summary>Whether the office is a national office.</summary>
    public bool IsNational => Kind == NationalKind;

    /// <summary>Whether the office's flag for <paramref name="group"/> is Yes (never for <see cref="IpTreatyGroup.None"/>).</summary>
    public bool HasFlag(IpTreatyGroup group) => group switch
    {
        IpTreatyGroup.Pct => Pct,
        IpTreatyGroup.Epc => Epc,
        IpTreatyGroup.Madrid => Madrid,
        IpTreatyGroup.Hague => Hague,
        IpTreatyGroup.Eu => Eu,
        _ => false,
    };
}

/// <summary>The filing type's treaty group (<c>sprk_treatygroup</c>, local choice from 659490000): offices read from the office flags.</summary>
public enum IpTreatyGroup : long
{
    /// <summary>Any PCT national office.</summary>
    Pct = 659490000,

    /// <summary>Any EPC state.</summary>
    Epc = 659490001,

    /// <summary>Any Madrid member.</summary>
    Madrid = 659490002,

    /// <summary>Any Hague member.</summary>
    Hague = 659490003,

    /// <summary>Any EU member state.</summary>
    Eu = 659490004,

    /// <summary>No group: the office list alone (empty = any national office).</summary>
    None = 659490005,
}

/// <summary>The filing type's parent rule (<c>sprk_parentrule</c>, local choice from 659490000).</summary>
public enum IpParentRule : long
{
    /// <summary>The right takes no procedural parent.</summary>
    None = 659490000,

    /// <summary>A parent may be named.</summary>
    Optional = 659490001,

    /// <summary>A parent must be named.</summary>
    Required = 659490002,
}

/// <summary>
/// A filing type (<c>sprk_ipfilingtype_ref</c>) as the classification rules read it. Spaarke reference data (FR-04): every column
/// here is Spaarke-maintained, so it is the same for every firm.
/// </summary>
public sealed record IpFilingType(
    Guid Id, string Code, long IpType, IReadOnlyList<string> OfficeCodes, IpTreatyGroup TreatyGroup, IpParentRule ParentRule,
    IReadOnlyList<string> AllowedParentCodes, bool ParentSameOffice, IReadOnlyList<string> RequiredLinkTypes,
    IReadOnlyList<string> RequiredFacts, long? Route = null, long? FilingKind = null, long? Subtype = null, bool IsActive = true,
    bool IsHidden = false)
{
    /// <summary>Value equality, the code lists by their elements in order (<see cref="IpValueEquality"/>; task 029e).</summary>
    public bool Equals(IpFilingType? other) =>
        other is not null && Id == other.Id && string.Equals(Code, other.Code, StringComparison.Ordinal) && IpType == other.IpType
        && IpValueEquality.ListEquals(OfficeCodes, other.OfficeCodes) && TreatyGroup == other.TreatyGroup && ParentRule == other.ParentRule
        && IpValueEquality.ListEquals(AllowedParentCodes, other.AllowedParentCodes) && ParentSameOffice == other.ParentSameOffice
        && IpValueEquality.ListEquals(RequiredLinkTypes, other.RequiredLinkTypes) && IpValueEquality.ListEquals(RequiredFacts, other.RequiredFacts)
        && Route == other.Route && FilingKind == other.FilingKind && Subtype == other.Subtype && IsActive == other.IsActive
        && IsHidden == other.IsHidden;

    /// <inheritdoc/>
    public override int GetHashCode()
    {
        var hash = new HashCode();
        hash.Add(Id);
        hash.Add(Code, StringComparer.Ordinal);
        hash.Add(IpType);
        hash.Add(IpValueEquality.ListHash(OfficeCodes));
        hash.Add(TreatyGroup);
        hash.Add(ParentRule);
        hash.Add(IpValueEquality.ListHash(AllowedParentCodes));
        hash.Add(ParentSameOffice);
        hash.Add(IpValueEquality.ListHash(RequiredLinkTypes));
        hash.Add(IpValueEquality.ListHash(RequiredFacts));
        hash.Add(Route);
        hash.Add(FilingKind);
        hash.Add(Subtype);
        hash.Add(IsActive);
        hash.Add(IsHidden);
        return hash.ToHashCode();
    }

    /// <summary>The prefix of a generic filing type's code (valid at any office of its kind or group): <c>XX-PAT-APP</c>.</summary>
    public const string GenericPrefix = "XX-";

    /// <summary>Whether this is a generic filing type (code <see cref="GenericPrefix"/>).</summary>
    public bool IsGeneric => Code.StartsWith(GenericPrefix, StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// Whether the filing type is valid at <paramref name="office"/> (task 016 notes, "How an office set is expressed"): the
    /// office is in the code list, OR it matches the treaty group (the group's flag is Yes AND the office is a national office:
    /// regional rows carry flags too, and a rule that means them names them in the list), OR the group is None with an empty list
    /// and the office is a national office. Pure.
    /// </summary>
    public bool IsValidAt(IpOffice office)
    {
        ArgumentNullException.ThrowIfNull(office);
        if (OfficeCodes.Contains(office.Code, StringComparer.OrdinalIgnoreCase))
            return true;
        if (TreatyGroup != IpTreatyGroup.None)
            return office.IsNational && office.HasFlag(TreatyGroup);
        return OfficeCodes.Count == 0 && office.IsNational;
    }
}
