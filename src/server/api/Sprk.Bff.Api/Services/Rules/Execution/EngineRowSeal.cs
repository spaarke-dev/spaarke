using System.Globalization;
using System.Text.Json;
using Microsoft.Xrm.Sdk;
using Spaarke.Rules.Plans;
using Sprk.Bff.Api.Services.Access;
using Sprk.Bff.Api.Services.Rules.Execution.Core;
using Sprk.Bff.Api.Services.Rules.Execution.Intake;

namespace Sprk.Bff.Api.Services.Rules.Execution;

/// <summary>
/// THE check of an engine row (spaarke-rules-engine-r1 task 405h): whether a stored <c>sprk_event</c> still carries the stamps the engine gave it. A row is
/// verified when its origin is Engine with every required stamp, this application created it for nobody (<see cref="EngineTaskRow.IsAppCreated"/>), and
/// its seal (<see cref="EngineEventColumns.EngineSeal"/>) is the seal of its own id and stamps (<see cref="EventSeal"/>). Code that relies on a stamp asks
/// <see cref="Verify"/> first and works on the <see cref="VerifiedEngineRow"/> it gives; nothing else can make one.
/// </summary>
/// <remarks>
/// <para><b>One column list.</b> The seal is selected only through <see cref="ReadColumns"/>, together with everything it covers, so a row that has a
/// seal in it was read with all of them (ArchTest <c>EngineRowSealGuardTests</c>). A row read without the seal is not verified. The read is always the
/// application's.</para>
/// <para><b>Exact.</b> The stored seal is compared as text, ordinally. A blank one is missing; any other difference (case, a space, an unknown version, a
/// stamp that cannot be read) is a mismatch.</para>
/// <para><b>Who seals.</b> The creator (<see cref="ForCreate"/>, in the one create) and the writer (<see cref="Reseal"/>, in the conditional write of the
/// row it verified). No other code gives a stored row a seal, and a row without one is never given one.</para>
/// <para><b>A deleted source Action.</b> Dataverse then empties the link, so the row is not verified. A renewal period's completion Action has an answer of its
/// own for it (<see cref="SourceDeletedAction"/>, which names who asks); here, and for every other reader, the row is refused.</para>
/// <para><b>Component justification (CLAUDE.md section 11).</b> (1) Existing: <see cref="EngineEventColumns.IsEngineStamped"/> and
/// <see cref="EngineTaskRow.IsAppCreated"/>, which this asks, and <c>EngineTaskOrigin</c>, which ties a Task's intent key to its Action. (2) Extension:
/// they compare a row's columns with one another; none can say that the row still carries what was written. (3) Cost of doing nothing: the condition for
/// switching renewals on (notes/renewal-period-standing.md, row 7) is not met.</para>
/// </remarks>
internal static class EngineRowSeal
{
    /// <summary>The origin is not Engine, or a required stamp is missing.</summary>
    internal const string NotEngine = "not_engine";

    /// <summary>The row was not created by this application for nobody.</summary>
    internal const string NotAppCreated = "not_app_created";

    /// <summary>The row has no seal, or it was not read.</summary>
    internal const string SealMissing = "seal_missing";

    /// <summary>The row has a seal, and it is not the seal of the row's id and stamps.</summary>
    internal const string SealMismatch = "seal_mismatch";

    /// <summary><see cref="MissingSealKind"/>: the row was created before sealing started in this environment.</summary>
    internal const string MadeBeforeSeal = "made_before_seal";

    /// <summary><see cref="MissingSealKind"/>: the row has no seal and nothing shows that it is older than the start of sealing. A fault.</summary>
    internal const string HasNoSeal = "has_no_seal";

    /// <summary><see cref="EngineSealVerdict.Kind"/>: a docket candidate (task 500b). It has no rule stamps, so it is refused here as <see cref="NotEngine"/>;
    /// the candidate store has a check of its own (<c>CandidateRow.Check</c>). Named only for a row whose stamps are a candidate's, unchanged.</summary>
    internal const string DocketCandidateKind = "docket_candidate";

    /// <summary>When the row was created (Dataverse sets it).</summary>
    internal const string CreatedOnColumn = "createdon";

    /// <summary>Set when a creation date was given instead of the real one (an import).</summary>
    internal const string OverriddenCreatedOnColumn = "overriddencreatedon";

    /// <summary>The columns the seal covers, besides the row's id.</summary>
    internal static readonly IReadOnlyList<string> SealedColumns =
    [
        EngineEventColumns.Source, EngineEventColumns.IntentKey, EngineEventColumns.RuleKey, EngineEventColumns.RuleVersion, EngineEventColumns.ReleaseId,
        EngineEventColumns.ContentHash, EngineEventColumns.EngineRight, EngineEventColumns.SourceAction, EngineEventColumns.MemberKey, EngineEventColumns.BlockId,
        EngineEventColumns.ClosureGroup, EngineEventRegardingLock.TypeCodeColumn, EngineEventColumns.BaseDate, EngineEventRegardingLock.RightColumn,
        EngineEventColumns.OfficeTimeZone,
    ];

    /// <summary>What <see cref="Verify"/> reads: the sealed columns, the seal and the creator columns. Every read of a row to be verified selects all of them.</summary>
    internal static readonly string[] ReadColumns = [.. SealedColumns, EngineEventColumns.EngineSeal, .. EngineTaskRow.CreatorColumns];

    /// <summary><paramref name="columns"/> and <see cref="ReadColumns"/>, each once: the column set of a read that needs more than the check does.</summary>
    internal static string[] With(params IEnumerable<string> columns) => [.. ReadColumns.Concat(columns).Distinct(StringComparer.Ordinal)];

    /// <summary>
    /// The verified stamps of <paramref name="row"/>, or the one reason there are none. <paramref name="app"/> is this application's own systemuser
    /// (<c>IGenericEntityService.GetCurrentIdentityIdAsync</c>). Pure; it never throws for what a row holds.
    /// </summary>
    internal static EngineSealVerdict Verify(Entity row, Guid app) => VerifiedEngineRow.Check(row, app);

    /// <summary><see cref="Verify"/>, and one log line (<see cref="LogRefused"/>) when the seal is why the row is not verified. The way a reader asks.</summary>
    internal static EngineSealVerdict VerifyAndLog(Entity row, Guid app, ILogger logger, string path)
    {
        var verdict = Verify(row, app);
        if (verdict.IsSealReason)
            LogRefused(logger, row.Id, verdict.Reason, path);
        return verdict;
    }

    /// <summary>
    /// The seal of a row about to be created with <paramref name="body"/> (its finished Web API body) under <paramref name="eventId"/>. Null when a stamp
    /// cannot be sealed: it starts or ends with a space, which may not be stored exactly as sent, or it has no UTF-8 form.
    /// </summary>
    internal static string? ForCreate(Guid eventId, IReadOnlyDictionary<string, object?> body)
    {
        ArgumentNullException.ThrowIfNull(body);
        var values = new Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase);
        foreach (var (key, value) in body)
        {
            var column = SecureRootInheritance.NormalizeColumn(key).Trim();
            if (SealedColumns.Contains(column, StringComparer.OrdinalIgnoreCase))
                values[column] = value;
        }

        if (HasOuterSpace(values.Values))
            return null;

        T? Of<T>(string column) => values.TryGetValue(column, out var value) && value is not null
            ? value is T typed ? typed : throw new InvalidOperationException($"The create body's {column} is not in a shape the seal can read.")
            : default;
        Guid? Lookup(string column) => Of<string>(column) is { } bind ? BoundId(column, bind) : null;
        int? source = values.TryGetValue(EngineEventColumns.Source, out var origin) ? (int?)Convert.ToInt32(origin, CultureInfo.InvariantCulture) : null;

        return Seal(new EventSealValues
        {
            EventId = eventId,
            Source = source,
            IntentKey = Of<string>(EngineEventColumns.IntentKey),
            RuleKey = Of<string>(EngineEventColumns.RuleKey),
            RuleVersion = Of<string>(EngineEventColumns.RuleVersion),
            ReleaseId = Of<string>(EngineEventColumns.ReleaseId),
            ContentHash = Of<string>(EngineEventColumns.ContentHash),
            EngineRight = Lookup(EngineEventColumns.EngineRight),
            SourceAction = Lookup(EngineEventColumns.SourceAction),
            MemberKey = Of<string>(EngineEventColumns.MemberKey),
            BlockId = Of<string>(EngineEventColumns.BlockId),
            ClosureGroup = Of<string>(EngineEventColumns.ClosureGroup),
            TypeCode = Of<string>(EngineEventRegardingLock.TypeCodeColumn),
            BaseDate = Of<string>(EngineEventColumns.BaseDate) is { } day ? DateOnly.ParseExact(day, "yyyy-MM-dd", CultureInfo.InvariantCulture) : null,
            RegardingRight = Lookup(EngineEventRegardingLock.RightColumn),
            OfficeTimeZone = Of<string>(EngineEventColumns.OfficeTimeZone),
        });
    }

    /// <summary>
    /// The seal of <paramref name="row"/> once <paramref name="writes"/> (SDK values, by column) are stored: the values it was verified with, and over them
    /// the ones the same conditional write stores. A value the writer holds back is not in <paramref name="writes"/>, so the stored one is sealed. Only a
    /// verified row can be resealed. Throws for a write the row could not be verified with afterwards, a text that starts or ends with a space included.
    /// </summary>
    internal static string Reseal(VerifiedEngineRow row, IReadOnlyDictionary<string, object> writes)
    {
        ArgumentNullException.ThrowIfNull(row);
        ArgumentNullException.ThrowIfNull(writes);
        var after = new Entity(EngineEventColumns.Table, row.EventId);
        foreach (var column in SealedColumns)
        {
            if (writes.TryGetValue(column, out var written))
                after[column] = written;
        }

        return !HasOuterSpace(after.Attributes.Values) && VerifiedEngineRow.ValuesOf(after, row.Values) is { } values && Seal(values) is { } seal
            ? seal
            : throw new InvalidOperationException("An engine write holds a value the seal cannot read.");
    }

    /// <summary>
    /// For a row refused as <see cref="SealMissing"/>: whether it is older than the start of sealing (<see cref="MadeBeforeSeal"/>, strictly before) or not
    /// (<see cref="HasNoSeal"/>: newer, no valid <paramref name="start"/>, a creation date that was overridden or not read). Null for a row with a seal. It
    /// only names the refusal: the row stays unverified, and the engine's own paths never ask it. The read selects <see cref="CreatedOnColumn"/> and
    /// <see cref="OverriddenCreatedOnColumn"/>.
    /// </summary>
    internal static string? MissingSealKind(Entity row, EngineSealStart start)
    {
        ArgumentNullException.ThrowIfNull(row);
        ArgumentNullException.ThrowIfNull(start);
        if (HasSeal(row))
            return null;

        return start.StartedOn is { } startedOn
               && row.GetAttributeValue<DateTime?>(OverriddenCreatedOnColumn) is null
               && row.GetAttributeValue<DateTime?>(CreatedOnColumn) is { } created
               && EngineSealStart.Utc(created) < startedOn
            ? MadeBeforeSeal
            : HasNoSeal;
    }

    /// <summary>Whether <paramref name="row"/> has any seal at all, valid or not. It says nothing about trust.</summary>
    internal static bool HasSeal(Entity row)
    {
        ArgumentNullException.ThrowIfNull(row);
        return row.Attributes.TryGetValue(EngineEventColumns.EngineSeal, out var seal) && seal is not null && !(seal is string text && string.IsNullOrWhiteSpace(text));
    }

    /// <summary>Whether <paramref name="row"/>'s stored seal is, as text, the seal of <paramref name="values"/>.</summary>
    internal static bool IsSealOf(Entity row, EventSealValues values)
    {
        ArgumentNullException.ThrowIfNull(row);
        return row.GetAttributeValue<object>(EngineEventColumns.EngineSeal) is string stored && string.Equals(stored, Seal(values), StringComparison.Ordinal);
    }

    /// <summary>
    /// Logs one refused row under <see cref="ExecutorCodes.SealRefused"/>: the row's id, the reason and what was refused; never a stamp or a seal. In a rules
    /// run it is also counted in the run's result, and logged once for each <paramref name="path"/> (<see cref="EngineSealRefusals"/>).
    /// </summary>
    internal static void LogRefused(ILogger logger, Guid eventId, string? reason, string path)
    {
        if (EngineSealRefusals.Met(eventId, path))
        {
            logger.LogWarning(RulesExecutionEvents.EngineSealRefused, "[RULES-SEAL] {Path}: event {EventId} refused ({Code}, {Reason}); nothing is done with it.",
                path, eventId, ExecutorCodes.SealRefused, reason);
        }
    }

    /// <summary>The seal of <paramref name="values"/>, or null when one of them has no stable form.</summary>
    internal static string? Seal(EventSealValues values)
    {
        try
        {
            return EventSeal.Compute(values);
        }
        catch (ArgumentException)
        {
            return null;
        }
    }

    /// <summary>Whether one of <paramref name="values"/> is a text that starts or ends with a space: it may not be stored exactly as sent, so it is not sealed.</summary>
    private static bool HasOuterSpace(IEnumerable<object?> values) =>
        values.OfType<string>().Any(text => text.Length > 0 && (char.IsWhiteSpace(text[0]) || char.IsWhiteSpace(text[^1])));

    /// <summary>The id of a Web API bind (<c>/set(id)</c>).</summary>
    private static Guid BoundId(string column, string bind)
    {
        var open = bind.LastIndexOf('(');
        return open >= 0 && bind.EndsWith(')') && Guid.TryParseExact(bind[(open + 1)..^1], "D", out var id)
            ? id
            : throw new InvalidOperationException($"The create body's {column} is not a bind the seal can read.");
    }
}

/// <summary>What <see cref="EngineRowSeal.Verify"/> found. Exactly one is set: the verified row, or the reason there is none.</summary>
internal readonly record struct EngineSealVerdict(VerifiedEngineRow? Verified, string? Reason)
{
    /// <summary>The seal itself is missing or different (the row is an engine row this application created in every other way).</summary>
    internal bool IsSealReason => Reason is EngineRowSeal.SealMissing or EngineRowSeal.SealMismatch;

    /// <summary>What a refused row is, when it has a name of its own (<see cref="EngineRowSeal.DocketCandidateKind"/>); null otherwise. It grants nothing.</summary>
    internal string? Kind { get; init; }
}

/// <summary>
/// An engine row whose stamps are the engine's own, with the values its seal covers (task 405h). Only <see cref="EngineRowSeal.Verify"/> gives one: the
/// constructor is private. A method that acts on an engine row takes this type, not the stored row.
/// </summary>
internal sealed class VerifiedEngineRow
{
    private VerifiedEngineRow(Entity row, EventSealValues values)
    {
        Row = row;
        Values = values;
    }

    /// <summary>The stored row, for its columns the seal does not cover (its status, its dates, its run). A sealed value is read from this type.</summary>
    internal Entity Row { get; }

    /// <summary>The sealed values, as they were when the row was verified.</summary>
    internal EventSealValues Values { get; }

    internal Guid EventId => Values.EventId;

    internal string? IntentKey => Values.IntentKey;

    internal string RuleKey => Values.RuleKey!;

    internal string RuleVersion => Values.RuleVersion!;

    internal string ReleaseId => Values.ReleaseId!;

    internal string ContentHash => Values.ContentHash!;

    /// <summary>The right the row is about, or null.</summary>
    internal Guid? RightId => Values.EngineRight;

    /// <summary>The Action whose evaluation made the row, or null.</summary>
    internal Guid? SourceActionId => Values.SourceAction;

    internal string? MemberKey => Values.MemberKey;

    internal string? BlockId => Values.BlockId;

    internal string? ClosureGroup => Values.ClosureGroup;

    internal string? TypeCode => Values.TypeCode;

    internal DateOnly? BaseDate => Values.BaseDate;

    internal string? OfficeTimeZone => Values.OfficeTimeZone;

    /// <summary>The row's rule stamp, for a write that keeps it.</summary>
    internal EngineEventStamp Stamp => new(RuleKey, RuleVersion, ReleaseId, ContentHash);

    /// <summary><see cref="EngineRowSeal.Verify"/>, and the only place that makes a verified row.</summary>
    internal static EngineSealVerdict Check(Entity row, Guid app)
    {
        ArgumentNullException.ThrowIfNull(row);
        if (!EngineEventColumns.IsEngineStamped(row))
        {
            return new EngineSealVerdict(null, EngineRowSeal.NotEngine)
            {
                Kind = CandidateRow.HasCandidateStamps(row, app) ? EngineRowSeal.DocketCandidateKind : null,
            };
        }

        if (!EngineTaskRow.IsAppCreated(row, app))
            return new EngineSealVerdict(null, EngineRowSeal.NotAppCreated);
        if (!EngineRowSeal.HasSeal(row))
            return new EngineSealVerdict(null, EngineRowSeal.SealMissing);

        return ValuesOf(row, null) is { } values && EngineRowSeal.IsSealOf(row, values)
            ? new EngineSealVerdict(new VerifiedEngineRow(row, values), null)
            : new EngineSealVerdict(null, EngineRowSeal.SealMismatch);
    }

    /// <summary>
    /// The sealed values <paramref name="row"/> holds, taking one it does not hold from <paramref name="otherwise"/>. Null when a value is of a type the
    /// column does not have.
    /// </summary>
    internal static EventSealValues? ValuesOf(Entity row, EventSealValues? otherwise)
    {
        var readable = true;
        T? Take<T>(string column, T? other, Func<object, (bool Ok, T? Value)> read)
        {
            if (!row.Attributes.TryGetValue(column, out var value))
                return other;
            if (value is null)
                return default;
            var (ok, taken) = read(value);
            readable &= ok;
            return taken;
        }

        string? Text(string column, string? other) => Take(column, other, v => (v is string, v is string { Length: > 0 } text ? text : null));
        Guid? Lookup(string column, Guid? other) => Take(column, other, v => (v is EntityReference, (v as EntityReference)?.Id));

        var values = new EventSealValues
        {
            EventId = row.Id,
            Source = Take(EngineEventColumns.Source, otherwise?.Source, v => (v is OptionSetValue, (v as OptionSetValue)?.Value)),
            IntentKey = Text(EngineEventColumns.IntentKey, otherwise?.IntentKey),
            RuleKey = Text(EngineEventColumns.RuleKey, otherwise?.RuleKey),
            RuleVersion = Text(EngineEventColumns.RuleVersion, otherwise?.RuleVersion),
            ReleaseId = Text(EngineEventColumns.ReleaseId, otherwise?.ReleaseId),
            ContentHash = Text(EngineEventColumns.ContentHash, otherwise?.ContentHash),
            EngineRight = Lookup(EngineEventColumns.EngineRight, otherwise?.EngineRight),
            SourceAction = Lookup(EngineEventColumns.SourceAction, otherwise?.SourceAction),
            MemberKey = Text(EngineEventColumns.MemberKey, otherwise?.MemberKey),
            BlockId = Text(EngineEventColumns.BlockId, otherwise?.BlockId),
            ClosureGroup = Text(EngineEventColumns.ClosureGroup, otherwise?.ClosureGroup),
            TypeCode = Text(EngineEventRegardingLock.TypeCodeColumn, otherwise?.TypeCode),
            BaseDate = Take<DateOnly?>(EngineEventColumns.BaseDate, otherwise?.BaseDate, v => (v is DateTime, v is DateTime day ? DateOnly.FromDateTime(day) : null)),
            RegardingRight = Lookup(EngineEventRegardingLock.RightColumn, otherwise?.RegardingRight),
            OfficeTimeZone = Text(EngineEventColumns.OfficeTimeZone, otherwise?.OfficeTimeZone),
        };
        return readable ? values : null;
    }
}
