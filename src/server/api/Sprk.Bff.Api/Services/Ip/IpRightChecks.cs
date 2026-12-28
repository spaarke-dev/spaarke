using Sprk.Bff.Api.Services.RecordCreation;

namespace Sprk.Bff.Api.Services.Ip;

/// <summary>
/// spaarke-ip-module-r1 task 021: the ONE ordered list of a right's IP checks, each as its create-path rule and its
/// caller-independent core. The create registers the rules (<c>RecordTableRules.Ip.cs</c>, then the reference-number allocator);
/// the key-field change runs the cores (<see cref="IpKeyFieldChange"/>). A check added here runs on both paths.
/// </summary>
/// <remarks>
/// <para>Order: the family first (a refusal names the most basic fault), then one parent (task 025, no read), then the identity derive, then the seams tasks 022 and 023
/// fill. Each pair names one check twice (its rule wraps its core through <see cref="IpRuleRow.Rule"/>), on one line.</para>
/// <para>Task 029b: the family, identity and classification cores here decide through the shared cores in <c>Spaarke.Dataverse.Ip</c>
/// (<c>IpFamilyRules</c>, <c>IpIdentityRules</c>, <c>IpClassification</c>), which onboarding's import runs too; their facts are read as
/// the caller by <see cref="IpRuleFactLoaders"/>, in the order and with the codes the rules had before the move.</para>
/// <para>A separate class, not a field of <see cref="IpRuleRow"/>: each rule's initialiser calls <see cref="IpRuleRow.Rule"/>, so a
/// list held there would read the rules while they are still being initialised.</para>
/// <para><b>Component justification (CLAUDE.md §11).</b> Existing: the right's entry in <c>RecordTableRules.Ip.cs</c>. Extension:
/// that entry holds rules, not cores, and the key-field change cannot run a rule (it needs a caller's pre-write row). Cost of doing
/// nothing: two hand-kept lists, so a check added to the create would silently not run on a key-field change.</para>
/// </remarks>
internal static class IpRightChecks
{
    /// <summary>The right's checks, in order: the create-path rule and the core it wraps.</summary>
    internal static readonly IReadOnlyList<(PreWriteRule Rule, IpRuleRow.Check Core)> All =
    [
        (IpFamilyInvariant.Rule, IpFamilyInvariant.CheckAsync),
        (IpLinkRules.ParentRule, IpLinkRules.CheckParentAsync),
        (IpIdentity.Rule, IpIdentity.DeriveAsync),
        (IpClassificationRules.Rule, IpClassificationRules.CheckAsync),
        (IpStatusRules.Rule, IpStatusRules.CheckAsync),
    ];
}
