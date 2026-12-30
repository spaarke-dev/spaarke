using FluentAssertions;
using Sprk.Bff.Api.Services.Dataverse;
using Xunit;

namespace Sprk.Bff.Api.Tests.Auth.FieldMapping;

/// <summary>
/// spaarke-ip-module-r1 DEF-40 (uac-r2, 2026-12-22): the stage a new IP right starts in (<see cref="CallerWriteAuthorization.CheckCallerMayCreateAsync"/>) may be
/// named on a create while its column is field-secured, as a locked invoice-family column may: AppendTo on the stage row is still asked AS THE PERSON.
/// The right's two base dates, its filing type, its parent and its family with the stamp may be named too. Every other secured column of the right, and a column of one of these names on any other table, is still
/// refused.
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

    /// <summary>The list, literally: a column is added to it by a decision of its own, never with another list.</summary>
    [Fact]
    public void SecuredColumnsOfANewRight_AreExactlyTheStage_TheTwoDates_TheFilingType_TheParent_AndTheFamilyWithItsStamp() =>
        CallerWriteAuthorization.SecuredColumnsOfANewRight.Should().Equal(
            "sprk_stageid", "sprk_filingdate", "sprk_nationalphaseentrydate", "sprk_filingtypeid", "sprk_parentrightid", "sprk_familyid", "sprk_regardingipfamily");

    [Theory]
    [InlineData("sprk_filingdate", "sprk_applicationnumber")]
    [InlineData("sprk_nationalphaseentrydate", "sprk_nextrenewaldate")]
    [InlineData("sprk_filingtypeid", "sprk_iptype")]
    [InlineData("sprk_parentrightid", "sprk_officeid")]
    [InlineData("sprk_familyid", "sprk_title")]
    [InlineData("sprk_regardingipfamily", "sprk_firstfiling")]
    public async Task AColumnOfTheList_BesideAnotherSecuredColumn_IsRefused_NamingThatOne(string listed, string other)
    {
        _caller.Secured.UnionWith([listed, other]);

        (await MayCreate(RightTable, StageCreate(RightTable, columns: [listed, other]))).Denied
            .Should().Be($"Column '{other}' is field-secured and cannot be set on a record the application creates for you.");
    }

    [Theory]
    [InlineData("prvCreate")]
    [InlineData("prvAppend")]
    public async Task ABaseDateOfANewRight_WithoutCreateOrAppendOnRights_IsRefused(string privilege)
    {
        _caller.Secured.Add("sprk_filingdate");
        var item = StageCreate(RightTable, columns: "sprk_filingdate");
        _caller.Held.Remove(privilege + RightTable);

        (await MayCreate(RightTable, item)).Denied.Should().Contain(privilege + RightTable);
    }

    [Fact]
    public async Task TheListedColumnsOfANewRight_WhileSecured_AreAllowed_AndTheOtherColumnsAreAsked()
    {
        string[] listed = ["sprk_filingdate", "sprk_nationalphaseentrydate", "sprk_filingtypeid", "sprk_parentrightid", "sprk_familyid", "sprk_regardingipfamily"];
        _caller.Secured.UnionWith(listed);

        (await MayCreate(RightTable, StageCreate(RightTable, columns: ["sprk_name", .. listed]))).Succeeded.Should().BeTrue();

        var asked = _caller.Asked.Should().ContainSingle(p => p.Contains("/Attributes", StringComparison.Ordinal)).Subject;
        asked.Should().Contain("'sprk_name'");
        listed.Should().AllSatisfy(c => asked.Should().NotContain(c));
    }

    [Theory]
    [InlineData("sprk_filingdate")]
    [InlineData("sprk_nationalphaseentrydate")]
    [InlineData("sprk_filingtypeid")]
    [InlineData("sprk_parentrightid")]
    [InlineData("sprk_familyid")]
    [InlineData("sprk_regardingipfamily")]
    public async Task AListedColumnOnAnotherTable_IsStillRefused(string column)
    {
        _caller.Secured.Remove(StageColumn);
        _caller.TableName = "sprk_iprenewal";
        _caller.Held.UnionWith(["prvCreatesprk_iprenewal", "prvAppendsprk_iprenewal"]);
        _caller.Secured.Add(column);

        (await MayCreate("sprk_iprenewal", Item([], "sprk_name", column))).Denied
            .Should().Be($"Column '{column}' is field-secured and cannot be set on a record the application creates for you.");
    }

    [Fact]
    public async Task AStageColumnOnAnotherTable_IsStillRefused()
    {
        (await MayCreate("sprk_iprenewal", StageCreate("sprk_iprenewal", columns: "sprk_name"))).Denied
            .Should().Be($"Column '{StageColumn}' is field-secured and cannot be set on a record the application creates for you.");
    }
}
