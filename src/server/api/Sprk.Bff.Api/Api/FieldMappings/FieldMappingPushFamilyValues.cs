using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Spaarke.Dataverse;
using Spaarke.Dataverse.FieldMapping;
using Sprk.Bff.Api.Api.FieldMappings.Dtos;
using Sprk.Bff.Api.Models.FieldMapping;
using Sprk.Bff.Api.Services.Communication;
using Sprk.Bff.Api.Services.Dataverse;
using Sprk.Bff.Api.Services.Ip;

namespace Sprk.Bff.Api.Api.FieldMappings;

/// <summary>
/// spaarke-ip-module-r1 (FR-13, FR-20; DEF-31): how a push treats the fields of a right. A field that still holds what the family gave last is
/// written; one that was changed on the right is a Confirm item. The decision is <see cref="IpFamilyValues.Decide"/>; this class is the push's
/// side of it, for the preview and the apply alike (<see cref="DecideAll"/>).
/// </summary>
/// <remarks>
/// <para><b>Never silent.</b> A field that may have been changed on the right is kept unless the person confirmed it: the confirmation names the
/// record, the column and the <see cref="PushConfirmItem.Token"/> of the item they were shown, so a value that changed since the preview is
/// asked about again (a stale-confirm guard, not an authorization: see <see cref="TokenFor"/>).</para>
/// <para><b>Nothing the person can't read is told.</b> A field they can't see is always a Confirm item with one fixed text
/// (<see cref="HiddenOldValue"/>), whether it is the family's value, another one or empty. A field-secured column of the family's that
/// their own read returned nothing for is always a Confirm item too, with <see cref="HiddenValue"/>: the answer is the same whether the family
/// holds a value or not, before and after the confirmation (<see cref="ApplyRule"/>, <see cref="Nothing"/>). A person who may read the column
/// and finds it empty gets the same item. Accepted limit: after a confirmed push, a person who may see the right's own field sees what it
/// holds, and the right's modified date and audit say whether it was written.</para>
/// <para><b>A confirmed one that cannot be written</b> gets the answer of a family that holds nothing (<see cref="UnseenWrite"/>): the right is
/// done once more without it, on the same decision. Every push that confirmed one says so once (<see cref="UnseenWarning"/>). Its failure is
/// logged by ids, column, rule and code only (<see cref="FaultOf"/>).</para>
/// <para><b>Who reads and writes (ADR-002).</b> The person's own query decides which rights are looked at and which old values may be shown. The
/// values compared, and the record of what the family gave, are read AS THE APPLICATION (<see cref="IpFamilyValueWriter"/>), for those rights
/// only: a value the person can't see is never taken for an empty one. The values are written by the push's own write as the person. Around
/// it, when the source is the family, the application marks the columns before (<see cref="MarkAsync"/>, only for a right the person may write)
/// and records the values after (<see cref="RecordAsync"/>).</para>
/// <para><b>Additive.</b> Only a table with a value record (<see cref="IpFamilyValues.Tracks"/>, the right) is touched. Ids and column names only
/// are logged, never a value (ADR-015).</para>
/// </remarks>
internal static class FieldMappingPushFamilyValues
{
    /// <summary>The fixed text of a child that could not be checked. Names no record and no value.</summary>
    internal const string UnreadableMessage = "Not written: the record could not be checked for fields edited on it, so it was left unchanged.";

    /// <summary>The fixed text of a child that kept changing while it was decided on. Names no record and no value.</summary>
    internal const string ChangedMeanwhileMessage = "Not written: the record changed while it was updated; try again.";

    /// <summary>The fixed text on a result for a field kept because it may have been changed on the record.</summary>
    internal const string KeptMessage = "Kept: this field may have been edited on this record; confirm to overwrite it with the family's value.";

    /// <summary>Shown for what a field holds when the person can't see the field: the same whatever it holds, also nothing.</summary>
    internal const string HiddenOldValue = "Empty, or a value you can't see";

    /// <summary>Shown for a family's column that the person can't see: the same whatever it holds, also nothing.</summary>
    internal const string HiddenValue = "Nothing, or a value you can't see";

    /// <summary>The one warning of a push that confirmed a field whose new value the person can't see, whatever became of it. Names no column.</summary>
    internal const string UnseenWarning = "A field whose new value you can't see may not have changed.";

    /// <summary>
    /// Stands in a payload for a hidden column the family has no value for that could be written, so the column is decided, asked about and
    /// confirmed like one with a value. It never reaches a write: <see cref="RemoveNothing"/>.
    /// </summary>
    private static readonly object Nothing = new();

    internal static bool IsNothing(object? wire) => ReferenceEquals(wire, Nothing);

    /// <summary>What stands for a side the person can't see in the token. No canonical form of a value reads like it.</summary>
    private const string HiddenInToken = "?";

    private const string BindSuffix = "@odata.bind";

    /// <summary>The column a payload key writes: a bind key without its suffix, lower case. Every lookup of a right names one table, so its bind key is
    /// its column. A lookup that can name several has a key per table: then a right's payload is to be keyed by the rule's target column.</summary>
    internal static string ColumnOfKey(string key) =>
        (key.EndsWith(BindSuffix, StringComparison.Ordinal) ? key[..^BindSuffix.Length] : key).ToLowerInvariant();

    internal static bool IsBind(string key) => key.EndsWith(BindSuffix, StringComparison.Ordinal);

    // ── What the rules write to a right, for the preview and the apply ────────────────────────────────────────────────

    /// <summary>What one rule gives: its field result and, unless <paramref name="Key"/> is <c>null</c>, the payload entry.</summary>
    /// <param name="Hidden">The person can't see the family's side of the entry.</param>
    internal sealed record RuleOutcome(FieldMappingResultDto Result, string? Key, object? Wire, bool Hidden);

    /// <summary>
    /// Applies one rule. A rule that reads a column of <paramref name="hiddenSourceFields"/> has one result and one entry whatever the family
    /// holds: with nothing to write (no value, or one that does not fit the target) the entry is <see cref="Nothing"/>, and a value that does
    /// not fit is logged by the rule's id only. A rule that is refused as it is defined is refused as such, whatever its column holds.
    /// </summary>
    internal static RuleOutcome ApplyRule(
        FieldMappingRuleDto rule,
        Dictionary<string, object?> sourceValues,
        IReadOnlySet<string>? hiddenSourceFields,
        IReadOnlyDictionary<FieldMappingRuleDto, LookupBindPlan>? lookupBinds,
        Microsoft.Extensions.Logging.ILogger? logger)
    {
        var written = new Dictionary<string, object?>(StringComparer.Ordinal);
        if (hiddenSourceFields?.Contains(rule.SourceField) != true)
        {
            var result = FieldMappingEndpoints.ApplyMappingRule(rule, sourceValues, written, lookupBinds, logger);
            return result.Status == FieldMappingStatus.Mapped && written.Count == 1
                ? new RuleOutcome(result, written.Keys.Single(), written.Values.Single(), Hidden: false)
                : new RuleOutcome(result, null, null, Hidden: false);
        }

        if (!FieldMappingPushValues.IsCopy(rule)
            || string.IsNullOrWhiteSpace(rule.TargetField)
            || CreateTimeFieldMapping.RegardingPairAndResolverColumns.Contains(rule.TargetField.Trim()))
        {
            // Asked with a stand-in, so the refusal is the rule's own and not the value's.
            return new RuleOutcome(
                FieldMappingEndpoints.ApplyMappingRule(rule, new Dictionary<string, object?> { [rule.SourceField] = "x" }, written, null, logger),
                null, null, Hidden: false);
        }

        // Without the logger: what it would log can hold the value.
        var applied = FieldMappingEndpoints.ApplyMappingRule(rule, sourceValues, written, lookupBinds);
        var key = lookupBinds?.ContainsKey(rule) == true ? rule.TargetField + BindSuffix : rule.TargetField;
        object? wire = Nothing;
        if (applied.Status == FieldMappingStatus.Mapped && written.Count == 1 && ColumnOfKey(written.Keys.Single()) == ColumnOfKey(key))
            (key, wire) = written.Single();
        else if (sourceValues.GetValueOrDefault(rule.SourceField) is not null)
            logger?.LogWarning("Field-mapping push: rule {RuleId} could not copy what its source holds; nothing is written for it", rule.Id);

        return new RuleOutcome(
            new FieldMappingResultDto { SourceField = rule.SourceField, TargetField = rule.TargetField, Status = FieldMappingStatus.Mapped },
            key, wire, Hidden: true);
    }

    /// <summary>
    /// Puts one rule's entry into a right's payload. A column has one entry, at the place of the first rule that wrote it; the last rule decides
    /// its value and whether the person can see it. <see cref="Nothing"/> leaves an earlier rule's value there: that is what is written when the
    /// family has nothing.
    /// </summary>
    internal static void Put(Dictionary<string, object?> payload, ISet<string> hiddenKeys, string key, object? wire, bool hidden)
    {
        var column = ColumnOfKey(key);
        var held = payload.Keys.FirstOrDefault(k => ColumnOfKey(k) == column);
        if (held is not null && ReferenceEquals(wire, Nothing))
        {
            key = held;
        }
        else if (held is null || held == key)
        {
            payload[key] = wire;
        }
        else
        {
            var entries = payload.ToList();
            payload.Clear();
            foreach (var (name, value) in entries)
                payload.Add(name == held ? key : name, name == held ? wire : value);
            hiddenKeys.Remove(held);
        }

        if (hidden)
            hiddenKeys.Add(key);
        else
            hiddenKeys.Remove(key);
    }

    /// <summary>The payload the source rule is asked with before the person has confirmed: no hidden value is in it, only that its column would be written.</summary>
    internal static IReadOnlyDictionary<string, object?> ForTheSourceRule(IReadOnlyDictionary<string, object?> payload, IReadOnlySet<string> hiddenKeys) =>
        hiddenKeys.Count == 0
            ? payload
            : payload.ToDictionary(e => e.Key, e => hiddenKeys.Contains(e.Key) ? Nothing : e.Value, StringComparer.Ordinal);

    /// <summary>Takes every <see cref="Nothing"/> out of a payload that is about to be written.</summary>
    internal static void RemoveNothing(Dictionary<string, object?> payload)
    {
        foreach (var key in payload.Where(e => ReferenceEquals(e.Value, Nothing)).Select(e => e.Key).ToList())
            payload.Remove(key);
    }

    /// <summary>
    /// The confirmation token of one value: it binds the push's source record, the right, the column, the value the field holds now and the
    /// value the push would write, both in their canonical form. A side the person can't see is a fixed marker, so the token is the same
    /// whatever that side holds. Opaque to the client.
    /// </summary>
    /// <remarks>
    /// <b>What the token is, and is not (uac-r2 review of task 035).</b> It is an UNKEYED hash (SHA-256, no secret); it is not a signature
    /// and not a credential. It grants nothing: a confirmed overwrite is written as the CALLER (the push's own write), so Dataverse still
    /// checks the caller's Write on the record and the column, and the person could write the value without a token. Its one job is to be
    /// a STALE-CONFIRM guard: a confirmation counts only for the source record it was given for, and only while each value the person was
    /// shown is still there: a shown value that changed since the preview is asked about again. A side they can't see is confirmed as such,
    /// whatever it holds by then. Do not rely on it for authorization, and do not add a secret or a row version to it: nothing here is a
    /// trust boundary.
    /// </remarks>
    private static string TokenFor(string source, Guid recordId, string column, string? held, string? next)
    {
        var text = $"{source}\n{recordId:D}\n{column}\n{held}\n{next}";
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text)))[..24];
    }

    // ── The decision, for the preview and the apply ───────────────────────────────────────────────────────────────────

    /// <summary>What a push does with one field of one right.</summary>
    internal enum Step
    {
        /// <summary>It holds the family's value already, and the person can see both: not listed and not written.</summary>
        Same,

        /// <summary>It is written.</summary>
        Write,

        /// <summary>It is a Confirm item: written only when the person confirmed it.</summary>
        Ask,
    }

    /// <summary>What one payload entry is to one right.</summary>
    /// <param name="Old">What the field holds now, as text the person may see: <c>null</c> when empty, <see cref="HiddenOldValue"/> when they
    /// can't see the field.</param>
    /// <param name="NewIsHidden">The person can't see the family's value: <see cref="HiddenValue"/> is shown for it.</param>
    internal sealed record Decided(
        string Key, string Column, object? Wire, Step Step, string? Old, bool NewIsHidden, string Token, bool Recorded);

    /// <summary>
    /// Decides every entry of <paramref name="payload"/> for one right: the ONE place the preview and the apply ask
    /// <see cref="IpFamilyValues.Decide"/>.
    /// <list type="bullet">
    /// <item>A field the person can't see is always asked about. They can see one when their own read returned the value it holds, or when it is
    /// empty and the metadata says that it is not field-secured (<paramref name="notSecured"/>).</item>
    /// <item>A family's side they can't see (<paramref name="hiddenKeys"/>) is always asked about too, and never looked at.</item>
    /// </list>
    /// </summary>
    /// <param name="callerRow">The right as the person's own query returned it: only for what may be shown.</param>
    /// <param name="right">The right as the application read it: what is compared.</param>
    /// <param name="source">The push's source record (<see cref="FieldMappingPushSourceGate.SourceRecord"/>).</param>
    internal static IReadOnlyList<Decided> DecideAll(
        Guid rightId,
        Dictionary<string, JsonElement> callerRow,
        IpFamilyValueWriter.Right right,
        IReadOnlyDictionary<string, object?> payload,
        IReadOnlySet<string> hiddenKeys,
        IReadOnlySet<string> notSecured,
        string source)
    {
        var decided = new List<Decided>(payload.Count);
        foreach (var (key, wire) in payload)
        {
            var column = ColumnOfKey(key);
            var stored = right.Values.GetValueOrDefault(column);
            var held = IpFamilyValues.Canonical(stored);
            var kind = IpFamilyValues.KindOf(stored) ?? IpFamilyValues.Kind.Text;

            var property = IsBind(key) ? FieldMappingPushLookups.LookupValueProperty(column) : column;
            var returned = callerRow.TryGetValue(property, out var value) ? IpFamilyValues.Canonical(value, kind) : IpFamilyValues.Empty;
            var seen = held is not null && returned == held && (held != IpFamilyValues.Empty || notSecured.Contains(column));
            var old = !seen ? HiddenOldValue
                : held == IpFamilyValues.Empty ? null
                : IsBind(key) ? FieldMappingPushFamily.CurrentLookup(callerRow, column, null).From
                : FieldMappingPushFamily.Current(callerRow, column, null).From;

            var newIsHidden = hiddenKeys.Contains(key);
            var next = newIsHidden ? null : IpFamilyValues.Canonical(wire, kind);
            var state = IpFamilyValues.Decide(rightId, column, right.Entries, held, next);
            var step = !seen || newIsHidden ? Step.Ask
                : state == IpFamilyValues.State.AlreadyTheSame ? Step.Same
                : IpFamilyValues.FollowsTheFamily(state) ? Step.Write
                : Step.Ask;

            // The new value of a field the person can't see is told without the kind of what the field holds.
            var nextInToken = newIsHidden ? HiddenInToken : seen ? next : FieldMappingPushFamily.TextOf(wire);
            decided.Add(new Decided(
                key, column, wire, step, old, newIsHidden, TokenFor(source, rightId, column, seen ? held : HiddenInToken, nextInToken),
                Recorded: held is not null && right.Entries.TryGetValue(column, out var entry)
                                           && entry == IpFamilyValues.Fingerprint(rightId, column, held)));
        }

        return decided;
    }

    // ── The apply ─────────────────────────────────────────────────────────────────────────────────────────────────────

    /// <summary>What the apply does with one right.</summary>
    /// <param name="Failure">Not <c>null</c>: the right could not be checked and is not written (fail closed); the fixed text.</param>
    /// <param name="KeptKeys">Payload keys not to write: fields that may have been changed on the right and were not confirmed.</param>
    /// <param name="SameKeys">Payload keys not to write: fields that hold the family's value already.</param>
    /// <param name="Confirm">The Confirm items for what was kept.</param>
    /// <param name="Give">What to record once the values are written (<see cref="RecordAsync"/>); empty when nothing is to be.</param>
    /// <param name="Right">The right this was decided on, as the application read it; <c>null</c> on a failure.</param>
    internal sealed record Gate(
        string? Failure,
        IReadOnlyList<string> KeptKeys,
        IReadOnlyList<string> SameKeys,
        IReadOnlyList<PushConfirmItem> Confirm,
        IReadOnlyList<IpFamilyValues.Candidate> Give,
        IpFamilyValueWriter.Right? Right)
    {
        internal static Gate Failed { get; } = new(UnreadableMessage, [], [], [], [], null);
    }

    /// <summary>
    /// One right that is written with at least one field the person confirmed without seeing its new value, whether the family holds one or not.
    /// Whatever keeps the right from being written with it, the answer must be that of a family that holds nothing: the right is done once more
    /// without such a field, on the same decision (<see cref="Payload"/>, <see cref="Gate"/>). With nothing else to write there is then no write
    /// and it counts as updated. Otherwise the second try's answer is the answer. A mark set by the first try stays: the field left out is not
    /// recorded, so the next push asks about it.
    /// </summary>
    internal sealed class UnseenWrite
    {
        private readonly IReadOnlySet<string> _keys;

        /// <param name="keys">The confirmed payload keys the person can't see the new value of.</param>
        /// <param name="payload">What is written to the right in the first try.</param>
        /// <param name="updated">The push's counts and the number of its errors, before this right.</param>
        internal UnseenWrite(
            IReadOnlySet<string> keys, IReadOnlyDictionary<string, object?> payload, Gate gate, Dictionary<string, object?> alreadyTheSame,
            List<FieldMappingResultDto> results, List<(FieldMappingRuleDto Rule, string Key)> rules, int updated, int failed, int errors)
        {
            _keys = keys;
            Columns = [.. keys.Select(ColumnOfKey)];
            Payload = payload.Where(e => !keys.Contains(e.Key)).ToDictionary(e => e.Key, e => e.Value, StringComparer.Ordinal);
            Gate = gate with { Give = [.. gate.Give.Where(g => !Columns.Contains(g.Column))] };
            (AlreadyTheSame, Results, Rules) = (alreadyTheSame, results, rules);
            (Updated, Failed, Errors) = (updated, failed, errors);
        }

        internal IReadOnlyList<string> Columns { get; }

        /// <summary>The second try's payload and decision: without the fields the person can't see the new value of.</summary>
        internal Dictionary<string, object?> Payload { get; }

        internal Gate Gate { get; }

        internal Dictionary<string, object?> AlreadyTheSame { get; }

        internal List<FieldMappingResultDto> Results { get; }

        internal List<(FieldMappingRuleDto Rule, string Key)> Rules { get; }

        internal int Updated { get; }

        internal int Failed { get; }

        internal int Errors { get; }

        /// <summary>There is nothing else to write to the right.</summary>
        internal bool OnlyUnseen => Payload.Count == 0;

        /// <summary>One of them is a lookup, so a record that is not found may be the one it names.</summary>
        internal bool NamesARecord => _keys.Any(IsBind);

        internal IEnumerable<Guid> RuleIds =>
            Rules.Where(r => Columns.Contains(ColumnOfKey(r.Rule.TargetField), StringComparer.Ordinal)).Select(r => r.Rule.Id);

        /// <summary>The application marked the right's columns already.</summary>
        internal bool IsMarked { get; set; }

        internal bool IsSecondTry { get; set; }

        /// <summary>The first try's answer has nothing to do with these fields, so it is the answer.</summary>
        internal bool IsFinal { get; set; }

        /// <summary>Why the first try failed, for the log: a code or an exception's type, never its text.</summary>
        internal string Fault { get; set; } = "refused";
    }

    /// <summary>What the log says of the failure of a write with a field confirmed unseen: Dataverse's error code, else the exception's type.</summary>
    internal static string FaultOf(Exception failure)
    {
        for (var current = failure; current is not null; current = current.InnerException)
        {
            if (current is System.ServiceModel.FaultException<Microsoft.Xrm.Sdk.OrganizationServiceFault> { Detail: { } detail })
                return $"0x{detail.ErrorCode:X8}";
        }

        return DataverseWebApiClient.ErrorCodeOf(failure) ?? failure.GetType().Name;
    }

    /// <summary>The columns of a right could not be marked, so its values were not written.</summary>
    /// <param name="rowChanged">The right changed since it was decided on: it may be read and decided again.</param>
    internal sealed class NotMarkedException(bool rowChanged, Exception inner) : Exception("The right was not marked, so it is not written.", inner)
    {
        internal bool RowChanged { get; } = rowChanged;
    }

    /// <summary>
    /// Decides one right's payload: the person's own query first, then, for the row it returned, the values and the record as the
    /// application. With no reader, an unreadable right or a failed read the answer is <see cref="Gate.Failed"/>: the right is not written
    /// (a push never overwrites what it could not check).
    /// </summary>
    /// <param name="hiddenKeys">Payload keys whose value the person's own read of the source did not return.</param>
    /// <param name="notSecured">The target's columns that are not field-secured, from its metadata; a fault leaves the right unwritten.</param>
    internal static async Task<Gate> GateAsync(
        IImpersonatedCommunicationQuery? query,
        IGenericEntityService? entities,
        string targetEntity,
        Guid childId,
        IReadOnlyDictionary<string, object?> payload,
        IReadOnlyCollection<PushConfirmedOverwrite>? confirmed,
        Guid callerSystemUserId,
        IReadOnlySet<string> hiddenKeys,
        Func<CancellationToken, Task<IReadOnlySet<string>>> notSecured,
        string source,
        CancellationToken ct,
        Microsoft.Extensions.Logging.ILogger? logger = null)
    {
        if (query is null || entities is null)
            return Gate.Failed;

        Dictionary<string, JsonElement>? row;
        IpFamilyValueWriter.Right? right;
        IReadOnlySet<string> open;
        try
        {
            var idColumn = $"{targetEntity}id";
            var set = await entities.GetEntitySetNameAsync(targetEntity, ct).ConfigureAwait(false);
            var columns = new List<string> { idColumn };
            if (RecordFamilyReader.NameColumnOf(targetEntity) is { } nameColumn)
                columns.Add(nameColumn);
            columns.AddRange(payload.Keys.Select(k =>
                IsBind(k) ? FieldMappingPushLookups.LookupValueProperty(ColumnOfKey(k)) : ColumnOfKey(k)));

            var rows = await query.QueryAsync(
                set,
                $"$select={string.Join(',', columns.Distinct(StringComparer.OrdinalIgnoreCase))}&$filter={idColumn} eq {childId:D}&$top=1",
                callerSystemUserId, ct).ConfigureAwait(false);
            row = rows.FirstOrDefault(r => r.TryGetValue(idColumn, out var id)
                                           && id.ValueKind == JsonValueKind.String && Guid.TryParse(id.GetString(), out var rowId) && rowId == childId);
            if (row is null)
                return Gate.Failed;

            var rights = await IpFamilyValueWriter.ReadAsync(entities, [childId], payload.Keys.Select(ColumnOfKey), ct).ConfigureAwait(false);
            if (!rights.TryGetValue(childId, out right))
                return Gate.Failed;

            open = await notSecured(ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            logger?.LogWarning(ex, "Field-mapping push: {Table} {RecordId} could not be checked for fields edited on it", targetEntity, childId);
            return Gate.Failed;
        }

        var name = RecordFamilyReader.NameColumnOf(targetEntity) is { } nc
                   && row.TryGetValue(nc, out var n) && n.ValueKind == JsonValueKind.String
            ? n.GetString()
            : null;
        var kept = new List<string>();
        var same = new List<string>();
        var confirm = new List<PushConfirmItem>();
        var give = new List<IpFamilyValues.Candidate>();
        foreach (var item in DecideAll(childId, row, right, payload, hiddenKeys, open, source))
        {
            if (item.Step == Step.Same)
            {
                same.Add(item.Key);
                if (!item.Recorded)
                    give.Add(new IpFamilyValues.Candidate(item.Column, item.Wire));
                continue;
            }

            // Only a confirmation that echoes the token of what is there NOW counts: a shown value that changed is asked about again.
            if (item.Step == Step.Ask && confirmed?.Any(c => c.RecordId == childId
                    && string.Equals(c.Column.Trim(), item.Column, StringComparison.OrdinalIgnoreCase)
                    && string.Equals(c.Token, item.Token, StringComparison.Ordinal)) != true)
            {
                kept.Add(item.Key);
                confirm.Add(new PushConfirmItem
                {
                    RecordId = childId,
                    Name = name,
                    Column = item.Column,
                    Old = item.Old,
                    New = item.NewIsHidden ? HiddenValue
                        : IsBind(item.Key) ? FieldMappingPushFamily.LookupIdOf(item.Wire as string)?.ToString("D") : FieldMappingPushFamily.TextOf(item.Wire),
                    Token = item.Token,
                });
                continue;
            }

            if (!ReferenceEquals(item.Wire, Nothing))
                give.Add(new IpFamilyValues.Candidate(item.Column, item.Wire));
        }

        return new Gate(null, kept, same, confirm, give, right);
    }

    /// <summary>
    /// The application's step right before the person's write: every column that write holds is marked as changed
    /// (<see cref="IpFamilyValueWriter.MarkAsync"/>) on the version <paramref name="gate"/> was decided on. Only for a push whose source is the
    /// family. When it cannot be done the person's write must not run: <see cref="NotMarkedException"/>.
    /// </summary>
    internal static async Task MarkAsync(
        IGenericEntityService? entities, FieldMappingPushSourceGate source, Guid childId, Gate gate, IEnumerable<string> keys, CancellationToken ct)
    {
        if (!source.IsFrom(IpFamilyInvariant.FamilyTable))
            return;

        var given = gate.Give.Select(g => g.Column).ToHashSet(StringComparer.Ordinal);
        var columns = keys.Select(ColumnOfKey).Where(given.Contains).Distinct(StringComparer.Ordinal).ToList();
        if (columns.Count == 0)
            return;

        try
        {
            await IpFamilyValueWriter.MarkAsync(entities!, childId, gate.Right!, columns, ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            throw new NotMarkedException(ex is System.Data.DBConcurrencyException, ex);
        }
    }

    /// <summary>
    /// Records what the push gave one right (<see cref="Gate.Give"/>), as the application, once the values are written. Only for a push whose
    /// source is the family: a value from any other source counts as a change made on the right. Never throws and never fails the child.
    /// </summary>
    internal static Task RecordAsync(
        IGenericEntityService? entities, FieldMappingPushSourceGate source, Guid childId, Gate gate, Microsoft.Extensions.Logging.ILogger logger) =>
        entities is null || gate.Right is null || !source.IsFrom(IpFamilyInvariant.FamilyTable)
            ? Task.CompletedTask
            : IpFamilyValueWriter.RecordAsync(entities, childId, gate.Give, gate.Right.Entries, "push", logger);

    /// <summary>
    /// <see cref="RecordAsync"/> for a right whose fields all hold the family's values already. No write of the person's says that they may write
    /// this right, so that is asked first (<paramref name="mayWrite"/>, as the person), with the source rule. An answer that cannot be had
    /// records nothing, and never fails the child: nothing was to be written.
    /// </summary>
    internal static async Task RecordUnwrittenAsync(
        IGenericEntityService? entities,
        FieldMappingPushSourceGate source,
        Func<Guid, CancellationToken, Task<bool>> mayWrite,
        string targetEntity,
        Guid childId,
        Gate gate,
        IReadOnlyDictionary<string, object?> alreadyTheSame,
        Microsoft.Extensions.Logging.ILogger logger,
        CancellationToken ct)
    {
        if (!source.IsFrom(IpFamilyInvariant.FamilyTable)
            || await source.RefusalForChildAsync(targetEntity, childId, alreadyTheSame, ct).ConfigureAwait(false) is not null
            || !await mayWrite(childId, ct).ConfigureAwait(false))
        {
            return;
        }

        await RecordAsync(entities, source, childId, gate, logger).ConfigureAwait(false);
    }
}
