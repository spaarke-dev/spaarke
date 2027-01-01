using Spaarke.Dataverse;
using Sprk.Bff.Api.Api.ExternalAccess;
using Sprk.Bff.Api.Services.Ai.Nodes;

namespace Sprk.Bff.Api.Services.Ai.DurableWorkflows.Runner;

/// <summary>What <see cref="DurableRunAccessCheck"/> answers. The default is "not told".</summary>
public enum DurableRunAccess
{
    /// <summary>It could not be checked: ask again later, and do not go on.</summary>
    NotTold = 0,

    /// <summary>The person may not read every document now.</summary>
    Refused = 1,

    /// <summary>The person may read every document now.</summary>
    Allowed = 2,
}

/// <summary>
/// Whether the person who started a workflow run may read every document of it now. Asked before each step and before a result is stored.
/// </summary>
/// <remarks>
/// <para><b>What is asked</b>: first the person, by the one eligibility rule (<see cref="RunOnBehalfOfResolver.ClassifyPersonAsync"/>: an
/// enabled person, not an application); then each document, by the per-person record evaluator
/// (<see cref="NotificationRecipientAccess.CheckReadAsync"/>). <see cref="DurableRunAccess.Refused"/> when the person is not there or not
/// eligible, or when one document is refused (a document that no longer exists is refused); <see cref="DurableRunAccess.Allowed"/> when every
/// document is allowed; otherwise <see cref="DurableRunAccess.NotTold"/>: an unverified answer, a fault, or <see cref="Budget"/> passed.</para>
/// <para><b>Every check asks anew.</b> The evaluator keeps its settled answers for its own lifetime, so each check takes one from a scope of
/// its own.</para>
/// <para><b>Time.</b> One <see cref="Budget"/> for the whole check, for at most <see cref="DurableRunState.MaxDocuments"/> documents, also when
/// a call ignores its token.</para>
/// <para><b>Logs</b>: the run id, the outcome and a reason code. Never the person, a document, or which document an answer is about.</para>
/// <para>§11: <i>Existing</i> - <see cref="RunOnBehalfOfResolver"/> asks the same two questions at a run's start. <i>Extension</i> - it answers
/// a read scope and gives a refusal and an unanswered question the same one; a run goes on, ends or waits by the difference. <i>Cost of doing
/// nothing</i> - a run's later steps rest on the answer of its start.</para>
/// </remarks>
public class DurableRunAccessCheck
{
    /// <summary>The time limit of one whole check.</summary>
    public static readonly TimeSpan Budget = TimeSpan.FromSeconds(15);

    private readonly IServiceScopeFactory _scopes;
    private readonly IGenericEntityService _dataverse;
    private readonly TimeProvider _time;
    private readonly ILogger<DurableRunAccessCheck> _logger;

    public DurableRunAccessCheck(
        IServiceScopeFactory scopes, IGenericEntityService dataverse, TimeProvider time, ILogger<DurableRunAccessCheck> logger)
    {
        _scopes = scopes ?? throw new ArgumentNullException(nameof(scopes));
        _dataverse = dataverse ?? throw new ArgumentNullException(nameof(dataverse));
        _time = time ?? throw new ArgumentNullException(nameof(time));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
    }

    /// <summary>Checks <paramref name="startedBy"/> over every one of <paramref name="documentIds"/>. Never throws, except the caller's own cancellation.</summary>
    /// <param name="runId">The run, for the log only.</param>
    /// <param name="startedBy">The <c>systemuser</c> the run's state names.</param>
    /// <param name="documentIds">All the run's documents. A list a run cannot have is not checked in part: it is not told.</param>
    /// <param name="cancellationToken">The caller's cancellation.</param>
    public virtual async Task<DurableRunAccess> CheckAsync(
        Guid runId, Guid startedBy, IReadOnlyList<Guid> documentIds, CancellationToken cancellationToken)
    {
        if (startedBy == Guid.Empty || !DurableRunState.AreAccepted(documentIds))
        {
            return Answer(runId, DurableRunAccess.NotTold, "not_a_question");
        }

        using var budget = new CancellationTokenSource(Budget, _time);
        using var bound = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, budget.Token);
        var check = DecideAsync(startedBy, documentIds, bound.Token);
        try
        {
            var (access, reason) = await check.WaitAsync(Budget, _time, cancellationToken).ConfigureAwait(false);
            return Answer(runId, access, reason);
        }
        catch (Exception ex) when (!cancellationToken.IsCancellationRequested)
        {
            // A call that ignores its token may still end later: its fault is observed, and its scope goes with it.
            _ = check.ContinueWith(static t => t.Exception, CancellationToken.None, TaskContinuationOptions.OnlyOnFaulted, TaskScheduler.Default);
            return Answer(runId, DurableRunAccess.NotTold, budget.IsCancellationRequested || ex is TimeoutException ? "budget_passed" : "exception:" + ex.GetType().Name);
        }
    }

    private async Task<(DurableRunAccess Access, string Reason)> DecideAsync(Guid startedBy, IReadOnlyList<Guid> documentIds, CancellationToken ct)
    {
        var person = await RunOnBehalfOfResolver.ClassifyPersonAsync(_dataverse, startedBy, ct).ConfigureAwait(false);
        if (person != InternalShareEndpoints.ShareEligibility.Eligible)
        {
            return (DurableRunAccess.Refused, "person_not_eligible");
        }

        using var scope = new NotificationRecipientAccessLease(_scopes);
        var evaluator = scope.Get();
        string? notTold = null;
        foreach (var documentId in documentIds)
        {
            var (decision, reason) = await evaluator.CheckReadAsync(startedBy, RunOnBehalfOfResolver.DocumentEntity, documentId, ct).ConfigureAwait(false);
            switch (decision)
            {
                case NotificationRecipientDecision.Allowed:
                    break;
                case NotificationRecipientDecision.Refused:
                    return (DurableRunAccess.Refused, reason);
                default:
                    notTold ??= reason; // a refusal of a later document still ends the run
                    break;
            }
        }

        return notTold is null ? (DurableRunAccess.Allowed, "readable") : (DurableRunAccess.NotTold, notTold);
    }

    private DurableRunAccess Answer(Guid runId, DurableRunAccess access, string reason)
    {
        _logger.LogInformation("Durable run access check - Outcome: {Outcome}, RunId: {RunId}, Reason: {Reason}", access, runId, reason);
        return access;
    }
}
