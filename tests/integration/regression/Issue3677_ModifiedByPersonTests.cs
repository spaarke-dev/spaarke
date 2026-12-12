// Regression anchor for GitHub issue #3677, "Modified by" half (owner decision 2026-12-07). Document search left modifiedBy empty:
// modifiedby on a document is usually the BFF's application user (the BFF writes rows app-only), so #3677's first fix could not name
// a person. The BFF now stamps sprk_modifiedbyperson on the changes a person makes, and the search reads, in one round trip:
//   (a) the modifiedby user's name when that user is a person (no applicationid) — a person's own form / client edit is the latest;
//   (b) otherwise the stamped sprk_modifiedbyperson's name;
//   (c) otherwise nothing. Never the application user.
// A caller who is not an internal systemuser gets neither name (the one withholding step that clears createdBy).
//
// The route, the authorization filter and the search service are real; Dataverse's batched details read is a real Entity (the shape
// the query's left-outer link returns) through the real DataverseServiceClientImpl.MapToDocumentEntity. The query builders pin which
// columns and which link the read asks for, without a Dataverse connection.

using FluentAssertions;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Query;
using Spaarke.Dataverse;
using Sprk.Bff.Api.Tests.AccessControl;
using Xunit;
using static Sprk.Bff.Api.Tests.Integration.Regression.Issue3677_SearchCreatedByPersonTests;

namespace Sprk.Bff.Api.Tests.Integration.Regression;

public sealed class Issue3677_ModifiedByPersonTests
{
    private const string AppUserName = "Spaarke BFF Application";
    private const string ModifierName = "Mo Modifier";
    private const string StampedName = "Stella Stamped";

    private static readonly Guid ModifierId = Guid.Parse("3677bbbb-0000-4000-8000-0000000000c3");
    private static readonly Guid StampedId = Guid.Parse("3677bbbb-0000-4000-8000-0000000000d4");
    private static readonly Guid AppUserId = Guid.Parse("3677bbbb-0000-4000-8000-0000000000e5");

    private static string Alias(string column) => $"{DataverseServiceClientImpl.ModifierLinkAlias}.{column}";

    /// <summary>
    /// A document row as the details query returns it. <paramref name="modifiedByIsPerson"/> says who the modifiedby user is: a person
    /// (the left-outer link matched a user with no applicationid, so only systemuserid comes back) or an application user (the link
    /// carries its applicationid). <paramref name="stampedPerson"/> is the name in sprk_modifiedbyperson, or null when it is empty.
    /// </summary>
    private static Entity Row(bool modifiedByIsPerson, string? stampedPerson)
    {
        var row = new Entity("sprk_document", Guid.NewGuid())
        {
            ["sprk_documentname"] = "Master Services Agreement",
            ["createdon"] = new DateTime(2026, 11, 1, 0, 0, 0, DateTimeKind.Utc),
            ["modifiedon"] = new DateTime(2026, 11, 2, 0, 0, 0, DateTimeKind.Utc),
        };

        var modifierId = modifiedByIsPerson ? ModifierId : AppUserId;
        var modifierName = modifiedByIsPerson ? ModifierName : AppUserName;
        row["modifiedby"] = new EntityReference("systemuser", modifierId) { Name = modifierName };
        row.FormattedValues["modifiedby"] = modifierName;
        row[Alias("systemuserid")] = new AliasedValue("systemuser", "systemuserid", modifierId);
        row[Alias("fullname")] = new AliasedValue("systemuser", "fullname", modifierName);
        // accessmode comes with the link: 0 = Read-Write (an interactive person); an application user is Non-interactive (4).
        row[Alias("accessmode")] = new AliasedValue("systemuser", "accessmode", new OptionSetValue(modifiedByIsPerson ? 0 : 4));
        if (!modifiedByIsPerson)
        {
            row[Alias("applicationid")] = new AliasedValue("systemuser", "applicationid", Guid.NewGuid());
        }

        if (stampedPerson is not null)
        {
            row[DocumentModifierPersonColumn.LogicalName] = new EntityReference("systemuser", StampedId) { Name = "Reference " + stampedPerson };
            row.FormattedValues[DocumentModifierPersonColumn.LogicalName] = stampedPerson;
        }

        return row;
    }

    [Fact]
    public async Task Search_ModifiedByIsAPerson_ShowsThatPersonsName_EvenWithAStampedModifierPerson()
    {
        await using var host = await SearchHost.StartAsync(NarrowingCallerMode.Internal);
        var id = host.Add(Row(modifiedByIsPerson: true, stampedPerson: StampedName));

        var row = await host.SearchOnlyRowAsync(id);

        row["modifiedBy"].Should().NotBeNull("the search service copies the modifier onto the row");
        row["modifiedBy"]!.GetValue<string>().Should().Be(ModifierName, "a person's direct edit is the latest change, so (a) wins over (b)");
    }

    [Fact]
    public async Task Search_ModifiedByIsTheAppUser_ShowsTheStampedModifierPerson()
    {
        await using var host = await SearchHost.StartAsync(NarrowingCallerMode.Internal);
        var id = host.Add(Row(modifiedByIsPerson: false, stampedPerson: StampedName));

        var row = await host.SearchOnlyRowAsync(id);

        row["modifiedBy"].Should().NotBeNull();
        row["modifiedBy"]!.GetValue<string>().Should().Be(StampedName);
        row["modifiedBy"]!.GetValue<string>().Should().NotBe(AppUserName);
    }

    [Fact]
    public async Task Search_ModifiedByIsTheAppUserAndNobodyIsStamped_HasAnEmptyModifiedBy_NeverTheAppUser()
    {
        await using var host = await SearchHost.StartAsync(NarrowingCallerMode.Internal);
        var id = host.Add(Row(modifiedByIsPerson: false, stampedPerson: null));

        var row = await host.SearchOnlyRowAsync(id);

        row["modifiedBy"]?.GetValue<string>().Should().BeNullOrEmpty("the app user is never shown as who modified a document");
    }

    [Theory]
    [InlineData(NarrowingCallerMode.External)]
    [InlineData(NarrowingCallerMode.LookupFault)]
    [InlineData(NarrowingCallerMode.ExternalFlagFault)]
    public async Task Search_ACallerWhoIsNotAnInternalUser_GetsNoModifierName_EvenWhenThereIsNoCreatorName(NarrowingCallerMode mode)
    {
        await using var host = await SearchHost.StartAsync(mode);
        // No sprk_createdbyperson on the row: the modifier is the only name on the page, so the withholding step must trigger on it.
        var id = host.Add(Row(modifiedByIsPerson: true, stampedPerson: StampedName));

        var row = await host.SearchOnlyRowAsync(id);

        row["modifiedBy"]?.GetValue<string>().Should().BeNullOrEmpty(
            "a caller flagged external, or one whose flag cannot be read, is not shown who modified the document");
        row["name"]?.GetValue<string>().Should().NotBeNullOrEmpty("the row itself is still returned");
    }

    [Fact]
    public void BuildDocumentSearchDetailsQuery_AsksForTheModifierPersonAndTheApplicationIdLink_NotTheOnBehalfByColumns()
    {
        var query = DataverseServiceClientImpl.BuildDocumentSearchDetailsQuery([Guid.NewGuid()]);

        AssertModifierRead(query);
    }

    [Fact]
    public void BuildDocumentsByLookupQuery_AsksForTheModifierPersonAndTheApplicationIdLink_NotTheOnBehalfByColumns()
    {
        var query = DataverseServiceClientImpl.BuildDocumentsByLookupQuery("sprk_matter", Guid.NewGuid(), excludeDocumentId: null, limit: 50);

        AssertModifierRead(query);
    }

    private static void AssertModifierRead(QueryExpression query)
    {
        query.ColumnSet.Columns.Should().Contain([DocumentModifierPersonColumn.LogicalName, "modifiedby"]);
        query.ColumnSet.Columns.Should().NotContain(["createdby", "createdonbehalfby", "modifiedonbehalfby"]);

        // One left-outer link, in the same round trip: no second query per row.
        var link = query.LinkEntities.Should().ContainSingle().Subject;
        link.LinkFromEntityName.Should().Be("sprk_document");
        link.LinkFromAttributeName.Should().Be("modifiedby");
        link.LinkToEntityName.Should().Be("systemuser");
        link.LinkToAttributeName.Should().Be("systemuserid");
        link.JoinOperator.Should().Be(JoinOperator.LeftOuter);
        link.EntityAlias.Should().Be(DataverseServiceClientImpl.ModifierLinkAlias);
        link.Columns.Columns.Should().Contain(["applicationid", "systemuserid"]);
    }

    [Fact]
    public void MapToDocumentEntity_ARowReadWithoutTheLink_UsesTheStampedPerson_NotTheModifiedByUser()
    {
        // A path that does not join the modifier (so it cannot tell a person from an application user) must not guess: modifiedby's
        // own name is never used, only the stamped person.
        var row = Row(modifiedByIsPerson: true, stampedPerson: StampedName);
        row.Attributes.Remove(Alias("systemuserid"));
        row.Attributes.Remove(Alias("fullname"));

        DataverseServiceClientImpl.MapToDocumentEntity(row).ModifiedBy.Should().Be(StampedName);
    }

    [Fact]
    public void MapToDocumentEntity_APersonWithoutAFormattedValueOrReferenceName_UsesTheLinkedFullName()
    {
        var row = Row(modifiedByIsPerson: true, stampedPerson: null);
        row.FormattedValues.Remove("modifiedby");
        row["modifiedby"] = new EntityReference("systemuser", ModifierId);

        DataverseServiceClientImpl.MapToDocumentEntity(row).ModifiedBy.Should().Be(ModifierName);
    }
}
