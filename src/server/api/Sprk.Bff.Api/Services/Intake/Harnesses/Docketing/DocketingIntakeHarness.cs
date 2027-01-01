namespace Sprk.Bff.Api.Services.Intake.Harnesses.Docketing;

/// <summary>
/// spaarke-rules-engine-r1 task 511: the harness of docketing requests, an associate's report or a client's instruction. It matches each document
/// to the IP rights it names and files docket candidates; a person confirms every one.
/// </summary>
internal sealed class DocketingIntakeHarness : IIntakeHarness
{
    internal const string HarnessKey = "docketing";

    private static readonly HashSet<string> Letters = new(StringComparer.OrdinalIgnoreCase) { ".pdf", ".docx", ".doc", ".txt", ".html", ".eml", ".msg" };

    /// <summary>The files a letter comes in, all of which the text reader reads. A picture is none: in an email it is mostly part of a signature.</summary>
    internal static bool IsReviewableFileName(string? fileName) => Letters.Contains(Path.GetExtension(fileName) ?? string.Empty);

    private readonly DocketingMatchStep _match;
    private readonly DocketingPersistStep _persist;

    public DocketingIntakeHarness(DocketingMatchStep match, DocketingPersistStep persist)
    {
        _match = match ?? throw new ArgumentNullException(nameof(match));
        _persist = persist ?? throw new ArgumentNullException(nameof(persist));
    }

    public string Key => HarnessKey;

    public bool CanHandle(IntakeHarnessRoute route) => string.Equals(route.RequestType, HarnessKey, StringComparison.OrdinalIgnoreCase);

    public IReadOnlyList<IntakeHarnessStep> Steps { get; } = [new(DocketingStaging.MatchStep, IntakeHarnessStage.Analyse)];

    public Task<IntakeHarnessStepOutcome> RunStepAsync(
        IntakeHarnessStep step,
        IntakeHarnessRequest request,
        IReadOnlyDictionary<string, IntakeHarnessResultReference> completedSteps,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(step);
        return step.Name == DocketingStaging.MatchStep
            ? _match.RunAsync(request, cancellationToken)
            : Task.FromResult(IntakeHarnessStepOutcome.Held(IntakeRunCodes.HarnessContract));
    }

    public Task<IntakeHarnessPersistResult> PersistAsync(
        IntakeHarnessRequest request,
        IReadOnlyDictionary<string, IntakeHarnessResultReference> completedSteps,
        CancellationToken cancellationToken) => _persist.RunAsync(request, completedSteps, cancellationToken);
}
