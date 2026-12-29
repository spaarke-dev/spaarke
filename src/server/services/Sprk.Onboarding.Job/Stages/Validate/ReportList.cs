using System.Text.Json;
using System.Text.Json.Nodes;

namespace Sprk.Onboarding.Job.Stages.Validate;

/// <summary>
/// A list of a report section: <c>{ "total": n, "entries": [...] }</c> with the first <see cref="MaxEntries"/> entries and the number of
/// all. It keeps no other entry, so a check can add one per row.
/// </summary>
/// <remarks>Component justification (CLAUDE.md section 11): Existing: <see cref="JsonArray"/>. Extension: it has no bound and no total. Cost
/// of doing nothing: a section grows with the batch until the report cannot be written.</remarks>
internal sealed class ReportList
{
    /// <summary>The most entries a list of the report holds.</summary>
    public const int MaxEntries = 200;

    private const string TotalMember = "total";
    private const string EntriesMember = "entries";

    private readonly List<JsonNode?> _entries = [];
    private long _total;

    /// <summary>Counts the entry, and keeps it while there is room.</summary>
    public void Add(JsonNode? entry)
    {
        if (++_total <= MaxEntries)
        {
            _entries.Add(entry);
        }
    }

    public JsonObject ToJson() => new() { [TotalMember] = _total, [EntriesMember] = new JsonArray([.. _entries.Select(entry => entry?.DeepClone())]) };

    /// <summary>A copy of a section in which every list has this form. A list that has it already stays.</summary>
    public static JsonNode? Bounded(JsonNode? node)
    {
        switch (node)
        {
            case JsonArray items:
                var list = new ReportList();
                foreach (var item in items)
                {
                    list.Add(list._total < MaxEntries ? Bounded(item) : null);
                }

                return list.ToJson();
            case JsonObject members:
                var isList = IsList(members);
                return new JsonObject(members.Select(member => KeyValuePair.Create(member.Key,
                    isList && member.Value is JsonArray entries ? new JsonArray([.. entries.Select(Bounded)]) : Bounded(member.Value))));
            default:
                return node?.DeepClone();
        }
    }

    private static bool IsList(JsonObject members) =>
        members.Count == 2 && members[TotalMember]?.GetValueKind() is JsonValueKind.Number
        && members[EntriesMember] is JsonArray { Count: <= MaxEntries } entries && members[TotalMember]!.GetValue<long>() >= entries.Count;
}
