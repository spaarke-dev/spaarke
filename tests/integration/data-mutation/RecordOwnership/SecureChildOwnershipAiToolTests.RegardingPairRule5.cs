using System.Text.Json;
using FluentAssertions;
using Microsoft.AspNetCore.Http;
using Microsoft.Xrm.Sdk;
using Spaarke.Dataverse;
using Sprk.Bff.Api.Api;
using Sprk.Bff.Api.Infrastructure.Dataverse;
using Sprk.Bff.Api.Services.Access;
using Xunit;
using Directory = Sprk.Bff.Api.Tests.TestInfrastructure.OwnershipDirectory;

namespace Sprk.Bff.Api.Tests.Integration.DataMutation.RecordOwnership;

/// <summary>
/// spaarkeai-word-add-in-r1 task 157, the update planner's rule 5 on the CALLER filing routes (owner 2026-12-15 "Server fills
/// the type"; field-mapping-r1: the plan's columns are merged before the path's own pair checks): a cross-type move that sends
/// the new id and no type — the Outlook dialog's Change from a matter to a project — is written with the project's type, its
/// display columns derived from the project, and the checks the route asks of a sent type (AppendTo on the catalog row) are
/// asked of the filled one.
/// </summary>
public sealed partial class SecureChildOwnershipAiToolTests
{
    private static readonly Guid Rule5Communication = Guid.Parse("a2470000-0000-4000-8000-000000157005");
    private static readonly Guid Rule5Project = Guid.Parse("a2470000-0000-4000-8000-0000001575b1");
    private static readonly Guid Rule5ProjectType = Guid.Parse("a2470000-0000-4000-8000-0000001575c2");

    /// <summary>The cross-type Change body (office-addins <c>communicationFilingService.buildMoveBody</c>): the project bound, the
    /// matter nulled, the project's id, no type.</summary>
    private static Dictionary<string, object?> MatterToProjectWithNoType() => new()
    {
        ["sprk_RegardingProject@odata.bind"] = $"/sprk_projects({Rule5Project:D})",
        ["sprk_RegardingMatter@odata.bind"] = null,
        ["sprk_regardingrecordid"] = Rule5Project.ToString("D"),
    };

    /// <summary>The project, its catalog row, and the row <paramref name="table"/> <paramref name="id"/> filed to the ordinary
    /// matter by its lookup and its whole pair, as the caller reads it.</summary>
    private void FiledToTheOrdinaryMatter(string table, Guid id)
    {
        _world.WithRecord(table, id, Directory.ChildBu, owningTeam: Directory.ChildTeam, extra: new()
        {
            ["sprk_regardingmatter"] = new EntityReference("sprk_matter", OrdinaryMatter),
        });
        _world.WithRecord("sprk_project", Rule5Project, Directory.ChildBu, owningTeam: Directory.ChildTeam);
        CatalogKnowsTheMatterType();
        _user.RecordTypes[Rule5ProjectType] = "sprk_project";
        _user.RowValues[id] = new()
        {
            ["sprk_regardingrecordid"] = OrdinaryMatter.ToString("D"),
            ["_sprk_regardingrecordtype_value"] = RecordTypeMatter.ToString("D"),
            ["_sprk_regardingmatter_value"] = OrdinaryMatter.ToString("D"),
            ["sprk_regardingrecordname"] = "Acme v. Widget",
        };
        _user.RowValues[Rule5Project] = new() { [RegardingRecordType.GetPrimaryNameField("sprk_project")!] = "Project Alpha" };
    }

    private void ShouldBeWrittenWithTheProjectsTypeAndDisplay(IResult result)
    {
        Status(result).Should().Be(StatusCodes.Status204NoContent, Detail(result));
        var body = _user.Patches.Should().ContainSingle().Subject.Body;
        PatchedColumn(body, SecureRootInheritance.PairTypeColumn).GetString()
            .Should().Be($"/sprk_recordtype_refs({Rule5ProjectType:D})", "the type is the project table's catalog row");
        PatchedColumn(body, SecureRootInheritance.PairIdColumn).GetString().Should().Be(Rule5Project.ToString("D"));
        PatchedColumn(body, "sprk_regardingrecordname").GetString().Should().Be("Project Alpha");
        PatchedColumn(body, "sprk_regardingrecordurl").GetString()
            .Should().Be(RegardingRecordType.BuildRecordUrl("sprk_project", Rule5Project.ToString("D")));
    }

    [Fact]
    public async Task Rule5_CommunicationFiling_MatterToProjectWithNoType_IsWrittenWithTheProjectsTypeAndDisplay()
    {
        FiledToTheOrdinaryMatter("sprk_communication", Rule5Communication);

        var result = await RefileCommunication(Rule5Communication, MatterToProjectWithNoType());

        ShouldBeWrittenWithTheProjectsTypeAndDisplay(result);
    }

    [Fact]
    public async Task Rule5_EventFiling_MatterToProjectWithNoType_IsWrittenWithTheProjectsTypeAndDisplay()
    {
        FiledToTheOrdinaryMatter("sprk_event", Event);

        var result = await RefileEvent(MatterToProjectWithNoType());

        ShouldBeWrittenWithTheProjectsTypeAndDisplay(result);
    }

    [Fact]
    public async Task Rule5_CommunicationFiling_TheFilledTypeIsCheckedAsASentOne_ACatalogRowTheCallerCannotReadIsTheSameUniform404()
    {
        // field-mapping-r1: the plan's columns are merged before the route's own pair checks (KeepRegardingPairWholeAsync runs
        // before RefileAsync), so the pair check reads the FILLED type's catalog row by id as the caller, exactly as it reads a
        // type the caller sent: a row the caller cannot read is the same uniform not-found, nothing written either way. (The
        // AppendTo on the catalog row is Dataverse's own check of the caller's PATCH, which carries the filled type's bind: the
        // must-fire tests above pin that bind in the PATCH body.)
        FiledToTheOrdinaryMatter("sprk_communication", Rule5Communication);
        _user.InvisibleRows.Add(Rule5ProjectType); // read by id; the planner's read by table still finds it

        var filled = await RefileCommunication(Rule5Communication, MatterToProjectWithNoType());
        var sentBody = MatterToProjectWithNoType();
        sentBody["sprk_RegardingRecordType@odata.bind"] = $"/sprk_recordtype_refs({Rule5ProjectType:D})";
        var sent = await RefileCommunication(Rule5Communication, sentBody);

        Status(sent).Should().Be(StatusCodes.Status404NotFound, "the control: a sent type the caller cannot read is the uniform not-found");
        (Status(filled), ReasonCode(filled), Detail(filled)).Should().Be((Status(sent), ReasonCode(sent), Detail(sent)));
        _user.Patches.Should().BeEmpty();
    }

    [Fact]
    public async Task Rule5_CommunicationFiling_ACatalogWithNoProjectRow_FillsNothing_TheWriteGoesAsSent()
    {
        // Must not fire (uac-r2 (c)): the catalog names no row for the project table — no type is added to what is written.
        FiledToTheOrdinaryMatter("sprk_communication", Rule5Communication);
        var asked = new List<string>();
        _user.GetOverride = path =>
        {
            if (!path.StartsWith("sprk_recordtype_refs?", StringComparison.Ordinal))
                return null;
            asked.Add(path);
            return DataverseUserResponse.Ok(200, JsonSerializer.SerializeToElement(new { value = Array.Empty<object>() }));
        };

        await RefileCommunication(Rule5Communication, MatterToProjectWithNoType());

        asked.Should().ContainSingle().Which.Should().Contain("sprk_recordlogicalname eq 'sprk_project'").And.Contain("statecode eq 0");
        foreach (var (_, body) in _user.Patches)
        {
            using var document = JsonDocument.Parse(body);
            document.RootElement.EnumerateObject().Select(p => SecureRootInheritance.NormalizeColumn(p.Name))
                .Should().NotContain(SecureRootInheritance.PairTypeColumn, "no type is filled");
        }
    }
}
