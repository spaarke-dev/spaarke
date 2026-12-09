using System.Text.Json;

namespace Sprk.Bff.Api.Services.Ai.ContractEngine;

/// <summary>
/// The practice to agreement-type map of the specialist contracts agent (specialist-legal-agents-contracts-r2 task 002 wrote
/// <c>infra/dataverse/agreement-practice-map.json</c>; FR-17): <c>nda</c> to <c>nda</c>, <c>msa</c> to <c>msa</c>, <c>svc</c> to
/// <c>services</c>, <c>lic</c> to <c>licensing</c>, <c>dpa</c> to <c>dpa</c>. A practice is the topic-id prefix (and the
/// <c>sprk_agentprofile.sprk_practicekey</c>); the type is the <c>sprk_agreementtype</c> key the review is stamped with.
/// </summary>
/// <remarks>
/// <para>The map is read from the repo file itself, linked into the assembly as an embedded resource (<see cref="ResourceName"/>), so there
/// is no second copy to drift (the <c>secure-record-owner-role.json</c> precedent). It is one-to-one in both directions; a malformed or
/// ambiguous file throws on first use, which fails the start of a review closed rather than guessing a type.</para>
/// <para>§11: <i>Existing</i> - the JSON file and <c>sprk_agreementtype</c>. <i>Extension</i> - nothing in code reads the file yet; this reads it,
/// it does not restate it. <i>Cost of doing nothing</i> - the review cannot say which agreement type a practice's positions are for (the type
/// is shown to the model and stamped on the plan).</para>
/// </remarks>
internal static class AgreementPracticeMap
{
    /// <summary>The embedded resource name of <c>infra/dataverse/agreement-practice-map.json</c> (see the csproj).</summary>
    internal const string ResourceName = "Sprk.Bff.Api.AgreementPracticeMap.json";

    private static readonly Lazy<Parsed> Loaded = new(() => Parse(ReadResource()), LazyThreadSafetyMode.ExecutionAndPublication);

    /// <summary>The practice keys, in file order (<c>nda</c>, <c>msa</c>, <c>svc</c>, <c>lic</c>, <c>dpa</c>).</summary>
    internal static IReadOnlyList<string> Practices => Loaded.Value.Practices;

    /// <summary>The agreement type key of a practice (case-sensitive: a practice key is lower case), or false.</summary>
    internal static bool TryGetType(string? practice, out string agreementTypeKey)
    {
        if (practice is not null && Loaded.Value.TypeByPractice.TryGetValue(practice, out var found))
        {
            agreementTypeKey = found;
            return true;
        }

        agreementTypeKey = string.Empty;
        return false;
    }

    /// <summary>The practice of an agreement type key, or false.</summary>
    internal static bool TryGetPractice(string? agreementTypeKey, out string practice)
    {
        if (agreementTypeKey is not null && Loaded.Value.PracticeByType.TryGetValue(agreementTypeKey, out var found))
        {
            practice = found;
            return true;
        }

        practice = string.Empty;
        return false;
    }

    /// <summary>The practice a topic id belongs to: the part before the dot (<c>msa.term</c> is <c>msa</c>), or null when it has none.</summary>
    internal static string? PracticeOfTopic(string? topicId)
    {
        var dot = topicId?.IndexOf('.') ?? -1;
        return dot > 0 ? topicId![..dot] : null;
    }

    /// <summary>Parses a map file. Throws <see cref="InvalidDataException"/> for a shape the guarantees above do not hold for (test seam).</summary>
    internal static Parsed Parse(string json)
    {
        var typeByPractice = new Dictionary<string, string>(StringComparer.Ordinal);
        var practiceByType = new Dictionary<string, string>(StringComparer.Ordinal);
        var order = new List<string>();
        try
        {
            using var document = JsonDocument.Parse(json);
            foreach (var item in document.RootElement.GetProperty("practices").EnumerateArray())
            {
                var practice = item.GetProperty("practice").GetString();
                var type = item.GetProperty("agreementTypeKey").GetString();
                if (string.IsNullOrWhiteSpace(practice) || string.IsNullOrWhiteSpace(type)
                    || !typeByPractice.TryAdd(practice, type) || !practiceByType.TryAdd(type, practice))
                {
                    throw new InvalidDataException("The practice map must be one-to-one with no blank value.");
                }

                order.Add(practice);
            }
        }
        catch (Exception ex) when (ex is JsonException or KeyNotFoundException or InvalidOperationException)
        {
            throw new InvalidDataException("The practice map is malformed.");
        }

        return order.Count == 0
            ? throw new InvalidDataException("The practice map lists no practice.")
            : new Parsed(order, typeByPractice, practiceByType);
    }

    private static string ReadResource()
    {
        using var stream = typeof(AgreementPracticeMap).Assembly.GetManifestResourceStream(ResourceName)
            ?? throw new InvalidDataException("The practice map resource is not in the assembly.");
        using var reader = new StreamReader(stream);
        return reader.ReadToEnd();
    }

    internal sealed record Parsed(
        IReadOnlyList<string> Practices,
        IReadOnlyDictionary<string, string> TypeByPractice,
        IReadOnlyDictionary<string, string> PracticeByType);
}
