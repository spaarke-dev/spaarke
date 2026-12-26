using System.Text.Json;
using System.Text.Json.Serialization;
using Spaarke.Dataverse.Invariants;

namespace Sprk.Bff.Api.Services.Onboarding;

/// <summary>One question that passed <see cref="OwnerAnswersRequestReader"/>.</summary>
/// <param name="Id">The caller's id for it.</param>
/// <param name="Question">The question.</param>
internal sealed record AskedOwnerQuestion(Guid Id, OwnerQuestion Question);

/// <summary>
/// Reads the owner-answers route's body (data-onboarding task 015 slice 4e-2). The whole call is refused for one thing it does not
/// know, so a question is never answered over less than the caller sent.
/// </summary>
/// <remarks>A property the contract does not name is refused, so nothing but the row's own parents, pair and acting user reaches the
/// resolver. The table a lookup names is <see cref="OwnershipLookups"/>'. <see cref="OwnerQuestion"/>'s constructor states the rules
/// about half a pair, an all-zero id and the acting user; they are not repeated here.</remarks>
internal static class OwnerAnswersRequestReader
{
    /// <summary>The most bytes a body may hold: <see cref="OwnerAnswersContract.MaxQuestions"/> questions with every lookup of the widest
    /// table fit well inside it.</summary>
    internal const int MaxBodyBytes = 512 * 1024;

    private static readonly JsonSerializerOptions Json = new()
    {
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        AllowDuplicateProperties = false,
        RespectNullableAnnotations = true,
        MaxDepth = 8,
    };

    /// <summary>The questions, or the part of the body that is not valid (never a value).</summary>
    internal static (IReadOnlyList<AskedOwnerQuestion>? Questions, string? InvalidField) Read(ReadOnlySpan<byte> body)
    {
        OwnerAnswersRequest? request;
        try
        {
            request = JsonSerializer.Deserialize<OwnerAnswersRequest>(body, Json);
        }
        catch (JsonException)
        {
            return (null, "body");
        }

        if (request?.Questions is not { Count: >= 1 and <= OwnerAnswersContract.MaxQuestions } questions)
        {
            return (null, "questions");
        }

        var ids = new HashSet<Guid>();
        var asked = new List<AskedOwnerQuestion>(questions.Count);
        for (var i = 0; i < questions.Count; i++)
        {
            var at = $"questions[{i}]";
            if (questions[i] is not { } question)
            {
                return (null, at);
            }

            if (question.Id == Guid.Empty || !ids.Add(question.Id))
            {
                return (null, $"{at}.id");
            }

            if (!OwnershipLookups.ByTable.TryGetValue(question.Table, out var lookups))
            {
                return (null, $"{at}.table");
            }

            var parents = new List<OwnerQuestionParent>(question.Parents.Count);
            foreach (var parent in question.Parents)
            {
                var column = parent?.Column?.ToLowerInvariant();
                if (lookups.FirstOrDefault(l => l.Column == column) is not { Column: not null } lookup
                    || parents.Any(p => p.Column == lookup.Column))
                {
                    return (null, $"{at}.parents");
                }

                parents.Add(new OwnerQuestionParent(lookup.Column, lookup.Target, parent!.Id));
            }

            if ((question.PairTypeId ?? question.PairRecordId) is not null && !RecordColumnSets.R1RegardingPairTables.Contains(question.Table))
            {
                return (null, $"{at}.pairTypeId");
            }

            try
            {
                asked.Add(new AskedOwnerQuestion(question.Id,
                    new OwnerQuestion(question.Table, parents, question.PairTypeId, question.PairRecordId, question.ActingUserId)));
            }
            catch (ArgumentException)
            {
                return (null, at);
            }
        }

        return (asked, null);
    }
}
