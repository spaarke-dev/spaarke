using System.Text.Json;
using Spaarke.Dataverse.Invariants;
using Spaarke.Dataverse.Ip;
using Sprk.Bff.Api.Infrastructure.Dataverse;
using Sprk.Bff.Api.Services.Dataverse;

namespace Sprk.Bff.Api.Services.Ip;

/// <summary>The reads a registry host gives the IP fact loaders (task 029e). Each is the host's identity's own reading.</summary>
/// <param name="Records">One record by id (filing types, offices, stages, closed reasons, link types, rights).</param>
/// <param name="Siblings">The filing types sharing a generic filing type's IP type, route and kind.</param>
/// <param name="Links">The type codes of a right's stored links.</param>
/// <param name="Parties">The stored inventor links of a right or family.</param>
/// <param name="Numbers">The numbering reads (settings, sequences, held numbers).</param>
/// <param name="Now">"Now" for the clock fact (design-4043 §12 decision 3).</param>
internal sealed record IpInvariantReads(
    InvoiceFamilyCoreRecordGuard.RecordLookup Records,
    IpFilingTypeReader.FilingTypeSiblings Siblings,
    IpRuleFactLoaders.LinkCodesReader Links,
    IpPartyRules.PartySiblings Parties,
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
/// <para><b>Completeness.</b> <c>IpInvariantRegistrationTests</c> pins that the loaders and the host-supplied kinds together cover every
/// fact kind the IP entries can ask for, exactly once each, so a host that registers these never leaves an IP fact unloaded (which the
/// cores would refuse as undecided for every row).</para>
/// <para><b>Component justification (CLAUDE.md §11).</b> Existing: <see cref="IpRuleFactLoaders"/> and <see cref="IpNumberingFactLoaders"/>,
/// each built per BFF write path with only the loaders that path asks. Extension: they are extended (the two set-rule loaders) and
/// composed here rather than duplicated. Cost of doing nothing: a host would assemble the IP loaders by hand, and the two set rules
/// (required links, inventor order) would have no BFF loader at all, so every imported right with a required link and every ordered
/// inventor link would be refused undecided.</para>
/// </remarks>
internal static class IpInvariantRegistration
{
    /// <summary>The IP entries, in the single path's pipeline order.</summary>
    internal static IReadOnlyList<InvariantEntry> Entries => IpInvariants.Entries;

    /// <summary>The fact kinds only the host can load: the rows its batch stages, and its batch's state.</summary>
    internal static IReadOnlyList<ReferenceFactKind> HostSuppliedKinds { get; } =
        [IpRuleFacts.StagedLinkTypes, IpRuleFacts.StagedInventorOrders, IpRuleFacts.ImportBatch];

    /// <summary>A loader for every IP fact kind but <see cref="HostSuppliedKinds"/>, reading through <paramref name="reads"/>.</summary>
    internal static IReadOnlyList<IReferenceFactLoader> Loaders(IpInvariantReads reads)
    {
        ArgumentNullException.ThrowIfNull(reads);
        return
        [
            .. new IpRuleFactLoaders(reads.Records, reads.Siblings, reads.Links, reads.Parties).Loaders,
            .. new IpNumberingFactLoaders(reads.Numbers, reads.Now).Loaders,
        ];
    }

    /// <summary>
    /// <see cref="IpRuleFactLoaders.LinkCodesReader"/> through <paramref name="user"/>: one query of the links FROM the right, with
    /// each link type's code (the query the key-field change reads, <c>IpKeyFieldChange</c>). A failed, malformed or paged answer is
    /// <c>null</c>, so the required-link core that asked refuses undecided.
    /// </summary>
    internal static IpRuleFactLoaders.LinkCodesReader LinkCodes(IDataverseUserClient user)
    {
        ArgumentNullException.ThrowIfNull(user);
        return async (rightId, ct) =>
        {
            var answer = await user.GetAsync(
                    $"{IpLinkChange.LinkEntitySet}?$select=_{IpLinks.LinkTypeColumn}_value" +
                    $"&$expand=sprk_LinkTypeId($select={IpLinks.LinkTypeCodeColumn})&$filter=_{IpLinks.FromRightColumn}_value eq {rightId:D}", ct)
                .ConfigureAwait(false);
            if (!answer.IsSuccess
                || answer.Body is not { ValueKind: JsonValueKind.Object } payload
                || !payload.TryGetProperty("value", out var rows) || rows.ValueKind != JsonValueKind.Array
                || payload.TryGetProperty("@odata.nextLink", out _))
            {
                return null;
            }

            var codes = new List<string>();
            foreach (var row in rows.EnumerateArray())
            {
                if (row.ValueKind != JsonValueKind.Object)
                    return null;
                if (row.TryGetProperty("sprk_LinkTypeId", out var type) && type.ValueKind == JsonValueKind.Object
                    && type.TryGetProperty(IpLinks.LinkTypeCodeColumn, out var code) && code.ValueKind == JsonValueKind.String
                    && code.GetString() is { } text)
                {
                    codes.Add(text);
                }
            }

            return codes;
        };
    }
}
