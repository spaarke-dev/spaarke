using FluentAssertions;
using Microsoft.Xrm.Sdk;
using Spaarke.Dataverse.Invariants;
using Spaarke.Dataverse.Ip;
using Spaarke.Dataverse.Ip.Registration;
using Xunit;

namespace Sprk.Bff.Api.Tests.Domain.Ip;

/// <summary>
/// spaarke-ip-module-r1 (one renewal history, D6): the registry check that requires the computed renewal row id
/// (<see cref="IpRenewalRowIdCheck"/>), run through the REAL registry over the SHARED entries. Domain-logic tests (ADR-038): no
/// mocks, no I/O.
/// </summary>
public class IpRenewalRowIdCheckTests
{
    private const string Table = IpRenewalRowIdCheck.Table;
    private const string RightColumn = IpRenewalRowIdCheck.RightColumn;
    private const string DesignColumn = IpRenewalRowIdCheck.DesignItemColumn;
    private const string PeriodColumn = IpRenewalRowIdCheck.PeriodColumn;
    private const string IdColumn = IpRenewalRowIdCheck.IdColumn;

    private static readonly Guid Right = Guid.Parse("11111111-2222-4333-8444-555555555555");
    private static readonly Guid Design = Guid.Parse("aaaaaaaa-bbbb-4ccc-8ddd-eeeeeeeeeeee");
    private static readonly Guid Other = Guid.Parse("a0420000-0000-4000-8000-000000000001");

    private static EntityReference RightRef(Guid id) => new("sprk_ipright", id);

    private static EntityReference DesignRef(Guid id) => new("sprk_ipdesignitem", id);

    private static Entity Renewal(Guid id, params (string Column, object? Value)[] columns)
    {
        var row = new Entity(Table, id);
        foreach (var (column, value) in columns)
            row[column] = value;
        return row;
    }

    private static Entity Valid(bool withDesignItem = false, int period = 4)
    {
        var row = Renewal(IpRenewalRowId.RowIdOf(Right, withDesignItem ? Design : null, period), (RightColumn, RightRef(Right)), (PeriodColumn, period));
        if (withDesignItem)
            row[DesignColumn] = DesignRef(Design);
        return row;
    }

    private static async Task<InvariantRowDecision> DecideAsync(Entity row, InvariantOperation operation)
    {
        var registry = new RecordInvariantRegistry(IpInvariantRegistration.Entries, []);
        var context = new InvariantWriteContext(new InvariantPrincipal.SystemPrincipal("test"), "corr-renewal-row-id");
        return (await registry.EvaluateAsync(Table, [new InvariantRow(row, operation)], context, CancellationToken.None)).Single();
    }

    private static Task<InvariantRowDecision> CreateAsync(Entity row) => DecideAsync(row, InvariantOperation.Create);

    private static void ShouldRefuse(InvariantRowDecision decision, string code, string column)
    {
        decision.IsAccepted.Should().BeFalse();
        decision.Code.Should().Be(code);
        decision.Column.Should().Be(column);
    }

    [Theory]
    [InlineData(false, 1)]
    [InlineData(false, 200)]
    [InlineData(true, 1)]
    [InlineData(true, 200)]
    public async Task ACreate_AtTheComputedId_IsAccepted_WithAndWithoutTheIdColumn(bool withDesignItem, int period)
    {
        var row = Valid(withDesignItem, period);
        (await CreateAsync(row)).IsAccepted.Should().BeTrue();

        row[IdColumn] = row.Id;
        (await CreateAsync(row)).IsAccepted.Should().BeTrue();
    }

    [Fact]
    public async Task ACreate_WithAnEmptyDesignItemColumn_IsTheRightLevelRow()
    {
        var row = Valid();
        row[DesignColumn] = null;

        (await CreateAsync(row)).IsAccepted.Should().BeTrue();
    }

    [Fact]
    public async Task ACreate_AtAnyOtherId_IsRefused()
    {
        var ids = new Dictionary<string, Guid>
        {
            ["an empty id"] = Guid.Empty,
            ["an unrelated id"] = Other,
            ["another right's"] = IpRenewalRowId.RowIdOf(Other, Design, 4),
            ["another period's"] = IpRenewalRowId.RowIdOf(Right, Design, 5),
            ["the right-level row's"] = IpRenewalRowId.RowIdOf(Right, null, 4),
            ["another design item's"] = IpRenewalRowId.RowIdOf(Right, Other, 4),
        };
        foreach (var (_, id) in ids)
        {
            var row = Valid(withDesignItem: true);
            row.Id = id;
            ShouldRefuse(await CreateAsync(row), IpRefusalCodes.RenewalRowIdInvalid, IdColumn);
        }

        var rightLevel = Valid();
        rightLevel.Id = IpRenewalRowId.RowIdOf(Right, Design, 4);
        ShouldRefuse(await CreateAsync(rightLevel), IpRefusalCodes.RenewalRowIdInvalid, IdColumn);
    }

    [Fact]
    public async Task ACreate_WhoseIdColumnIsNotTheSameId_IsRefused()
    {
        foreach (var supplied in new object?[] { Other, Guid.Empty, null, "text" })
        {
            var row = Valid();
            row[IdColumn] = supplied;
            ShouldRefuse(await CreateAsync(row), IpRefusalCodes.RenewalRowIdInvalid, IdColumn);
        }

        var onlyTheColumn = Valid();
        onlyTheColumn[IdColumn] = onlyTheColumn.Id;
        onlyTheColumn.Id = Guid.Empty;
        ShouldRefuse(await CreateAsync(onlyTheColumn), IpRefusalCodes.RenewalRowIdInvalid, IdColumn);
    }

    [Fact]
    public async Task ACreate_WithNoRight_IsRefused()
    {
        var absent = Valid();
        absent.Attributes.Remove(RightColumn);
        ShouldRefuse(await CreateAsync(absent), IpRefusalCodes.RenewalIdentityIncomplete, RightColumn);

        var empty = Valid();
        empty[RightColumn] = null;
        ShouldRefuse(await CreateAsync(empty), IpRefusalCodes.RenewalIdentityIncomplete, RightColumn);
    }

    /// <summary>The row sits at the id computed for the period it names, so only the period itself is at fault.</summary>
    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    [InlineData(IpRenewalRowId.MaxPeriod + 1)]
    public async Task ACreate_WithAPeriodOutsideTheRange_IsRefused(int period) =>
        ShouldRefuse(await CreateAsync(Valid(period: period)), IpRefusalCodes.RenewalIdentityIncomplete, PeriodColumn);

    [Fact]
    public async Task ACreate_WithNoReadablePeriod_IsRefused()
    {
        foreach (var value in new object?[] { null, "4", 4.0m })
        {
            var row = Valid();
            row[PeriodColumn] = value;
            ShouldRefuse(await CreateAsync(row), IpRefusalCodes.RenewalIdentityIncomplete, PeriodColumn);
        }

        var absent = Valid();
        absent.Attributes.Remove(PeriodColumn);
        ShouldRefuse(await CreateAsync(absent), IpRefusalCodes.RenewalIdentityIncomplete, PeriodColumn);
    }

    /// <summary>A lookup bound by alternate key, an empty reference and an empty GUID: supplied, with no id to decide on.</summary>
    private static object[] WithoutId(string table) => [new EntityReference(table, "sprk_code", "KEY-1"), new EntityReference(table, Guid.Empty), Guid.Empty];

    [Theory]
    [InlineData(RightColumn, "sprk_ipright")]
    [InlineData(DesignColumn, "sprk_ipdesignitem")]
    public async Task ALookupSuppliedWithoutAnId_IsUndecided_OnACreateAndAnUpdate(string column, string target)
    {
        foreach (var value in WithoutId(target))
        {
            var created = Valid();
            created[column] = value;
            ShouldRefuse(await CreateAsync(created), IpRefusalCodes.CheckFailed, column);

            var update = Renewal(Valid().Id, (column, value));
            ShouldRefuse(await DecideAsync(update, InvariantOperation.Update(Valid(withDesignItem: true))), IpRefusalCodes.CheckFailed, column);
        }
    }

    [Fact]
    public async Task AnUpdate_OfOtherColumns_IsAccepted()
    {
        var stored = Valid(withDesignItem: true);

        (await DecideAsync(Renewal(stored.Id, ("sprk_name", "Year 4")), InvariantOperation.Update(stored))).IsAccepted.Should().BeTrue();
        (await DecideAsync(Renewal(stored.Id, ("sprk_name", "Year 4")), InvariantOperation.Update(Renewal(stored.Id)))).IsAccepted
            .Should().BeTrue("the payload names none of the three, so the stored values are not needed");
    }

    [Fact]
    public async Task AnUpdate_ThatChangesTheRightDesignItemOrPeriod_IsRefused()
    {
        var changes = new (string Column, object? Value)[]
        {
            (RightColumn, RightRef(Other)), (RightColumn, null),
            (DesignColumn, DesignRef(Other)), (DesignColumn, null),
            (PeriodColumn, 5), (PeriodColumn, null), (PeriodColumn, "4"),
        };
        foreach (var (column, value) in changes)
        {
            var stored = Valid(withDesignItem: true);
            ShouldRefuse(await DecideAsync(Renewal(stored.Id, (column, value)), InvariantOperation.Update(stored)),
                IpRefusalCodes.RenewalIdentityFixed, column);
        }
    }

    [Fact]
    public async Task AnUpdate_ThatNamesTheStoredValues_IsAccepted()
    {
        var stored = Valid(withDesignItem: true);
        var same = Renewal(stored.Id, (RightColumn, RightRef(Right)), (DesignColumn, DesignRef(Design)), (PeriodColumn, 4));
        (await DecideAsync(same, InvariantOperation.Update(stored))).IsAccepted.Should().BeTrue();

        var rightLevel = Valid();
        rightLevel[DesignColumn] = null;
        (await DecideAsync(Renewal(rightLevel.Id, (DesignColumn, null)), InvariantOperation.Update(rightLevel))).IsAccepted.Should().BeTrue();
    }

    [Fact]
    public async Task AnUpdate_ThatNamesAColumnTheStoredRowDoesNotCarry_IsRefused()
    {
        var stored = Valid();
        foreach (var (column, value) in new (string, object?)[] { (RightColumn, RightRef(Right)), (DesignColumn, null), (PeriodColumn, 4) })
        {
            ShouldRefuse(await DecideAsync(Renewal(stored.Id, (column, value)), InvariantOperation.Update(Renewal(stored.Id))),
                IpRefusalCodes.RenewalIdentityFixed, column);
        }
    }
}
