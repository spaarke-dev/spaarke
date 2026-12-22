using System.Collections.Frozen;
using FluentAssertions;
using Microsoft.Xrm.Sdk;
using Spaarke.Dataverse.Invariants;
using Sprk.Bff.Api.Services.Dataverse;
using Xunit;

namespace Sprk.Bff.Api.Tests.Domain.Dataverse.Invariants;

/// <summary>
/// Contract row NEW-7 on the bulk path (<see cref="TypeOnlyRegardingPairCheck"/>, data-onboarding task 015 slice 4d-1): the table set
/// pinned against the BFF's <see cref="OwnedChildWrite.RegardingPairTables"/>, the check's must-fire and must-not-fire cases on
/// Create and Update, and its place in <see cref="RecordInvariants.Entries"/>.
/// </summary>
/// <remarks>Pure functions and an in-memory registry: <c>tests/unit/domain/**</c> (ADR-038 §2 path 6).</remarks>
public class TypeOnlyRegardingPairCheckTests
{
    private const string TypeColumn = RecordColumnSets.RegardingPairTypeColumn;
    private const string IdColumn = RecordColumnSets.RegardingPairIdColumn;

    private static readonly string[] Tables = ["sprk_communication", "sprk_event", "sprk_project"];

    private static readonly Guid Regarded = Guid.Parse("aaaaaaaa-1111-2222-3333-bbbbbbbbbbbb");

    private static readonly InvariantWriteContext Context = RecordNumberFixture.Context;

    // ── Shared data, pinned ───────────────────────────────────────────────────────────────────────────────────────────

    [Fact]
    public void TheR1RegardingPairTables_AreTheBffsPairTables_RestrictedToTheR1Tables()
    {
        RecordColumnSets.R1RegardingPairTables.Should().BeEquivalentTo(
            RecordColumnSets.R1TableColumnPolicies.Keys.Where(OwnedChildWrite.RegardingPairTables.Contains));
        RecordColumnSets.R1RegardingPairTables.Should().BeEquivalentTo(Tables);
        RecordColumnSets.R1RegardingPairTables.Comparer.Should().BeSameAs(StringComparer.OrdinalIgnoreCase);
        RecordColumnSets.R1RegardingPairTables.Contains("sprk_matter").Should().BeFalse("the matter's lone type column is no pair");
    }

    [Fact]
    public void TheCodeNameAndOrder_AreTheContractsStableOnes()
    {
        TypeOnlyRegardingPairCheck.TypeOnlyPairCode.Should().Be("invariant.NEW-7.type_only_pair");
        TypeOnlyRegardingPairCheck.InvariantName.Should().Be("RegardingPairNotTypeOnly");
        TypeOnlyRegardingPairCheck.Order.Should().Be(240);
    }

    [Theory]
    [InlineData("sprk_matter")]
    [InlineData("contact")]
    [InlineData("sprk_document")]
    public void TheConstructor_RefusesATableThatHoldsNoPair(string table) =>
        FluentActions.Invoking(() => new TypeOnlyRegardingPairCheck(table)).Should().Throw<ArgumentException>();

    // ── Must fire ─────────────────────────────────────────────────────────────────────────────────────────────────────

    public static TheoryData<string, string?> BlankIds()
    {
        var data = new TheoryData<string, string?>();
        foreach (var table in Tables)
        {
            data.Add(table, null);
            data.Add(table, "");
            data.Add(table, "   ");
        }

        return data;
    }

    [Theory]
    [MemberData(nameof(BlankIds))]
    public void ATypeWithABlankId_IsRefused_OnCreateAndOnUpdate(string table, string? id)
    {
        var payload = new Entity(table) { [TypeColumn] = Type(), [IdColumn] = id };

        ShouldBeRefused(Check(table, Create(payload)));
        ShouldBeRefused(Check(table, Update(payload, new Entity(table, Guid.NewGuid()))));
    }

    [Theory]
    [InlineData("sprk_communication")]
    [InlineData("sprk_event")]
    [InlineData("sprk_project")]
    public void ATypeWithNoIdKey_IsRefused_OnCreateAndOnUpdate(string table)
    {
        var payload = new Entity(table) { [TypeColumn] = Type() };

        ShouldBeRefused(Check(table, Create(payload)));
        ShouldBeRefused(Check(table, Update(payload, new Entity(table, Guid.NewGuid()))));
    }

    [Fact]
    public void AnUpdate_OfARowStoredWithATypeOnly_IsRefusedOnTheMergedRow_UnlessItSendsTheId()
    {
        var stored = new Entity("sprk_event", Guid.NewGuid()) { [TypeColumn] = Type() };

        ShouldBeRefused(Check("sprk_event", Update(new Entity("sprk_event") { ["sprk_description"] = "d" }, stored)));
        Check("sprk_event", Update(new Entity("sprk_event") { [IdColumn] = Regarded.ToString("D") }, stored))
            .IsAccepted.Should().BeTrue("the payload completes the stored pair");
    }

    // ── Must not fire ─────────────────────────────────────────────────────────────────────────────────────────────────

    [Theory]
    [InlineData("sprk_communication")]
    [InlineData("sprk_event")]
    [InlineData("sprk_project")]
    public void AWholePair_AnIdOnly_AndNoPair_AreAccepted_OnCreateAndOnUpdate(string table)
    {
        var id = Regarded.ToString("D");
        Entity[] payloads =
        [
            new(table) { [TypeColumn] = Type(), [IdColumn] = id },
            new(table) { [IdColumn] = id },
            new(table) { [TypeColumn] = null, [IdColumn] = id },
            new(table) { [TypeColumn] = null, [IdColumn] = " " },
            new(table) { ["sprk_description"] = "d" },
        ];

        foreach (var payload in payloads)
        {
            Check(table, Create(payload)).IsAccepted.Should().BeTrue();
            Check(table, Update(payload, new Entity(table, Guid.NewGuid()))).IsAccepted.Should().BeTrue();
        }
    }

    [Fact]
    public void AnUpdate_SendingATypeToARowWhoseIdIsStored_IsAccepted_ABlankPayloadIdIncluded()
    {
        var stored = new Entity("sprk_project", Guid.NewGuid()) { [IdColumn] = Regarded.ToString("D") };

        Check("sprk_project", Update(new Entity("sprk_project") { [TypeColumn] = Type() }, stored)).IsAccepted.Should().BeTrue();
        Check("sprk_project", Update(new Entity("sprk_project") { [TypeColumn] = Type(), [IdColumn] = " " }, stored))
            .IsAccepted.Should().BeTrue("the merged row: a blank payload value never hides a stored one (contract §2.1)");
    }

    // ── Through the registry over RecordInvariants.Entries ─────────────────────────────────────────────────────────────

    [Fact]
    public void RowNewSeven_IsRegisteredAfterRowTen_ForExactlyThePairTables()
    {
        TypeOnlyRegardingPairCheck.Order.Should().BeGreaterThan(RecordNumberCheck.Order);
        var entries = RecordInvariants.Entries.Where(e => e.Invariant is TypeOnlyRegardingPairCheck).ToList();
        entries.Select(e => e.TableLogicalName).Should().BeEquivalentTo(Tables);
        entries.Should().AllSatisfy(e => e.Order.Should().Be(TypeOnlyRegardingPairCheck.Order));
    }

    [Theory]
    [InlineData("sprk_communication")]
    [InlineData("sprk_event")]
    [InlineData("sprk_project")]
    public async Task ThroughTheRegistry_ATypeOnlyPairIsRefused_AndAWholeOneIsAccepted(string table)
    {
        var decisions = await RecordNumberFixture.Registry.EvaluateAsync(
            table,
            [
                Writers(new Entity(table) { [TypeColumn] = Type() }),
                Writers(new Entity(table) { [TypeColumn] = Type(), [IdColumn] = Regarded.ToString("D") }),
            ],
            Context);

        decisions[0].Code.Should().Be(TypeOnlyRegardingPairCheck.TypeOnlyPairCode);
        decisions[0].Column.Should().Be(TypeColumn);
        decisions[1].IsAccepted.Should().BeTrue();
    }

    [Fact]
    public async Task ThroughTheRegistry_AMattersLoneRegardingType_IsAccepted()
    {
        var decision = (await RecordNumberFixture.Registry.EvaluateAsync(
            "sprk_matter", [Writers(new Entity("sprk_matter") { [TypeColumn] = Type() })], Context)).Single();

        decision.IsAccepted.Should().BeTrue("the matter is not a pair table: its type stands alone");
    }

    // ── Helpers ───────────────────────────────────────────────────────────────────────────────────────────────────────

    private static EntityReference Type() => new("sprk_recordtype_ref", Guid.Parse("cccccccc-1111-2222-3333-dddddddddddd"));

    private static CheckResult Check(string table, InvariantRow row) =>
        new TypeOnlyRegardingPairCheck(table).Check(row, Context, ReferenceSnapshot.Empty);

    private static InvariantRow Create(Entity payload) => new(payload, InvariantOperation.Create);

    private static InvariantRow Update(Entity payload, Entity stored) => new(payload, InvariantOperation.Update(stored));

    /// <summary>The Create seam's row: the source's columns declared, a legacy number where the table needs one, then the owner bind.</summary>
    private static InvariantRow Writers(Entity payload) =>
        RecordNumberFixture.WithOwnerBind(RecordNumberFixture.WithLegacyNumber(Create(payload) with
        {
            SuppliedColumns = payload.Attributes.Keys.ToFrozenSet(StringComparer.OrdinalIgnoreCase),
        }));

    private static void ShouldBeRefused(CheckResult result)
    {
        result.IsAccepted.Should().BeFalse();
        result.Code.Should().Be(TypeOnlyRegardingPairCheck.TypeOnlyPairCode);
        result.Column.Should().Be(TypeColumn);
        result.Reason.Should().NotContain(Type().Id.ToString("D"), "a reason names the columns, never a value");
    }
}
