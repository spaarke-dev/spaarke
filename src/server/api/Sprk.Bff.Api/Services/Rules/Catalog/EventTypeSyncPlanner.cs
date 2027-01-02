using Microsoft.Xrm.Sdk;
using Spaarke.Dataverse;
using Sprk.Bff.Api.Services.Rules.Release;

namespace Sprk.Bff.Api.Services.Rules.Catalog;

/// <summary>The two code namespaces of the rules catalog, as <c>sprk_eventtype_ref.sprk_catalogkind</c> stores them (task 301 schema script).</summary>
public enum EventTypeCatalogKind
{
    /// <summary>An Action type: an event that rules trigger on.</summary>
    Action = RulesEventColumns.ActionKind,

    /// <summary>A Task type: what a rule's members create.</summary>
    Task = RulesEventColumns.TaskKind,
}

/// <summary>The <c>sprk_eventtype_ref</c> columns the catalog sync reads and writes, and the limits Dataverse puts on them.</summary>
internal static class EventTypeColumns
{
    public const string Table = "sprk_eventtype_ref";
    public const string Id = RulesEventColumns.TypeIdColumn;
    public const string Name = "sprk_name";
    public const string Code = "sprk_eventtypecode";
    public const string Kind = RulesEventColumns.TypeKind;
    public const string Class = "sprk_catalogclass";
    public const string Outcomes = "sprk_completionoutcomes";
    public const string CatalogLabel = "sprk_cataloglabel";
    public const string ReleaseId = "sprk_catalogreleaseid";
    public const string RemovedIn = "sprk_catalogremovedin";

    /// <summary>The columns a read of the table asks for (the primary key is always returned).</summary>
    public static readonly string[] ReadColumns = [Id, Name, Code, Kind, Class, Outcomes, CatalogLabel, ReleaseId, RemovedIn, "statecode"];

    /// <summary><c>sprk_eventtypecode</c> is text 100; the committed full release's longest code is exactly 100.</summary>
    public const int CodeMaxLength = 100;

    /// <summary><c>sprk_name</c> is text 850 (the catalog schema caps a label at 200).</summary>
    public const int NameMaxLength = 850;

    public const int ClassMaxLength = 50;
    public const int OutcomesMaxLength = 4000;
    public const int ReleaseIdMaxLength = 100;
}

/// <summary>One catalog type as a <c>sprk_eventtype_ref</c> row should read after the sync.</summary>
/// <param name="Kind">The code namespace.</param>
/// <param name="Code">The catalog code (identity; never changed on an existing row).</param>
/// <param name="Label">The catalog's default label.</param>
/// <param name="Class">An Action type's kind or a Task type's category, in the schema's spelling.</param>
/// <param name="Outcomes">A Task type's completion outcomes as JSON (see <see cref="EventTypeCatalogSync.OutcomesJson"/>); null for an Action type.</param>
internal sealed record DesiredEventType(EventTypeCatalogKind Kind, string Code, string Label, string Class, string? Outcomes);

/// <summary>One <c>sprk_eventtype_ref</c> row as the sync read it.</summary>
internal sealed record ExistingEventType(
    Guid Id,
    string? Name,
    string? Code,
    int? Kind,
    string? Class,
    string? Outcomes,
    string? CatalogLabel,
    string? ReleaseId,
    string? RemovedIn,
    bool IsActive);

/// <summary>One row write of a plan. Update fields hold the changed columns only; a null value clears the column.</summary>
internal sealed record EventTypeWrite(Guid Id, bool IsCreate, IReadOnlyDictionary<string, object?> Fields);

/// <summary>What one sync did (or, for a plan, will do). Counts only: no codes, labels or rule text (ADR-015).</summary>
/// <param name="Created">Rows created for codes with no row.</param>
/// <param name="Adopted">Hand-maintained rows (no catalog kind) taken over because their code is a catalog code.</param>
/// <param name="Updated">Catalog rows whose class, outcomes or label changed.</param>
/// <param name="Deactivated">Active rows of codes this catalog no longer lists.</param>
/// <param name="Reactivated">Rows of codes that came back.</param>
/// <param name="Unchanged">Rows already as the catalog says (a re-sync of the same catalog is all of these).</param>
/// <param name="Rejected">Catalog entries not written: a code, label or outcome set over the column limits, or a code another row already holds
/// (the code is the table's alternate key: the same code in both kinds, a code of the Task row, a case-only difference).</param>
/// <param name="Duplicates">Extra rows found for a (kind, code) that already has a row: left alone.</param>
public sealed record EventTypeSyncResult(
    int Created, int Adopted, int Updated, int Deactivated, int Reactivated, int Unchanged, int Rejected, int Duplicates)
{
    /// <summary>How many rows the sync writes.</summary>
    public int Writes => Created + Adopted + Updated + Deactivated + Reactivated;
}

internal sealed record EventTypeSyncPlan(IReadOnlyList<EventTypeWrite> Writes, EventTypeSyncResult Counts);

/// <summary>
/// The decision half of the catalog sync (task 301): from the catalog and the rows read, the writes. Pure (no Dataverse, no clock), so
/// every rule of design 6.7 is a test over data. Rules: a row is keyed by (kind, code), never by label; the code of an existing row is
/// never written; a row is never deleted; a code the catalog dropped is deactivated, and reactivated when it returns.
/// </summary>
internal static class EventTypeSyncPlanner
{
    private const int StateActive = 0;
    private const int StateInactive = 1;
    private const int StatusActive = 1;
    private const int StatusInactive = 2;

    public static EventTypeSyncPlan Plan(string releaseId, IReadOnlyList<DesiredEventType> desired, IReadOnlyList<ExistingEventType> existing)
    {
        ArgumentException.ThrowIfNullOrEmpty(releaseId);
        if (releaseId.Length > EventTypeColumns.ReleaseIdMaxLength)
        {
            throw new ArgumentException($"A release id is at most {EventTypeColumns.ReleaseIdMaxLength} characters.", nameof(releaseId));
        }

        var writes = new List<EventTypeWrite>();
        int created = 0, adopted = 0, updated = 0, deactivated = 0, reactivated = 0, unchanged = 0, rejected = 0, duplicates = 0;

        // The catalog, minus entries a column could not hold. A rejected key is not "removed": its row (if any) is left as it is.
        var wanted = new Dictionary<(int Kind, string Code), DesiredEventType>();
        var refused = new HashSet<(int Kind, string Code)>();
        foreach (var entry in desired)
        {
            var key = ((int)entry.Kind, entry.Code);
            if (!Fits(entry))
            {
                refused.Add(key);
                rejected++;
            }
            else
            {
                wanted.TryAdd(key, entry);
            }
        }

        // The rows. The Task row every event type lookup binds is never touched; a row with no code or an unknown kind is not ours.
        var catalogRows = new Dictionary<(int Kind, string Code), List<ExistingEventType>>();
        var handMade = new Dictionary<string, List<ExistingEventType>>(StringComparer.OrdinalIgnoreCase);

        // sprk_eventtypecode is the table's alternate key (one row per code, whatever the kind, compared without case), so a code any row
        // holds, the Task row included, cannot be given to a second row.
        var occupied = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var row in existing)
        {
            if (!string.IsNullOrEmpty(row.Code))
            {
                occupied.Add(row.Code);
            }

            if (row.Id == EventTypeRef.Task || string.IsNullOrEmpty(row.Code))
            {
                continue;
            }

            if (row.Kind is null)
            {
                Add(handMade, row.Code, row);
            }
            else if (Enum.IsDefined(typeof(EventTypeCatalogKind), row.Kind.Value))
            {
                Add(catalogRows, (row.Kind.Value, row.Code), row);
            }
        }

        // A hand-maintained row is taken over only when its code is unambiguous: one such row, and the code is in one namespace.
        var namespacesOfCode = wanted.Keys.GroupBy(k => k.Code, StringComparer.OrdinalIgnoreCase).ToDictionary(g => g.Key, g => g.Count(), StringComparer.OrdinalIgnoreCase);
        var claimed = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var (key, entry) in wanted)
        {
            var id = ReleaseManifestRow.EventTypeIdFor(key.Kind, key.Code);
            if (catalogRows.TryGetValue(key, out var rows))
            {
                var row = Primary(rows, id);
                duplicates += rows.Count - 1;
                claimed.Add(key.Code);
                var fields = Changes(row, entry, releaseId);
                if (fields.Count == 0)
                {
                    unchanged++;
                    continue;
                }

                writes.Add(new EventTypeWrite(row.Id, false, fields));
                if (fields.ContainsKey(EventTypeColumns.RemovedIn) && !row.IsActive)
                {
                    reactivated++;
                }
                else
                {
                    updated++;
                }
            }
            else if (handMade.TryGetValue(key.Code, out var legacy) && legacy.Count == 1 && namespacesOfCode[key.Code] == 1 && claimed.Add(key.Code))
            {
                writes.Add(new EventTypeWrite(legacy[0].Id, false, Created(entry, releaseId, withNameAndCode: false)));
                adopted++;
            }
            else if (occupied.Contains(key.Code) || !claimed.Add(key.Code))
            {
                // The code is held by a row this entry cannot take over (the other kind's row, the Task row, an ambiguous hand-made row, or an
                // earlier entry of the catalog). A second row would break the alternate key and roll back its whole batch, so it is reported.
                rejected++;
            }
            else
            {
                writes.Add(new EventTypeWrite(id, true, Created(entry, releaseId, withNameAndCode: true)));
                created++;
            }
        }

        // A code the catalog dropped: an ACTIVE row is deactivated and marked, once. A row already inactive (an administrator's choice) is left alone.
        foreach (var (key, rows) in catalogRows)
        {
            if (wanted.ContainsKey(key) || refused.Contains(key))
            {
                continue;
            }

            var row = Primary(rows, DeterministicId(key.Kind, key.Code));
            duplicates += rows.Count - 1;
            if (row.IsActive && string.IsNullOrEmpty(row.RemovedIn))
            {
                writes.Add(new EventTypeWrite(row.Id, false, new Dictionary<string, object?>
                {
                    [EventTypeColumns.RemovedIn] = releaseId,
                    [EventTypeColumns.ReleaseId] = releaseId,
                    ["statecode"] = new OptionSetValue(StateInactive),
                    ["statuscode"] = new OptionSetValue(StatusInactive),
                }));
                deactivated++;
            }
            else
            {
                unchanged++;
            }
        }

        return new EventTypeSyncPlan(writes, new EventTypeSyncResult(created, adopted, updated, deactivated, reactivated, unchanged, rejected, duplicates));
    }

    private static bool Fits(DesiredEventType entry) =>
        !string.IsNullOrWhiteSpace(entry.Code) && entry.Code.Trim().Length == entry.Code.Length && entry.Code.Length <= EventTypeColumns.CodeMaxLength
        && !string.IsNullOrWhiteSpace(entry.Label) && entry.Label.Length <= EventTypeColumns.NameMaxLength
        && entry.Class.Length <= EventTypeColumns.ClassMaxLength
        && (entry.Outcomes is null || entry.Outcomes.Length <= EventTypeColumns.OutcomesMaxLength);

    /// <summary>The columns of a new (or taken-over) row. A taken-over row keeps its own name and code.</summary>
    private static Dictionary<string, object?> Created(DesiredEventType entry, string releaseId, bool withNameAndCode)
    {
        var fields = new Dictionary<string, object?>
        {
            [EventTypeColumns.Kind] = new OptionSetValue((int)entry.Kind),
            [EventTypeColumns.Class] = entry.Class,
            [EventTypeColumns.CatalogLabel] = entry.Label,
            [EventTypeColumns.ReleaseId] = releaseId,
        };
        if (entry.Outcomes is not null)
        {
            fields[EventTypeColumns.Outcomes] = entry.Outcomes;
        }

        if (withNameAndCode)
        {
            fields[EventTypeColumns.Name] = entry.Label;
            fields[EventTypeColumns.Code] = entry.Code;
        }

        return fields;
    }

    /// <summary>
    /// What changes on a row the catalog still lists. Never the code. The row's name follows a changed catalog label only while it still
    /// equals the catalog label last synced: a name a firm edited is its own (design 6.7).
    /// </summary>
    private static Dictionary<string, object?> Changes(ExistingEventType row, DesiredEventType entry, string releaseId)
    {
        var fields = new Dictionary<string, object?>();
        if (!string.Equals(row.Class, entry.Class, StringComparison.Ordinal))
        {
            fields[EventTypeColumns.Class] = entry.Class;
        }

        if (!string.Equals(Blank(row.Outcomes), entry.Outcomes, StringComparison.Ordinal))
        {
            fields[EventTypeColumns.Outcomes] = entry.Outcomes;
        }

        if (!string.Equals(row.CatalogLabel, entry.Label, StringComparison.Ordinal))
        {
            fields[EventTypeColumns.CatalogLabel] = entry.Label;
            if (string.Equals(row.Name, row.CatalogLabel, StringComparison.Ordinal))
            {
                fields[EventTypeColumns.Name] = entry.Label;
            }
        }

        if (!string.IsNullOrEmpty(row.RemovedIn))
        {
            fields[EventTypeColumns.RemovedIn] = null;
            if (!row.IsActive)
            {
                fields["statecode"] = new OptionSetValue(StateActive);
                fields["statuscode"] = new OptionSetValue(StatusActive);
            }
        }

        if (fields.Count > 0)
        {
            fields[EventTypeColumns.ReleaseId] = releaseId;
        }

        return fields;
    }

    /// <summary>The deterministic row id of a code; an existing row's code may carry white space the id refuses, and then no row is under it.</summary>
    private static Guid DeterministicId(int kind, string code) =>
        code.Trim().Length == code.Length ? ReleaseManifestRow.EventTypeIdFor(kind, code) : Guid.Empty;

    /// <summary>The row to keep: the one under the deterministic id, else the lowest id (stable across runs).</summary>
    private static ExistingEventType Primary(List<ExistingEventType> rows, Guid deterministicId) =>
        rows.FirstOrDefault(r => r.Id == deterministicId) ?? rows.OrderBy(r => r.Id).First();

    private static string? Blank(string? text) => string.IsNullOrEmpty(text) ? null : text;

    private static void Add<TKey>(Dictionary<TKey, List<ExistingEventType>> into, TKey key, ExistingEventType row)
        where TKey : notnull
    {
        if (!into.TryGetValue(key, out var list))
        {
            into[key] = list = [];
        }

        list.Add(row);
    }
}
