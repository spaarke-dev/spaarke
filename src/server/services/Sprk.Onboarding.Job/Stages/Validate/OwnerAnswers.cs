using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Spaarke.Dataverse.Invariants;
using Spaarke.Dataverse.Onboarding;
using Sprk.Onboarding.Job.Mapping.Users;
using Sprk.Onboarding.Job.Registry;
using Sprk.Onboarding.Job.Staging;

namespace Sprk.Onboarding.Job.Stages.Validate;

/// <summary>
/// The owner answers of one validation: each question is asked once, all checks share one limit of calls, and each response is held to the
/// first one of the run. The answers live for that run only.
/// </summary>
/// <remarks>Component justification (CLAUDE.md section 11): Existing: <see cref="OwnerAnswersClient"/>, which keeps nothing. Extension: the
/// load asks with the same client and must ask anew. Cost of doing nothing: the sections <c>owners</c> and <c>invariants</c> ask everything
/// twice.</remarks>
public sealed class OwnerAnswers(OwnerAnswersClient owners, IOptions<ValidationOptions> options, ILogger<OwnerAnswers> logger)
{
    private readonly Dictionary<OwnerQuestion, OwnerAnswer> _answers = [];
    private readonly SemaphoreSlim _one = new(1, 1);
    private (Guid MapRun, OwnerAnswersResult? First)? _run;
    private int _calls;

    /// <summary>How many more questions this run may ask.</summary>
    internal int Left(ValidationContext context)
    {
        Begin(context);
        return (options.Value.MaxAnswerCalls - _calls) * OwnerAnswersContract.MaxQuestions;
    }

    internal bool Has(ValidationContext context, OwnerQuestion question)
    {
        Begin(context);
        return _answers.ContainsKey(question);
    }

    /// <summary>The answer to each question.</summary>
    /// <exception cref="StageRefusedException">There are more questions than calls allowed, or a response differs from the first one of the
    /// run.</exception>
    internal async Task<IReadOnlyDictionary<OwnerQuestion, OwnerAnswer>> AskAsync(
        ValidationContext context, string section, IReadOnlyCollection<OwnerQuestion> questions, CancellationToken ct)
    {
        await _one.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            Begin(context);
            OwnerQuestion[] open = [.. questions.Distinct().Where(question => !_answers.ContainsKey(question))];
            if (open.Length > Left(context))
            {
                throw TooMany(context, section);
            }

            foreach (var chunk in open.Chunk(OwnerAnswersContract.MaxQuestions)) // one call each, so each response is compared
            {
                _calls++;
                var result = await owners.AskWithBatchAsync(context.BatchId, chunk, OwnerAnswerUse.Preview, ct).ConfigureAwait(false);
                HoldToFirst(context.FirstOwnerAnswers, result);
                foreach (var question in chunk)
                {
                    _answers[question] = result.Answers[question];
                }
            }

            return questions.Distinct().ToDictionary(question => question, question => _answers[question]);
        }
        finally
        {
            _one.Release();
        }
    }

    /// <summary>Said as soon as there are more distinct questions than <see cref="Left"/>: no call is made for them.</summary>
    internal StageRefusedException TooMany(ValidationContext context, string section)
    {
        var limit = options.Value.MaxAnswerCalls;
        logger.LogError("Too many questions. BatchId={BatchId} Section={Section} Questions={Questions} Calls={Calls} Limit={Limit}",
            context.BatchId, section, $"more than {limit * OwnerAnswersContract.MaxQuestions}", $"more than {limit}", limit);
        return new StageRefusedException(StageCodes.TooManyQuestions);
    }

    private void Begin(ValidationContext context)
    {
        if (_run is not { } run || run.MapRun != context.MapRunId || !ReferenceEquals(run.First, context.FirstOwnerAnswers))
        {
            _run = (context.MapRunId, context.FirstOwnerAnswers);
            _answers.Clear();
            _calls = 0;
        }
    }

    /// <summary>A call without a response is compared with nothing: its questions are undecided, and that blocks.</summary>
    private static void HoldToFirst(OwnerAnswersResult? first, OwnerAnswersResult now)
    {
        if (first?.BatchStatus is null || now.BatchStatus is null)
        {
            return;
        }

        var isSame = now.BatchStatus == first.BatchStatus
            && now.FallbackTeam?.Id == first.FallbackTeam?.Id
            && now.FallbackTeam?.EnabledPeople == first.FallbackTeam?.EnabledPeople
            && now.ConferringColumns.All(table => first.ConferringColumns.GetValueOrDefault(table.Key) is { } before
                ? table.Value?.SetEquals(before) == true
                : table.Value is null);
        if (!isSame)
        {
            throw new StageRefusedException(ImportBatchStore.ChangedCode);
        }
    }
}
