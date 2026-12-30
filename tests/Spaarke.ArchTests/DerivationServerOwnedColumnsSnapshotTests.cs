using System.Collections.Frozen;
using System.Reflection;
using Spaarke.Dataverse.Invariants;
using Spaarke.Dataverse.Ip.Registration;
using Xunit;

namespace Spaarke.ArchTests;

/// <summary>
/// uac-r2 pass 2 condition b on spaarke-data-onboarding-r1 task 015 step 4 (slice 4a): every server-owned column a bulk-path
/// derivation declares it writes (<see cref="IRowDerivation.DerivesServerOwnedColumns"/>) is pinned here, as (derivation type,
/// table, declared column) triples, together with every production type that implements <see cref="IRowDerivation"/>. A
/// declaration lets a derivation set a column the payload may never name, so each one is reviewed by uac-r2 before it lands.
/// </summary>
/// <remarks>
/// <para><b>What is read.</b> The production types are those of the assemblies <see cref="EventWriterOnlyColumnsRefusalOnlyGuardTests.ProductionAssemblies"/>
/// lists (the BFF, the onboarding job and their <c>Spaarke.</c> / <c>Sprk.</c> referenced-assembly closure, pinned by name there). The triples come from the production registrations, <see cref="RecordInvariants.Entries"/> and
/// <see cref="IpInvariantRegistration.Entries"/> (the IP module's): a derivation is registered per table, and the registration is
/// what scopes its declaration (the registry reads only the declarations of the table it evaluates). The shared derivations are the
/// core ancestor stamp (data-onboarding task 015 slice 4d-2), which declares no column, the inherited Access Permission (slice 4d-3)
/// and the mapping from the filing parent (slice 4d-4), which declares none. The IP module has five: <c>IpIdentityDerivation</c>,
/// <c>IpLinkDerivation</c> and <c>IpInternationalFilingDateDerivation</c> (a filing date the row does not give) declare nothing, the reference-number and status derivations declare the writer-only columns they
/// propose (uac-r2, 2026-12-17).</para>
/// <para><b>Snapshot.</b> Each list must equal its literal expected list exactly, so a new derivation, a new registration or a
/// new declared column fails until uac-r2 reviews it and the literal is updated. Enforced by: this ArchTest (CLAUDE.md §16
/// ladder), with must-fire controls over a compiled fixture.</para>
/// </remarks>
public sealed class DerivationServerOwnedColumnsSnapshotTests
{
    private const string ReviewMessage = "a change to this snapshot needs uac-r2 review";

    /// <summary>The production types that implement <see cref="IRowDerivation"/>, by full name: the shared ones and the IP module's five.</summary>
    private static readonly string[] ExpectedDerivationTypes =
    [
        "Spaarke.Dataverse.Invariants.CoreAncestorStampDerivation",
        "Spaarke.Dataverse.Invariants.FieldMappingFromFilingParentDerivation",
        "Spaarke.Dataverse.Invariants.InheritedAccessPermissionDerivation",
        "Spaarke.Dataverse.Ip.IpIdentityDerivation",
        "Spaarke.Dataverse.Ip.IpInternationalFilingDateDerivation",
        "Spaarke.Dataverse.Ip.IpLinkDerivation",
        "Spaarke.Dataverse.Ip.IpReferenceNumberDerivation",
        "Spaarke.Dataverse.Ip.IpStatusDerivation",
    ];

    /// <summary>The (derivation type, table, declared server-owned column) triples of the production registrations: slice
    /// 4d-3's row 7, the Access Permission of the three filed tables and the access record of the two that keep one; slice 4d-4's
    /// mapping from the filing parent declares none. The IP identity, link and filing date derivations declare nothing; the reference-number
    /// derivation declares the number and its key copy on the family and the right, the status derivation the lifecycle and the two
    /// ST.27 columns on the right (all writer-only, <c>RecordTableRules.Ip</c>).</summary>
    private static readonly string[] ExpectedDeclarations =
    [
        "Spaarke.Dataverse.Invariants.InheritedAccessPermissionDerivation | sprk_communication | sprk_accessinheritance",
        "Spaarke.Dataverse.Invariants.InheritedAccessPermissionDerivation | sprk_communication | sprk_accesspermission",
        "Spaarke.Dataverse.Invariants.InheritedAccessPermissionDerivation | sprk_document | sprk_accessinheritance",
        "Spaarke.Dataverse.Invariants.InheritedAccessPermissionDerivation | sprk_document | sprk_accesspermission",
        "Spaarke.Dataverse.Invariants.InheritedAccessPermissionDerivation | sprk_event | sprk_accesspermission",
        "Spaarke.Dataverse.Ip.IpReferenceNumberDerivation | sprk_ipfamily | sprk_referencenumber",
        "Spaarke.Dataverse.Ip.IpReferenceNumberDerivation | sprk_ipfamily | sprk_referencenumbernorm",
        "Spaarke.Dataverse.Ip.IpReferenceNumberDerivation | sprk_ipright | sprk_referencenumber",
        "Spaarke.Dataverse.Ip.IpReferenceNumberDerivation | sprk_ipright | sprk_referencenumbernorm",
        "Spaarke.Dataverse.Ip.IpStatusDerivation | sprk_ipright | sprk_lifecycle",
        "Spaarke.Dataverse.Ip.IpStatusDerivation | sprk_ipright | sprk_st27stage",
        "Spaarke.Dataverse.Ip.IpStatusDerivation | sprk_ipright | sprk_st27state",
    ];

    [Fact(DisplayName = "uac-r2 pass 2 condition b: the production derivations and their declared server-owned columns equal the reviewed snapshot")]
    public void TheDeclaredServerOwnedColumns_EqualTheReviewedSnapshot()
    {
        var types = DerivationTypes(EventWriterOnlyColumnsRefusalOnlyGuardTests.ProductionAssemblies.Distinct().SelectMany(a => a.GetTypes()));
        Assert.True(types.SequenceEqual(ExpectedDerivationTypes),
            $"{ReviewMessage}. The production IRowDerivation implementations changed. Expected [{string.Join(", ", ExpectedDerivationTypes)}], " +
            $"found [{string.Join(", ", types)}].");

        var declarations = Declarations([.. RecordInvariants.Entries, .. IpInvariantRegistration.Entries]);
        Assert.True(declarations.SequenceEqual(ExpectedDeclarations),
            $"{ReviewMessage}. The (derivation type, table, declared server-owned column) triples changed. Expected " +
            $"[{string.Join("; ", ExpectedDeclarations)}], found [{string.Join("; ", declarations)}].");
    }

    [Fact(DisplayName = "uac-r2 pass 2 condition b controls: a derivation type and a registered declaration are found; a non-declaring one adds no triple")]
    public void TheSnapshot_MustFire()
    {
        var types = DerivationTypes(IlCallScan.WithNested(typeof(DerivationSnapshotFixture)));
        Assert.Equal(new[] { typeof(DerivationSnapshotFixture.DeclaresAccessPermission).FullName!, typeof(DerivationSnapshotFixture.DeclaresNothing).FullName! }, types);

        var declarations = Declarations(
        [
            new InvariantEntry("sprk_matter", 1, new DerivationSnapshotFixture.DeclaresAccessPermission()),
            new InvariantEntry("sprk_project", 1, new DerivationSnapshotFixture.DeclaresAccessPermission()),
            new InvariantEntry("sprk_matter", 2, new DerivationSnapshotFixture.DeclaresNothing()),
        ]);
        var name = typeof(DerivationSnapshotFixture.DeclaresAccessPermission).FullName;
        Assert.Equal(new[] { $"{name} | sprk_matter | sprk_accesspermission", $"{name} | sprk_project | sprk_accesspermission" }, declarations);
        Assert.False(declarations.SequenceEqual(ExpectedDeclarations), "a new declaration fails the snapshot");
    }

    /// <summary>Every concrete type in <paramref name="types"/> that implements <see cref="IRowDerivation"/>, by full name, ordinal order.</summary>
    private static string[] DerivationTypes(IEnumerable<Type> types) =>
        [.. types.Where(t => t is { IsAbstract: false, IsInterface: false } && typeof(IRowDerivation).IsAssignableFrom(t))
            .Select(t => t.FullName!)
            .Order(StringComparer.Ordinal)];

    /// <summary>"type | table | column" for each registered derivation's declared columns, ordinal order.</summary>
    private static string[] Declarations(IEnumerable<InvariantEntry> entries) =>
        [.. entries
            .Where(e => e.Invariant is IRowDerivation)
            .SelectMany(e => ((IRowDerivation)e.Invariant).DerivesServerOwnedColumns
                .Select(column => $"{e.Invariant.GetType().FullName} | {e.TableLogicalName} | {column}"))
            .Order(StringComparer.Ordinal)];
}

/// <summary>Compiled fixtures for <see cref="DerivationServerOwnedColumnsSnapshotTests"/>'s controls. Never registered.</summary>
internal static class DerivationSnapshotFixture
{
    internal sealed class DeclaresAccessPermission : IRowDerivation
    {
        public string Name => "fixture-declares";

        public IReadOnlySet<string> DerivesServerOwnedColumns { get; } = new[] { "sprk_accesspermission" }.ToFrozenSet();

        public DerivationResult Derive(InvariantRow row, InvariantWriteContext context, IReferenceSnapshot refs) => DerivationResult.None;
    }

    internal sealed class DeclaresNothing : IRowDerivation
    {
        public string Name => "fixture-silent";

        public DerivationResult Derive(InvariantRow row, InvariantWriteContext context, IReferenceSnapshot refs) => DerivationResult.None;
    }
}
