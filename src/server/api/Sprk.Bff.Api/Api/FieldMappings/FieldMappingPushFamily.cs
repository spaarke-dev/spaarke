using System.Globalization;
using System.Text.Json;
using Spaarke.Core.Auth;
using Spaarke.Dataverse;
using Spaarke.Dataverse.FieldMapping;
using Sprk.Bff.Api.Api.FieldMappings.Dtos;
using Sprk.Bff.Api.Infrastructure.ExternalAccess;
using Sprk.Bff.Api.Models.FieldMapping;
using Sprk.Bff.Api.Services.Communication;
using Sprk.Bff.Api.Services.Dataverse;
using Sprk.Bff.Api.Services.Dataverse.FieldMapping;
using Sprk.Bff.Api.Services.Ip;
using FamilyKind = Sprk.Bff.Api.Services.Dataverse.RecordFamilyEdges.FamilyKind;

namespace Sprk.Bff.Api.Api.FieldMappings;

/// <summary>
/// field-mapping-server-write-path-r1 task 040 (FR-34): how a push finds its children through the family, and the preview of
/// what it would write.
/// </summary>
/// <remarks>
/// <para><b>Children.</b> A push that previews, or that names the children it confirmed, finds them through
/// <see cref="RecordFamilyReader.ReadChildrenAsync"/>: a Filing edge from the source to the target (a typed lookup, or the
/// regarding pair of a project under a matter), read AS THE CALLER, a child listed only when the source is its PRIMARY parent,
/// and a detail table never. The server re-derives the children itself and intersects them with the confirmed ids; an id the
/// caller's own walk did not derive is refused per id and never written.</para>
/// <para>A confirmed id the walk did not derive is never previewed: the preview returns it in <c>refusedChildIds</c>, so the
/// person is told it will not be updated (the apply refuses it per id with <see cref="ChildNotInPushMessage"/>).</para>
/// <para><b>Preview.</b> Nothing is written. Each child the caller may write, and each column a rule would change, is listed
/// with what it holds now and would hold, and the Assigned-To policies the change meets. A child the caller cannot write is
/// counted, not listed. Values are read AS THE CALLER, so a field-secured value reads as empty; on an IP right it is said that the caller
/// can't see it (<see cref="FieldMappingPushFamilyValues"/>).</para>
/// <para>Static helpers beside the endpoint they serve, like <see cref="FieldMappingPushLookups"/> (ADR-010).</para>
/// </remarks>
internal static class FieldMappingPushFamily
{
    /// <summary>The fixed text of a confirmed id the caller's own walk did not derive. Names no table and no id.</summary>
    internal const string ChildNotInPushMessage = "This record is not one of the records this push updates; it was left unchanged.";

    /// <summary>The most children one request asks Dataverse about at a time (keeps the OData URL short).</summary>
    private const int IdsPerQuery = 50;

    /// <summary>
    /// The confirmed children: what the caller's own walk derived, intersected with <paramref name="confirmed"/>. An id the walk
    /// did not derive is returned in <c>Refused</c> (duplicates collapse).
    /// </summary>
    internal static (IReadOnlyList<RecordFamilyMember> Children, IReadOnlyList<Guid> Refused) Confirm(
        IReadOnlyList<RecordFamilyMember> derived, IReadOnlyCollection<Guid>? confirmed)
    {
        if (confirmed is null)
            return (derived, Array.Empty<Guid>());

        var wanted = confirmed.Distinct().ToList();
        var byId = derived.GroupBy(c => c.Id).ToDictionary(g => g.Key, g => g.First());
        return (wanted.Where(byId.ContainsKey).Select(id => byId[id]).ToList(), wanted.Where(id => !byId.ContainsKey(id)).ToList());
    }

    /// <summary>What a preview needs besides the services.</summary>
    /// <param name="HiddenSourceFields">For a right as target: source fields the caller can't see. A rule that reads one is always a Confirm item
    /// with a fixed text, whatever the field holds, also nothing.</param>
    internal sealed record PreviewInput(
        string TargetEntity,
        IReadOnlyList<RecordFamilyMember> Children,
        bool Truncated,
        FieldMappingRuleDto[] Rules,
        Dictionary<string, object?> SourceValues,
        IReadOnlyDictionary<FieldMappingRuleDto, LookupBindPlan> LookupBinds,
        int SkippedRuleCount,
        Func<string, string, bool> IsAssignedToColumn,
        FieldMappingPushSourceGate SourceGate,
        IReadOnlyList<Guid>? RefusedChildIds = null,
        IReadOnlySet<string>? HiddenSourceFields = null,
        IReadOnlySet<string>? UnseenSourceFields = null);

    /// <summary>
    /// Follows an earlier rule's value in a preview when a later rule on the column reads a source field the person may not be able to
    /// see (#4671). The same whatever that field holds.
    /// </summary>
    internal const string UnseenSuffix = ", or a value you can't see";

    /// <summary>
    /// #4671: the source fields the person may not be able to see: their own read returned nothing for the field, and its column counts
    /// as field-secured. Decided on their own read alone. An access-model column is not one: the push writes the person's own value of it.
    /// </summary>
    internal static IReadOnlySet<string> UnseenSourceFields(
        IReadOnlyDictionary<string, object?> callerValues, IReadOnlySet<string> securedColumns) =>
        callerValues
            .Where(v => v.Value is null && securedColumns.Contains(v.Key) && !AccessModelSourceColumns.Contains(v.Key))
            .Select(v => v.Key)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// The caller's values with a stand-in for each of <paramref name="unseenFields"/>, for planning a preview's lookup writes: a lookup
    /// gets an empty id of the one table its metadata names. The plan then says whether such a rule could be bound at all. It is never
    /// listed and never written.
    /// </summary>
    internal static Dictionary<string, object?> WithStandIns(
        Dictionary<string, object?> callerValues,
        IReadOnlySet<string> unseenFields,
        IReadOnlyDictionary<string, string> attributes,
        IReadOnlyDictionary<string, string> referents)
    {
        var values = new Dictionary<string, object?>(callerValues, callerValues.Comparer);
        foreach (var field in unseenFields)
        {
            values[field] = attributes.TryGetValue(field, out var type) && FieldMappingPushLookups.IsLookupType(type)
                ? new SourceLookupValue(Guid.Empty, referents.TryGetValue(field, out var table) ? table : null, null)
                : string.Empty;
        }

        return values;
    }

    /// <summary>One value a rule would write: the same for every child, so computed once.</summary>
    /// <param name="Hidden">On a right: the caller can't see the source field.</param>
    /// <param name="Unseen">On every other table: a later rule on the column reads a field the person may not see.</param>
    private sealed record PlannedChange(
        FieldMappingRuleDto Rule, string Key, object? Wire, string To, Guid? LookupId, bool IsAssignedTo, bool Hidden = false, bool Unseen = false);

    /// <summary>
    /// The preview: per child the caller may write, the columns that would change. Writes nothing. A fault propagates (the
    /// route's 500). The children, their rights and their current values are read AS THE CALLER. The source gate
    /// (<see cref="FieldMappingPushSourceGate"/>, task 022 fix round 4) reads APP-ONLY, as on the apply: the source's gate
    /// columns (its owner, and the secure flag on a root) once, and, for a secure source only, each asked child's owner and
    /// the filing columns the payload writes. Nothing it reads is returned; a child it refuses comes back with its code only.
    /// </summary>
    internal static async Task<PushFieldMappingsResponse> PreviewAsync(
        PreviewInput input,
        string? callerToken,
        Guid callerSystemUserId,
        CallerRecordAccessProbe probe,
        IImpersonatedCommunicationQuery impersonatedQuery,
        IGenericEntityService entityService,
        EffectiveFlagsReader? effectiveFlags,
        CancellationToken ct,
        Microsoft.Extensions.Logging.ILogger? logger = null)
    {
        var planned = Plan(input, logger);

        // What the apply would write to a child (the same rules, in the same order: a later rule's key wins), so the source
        // rule is asked of the preview with the payload the apply asks it with. On a table that is not a right, a column whose value depends
        // on a field the person may not see is left out (#4671), so the answer does not depend on that field.
        var hiddenKeys = new HashSet<string>(StringComparer.Ordinal);
        var tracksFamily = IpFamilyValues.Tracks(input.TargetEntity);
        Dictionary<string, object?> PayloadOf(IEnumerable<PlannedChange> entries)
        {
            var payload = new Dictionary<string, object?>(StringComparer.Ordinal);
            foreach (var change in entries.Where(c => !c.Unseen))
            {
                if (tracksFamily)
                    FieldMappingPushFamilyValues.Put(payload, hiddenKeys, change.Key, change.Wire, change.Hidden);
                else
                    payload[change.Key] = change.Wire;
            }

            return payload;
        }

        var pushPayload = PayloadOf(planned);

        var changes = new List<PushPreviewChange>();
        var confirmItems = new List<PushConfirmItem>();
        var notWritten = new List<PushFieldMappingsError>();
        var skippedNoWrite = 0;

        // Task 080: the values the apply would skip on an email-document child (EmailDocumentMappingTargets), each with its child.
        var emailDocumentSkips = new List<FieldMappingResultDto>();

        if (input.Children.Count > 0)
        {
            var childSet = await entityService.GetEntitySetNameAsync(input.TargetEntity, ct);

            // Only a child the caller may write is listed; the rest are counted. The rights are the caller's own, asked in one
            // batch; an answer that cannot be had reads as no Write (fail closed), and so does every one when their number is not that of
            // the children: which answer is whose is not known then.
            var rights = await probe.GetCallerRightsForRecordsAsync(
                callerToken, input.Children.Select(c => (childSet, c.Id)).ToList(), ct);
            var answered = rights.Count == input.Children.Count;
            var writable = input.Children.Where((_, i) => answered && OperationAccessPolicy.HasRequiredRights(rights[i], "write")).ToList();
            skippedNoWrite = input.Children.Count - writable.Count;

            if (writable.Count > 0 && planned.Count > 0)
            {
                var attributeRows = await impersonatedQuery.QueryAsync(
                    FieldMappingPushLookups.AttributeMetadataPath(input.TargetEntity),
                    tracksFamily ? FieldMappingPushLookups.SourceAttributeMetadataQuery : FieldMappingPushLookups.AttributeMetadataQuery,
                    callerSystemUserId,
                    ct);
                var attributes = FieldMappingPushLookups.ReadableAttributes(attributeRows);
                var notSecured = tracksFamily ? FieldMappingPushLookups.ColumnsNotSecured(attributeRows) : new HashSet<string>();
                var rows = await ReadCurrentValuesAsync(
                    impersonatedQuery, childSet, input.TargetEntity, writable, planned, attributes, callerSystemUserId, ct);
                // DEF-31: a right's values and the record of what the family gave, read as the application and only for the rows the caller's own
                // read returned. A fault fails the preview.
                var familyValues = tracksFamily
                    ? await IpFamilyValueWriter.ReadAsync(
                        entityService, rows.Keys, planned.Select(p => FieldMappingPushFamilyValues.ColumnOfKey(p.Key)), ct).ConfigureAwait(false)
                    : new Dictionary<Guid, IpFamilyValueWriter.Right>();
                var flags = planned.Any(p => p.IsAssignedTo)
                    ? await ReadFlagsAsync(effectiveFlags, input.TargetEntity, writable, ct)
                    : new Dictionary<Guid, RootRecordFlags>();

                // Task 080: which children are email documents, read app-only as the apply reads it (the same predicate and read).
                var emailDocuments = await EmailDocumentMappingTargets.EmailDocumentsAmongAsync(
                    entityService, input.TargetEntity, writable.Select(c => c.Id).ToList(),
                    planned.Select(p => (string?)p.Rule.TargetField),
                    // Every id here already passed the caller's own Write check (the rights above, asked as the caller).
                    writableAmong: static (ids, _) => Task.FromResult<IReadOnlyCollection<Guid>>(ids),
                    ct).ConfigureAwait(false);

                foreach (var child in writable)
                {
                    rows.TryGetValue(child.Id, out var row);

                    // DEF-31: a right that is not known is never previewed as if its fields were empty or unchanged. One the caller's read did not
                    // return is not written by the apply either; one the application's read did not return fails the preview.
                    IpFamilyValueWriter.Right? right = null;
                    if (tracksFamily && !familyValues.TryGetValue(child.Id, out right))
                    {
                        if (row is not null)
                            throw new InvalidOperationException("A record could not be checked for fields edited on it.");
                        notWritten.Add(new PushFieldMappingsError { RecordId = child.Id, Error = FieldMappingPushFamilyValues.UnreadableMessage });
                        continue;
                    }

                    var childChanges = new List<PushPreviewChange>();
                    var isEmailDocument = emailDocuments.Contains(child.Id);
                    var childPlanned = planned
                        .Where(p => !EmailDocumentMappingTargets.Refuses(input.TargetEntity, p.Rule.TargetField, isEmailDocument))
                        .ToList();
                    var childSkips = new List<FieldMappingResultDto>();
                    foreach (var refused in planned.Except(childPlanned))
                    {
                        childSkips.Add(new FieldMappingResultDto
                        {
                            SourceField = refused.Rule.SourceField,
                            TargetField = refused.Rule.TargetField,
                            Status = FieldMappingStatus.Skipped,
                            ErrorMessage = EmailDocumentMappingTargets.SkipWarning(refused.Rule.TargetField),
                            RecordId = child.Id,
                        });
                    }

                    // The payload the apply would send THIS child (the same rules, less the ones refused for it).
                    var childPayload = childPlanned.Count == planned.Count ? pushPayload : PayloadOf(childPlanned);

                    var childConfirm = new List<PushConfirmItem>();
                    if (right is not null && row is not null)
                    {
                        // Task 035, DEF-31 (FR-13, FR-20): the apply's own decision (DecideAll). A field that holds the family's value already is
                        // neither listed nor in the payload; one that may have been changed on the right is a Confirm item, not a change.
                        var decided = FieldMappingPushFamilyValues.DecideAll(
                            child.Id, row, right, childPayload, hiddenKeys, notSecured, input.SourceGate.SourceRecord);
                        childPayload = decided.Where(d => d.Step != FieldMappingPushFamilyValues.Step.Same)
                            .ToDictionary(d => d.Key, d => d.Wire, StringComparer.Ordinal);
                        foreach (var item in decided.Where(d => childPayload.ContainsKey(d.Key)))
                        {
                            var change = childPlanned.Last(p => FieldMappingPushFamilyValues.ColumnOfKey(p.Key) == item.Column);
                            if (item.Step == FieldMappingPushFamilyValues.Step.Write)
                            {
                                childChanges.Add(Change(child, change, item.Old));
                                continue;
                            }

                            childConfirm.Add(new PushConfirmItem
                            {
                                RecordId = child.Id,
                                Name = child.Name,
                                Column = item.Column,
                                Old = item.Old,
                                New = change.To,
                                Token = item.Token,
                            });
                        }
                    }
                    else
                    {
                        foreach (var change in childPlanned)
                        {
                            var column = change.Rule.TargetField;
                            var isLookup = attributes.TryGetValue(column, out var type) && FieldMappingPushLookups.IsLookupType(type);
                            var (from, same) = isLookup
                                ? CurrentLookup(row, column, change.LookupId)
                                : Current(row, column, change.Wire);
                            // Never compared when the new value depends on a field the person may not see (#4671).
                            if (!same || change.Unseen)
                                childChanges.Add(Change(child, change, from));
                        }
                    }

                    PushPreviewChange Change(RecordFamilyMember member, PlannedChange change, string? from) => new()
                    {
                        RecordId = member.Id,
                        Name = member.Name,
                        Column = change.Rule.TargetField,
                        From = from,
                        To = change.To,
                        Flags = change.IsAssignedTo ? FlagNames(flags.GetValueOrDefault(member.Id, Unreadable)) : [],
                    };

                    // Task 022 fix round 4 (the mapping-source rule): the same question the apply asks before it writes. A child
                    // the apply would not write is not listed with values; it is returned with its code instead.
                    if (childChanges.Count + childConfirm.Count > 0
                        && await input.SourceGate.RefusalForChildAsync(
                            input.TargetEntity, child.Id, FieldMappingPushFamilyValues.ForTheSourceRule(childPayload, hiddenKeys), ct).ConfigureAwait(false) is { } refusal)
                    {
                        notWritten.Add(new PushFieldMappingsError
                        {
                            RecordId = child.Id,
                            Error = FieldMappingPushSourceGate.MessageFor(refusal),
                            ReasonCode = refusal,
                        });
                        continue;
                    }

                    // Task 080: listed only for a child the apply would write (as the apply reports it).
                    emailDocumentSkips.AddRange(childSkips);
                    changes.AddRange(childChanges);
                    confirmItems.AddRange(childConfirm);
                }
            }
        }

        return new PushFieldMappingsResponse
        {
            Success = true,
            TargetEntity = input.TargetEntity,
            TotalRecords = input.Children.Count,
            UpdatedCount = 0,
            FailedCount = 0,
            SkippedCount = 0,
            Preview = true,
            Changes = changes.ToArray(),
            ConfirmItems = tracksFamily ? confirmItems.ToArray() : null,
            Errors = notWritten.ToArray(),
            SkippedNoWriteCount = skippedNoWrite,
            Truncated = input.Truncated,
            SkippedRuleCount = input.SkippedRuleCount,
            RefusedChildIds = [.. input.RefusedChildIds ?? []],
            // Task 080: each value the apply would skip on an email-document child, and each such column named once.
            FieldResults = emailDocumentSkips.ToArray(),
            Warnings = emailDocumentSkips
                .Select(s => s.TargetField)
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .Order(StringComparer.OrdinalIgnoreCase)
                .Select(EmailDocumentMappingTargets.SkipWarning)
                .ToArray(),
        };
    }

    private static readonly RootRecordFlags Unreadable = RootRecordFlags.Unreadable;

    /// <summary>The Assigned-To policies a change meets, by name. An unreadable record is treated as meeting all three.</summary>
    internal static string[] FlagNames(RootRecordFlags flags)
    {
        var names = new List<string>();
        if (flags.IsUnreadable || flags.IsSecure)
            names.Add("secure");
        if (flags.IsUnreadable || flags.IsRestricted)
            names.Add("restricted");
        if (flags.IsUnreadable || flags.IsLimited)
            names.Add("limited");
        return names.ToArray();
    }

    /// <summary>The effective flags of a batch of records of one table: <c>ExternalParticipationService.GetEffectiveRootRecordFlagsAsync</c>.</summary>
    internal delegate Task<IReadOnlyDictionary<Guid, RootRecordFlags>> EffectiveFlagsReader(
        string entityType, IReadOnlyCollection<Guid> recordIds, CancellationToken ct);

    private static async Task<IReadOnlyDictionary<Guid, RootRecordFlags>> ReadFlagsAsync(
        EffectiveFlagsReader? reader, string targetEntity, IReadOnlyList<RecordFamilyMember> children, CancellationToken ct)
    {
        // A host with no flag reader cannot say what a change meets: every child reads as unreadable, never as unflagged.
        if (reader is null)
            return children.ToDictionary(c => c.Id, _ => Unreadable);

        return await reader(targetEntity, children.Select(c => c.Id).ToList(), ct);
    }

    /// <summary>The values the rules would write, decided once: the source value is the same for every child.</summary>
    private static List<PlannedChange> Plan(PreviewInput input, Microsoft.Extensions.Logging.ILogger? logger)
    {
        // Task 022 fix round 5 (F1): the binds the apply writes. On a reparentable child a lookup rule whose planned bind is
        // another lookup is refused per rule (#2091 r4) by the helper the apply calls, so the payload the source gate is
        // asked with below is the apply's, and a child the apply would write is never hidden by a bind it would not write.
        var lookupBinds = FieldMappingPushLookups.ConfineToNamedColumn(input.TargetEntity, input.LookupBinds);
        var result = new List<PlannedChange>();
        foreach (var rule in input.Rules.OrderBy(r => r.Priority).ThenBy(r => r.Id))
        {
            if (!FieldMappingEndpoints.PushMayWrite(input.TargetEntity, rule.TargetField))
                continue;

            // #4671: this rule may write a value the person can't see over an earlier rule's, so that one is not shown as certain. A
            // column that no earlier rule fills stays unlisted, and a rule refused as it is defined changes nothing.
            if (input.UnseenSourceFields?.Contains(rule.SourceField) == true)
            {
                var earlier = result.FindIndex(p => SameColumn(p.Rule, rule));
                if (earlier >= 0
                    && !result[earlier].Unseen
                    && FieldMappingPushValues.IsCopy(rule)
                    && !(lookupBinds.TryGetValue(rule, out var bind) && bind.BindKey is null)
                    && TypeCompatibilityValidator.Validate(rule.SourceFieldType, rule.TargetFieldType).IsValid)
                {
                    result[earlier] = result[earlier] with { To = result[earlier].To + UnseenSuffix, Unseen = true };
                }

                continue;
            }

            var (_, key, wire, hidden) = FieldMappingPushFamilyValues.ApplyRule(rule, input.SourceValues, input.HiddenSourceFields, lookupBinds, logger);
            if (key is null)
                continue;

            var assignedTo = input.IsAssignedToColumn(input.TargetEntity, rule.TargetField);
            if (hidden)
            {
                result.Add(new PlannedChange(rule, key, wire, FieldMappingPushFamilyValues.HiddenValue, null, assignedTo, Hidden: true));
                continue;
            }

            // DI-071 (#4657), #4671: one entry per column, the last rule's, as the apply writes it, also when the two rules bind a lookup
            // to two tables (two keys).
            // Not for a right: PreviewAsync takes the last rule's entry of each column there, and the order of the list stays that of the
            // rules.
            if (!IpFamilyValues.Tracks(input.TargetEntity))
                TakeEarlier(result, p => p.Rule, rule);

            if (key.EndsWith("@odata.bind", StringComparison.Ordinal))
            {
                input.SourceValues.TryGetValue(rule.SourceField, out var source);
                var id = LookupIdOf(wire as string);
                result.Add(new PlannedChange(rule, key, wire, (source as SourceLookupValue)?.DisplayName ?? id?.ToString("D") ?? string.Empty, id, assignedTo, Hidden: false));
                continue;
            }

            input.SourceValues.TryGetValue(rule.SourceField, out var value);
            result.Add(new PlannedChange(rule, key, wire, value is SourceChoiceValue choice ? choice.Label ?? choice.Value.ToString(CultureInfo.InvariantCulture) : TextOf(wire), null, assignedTo, Hidden: false));
        }

        return result;
    }

    /// <summary>
    /// #4671: a column has one entry, the last rule's. Takes the entries of <paramref name="rule"/>'s target column out of
    /// <paramref name="entries"/> and returns them, whatever payload key they are under. The preview and the apply both call it, for a
    /// rule that gives a value.
    /// </summary>
    internal static IReadOnlyList<T> TakeEarlier<T>(List<T> entries, Func<T, FieldMappingRuleDto> ruleOf, FieldMappingRuleDto rule)
    {
        var earlier = entries.Where(e => SameColumn(ruleOf(e), rule)).ToList();
        entries.RemoveAll(e => SameColumn(ruleOf(e), rule));
        return earlier;
    }

    private static bool SameColumn(FieldMappingRuleDto a, FieldMappingRuleDto b) =>
        string.Equals(a.TargetField.Trim(), b.TargetField.Trim(), StringComparison.OrdinalIgnoreCase);

    /// <summary>The id in a bind value <c>/{entitySet}({id})</c>.</summary>
    internal static Guid? LookupIdOf(string? bindValue)
    {
        var open = bindValue?.LastIndexOf('(') ?? -1;
        var close = bindValue?.LastIndexOf(')') ?? -1;
        return open >= 0 && close > open && Guid.TryParse(bindValue![(open + 1)..close], out var id) ? id : null;
    }

    internal static string TextOf(object? wire) => wire switch
    {
        null => string.Empty,
        bool flag => flag ? "true" : "false",
        IFormattable number => number.ToString(null, CultureInfo.InvariantCulture),
        _ => wire.ToString() ?? string.Empty,
    };

    /// <summary>The children's current values for the planned columns, read AS THE CALLER, by child id.</summary>
    private static async Task<Dictionary<Guid, Dictionary<string, JsonElement>>> ReadCurrentValuesAsync(
        IImpersonatedCommunicationQuery impersonatedQuery,
        string childSet,
        string targetEntity,
        IReadOnlyList<RecordFamilyMember> children,
        IReadOnlyList<PlannedChange> planned,
        IReadOnlyDictionary<string, string> attributes,
        Guid callerSystemUserId,
        CancellationToken ct)
    {
        var idColumn = $"{targetEntity}id";
        var columns = FieldMappingPushLookups.SourceSelectColumns(planned.Select(p => p.Rule.TargetField), attributes)
            .Append(idColumn)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToArray();
        var result = new Dictionary<Guid, Dictionary<string, JsonElement>>();
        foreach (var chunk in children.Select(c => c.Id).Chunk(IdsPerQuery))
        {
            var filter = string.Join(" or ", chunk.Select(id => $"{idColumn} eq {id:D}"));
            var rows = await impersonatedQuery.QueryAsync(
                childSet, $"$select={string.Join(',', columns)}&$filter=({filter})&$top={chunk.Length}", callerSystemUserId, ct);
            foreach (var row in rows)
            {
                if (row.TryGetValue(idColumn, out var id) && id.ValueKind == JsonValueKind.String && Guid.TryParse(id.GetString(), out var childId))
                    result[childId] = row;
            }
        }

        return result;
    }

    /// <summary>What a lookup column holds now (its display name, else its id), and whether it already names the new record.</summary>
    internal static (string? From, bool Same) CurrentLookup(Dictionary<string, JsonElement>? row, string column, Guid? newId)
    {
        var property = FieldMappingPushLookups.LookupValueProperty(column);
        string? raw = null;
        string? name = null;
        if (row is not null)
        {
            raw = row.TryGetValue(property, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;
            name = row.TryGetValue(property + FieldMappingPushLookups.FormattedValueAnnotation, out var label)
                   && label.ValueKind == JsonValueKind.String
                ? label.GetString()
                : null;
        }

        return (name ?? raw, newId is { } id && Guid.TryParse(raw, out var current) && current == id);
    }

    /// <summary>What a plain column holds now (its formatted text, else its value), and whether it already equals what a rule would write.</summary>
    internal static (string? From, bool Same) Current(Dictionary<string, JsonElement>? row, string column, object? wire)
    {
        JsonElement? value = row is not null && row.TryGetValue(column, out var found) && found.ValueKind != JsonValueKind.Null ? found : null;
        string? label = row is not null
                        && row.TryGetValue(column + FieldMappingPushLookups.FormattedValueAnnotation, out var annotation)
                        && annotation.ValueKind == JsonValueKind.String
            ? annotation.GetString()
            : null;
        var from = label ?? (value is { } v ? v.ValueKind == JsonValueKind.String ? v.GetString() : v.GetRawText() : null);
        return (from, Equal(value, wire));
    }

    /// <summary>Whether a column's current value is what the rule would write (dates by instant, numbers by value).</summary>
    private static bool Equal(JsonElement? current, object? wire)
    {
        if (wire is null)
            return current is null;
        if (current is not { } value)
            return false;

        switch (wire)
        {
            case bool flag:
                return value.ValueKind == (flag ? JsonValueKind.True : JsonValueKind.False);
            case string text:
                if (value.ValueKind != JsonValueKind.String)
                    return false;
                var held = value.GetString();
                return string.Equals(held, text, StringComparison.Ordinal)
                       || (DateTimeOffset.TryParse(held, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var a)
                           && DateTimeOffset.TryParse(text, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var b)
                           && a == b);
            default:
                return value.ValueKind == JsonValueKind.Number
                       && decimal.TryParse(TextOf(wire), NumberStyles.Float, CultureInfo.InvariantCulture, out var wanted)
                       && value.TryGetDecimal(out var have)
                       && have == wanted;
        }
    }
}
