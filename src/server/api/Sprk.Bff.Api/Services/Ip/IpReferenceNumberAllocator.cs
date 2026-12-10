using System.Globalization;
using System.Text.RegularExpressions;
using Microsoft.Extensions.Logging;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Query;
using Sprk.Bff.Api.Services.Dataverse;
using Sprk.Bff.Api.Services.RecordCreation;

namespace Sprk.Bff.Api.Services.Ip;

/// <summary>
/// What the allocator reads, app-only: a record by id and a query. The create path passes <c>IGenericEntityService</c>
/// (<see cref="IpReferenceNumberAllocator"/> never sees the caller: a caller may not read every row that holds a number).
/// </summary>
internal sealed record IpNumberReads(
    InvoiceFamilyCoreRecordGuard.RecordLookup Record,
    Func<QueryExpression, CancellationToken, Task<EntityCollection>> Query);

/// <summary>
/// spaarke-ip-module-r1 task 024 (FR-15, NFR-01; design 5.7): the firm's reference number of a family or a right, assigned in the
/// create write and never changed automatically. A family's number comes from the firm's pattern (<see cref="IpNumberPattern"/>,
/// stored by <see cref="IpNumberSettings"/>) or is typed by the user; a right's is <c>{family}-{office}{seq:2}{suffix}</c>. Both
/// are kept as the display number (<c>sprk_referencenumber</c>) and a normalised copy (<c>sprk_referencenumbernorm</c>), the
/// alternate key (a slash breaks key retrieval, so the key is on the copy).
/// </summary>
/// <remarks>
/// <para><b>Follows <c>TrackingNumberAllocator</c>.</b> Read the highest sequence, write the row holding the next number, let the
/// alternate key settle a race, and retry only when the key refused the write and a row holds that number (<see cref="WriteAsync"/>;
/// bounded by <see cref="MaxAttempts"/>, <c>floor</c> = the number just lost). Any other failure, and a key refusal by another key
/// (the right's identity), propagates untouched: Dataverse rejects a refused create whole, but a fault may have landed, so it is
/// never retried (NFR-03). A number the row names (a user's family number; an import's legacy number) is never changed or retried:
/// a held one is refused with <see cref="IpErrorCodes.NumberCollision"/>.</para>
/// <para><b>Where it runs.</b> <see cref="Rule"/> is the registry's pre-write check of a number the row names (caller-independent,
/// reads nothing). The create path (<c>RecordCreationService</c> step 11) calls <see cref="PlanAsync"/> and <see cref="WriteAsync"/>
/// around its one app-only create. Onboarding's bulk path and task 027's audited renumber use the same members
/// (<see cref="PlanAsync"/> with a named number, <see cref="HoldsAsync"/>, <see cref="IpNumberPattern.Normalize"/>,
/// <see cref="AppendAlias"/>).</para>
/// <para><b>Known limits (K).</b> (1) A right's sequence is per family and office, whatever the suffix, so two parallel creates with
/// different suffixes can both take the same sequence (<c>US02C</c>, <c>US02D</c>); the numbers are distinct, so the key does not
/// refuse them, and only the "consecutive" reading is lost. (2) A sequence past its width (<c>seq:4</c> past 9999) sorts below the
/// scan and is not seen; the key then refuses the next number, the allocator walks past held numbers up to
/// <see cref="MaxAttempts"/> and refuses with <c>record_number_unavailable</c> (never a duplicate): widen the pattern. (3) A family
/// sequence read scans at most <see cref="ScanLimit"/> numbers, the highest by text; for a firm- or type-scoped pattern that starts
/// with <c>{client}</c> a higher sequence can sit outside the scan, which the key and the retry then absorb as in (2).</para>
/// <para><b>Component justification (CLAUDE.md §11).</b> Existing: <c>TrackingNumberAllocator</c> (an instance service over one
/// table's tracking number) and the platform autonumber, which cannot count per client, type or family (design 5.7). Extension:
/// the retry loop is copied, not shared, because it is tied to that table's write and columns; this one wraps the write the create
/// path already makes, in a static class like every other IP core (ADR-010). Cost of doing nothing: families and rights get no
/// docket number, which is how firms file and bill (FR-15).</para>
/// </remarks>
internal static class IpReferenceNumberAllocator
{
    /// <summary>The display number (Text 100).</summary>
    internal const string NumberColumn = "sprk_referencenumber";

    /// <summary>The normalised copy: the alternate key (<c>sprk_ipfamily_refnumber</c>, <c>sprk_ipright_refnumber</c>).</summary>
    internal const string NormColumn = "sprk_referencenumbernorm";

    /// <summary>The earlier numbers kept after an audited renumber (Text 500).</summary>
    internal const string AliasColumn = "sprk_referencenumberalias";

    /// <summary>The longest the alias holds.</summary>
    internal const int MaxAliasLength = 500;

    /// <summary>
    /// Attempts before a lost race is a refusal. k parallel creates in one scope need at most k attempts, so ten covers the
    /// ten-way burst of NFR-01 (as <c>TrackingNumberAllocator.MaxAttempts</c>).
    /// </summary>
    internal const int MaxAttempts = 10;

    /// <summary>The most numbers one sequence read looks at (one Dataverse page of one short column).</summary>
    internal const int ScanLimit = 5000;

    internal const string ClientColumn = "sprk_clientid";
    internal const string ClientTable = "sprk_organization";
    internal const string ClientNumberColumn = "sprk_organization_number";
    internal const string OfficeTable = "sprk_countryregion_ref";
    internal const string OfficeCodeColumn = "sprk_st3code";
    internal const string FilingTypeNumberSuffixColumn = "sprk_numbersuffix";
    internal const string FilingTypeFirmSuffixColumn = "sprk_firmsuffixoverride";

    /// <summary>The create path's pre-write rule over <see cref="AllocateAsync"/>.</summary>
    internal static readonly PreWriteRule Rule = IpRuleRow.Rule(
        new NamedRule("IpReferenceNumber",
            "spaarke-ip-module-r1 task 024 (FR-15): a reference number the row names must be usable (not blank, at most 100 characters, " +
            "something a key can hold). The number itself is assigned in the create write (step 11)."),
        AllocateAsync);

    /// <summary>Whether <paramref name="table"/> carries a reference number this allocator assigns.</summary>
    internal static bool Numbers(string? table) =>
        string.Equals(table, IpFamilyInvariant.FamilyTable, StringComparison.OrdinalIgnoreCase)
        || string.Equals(table, IpFamilyInvariant.RightTable, StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// The rule's step (the name task 021's seam gave it): the pre-write check, not the assignment (that is <see cref="PlanAsync"/> and
    /// <see cref="WriteAsync"/>, at step 11). A row that names <see cref="NumberColumn"/> must name a number the key can hold (non-blank, at most 100
    /// characters, at least one letter or digit). A row that names none, and every table this allocator does not number, is admitted.
    /// Caller-independent and reads nothing.
    /// </summary>
    internal static Task<PreWriteResult> AllocateAsync(IpRuleRow row, InvoiceFamilyCoreRecordGuard.RecordLookup? read, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(row);
        if (!Numbers(row.Table) || !row.Names(NumberColumn))
            return Task.FromResult(PreWriteResult.Admit);

        return Task.FromResult(SuppliedProblem(row.Text(NumberColumn)) is { } problem
            ? PreWriteResult.Refuse(PreWriteRefusal.Refused(RecordCreationRefusal.InvalidPayloadCode,
                Invalid(row.Table, $"the reference number {problem}").Detail))
            : PreWriteResult.Admit);
    }

    /// <summary>
    /// What a create's number is to be: the number the row names, or the pattern's next one. <see cref="Plan"/> or
    /// <see cref="Refusal"/>, never both.
    /// </summary>
    internal readonly record struct PlanResult(IpNumberPlan? Plan, RecordCreationRefusal? Refusal);

    /// <summary>
    /// Settles how a create of <paramref name="row"/> is numbered, before anything is written: validates a number the row names,
    /// or reads what the pattern needs (the firm's setting, the client's number, the right's family, office and filing type).
    /// <paramref name="now"/> gives the year token (UTC). A row that cannot be numbered is a <see cref="PlanResult.Refusal"/>.
    /// A read that faults propagates.
    /// </summary>
    internal static async Task<PlanResult> PlanAsync(IpRuleRow row, IpNumberReads reads, DateTimeOffset now, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(row);
        ArgumentNullException.ThrowIfNull(reads);
        if (!Numbers(row.Table))
            throw new ArgumentException($"'{row.Table}' carries no reference number this allocator assigns.", nameof(row));

        if (row.Names(NumberColumn))
        {
            var supplied = row.Text(NumberColumn);
            if (SuppliedProblem(supplied) is { } problem)
                return Refuse(Invalid(row.Table, $"the reference number {problem}"));
            return new PlanResult(IpNumberPlan.Named(row.Table, supplied!.Trim()), null);
        }

        return string.Equals(row.Table, IpFamilyInvariant.FamilyTable, StringComparison.OrdinalIgnoreCase)
            ? await PlanFamilyAsync(row, reads, now, ct).ConfigureAwait(false)
            : await PlanRightAsync(row, reads, ct).ConfigureAwait(false);
    }

    /// <summary>
    /// Writes the row with its number, through <paramref name="write"/> (the create path's one app-only create, given the number and
    /// its normalised copy). Returns <c>null</c> when the row was written, or the refusal: a named number a row already holds
    /// (<see cref="IpErrorCodes.NumberCollision"/>), or every number tried was taken (<c>record_number_unavailable</c>). Retries only
    /// when <paramref name="isDuplicateKey"/> says the write was refused by an alternate key AND a row holds this number; any other
    /// failure, and a refusal by another key, is rethrown for the caller to handle (a right's identity key, task 021).
    /// </summary>
    internal static async Task<RecordCreationRefusal?> WriteAsync(
        IpNumberPlan plan,
        IpNumberReads reads,
        Func<string, string, CancellationToken, Task> write,
        Func<Exception, bool> isDuplicateKey,
        ILogger logger,
        CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(plan);
        ArgumentNullException.ThrowIfNull(reads);
        ArgumentNullException.ThrowIfNull(write);
        ArgumentNullException.ThrowIfNull(isDuplicateKey);
        ArgumentNullException.ThrowIfNull(logger);

        for (var attempt = 1; ; attempt++)
        {
            var number = await plan.NextAsync(ct).ConfigureAwait(false);
            var norm = IpNumberPattern.Normalize(number);
            try
            {
                await write(number, norm, ct).ConfigureAwait(false);
                return null;
            }
            catch (Exception ex) when (isDuplicateKey(ex))
            {
                if (!await HoldsAsync(plan.Table, norm, reads, ct).ConfigureAwait(false))
                {
                    // The key that refused the write is not the number's (a right's identity key): not this loop's to settle.
                    throw;
                }

                if (plan.IsNamed)
                {
                    logger.LogInformation(
                        "[IP-NUMBER] {Table}: the number the row names is already held; refused (nothing written)", plan.Table);
                    return new RecordCreationRefusal(RecordCreationRefusalKind.Conflict, IpErrorCodes.NumberCollision,
                        $"Another IP {Short(plan.Table)} already has the reference number '{number}', so this {Noun(plan.Table)} was not created.");
                }

                plan.Lost();
                if (attempt >= MaxAttempts)
                {
                    logger.LogError(ex,
                        "record_number_unavailable: table={Table} attempts={Attempts} - every number tried was taken; nothing written",
                        plan.Table, attempt);
                    return new RecordCreationRefusal(RecordCreationRefusalKind.Conflict, RecordCreationRefusal.NumberUnavailableCode,
                        $"The new {Noun(plan.Table)} could not be given a reference number because the next numbers are already in use, " +
                        "so it was not created. Try again; if it keeps failing, ask an administrator to check the numbering.");
                }

                logger.LogWarning(
                    "[IP-NUMBER] {Table}: a number was taken by a concurrent create (attempt {Attempt} of {Max}); re-reading and retrying",
                    plan.Table, attempt, MaxAttempts);
            }
        }
    }

    /// <summary>Whether a row of <paramref name="table"/> holds the key copy <paramref name="norm"/> (a read; no value is returned).</summary>
    internal static async Task<bool> HoldsAsync(string table, string norm, IpNumberReads reads, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(reads);
        var query = new QueryExpression(table) { ColumnSet = new ColumnSet(NormColumn), TopCount = 1 };
        query.Criteria.AddCondition(NormColumn, ConditionOperator.Equal, norm);
        var found = await reads.Query(query, ct).ConfigureAwait(false);
        return found is { Entities.Count: > 0 };
    }

    /// <summary>
    /// <paramref name="existing"/> alias text with <paramref name="oldNumber"/> added (separated by <c>"; "</c>, none twice, any case):
    /// the alias an audited renumber keeps (FR-15; task 027). <c>null</c> when the result would pass <see cref="MaxAliasLength"/>,
    /// so the caller refuses instead of dropping an earlier number.
    /// </summary>
    internal static string? AppendAlias(string? existing, string oldNumber)
    {
        if (string.IsNullOrWhiteSpace(oldNumber))
            throw new ArgumentException("An old number is required.", nameof(oldNumber));

        var kept = (existing ?? string.Empty).Split(';', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries).ToList();
        if (!kept.Contains(oldNumber.Trim(), StringComparer.OrdinalIgnoreCase))
            kept.Add(oldNumber.Trim());
        var alias = string.Join("; ", kept);
        return alias.Length > MaxAliasLength ? null : alias;
    }

    // ── Families ─────────────────────────────────────────────────────────────────────────────────────────────────────

    private static async Task<PlanResult> PlanFamilyAsync(IpRuleRow row, IpNumberReads reads, DateTimeOffset now, CancellationToken ct)
    {
        var table = row.Table;
        var settings = await IpNumberSettings.ReadAsync(reads, ct).ConfigureAwait(false);
        if (settings.Pattern is not { } pattern)
        {
            return Refuse(new RecordCreationRefusal(RecordCreationRefusalKind.Unavailable, RecordCreationRefusal.CheckFailedCode,
                $"The IP family was not created: the firm's family numbering setting is not usable ({settings.Error}). " +
                "Ask an administrator to correct it."));
        }

        var needsType = pattern.UsesType || pattern.Scope == IpNumberScope.Type;
        var needsClient = pattern.UsesClient || pattern.Scope == IpNumberScope.Client;
        var ipType = row.Number(IpIdentity.IpTypeColumn);
        var typeLetter = TypeLetter(ipType);
        if (needsType && typeLetter is null)
            return Refuse(Invalid(table, "the numbering pattern uses the IP type and this family names none that has a number letter"));

        string? clientNumber = null;
        var clientId = row.Lookup(ClientColumn);
        if (needsClient)
        {
            if (clientId is not { } client)
                return Refuse(Invalid(table, "the numbering pattern uses the client and this family names no client"));

            var clientRow = await reads.Record(ClientTable, client, [ClientNumberColumn], ct).ConfigureAwait(false);
            clientNumber = clientRow?.GetAttributeValue<string>(ClientNumberColumn)?.Trim();
            if (string.IsNullOrEmpty(clientNumber))
                return Refuse(Invalid(table, "the numbering pattern uses the client's number and the client has none"));
        }

        var year = now.UtcDateTime.Year;
        if (pattern.Render(clientNumber, typeLetter, year, long.Parse(new string('9', pattern.SequenceWidth), CultureInfo.InvariantCulture)).Length
            > IpNumberPattern.MaxNumberLength)
        {
            return Refuse(Invalid(table, $"its reference number would be longer than {IpNumberPattern.MaxNumberLength} characters"));
        }

        var (lead, match) = pattern.SequenceMatch(clientNumber, typeLetter, year);
        async Task<long> HighestAsync(CancellationToken token)
        {
            var query = new QueryExpression(table) { ColumnSet = new ColumnSet(NumberColumn), TopCount = ScanLimit };
            if (pattern.Scope == IpNumberScope.Client)
                query.Criteria.AddCondition(ClientColumn, ConditionOperator.Equal, clientId!.Value);
            else if (pattern.Scope == IpNumberScope.Type)
                query.Criteria.AddCondition(IpIdentity.IpTypeColumn, ConditionOperator.Equal, (int)ipType!.Value);
            if (lead.Length > 0)
                query.Criteria.AddCondition(NumberColumn, ConditionOperator.BeginsWith, lead);
            query.AddOrder(NumberColumn, OrderType.Descending);

            return HighestOf(await reads.Query(query, token).ConfigureAwait(false), match);
        }

        return new PlanResult(IpNumberPlan.Computed(table, HighestAsync, seq => pattern.Render(clientNumber, typeLetter, year, seq)), null);
    }

    /// <summary>The number letter of an IP type (<c>sprk_iptype</c>: Patent, Utility model, Design, Trademark, SPC); <c>null</c> for any other value.</summary>
    internal static string? TypeLetter(long? ipType) => ipType switch
    {
        659490000 => "P",
        659490001 => "U",
        659490002 => "D",
        659490003 => "T",
        659490004 => "S",
        _ => null,
    };

    // ── Rights ───────────────────────────────────────────────────────────────────────────────────────────────────────

    private static async Task<PlanResult> PlanRightAsync(IpRuleRow row, IpNumberReads reads, CancellationToken ct)
    {
        var table = row.Table;
        if (row.Lookup(IpFamilyInvariant.FamilyColumn) is not { } familyId)
            return Refuse(Invalid(table, "it names no family to take its number from"));

        var family = await reads.Record(IpFamilyInvariant.FamilyTable, familyId, [NumberColumn], ct).ConfigureAwait(false);
        var familyNumber = family?.GetAttributeValue<string>(NumberColumn)?.Trim();
        if (string.IsNullOrEmpty(familyNumber))
        {
            return Refuse(new RecordCreationRefusal(RecordCreationRefusalKind.Conflict, RecordCreationRefusal.NumberUnavailableCode,
                "The IP right was not created: its family has no reference number to build the right's number from. Ask an administrator."));
        }

        var officeId = row.Lookup(IpIdentity.OfficeColumn);
        var office = string.Empty;
        if (officeId is { } id)
        {
            var officeRow = await reads.Record(OfficeTable, id, [OfficeCodeColumn], ct).ConfigureAwait(false);
            office = officeRow?.GetAttributeValue<string>(OfficeCodeColumn)?.Trim() ?? string.Empty;
        }

        var suffix = string.Empty;
        if (row.Lookup(IpIdentity.FilingTypeColumn) is { } filingTypeId)
        {
            var filingType = await reads.Record(IpIdentity.FilingTypeTable, filingTypeId,
                [FilingTypeNumberSuffixColumn, FilingTypeFirmSuffixColumn], ct).ConfigureAwait(false);
            var firm = filingType?.GetAttributeValue<string>(FilingTypeFirmSuffixColumn)?.Trim();
            suffix = !string.IsNullOrEmpty(firm) ? firm : filingType?.GetAttributeValue<string>(FilingTypeNumberSuffixColumn)?.Trim() ?? string.Empty;
        }

        string Render(long seq) => string.Create(CultureInfo.InvariantCulture, $"{familyNumber}-{office}{seq:D2}{suffix}");
        if (Render(99).Length > IpNumberPattern.MaxNumberLength)
            return Refuse(Invalid(table, $"its reference number would be longer than {IpNumberPattern.MaxNumberLength} characters"));

        var match = new Regex($"^{Regex.Escape(familyNumber)}-{Regex.Escape(office)}(?<seq>[0-9]{{2,}}).*$",
            RegexOptions.CultureInvariant | RegexOptions.ExplicitCapture, TimeSpan.FromSeconds(1));
        async Task<long> HighestAsync(CancellationToken token)
        {
            var query = new QueryExpression(table) { ColumnSet = new ColumnSet(NumberColumn), TopCount = ScanLimit };
            query.Criteria.AddCondition(IpFamilyInvariant.FamilyColumn, ConditionOperator.Equal, familyId);
            if (officeId is { } officeFilter)
                query.Criteria.AddCondition(IpIdentity.OfficeColumn, ConditionOperator.Equal, officeFilter);
            else
                query.Criteria.AddCondition(IpIdentity.OfficeColumn, ConditionOperator.Null);

            return HighestOf(await reads.Query(query, token).ConfigureAwait(false), match);
        }

        return new PlanResult(IpNumberPlan.Computed(table, HighestAsync, Render), null);
    }

    // ── Helpers ──────────────────────────────────────────────────────────────────────────────────────────────────────

    private static long HighestOf(EntityCollection? found, Regex match)
    {
        long highest = 0;
        if (found is null)
            return highest;

        foreach (var entity in found.Entities)
        {
            if (entity.GetAttributeValue<string>(NumberColumn) is not { } number)
                continue;
            var m = match.Match(number);
            if (m.Success && long.TryParse(m.Groups["seq"].Value, NumberStyles.None, CultureInfo.InvariantCulture, out var seq) && seq > highest)
                highest = seq;
        }

        return highest;
    }

    /// <summary>Why a named number cannot be kept, or <c>null</c> when it can.</summary>
    internal static string? SuppliedProblem(string? number)
    {
        if (string.IsNullOrWhiteSpace(number))
            return "is blank";
        if (number.Trim().Length > IpNumberPattern.MaxNumberLength)
            return $"is longer than {IpNumberPattern.MaxNumberLength} characters";
        return IpNumberPattern.Normalize(number).Length == 0 ? "holds no letter or digit" : null;
    }

    private static PlanResult Refuse(RecordCreationRefusal refusal) => new(null, refusal);

    private static RecordCreationRefusal Invalid(string table, string detail) =>
        new(RecordCreationRefusalKind.Invalid, RecordCreationRefusal.InvalidPayloadCode, $"The {Noun(table)} was not created: {detail}.");

    private static string Noun(string table) => string.Equals(table, IpFamilyInvariant.FamilyTable, StringComparison.OrdinalIgnoreCase) ? "IP family" : "IP right";

    private static string Short(string table) => string.Equals(table, IpFamilyInvariant.FamilyTable, StringComparison.OrdinalIgnoreCase) ? "family" : "right";
}

/// <summary>
/// Task 024: how one create is numbered: a number the row names (kept as written), or the pattern's next number, recomputed after
/// each number the key says was lost to a concurrent create. One per create; not thread-safe.
/// </summary>
internal sealed class IpNumberPlan
{
    private readonly string? _named;
    private readonly Func<CancellationToken, Task<long>>? _highest;
    private readonly Func<long, string>? _render;
    private long _floor;
    private long _last;

    private IpNumberPlan(string table, string? named, Func<CancellationToken, Task<long>>? highest, Func<long, string>? render)
    {
        Table = table;
        _named = named;
        _highest = highest;
        _render = render;
    }

    /// <summary>The table the number is for.</summary>
    internal string Table { get; }

    /// <summary>Whether the row names its number (a user's family number, an import's legacy number): never changed, never retried.</summary>
    internal bool IsNamed => _named is not null;

    /// <summary>The columns a write of this plan sets: the display number and its key copy.</summary>
    internal static IReadOnlyList<string> Columns { get; } = [IpReferenceNumberAllocator.NumberColumn, IpReferenceNumberAllocator.NormColumn];

    internal static IpNumberPlan Named(string table, string number) => new(table, number, null, null);

    internal static IpNumberPlan Computed(string table, Func<CancellationToken, Task<long>> highest, Func<long, string> render) =>
        new(table, null, highest, render);

    /// <summary>The number to try next: the named one, or one past the highest in the scope and past every number already lost.</summary>
    internal async Task<string> NextAsync(CancellationToken ct)
    {
        if (_named is not null)
            return _named;

        _last = Math.Max(await _highest!(ct).ConfigureAwait(false) + 1, _floor + 1);
        return _render!(_last);
    }

    /// <summary>The number last returned was taken by another create: never try it, or a lower one, again.</summary>
    internal void Lost() => _floor = _last;
}
