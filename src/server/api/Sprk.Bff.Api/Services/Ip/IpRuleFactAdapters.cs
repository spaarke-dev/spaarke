using Spaarke.Dataverse.Invariants;
using Spaarke.Dataverse.Ip;
using Spaarke.Dataverse.Ip.Registration;
using Sprk.Bff.Api.Services.Dataverse;
using Sprk.Bff.Api.Services.RecordCreation;

namespace Sprk.Bff.Api.Services.Ip;

/// <summary>
/// spaarke-ip-module-r1 task 029f: the BFF's side of the IP fact loaders that moved to <c>Spaarke.Dataverse</c>
/// (<see cref="IpRuleFactLoaders"/>): the seams the loaders read through, adapted from the BFF's reader types, and the pre-write
/// results of a core's finding (which need the BFF's <see cref="PreWriteResult"/>). The adapters only re-type a delegate: the call, its
/// arguments and its order are the BFF's reader's, so the reads and the refusal codes are the ones the rules made before the move.
/// </summary>
/// <remarks>
/// <b>Component justification (CLAUDE.md §11).</b> Existing: the loaders (moved) and <c>PreWriteResult</c>. Extension: a delegate
/// type cannot convert to another with the same shape, and the shared library cannot name <c>PreWriteResult</c>, so these few members
/// stay here. Cost of doing nothing: every rule that runs a core would repeat the re-typing and the finding-to-result switch.
/// ADR-010: a static class; no DI registration. ADR-015: nothing here logs.
/// </remarks>
internal static class IpRuleFactAdapters
{
    // The contexts the BFF's own runs hand the loaders; none of them reads it (the moved loaders build no principal, task 029f).
    private static readonly InvariantWriteContext WritePath =
        new(new InvariantPrincipal.SystemPrincipal("ip-write-path"), correlationId: null);

    private static readonly InvariantWriteContext AppOnly =
        new(new InvariantPrincipal.SystemPrincipal("ip-numbering"), correlationId: null);

    /// <summary>The check's reader as the loaders' seam (<c>null</c> stays no reader, so a check that needs one fails closed).</summary>
    internal static IpRecordLookup? ToShared(this InvoiceFamilyCoreRecordGuard.RecordLookup? read) =>
        read is null ? null : new IpRecordLookup(read.Invoke);

    /// <summary>The class-row sibling reader as the loaders' seam.</summary>
    internal static IpClassDesignSiblings? ToShared(this IpClassDesignRules.Siblings? siblings) =>
        siblings is null ? null : new IpClassDesignSiblings(siblings.Invoke);

    /// <summary>The loaders of a BFF check: read as the caller through <paramref name="read"/>, one key at a time, in the order the core asks.</summary>
    /// <param name="storedType">Whether a parent the caller opened without a filing type has one stored
    /// (<see cref="IpInternationalFilingDateRule.StoredTypeReads"/>). <c>null</c>: nobody can say, so such a parent is one the caller can't open.</param>
    internal static IpRuleFactLoaders Loaders(
        InvoiceFamilyCoreRecordGuard.RecordLookup? read, IpFilingTypeReader.FilingTypeSiblings? siblings,
        IpClassDesignRules.Siblings? classRows = null, IpFilingTypeReader.StoredFilingType? storedType = null) =>
        new(read.ToShared(), siblings, classRows.ToShared(), WritePath, storedType ?? NotKnown);

    /// <summary>The answer without anyone to ask: whether a filing type is stored is not known.</summary>
    internal static readonly IpFilingTypeReader.StoredFilingType NotKnown = (_, _) => Task.FromResult<bool?>(null);

    /// <summary>The numbering loaders of a BFF write: the app-only reads, and "now" for the clock fact.</summary>
    internal static IpNumberingFactLoaders NumberingLoaders(IpNumberReads reads, DateTimeOffset now) => new(reads, now, AppOnly);

    /// <summary>The pre-write result of a decided step (today's refusals: not-found, undecided or refused, with the core's code).</summary>
    internal static PreWriteResult ToResult(IpRuleStep step) => step switch
    {
        IpRuleStep.Decided decided => ToResult(decided.Finding),
        _ => throw new InvalidOperationException($"An IP rule core ended at {step.GetType().Name}, not at a decision."),
    };

    /// <summary>The pre-write result of <paramref name="finding"/> (<c>null</c> admits).</summary>
    internal static PreWriteResult ToResult(IpFinding? finding) =>
        ToRefusal(finding) is { } refusal ? PreWriteResult.Refuse(refusal) : PreWriteResult.Admit;

    /// <summary>The pre-write refusal of <paramref name="finding"/>; <c>null</c> when there is none.</summary>
    internal static PreWriteRefusal? ToRefusal(IpFinding? finding) => finding switch
    {
        null => null,
        { Kind: IpFindingKind.NotFound } => PreWriteRefusal.NotFound(),
        { Kind: IpFindingKind.Undecided } => PreWriteRefusal.Undecided(finding.Code, finding.Detail),
        _ => PreWriteRefusal.Refused(finding.Code, finding.Detail),
    };
}
