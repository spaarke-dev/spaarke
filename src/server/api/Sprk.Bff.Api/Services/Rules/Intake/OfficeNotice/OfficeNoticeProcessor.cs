using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Spaarke.Rules.Model;
using Sprk.Bff.Api.Services.Communication.Models;
using Sprk.Bff.Api.Services.Rules.Intake.Gate;
using Sprk.Bff.Api.Services.Rules.Store;

namespace Sprk.Bff.Api.Services.Rules.Intake.OfficeNotice;

/// <summary>Reads the release in force (the rules store, scoped). A delegate so the processor is testable without a store and adds no interface.</summary>
internal delegate Task<RuleStoreLoad> OfficeReleaseLoad(CancellationToken ct);

/// <summary>One email to process: the envelope, its signal reference (the communication id) and the stored email document, when there is one.</summary>
internal sealed record OfficeNoticeInput(NormalizedMessage Message, string SignalRef, Guid? SourceDocumentId = null);

internal enum OfficeNoticeOutcomeKind
{
    /// <summary>The flag is off: nothing was read, nothing was written.</summary>
    Disabled,

    /// <summary>Not an office notice, a report or an instruction: the ordinary association ladder carries on.</summary>
    NotAnOfficeNotice,

    /// <summary>A foreign associate's report or a client instruction: for the docketing intake harness (task 511), not an office event.</summary>
    RoutedToIntake,

    /// <summary>An office notice the signal map could not place on an Action type: for the AI interpreter (task 508).</summary>
    Unclassified,

    /// <summary>An office notice, or an email not read to the end in time (it may be one), that cannot become a candidate yet, with the reason in <see cref="OfficeNoticeOutcome.Code"/>: for the red queue and the unmapped-signals list (task 115).</summary>
    Unresolved,

    /// <summary>A yellow or red candidate was created, merged into one that exists, or already existed.</summary>
    Candidate,

    /// <summary>The release could not be read or the candidate store refused or failed: nothing was recorded, the channel retries.</summary>
    Unavailable,
}

internal sealed record OfficeNoticeOutcome(
    OfficeNoticeOutcomeKind Kind,
    string Code,
    DocketIntakeRequestType? RequestType = null,
    IntakeResult? Intake = null,
    IReadOnlyList<string>? AlternativeEntryIds = null,
    IReadOnlyList<Guid>? AlternativeRightIds = null);

/// <summary>
/// spaarke-rules-engine-r1 task 505 (FR-31; design 9.1): the whole office-email path in one place. It reads the release in force, lets
/// <see cref="OfficeNoticeDetector"/> recognise the email, matches the asset with <see cref="AssetMatcher"/> and hands a
/// <see cref="CandidateSignal"/> to <see cref="CandidateIntake"/> (task 500), which grades it (yellow at most, never green) and stores it.
/// </summary>
/// <remarks>
/// <para><b>Nothing is guessed.</b> A notice with no right, with two rights, with an ambiguous signal-map answer, or with no readable office
/// date is an <see cref="OfficeNoticeOutcomeKind.Unresolved"/> outcome with its reason and the ids it tied between: it is never given a right, a
/// date or an Action type it did not earn. The candidate contract (task 500) requires a right, an Action code and a date, so an unresolved
/// notice has no stored home yet (task 500 notes, open item 5): the caller keeps the email in the ordinary ladder and the outcome is logged.</para>
/// <para><b>A time-out goes to a person, it is not retried here.</b> No caller can retry yet (see the call site), and a text that always runs out
/// of time would be retried for ever. So the outcome is final and defined: <see cref="OfficeNoticeOutcomeKind.Unclassified"/> for an office's own
/// mail, <see cref="OfficeNoticeOutcomeKind.Unresolved"/> for any other, both with <see cref="OfficeNoticeDetector.TimedOutCode"/>.</para>
/// <para><b>The call site.</b> Nothing in the inbound pipeline calls this yet: the pipeline files are shared with intake-pipeline-r1 and PR #3907
/// (task 505 notes name the one call that wires it).</para>
/// <para>ADR-015: logs carry codes, ids and counts, never a number, a title or a body. ADR-002: this class writes no Dataverse row itself; the
/// candidate store (task 500b) owns the write.</para>
/// </remarks>
internal sealed class OfficeNoticeProcessor
{
    internal const string DateAfterReceiptCheck = "rules.office.date_after_receipt";

    private readonly OfficeNoticeDetector _detector;
    private readonly AssetMatcher _assets;
    private readonly CandidateIntake _intake;
    private readonly OfficeSignalMapSource _maps;
    private readonly OfficeReleaseLoad _load;
    private readonly IOptions<OfficeNoticeOptions> _options;
    private readonly TimeProvider _time;
    private readonly ILogger<OfficeNoticeProcessor> _logger;

    public OfficeNoticeProcessor(
        OfficeNoticeDetector detector,
        AssetMatcher assets,
        CandidateIntake intake,
        OfficeSignalMapSource maps,
        OfficeReleaseLoad load,
        IOptions<OfficeNoticeOptions> options,
        TimeProvider time,
        ILogger<OfficeNoticeProcessor> logger)
    {
        _detector = detector ?? throw new ArgumentNullException(nameof(detector));
        _assets = assets ?? throw new ArgumentNullException(nameof(assets));
        _intake = intake ?? throw new ArgumentNullException(nameof(intake));
        _maps = maps ?? throw new ArgumentNullException(nameof(maps));
        _load = load ?? throw new ArgumentNullException(nameof(load));
        _options = options ?? throw new ArgumentNullException(nameof(options));
        _time = time ?? throw new ArgumentNullException(nameof(time));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
    }

    internal async Task<OfficeNoticeOutcome> ProcessAsync(OfficeNoticeInput input, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(input);
        if (!_options.Value.Enabled)
        {
            return new OfficeNoticeOutcome(OfficeNoticeOutcomeKind.Disabled, "rules.office.disabled");
        }

        if (input.Message.Direction != CommunicationDirection.Incoming)
        {
            return new OfficeNoticeOutcome(OfficeNoticeOutcomeKind.NotAnOfficeNotice, "rules.office.outgoing");
        }

        if (!DocketCandidate.IsWellFormedRef(input.SignalRef))
        {
            return new OfficeNoticeOutcome(OfficeNoticeOutcomeKind.Unresolved, GateCodes.CandidateInvalid);
        }

        var resolver = await LoadResolverAsync(ct).ConfigureAwait(false);
        if (resolver is null)
        {
            return new OfficeNoticeOutcome(OfficeNoticeOutcomeKind.Unavailable, "rules.office.release_unavailable");
        }

        var recognition = _detector.Recognise(input.Message, resolver);
        if (recognition.Code == OfficeNoticeDetector.TimedOutCode)
        {
            _logger.LogWarning("[RULES-OFFICE] communication {SignalRef} was not read in time ({Code}, {Kind}).", input.SignalRef, recognition.Code, recognition.Kind);
        }

        switch (recognition.Kind)
        {
            case OfficeNoticeKind.NotOffice:
                return new OfficeNoticeOutcome(OfficeNoticeOutcomeKind.NotAnOfficeNotice, recognition.Code);
            case OfficeNoticeKind.RoutedToIntake:
                _logger.LogInformation("[RULES-OFFICE] communication {SignalRef} routed to the docketing intake harness ({RequestType}).", input.SignalRef, recognition.RequestType);
                return new OfficeNoticeOutcome(OfficeNoticeOutcomeKind.RoutedToIntake, recognition.Code, recognition.RequestType);
            case OfficeNoticeKind.OfficeNoticeUnclassified:
                return new OfficeNoticeOutcome(OfficeNoticeOutcomeKind.Unclassified, recognition.Code);
            case OfficeNoticeKind.Undetermined:
                return new OfficeNoticeOutcome(OfficeNoticeOutcomeKind.Unresolved, recognition.Code);
        }

        return await RecordAsync(input, recognition, ct).ConfigureAwait(false);
    }

    private async Task<Spaarke.Rules.SignalMap.SignalMapResolver?> LoadResolverAsync(CancellationToken ct)
    {
        try
        {
            return _maps.Publish(await _load(ct).ConfigureAwait(false));
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // Keep what is held (a failed read is not a withdrawn release); the type only, never the message.
            _logger.LogWarning("[RULES-OFFICE] the release could not be read ({ExceptionType}).", ex.GetType().Name);
            return _maps.Current;
        }
    }

    private async Task<OfficeNoticeOutcome> RecordAsync(OfficeNoticeInput input, OfficeNoticeRecognition recognition, CancellationToken ct)
    {
        var resolution = recognition.Resolution!;
        var entry = resolution.Entry!;

        if (resolution.IsAmbiguous)
        {
            return new OfficeNoticeOutcome(OfficeNoticeOutcomeKind.Unresolved, "rules.office.signal_ambiguous", AlternativeEntryIds: resolution.AlternativeEntryIds);
        }

        if (recognition.OfficeDate is not { } officeDate)
        {
            return new OfficeNoticeOutcome(OfficeNoticeOutcomeKind.Unresolved, "rules.office.date_" + (recognition.DateProblem ?? "missing"));
        }

        var asset = await _assets.MatchAsync(input.Message, recognition.Numbers, recognition.Office!, input.SignalRef, ct).ConfigureAwait(false);
        if (asset.State != AssetMatchState.Matched || asset.RightId is not { } rightId)
        {
            return new OfficeNoticeOutcome(OfficeNoticeOutcomeKind.Unresolved, asset.Code, AlternativeRightIds: asset.RightIds);
        }

        var receivedOn = DateOnly.FromDateTime((input.Message.SentAt ?? _time.GetUtcNow()).UtcDateTime);
        IReadOnlyList<string> failed = officeDate > receivedOn.AddDays(1) ? [DateAfterReceiptCheck] : [];

        var signal = new CandidateSignal
        {
            Source = new CandidateSource(CandidateChannel.Email, input.SignalRef, receivedOn),
            RightId = rightId,
            RightMatch = asset.Match,
            Resolution = new CandidateResolution(entry.ActionTypeCode, recognition.Method ?? ResolutionMethod.Title),
            OfficeDate = officeDate,
            Trust = resolution.Trust,
            FailedChecks = failed,
            Facts = recognition.Numbers.Select(n => new ExtractedFact("assetNumber", n.PrintedNumber)).ToList(),
            SourceDocumentId = input.SourceDocumentId,
        };

        var result = await _intake.SubmitAsync(signal, ct).ConfigureAwait(false);
        return result.State is IntakeState.Created or IntakeState.Merged or IntakeState.Unchanged
            ? new OfficeNoticeOutcome(OfficeNoticeOutcomeKind.Candidate, "rules.office.candidate_" + result.State.ToString().ToLowerInvariant(), Intake: result)
            : new OfficeNoticeOutcome(OfficeNoticeOutcomeKind.Unavailable, result.Code ?? GateCodes.Unavailable, Intake: result);
    }
}
