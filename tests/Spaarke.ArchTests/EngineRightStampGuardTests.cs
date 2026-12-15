using Sprk.Bff.Api.Services.Access;
using Sprk.Bff.Api.Services.Dataverse;
using Sprk.Bff.Api.Services.RecordCreation;
using Sprk.Bff.Api.Services.Rules.Execution;
using Sprk.Bff.Api.Services.Rules.Execution.Core;
using Sprk.Bff.Api.Services.Rules.Execution.Outcomes.Events;
using Sprk.Bff.Api.Services.Rules.Execution.Outcomes.Fields;
using Xunit;

namespace Spaarke.ArchTests;

/// <summary>
/// spaarke-rules-engine-r1 task 411c R3, uac-r2 condition 4: <c>sprk_event.sprk_engineright</c> (the right an engine row is about) is set
/// once, by the engine creator, from a right the caller verified. Three pins, each with must-fire controls:
/// <list type="number">
/// <item><b>Who names the right (IL).</b> Only the four reviewed create sites build an <see cref="EngineEventCreate"/> (whose
/// <see cref="EngineEventCreate.EngineRightId"/> the creator binds): <see cref="PlanExecutor"/> (the job-verified right),
/// <see cref="ClaimOnlyRow"/> and <see cref="HeldFieldChange"/> (recalculation's matched Task's own right) and
/// <see cref="CompletionActionEnqueuer"/> (the completed Task's own right). No code re-points a create's right with a <c>with</c>.</item>
/// <item><b>Where the column is named (source).</b> <c>sprk_engineright</c> (any casing, its constant and its bind) appears in
/// <c>src/server</c> only under <c>Services/Rules/</c>, and never in <c>EngineEventWriter.cs</c> (no update path writes it). So no family
/// edge, ownership map, membership allow-list or filing map names it.</item>
/// <item><b>What it files (runtime).</b> The bind the creator sends is no filing lookup, no family edge, no lineage or core-ancestor lookup,
/// and <c>sprk_ipright</c> is no ownership parent (a lookup to one would file the engine row under the right).</item>
/// </list>
/// </summary>
public class EngineRightStampGuardTests
{
    private const string Column = "sprk_engineright";

    /// <summary>The reviewed create sites (uac-r2 ruling C). Named, never a namespace.</summary>
    private static readonly Type[] CreateSites =
        [typeof(PlanExecutor), typeof(ClaimOnlyRow), typeof(CompletionActionEnqueuer), typeof(HeldFieldChange)];

    private static readonly Lazy<IReadOnlyList<Type>> BffTypes = new(() => typeof(Program).Assembly.GetTypes());

    // ── 1. Who names the right ──

    [Fact(DisplayName = "411c condition 4: only the four reviewed create sites build an engine create (and so name its engine right); none re-points it")]
    public void OnlyTheReviewedSites_NameTheEngineRight()
    {
        var builders = Builders(BffTypes.Value);

        Assert.True(builders.All(CreateSites.Contains),
            "An engine create's EngineRightId is bound as sprk_engineright, set once. Only PlanExecutor, ClaimOnlyRow, HeldFieldChange and " +
            "CompletionActionEnqueuer may build one (uac-r2 ruling C). Found:\n" + string.Join("\n", builders.Where(b => !CreateSites.Contains(b)).Select(b => b.FullName)));
        Assert.True(CreateSites.All(builders.Contains), "every reviewed site is found building a create (the allowance is not stale)");
        Assert.Empty(RightSetters(BffTypes.Value));
    }

    [Fact(DisplayName = "411c condition 4 controls: a create built, or its right re-pointed, anywhere else fires (inside the engine's namespace too); naming it does not")]
    public void WhoNamesTheRight_MustFireAndMustNotFire()
    {
        Assert.Contains(typeof(EngineRightControlOutsideBuilder), Builders(IlCallScan.WithNested(typeof(EngineRightControlOutsideBuilder))));
        Assert.Contains(typeof(Sprk.Bff.Api.Services.Rules.Execution.ArchControls.EngineRightControlInsideTheEngine),
            Builders(IlCallScan.WithNested(typeof(Sprk.Bff.Api.Services.Rules.Execution.ArchControls.EngineRightControlInsideTheEngine))));
        Assert.Contains(typeof(EngineRightControlRepoint), RightSetters(IlCallScan.WithNested(typeof(EngineRightControlRepoint))));
        Assert.Empty(Builders([typeof(EngineRightControlNameOnly)]));
        Assert.Empty(RightSetters([typeof(EngineRightControlNameOnly)]));
    }

    private static Type[] Builders(IEnumerable<Type> types) =>
        IlCallScan.MethodReferences(types)
            .Where(r => r.Target.DeclaringType == typeof(EngineEventCreate) && r.Target.Name == ".ctor")
            .Select(r => IlCallScan.Outermost(r.Caller))
            .Where(t => t != typeof(EngineEventCreate))
            .Distinct()
            .ToArray();

    private static Type[] RightSetters(IEnumerable<Type> types) =>
        IlCallScan.MethodReferences(types)
            .Where(r => r.Target.DeclaringType == typeof(EngineEventCreate) && r.Target.Name == "set_" + nameof(EngineEventCreate.EngineRightId))
            .Select(r => IlCallScan.Outermost(r.Caller))
            .Where(t => t != typeof(EngineEventCreate))
            .Distinct()
            .ToArray();

    // ── 2. Where the column is named ──

    [Fact(DisplayName = "411c condition 4: sprk_engineright is named in src/server only under Services/Rules/, and never by the engine writer")]
    public void TheColumn_IsNamedOnlyByTheRulesEngine()
    {
        var files = SourceScan.ServerSourceFiles().Select(f => (SourceScan.Relative(f), SourceScan.ReadText(f))).ToArray();

        var outside = NamedOutsideTheEngine(files);
        Assert.True(outside.Length == 0,
            "sprk_engineright is the engine's own lookup: no family edge, ownership map, membership allow-list or filing map may name it, and " +
            "no update path writes it. Named outside Services/Rules/ (or by EngineEventWriter.cs):\n" + string.Join("\n", outside));

        // Armed: the creator and the column constants are found.
        Assert.Contains(files, f => f.Item1.Replace('\\', '/').EndsWith("Services/Rules/Execution/EngineEventCreator.cs", StringComparison.Ordinal) && Names(f.Item2));
    }

    [Fact(DisplayName = "411c condition 4 controls: the name outside Services/Rules/ or in the engine writer fires, in any casing; elsewhere in Services/Rules/ it does not")]
    public void WhereTheColumnIsNamed_MustFireAndMustNotFire()
    {
        (string, string)[] fire =
        [
            ("src/server/api/Sprk.Bff.Api/Services/Dataverse/RecordFamilyEdges.cs", "new Edge(Event, \"sprk_engineright\", IpRight)"),
            ("src/server/api/Sprk.Bff.Api/Services/Ai/Membership/Allow.cs", "[\"sprk_EngineRight@odata.bind\"]"),
            ("src/server/shared/Spaarke.Dataverse/Columns.cs", "const string X = \"SPRK_ENGINERIGHT\";"),
            ("src/server/api/Sprk.Bff.Api/Services/Rules/Execution/EngineEventWriter.cs", "fields[EngineEventColumns.EngineRight] = right;"),
        ];
        foreach (var file in fire)
            Assert.True(NamedOutsideTheEngine([file]).Length == 1, file.Item1 + " must fire");

        (string, string)[] quiet =
        [
            ("src/server/api/Sprk.Bff.Api/Services/Rules/Execution/EngineEventCreator.cs", "body[EngineRightBind] = right;"),
            ("src/server/api/Sprk.Bff.Api/Services/Dataverse/RecordFamilyEdges.cs", "new Edge(Event, \"sprk_regardingipright\", IpRight)"),
        ];
        Assert.Empty(NamedOutsideTheEngine(quiet));
    }

    private static bool Names(string text) => text.Contains("engineright", StringComparison.OrdinalIgnoreCase);

    private static string[] NamedOutsideTheEngine(IEnumerable<(string Path, string Text)> files) =>
        files.Where(f => Names(f.Text))
            .Select(f => f.Path.Replace('\\', '/'))
            .Where(p => !p.Contains("/Services/Rules/", StringComparison.Ordinal) || p.EndsWith("/EngineEventWriter.cs", StringComparison.Ordinal))
            .Order(StringComparer.Ordinal)
            .ToArray();

    // ── 3. What it files ──

    [Fact(DisplayName = "411c condition 4: the engine right files nothing: no filing lookup, family edge, lineage or core-ancestor lookup; sprk_ipright is no ownership parent")]
    public void TheEngineRight_FilesNothing()
    {
        var bind = new DataverseWriteItemMapper.MappedLookup(Column, EngineEventColumns.EngineRightTable, "sprk_iprights", Guid.NewGuid());

        Assert.False(RecordCreationService.IsFilingLookup(EngineEventColumns.Table, bind), "the creator's bind would file the engine row under the right");
        Assert.DoesNotContain(RecordFamilyEdges.All, e => string.Equals(e.LookupColumn, Column, StringComparison.OrdinalIgnoreCase));
        Assert.DoesNotContain(Column, SecureChildLineage.Children[EngineEventColumns.Table].Lookups.Keys);
        Assert.DoesNotContain(CoreAncestorResolver.CoreAncestorLookups, l => string.Equals(l.LookupAttribute, Column, StringComparison.OrdinalIgnoreCase));
        Assert.DoesNotContain(EngineEventColumns.EngineRightTable, RecordOwnershipResolver.OwnershipParentEntities);
    }

    [Fact(DisplayName = "411c condition 4 control: the filing check fires for a lookup to an ownership parent (the same shape, another table)")]
    public void WhatItFiles_MustFire()
    {
        var toTheSourceAction = new DataverseWriteItemMapper.MappedLookup("sprk_regardingevent", EngineEventColumns.Table, "sprk_events", Guid.NewGuid());
        Assert.True(RecordCreationService.IsFilingLookup(EngineEventColumns.Table, toTheSourceAction));
    }
}

// Compiled control fixtures for EngineRightStampGuardTests. Never run; only their IL is read.

/// <summary>MUST FIRE: a class that is not a reviewed create site builds an engine create.</summary>
internal static class EngineRightControlOutsideBuilder
{
    internal static EngineEventCreate Build(EngineEventStamp stamp) =>
        new(Guid.NewGuid(), Guid.NewGuid(), "k", stamp, EngineConfirmationState.AutoCreated, EngineConfidenceBand.Green);
}

/// <summary>MUST FIRE: re-points a create's engine right.</summary>
internal static class EngineRightControlRepoint
{
    internal static EngineEventCreate Repoint(EngineEventCreate create, Guid right) => create with { EngineRightId = right };
}

/// <summary>MUST NOT FIRE: only names the property.</summary>
internal static class EngineRightControlNameOnly
{
    internal static string Name() => nameof(EngineEventCreate.EngineRightId);
}
