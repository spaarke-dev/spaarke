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
/// Create and Update, and its place in <see cref="RecordInvariants.Entries"/>. It also pins the one reading of the pair that row
/// NEW-8 shares, through both checks.
/// </summary>
/// <remarks>Pure functions and an in-memory registry: <c>tests/unit/domain/**</c> (ADR-038 §2 path 6).</remarks>
public class TypeOnlyRegardingPairCheckTests
{
    private const string TypeColumn = RecordColumnSets.RegardingPairTypeColumn;
    private const string IdColumn = RecordColumnSets.RegardingPairIdColumn;

    private static readonly string[] Tables = ["sprk_communication", "sprk_event", "sprk_project"];

    private static readonly Guid Regarded = Guid.Parse("aaaaaaaa-1111-2222-3333-bbbbbbbbbbbb");

    private const string Zero = "00000000-0000-0000-0000-000000000000";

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
        TypeOnlyRegardingPairCheck.IdOnlyPairCode.Should().Be("invariant.NEW-7.id_only_pair");
        TypeOnlyRegardingPairCheck.UnusablePairCode.Should().Be("invariant.NEW-7.unusable_pair");
        TypeOnlyRegardingPairCheck.UndecidedCode.Should().Be("invariant.NEW-7.undecided");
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

    [Theory]
    [MemberData(nameof(BlankIds))]
    public void AnIdWithABlankType_IsRefused_OnCreateAndOnUpdate(string table, string? blank)
    {
        // The id keeps its value; the type is absent, null or blank text.
        var payload = new Entity(table) { [IdColumn] = Regarded.ToString("D"), [TypeColumn] = blank };
        var noTypeKey = new Entity(table) { [IdColumn] = Regarded.ToString("D") };

        foreach (var sent in new[] { payload, noTypeKey })
        {
            ShouldBeRefused(Check(table, Create(sent)), TypeOnlyRegardingPairCheck.IdOnlyPairCode, IdColumn);
            ShouldBeRefused(
                Check(table, Update(sent, new Entity(table, Guid.NewGuid()))), TypeOnlyRegardingPairCheck.IdOnlyPairCode, IdColumn);
        }
    }

    // ── Update: the payload only ──────────────────────────────────────────────────────────────────────────────────────

    [Theory]
    [InlineData("sprk_communication")]
    [InlineData("sprk_event")]
    [InlineData("sprk_project")]
    public void AnUpdate_NamingNeitherHalf_IsNotJudged_WhateverTheStoredPair(string table)
    {
        Entity[] stored =
        [
            new(table, Guid.NewGuid()) { [TypeColumn] = Type() },
            new(table, Guid.NewGuid()) { [IdColumn] = Regarded.ToString("D") },
            new(table, Guid.NewGuid()) { [TypeColumn] = Type(), [IdColumn] = "not-an-id" },
        ];
        Entity[] payloads =
        [
            new(table) { ["sprk_description"] = "d" },
            new(table) { [TypeColumn] = null, [IdColumn] = " " },
        ];

        foreach (var held in stored)
        {
            foreach (var payload in payloads)
            {
                Check(table, Update(payload, held)).IsAccepted.Should().BeTrue("the payload names neither half");
                new RegardingRecordUrlCheck(table).Check(Update(payload, held), Context, ReferenceSnapshot.Empty)
                    .IsAccepted.Should().BeTrue("row NEW-8 agrees");
            }
        }
    }

    [Theory]
    [InlineData("sprk_communication")]
    [InlineData("sprk_event")]
    [InlineData("sprk_project")]
    public async Task ThroughTheRegistry_AnUpdateOfARowStoredTypeOnly_ThatNamesNeitherHalf_IsAccepted(string table)
    {
        var stored = new Entity(table, Guid.NewGuid()) { [TypeColumn] = Type() };

        var decision = (await RecordNumberFixture.Registry.EvaluateAsync(
            table, [OwnerFixture.AsLoaded(Update(new Entity(table) { ["sprk_description"] = "d" }, stored))], Context)).Single();

        decision.IsAccepted.Should().BeTrue();
    }

    [Theory]
    [InlineData("sprk_communication")]
    [InlineData("sprk_event")]
    [InlineData("sprk_project")]
    public void AnUpdate_NamingOneHalf_IsRefused_EvenWhenTheOtherIsStored_ABlankOtherHalfIncluded(string table)
    {
        // The bulk writer sends no blank value, so the new half would be written beside the stored one.
        var storedId = new Entity(table, Guid.NewGuid()) { [IdColumn] = Regarded.ToString("D") };
        var storedType = new Entity(table, Guid.NewGuid()) { [TypeColumn] = Type() };

        ShouldBeRefused(Check(table, Update(new Entity(table) { [TypeColumn] = Type() }, storedId)));
        ShouldBeRefused(Check(table, Update(new Entity(table) { [TypeColumn] = Type(), [IdColumn] = " " }, storedId)));
        ShouldBeRefused(
            Check(table, Update(new Entity(table) { [IdColumn] = Regarded.ToString("D") }, storedType)),
            TypeOnlyRegardingPairCheck.IdOnlyPairCode, IdColumn);
        ShouldBeRefused(
            Check(table, Update(new Entity(table) { [IdColumn] = Regarded.ToString("D"), [TypeColumn] = null }, storedType)),
            TypeOnlyRegardingPairCheck.IdOnlyPairCode, IdColumn);
    }

    // ── A pair that names no record, or cannot be read: one reading for NEW-7 and NEW-8 ───────────────────────────────

    /// <summary>type value, id value, NEW-7's code, the column at fault, NEW-8's code for a URL sent beside them.</summary>
    public static TheoryData<object, object, string, string, string> BadPairs()
    {
        const string unusable = TypeOnlyRegardingPairCheck.UnusablePairCode;
        const string mismatch = RegardingRecordUrlCheck.RecordUrlMismatchCode;
        var id = Regarded.ToString("D");
        var account = new EntityReference("account", Type().Id);
        var accountByKey = new EntityReference("account", new KeyAttributeCollection { { "accountnumber", "A-1" } });

        return new()
        {
            { Type(), "not-an-id", unusable, IdColumn, mismatch },
            { Type(), Zero, unusable, IdColumn, mismatch },
            { Type(), "{" + Zero + "}", unusable, IdColumn, mismatch },
            { Type(), Guid.Empty, unusable, IdColumn, mismatch },
            { Type(), 42, unusable, IdColumn, mismatch },
            { account, id, unusable, TypeColumn, mismatch },
            { accountByKey, id, unusable, TypeColumn, mismatch },
            { new EntityReference("sprk_recordtype_ref", Guid.Empty), id, unusable, TypeColumn, mismatch },
            { Type().Id, id, unusable, TypeColumn, mismatch },
            { "/sprk_recordtype_refs(" + Type().Id.ToString("D") + ")", id, unusable, TypeColumn, mismatch },
            {
                TypeByAlternateKey(), id,
                TypeOnlyRegardingPairCheck.UndecidedCode, TypeColumn, RegardingRecordUrlCheck.UndecidedCode
            },
        };
    }

    [Theory]
    [MemberData(nameof(BadPairs))]
    public void ABadPair_IsRefusedByBothChecks_OnEveryTable_OnCreateAndOnUpdate(
        object type, object id, string code, string column, string urlCode)
    {
        const string url = "/main.aspx?pagetype=entityrecord&etn=sprk_matter&id=aaaaaaaa-1111-2222-3333-bbbbbbbbbbbb";
        foreach (var table in Tables)
        {
            var pair = new Entity(table) { [TypeColumn] = type, [IdColumn] = id };
            var withUrl = new Entity(table) { [TypeColumn] = type, [IdColumn] = id, [RecordColumnSets.RegardingRecordUrlColumn] = url };
            var stored = new Entity(table, Guid.NewGuid());

            foreach (var row in new[] { Create(pair), Update(pair, stored) })
                ShouldBeRefused(Check(table, row), code, column);

            var byUrl = new RegardingRecordUrlCheck(table);
            foreach (var row in new[] { Create(withUrl), Update(withUrl, stored), Update(pair, stored) })
            {
                var result = byUrl.Check(row, Context, ReferenceSnapshot.Empty);
                result.IsAccepted.Should().BeFalse();
                result.Code.Should().Be(urlCode);
                byUrl.FactsNeeded(row, Context).Should().BeEmpty("a pair that cannot be read asks no fact");
            }
        }
    }

    [Fact]
    public void ATypeBoundByAlternateKey_WithNoId_IsTypeOnly_AndWithNoType_TheIdIsIdOnly()
    {
        ShouldBeRefused(Check("sprk_event", Create(new Entity("sprk_event") { [TypeColumn] = TypeByAlternateKey() })));
        ShouldBeRefused(
            Check("sprk_event", Create(new Entity("sprk_event") { [TypeColumn] = TypeByAlternateKey(), [IdColumn] = " " })));
        ShouldBeRefused(
            Check("sprk_event", Create(new Entity("sprk_event") { [IdColumn] = "not-an-id" })),
            TypeOnlyRegardingPairCheck.IdOnlyPairCode, IdColumn);
    }

    public static TheoryData<object> GoodIds() => new()
    {
        "aaaaaaaa-1111-2222-3333-bbbbbbbbbbbb",
        "AAAAAAAA-1111-2222-3333-BBBBBBBBBBBB",
        "  {aaaaaaaa-1111-2222-3333-bbbbbbbbbbbb} ",
        Guid.Parse("aaaaaaaa-1111-2222-3333-bbbbbbbbbbbb"),
    };

    [Theory]
    [MemberData(nameof(GoodIds))]
    public void AnIdInAnyForm_AndACatalogReferenceInAnyCase_AreAWholePair(object id)
    {
        var type = new EntityReference("SPRK_RecordType_Ref", Type().Id);
        foreach (var table in Tables)
        {
            var payload = new Entity(table) { [TypeColumn] = type, [IdColumn] = id };
            Check(table, Create(payload)).IsAccepted.Should().BeTrue();
            Check(table, Update(payload, new Entity(table, Guid.NewGuid()))).IsAccepted.Should().BeTrue();
        }
    }

    // ── Must not fire ─────────────────────────────────────────────────────────────────────────────────────────────────

    [Theory]
    [InlineData("sprk_communication")]
    [InlineData("sprk_event")]
    [InlineData("sprk_project")]
    public void AWholePair_AndNoPair_AreAccepted_OnCreateAndOnUpdate(string table)
    {
        var id = Regarded.ToString("D");
        Entity[] payloads =
        [
            new(table) { [TypeColumn] = Type(), [IdColumn] = id },
            new(table) { [TypeColumn] = null, [IdColumn] = " " },
            new(table) { ["sprk_description"] = "d" },
        ];

        foreach (var payload in payloads)
        {
            Check(table, Create(payload)).IsAccepted.Should().BeTrue();
            Check(table, Update(payload, new Entity(table, Guid.NewGuid()))).IsAccepted.Should().BeTrue();
        }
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
        // Row 4 (slice 4d-2) asks which table the whole pair's type names; a matter is filled and accepted.
        var registry = new RecordInvariantRegistry(
            RecordInvariants.Entries, [RecordNumberFixture.NoNumberTaken, RecordNumberFixture.EveryParentStandard, new TypeNamesTheMatter(), .. OwnerFixture.Loaders(new Dictionary<Guid, string> { [Type().Id] = "sprk_matter" })]);

        var decisions = await registry.EvaluateAsync(
            table,
            [
                Writers(new Entity(table) { [TypeColumn] = Type() }),
                Writers(new Entity(table) { [TypeColumn] = Type(), [IdColumn] = Regarded.ToString("D") }),
            ],
            Context);

        decisions[0].Code.Should().Be(TypeOnlyRegardingPairCheck.TypeOnlyPairCode);
        decisions[0].Column.Should().Be(TypeColumn);
        // Slice 4e: a project is loaded unfiled, so a whole pair on one waits for the re-file pass.
        decisions[1].Code.Should().Be(table == "sprk_project" ? ProjectPairCheck.RefileCode : null);
    }

    [Fact]
    public async Task ThroughTheRegistry_AMattersLoneRegardingType_IsAccepted()
    {
        var decision = (await RecordNumberFixture.Registry.EvaluateAsync(
            "sprk_matter", [Writers(new Entity("sprk_matter") { [TypeColumn] = Type() })], Context)).Single();

        decision.IsAccepted.Should().BeTrue("the matter is not a pair table: its type stands alone");
    }

    // ── Helpers ───────────────────────────────────────────────────────────────────────────────────────────────────────

    private sealed class TypeNamesTheMatter : ReferenceFactLoader<Guid, string>
    {
        public override ReferenceFactKind<Guid, string> Kind => RegardingRecordUrlCheck.RecordTypeTable;

        protected override Task<IReadOnlyDictionary<Guid, string>> LoadAsync(
            IReadOnlyCollection<Guid> keys, InvariantWriteContext context, CancellationToken ct) =>
            Task.FromResult<IReadOnlyDictionary<Guid, string>>(keys.ToDictionary(k => k, _ => "sprk_matter"));
    }

    private static EntityReference Type() => new("sprk_recordtype_ref", Guid.Parse("cccccccc-1111-2222-3333-dddddddddddd"));

    private static EntityReference TypeByAlternateKey() =>
        new("sprk_recordtype_ref", new KeyAttributeCollection { { "sprk_recordlogicalname", "sprk_matter" } });

    private static CheckResult Check(string table, InvariantRow row) =>
        new TypeOnlyRegardingPairCheck(table).Check(row, Context, ReferenceSnapshot.Empty);

    /// <summary>Slice 4e-2: the pair is what the row is filed by, so the advice is always to complete it, on every table.</summary>
    [Theory]
    [InlineData("sprk_communication")]
    [InlineData("sprk_event")]
    [InlineData("sprk_project")]
    public void HalfAPair_IsCompletedFromTheSource_AndNeverDropped(string table)
    {
        foreach (var half in new[]
                 {
                     new Entity(table) { [TypeColumn] = Type() },
                     new Entity(table) { [IdColumn] = Regarded.ToString("D") },
                 })
        {
            foreach (var row in new[] { Create(half), Update(half, new Entity(table, Guid.NewGuid())) })
            {
                Check(table, row).Reason.Should()
                    .Contain("complete the pair from the source record and do not drop it")
                    .And.Contain("a person decides when the source has only half")
                    .And.NotContainEquivalentOf("neither").And.NotContainEquivalentOf("without the pair").And.NotContainEquivalentOf("leave");
            }
        }
    }

    private static InvariantRow Create(Entity payload) => new(payload, InvariantOperation.Create);

    private static InvariantRow Update(Entity payload, Entity stored) => new(payload, InvariantOperation.Update(stored));

    /// <summary>The Create seam's row: the source's columns declared, a legacy number where the table needs one, then the owner bind.</summary>
    private static InvariantRow Writers(Entity payload) =>
        RecordNumberFixture.WithOwnerBind(RecordNumberFixture.WithLegacyNumber(Create(payload) with
        {
            SuppliedColumns = payload.Attributes.Keys.ToFrozenSet(StringComparer.OrdinalIgnoreCase),
        }));

    private static void ShouldBeRefused(
        CheckResult result, string code = TypeOnlyRegardingPairCheck.TypeOnlyPairCode, string column = TypeColumn)
    {
        result.IsAccepted.Should().BeFalse();
        result.Code.Should().Be(code);
        result.Column.Should().Be(column);
        result.Reason.Should().NotContain(Type().Id.ToString("D"), "a reason names the columns, never a value")
            .And.NotContain(Regarded.ToString("D")).And.NotContain("not-an-id").And.NotContain("account")
            .And.NotContain("sprk_matter");
    }
}
