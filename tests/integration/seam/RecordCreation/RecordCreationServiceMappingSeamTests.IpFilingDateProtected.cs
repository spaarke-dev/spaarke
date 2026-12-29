using FluentAssertions;
using Sprk.Bff.Api.Services.RecordCreation;
using Xunit;

namespace Sprk.Bff.Api.Tests.Seam.RecordCreation;

/// <summary>spaarke-ip-module-r1: a right's two base dates (filing date, national-phase entry date) are never filled by a mapping rule: they are
/// mapping-protected on the right, and only there. The generic update refuses them already (fixed after create, <c>IpBaseDateGenericPathTests</c>).</summary>
public sealed partial class RecordCreationServiceMappingSeamTests
{
    [Fact(DisplayName = "IP base dates: a mapping rule aimed at a right's filing date or entry date is skipped; another table's or another date's is not")]
    public void AMappingRule_AimedAtABaseDate_IsSkipped()
    {
        IReadOnlySet<string> Protected(string table) => RecordCreationService.ProtectedFromMapping(table, RecordTableRules.Get(table), null);

        Protected("sprk_ipright").Should().Contain(["sprk_filingdate", "sprk_nationalphaseentrydate"]).And.NotContain("sprk_targetfilingdate");
        Protected("sprk_ipfamily").Should().NotContain("sprk_filingdate").And.NotContain("sprk_nationalphaseentrydate");
    }

    [Theory(DisplayName = "IP base dates: a post-mapping default aimed at one is an argument error, and the create still takes the caller's own")]
    [InlineData("sprk_filingdate")]
    [InlineData("sprk_nationalphaseentrydate")]
    public async Task PostMappingDefault_ABaseDate_IsAnArgumentError(string column)
    {
        var act = () => Service().CreateAsync(
            Request("sprk_ipright", new Dictionary<string, object?> { ["sprk_name"] = "Widget" }, mapping: true) with
            {
                PostMappingDefaults = new Dictionary<string, object?> { [column] = "2023-06-01" },
            },
            AsCaller(), CancellationToken.None);

        (await act.Should().ThrowAsync<ArgumentException>()).Which.Message.Should().Contain(column).And.Contain("field mapping never writes it");
        _creates.Should().BeEmpty();
        RecordTableRules.RefuseWriterOnlyColumns("sprk_ipright", [column]).Should().BeNull("a person or the wizard gives it on the create");
    }
}
