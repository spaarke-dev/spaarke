using System;
using System.Collections.Frozen;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using FluentAssertions;
using Microsoft.Xrm.Sdk;
using Spaarke.Dataverse.Invariants;
using Xunit;

namespace Sprk.Bff.Api.Tests.Domain.Dataverse.Invariants;

/// <summary>
/// The registry's own rules (data-onboarding task 015, contract §2): admission, derivations before checks, one fact load per
/// kind, and fail closed on a fault, a missing loader or a derivation conflict.
/// </summary>
public class RecordInvariantRegistryTests
{
    private const string Table = "sprk_matter";

    private static readonly ReferenceFactKind<Guid, bool> SecureParents = new("test.secure-parent");

    private static readonly InvariantWriteContext Context = new(
        new InvariantPrincipal.Migration("migration", Guid.Parse("30000000-0000-0000-0000-000000000003"),
            Guid.Parse("10000000-0000-0000-0000-000000000001"), null),
        "corr-1");

    [Fact]
    public void GetTableAdmission_RegisteredTable_IsAdmitted_AndAnyOtherIsUnregistered()
    {
        var registry = Registry([new InvariantEntry(Table, 1, new RejectWhen("c", _ => false))]);

        registry.GetTableAdmission("SPRK_MATTER").Should().Be(RecordTableAdmission.Admitted);
        registry.GetTableAdmission("sprk_project").Should().Be(RecordTableAdmission.Unregistered);
    }

    [Fact]
    public async Task Evaluate_RunsDerivationsBeforeChecks_WhateverTheRegistrationOrder()
    {
        // The check is registered first and at a lower order, but it must see the derived value.
        var registry = Registry(
        [
            new InvariantEntry(Table, 1, new RejectWhen("needs-derived", r => r.Row.GetAttributeValue<string>("sprk_derived") != "set")),
            new InvariantEntry(Table, 9, new Sets("sprk_derived", "set")),
        ]);

        var decisions = await registry.EvaluateAsync(Table, [CreateRow()], Context);

        decisions.Single().IsAccepted.Should().BeTrue();
        decisions.Single().DerivedValues.Should().ContainKey("sprk_derived").WhoseValue.Should().Be("set");
    }

    [Fact]
    public async Task Evaluate_ARejectingCheck_RejectsTheRowWithItsCodeAndColumn()
    {
        var registry = Registry([new InvariantEntry(Table, 1, new RejectWhen("blocked", _ => true))]);

        var decision = (await registry.EvaluateAsync(Table, [CreateRow()], Context)).Single();

        decision.IsAccepted.Should().BeFalse();
        decision.Code.Should().Be("test.blocked");
        decision.Column.Should().Be("sprk_column");
    }

    [Fact]
    public async Task Evaluate_TwoDerivationsSettingOneColumnDifferently_Rejects()
    {
        var registry = Registry(
        [
            new InvariantEntry(Table, 1, new Sets("sprk_x", "a")),
            new InvariantEntry(Table, 2, new Sets("sprk_x", "b")),
        ]);

        var decision = (await registry.EvaluateAsync(Table, [CreateRow()], Context)).Single();

        decision.Code.Should().Be(RecordInvariantRegistry.DerivationConflictCode);
        decision.Column.Should().Be("sprk_x");
    }

    [Fact]
    public async Task Evaluate_TwoDerivationsAgreeingOnAColumn_Accept()
    {
        var registry = Registry(
        [
            new InvariantEntry(Table, 1, new Sets("sprk_x", "a")),
            new InvariantEntry(Table, 2, new Sets("sprk_x", "a")),
        ]);

        (await registry.EvaluateAsync(Table, [CreateRow()], Context)).Single().IsAccepted.Should().BeTrue();
    }

    [Fact]
    public async Task Evaluate_AnInvariantThatThrows_RejectsItsRowAsAFault_NeverPassesIt()
    {
        var registry = Registry([new InvariantEntry(Table, 1, new RejectWhen("throws", _ => throw new InvalidOperationException()))]);

        var decision = (await registry.EvaluateAsync(Table, [CreateRow()], Context)).Single();

        decision.IsAccepted.Should().BeFalse();
        decision.Code.Should().Be(RecordInvariantRegistry.FaultCode);
    }

    [Fact]
    public async Task Evaluate_LoadsEachFactKindOnce_ForTheWholeChunk()
    {
        var loader = new SecureParentLoader(secure: []);
        var registry = Registry([new InvariantEntry(Table, 1, new SecureParentCheck())], [loader]);

        var rows = Enumerable.Range(0, 3).Select(_ => CreateRow(Guid.NewGuid())).ToList();
        var decisions = await registry.EvaluateAsync(Table, rows, Context);

        loader.Calls.Should().Be(1);
        loader.Keys.Should().HaveCount(3);
        decisions.Should().OnlyContain(d => d.IsAccepted);
    }

    [Fact]
    public async Task Evaluate_AFactLoadedAsPresent_DrivesTheCheck()
    {
        var parent = Guid.NewGuid();
        var registry = Registry([new InvariantEntry(Table, 1, new SecureParentCheck())], [new SecureParentLoader([parent])]);

        var decision = (await registry.EvaluateAsync(Table, [CreateRow(parent)], Context)).Single();

        decision.Code.Should().Be("test.secure");
    }

    [Fact]
    public async Task Evaluate_AFactKindWithNoLoader_StaysNotLoaded_AndTheCheckRejectsUndecided()
    {
        var registry = Registry([new InvariantEntry(Table, 1, new SecureParentCheck())]);

        var decision = (await registry.EvaluateAsync(Table, [CreateRow(Guid.NewGuid())], Context)).Single();

        decision.Code.Should().Be("test.undecided");
    }

    [Fact]
    public async Task Evaluate_ALoaderThatThrows_EndsTheCall_AndDecidesNoRow()
    {
        var registry = Registry([new InvariantEntry(Table, 1, new SecureParentCheck())], [new ThrowingLoader()]);

        var act = () => registry.EvaluateAsync(Table, [CreateRow(Guid.NewGuid())], Context);

        await act.Should().ThrowAsync<TimeoutException>();
    }

    [Fact]
    public async Task Evaluate_FactsNeededThatThrows_FaultsThatRowOnly()
    {
        var registry = Registry([new InvariantEntry(Table, 1, new ThrowsOnFactsFor("bad"))]);

        var good = CreateRow();
        var bad = CreateRow();
        bad.Row["sprk_name"] = "bad";
        var decisions = await registry.EvaluateAsync(Table, [good, bad], Context);

        decisions[0].IsAccepted.Should().BeTrue();
        decisions[1].Code.Should().Be(RecordInvariantRegistry.FaultCode);
    }

    [Fact]
    public async Task Evaluate_AnUnregisteredTable_Throws()
    {
        var registry = Registry([new InvariantEntry(Table, 1, new RejectWhen("c", _ => false))]);

        var act = () => registry.EvaluateAsync("sprk_project", [CreateRow()], Context);

        await act.Should().ThrowAsync<InvalidOperationException>();
    }

    [Fact]
    public void Constructor_TwoChecksAtOneOrder_Throws()
    {
        var act = () => Registry(
        [
            new InvariantEntry(Table, 1, new RejectWhen("a", _ => false)),
            new InvariantEntry(Table, 1, new RejectWhen("b", _ => false)),
        ]);

        act.Should().Throw<ArgumentException>();
    }

    [Fact]
    public void Constructor_TwoLoadersForOneKind_Throws()
    {
        var act = () => Registry(
            [new InvariantEntry(Table, 1, new SecureParentCheck())],
            [new SecureParentLoader([]), new SecureParentLoader([])]);

        act.Should().Throw<ArgumentException>();
    }

    [Fact]
    public async Task Evaluate_DoesNotChangeTheSuppliedRow()
    {
        var registry = Registry([new InvariantEntry(Table, 1, new Sets("sprk_x", "a"))]);
        var row = CreateRow();

        await registry.EvaluateAsync(Table, [row], Context);

        row.Row.Contains("sprk_x").Should().BeFalse();
    }

    [Fact]
    public async Task Evaluate_SuppliedColumns_AreTheRowAsHandedIn_NotTheDerivedColumns_AndMatchInAnyCase()
    {
        var seen = new CapturesSuppliedColumns();
        var registry = Registry(
        [
            new InvariantEntry(Table, 1, seen),
            new InvariantEntry(Table, 9, new Sets("sprk_derived", "set")),
        ]);

        var decision = (await registry.EvaluateAsync(Table, [CreateRow()], Context)).Single();

        decision.IsAccepted.Should().BeTrue();
        seen.Supplied.Should().NotBeNull("the registry sets it for every invariant it runs");
        seen.Supplied.Should().BeEquivalentTo(["sprk_name"]);
        seen.Supplied!.Contains("SPRK_NAME").Should().BeTrue("matched in any case");
        seen.WorkingColumns.Should().Contain("sprk_derived", "the check still sees the derived value in the working row");
    }

    [Fact]
    public async Task Evaluate_ARowOneDerivationFillsWithAServerOwnedColumn_IsAccepted_ByTheRowOneCheck()
    {
        // sprk_accesspermission is a server-owned column of a matter, and a derivation may set it; only a SOURCE naming it is refused.
        var registry = Registry(
        [
            new InvariantEntry(Table, ServerOwnedColumnsCheck.Order,
                new ServerOwnedColumnsCheck(Table, RecordColumnSets.R1TableColumnPolicies[Table])),
            new InvariantEntry(Table, 1, new Sets("sprk_accesspermission", 1)),
        ]);

        var derived = (await registry.EvaluateAsync(Table, [CreateRow()], Context)).Single();
        derived.IsAccepted.Should().BeTrue("the column came from a derivation, not from the source");
        derived.DerivedValues.Should().ContainKey("sprk_accesspermission");

        var named = CreateRow();
        named.Row["sprk_accesspermission"] = 1;
        var refused = (await registry.EvaluateAsync(Table, [named], Context)).Single();
        refused.Code.Should().Be(ServerOwnedColumnRule.BlockedColumnCode, "the source named it");
        refused.Column.Should().Be("sprk_accesspermission");
    }

    [Fact]
    public async Task Evaluate_ACallerSetSuppliedColumns_IsUsedAsGiven_NotRecomputedFromTheRow()
    {
        var seen = new CapturesSuppliedColumns();
        var registry = Registry([new InvariantEntry(Table, 1, seen)]);
        var declared = new[] { "sprk_name" }.ToFrozenSet(StringComparer.OrdinalIgnoreCase);
        var row = CreateRow() with { SuppliedColumns = declared };
        row.Row["ownerid"] = new EntityReference("systemuser", Guid.NewGuid());

        await registry.EvaluateAsync(Table, [row], Context);

        seen.Supplied.Should().BeSameAs(declared, "the registry never overwrites the caller's declaration");
        seen.WorkingColumns.Should().Contain("ownerid", "the bind is still in the row the writer sends");
    }

    [Fact]
    public async Task Evaluate_RowOneOnACreate_WithTheSourceColumnsDeclared_DoesNotJudgeTheWritersOwnerBind()
    {
        var registry = RowOneRegistry();

        var bound = WithOwnerBind(CreateRow(), declared: ["sprk_name"]);
        var boundAndNamed = WithOwnerBind(CreateRow(), declared: ["sprk_name", "createdon"]);
        boundAndNamed.Row["createdon"] = DateTime.UtcNow;

        var decisions = await registry.EvaluateAsync(Table, [bound, boundAndNamed], Context);

        decisions[0].IsAccepted.Should().BeTrue("the bind is not in the declared source columns");
        decisions[1].Code.Should().Be(ServerOwnedColumnRule.BlockedColumnCode, "the source's other columns are still judged");
        decisions[1].Column.Should().Be("createdon");
    }

    [Fact]
    public async Task Evaluate_RowOneOnACreate_WhoseSourceNamedOwnerId_IsRefused()
    {
        var decision = (await RowOneRegistry().EvaluateAsync(
            Table, [WithOwnerBind(CreateRow(), declared: ["sprk_name", "OwnerId"])], Context)).Single();

        decision.Code.Should().Be(ServerOwnedColumnRule.BlockedColumnCode, "the source named ownerid: provenance, not name, decides");
        decision.Column.Should().Be("ownerid");
    }

    [Fact]
    public async Task Evaluate_RowOneOnACreate_WithNoDeclaration_JudgesTheOwnerBind_AndRefuses()
    {
        // Fail closed: the writer must declare its source columns; undeclared, the registry judges every key it was handed.
        var undeclared = CreateRow();
        undeclared.Row["ownerid"] = new EntityReference("systemuser", Guid.NewGuid());

        var decision = (await RowOneRegistry().EvaluateAsync(Table, [undeclared], Context)).Single();

        decision.Code.Should().Be(ServerOwnedColumnRule.BlockedColumnCode);
        decision.Column.Should().Be("ownerid");
    }

    [Fact]
    public async Task Evaluate_RowOneOnAnUpdate_APayloadNamingOwnerId_IsRefused()
    {
        var stored = new Entity(Table) { ["sprk_name"] = "stored", ["ownerid"] = new EntityReference("systemuser", Guid.NewGuid()) };
        var payload = new Entity(Table) { ["sprk_description"] = "d", ["ownerid"] = new EntityReference("systemuser", Guid.NewGuid()) };

        var decision = (await RowOneRegistry().EvaluateAsync(
            Table, [new InvariantRow(payload, InvariantOperation.Update(stored))], Context)).Single();

        decision.Code.Should().Be(ServerOwnedColumnRule.BlockedColumnCode);
        decision.Column.Should().Be("ownerid");
    }

    [Fact]
    public async Task Evaluate_RowOne_JudgesADeclaredColumnTheRowDoesNotCarry()
    {
        // "Exactly the declared columns": a declared source column is judged even when the target no longer carries it.
        var decision = (await RowOneRegistry().EvaluateAsync(
            Table, [WithOwnerBind(CreateRow(), declared: ["sprk_name", "sprk_containerid"])], Context)).Single();

        decision.Code.Should().Be(ServerOwnedColumnRule.BlockedColumnCode);
        decision.Column.Should().Be("sprk_containerid");
    }

    [Theory]
    [InlineData("contact")]
    [InlineData("sprk_project")]
    public async Task Evaluate_ARowOfAnotherTable_IsRefusedAsATableMismatch_AndJudgedByNoInvariant(string rowTable)
    {
        var judged = new CapturesSuppliedColumns();
        var registry = Registry([new InvariantEntry(Table, 1, judged)]);
        var mismatched = new InvariantRow(new Entity(rowTable) { ["sprk_name"] = "row" }, InvariantOperation.Create);

        var decisions = await registry.EvaluateAsync(Table, [mismatched, CreateRow()], Context);

        decisions[0].Code.Should().Be(RecordInvariantRegistry.TableMismatchCode);
        decisions[1].IsAccepted.Should().BeTrue("only the mismatched row is refused");
        judged.Calls.Should().Be(1, "the mismatched row reaches no invariant");
    }

    [Fact]
    public async Task Evaluate_AMatterRowEvaluatedUnderContact_IsRefusedAsATableMismatch()
    {
        var registry = new RecordInvariantRegistry(RecordInvariants.Entries, []);

        var decision = (await registry.EvaluateAsync("contact", [CreateRow()], Context)).Single();

        decision.IsAccepted.Should().BeFalse();
        decision.Code.Should().Be(RecordInvariantRegistry.TableMismatchCode);
    }

    [Fact]
    public async Task Evaluate_TheTableMatch_IsTrimmedAndInAnyCase()
    {
        var registry = Registry([new InvariantEntry(Table, 1, new RejectWhen("c", _ => false))]);
        var row = new InvariantRow(new Entity(" SPRK_Matter ") { ["sprk_name"] = "row" }, InvariantOperation.Create);

        (await registry.EvaluateAsync(Table, [row], Context)).Single().IsAccepted.Should().BeTrue();
    }

    [Fact]
    public async Task Evaluate_AMatterRowWithARelatedChildNamingCreatedOn_IsRefused_AsADeepInsert()
    {
        var registry = new RecordInvariantRegistry(RecordInvariants.Entries, []);
        var row = CreateRow();
        var child = new Entity("sprk_event") { ["sprk_eventname"] = "child", ["createdon"] = DateTime.UtcNow };
        row.Row.RelatedEntities[new Relationship("sprk_matter_sprk_event")] = new EntityCollection([child]);

        var decision = (await registry.EvaluateAsync(Table, [row], Context)).Single();

        decision.IsAccepted.Should().BeFalse("the child's columns would be written unjudged");
        decision.Code.Should().Be(RecordInvariantRegistry.RelatedEntitiesRefusedCode);
    }

    [Fact]
    public async Task Evaluate_ARowWithKeyAttributes_IsRefused()
    {
        var registry = Registry([new InvariantEntry(Table, 1, new RejectWhen("c", _ => false))]);
        var row = CreateRow();
        row.Row.KeyAttributes["sprk_matternumber"] = "MAT-000001";

        var decision = (await registry.EvaluateAsync(Table, [row], Context)).Single();

        decision.Code.Should().Be(RecordInvariantRegistry.KeyAttributesRefusedCode);
    }

    [Fact]
    public async Task Evaluate_AShapeRefusedRow_AsksNoFacts()
    {
        var loader = new SecureParentLoader(secure: []);
        var registry = Registry([new InvariantEntry(Table, 1, new SecureParentCheck())], [loader]);
        var mismatched = new InvariantRow(
            new Entity("contact") { ["sprk_parent"] = new EntityReference("sprk_project", Guid.NewGuid()) }, InvariantOperation.Create);

        await registry.EvaluateAsync(Table, [mismatched], Context);

        loader.Calls.Should().Be(0);
    }

    [Fact]
    public async Task Evaluate_TheDecisionsAndTheDerivedValues_CannotBeCastBackAndChanged()
    {
        var registry = Registry([new InvariantEntry(Table, 1, new Sets("sprk_x", "a"))]);

        var decisions = await registry.EvaluateAsync(Table, [CreateRow()], Context);

        decisions.Should().NotBeAssignableTo<InvariantRowDecision[]>();
        decisions.Should().NotBeAssignableTo<List<InvariantRowDecision>>();
        var replace = () => ((IList<InvariantRowDecision>)decisions)[0] = InvariantRowDecision.Accept();
        replace.Should().Throw<NotSupportedException>();
        decisions[0].DerivedValues.Should().NotBeAssignableTo<Dictionary<string, object?>>();
        var change = () => ((IDictionary<string, object?>)decisions[0].DerivedValues)["sprk_x"] = "b";
        change.Should().Throw<NotSupportedException>();
    }

    private static RecordInvariantRegistry RowOneRegistry() => Registry(
    [
        new InvariantEntry(Table, ServerOwnedColumnsCheck.Order,
            new ServerOwnedColumnsCheck(Table, RecordColumnSets.R1TableColumnPolicies[Table])),
    ]);

    /// <summary>The Create seam: the writer declares <paramref name="declared"/> as the source's columns, then binds <c>ownerid</c>.</summary>
    private static InvariantRow WithOwnerBind(InvariantRow row, string[] declared)
    {
        var withDeclaration = row with { SuppliedColumns = declared.ToFrozenSet(StringComparer.OrdinalIgnoreCase) };
        withDeclaration.Row["ownerid"] = new EntityReference("systemuser", Guid.NewGuid());
        return withDeclaration;
    }

    private sealed class CapturesSuppliedColumns : IRowCheck
    {
        public IReadOnlySet<string>? Supplied { get; private set; }

        public List<string> WorkingColumns { get; } = [];

        public int Calls { get; private set; }

        public string Name => "captures-supplied";

        public CheckResult Check(InvariantRow row, InvariantWriteContext context, IReferenceSnapshot refs)
        {
            Calls++;
            Supplied = row.SuppliedColumns;
            WorkingColumns.AddRange(row.Row.Attributes.Keys);
            return CheckResult.Accept;
        }
    }

    private static RecordInvariantRegistry Registry(
        IEnumerable<InvariantEntry> entries, IEnumerable<IReferenceFactLoader>? loaders = null) =>
        new(entries, loaders ?? []);

    private static InvariantRow CreateRow(Guid? parent = null)
    {
        var entity = new Entity(Table) { ["sprk_name"] = "row" };
        if (parent is { } id)
        {
            entity["sprk_parent"] = new EntityReference("sprk_project", id);
        }

        return new InvariantRow(entity, InvariantOperation.Create);
    }

    private sealed class RejectWhen(string name, Func<InvariantRow, bool> reject) : IRowCheck
    {
        public string Name => name;

        public CheckResult Check(InvariantRow row, InvariantWriteContext context, IReferenceSnapshot refs) =>
            reject(row) ? CheckResult.Reject($"test.{name}", "sprk_column", "rejected") : CheckResult.Accept;
    }

    private sealed class Sets(string column, object value) : IRowDerivation
    {
        public string Name => $"sets-{column}";

        public DerivationResult Derive(InvariantRow row, InvariantWriteContext context, IReferenceSnapshot refs) =>
            DerivationResult.Propose(new Dictionary<string, object?> { [column] = value });
    }

    private sealed class SecureParentCheck : IRowCheck
    {
        public string Name => "secure-parent";

        public IEnumerable<ReferenceFactRequest> FactsNeeded(InvariantRow row, InvariantWriteContext context) =>
            row.Row.GetAttributeValue<EntityReference>("sprk_parent") is { } parent ? [SecureParents.For(parent.Id)] : [];

        public CheckResult Check(InvariantRow row, InvariantWriteContext context, IReferenceSnapshot refs)
        {
            if (row.Row.GetAttributeValue<EntityReference>("sprk_parent") is not { } parent)
            {
                return CheckResult.Accept;
            }

            var fact = refs.Lookup(SecureParents, parent.Id);
            return fact.State switch
            {
                FactState.NotLoaded => CheckResult.Reject("test.undecided", "sprk_parent", "not loaded"),
                FactState.Present when fact.Value => CheckResult.Reject("test.secure", "sprk_parent", "secure"),
                _ => CheckResult.Accept,
            };
        }
    }

    private sealed class ThrowsOnFactsFor(string badName) : IRowCheck
    {
        public string Name => "throws-on-facts";

        public IEnumerable<ReferenceFactRequest> FactsNeeded(InvariantRow row, InvariantWriteContext context) =>
            row.Row.GetAttributeValue<string>("sprk_name") == badName ? throw new FormatException() : [];

        public CheckResult Check(InvariantRow row, InvariantWriteContext context, IReferenceSnapshot refs) => CheckResult.Accept;
    }

    private sealed class SecureParentLoader(IReadOnlyCollection<Guid> secure) : ReferenceFactLoader<Guid, bool>
    {
        public int Calls { get; private set; }

        public List<Guid> Keys { get; } = [];

        public override ReferenceFactKind<Guid, bool> Kind => SecureParents;

        protected override Task<IReadOnlyDictionary<Guid, bool>> LoadAsync(
            IReadOnlyCollection<Guid> keys, InvariantWriteContext context, CancellationToken ct)
        {
            Calls++;
            Keys.AddRange(keys);
            return Task.FromResult<IReadOnlyDictionary<Guid, bool>>(keys.ToDictionary(k => k, secure.Contains));
        }
    }

    private sealed class ThrowingLoader : ReferenceFactLoader<Guid, bool>
    {
        public override ReferenceFactKind<Guid, bool> Kind => SecureParents;

        protected override Task<IReadOnlyDictionary<Guid, bool>> LoadAsync(
            IReadOnlyCollection<Guid> keys, InvariantWriteContext context, CancellationToken ct) =>
            throw new TimeoutException();
    }
}
