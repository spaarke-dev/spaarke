using FluentAssertions;
using Microsoft.Xrm.Sdk;
using Sprk.Bff.Api.Services.RecordCreation;
using Xunit;
using Directory = Sprk.Bff.Api.Tests.TestInfrastructure.OwnershipDirectory;

namespace Sprk.Bff.Api.Tests.Seam.RecordCreation;

/// <summary>spaarke-ip-module-r1: a right's filing type and its parent right are never filled by a mapping rule: they are mapping-protected on the right. The create
/// takes the ones the caller names; the generic update refuses them already (fixed after create).</summary>
public sealed partial class RecordCreationServiceMappingSeamTests
{
    private static readonly Guid MappedTarget = Guid.Parse("a0140000-0000-4000-8000-0000000000e1");
    private static readonly Guid CallersTarget = Guid.Parse("a0140000-0000-4000-8000-0000000000e2");
    private static readonly Guid TheOffice = Guid.Parse("a0140000-0000-4000-8000-0000000000e3");

    /// <summary>A right under its family, with a rule aimed at <paramref name="column"/> and one at an ordinary column.</summary>
    private async Task<(RecordCreationOutcome Outcome, Dictionary<string, object?> Fields)> CreateWithARuleAimedAt(string column, string targetTable, string? binding)
    {
        var (request, _) = ARightUnderItsFamily(
            new() { ["sprk_source"] = new EntityReference(targetTable, MappedTarget), ["sprk_title"] = "From the family" },
            [Rule("sprk_source", column, Lookup), Rule("sprk_title", "sprk_title", Text)],
            Body());
        _user.Columns["sprk_ipright"][column] = ("Lookup", true);
        _scripted.Held.UnionWith([$"prvAppendTo{targetTable}", "prvAppendTosprk_countryregion_ref"]);
        TheRow("sprk_countryregion_ref", TheOffice, new() { ["sprk_st3code"] = "TT", ["sprk_officekind"] = 100000000, ["sprk_treatypct"] = true });
        foreach (var id in new[] { MappedTarget, CallersTarget })
        {
            if (targetTable == "sprk_ipright")
            {
                _world.WithRecord(targetTable, id, Directory.ChildBu, isSecure: false, owningTeam: Directory.IpOwnerTeam);
                _scripted.RowValues[id] = new Dictionary<string, object?> { ["sprk_familyid"] = RightsFamily };
                continue;
            }

            TheRow(targetTable, id, new()
            {
                ["sprk_code"] = "TEST-PAT-APP",
                ["sprk_iptype"] = 659490000,
                ["sprk_officecodes"] = null,
                ["sprk_treatygroup"] = 659490005,
                ["sprk_route"] = 659490000,
                ["sprk_parentrule"] = 659490000,
                ["sprk_parentsameoffice"] = false,
                ["sprk_identitydiscriminator"] = "UP",
            });
        }

        var outcome = await Service().CreateAsync(request, AsCaller(), CancellationToken.None);
        return (outcome, _creates.SingleOrDefault().Fields?.ToDictionary(f => f.Key, f => (object?)f.Value) ?? []);

        Dictionary<string, object?> Body()
        {
            var body = new Dictionary<string, object?> { ["sprk_OfficeId@odata.bind"] = $"/sprk_countryregion_refs({TheOffice:D})" };
            if (binding is not null)
                body[binding] = $"/{targetTable}s({CallersTarget:D})";
            return body;
        }
    }

    [Theory(DisplayName = "IP filing type and parent: a create-time rule aimed at one fills nothing and gives the warning; another column of the profile is filled")]
    [InlineData("sprk_filingtypeid", "sprk_ipfilingtype_ref")]
    [InlineData("sprk_parentrightid", "sprk_ipright")]
    public async Task CreateAsync_ARuleAimedAtTheFilingTypeOrTheParent_FillsNothing_WithTheWarning(string column, string targetTable)
    {
        var (outcome, fields) = await CreateWithARuleAimedAt(column, targetTable, binding: null);

        outcome.Succeeded.Should().BeTrue(outcome.Refusal?.Detail);
        fields.Keys.Should().NotContain(k => Normalized(k).StartsWith(Normalized(column), StringComparison.Ordinal));
        StringOf(fields, "sprk_title").Should().Be("From the family");
        outcome.MappingWarnings.Should().ContainSingle(w => w.Code == RecordCreationWarning.MappingRuleSkippedCode && w.Detail.Contains(column));
    }

    /// <summary>A right always has a family by then, so what shows the protection of the family is the warning: without it the rule is only passed over.</summary>
    [Theory(DisplayName = "IP family: a create-time rule aimed at it or at its stamp gives the warning, and the family the caller names is kept")]
    [InlineData("sprk_familyid")]
    [InlineData("sprk_regardingipfamily")]
    public async Task CreateAsync_ARuleAimedAtTheFamily_GivesTheWarning_AndTheCallersFamilyIsKept(string column)
    {
        var (request, _) = ARightUnderItsFamily(
            new() { ["sprk_source"] = new EntityReference(FamilyTable, MappedTarget), ["sprk_title"] = "From the family" },
            [Rule("sprk_source", column, Lookup), Rule("sprk_title", "sprk_title", Text)]);
        _user.Columns["sprk_ipright"][column] = ("Lookup", true);

        var outcome = await Service().CreateAsync(request, AsCaller(), CancellationToken.None);

        outcome.Succeeded.Should().BeTrue(outcome.Refusal?.Detail);
        var fields = _creates.Should().ContainSingle().Subject.Fields.ToDictionary(f => f.Key, f => (object?)f.Value);
        StringOf(fields, "sprk_FamilyId@odata.bind").Should().Be($"/sprk_ipfamilies({RightsFamily:D})");
        StringOf(fields, "sprk_title").Should().Be("From the family");
        outcome.MappingWarnings.Should().ContainSingle(w => w.Code == RecordCreationWarning.MappingRuleSkippedCode && w.Detail.Contains(column));
        fields.Values.Select(v => $"{v}").Should().NotContain(v => v.Contains($"{MappedTarget:D}"), "the rule's family is nowhere on the new right");
        RecordTableRules.RefuseWriterOnlyColumns("sprk_ipright", ["sprk_familyid"]).Should().BeNull("a person or the wizard gives it on the create");
    }

    [Theory(DisplayName = "IP filing type and parent: the one the caller names on the create is kept, beside a rule aimed at it")]
    [InlineData("sprk_filingtypeid", "sprk_ipfilingtype_ref", "sprk_FilingTypeId@odata.bind")]
    [InlineData("sprk_parentrightid", "sprk_ipright", "sprk_ParentRightId@odata.bind")]
    public async Task CreateAsync_TheCallersOwnFilingTypeOrParent_IsKept(string column, string targetTable, string binding)
    {
        var (outcome, fields) = await CreateWithARuleAimedAt(column, targetTable, binding);

        outcome.Succeeded.Should().BeTrue(outcome.Refusal?.Detail);
        StringOf(fields, binding).Should().Be($"/{targetTable}s({CallersTarget:D})");
        RecordTableRules.RefuseWriterOnlyColumns("sprk_ipright", [column]).Should().BeNull("a person or the wizard gives it on the create");
    }
}
