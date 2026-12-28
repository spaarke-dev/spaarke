using System.Data;
using System.Globalization;
using System.Text.Json;
using Microsoft.Xrm.Sdk;
using Spaarke.Dataverse;
using Spaarke.Dataverse.Ip;
using Spaarke.Dataverse.Ip.Registration;
using Sprk.Bff.Api.Infrastructure.Dataverse;
using Sprk.Bff.Api.Services.Dataverse;
using Sprk.Bff.Api.Services.Signals;

namespace Sprk.Bff.Api.Services.Ip;

/// <summary>What became of a phase right's filing date when the date of its PCT application was corrected.</summary>
internal enum IpDateCopyOutcome
{
    /// <summary>Not yet: a read or the write did not succeed, or the request's limit was reached. The follow-up goes on.</summary>
    NotYet = 0,

    /// <summary>The right has the PCT application's date.</summary>
    Followed,

    /// <summary>The right holds another date and was not changed.</summary>
    OtherDate,
}

/// <summary>The date to copy: the PCT application, its date now, the date that was replaced, and the person who corrected it.</summary>
internal sealed record IpDateToCopy(Guid PctRightId, DateOnly? Date, DateOnly? Replaced, Guid PersonId);

/// <summary>
/// spaarke-ip-module-r1: the correction of a PCT application's filing date (filing type <see cref="IpInternationalFilingDate.PctApplicationCode"/>): the
/// one setting it is behind, and the copy of the date to the phase rights below it.
/// </summary>
/// <remarks>
/// <para><b>The setting</b> (<see cref="EnabledKey"/>, off by default, read for each request and each run). Off: a change of the filing date of any right
/// that other rights can take theirs from (<see cref="IpInternationalFilingDate.GivesItsDate"/>: a PCT application, a European patent) is 503
/// <see cref="IpErrorCodes.PctFilingDateNotAvailable"/> with <see cref="NotAvailableDetail"/>, and the follow-up does nothing.</para>
/// <para><b>One right</b> (<see cref="CopyAsync"/>, the request and <see cref="IpFactsChangedJob"/> alike). The right is read again; it gets the date only
/// when it is still below the application, still on a phase route and holds the replaced date or none. The write is the application's, conditional on
/// the version read, with the person who corrected the date (<see cref="IpKeyChangePerson"/>). The right's creating Action runs from the entry date
/// and stays as it is. The date is sent within the limit the caller of the copy gives, which starts before the date was read or written
/// (<see cref="IpInternationalFilingDateRule.MaxParentAge"/>); after it the right is <see cref="IpDateCopyOutcome.NotYet"/>.</para>
/// <para><b>The request</b> (<see cref="ReadablePhaseRightsAsync"/>, <see cref="CopyForCallerAsync"/>). The rights are listed and read as the caller, in the
/// order of their ids, up to <see cref="MaxRightsPerRequest"/> rights and <see cref="RequestTimeLimit"/>. No read of the application reaches the answer.</para>
/// <para><b>Component justification (CLAUDE.md §11).</b> (1) Existing: <see cref="IpBaseDateChange"/> changes the dates of the one right a request names.
/// (2) Extension: the scheduled follow-up makes the same copy without a request or a caller. (3) Cost of doing nothing: a right entered from the PCT
/// keeps the earlier international filing date after its PCT application's is corrected.</para>
/// <para>ADR-010: a static class; no DI registration. ADR-015: ids and exception types are logged, never a date.</para>
/// </remarks>
internal static class IpPctFilingDateCorrection
{
    /// <summary>The one configuration key of the setting (App Service form <c>Ip__PctFilingDateCorrection__Enabled</c>).</summary>
    internal const string EnabledKey = "Ip:PctFilingDateCorrection:Enabled";

    /// <summary>The refusal while the setting is off: the whole text, the same for every right it holds for.</summary>
    internal const string NotAvailableDetail =
        "The filing date of a PCT application or a European patent can't be changed right now, so nothing was changed. Ask your administrator.";

    /// <summary>The most phase rights one request goes through.</summary>
    internal const int MaxRightsPerRequest = 50;

    /// <summary>The longest one request spends on phase rights.</summary>
    internal static readonly TimeSpan RequestTimeLimit = TimeSpan.FromSeconds(10);

    private const string VersionColumn = "versionnumber";

    private static readonly string[] RightColumns =
    [
        IpFilingTypeReader.LookupSelect(IpClassificationRules.ParentColumn), IpFilingTypeReader.LookupSelect(IpIdentity.FilingTypeColumn),
        IpBaseDateMap.FilingDateColumn, VersionColumn,
    ];

    /// <summary>One readable phase right in the answer: its id and what became of its date.</summary>
    internal sealed record PhaseRightOutcome(Guid Id, string Outcome);

    /// <summary>The answer of a saved correction (200): the phase rights the caller can read, and the two sentences every such answer has.</summary>
    internal sealed record CorrectionAnswer(IReadOnlyList<PhaseRightOutcome> Rights, IReadOnlyList<IpKeyFieldChange.KeyChangeNotice> Notices);

    /// <summary>The two sentences of every saved correction, always both.</summary>
    internal static readonly IReadOnlyList<IpKeyFieldChange.KeyChangeNotice> Notices =
    [
        new("ip_filing_date.others_follow",
            "Rights that you can't open may also follow this date, and dates that depend on it are calculated again later."),
        new("ip_filing_date.tasks_keep_dates", "Open Tasks keep their old dates until then."),
    ];

    /// <summary>Whether the setting is on: only for <c>true</c> (any case). Absent, empty or anything else is off.</summary>
    internal static bool IsOn(IConfiguration configuration) => bool.TryParse(configuration[EnabledKey], out var on) && on;

    /// <summary>The refusal while the setting is off. Nothing was written.</summary>
    internal static IResult NotAvailable(string logTag, Guid id, ILogger logger, string traceId)
    {
        logger.LogWarning("{Tag} {Id} refused: {Code} (traceId={TraceId})", logTag, id, IpErrorCodes.PctFilingDateNotAvailable, traceId);
        return IpKeyFieldChange.Problem(StatusCodes.Status503ServiceUnavailable, IpErrorCodes.PctFilingDateNotAvailable, NotAvailableDetail, traceId);
    }

    /// <summary>Whether the filing type is the PCT application's; <c>null</c> when it could not be read. A right with no filing type, or a type with no
    /// code, is not one.</summary>
    internal static async Task<bool?> IsPctApplicationAsync(IpRecordLookup read, Guid? filingTypeId, CancellationToken ct) =>
        await GivesItsDateAsync(read, filingTypeId, ct).ConfigureAwait(false) is { } known ? known.Pct : null;

    /// <summary>Whether other rights can take their filing date from a right with this filing type (<see cref="IpInternationalFilingDate.GivesItsDate"/>), and
    /// whether the type is the PCT application's; <c>null</c> when it could not be read. A right with no filing type, or a type with no code, is neither.</summary>
    internal static async Task<(bool Gives, bool Pct)?> GivesItsDateAsync(IpRecordLookup read, Guid? filingTypeId, CancellationToken ct)
    {
        if (filingTypeId is not { } id)
            return (false, false);
        var (state, row) = await IpFilingTypeReader.ReadRowAsync(read, IpIdentity.FilingTypeTable, id, ["sprk_code"], ct).ConfigureAwait(false);
        if (state != IpRecordReadState.Read)
            return null;
        var code = IpFilingTypeReader.TextOf(row!, "sprk_code");
        return (IpInternationalFilingDate.GivesItsDate(code), IpInternationalFilingDate.IsOrigin(IpFilingDateOrigin.PctApplication, code));
    }

    /// <summary>
    /// The phase rights below <paramref name="pctRightId"/> that the caller can read, in the order of their ids. A read that faults, or a list that is not
    /// complete, throws: the caller asks before anything is written.
    /// </summary>
    internal static async Task<IReadOnlyList<Guid>> ReadablePhaseRightsAsync(IDataverseUserClient user, Guid pctRightId, CancellationToken ct)
    {
        var typeColumn = IpFilingTypeReader.LookupSelect(IpIdentity.FilingTypeColumn);
        var answer = await user.GetAsync(
            $"sprk_iprights?$select=sprk_iprightid,{typeColumn}&$filter={IpFilingTypeReader.LookupSelect(IpClassificationRules.ParentColumn)} eq {pctRightId:D}", ct)
            .ConfigureAwait(false);
        if (answer is not { IsSuccess: true, Body: { ValueKind: JsonValueKind.Object } body } || !body.TryGetProperty("value", out var rows)
            || rows.ValueKind != JsonValueKind.Array || body.TryGetProperty("@odata.nextLink", out _))
        {
            throw new InvalidOperationException("The rights below the PCT application could not all be read as the caller.");
        }

        var read = WithTypesOnce(IpInternationalFilingDateRule.CallerReads(user));
        var phaseRights = new List<Guid>();
        foreach (var row in rows.EnumerateArray())
        {
            Guid? type = row.TryGetProperty(typeColumn, out var value) && value.ValueKind == JsonValueKind.String ? value.GetGuid() : null;
            var phase = await IpInternationalFilingDateRule.IsPhaseRightAsync(read, type, ct).ConfigureAwait(false)
                ?? throw new InvalidOperationException("A filing type below the PCT application could not be read as the caller.");
            if (phase)
                phaseRights.Add(row.GetProperty("sprk_iprightid").GetGuid());
        }

        return InOrder(phaseRights);
    }

    /// <summary>
    /// Copies the date to <paramref name="phaseRights"/> after the PCT application's own date was saved. It never throws: a right it did not come to is
    /// <see cref="IpDateCopyOutcome.NotYet"/>, and one the caller can't read any more, or that is no phase right below the application any more, is left out.
    /// </summary>
    internal static async Task<IReadOnlyList<PhaseRightOutcome>> CopyForCallerAsync(
        IDataverseUserClient user, IGenericEntityService entities, IReadOnlyList<Guid> phaseRights, IpDateToCopy copy, WriteTimeLimit limit, TimeProvider clock,
        ILogger logger, CancellationToken ct)
    {
        using var requestLimit = new CancellationTokenSource(RequestTimeLimit, clock);
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(requestLimit.Token, ct);
        var read = WithTypesOnce(IpInternationalFilingDateRule.CallerReads(user));
        var outcomes = new List<PhaseRightOutcome>();
        for (var i = 0; i < phaseRights.Count; i++)
        {
            IpDateCopyOutcome? outcome = IpDateCopyOutcome.NotYet;
            if (i < MaxRightsPerRequest && !stop.IsCancellationRequested)
            {
                try
                {
                    outcome = await CopyAsync(read, entities, phaseRights[i], copy, limit, logger, stop.Token).ConfigureAwait(false);
                }
                catch (OperationCanceledException)
                {
                    outcome = IpDateCopyOutcome.NotYet;
                }
            }

            if (outcome is { } known)
                outcomes.Add(new(phaseRights[i], CodeOf(known)));
        }

        return outcomes;
    }

    /// <summary>
    /// Gives one right the date of its PCT application (see the class remarks). <c>null</c>: it is not there for this reader, not below the application or
    /// not on a phase route. A read or a write that faults is <see cref="IpDateCopyOutcome.NotYet"/>; only a cancellation of <paramref name="ct"/> throws.
    /// </summary>
    internal static async Task<IpDateCopyOutcome?> CopyAsync(
        IpRecordLookup read, IGenericEntityService entities, Guid rightId, IpDateToCopy copy, WriteTimeLimit limit, ILogger logger, CancellationToken ct)
    {
        try
        {
            var (state, row) = await IpFilingTypeReader.ReadRowAsync(read, IpFamilyInvariant.RightTable, rightId, RightColumns, ct).ConfigureAwait(false);
            if (state == IpRecordReadState.Missing)
                return null;
            if (state != IpRecordReadState.Read)
                return IpDateCopyOutcome.NotYet;
            if (IpFilingTypeReader.LookupOf(row!, IpClassificationRules.ParentColumn) != copy.PctRightId)
                return null;

            var phase = await IpInternationalFilingDateRule.IsPhaseRightAsync(
                read, IpFilingTypeReader.LookupOf(row!, IpIdentity.FilingTypeColumn), ct).ConfigureAwait(false);
            if (phase == false)
                return null;
            if (phase is null
                || !IpInternationalFilingDate.TryReadDate(row!.Attributes.TryGetValue(IpBaseDateMap.FilingDateColumn, out var value) ? value : null, out var held)
                || IpFilingTypeReader.NumberOf(row, VersionColumn) is not { } version)
            {
                return IpDateCopyOutcome.NotYet;
            }

            if (Settled(held, copy) is { } settled)
                return settled;

            var decision = IpInternationalFilingDate.Decide(IpFilingDateOrigin.PctApplication,
                IpPctParent.Of(IpInternationalFilingDate.PctApplicationCode, copy.Date), namesFilingDate: false, held, entryDate: null);
            var fields = new Dictionary<string, object>(StringComparer.Ordinal)
            {
                [IpBaseDateMap.FilingDateColumn] = decision.Date!.Value.ToDateTime(TimeOnly.MinValue, DateTimeKind.Unspecified),
            };
            IpKeyChangePerson.Set(fields, copy.PersonId);
            using var send = limit.StartSend(ct);
            await entities.UpdateIfRowVersionMatchesAsync(
                IpFamilyInvariant.RightTable, rightId, version.ToString(CultureInfo.InvariantCulture), fields, send.Token).ConfigureAwait(false);
            return IpDateCopyOutcome.Followed;
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            logger.LogWarning("[IP-PCT-DATE] {Id}: the date was not copied yet ({Reason}) | PctRightId: {PctRightId}", rightId,
                ex is DBConcurrencyException || SignalWriter.IsConcurrencyVersionMismatch(ex) ? "version_moved" : ex.GetType().Name, copy.PctRightId);
            return IpDateCopyOutcome.NotYet;
        }
    }

    /// <summary>What a phase right that holds <paramref name="held"/> comes to without a write; <c>null</c>: it gets the date.</summary>
    /// <remarks>A PCT date that is cleared, and later set again to another one, is not followed by itself: a cleared date is copied to no right, and the change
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
