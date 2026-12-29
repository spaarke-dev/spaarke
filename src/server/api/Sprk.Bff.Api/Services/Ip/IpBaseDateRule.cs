using Microsoft.Xrm.Sdk;
using Spaarke.Dataverse.Ip;
using Spaarke.Dataverse.Ip.Registration;
using Sprk.Bff.Api.Services.Dataverse;
using Sprk.Bff.Api.Services.RecordCreation;

namespace Sprk.Bff.Api.Services.Ip;

/// <summary>
/// spaarke-ip-module-r1 task 062 (owner decision 2026-12-17, "yes required to move out of planned") and its create-path extension (owner
/// decision 2026-12-17, uac-r2: a right is never created straight into an active stage without its base date): the ONE base-date rule. A
/// right in an active stage (neither Planned nor Closed) needs THE base date its filing type's creating Action runs from, which
/// <see cref="Engine.IpCreatingActionRaiser.BaseDateColumnOf"/> (the raiser's own mapping) names; the code <c>NONE</c>
/// (<see cref="Engine.IpCreatingActionRaiser.NoActionSentinel"/>, EP-PAT-UP) is the one exemption. Used by the stage change
/// (<c>IpStageChange.BaseDateRefusalAsync</c>, leaving Planned) and by the create (<see cref="CreateRule"/>), so both decide and word the
/// refusal the same way; B4 adds the typed base-date change (a clear, <see cref="IpBaseDateChange"/>) and the key-field change (a new filing
/// type, <see cref="IpKeyFieldChange"/>), through the same caller-side read (<see cref="IpStageChange.CallerBaseDateVerdictAsync"/>).
/// </summary>
/// <remarks>
/// <para><b>The decision</b> (<see cref="Decide"/>, pure, after the code was read): a null, empty or whitespace code is a missing value
/// (<see cref="VerdictKind.NoCode"/>, fail closed, never the exemption); <c>NONE</c> is allowed with no date; a code that maps to no date is
/// <see cref="VerdictKind.UnknownCode"/> (fail closed, even with a date); otherwise the matching date decides, and the other date never
/// counts. A right with no filing type is refused before any read (<see cref="FilingTypeRequiredDetail"/>).</para>
/// <para><b>The create</b> (<see cref="CheckCreateAsync"/>): a right created with no stage, in Planned or Closed is unchanged. A right created in
/// an active stage (its lifecycle derived exactly as the status rule derives and writes it, <see cref="IpStatusRules.ResolveAsync"/>) with no
/// filing type is 400 <see cref="IpErrorCodes.FilingTypeRequired"/>; with the matching date missing 400 <see cref="IpErrorCodes.BaseDateRequired"/>
/// naming the date, unless the right takes its filing date from its parent (<see cref="IpInternationalFilingDateRule"/>); a filing type whose code cannot be read, is null or empty, or names no known date is 500 <see cref="IpErrorCodes.CheckFailed"/>
/// (the last two with the raiser's Warning codes as <see cref="PreWriteRefusal.LogCode"/>). It is a pre-write rule: it answers before the
/// right's one write, so nothing of the right is written.</para>
/// <para><b>Component justification (CLAUDE.md §11).</b> (1) Existing: <c>IpStageChange.BaseDateRefusalAsync</c> (the rule on the stage route)
/// and the right's create rules (<see cref="IpRightChecks"/>). (2) Extension: the stage change's check reads the stored right and answers an
/// HTTP result; the create needs the same decision and words as a pre-write rule over the row as it will be, so the decision and the words move
/// here and both call them (one copy). It is not in <see cref="IpRightChecks"/>, whose list the key-field change also runs: a key-field
/// change does not move a right into an active stage. (3) Cost of doing nothing: a right created straight into an active stage without its
/// base date is never docketed (its creating Action is never raised: the raiser decides <c>no_base_date</c>).</para>
/// <para>ADR-010: a static class; no DI registration. ADR-015: nothing here logs; a refusal names codes and a date's name, never a value.</para>
/// </remarks>
internal static class IpBaseDateRule
{
    /// <summary>Where the rule is asked: the words of its refusals differ, the decision does not.</summary>
    internal enum Occasion
    {
        /// <summary>The stage change: a move from Planned, Closed or no stage into an active stage (a reopen included).</summary>
        LeavingPlanned,

        /// <summary>The create: a right created straight into an active stage.</summary>
        ActiveCreate,

        /// <summary>B4: the typed base-date change clearing a date of a right in an active stage (<see cref="IpBaseDateChange"/>).</summary>
        ClearingBaseDate,

        /// <summary>B4: the key-field change giving a right in an active stage another filing type (<see cref="IpKeyFieldChange"/>).</summary>
        ChangingFilingType,

        /// <summary>B4 engine base-date sync: the typed base-date change setting a date of a right whose creating Action was raised.</summary>
        SettingRaisedBaseDate,
    }

    /// <summary>What <see cref="Decide"/> came to.</summary>
    internal enum VerdictKind
    {
        /// <summary>The matching date is set, or the code is <c>NONE</c>.</summary>
        Allowed,

        /// <summary>The matching date (<see cref="Verdict.DateColumn"/>) is missing: 400 <see cref="IpErrorCodes.BaseDateRequired"/>.</summary>
        BaseDateRequired,

        /// <summary>A null, empty or whitespace code: a missing value, never the exemption. 500 <see cref="IpErrorCodes.CheckFailed"/>.</summary>
        NoCode,

        /// <summary>A code that names no known date: such a right could never be docketed. 500 <see cref="IpErrorCodes.CheckFailed"/>.</summary>
        UnknownCode,
    }

    /// <summary>
    /// The right's two base dates (the columns <see cref="Engine.IpCreatingActionRaiser.BaseDateColumnOf"/> maps a code to). Fixed after create on
    /// every generic update path (<c>RecordTableRules.Ip.cs</c>, B4); changed only by the typed base-date change (<see cref="IpBaseDateChange"/>).
    /// </summary>
    internal static readonly IReadOnlyList<string> BaseDateColumns = IpBaseDateMap.BaseDateColumns;

    /// <summary>The verdict, with the date column a <see cref="VerdictKind.BaseDateRequired"/> names.</summary>
    internal sealed record Verdict(VerdictKind Kind, string? DateColumn = null);

    /// <summary>
    /// The decision on a code that was read: <paramref name="hasDate"/> answers whether the right has a value in a date column. Pure; the one
    /// place the code is mapped to its date (the shared <see cref="IpBaseDateMap"/>, which the registry's <see cref="IpBaseDateRequiredCheck"/> reads too).
    /// </summary>
    internal static Verdict Decide(string? actionCode, Func<string, bool> hasDate)
    {
        ArgumentNullException.ThrowIfNull(hasDate);
        var mapping = IpBaseDateMap.Resolve(actionCode);
        return mapping.Kind switch
        {
            IpBaseDateMapKind.NoCode => new Verdict(VerdictKind.NoCode),
            IpBaseDateMapKind.Exempt => new Verdict(VerdictKind.Allowed),
            IpBaseDateMapKind.Column => hasDate(mapping.Column!) ? new Verdict(VerdictKind.Allowed) : new Verdict(VerdictKind.BaseDateRequired, mapping.Column),
            _ => new Verdict(VerdictKind.UnknownCode),
        };
    }

    /// <summary>Whether a derived status is ACTIVE: neither Planned nor Closed (the lifecycles the base-date rule and the raise wait on).</summary>
    internal static bool IsActive(IpStatusRules.Derived derived)
    {
        ArgumentNullException.ThrowIfNull(derived);
        return derived.Lifecycle != IpFilingTypeReader.PlannedLifecycle && !derived.IsClosed;
    }

    /// <summary>The refusal text of a missing base date: names the date (never its value).</summary>
    internal static string BaseDateRequiredDetail(string dateColumn, Occasion occasion)
    {
        return $"Set the {DateName(dateColumn)} before {Doing(occasion)}. {NothingWas(occasion)}";
    }

    /// <summary>B4: the refusal text of a clear of the base date an active right's filing type needs (names the date, never its value).</summary>
    internal static string BaseDateClearRefusedDetail(string dateColumn) =>
        $"The {DateName(dateColumn)} is required while the right is in an active stage, so it cannot be cleared. Nothing was changed.";

    /// <summary>The date a right starts from: the one its filing type's creating Action runs from
    /// (<see cref="Engine.IpCreatingActionRaiser.BaseDateColumnOf"/>), and the filing date for a code that names none.</summary>
    internal static string StartDateColumnOf(string? actionCode) =>
        Engine.IpCreatingActionRaiser.BaseDateColumnOf(actionCode) ?? Engine.IpCreatingActionRaiser.FilingDateColumn;

    /// <summary>The words for a base-date column.</summary>
    internal static string DateName(string dateColumn) =>
        string.Equals(dateColumn, Engine.IpCreatingActionRaiser.FilingDateColumn, StringComparison.Ordinal) ? "filing date" : "national-phase entry date";

    /// <summary>The refusal text of a right with no filing type (the type decides which date is needed).</summary>
    internal static string FilingTypeRequiredDetail(Occasion occasion) => $"Set the filing type before {Doing(occasion)}. {NothingWas(occasion)}";

    private static string Doing(Occasion occasion) => occasion switch
    {
        Occasion.LeavingPlanned => "moving the right into an active stage",
        Occasion.ActiveCreate => "creating the right in an active stage",
        Occasion.ClearingBaseDate => "clearing a base date of a right in an active stage",
        Occasion.ChangingFilingType => "changing the filing type of a right in an active stage",
        Occasion.SettingRaisedBaseDate => "changing a base date of a right whose creating Action has been raised",
        _ => throw new ArgumentOutOfRangeException(nameof(occasion)),
    };

    private static string NothingWas(Occasion occasion) => occasion == Occasion.ActiveCreate ? "Nothing was created." : "Nothing was changed.";

    // =====================================================================================
    // The create
    // =====================================================================================

    /// <summary>The create's check-failed text (500 <see cref="IpErrorCodes.CheckFailed"/>): nothing of the right was written.</summary>
    internal const string CreateCheckFailedDetail = "A check could not be completed, so nothing was created.";

    /// <summary>The server-log code of a filing-type read that faulted on the create (<see cref="PreWriteRefusal.LogCode"/>, Warning).</summary>
    internal const string ReadFaultCode = "ip_base_date.read_fault";

    /// <summary>The create path's pre-write rule over <see cref="CheckCreateAsync"/>: registered on the right after its checks, before the number.</summary>
    internal static readonly PreWriteRule CreateRule = IpRuleRow.Rule(
        new NamedRule(IpBaseDateRequiredCheck.RuleCode,
            "spaarke-ip-module-r1 (owner decision 2026-12-17): a right created straight into an active stage (neither Planned nor Closed) needs " +
            "the base date its filing type's creating Action code names (filing date or national-phase entry date) and a filing type; the code " +
            "NONE needs no date; a code that cannot be read, is empty or names no known date fails closed. Create only."),
        CheckCreateAsync);

    /// <summary>
    /// The create-path core: the row as it will be created. Reads the stage (as the status rule does) only when the row names one, and the
    /// filing type's code only for an active stage, through <paramref name="read"/> (the create's caller reader, as every other right check
    /// on the create, and as the stage change reads the code).
    /// </summary>
    internal static async Task<PreWriteResult> CheckCreateAsync(IpRuleRow row, InvoiceFamilyCoreRecordGuard.RecordLookup? read, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(row);
        // Only a right's create: the key-field change reads a STORED status and never moves a right into a stage.
        if (!string.Equals(row.Table, IpFamilyInvariant.RightTable, StringComparison.OrdinalIgnoreCase) || row.StatusIsStored)
            return PreWriteResult.Admit;

        // A create with no stage has no status (IpStatus.Evaluate): unchanged; its first stage move is checked by the stage change.
        if (row.Lookup(IpClassificationRules.StageColumn) is null)
            return PreWriteResult.Admit;

        // The lifecycle exactly as the status rule derives and writes it (it ran first and admitted the row, so a refusal here is not new).
        var status = await IpStatusRules.ResolveAsync(row, read, ct).ConfigureAwait(false);
        if (status.Refusal is { } statusRefusal)
            return PreWriteResult.Refuse(statusRefusal);
        if (status.Derived is not { } derived)
            return PreWriteResult.Refuse(PreWriteRefusal.Undecided(IpErrorCodes.CheckFailed, CreateCheckFailedDetail));

        // Planned (waits for its move out) and Closed (a dead right) need no date: unchanged.
        if (!IsActive(derived))
            return PreWriteResult.Admit;

        if (row.Lookup(IpIdentity.FilingTypeColumn) is not { } filingTypeId)
        {
            return PreWriteResult.Refuse(PreWriteRefusal.Refused(IpErrorCodes.FilingTypeRequired,
                FilingTypeRequiredDetail(Occasion.ActiveCreate)));
        }

        var codeColumn = Engine.IpCreatingActionRaiser.CreatingActionCodeColumn;
        Entity? filingType;
        try
        {
            filingType = read is null
                ? null
                : await read(IpIdentity.FilingTypeTable, filingTypeId, [codeColumn], ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            // uac-r2 (dateless active create, pass 1 F3): a faulted read fails closed with its own server-log code (codes only, never the
            // fault's text); nothing of the right is written.
            return PreWriteResult.Refuse(PreWriteRefusal.Undecided(IpErrorCodes.CheckFailed, CreateCheckFailedDetail)
                with
            { LogCode = ReadFaultCode });
        }

        // The column must be in the answer: a reader that could not see it (or no reader, or no row) is undecided, never "empty".
        if (filingType is null || !filingType.Attributes.TryGetValue(codeColumn, out var value) || value is not (null or string))
            return PreWriteResult.Refuse(PreWriteRefusal.Undecided(IpErrorCodes.CheckFailed, CreateCheckFailedDetail));

        var verdict = Decide(value as string, column => HasValue(row, column));

        // Each create rule sees the row as it was sent, so the filing date a right takes from its parent (IpInternationalFilingDateRule, which ran before
        // this one) is asked again here. Its answer is this rule's: the date, how long it may be used, or a check that was not completed.
        if (verdict is { Kind: VerdictKind.BaseDateRequired, DateColumn: IpBaseDateMap.FilingDateColumn })
        {
            var taken = await IpInternationalFilingDateRule.CheckCreateAsync(row, read, ct).ConfigureAwait(false);
            if (taken.Refusal is not null || taken.AdditionalColumns.Count > 0)
                return taken;
        }

        return verdict.Kind switch
        {
            VerdictKind.Allowed => PreWriteResult.Admit,
            VerdictKind.BaseDateRequired => PreWriteResult.Refuse(PreWriteRefusal.Refused(IpErrorCodes.BaseDateRequired,
                BaseDateRequiredDetail(verdict.DateColumn!, Occasion.ActiveCreate))),
            VerdictKind.NoCode => PreWriteResult.Refuse(PreWriteRefusal.Undecided(IpErrorCodes.CheckFailed, CreateCheckFailedDetail)
                with
            { LogCode = Engine.IpCreatingActionRaiser.NoCodeCode }),
            _ => PreWriteResult.Refuse(PreWriteRefusal.Undecided(IpErrorCodes.CheckFailed, CreateCheckFailedDetail)
                with
            { LogCode = Engine.IpCreatingActionRaiser.UnknownCodeCode }),
        };
    }

    /// <summary>Whether the row writes a value in <paramref name="column"/> (not absent, cleared or blank text).</summary>
    private static bool HasValue(IpRuleRow row, string column) =>
        row.Values.TryGetValue(column, out var value) && value is not null && !(value is string text && string.IsNullOrWhiteSpace(text));
}
