using FluentAssertions;
using Sprk.Bff.Api.Services.Dataverse;
using Xunit;

namespace Sprk.Bff.Api.Tests.Auth.FieldMapping;

/// <summary>
/// spaarke-ip-module-r1 DEF-40 (uac-r2, 2026-12-22): the stage a new IP right starts in (<see cref="CallerWriteAuthorization.StageOfANewRight"/>) may be
/// named on a create while its column is field-secured, as a locked invoice-family column may: AppendTo on the stage row is still asked AS THE PERSON.
/// Every other secured column of the right, and a column of that name on any other table, is still refused.
/// </summary>
public partial class CallerChecksConcurrencyTests
{
    private const string RightTable = "sprk_ipright";
    private const string StageColumn = "sprk_stageid";

    /// <summary>A create of <paramref name="table"/> naming a stage row the person may append to (unless said), the stage column secured.</summary>
    private DataverseWriteItemMapper.MappedItem StageCreate(string table, bool appendable = true, params string[] columns)
    {
        _caller.TableName = table;
        _caller.RelatedTables.Add("sprk_ipstage_ref");
        _caller.Held.UnionWith([$"prvCreate{table}", $"prvAppend{table}"]);
        _caller.Secured.Add(StageColumn);
        var stage = Guid.NewGuid();
        _caller.Existing.Add(stage);
        if (appendable)
            _caller.Appendable.Add(stage);
        return Item([new DataverseWriteItemMapper.MappedLookup(StageColumn, "sprk_ipstage_ref", "sprk_ipstage_refs", stage)], columns);
    }

    private Task<OwnedChildWrite.Outcome> MayCreate(string table, DataverseWriteItemMapper.MappedItem item) =>
        CallerWriteAuthorization.CheckCallerMayCreateAsync(_caller, Me, table, item, null, CancellationToken.None);

    [Fact]
    public void StageOfANewRight_IsThatOneColumnOfThatOneTable() =>
        CallerWriteAuthorization.StageOfANewRight.Should().Be((RightTable, StageColumn));

    [Fact]
    public async Task StageOfANewRight_WhileSecured_IsAllowed_AndAppendToOnTheStageIsAskedAsThePerson()
    {
        var item = StageCreate(RightTable, columns: "sprk_name");

        (await MayCreate(RightTable, item)).Succeeded.Should().BeTrue();

        _caller.Asked.Where(p => p.Contains("/Attributes", StringComparison.Ordinal)).Should().ContainSingle()
            .Which.Should().Contain("'sprk_name'").And.NotContain(StageColumn);
        _caller.Asked.Should().Contain(p => p.Contains("RetrievePrincipalAccess", StringComparison.Ordinal)
            && p.Contains(item.Lookups[0].RecordId.ToString("D"), StringComparison.Ordinal));
    }

    [Fact]
    public async Task StageOfANewRight_ThePersonMayNotAppendTo_IsRefused()
    {
        var outcome = await MayCreate(RightTable, StageCreate(RightTable, appendable: false));

        outcome.Succeeded.Should().BeFalse();
        outcome.RefusedColumn.Should().Be(StageColumn);
    }

    [Theory]
    [InlineData("sprk_lifecycle")]
    [InlineData("sprk_closedreasonid")]
    [InlineData("sprk_name")]
    public async Task AnotherSecuredColumnOfTheRight_IsStillRefused(string column)
    {
        _caller.Secured.Add(column);

        (await MayCreate(RightTable, StageCreate(RightTable, columns: column))).Denied
            .Should().Be($"Column '{column}' is field-secured and cannot be set on a record the application creates for you.");
    }

    [Fact]
    public async Task AStageColumnOnAnotherTable_IsStillRefused()
    {
        (await MayCreate("sprk_iprenewal", StageCreate("sprk_iprenewal", columns: "sprk_name"))).Denied
            .Should().Be($"Column '{StageColumn}' is field-secured and cannot be set on a record the application creates for you.");
    }
}
