using NodaTime;
using EngineFacts = Spaarke.Rules.Evaluation.FactSnapshot;

namespace Sprk.Bff.Api.Services.Rules.Facts;

/// <summary>Where a snapshot's facts were read from.</summary>
public enum FactSource
{
    /// <summary>The golden fixtures (<c>content/docketing/golden/facts/</c>).</summary>
    Fixture,

    /// <summary>The IP module's facts service (IP task 061).</summary>
    Ip,

    /// <summary>
    /// The development-only synthetic IP portfolio embedded in the BFF (<see cref="SyntheticPortfolio"/>): plainly fake rights, served only
    /// where <c>Rules:Facts:SyntheticPortfolio</c> is enabled and allowlists this BFF's Dataverse environment. Never real data.
    /// </summary>
    Synthetic,
}

/// <summary>
/// What a null fact means. The contract (section 0.1) says "unknown or does not apply" with one value, <c>null</c>, and cannot tell the two
/// apart (rules engine alignment note, gap G-1, open with the IP session). The reader is therefore conservative: only where the contract
/// itself says a fact does not apply to this right is the null <see cref="NotApplicable"/>; every other null is <see cref="Unknown"/>, so a
/// rule that needs it reports "cannot evaluate" instead of reading it as "does not apply".
/// </summary>
public enum NullFactMeaning
{
    /// <summary>The contract does not say the fact is absent by design: unknown, not yet recorded, or the contract cannot say.</summary>
    Unknown,

    /// <summary>The contract says the fact does not apply to this right (a type-specific fact of another IP type, a closed reason on a right that is not closed).</summary>
    NotApplicable,
}

/// <summary>One fact that was read and is null. A name and a meaning only, never a value (ADR-015).</summary>
/// <param name="Name">The engine fact name (<c>asset.dates.filing</c>).</param>
/// <param name="Meaning">What the null means.</param>
public sealed record NullFact(string Name, NullFactMeaning Meaning);

/// <summary>
/// The facts of one right for one evaluation (spec FR-03): the engine's <see cref="Facts"/> plus what the evaluation needs to say about
/// them. Immutable. A fact the source reported null is held as a null fact and listed in <see cref="NullFacts"/>; it is never replaced
/// by a default value (no filing date of "today", no zero, no empty text).
/// </summary>
public sealed class FactSnapshot
{
    /// <summary>The right.</summary>
    public required Guid RightId { get; init; }

    /// <summary>The right's family (<c>family.id</c>), or null when the source gave none.</summary>
    public Guid? FamilyId { get; init; }

    /// <summary>The contract version of the source document (<c>1.2.0</c>, <c>1.3.0</c>).</summary>
    public required string ContractVersion { get; init; }

    /// <summary>The reference release the source used (filing types, stages, closed reasons, link types), or null.</summary>
    public string? ReferenceRelease { get; init; }

    /// <summary>The snapshot instant: the request's as-of, an input. Not the source document's own <c>asOf</c> and never a clock reading.</summary>
    public required Instant AsOf { get; init; }

    /// <summary>The source Action's id, when the request named one.</summary>
    public string? ActionId { get; init; }

    /// <summary>Where the facts came from.</summary>
    public required FactSource Source { get; init; }

    /// <summary>The engine facts (<c>asset.*</c>) and the right's claimed priority links, ready for <c>EvaluationContext.Facts</c>.</summary>
    public required EngineFacts Facts { get; init; }

    /// <summary>Every fact the source reported as null, with its meaning. Names only. Ordinal order.</summary>
    public required IReadOnlyList<NullFact> NullFacts { get; init; }

    /// <summary>The names of the null facts whose meaning is <see cref="NullFactMeaning.Unknown"/>: what the run reports as unknown.</summary>
    public IEnumerable<string> UnknownFacts => NullFacts.Where(f => f.Meaning == NullFactMeaning.Unknown).Select(f => f.Name);
}
