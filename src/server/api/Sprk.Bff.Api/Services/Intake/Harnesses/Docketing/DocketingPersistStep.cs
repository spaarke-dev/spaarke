using Sprk.Bff.Api.Services.Intake.Engine;
using Sprk.Bff.Api.Services.Rules.Intake.Gate;
using Sprk.Bff.Api.Services.Rules.Intake.OfficeNotice;

namespace Sprk.Bff.Api.Services.Intake.Harnesses.Docketing;

/// <summary>
/// spaarke-rules-engine-r1 task 511: files what the match step found as docket candidates, each for a person to confirm, and leaves the rest of the
/// document's items to a person.
/// </summary>
/// <remarks>
/// <para><b>Repeatable.</b> Every question is asked before the first candidate is submitted, and the source of a candidate is the document. A call
/// after a crash or a fault changes nothing that is filed and gives the same answer.</para>
/// <para><b>Faults.</b> Whatever cannot be told or stored throws: the run tries again and is then held.</para>
/// <para>Logs and exceptions carry ids, codes and counts only (ADR-015).</para>
/// </remarks>
internal sealed class DocketingPersistStep
{
    /// <summary>The kind of a filed candidate's id, followed by its number.</summary>
    internal const string CandidateKind = "docket-candidate-";

    private readonly IntakeEngineStaging _staging;
    private readonly DocketingAccess _access;
    private readonly CandidateIntake _candidates;
    private readonly ILogger<DocketingPersistStep> _logger;

    public DocketingPersistStep(
        IntakeEngineStaging staging, DocketingAccess access, CandidateIntake candidates, ILogger<DocketingPersistStep> logger)
    {
        _staging = staging ?? throw new ArgumentNullException(nameof(staging));
        _access = access ?? throw new ArgumentNullException(nameof(access));
        _candidates = candidates ?? throw new ArgumentNullException(nameof(candidates));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
    }

    /// <summary>Where a candidate read from the document says it comes from.</summary>
    internal static string SourceOf(Guid documentId) => $"document:{documentId:D}";

    public async Task<IntakeHarnessPersistResult> RunAsync(
        IntakeHarnessRequest request, IReadOnlyDictionary<string, IntakeHarnessResultReference> completedSteps, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(completedSteps);
        var found = await ReadAsync(request, completedSteps, ct).ConfigureAwait(false);

        var usableOf = await _access.OfDocumentAsync(found.DocumentId, ct).ConfigureAwait(false);
        var usable = await usableOf([.. found.Items.SelectMany(RightsOf).Distinct()], ct).ConfigureAwait(false);

        // Nothing is submitted before every item has its signal or its reason.
        var judged = found.Items.Select(item => (Item: item, Reason: ReasonOf(item, usable))).ToList();
        var signals = judged.Where(j => j.Reason is null).ToDictionary(j => j.Item.Number, j => SignalOf(request, found, j.Item));

        var filed = new List<Guid>();
        var unplaced = new List<IntakeUnplacedItem>();
        foreach (var (item, reason) in judged)
        {
            var left = reason;
            if (left is null)
            {
                var candidate = await SubmitAsync(request, signals[item.Number], ct).ConfigureAwait(false);
                left = candidate.IsDecided ? DocketingReasons.AlreadyDecided : null;
                if (left is null && !filed.Contains(candidate.Id))
                {
                    filed.Add(candidate.Id);
                }
            }

            if (left is not null)
            {
                unplaced.Add(new IntakeUnplacedItem(item.Number, left));
            }
        }

        _logger.LogInformation(
            "Intake run {RunId}: docketing persisted for {DocumentId} ({FiledCount} candidates, {OpenCount} items left for a person)",
            request.RunId, found.DocumentId, filed.Count, unplaced.Count);
        return new IntakeHarnessPersistResult
        {
            ApprovalRequired = false,
            NothingToReturn = unplaced.Count == 0,
            UnplacedItems = unplaced,
            ResultIdsByKind = filed.Select((id, i) => (Kind: $"{CandidateKind}{i + 1}", Id: id)).ToDictionary(f => f.Kind, f => f.Id, StringComparer.OrdinalIgnoreCase),
        };
    }

    private async Task<DocketingResult> ReadAsync(
        IntakeHarnessRequest request, IReadOnlyDictionary<string, IntakeHarnessResultReference> completedSteps, CancellationToken ct)
    {
        var found = completedSteps.TryGetValue(DocketingStaging.MatchStep, out var match) && match.Kind == DocketingStaging.MatchKind
            ? await DocketingStaging.ReadAsync(_staging, request.RunId, DocketingStaging.MatchStep, request.Subject, match.Reference, ct).ConfigureAwait(false)
            : null;
        return found is { Items.Count: > 0 } && request.Content.Count == 1 && request.Content[0].DocumentId == found.DocumentId
            ? found
            : throw new InvalidOperationException($"Intake run {request.RunId:D}: the docketing match of subject {request.Subject} does not hold up.");
    }

    private static IEnumerable<Guid> RightsOf(DocketingItem item) => item.RightId is { } right ? [right] : item.AmongRightIds ?? [];

    /// <summary>
    /// Why the item is left for a person, or null. What may not be used is taken out before anything else is said about the item. One right that is
    /// left of several is not taken: the match step read no Action for it.
    /// </summary>
    private static string? ReasonOf(DocketingItem item, IReadOnlySet<Guid> usable) => item switch
    {
        { RightId: { } right } => usable.Contains(right) ? item.Reason : DocketingReasons.RightNotFound,
        { AmongRightIds: { } among } => among.Count(usable.Contains) > 1 ? item.Reason : DocketingReasons.RightNotFound,
        _ => item.Reason,
    };

    private static CandidateSignal SignalOf(IntakeHarnessRequest request, DocketingResult found, DocketingItem item)
    {
        if (item is not { RightId: { } right, ActionTypeCode: { } code, Method: { } method, OfficeDate: { } officeDate } || found.FiledOn is not { } filedOn)
        {
            throw new InvalidOperationException($"Intake run {request.RunId:D}: item {item.Number} of the docketing match is not whole.");
        }

        IReadOnlyList<string> failed = officeDate > filedOn.AddDays(1) ? [OfficeNoticeProcessor.DateAfterReceiptCheck] : [];
        return new CandidateSignal
        {
            Source = new CandidateSource(CandidateChannel.Request, SourceOf(found.DocumentId), filedOn),
            RightId = right,
            RightMatch = RightMatch.Weak,
            Resolution = new CandidateResolution(code, method),
            OfficeDate = officeDate,
            Trust = item.Trust,
            FailedChecks = failed,
            SourceDocumentId = found.DocumentId,
        };
    }

    /// <summary>
    /// The candidate, and whether a person had decided it before this document came. One that this document made itself and a person has decided
    /// since is none of those: then the call is a repeat.
    /// </summary>
    private async Task<(Guid Id, bool IsDecided)> SubmitAsync(IntakeHarnessRequest request, CandidateSignal signal, CancellationToken ct)
    {
        var result = await _candidates.SubmitAsync(signal, ct).ConfigureAwait(false);
        if (result is not { State: IntakeState.Created or IntakeState.Merged or IntakeState.Unchanged, Candidate: { } candidate })
        {
            throw new InvalidOperationException($"Intake run {request.RunId:D}: a docket candidate was not stored ({result.Code}).");
        }

        var isOwn = candidate.Sources[0] is { Channel: CandidateChannel.Request } first && first.SignalRef == signal.Source.SignalRef;
        return (candidate.Id, candidate.IsTerminal && !isOwn);
    }
}
