using Spaarke.Dataverse.Invariants;
using Spaarke.Dataverse.Ip;
using Sprk.Bff.Api.Services.Dataverse;

namespace Sprk.Bff.Api.Services.Ip;

/// <summary>The reads a registry host gives the IP fact loaders (task 029e). Each is the host's identity's own reading.</summary>
/// <param name="Records">One record by id (filing types, offices, stages, closed reasons, link types), in the BFF reader's convention.</param>
/// <param name="Siblings">The filing types sharing a generic filing type's IP type, route and kind.</param>
/// <param name="Numbers">The numbering reads; its query function also serves the set loaders (<see cref="IpRegistrySetLoaders"/>).</param>
/// <param name="Now">"Now" for the clock fact (design-4043 §12 decision 3).</param>
internal sealed record IpInvariantReads(
    InvoiceFamilyCoreRecordGuard.RecordLookup Records,
    IpFilingTypeReader.FilingTypeSiblings Siblings,
    IpNumberReads Numbers,
    DateTimeOffset Now);

/// <summary>
/// spaarke-ip-module-r1 task 029e (DEF-24, #4043; onboarding contract §2.4, #4078): what the IP module hands a registry host
/// (onboarding's <c>RecordInvariantRegistry</c>, its task 015, and the IP import writer, its task 070): the IP entries in pipeline order
/// (<see cref="IpInvariants.Entries"/>), a loader for every IP fact kind the BFF can read (<see cref="Loaders"/>), and the kinds only the
/// host can supply (<see cref="HostSuppliedKinds"/>: the rows its batch stages, and its batch's release state).
/// </summary>
/// <remarks>
/// <para><b>Consumes the principal, never builds it.</b> Nothing here constructs an <see cref="InvariantPrincipal"/>; the
/// <see cref="InvariantPrincipal.Migration"/> principal is built only by onboarding's import job from a batch the server recorded
/// (uac-r2 condition, 2026-12-10; <c>IpMigrationPrincipalGuardTests</c> pins that no IP route or MCP handler constructs it).</para>
/// <para><b>Staged from-rights (review K4).</b> <see cref="IpRuleFacts.RightIpType"/> is read from stored rights only. A host that checks
/// links before their from-rights land merges its staged rights' IP types into that fact itself; otherwise such a link is refused not
/// found (fails closed).</para>
/// <para><b>Completeness.</b> <c>IpInvariantRegistrationTests</c> pins that the loaders and the host-supplied kinds together cover every
/// fact kind the IP entries can ask for, exactly once each, so a host that registers these never leaves an IP fact unloaded (which the
/// cores would refuse as undecided for every row).</para>
/// <para><b>Component justification (CLAUDE.md §11).</b> Existing: <see cref="IpRuleFactLoaders"/> and <see cref="IpNumberingFactLoaders"/>,
/// each built per BFF write path and reading one key at a time. Extension: they are composed here as they are, except the kinds whose
/// keys grow with a chunk (a right's IP type, its stored links, its stored inventor links, and for task 051 a right with its office and its stored class rows or design items), which <see cref="IpRegistrySetLoaders"/>
/// reads in set queries (review F3). Cost of doing nothing: a host would assemble the IP loaders by hand, and the two set rules
/// (required links, inventor order) would have no loader at all, so every imported right with a required link and every ordered
/// inventor link would be refused undecided.</para>
/// </remarks>
internal static class IpInvariantRegistration
{
    /// <summary>The IP entries, in the single path's pipeline order.</summary>
    internal static IReadOnlyList<InvariantEntry> Entries => IpInvariants.Entries;

    /// <summary>The fact kinds only the host can load: the rows its batch stages, and its batch's state.</summary>
    internal static IReadOnlyList<ReferenceFactKind> HostSuppliedKinds { get; } =
        [IpRuleFacts.StagedLinkTypes, IpRuleFacts.StagedInventorOrders, IpRuleFacts.StagedClassDesignRows, IpRuleFacts.ImportBatch];

    /// <summary>A loader for every IP fact kind but <see cref="HostSuppliedKinds"/>, reading through <paramref name="reads"/>.</summary>
    internal static IReadOnlyList<IReferenceFactLoader> Loaders(IpInvariantReads reads)
    {
        ArgumentNullException.ThrowIfNull(reads);
        var sets = IpRegistrySetLoaders.For(reads.Numbers.Query);
        var setKinds = sets.Select(l => l.Kind).ToHashSet();
        return
        [
            .. new IpRuleFactLoaders(reads.Records, reads.Siblings).Loaders.Where(l => !setKinds.Contains(l.Kind)),
            .. sets,
            .. new IpNumberingFactLoaders(reads.Numbers, reads.Now).Loaders,
        ];
    }
}
