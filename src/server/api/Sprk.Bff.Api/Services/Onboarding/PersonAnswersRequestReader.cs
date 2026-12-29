using System.Text.Json;
using System.Text.Json.Serialization;
using Spaarke.Dataverse.Invariants;

namespace Sprk.Bff.Api.Services.Onboarding;

/// <summary>
/// Reads the person-answers route's body (data-onboarding task 035). The whole call is refused for one thing it does not know, as
/// <see cref="OwnerAnswersRequestReader"/> does.
/// </summary>
/// <remarks>A property the contract does not name is refused, a source system included: that one is the batch's. What an entry may hold is
/// <see cref="PersonAnswersContract.InvalidMember"/>, which the job asks too.</remarks>
internal static class PersonAnswersRequestReader
{
    /// <summary>The most bytes a body may hold: <see cref="PersonAnswersContract.MaxEntries"/> entries of the longest names fit well inside it,
    /// written in escapes too.</summary>
    internal const int MaxBodyBytes = 512 * 1024;

    private static readonly JsonSerializerOptions Json = new()
    {
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        AllowDuplicateProperties = false,
        RespectNullableAnnotations = true,
        MaxDepth = 8,
    };

    /// <summary>The entries, or the part of the body that is not valid (never a value).</summary>
    internal static (IReadOnlyList<PersonAnswersEntry>? Entries, string? InvalidField) Read(ReadOnlySpan<byte> body)
    {
        PersonAnswersRequest? request;
        try
        {
            request = JsonSerializer.Deserialize<PersonAnswersRequest>(body, Json);
        }
        catch (JsonException)
        {
            return (null, "body");
        }

        if (request?.Entries is not { Count: >= 1 and <= PersonAnswersContract.MaxEntries } entries)
        {
            return (null, "entries");
        }

        var ids = new HashSet<Guid>();
        for (var i = 0; i < entries.Count; i++)
        {
            if (entries[i] is not { } entry)
            {
                return (null, $"entries[{i}]");
            }

            if (PersonAnswersContract.InvalidMember(entry) is { } member)
            {
                return (null, $"entries[{i}].{member}");
            }

            if (!ids.Add(entry.Id))
            {
                return (null, $"entries[{i}].id");
            }
        }

        return (entries, null);
    }
}
