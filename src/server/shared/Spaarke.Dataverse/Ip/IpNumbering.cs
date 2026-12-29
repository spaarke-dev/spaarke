using System.Globalization;
using System.Text.RegularExpressions;
using Spaarke.Dataverse.Invariants;

namespace Spaarke.Dataverse.Ip;

/// <summary>
/// spaarke-ip-module-r1 task 024 (FR-15) as moved by task 029a (DEF-24, #4043): the ONE implementation of how a family or right is
/// numbered and of when a named number collides. Pure: it decides over the row's values and the reference facts the host loaded
/// (<see cref="IpFacts"/>), and reads nothing itself. The BFF's <c>IpReferenceNumberAllocator</c> loads the facts and runs the write
/// with its duplicate-key retry around it; onboarding's job reaches it through the registry cores
/// (<see cref="IpReferenceNumberDerivation"/>, <see cref="IpNumberCollisionCheck"/>).
/// </summary>
/// <remarks>
/// <para><b>Staged facts.</b> <see cref="Plan"/> reads the facts in the order the allocator always read them and stops at the first
/// refusal, so it asks for a fact only when it needs it: when one is not loaded it returns <see cref="IpNumberingStep.Pending"/> with
/// what to load next. The BFF loads that and runs it again, so its reads are what they were before the move; a host with a fixed
/// snapshot (the registry) treats Pending as undecided and refuses.</para>
/// <para>ADR-010: static pure functions; no DI registration.</para>
/// </remarks>
public static class IpNumbering
{
    /// <summary>The family table.</summary>
    public const string FamilyTable = "sprk_ipfamily";

    /// <summary>The right table.</summary>
    public const string RightTable = "sprk_ipright";

    /// <summary>The display number (Text 100).</summary>
    public const string NumberColumn = "sprk_referencenumber";

    /// <summary>The normalised copy: the alternate key (<c>sprk_ipfamily_refnumber</c>, <c>sprk_ipright_refnumber</c>).</summary>
    public const string NormColumn = "sprk_referencenumbernorm";

    /// <summary>A family's client.</summary>
    public const string ClientColumn = "sprk_clientid";

    /// <summary>The client table.</summary>
    public const string ClientTable = "sprk_organization";

    /// <summary>A client's number.</summary>
    public const string ClientNumberColumn = "sprk_organization_number";

    /// <summary>The office table.</summary>
    public const string OfficeTable = "sprk_countryregion_ref";

    /// <summary>An office's ST.3 code.</summary>
    public const string OfficeCodeColumn = "sprk_st3code";

    /// <summary>The filing type table.</summary>
    public const string FilingTypeTable = "sprk_ipfilingtype_ref";

    /// <summary>A filing type's number suffix.</summary>
    public const string FilingTypeNumberSuffixColumn = "sprk_numbersuffix";

    /// <summary>A filing type's suffix as the firm overrides it.</summary>
    public const string FilingTypeFirmSuffixColumn = "sprk_firmsuffixoverride";

    /// <summary>A right's family.</summary>
    public const string FamilyColumn = "sprk_familyid";

    /// <summary>A family's or right's IP type.</summary>
    public const string IpTypeColumn = "sprk_iptype";

    /// <summary>A right's office.</summary>
    public const string OfficeColumn = "sprk_officeid";

    /// <summary>A right's filing type.</summary>
    public const string FilingTypeColumn = "sprk_filingtypeid";

    private static readonly TimeSpan MatchTimeout = TimeSpan.FromSeconds(1);

    /// <summary>Whether <paramref name="table"/> carries a reference number this module assigns.</summary>
    public static bool Numbers(string? table) =>
        string.Equals(table, FamilyTable, StringComparison.OrdinalIgnoreCase)
        || string.Equals(table, RightTable, StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// How a create of <paramref name="input"/> is numbered, over <paramref name="refs"/>: the number the row names, the pattern's
    /// next number (<see cref="IpNumberingStep.Computed"/>, whose sequence the host reads), a refusal, or the fact to load next.
    /// </summary>
    /// <exception cref="ArgumentException">The table carries no reference number this module assigns.</exception>
    public static IpNumberingStep Plan(IpNumberingInput input, IReferenceSnapshot refs)
    {
        ArgumentNullException.ThrowIfNull(input);
        ArgumentNullException.ThrowIfNull(refs);
        if (!Numbers(input.Table))
            throw new ArgumentException($"'{input.Table}' carries no reference number this module assigns.", nameof(input));

        if (input.NamesNumber)
        {
            return SuppliedProblem(input.Number) is { } problem
                ? Invalid($"the reference number {problem}")
                : new IpNumberingStep.Named(input.Number!.Trim());
        }

        return string.Equals(input.Table, FamilyTable, StringComparison.OrdinalIgnoreCase)
            ? PlanFamily(input, refs)
            : PlanRight(input, refs);
    }

    /// <summary>
    /// Every fact <see cref="Plan"/> can ask for on <paramref name="input"/>, from the row alone (a fixed snapshot is loaded before
    /// any core runs: contract §2.2). The sequence fact is not among them: its scope depends on facts loaded first, so a host with
    /// a fixed snapshot cannot compute a number (onboarding names every number it imports: FR-15 "imports keep legacy numbers").
    /// </summary>
    public static IReadOnlyList<ReferenceFactRequest> FactsFor(IpNumberingInput input)
    {
        ArgumentNullException.ThrowIfNull(input);
        if (!Numbers(input.Table) || input.NamesNumber)
            return [];

        var facts = new List<ReferenceFactRequest>();
        if (string.Equals(input.Table, FamilyTable, StringComparison.OrdinalIgnoreCase))
        {
            facts.Add(IpFacts.NumberingSetting.For(IpFacts.FamilyNumberingSettingKey));
            if (input.ClientId is { } client)
                facts.Add(IpFacts.RecordText.For(new IpRecordColumn(ClientTable, client, ClientNumberColumn)));
            facts.Add(IpFacts.Clock.For(IpFacts.ClockKey));
            return facts;
        }

        if (input.FamilyId is { } family)
            facts.Add(IpFacts.RecordText.For(new IpRecordColumn(FamilyTable, family, NumberColumn)));
        if (input.OfficeId is { } office)
            facts.Add(IpFacts.RecordText.For(new IpRecordColumn(OfficeTable, office, OfficeCodeColumn)));
        if (input.FilingTypeId is { } filingType)
            facts.AddRange(FilingTypeSuffixFacts(filingType));
        return facts;
    }

    /// <summary>
    /// The highest sequence among <paramref name="numbers"/> that <paramref name="scope"/>'s match reads (the <c>seq</c> group);
    /// 0 when none matches. A number that does not match, or whose sequence does not parse, is not counted.
    /// </summary>
    public static long HighestOf(IEnumerable<string?> numbers, IpSequenceScope scope)
    {
        ArgumentNullException.ThrowIfNull(numbers);
        ArgumentNullException.ThrowIfNull(scope);

        var match = new Regex(scope.MatchPattern, RegexOptions.CultureInvariant | RegexOptions.ExplicitCapture, MatchTimeout);
        long highest = 0;
        foreach (var number in numbers)
        {
            if (number is null)
                continue;
            var m = match.Match(number);
            if (m.Success && long.TryParse(m.Groups["seq"].Value, NumberStyles.None, CultureInfo.InvariantCulture, out var seq) && seq > highest)
                highest = seq;
        }

        return highest;
    }

    /// <summary>
    /// Who holds a number, from the held-number fact: nobody, the row itself (<paramref name="selfId"/>, the stored row of an
    /// update), another row, or undecided when the fact was not loaded (never "nobody").
    /// </summary>
    public static IpNumberHolder HolderOf(FactLookup<IpHeldNumber> held, Guid? selfId) => held.State switch
    {
        FactState.Absent => IpNumberHolder.Nobody,
        FactState.Present when selfId is { } self && self != Guid.Empty && held.Value.RowId == self => IpNumberHolder.Self,
        FactState.Present => IpNumberHolder.Other,
        _ => IpNumberHolder.Undecided,
    };

    /// <summary>Why a named number cannot be kept, or <c>null</c> when it can.</summary>
    public static string? SuppliedProblem(string? number)
    {
        if (string.IsNullOrWhiteSpace(number))
            return "is blank";
        if (number.Trim().Length > IpNumberPattern.MaxNumberLength)
            return $"is longer than {IpNumberPattern.MaxNumberLength} characters";
        return IpNumberPattern.Normalize(number).Length == 0 ? "holds no letter or digit" : null;
    }

    /// <summary>The number letter of an IP type (<c>sprk_iptype</c>: Patent, Utility model, Design, Trademark, SPC); <c>null</c> for any other value.</summary>
    public static string? TypeLetter(long? ipType) => ipType switch
    {
        659490000 => "P",
        659490001 => "U",
        659490002 => "D",
        659490003 => "T",
        659490004 => "S",
        _ => null,
    };

    // ── Families ─────────────────────────────────────────────────────────────────────────────────────────────────────

    private static IpNumberingStep PlanFamily(IpNumberingInput input, IReferenceSnapshot refs)
    {
        var settingFact = refs.Lookup(IpFacts.NumberingSetting, IpFacts.FamilyNumberingSettingKey);
        if (!settingFact.IsLoaded)
            return Pending(IpFacts.NumberingSetting.For(IpFacts.FamilyNumberingSettingKey));
        if (!settingFact.TryGetValue(out var setting))
            return Undecided(IpFacts.NumberingSetting);
        if (setting.Pattern is not { } pattern)
            return new IpNumberingStep.Refused(IpNumberingFault.SettingUnusable, setting.Error ?? "it could not be read");

        var needsType = pattern.UsesType || pattern.Scope == IpNumberScope.Type;
        var needsClient = pattern.UsesClient || pattern.Scope == IpNumberScope.Client;
        var typeLetter = TypeLetter(input.IpType);
        if (needsType && typeLetter is null)
            return Invalid("the numbering pattern uses the IP type and this family names none that has a number letter");

        string? clientNumber = null;
        if (needsClient)
        {
            if (input.ClientId is not { } client)
                return Invalid("the numbering pattern uses the client and this family names no client");

            var key = new IpRecordColumn(ClientTable, client, ClientNumberColumn);
            var clientFact = refs.Lookup(IpFacts.RecordText, key);
            if (!clientFact.IsLoaded)
                return Pending(IpFacts.RecordText.For(key));
            clientNumber = clientFact.TryGetValue(out var text) ? text.Text?.Trim() : null;
            if (string.IsNullOrEmpty(clientNumber))
                return Invalid("the numbering pattern uses the client's number and the client has none");
        }

        var clockFact = refs.Lookup(IpFacts.Clock, IpFacts.ClockKey);
        if (!clockFact.IsLoaded)
            return Pending(IpFacts.Clock.For(IpFacts.ClockKey));
        if (!clockFact.TryGetValue(out var clock))
            return Undecided(IpFacts.Clock);

        var year = clock.UtcNow.UtcDateTime.Year;
        if (pattern.Render(clientNumber, typeLetter, year, long.Parse(new string('9', pattern.SequenceWidth), CultureInfo.InvariantCulture)).Length
            > IpNumberPattern.MaxNumberLength)
        {
            return Invalid($"its reference number would be longer than {IpNumberPattern.MaxNumberLength} characters");
        }

        var (lead, match) = pattern.SequenceMatch(clientNumber, typeLetter, year);
        var scope = pattern.Scope switch
        {
            IpNumberScope.Client => new IpSequenceScope(input.Table, IpSequenceFilter.Client, input.ClientId, null, null, null, lead, match.ToString()),
            IpNumberScope.Type => new IpSequenceScope(input.Table, IpSequenceFilter.IpType, null, input.IpType, null, null, lead, match.ToString()),
            _ => new IpSequenceScope(input.Table, IpSequenceFilter.Firm, null, null, null, null, lead, match.ToString()),
        };

        return new IpNumberingStep.Computed(scope, seq => pattern.Render(clientNumber, typeLetter, year, seq));
    }

    // ── Rights ───────────────────────────────────────────────────────────────────────────────────────────────────────

    private static IpNumberingStep PlanRight(IpNumberingInput input, IReferenceSnapshot refs)
    {
        if (input.FamilyId is not { } familyId)
            return Invalid("it names no family to take its number from");

        var familyKey = new IpRecordColumn(FamilyTable, familyId, NumberColumn);
        var familyFact = refs.Lookup(IpFacts.RecordText, familyKey);
        if (!familyFact.IsLoaded)
            return Pending(IpFacts.RecordText.For(familyKey));
        var familyNumber = familyFact.TryGetValue(out var family) ? family.Text?.Trim() : null;
        if (string.IsNullOrEmpty(familyNumber))
            return new IpNumberingStep.Refused(IpNumberingFault.FamilyHasNoNumber, "its family has no reference number to build the right's number from");

        var office = string.Empty;
        if (input.OfficeId is { } officeId)
        {
            var officeKey = new IpRecordColumn(OfficeTable, officeId, OfficeCodeColumn);
            var officeFact = refs.Lookup(IpFacts.RecordText, officeKey);
            if (!officeFact.IsLoaded)
                return Pending(IpFacts.RecordText.For(officeKey));
            office = officeFact.TryGetValue(out var code) ? code.Text?.Trim() ?? string.Empty : string.Empty;
        }

        var suffix = string.Empty;
        if (input.FilingTypeId is { } filingTypeId)
        {
            var numberKey = new IpRecordColumn(FilingTypeTable, filingTypeId, FilingTypeNumberSuffixColumn);
            var firmKey = new IpRecordColumn(FilingTypeTable, filingTypeId, FilingTypeFirmSuffixColumn);
            var numberFact = refs.Lookup(IpFacts.RecordText, numberKey);
            var firmFact = refs.Lookup(IpFacts.RecordText, firmKey);
            if (!numberFact.IsLoaded || !firmFact.IsLoaded)
                return new IpNumberingStep.Pending(FilingTypeSuffixFacts(filingTypeId));

            var firm = firmFact.TryGetValue(out var firmText) ? firmText.Text?.Trim() : null;
            suffix = !string.IsNullOrEmpty(firm)
                ? firm
                : numberFact.TryGetValue(out var numberText) ? numberText.Text?.Trim() ?? string.Empty : string.Empty;
        }

        string Render(long seq) => string.Create(CultureInfo.InvariantCulture, $"{familyNumber}-{office}{seq:D2}{suffix}");
        if (Render(99).Length > IpNumberPattern.MaxNumberLength)
            return Invalid($"its reference number would be longer than {IpNumberPattern.MaxNumberLength} characters");

        var matchPattern = $"^{Regex.Escape(familyNumber)}-{Regex.Escape(office)}(?<seq>[0-9]{{2,}}).*$";
        var scope = new IpSequenceScope(input.Table, IpSequenceFilter.FamilyAndOffice, null, null, familyId, input.OfficeId, string.Empty, matchPattern);
        return new IpNumberingStep.Computed(scope, Render);
    }

    // ── Helpers ──────────────────────────────────────────────────────────────────────────────────────────────────────

    private static ReferenceFactRequest[] FilingTypeSuffixFacts(Guid filingTypeId) =>
    [
        IpFacts.RecordText.For(new IpRecordColumn(FilingTypeTable, filingTypeId, FilingTypeNumberSuffixColumn)),
        IpFacts.RecordText.For(new IpRecordColumn(FilingTypeTable, filingTypeId, FilingTypeFirmSuffixColumn)),
    ];

    private static IpNumberingStep Pending(ReferenceFactRequest fact) => new IpNumberingStep.Pending([fact]);

    private static IpNumberingStep Invalid(string detail) => new IpNumberingStep.Refused(IpNumberingFault.InvalidPayload, detail);

    private static IpNumberingStep Undecided(ReferenceFactKind kind) =>
        new IpNumberingStep.Refused(IpNumberingFault.Undecided, $"the fact '{kind.Name}' was loaded but not found");
}

/// <summary>
/// The row values <see cref="IpNumbering.Plan"/> reads. <see cref="NamesNumber"/> says whether the row names its number (the BFF:
/// the column is in the body, even blank; the registry: the merged value is supplied).
/// </summary>
/// <param name="Table">The family or right table.</param>
/// <param name="NamesNumber">Whether the row names its reference number.</param>
/// <param name="Number">The number it names.</param>
/// <param name="IpType">The IP type (<c>sprk_iptype</c>).</param>
/// <param name="ClientId">A family's client.</param>
/// <param name="FamilyId">A right's family.</param>
/// <param name="OfficeId">A right's office.</param>
/// <param name="FilingTypeId">A right's filing type.</param>
public sealed record IpNumberingInput(
    string Table,
    bool NamesNumber,
    string? Number,
    long? IpType,
    Guid? ClientId,
    Guid? FamilyId,
    Guid? OfficeId,
    Guid? FilingTypeId);

/// <summary>What <see cref="IpNumbering.Plan"/> came to.</summary>
public abstract record IpNumberingStep
{
    private IpNumberingStep()
    {
    }

    /// <summary>The row names its number (kept as written, trimmed): never changed and never retried.</summary>
    public sealed record Named(string Number) : IpNumberingStep;

    /// <summary>The pattern's next number: one past the highest sequence <see cref="Scope"/> holds, rendered by <see cref="Render"/>.</summary>
    public sealed record Computed : IpNumberingStep
    {
        private readonly Func<long, string> _render;

        /// <param name="scope">The sequence the number continues.</param>
        /// <param name="render">The number for a sequence.</param>
        public Computed(IpSequenceScope scope, Func<long, string> render)
        {
            Scope = scope ?? throw new ArgumentNullException(nameof(scope));
            _render = render ?? throw new ArgumentNullException(nameof(render));
        }

        /// <summary>The sequence the number continues.</summary>
        public IpSequenceScope Scope { get; }

        /// <summary>The number for <paramref name="sequence"/>.</summary>
        public string Render(long sequence) => _render(sequence);
    }

    /// <summary>The row cannot be numbered.</summary>
    public sealed record Refused(IpNumberingFault Fault, string Detail) : IpNumberingStep;

    /// <summary>A fact is not loaded: load <see cref="Facts"/> and plan again (a fixed snapshot: undecided).</summary>
    public sealed record Pending(IReadOnlyList<ReferenceFactRequest> Facts) : IpNumberingStep;
}

/// <summary>Why a row cannot be numbered.</summary>
public enum IpNumberingFault
{
    /// <summary>The number the row names, or the pattern, cannot number the row (the detail says why).</summary>
    InvalidPayload,

    /// <summary>The firm's family numbering setting is not usable (the detail is its error).</summary>
    SettingUnusable,

    /// <summary>A right's family has no reference number to build the right's from.</summary>
    FamilyHasNoNumber,

    /// <summary>A fact was loaded but not found where one must exist (the setting, the clock).</summary>
    Undecided,
}

/// <summary>Who holds a number (<see cref="IpNumbering.HolderOf"/>).</summary>
public enum IpNumberHolder
{
    /// <summary>No row holds it.</summary>
    Nobody,

    /// <summary>The row being written (an update of the row that holds it).</summary>
    Self,

    /// <summary>Another row holds it.</summary>
    Other,

    /// <summary>The fact was not loaded: refuse, never accept.</summary>
    Undecided,
}
