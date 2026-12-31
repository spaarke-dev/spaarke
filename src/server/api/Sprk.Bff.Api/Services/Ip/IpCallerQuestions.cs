using System.Text.Json;
using Sprk.Bff.Api.Infrastructure.Dataverse;
using Sprk.Bff.Api.Infrastructure.ExternalAccess;
using Sprk.Bff.Api.Services.RecordCreation;

namespace Sprk.Bff.Api.Services.Ip;

/// <summary>
/// The person's client for questions only: it notes whether one of them got no answer. A question without an answer is a fault, never a "no". It writes
/// nothing: every write throws.
/// </summary>
/// <remarks>
/// <para>An answer is a success with the content that was asked for, a 403 or a 404. Everything else is none: a 401 is about the sign-in, not about the record, and a
/// success that can't be read is given on as a failure, so nobody reads a "yes" from it either.</para>
/// <para>A 400 is a question Dataverse did not take, so it is no answer, with one exception. The rights on a record are refused with it for every table whose records have none
/// of their own (0x80040800, an organization-owned or a business-owned one). There the table's privilege is asked next, and the definition read for it says how the table
/// is owned: only that makes the 400 an answer.</para>
/// <para>One instance notes for one check at a time: checks that run side by side each take their own, so one table's definition never answers for another's 400.</para>
/// </remarks>
internal sealed class IpCallerQuestions(IDataverseUserClient user) : IDataverseUserClient
{
    private const string RightsQuestion = "RetrievePrincipalAccess";
    private const string PrivilegeQuestion = "RetrieveUserSetOfPrivilegesByNames";
    private bool _notAnswered;
    private bool _rightsNotTaken;

    internal bool OneWasNotAnswered => _notAnswered || _rightsNotTaken;

    public async Task<DataverseUserResponse> GetAsync(string relativePath, CancellationToken cancellationToken)
    {
        var answer = await user.GetAsync(relativePath, cancellationToken).ConfigureAwait(false);
        if (answer.IsSuccess && !Readable(relativePath, answer.Body))
            answer = DataverseUserResponse.Fail(0, RecordCreationRefusal.UpstreamCode, "The answer could not be read.");

        if (answer.IsSuccess)
        {
            if (Text(answer.Body, "OwnershipType") is "OrganizationOwned" or "BusinessOwned")
                _rightsNotTaken = false;
        }
        else if (answer.StatusCode == StatusCodes.Status400BadRequest && relativePath.Contains(RightsQuestion, StringComparison.Ordinal))
        {
            _rightsNotTaken = true;
        }
        else if (answer.StatusCode is not (StatusCodes.Status403Forbidden or StatusCodes.Status404NotFound))
        {
            _notAnswered = true;
        }

        return answer;
    }

    /// <summary>Whether a success carries what <paramref name="question"/> asked for: the person's id, the rights, a list of privileges that answers for each one named, how a
    /// table is owned (and its privileges, where the question selects them), the id a row was asked for (its one selected column), or a list's <c>value</c> array. An
    /// empty list is an answer; its rows are read by the check that asked for it.</summary>
    private static bool Readable(string question, JsonElement? body)
    {
        if (body is not { ValueKind: JsonValueKind.Object } answer)
            return false;
        if (question.StartsWith("WhoAmI", StringComparison.Ordinal))
            return HasId(answer, "UserId");
        if (question.Contains(RightsQuestion, StringComparison.Ordinal))
            return Text(answer, "AccessRights") is not null;
        if (question.Contains(PrivilegeQuestion, StringComparison.Ordinal))
            return PrivilegesNamedIn(question).All(name => CallerRecordAccessProbe.ReadPrivilegeResponse(answer.GetRawText(), name) is not null);

        var parts = question.Split('?', 2);
        if (!parts[0].EndsWith(')'))
            return HasArray(answer, "value");
        var selected = parts[^1].Replace("$select=", string.Empty, StringComparison.Ordinal);
        return parts[0].StartsWith("EntityDefinitions(", StringComparison.Ordinal)
            ? Text(answer, "OwnershipType") is not null && (!selected.Split(',').Contains("Privileges") || HasArray(answer, "Privileges"))
            : HasId(answer, selected);
    }

    private static string[] PrivilegesNamedIn(string question)
    {
        const string names = "?@p1=";
        return JsonSerializer.Deserialize<string[]>(Uri.UnescapeDataString(question[(question.IndexOf(names, StringComparison.Ordinal) + names.Length)..]))!;
    }

    private static bool HasId(JsonElement body, string name) => Guid.TryParse(Text(body, name), out var id) && id != Guid.Empty;

    private static bool HasArray(JsonElement body, string name) => body.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.Array;

    private static string? Text(JsonElement? body, string name) =>
        body is { ValueKind: JsonValueKind.Object } root && root.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;

    public Task<DataverseUserResponse> PostAsync(string absoluteApiPath, string jsonBody, CancellationToken cancellationToken) => throw Refused();

    public Task<DataverseUserResponse> PostAsync(string absoluteApiPath, string jsonBody, bool preferRepresentation, CancellationToken cancellationToken) =>
        throw Refused();

    public Task<DataverseUserResponse> PatchAsync(string relativePath, string jsonBody, CancellationToken cancellationToken) => throw Refused();

    public Task<DataverseUserResponse> DeleteAsync(string relativePath, CancellationToken cancellationToken) => throw Refused();

    private static NotSupportedException Refused() => new("This client only asks.");
}
