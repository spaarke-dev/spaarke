using Spaarke.Dataverse.Invariants;

namespace Spaarke.Dataverse.Ip;

/// <summary>How a rule core refuses (task 029b): the BFF maps each to its own refusal, the registry to a rejection.</summary>
public enum IpFindingKind
{
    /// <summary>The row breaks the rule.</summary>
    Refused,

    /// <summary>The rule could not decide (a record it reads could not be read): fail closed.</summary>
    Undecided,

    /// <summary>A record the row names does not exist (the BFF's uniform not-found).</summary>
    NotFound,
}

/// <summary>A rule core's refusal: its kind, stable code and explanation (the explanation may quote codes, never row values).</summary>
public sealed record IpFinding(IpFindingKind Kind, string Code, string Detail)
{
    /// <summary>The row breaks the rule.</summary>
    public static IpFinding Refused(string code, string detail) => new(IpFindingKind.Refused, code, detail);

    /// <summary>The rule could not decide.</summary>
    public static IpFinding Undecided(string code, string detail) => new(IpFindingKind.Undecided, code, detail);

    /// <summary>A record the row names does not exist.</summary>
    public static IpFinding NotFound(string detail) => new(IpFindingKind.NotFound, IpRefusalCodes.RecordNotFound, detail);
}

/// <summary>
/// Where a staged rule core got to (task 029b): decided, derived, or waiting for facts. A host with a fixed snapshot treats
/// <see cref="Pending"/> as undecided (every fact was asked for up front); the BFF loads the facts and runs the core again, so
/// it reads exactly what the rule read before the move, in the same order.
/// </summary>
public abstract record IpRuleStep
{
    private IpRuleStep()
    {
    }

    /// <summary>Admitted: no finding.</summary>
    public static IpRuleStep Admit { get; } = new Decided(null);

    /// <summary>The rule decided: <see cref="Finding"/> is its refusal, or <c>null</c> when the row is admitted.</summary>
    public sealed record Decided(IpFinding? Finding) : IpRuleStep;

    /// <summary>The identity core derived the right's identity columns.</summary>
    public sealed record Derived(IpIdentityValues Values) : IpRuleStep;

    /// <summary>The core admits the row and fills these columns (task 029c: a link's outside number key copy).</summary>
    public sealed record Add(IReadOnlyDictionary<string, object?> Columns) : IpRuleStep;

    /// <summary>The status core decided (task 029d): its finding or derived columns, with the stage and closed reason it read.</summary>
    public sealed record Status(IpStatusOutcome Outcome) : IpRuleStep;

    /// <summary>The core needs these facts before it can go on.</summary>
    public sealed record Pending(IReadOnlyList<ReferenceFactRequest> Facts) : IpRuleStep;

    /// <summary>
    /// Reads <paramref name="kind"/>'s fact about <paramref name="key"/>: <c>null</c> with the value when it was read; otherwise the step
    /// to stop at (pending when not loaded, not-found when the record does not exist, undecided
    /// <see cref="IpRefusalCodes.CheckFailed"/> when it could not be read). <paramref name="subject"/> is what could then not be decided
    /// ("its identity", "the link").
    /// </summary>
    internal static IpRuleStep? Read<T>(
        IReferenceSnapshot refs, ReferenceFactKind<Guid, IpCallerRead<T>> kind, Guid key, string what, string subject, out T? value)
        where T : class
    {
        value = null;
        var fact = refs.Lookup(kind, key);
        if (!fact.IsLoaded)
            return new Pending([kind.For(key)]);
        if (!fact.TryGetValue(out var read) || read is null)
            return new Decided(IpFinding.NotFound($"{what} does not exist"));
        return StateStep(read.State, what, subject) ?? Assign(read.Value, out value);

        static IpRuleStep? Assign(T? read, out T? into)
        {
            into = read;
            return null;
        }
    }

    /// <summary>The step a read state stops at: <c>null</c> for <see cref="IpReadState.Read"/>.</summary>
    internal static IpRuleStep? StateStep(IpReadState state, string what, string subject) => state switch
    {
        IpReadState.Read => null,
        IpReadState.Missing => new Decided(IpFinding.NotFound($"{what} does not exist")),
        _ => new Decided(IpFinding.Undecided(IpRefusalCodes.CheckFailed, $"{what} could not be read, so {subject} could not be decided")),
    };
}

/// <summary>
/// spaarke-ip-module-r1 FR-09 (D-IP-03), moved from the BFF's <c>IpFamilyInvariant</c> in task 029b: every right belongs to exactly
/// one family. Pure: it reads only the row.
/// </summary>
public static class IpFamilyRules
{
    /// <summary>The right's family lookup.</summary>
    public const string FamilyColumn = IpNumbering.FamilyColumn;

    /// <summary>The refusal for a right of <paramref name="table"/> that names no family (<paramref name="familyId"/>); <c>null</c> otherwise.</summary>
    public static IpFinding? Check(string table, Guid? familyId) =>
        string.Equals(table, IpNumbering.RightTable, StringComparison.OrdinalIgnoreCase) && familyId is null
            ? IpFinding.Refused(IpRefusalCodes.FamilyMissing, "every IP right belongs to exactly one family, and this one names none")
            : null;
}

/// <summary>A right's derived identity columns (FR-10, design §5.3).</summary>
public sealed record IpIdentityValues(string? ApplicationNumberNorm, string? InternationalNumberNorm, string? IdentityNumber, string Discriminator)
{
    /// <summary>The values by column.</summary>
    public IReadOnlyDictionary<string, object?> ToColumns() => new Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase)
    {
        [IpIdentityRules.ApplicationNumberNormColumn] = ApplicationNumberNorm,
        [IpIdentityRules.InternationalNumberNormColumn] = InternationalNumberNorm,
        [IpIdentityRules.IdentityNumberColumn] = IdentityNumber,
        [IpIdentityRules.DiscriminatorColumn] = Discriminator,
    };
}

/// <summary>What the identity core reads of a right: its filing type, office and printed numbers.</summary>
public sealed record IpIdentityRow(Guid? FilingTypeId, Guid? OfficeId, string? ApplicationNumber, string? InternationalNumber);

/// <summary>
/// spaarke-ip-module-r1 FR-10 (design §5.3), moved from the BFF's <c>IpIdentity</c> in task 029b: a right's identity is its office,
/// IP type, identity number and discriminator. The identity number is office-canonical (DEF-27,
/// <see cref="IpNumberNormalizer.IdentityNumber"/>); the discriminator is the filing type's part, else <see cref="BaseDiscriminator"/>.
/// Pure: the filing type and office come from <see cref="IpRuleFacts"/>.
/// </summary>
public static class IpIdentityRules
{
    /// <summary>The printed application number.</summary>
    public const string ApplicationNumberColumn = "sprk_applicationnumber";

    /// <summary>The application number's key copy.</summary>
    public const string ApplicationNumberNormColumn = "sprk_applicationnumbernorm";

    /// <summary>The printed international number.</summary>
    public const string InternationalNumberColumn = "sprk_internationalnumber";

    /// <summary>The international number's key copy.</summary>
    public const string InternationalNumberNormColumn = "sprk_internationalnumbernorm";

    /// <summary>The office-canonical identity number.</summary>
    public const string IdentityNumberColumn = "sprk_identitynumbernorm";

    /// <summary>The identity discriminator (never null).</summary>
    public const string DiscriminatorColumn = "sprk_identitydiscriminator";

    /// <summary>The filing type's discriminator part.</summary>
    public const string FilingTypeDiscriminatorColumn = "sprk_identitydiscriminator";

    /// <summary>The discriminator of a right whose filing type names no part.</summary>
    public const string BaseDiscriminator = "BASE";

    /// <summary>
    /// The identity columns of a right at the office with ST.3 code <paramref name="officeSt3Code"/> (<c>null</c> for none), with the
    /// printed numbers given and the filing type's <paramref name="discriminatorPart"/>.
    /// </summary>
    public static IpIdentityValues Derive(
        string? officeSt3Code, string? applicationNumber, string? internationalNumber, string? discriminatorPart)
    {
        var application = IpNumberNormalizer.Normalise(applicationNumber);
        var international = IpNumberNormalizer.Normalise(internationalNumber);
        var identity = IpNumberNormalizer.IdentityNumber(officeSt3Code, applicationNumber)
                       ?? IpNumberNormalizer.IdentityNumber(officeSt3Code, internationalNumber);
        var part = string.IsNullOrWhiteSpace(discriminatorPart) ? null : discriminatorPart.Trim().ToUpperInvariant();
        return new IpIdentityValues(application, international, identity, part ?? BaseDiscriminator);
    }

    /// <summary>The facts <see cref="Plan"/> can ask for, keyed on the row's own lookups (contract §2.2).</summary>
    public static IReadOnlyList<ReferenceFactRequest> FactsFor(IpIdentityRow row)
    {
        ArgumentNullException.ThrowIfNull(row);
        var facts = new List<ReferenceFactRequest>(2);
        if (row.FilingTypeId is { } filingType)
            facts.Add(IpRuleFacts.FilingTypeDiscriminator.For(filingType));
        if (row.OfficeId is { } office)
            facts.Add(IpRuleFacts.Office.For(office));
        return facts;
    }

    /// <summary>
    /// The right's identity: the filing type's discriminator part is read first, then the office's code (a right with no office keys
    /// the plain form). A record that does not exist is not-found; one that cannot be read is undecided (fail closed).
    /// </summary>
    public static IpRuleStep Plan(IpIdentityRow row, IReferenceSnapshot refs)
    {
        ArgumentNullException.ThrowIfNull(row);
        ArgumentNullException.ThrowIfNull(refs);

        string? part = null;
        if (row.FilingTypeId is { } filingTypeId)
        {
            if (IpRuleStep.Read(refs, IpRuleFacts.FilingTypeDiscriminator, filingTypeId, "the right's filing type", "its identity", out var text) is { } stop)
                return stop;
            part = text?.Text;
        }

        string? officeCode = null;
        if (row.OfficeId is { } officeId)
        {
            if (IpRuleStep.Read(refs, IpRuleFacts.Office, officeId, "the right's office", "its identity", out var office) is { } stop)
                return stop;
            officeCode = office?.Code;
        }

        return new IpRuleStep.Derived(Derive(officeCode, row.ApplicationNumber, row.InternationalNumber, part));
    }
}
