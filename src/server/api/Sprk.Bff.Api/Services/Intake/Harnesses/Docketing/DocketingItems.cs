using Spaarke.Rules.Model;
using Sprk.Bff.Api.Services.Rules.Intake.Gate;

namespace Sprk.Bff.Api.Services.Intake.Harnesses.Docketing;

// spaarke-rules-engine-r1 task 511: what the docketing match step stages. Ids, codes and dates only, never text,
// a number or a reference.

/// <summary>Those of <paramref name="rightIds"/> that may be used. A right that may not be named here is treated as not found. A fault throws.</summary>
internal delegate Task<IReadOnlySet<Guid>> UsableRights(IReadOnlyCollection<Guid> rightIds, CancellationToken ct);

/// <summary>Whether this environment's Secure Record setup can be told (<c>OrdinaryRightCheck.SecureTeamAsync</c>).</summary>
internal delegate Task<bool> SecureSetupIsKnown(CancellationToken ct);

/// <summary>Whether an empty column that protects a right means that nothing is set (<see cref="DocketingAccess.ProtectionIsReadableAsync"/>).</summary>
internal delegate Task<bool> ProtectionIsReadable(CancellationToken ct);

/// <summary>Whether docket candidates are stored in this environment (<c>Rules:DocketCandidates:Enabled</c>).</summary>
internal delegate bool CandidatesAreStored();

/// <summary>Why an item is left for a person (closed set).</summary>
internal static class DocketingReasons
{
    internal const string RightNotFound = IntakeUnplacedReasons.RightNotFound;
    internal const string RightAmbiguous = IntakeUnplacedReasons.RightAmbiguous;
    internal const string ActionUnresolved = IntakeUnplacedReasons.ActionUnresolved;
    internal const string NoOfficeDate = IntakeUnplacedReasons.NoOfficeDate;

    /// <summary>
    /// A code the run is held with, not an item: the settings name a Secure Record business unit or team that this environment does not have,
    /// so whether a right is ordinary cannot be told until an administrator has set it up.
    /// </summary>
    internal const string SecureSetupUnknown = "docketing.secure_record_setup_unknown";

    /// <summary>A code the run is held with, not an item: docket candidates are not stored in this environment.</summary>
    internal const string CandidatesOff = "docketing.candidates_off";

    /// <summary>Set by the persist step.</summary>
    internal const string AlreadyDecided = IntakeUnplacedReasons.AlreadyDecided;

    /// <summary>The document was not read to the end, or its text could not be read at all. Always the last item.</summary>
    internal const string NotReadWhole = IntakeUnplacedReasons.NotReadWhole;
}

/// <summary>One IP right the document is about, or one naming of a right that needs a person. Numbered from 1.</summary>
internal sealed record DocketingItem
{
    public required int Number { get; init; }

    /// <summary>One of <see cref="DocketingReasons"/>; null when the item has its right, Action and office date.</summary>
    public string? Reason { get; init; }

    public Guid? RightId { get; init; }

    /// <summary>For <see cref="DocketingReasons.RightAmbiguous"/>: the rights it can be, which the persist step asks again. Null for every other item.</summary>
    public IReadOnlyList<Guid>? AmongRightIds { get; init; }

    /// <summary>
    /// Never exact: a letter can name another right in a way no reading finds, so a person always compares the right with the document.
    /// </summary>
    public RightMatch? RightMatch => RightId is null ? null : Rules.Intake.Gate.RightMatch.Weak;

    /// <summary>The office of the right (ST.3 code).</summary>
    public string? Office { get; init; }

    public string? ActionTypeCode { get; init; }

    public ResolutionMethod? Method { get; init; }

    /// <summary>The trust of the signal-map placing.</summary>
    public SignalMapTrust? Trust { get; init; }

    public DateOnly? OfficeDate { get; init; }
}

/// <summary>The staged result of the match step.</summary>
/// <param name="Version">The shape.</param>
/// <param name="DocumentId">The document.</param>
/// <param name="FiledOn">The day (UTC) the document was filed here. It picks the signal map in force; it is not the date of receipt.</param>
/// <param name="Items">What the document names.</param>
internal sealed record DocketingResult(int Version, Guid DocumentId, DateOnly? FiledOn, IReadOnlyList<DocketingItem> Items)
{
    internal const int CurrentVersion = 1;

    /// <summary>The most items of one document, without the one that says it was not read to the end.</summary>
    internal const int MaxItems = 24;
}
