using Microsoft.Extensions.Logging;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Query;
using Spaarke.Dataverse.Invariants;
using Spaarke.Dataverse.Ip;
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
/// <para><b>Task 029a (DEF-24): the decisions are shared.</b> How a row is numbered and when a named number collides are decided by
/// <see cref="IpNumbering"/> in <c>Spaarke.Dataverse</c> (the ONE implementation, also run by onboarding's import through the registry
/// cores); this class loads the facts those decisions read (<see cref="IpNumberingFactLoaders"/>, the same reads as before) and keeps
/// the write and its duplicate-key retry. <see cref="PlanAsync"/>, <see cref="WriteAsync"/> and <see cref="HoldsAsync"/> keep their
/// signatures: they are onboarding's contract (DEF-18).</para>
/// <para><b>Component justification (CLAUDE.md §11).</b> Existing: <c>TrackingNumberAllocator</c> (an instance service over one
/// table's tracking number) and the platform autonumber, which cannot count per client, type or family (design 5.7). Extension:
/// the retry loop is copied, not shared, because it is tied to that table's write and columns; this one wraps the write the create
/// path already makes, in a static class like every other IP core (ADR-010). Cost of doing nothing: families and rights get no
/// docket number, which is how firms file and bill (FR-15).</para>
/// </remarks>
internal static class IpReferenceNumberAllocator
{
    /// <summary>The display number (Text 100).</summary>
    internal const string NumberColumn = IpNumbering.NumberColumn;

    /// <summary>The normalised copy: the alternate key (<c>sprk_ipfamily_refnumber</c>, <c>sprk_ipright_refnumber</c>).</summary>
    internal const string NormColumn = IpNumbering.NormColumn;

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

    internal const string ClientColumn = IpNumbering.ClientColumn;
    internal const string ClientTable = IpNumbering.ClientTable;
    internal const string ClientNumberColumn = IpNumbering.ClientNumberColumn;
    internal const string OfficeTable = IpNumbering.OfficeTable;
    internal const string OfficeCodeColumn = IpNumbering.OfficeCodeColumn;
    internal const string FilingTypeNumberSuffixColumn = IpNumbering.FilingTypeNumberSuffixColumn;
    internal const string FilingTypeFirmSuffixColumn = IpNumbering.FilingTypeFirmSuffixColumn;

    /// <summary>The create path's pre-write rule over <see cref="AllocateAsync"/>.</summary>
    internal static readonly PreWriteRule Rule = IpRuleRow.Rule(
        new NamedRule("IpReferenceNumber",
            "spaarke-ip-module-r1 task 024 (FR-15): a reference number the row names must be usable (not blank, at most 100 characters, " +
            "something a key can hold). The number itself is assigned in the create write (step 11)."),
        AllocateAsync);

    /// <summary>Whether <paramref name="table"/> carries a reference number this allocator assigns.</summary>
    internal static bool Numbers(string? table) => IpNumbering.Numbers(table);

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

        var facts = new IpNumberingFactLoaders(reads, now);
        var step = await facts.PlanAsync(InputOf(row), ct).ConfigureAwait(false);
        return step switch
        {
            IpNumberingStep.Named named => new PlanResult(IpNumberPlan.Named(row.Table, named.Number), null),
            IpNumberingStep.Computed computed => new PlanResult(
                IpNumberPlan.Computed(row.Table, token => facts.HighestAsync(computed.Scope, token), computed.Render), null),
            IpNumberingStep.Refused refused => Refuse(RefusalOf(row.Table, refused)),
            _ => throw new InvalidOperationException("The numbering plan came to no answer."),
        };
    }

    /// <summary>The shared core's input for a create row (task 029a): the row names its number when the body carries the column.</summary>
    internal static IpNumberingInput InputOf(IpRuleRow row) => new(
        row.Table,
        row.Names(NumberColumn),
        row.Text(NumberColumn),
        row.Number(IpIdentity.IpTypeColumn),
        row.Lookup(ClientColumn),
        row.Lookup(IpFamilyInvariant.FamilyColumn),
        row.Lookup(IpIdentity.OfficeColumn),
        row.Lookup(IpIdentity.FilingTypeColumn));

    /// <summary>The create path's refusal for a plan the shared core refused: the codes and texts task 024 returned.</summary>
    private static RecordCreationRefusal RefusalOf(string table, IpNumberingStep.Refused refused) => refused.Fault switch
    {
        IpNumberingFault.InvalidPayload => Invalid(table, refused.Detail),
        IpNumberingFault.SettingUnusable => new RecordCreationRefusal(RecordCreationRefusalKind.Unavailable, RecordCreationRefusal.CheckFailedCode,
            $"The IP family was not created: the firm's family numbering setting is not usable ({refused.Detail}). " +
            "Ask an administrator to correct it."),
        IpNumberingFault.FamilyHasNoNumber => new RecordCreationRefusal(RecordCreationRefusalKind.Conflict, RecordCreationRefusal.NumberUnavailableCode,
            "The IP right was not created: its family has no reference number to build the right's number from. Ask an administrator."),
        _ => new RecordCreationRefusal(RecordCreationRefusalKind.Unavailable, RecordCreationRefusal.CheckFailedCode,
            $"A check before the {Noun(table)} was created could not be completed, so it was not created."),
    };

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
                // The shared core decides who holds the number (task 029a); a fresh create has no row of its own yet.
                var held = await new IpNumberingFactLoaders(reads, default).HeldAsync(plan.Table, norm, ct).ConfigureAwait(false);
                if (IpNumbering.HolderOf(held, selfId: null) != IpNumberHolder.Other)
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
        var held = await new IpNumberingFactLoaders(reads, default).HeldAsync(table, norm, ct).ConfigureAwait(false);
        return IpNumbering.HolderOf(held, selfId: null) == IpNumberHolder.Other;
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

    /// <summary>The number letter of an IP type; <c>null</c> for any other value (the shared core's, task 029a).</summary>
    internal static string? TypeLetter(long? ipType) => IpNumbering.TypeLetter(ipType);

    /// <summary>Why a named number cannot be kept, or <c>null</c> when it can.</summary>
    internal static string? SuppliedProblem(string? number) => IpNumbering.SuppliedProblem(number);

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
