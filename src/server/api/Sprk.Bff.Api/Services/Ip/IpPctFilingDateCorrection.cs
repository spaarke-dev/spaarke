using System.Data;
using System.Globalization;
using System.Text.Json;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Messages;
using Spaarke.Dataverse;
using Spaarke.Dataverse.Ip;
using Spaarke.Dataverse.Ip.Registration;
using Sprk.Bff.Api.Infrastructure.Dataverse;
using Sprk.Bff.Api.Services.Dataverse;
using Sprk.Bff.Api.Services.Ip.Engine;
using Sprk.Bff.Api.Services.Signals;

namespace Sprk.Bff.Api.Services.Ip;

/// <summary>What became of a right's filing date when the date it comes from, that of its PCT application or its European patent, was corrected.</summary>
internal enum IpDateCopyOutcome
{
    /// <summary>Not yet: a read or the write did not succeed, or the request's limit was reached. The follow-up goes on.</summary>
    NotYet = 0,

    /// <summary>The right has the corrected date.</summary>
    Followed,

    /// <summary>The right holds another date and was not changed.</summary>
    OtherDate,
}

/// <summary>The date to copy: the right it comes from (a PCT application or a European patent) and its filing type's code, its date now, the date that was
/// replaced, and the person who corrected it.</summary>
internal sealed record IpDateToCopy(Guid SourceRightId, string SourceCode, DateOnly? Date, DateOnly? Replaced, Guid PersonId);

/// <summary>
/// spaarke-ip-module-r1: the correction of the filing date of a right that other rights take theirs from
/// (<see cref="IpInternationalFilingDate.GivesItsDate"/>: a PCT application, a European patent): the one setting it is behind, and the copy of the date to
/// the rights below it: the phase rights of a PCT application, the validations and the unitary patent of a European patent.
/// </summary>
/// <remarks>
/// <para><b>The setting</b> (<see cref="EnabledKey"/>, off by default, read for each request and each run). Off: replacing or clearing the filing date of any
/// right that other rights can take theirs from (<see cref="IpInternationalFilingDate.GivesItsDate"/>: a PCT application, a European patent) is 503
/// <see cref="IpErrorCodes.PctFilingDateNotAvailable"/> with <see cref="NotAvailableDetail"/>, and the follow-up (<see cref="IpFactsChangedJob"/>) copies no date and
/// moves no Action. The follow-up has a second setting under which it tells the rules engine about changed rights; this one alone decides about the copy.</para>
/// <para><b>A first date while it is off</b> (<see cref="IsFirstDate"/>). A right that holds no filing date gets one, by the base-date change and by the key-field
/// change, on the version on which it held none. Nothing is read or copied below it, and the answer has nothing about other rights. Its change request says that
/// no date was replaced. While a right below waits for the date the request stays open, for as long as it takes, until the setting and the job are on. The follow-up
/// then gives the date the right holds at that time to the rights below it that hold none.</para>
/// <para><b>One right</b> (<see cref="CopyAsync"/>, the request and <see cref="IpFactsChangedJob"/> alike). The right is read again; it gets the date only
/// when it is still below the corrected one, still on a route that takes its date from there and holds the replaced date or none. The write is the
/// application's, conditional on the version read, with the person who corrected the date (<see cref="IpKeyChangePerson"/>). The date is sent within the
/// limit the caller of the copy gives, which starts before the date was read or written (<see cref="IpInternationalFilingDateRule.MaxParentAge"/>); after
/// it the right is <see cref="IpDateCopyOutcome.NotYet"/>.</para>
/// <para><b>Its creating Action</b> (<see cref="ActionToMoveAsync"/>). A phase right's runs from the entry date and stays as it is. A validation's runs from the
/// filing date: the right and the Action's base date are written in one transaction, each on the version read, whatever state the Action is in, as the
/// base-date change does (<see cref="IpBaseDateChange"/>). The right is <see cref="IpDateCopyOutcome.NotYet"/> and nothing is written when there are two
/// Actions, when one is not the application's own for this right or could not be read, and when its base date is not the date the right holds now: an
/// earlier difference is not settled here. With no Action there only the right is written; none is made.</para>
/// <para><b>An Action that was created in between</b> (<see cref="IpLateActionMove.MoveLateActionAsync"/>, for the base-date change too). After a validation was written without an
/// Action, or when it has the date already, an Action of it that runs from the replaced date is moved, while the validation holds the new one, in a transaction of
/// its own with a change request of its own. When that does not succeed the right has its date and is <see cref="IpDateCopyOutcome.NotYet"/>: the follow-up tries
/// again.</para>
/// <para><b>Why a right is not there yet</b> is one of the <c>ip_date_copy.</c> codes, for the log and the follow-up's row; the administrators' list has
/// <see cref="SettingOffCode"/> only. The answer of a request says <c>NOT_YET</c>.</para>
/// <para><b>The request</b> (<see cref="ReadableRightsBelowAsync"/>, <see cref="CopyForCallerAsync"/>). The rights directly below are read
/// in the order of their ids, up to <see cref="MaxRightsPerRequest"/> rights and <see cref="RequestTimeLimit"/>. The answer
/// has these rights only, each with its outcome. The creating Action of a validation is read too, and what it holds can make the outcome
/// <c>NOT_YET</c> instead of <c>FOLLOWED</c>. The validations and the unitary patent of a European patent that is itself a phase right follow with the follow-up.</para>
/// <para><b>Component justification (CLAUDE.md §11).</b> (1) Existing: <see cref="IpBaseDateChange"/> changes the dates of the one right a request names.
/// (2) Extension: the scheduled follow-up makes the same copy without a request or a caller. (3) Cost of doing nothing: a right entered from the PCT, or
/// a validation, keeps the earlier filing date after the one it comes from is corrected.</para>
/// <para>ADR-010: a static class; no DI registration. ADR-015: ids and exception types are logged, never a date.</para>
/// </remarks>
internal static class IpPctFilingDateCorrection
{
    /// <summary>The one configuration key of the setting (App Service form <c>Ip__PctFilingDateCorrection__Enabled</c>).</summary>
    internal const string EnabledKey = "Ip:PctFilingDateCorrection:Enabled";

    /// <summary>The refusal while the setting is off: the whole text, the same for every right it holds for.</summary>
    internal const string NotAvailableDetail =
        "The filing date of a PCT application or a European patent can't be changed right now, so nothing was changed. Ask your administrator.";

    /// <summary>The most rights one request goes through.</summary>
    internal const int MaxRightsPerRequest = 50;

    /// <summary>The longest one request spends on the rights below.</summary>
    internal static readonly TimeSpan RequestTimeLimit = TimeSpan.FromSeconds(10);

    // ── Why a right does not have the date yet: codes for the log and the follow-up's row; only the last one is for a person too ─────────

    /// <summary>The right, its filing type or its filing date could not be read.</summary>
    internal const string NotReadCode = "ip_date_copy.not_read";

    /// <summary>The right, or its creating Action, was changed after it was read.</summary>
    internal const string VersionMovedCode = "ip_date_copy.version_moved";

    /// <summary>A read or the write did not succeed.</summary>
    internal const string FaultCode = "ip_date_copy.fault";

    /// <summary>What the right's creating Action runs from, or the Action itself, could not be read.</summary>
    internal const string ActionNotReadCode = "ip_date_copy.action_not_read";

    /// <summary>The right has two creating Actions.</summary>
    internal const string TwoActionsCode = "ip_date_copy.two_actions";

    /// <summary>A row at an id of the right's creating Action is not the application's Action for this right.</summary>
    internal const string ActionNotOursCode = "ip_date_copy.action_not_ours";

    /// <summary>The creating Action runs from another date than the right holds.</summary>
    internal const string ActionOtherDateCode = "ip_date_copy.action_other_date";

    /// <summary>The setting is off, and the look-up saw nothing else that keeps the date from the right (a reason that only the try to copy finds shows up after
    /// the setting is on): the follow-up goes on then. No fault, and nothing to correct on a right. The administrators' list has it too
    /// (<see cref="IpUnfinishedList"/>).</summary>
    internal const string SettingOffCode = "ip_date_copy.setting_off";

    private const string VersionColumn = "versionnumber";

    private static readonly string[] RightColumns =
    [
        IpFilingTypeReader.LookupSelect(IpClassificationRules.ParentColumn), IpFilingTypeReader.LookupSelect(IpIdentity.FilingTypeColumn),
        IpBaseDateMap.FilingDateColumn, VersionColumn,
    ];

    /// <summary>One readable right in the answer: its id and what became of its date.</summary>
    internal sealed record RightOutcome(Guid Id, string Outcome);

    /// <summary>The answer of a saved correction (200): the rights directly below that take the date and that the caller can read, and the two sentences every
    /// such answer has.</summary>
    internal sealed record CorrectionAnswer(IReadOnlyList<RightOutcome> Rights, IReadOnlyList<IpKeyFieldChange.KeyChangeNotice> Notices);

    /// <summary>The two sentences of every saved correction, always both.</summary>
    internal static readonly IReadOnlyList<IpKeyFieldChange.KeyChangeNotice> Notices =
    [
        new("ip_filing_date.others_follow",
            "Other rights, also ones you can't open, may follow this date later, and dates that depend on it are calculated again."),
        new("ip_filing_date.tasks_keep_dates", "Open Tasks keep their old dates until then."),
    ];

    /// <summary>Whether the setting is on: only for <c>true</c> (any case). Absent, empty or anything else is off.</summary>
    internal static bool IsOn(IConfiguration configuration) => bool.TryParse(configuration[EnabledKey], out var on) && on;

    /// <summary>Whether a change from <paramref name="stored"/> to <paramref name="next"/> gives a right its first filing date: the one change that is saved while the
    /// setting is off. <paramref name="stored"/> is the date on the version the write is conditional on.</summary>
    internal static bool IsFirstDate(DateOnly? stored, DateOnly? next) => stored is null && next is not null;

    /// <summary>The refusal while the setting is off: a stored date would be replaced or cleared. Nothing was written.</summary>
    internal static IResult NotAvailable(string logTag, Guid id, ILogger logger, string traceId)
    {
        logger.LogWarning("{Tag} {Id} refused: {Code} (traceId={TraceId})", logTag, id, IpErrorCodes.PctFilingDateNotAvailable, traceId);
        return IpKeyFieldChange.Problem(StatusCodes.Status503ServiceUnavailable, IpErrorCodes.PctFilingDateNotAvailable, NotAvailableDetail, traceId);
    }

    /// <summary>The filing type's code when other rights can take their filing date from a right with it (<see cref="IpInternationalFilingDate.GivesItsDate"/>);
    /// <c>null</c> for any other type, no type and a type with no code. Not <c>Read</c>: the type could not be read.</summary>
    internal static async Task<(bool Read, string? Code)> SourceCodeAsync(IpRecordLookup read, Guid? filingTypeId, CancellationToken ct)
    {
        if (filingTypeId is not { } id)
            return (true, null);
        var (state, row) = await IpFilingTypeReader.ReadRowAsync(read, IpIdentity.FilingTypeTable, id, ["sprk_code"], ct).ConfigureAwait(false);
        if (state != IpRecordReadState.Read)
            return (false, null);
        var code = IpFilingTypeReader.TextOf(row!, "sprk_code");
        return (true, IpInternationalFilingDate.GivesItsDate(code) ? code : null);
    }

    /// <summary>Whether a right with this filing type takes its filing date from a parent with the type <paramref name="sourceCode"/>; <c>null</c> when it could
    /// not be read.</summary>
    internal static async Task<bool?> TakesDateFromAsync(IpRecordLookup read, Guid? filingTypeId, string sourceCode, CancellationToken ct) =>
        await IpInternationalFilingDateRule.OriginAsync(read, filingTypeId, ct).ConfigureAwait(false) is { } origin
            ? IpInternationalFilingDate.IsOrigin(origin, sourceCode)
            : null;

    /// <summary>
    /// The rights directly below <paramref name="sourceRightId"/> that take its date and that the caller can read, in the order of their ids. The application lists
    /// them with their filing types (<see cref="IpRightsBelow.ListAsync"/>); the caller's read says which they can open, and the others stay with the follow-up, unsaid. A
    /// read that faults, a list that is not complete, or a filing type of an opened right whose route is not known, throws: the caller asks before anything is written.
    /// </summary>
    internal static async Task<IReadOnlyList<Guid>> ReadableRightsBelowAsync(
        IDataverseUserClient user, IGenericEntityService entities, Guid sourceRightId, string sourceCode, CancellationToken ct)
    {
        var rights = await IpRightsBelow.ListAsync(entities, sourceRightId, ct).ConfigureAwait(false);
        var opened = await IpRightsBelow.OpenedAsync(user, [.. rights.Select(r => r.Id)], ct).ConfigureAwait(false);
        var read = WithTypesOnce(IpInternationalFilingDateRule.CallerReads(user));
        var below = new List<Guid>();
        foreach (var right in rights.Where(r => opened.Contains(r.Id)))
        {
            var takes = await TakesDateFromAsync(read, right.FilingTypeId, sourceCode, ct).ConfigureAwait(false)
                ?? throw new InvalidOperationException("The filing type of a right below could not be read as the caller.");
            if (takes)
                below.Add(right.Id);
        }

        return InOrder(below);
    }

    /// <summary>
    /// Copies the date to <paramref name="rights"/> after the date they take theirs from was saved. It never throws: a right it did not come to is
    /// <see cref="IpDateCopyOutcome.NotYet"/>, and one the caller can't read any more, or that does not take its date from there any more, is left out.
    /// </summary>
    internal static async Task<IReadOnlyList<RightOutcome>> CopyForCallerAsync(
        IDataverseUserClient user, IGenericEntityService entities, IConfiguration configuration, IReadOnlyList<Guid> rights, IpDateToCopy copy, WriteTimeLimit limit,
        TimeProvider clock, ILogger logger, CancellationToken ct)
    {
        using var requestLimit = new CancellationTokenSource(RequestTimeLimit, clock);
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(requestLimit.Token, ct);
        var read = WithTypesOnce(IpInternationalFilingDateRule.CallerReads(user));
        var outcomes = new List<RightOutcome>();
        for (var i = 0; i < rights.Count; i++)
        {
            IpDateCopyOutcome? outcome = IpDateCopyOutcome.NotYet;
            if (i < MaxRightsPerRequest && !stop.IsCancellationRequested)
            {
                try
                {
                    (outcome, _) = await CopyAsync(read, entities, configuration, rights[i], copy, limit, logger, stop.Token, readAsCaller: true).ConfigureAwait(false);
                }
                catch (OperationCanceledException)
                {
                    outcome = IpDateCopyOutcome.NotYet;
                }
            }

            if (outcome is { } known)
                outcomes.Add(new(rights[i], CodeOf(known)));
        }

        return outcomes;
    }

    /// <summary>
    /// Gives one right the date it takes from <paramref name="copy"/> (see the class remarks). No outcome: it is not there for this reader, not below that right
    /// or does not take its date from it. A read or a write that faults is <see cref="IpDateCopyOutcome.NotYet"/>, always with its code; only a cancellation of
    /// <paramref name="ct"/> throws.
    /// </summary>
    /// <param name="read">Reads as the caller in a request, as the application in the follow-up.</param>
    /// <param name="readAsCaller">Whether <paramref name="read"/> is the caller's: the parent, the filing type and the date the right holds are then read once more, as
    /// the application, after the caller's own read of the right, and must be of the same version. They are what the copy goes by.</param>
    internal static async Task<(IpDateCopyOutcome? Outcome, string? NotYetCode)> CopyAsync(
        IpRecordLookup read, IGenericEntityService entities, IConfiguration configuration, Guid rightId, IpDateToCopy copy, WriteTimeLimit limit, ILogger logger,
        CancellationToken ct, bool readAsCaller = false)
    {
        (IpDateCopyOutcome?, string?) NotYet(string code, Exception? ex = null)
        {
            logger.LogWarning("[IP-PCT-DATE] {Id}: the date was not copied yet | SourceRightId: {SourceRightId} | Code: {Code} | Fault: {Fault}",
                rightId, copy.SourceRightId, code, ex?.GetType().Name);
            return (IpDateCopyOutcome.NotYet, code);
        }

        try
        {
            var (state, row) = await IpFilingTypeReader.ReadRowAsync(read, IpFamilyInvariant.RightTable, rightId, RightColumns, ct).ConfigureAwait(false);
            if (state == IpRecordReadState.Missing)
                return (null, null);
            if (state != IpRecordReadState.Read)
                return NotYet(NotReadCode);
            if (readAsCaller)
            {
                // The caller opened the right: its parent, filing type and date are what is stored, on the version they read.
                var versionOpened = IpFilingTypeReader.NumberOf(row!, VersionColumn);
                row = await entities.RetrieveAsync(IpFamilyInvariant.RightTable, rightId,
                    [IpClassificationRules.ParentColumn, IpIdentity.FilingTypeColumn, IpBaseDateMap.FilingDateColumn, VersionColumn], ct).ConfigureAwait(false);
                if (row is null || versionOpened is null || IpKeyFieldChange.ApplicationVersionOf(row) is not { } stored)
                    return NotYet(NotReadCode);
                if (stored != versionOpened)
                    return NotYet(VersionMovedCode);
                row[VersionColumn] = stored;
            }

            if (IpFilingTypeReader.LookupOf(row!, IpClassificationRules.ParentColumn) != copy.SourceRightId)
                return (null, null);

            var type = IpFilingTypeReader.LookupOf(row!, IpIdentity.FilingTypeColumn);
            var origin = await IpInternationalFilingDateRule.OriginAsync(read, type, ct).ConfigureAwait(false);
            if (origin is { } known && !IpInternationalFilingDate.IsOrigin(known, copy.SourceCode))
                return (null, null);
            if (origin is not { } from
                || !IpInternationalFilingDate.TryReadDate(row!.Attributes.TryGetValue(IpBaseDateMap.FilingDateColumn, out var value) ? value : null, out var held)
                || IpFilingTypeReader.NumberOf(row, VersionColumn) is not { } versionRead)
            {
                return NotYet(NotReadCode);
            }

            // A validation that has the date, now or already: its creating Action that still runs from the replaced one follows.
            async Task<(IpDateCopyOutcome?, string?)> FollowedAsync() =>
                from == IpFilingDateOrigin.EuropeanPatent && copy is { Date: { } now, Replaced: { } was } && was != now
                && await IpLateActionMove.MoveLateActionAsync(read, entities, configuration,
                    new IpSavedDate(rightId, type!.Value, IpBaseDateMap.FilingDateColumn, was, now, copy.PersonId), limit, logger, ct).ConfigureAwait(false) is { } left
                    ? NotYet(left)
                    : (IpDateCopyOutcome.Followed, null);

            if (Settled(held, copy) is { } settled)
                return settled == IpDateCopyOutcome.Followed ? await FollowedAsync().ConfigureAwait(false) : (settled, null);

            var decision = IpInternationalFilingDate.Decide(
                from, IpPctParent.Of(copy.SourceCode, copy.Date), namesFilingDate: false, held, entryDate: null);
            var date = decision.Date!.Value.ToDateTime(TimeOnly.MinValue, DateTimeKind.Unspecified);
            UpdateRequest? action = null;
            if (from == IpFilingDateOrigin.EuropeanPatent)
            {
                (action, var notYet) = await ActionToMoveAsync(read, entities, rightId, type!.Value, IpBaseDateMap.FilingDateColumn, held, date, ct).ConfigureAwait(false);
                if (notYet is not null)
                    return NotYet(notYet);
            }

            var fields = new Dictionary<string, object>(StringComparer.Ordinal) { [IpBaseDateMap.FilingDateColumn] = date };
            IpKeyChangePerson.Set(fields, copy.PersonId);
            var version = versionRead.ToString(CultureInfo.InvariantCulture);
            using (var send = limit.StartSend(ct))
            {
                if (action is null)
                {
                    await entities.UpdateIfRowVersionMatchesAsync(IpFamilyInvariant.RightTable, rightId, version, fields, send.Token).ConfigureAwait(false);
                }
                else
                {
                    var right = new Entity(IpFamilyInvariant.RightTable, rightId) { RowVersion = version };
                    right.Attributes.AddRange(fields);
                    await entities.ExecuteTransactionAsync(
                        [new UpdateRequest { Target = right, ConcurrencyBehavior = ConcurrencyBehavior.IfRowVersionMatches }, action], send.Token).ConfigureAwait(false);
                }
            }

            return action is null ? await FollowedAsync().ConfigureAwait(false) : (IpDateCopyOutcome.Followed, null);
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            return NotYet(ex is DBConcurrencyException || SignalWriter.IsConcurrencyVersionMismatch(ex) ? VersionMovedCode : FaultCode, ex);
        }
    }

    /// <summary>
    /// THE one decision whether a right's creating Action may be moved to another date: the update of the Action that runs from the right's <paramref name="column"/>,
    /// to <paramref name="date"/>, for the caller's transaction; neither when the filing type's Action does not run from it or none is there; or why the right can't
    /// get the date (see the class remarks). The Action is looked for at every id it can have for the type's code, as the application, and one with that code at
    /// another id counts too. Its state is not asked.
    /// </summary>
    internal static async Task<(UpdateRequest? Move, string? NotYetCode)> ActionToMoveAsync(
        IpRecordLookup read, IGenericEntityService entities, Guid rightId, Guid filingTypeId, string column, DateOnly? held, DateTime date, CancellationToken ct)
    {
        try
        {
            var (state, type) = await IpFilingTypeReader.ReadRowAsync(
                read, IpIdentity.FilingTypeTable, filingTypeId, [IpBaseDateMap.CreatingActionCodeColumn], ct).ConfigureAwait(false);
            var code = state == IpRecordReadState.Read ? IpFilingTypeReader.TextOf(type!, IpBaseDateMap.CreatingActionCodeColumn)?.Trim() : null;
            var mapping = IpBaseDateMap.Resolve(code);
            if (mapping.Kind is IpBaseDateMapKind.NoCode or IpBaseDateMapKind.Unknown)
                return (null, ActionNotReadCode);
            if (mapping.Column != column)
                return (null, null);

            var actions = (await IpCreatingActionWriter.ReadActionsOfAsync(entities, rightId, ct).ConfigureAwait(false))
                .Where(a => IpCreatingActionWriter.IsIdFor(a.Id, rightId, code!) || IpCreatingActionWriter.CodeOf(a) == code).ToList();
            if (actions.Count == 0)
                return (null, null);
            if (actions.Count > 1)
                return (null, TwoActionsCode);

            var action = actions[0];
            var me = await entities.GetCurrentIdentityIdAsync(ct).ConfigureAwait(false);
            if (me == Guid.Empty)
                return (null, ActionNotReadCode);
            if (!IpCreatingActionWriter.IsAppWrittenActionOf(action, rightId, me) || IpCreatingActionWriter.CodeOf(action) != code)
                return (null, ActionNotOursCode);
            if (IpCreatingActionWriter.VersionOf(action) is not { } version)
                return (null, ActionNotReadCode);
            return IpCreatingActionWriter.BaseDateOf(action) == held
                ? (IpCreatingActionWriter.BaseDateUpdate(action.Id, date, version), null)
                : (null, ActionOtherDateCode);
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            return (null, ActionNotReadCode);
        }
    }

    /// <summary>What a right below that holds <paramref name="held"/> comes to without a write; <c>null</c>: it gets the date.</summary>
    /// <remarks>A date that is cleared, and later set again to another one, is not followed by itself: a cleared date is copied to no right, and the change
    /// that sets the new one replaced no date. A right that still holds the date from before is <see cref="IpDateCopyOutcome.OtherDate"/>, and on the
    /// administrators' list (<see cref="IpUnfinishedList"/>). A person sets its date.</remarks>
    internal static IpDateCopyOutcome? Settled(DateOnly? held, IpDateToCopy copy) =>
        held == copy.Date ? IpDateCopyOutcome.Followed
        : copy.Date is null || (held is not null && held != copy.Replaced) ? IpDateCopyOutcome.OtherDate
        : null;

    /// <summary>The fixed order of the rights: by id, as text.</summary>
    internal static IReadOnlyList<Guid> InOrder(IEnumerable<Guid> rights) => [.. rights.Order(ByText)];

    /// <summary>Compares ids as text, the one order of the copy and the walk.</summary>
    internal static readonly IComparer<Guid> ByText = Comparer<Guid>.Create((a, b) => string.CompareOrdinal(a.ToString("D"), b.ToString("D")));

    /// <summary>The same reader, asking for the same columns of a filing type once.</summary>
    internal static IpRecordLookup WithTypesOnce(IpRecordLookup read)
    {
        var types = new Dictionary<(Guid Id, string Columns), Entity?>();
        return async (table, id, columns, ct) =>
        {
            if (table != IpIdentity.FilingTypeTable)
                return await read(table, id, columns, ct).ConfigureAwait(false);
            var key = (id, string.Join(",", columns));
            if (!types.TryGetValue(key, out var row))
                types[key] = row = await read(table, id, columns, ct).ConfigureAwait(false);
            return row;
        };
    }

    private static string CodeOf(IpDateCopyOutcome outcome) => outcome switch
    {
        IpDateCopyOutcome.Followed => "FOLLOWED",
        IpDateCopyOutcome.OtherDate => "OTHER_DATE",
        _ => "NOT_YET",
    };
}
