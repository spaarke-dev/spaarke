using FluentAssertions;
using Sprk.Bff.Api.Services.RecordCreation;
using Xunit;

namespace Sprk.Bff.Api.Tests.Seam.RecordCreation;

/// <summary>spaarke-ip-module-r1: a right's filing date is never copied by a mapping rule: it is mapping-protected on the right, and only there. The
/// generic update refuses it already (fixed after create, <c>IpBaseDateGenericPathTests</c>).</summary>
public sealed partial class RecordCreationServiceMappingSeamTests
{
    [Fact(DisplayName = "IP filing date: a mapping rule aimed at a right's filing date is skipped; another table's is not; the entry date still maps")]
    public void AMappingRule_AimedAtTheFilingDate_IsSkipped()
    {
        IReadOnlySet<string> Protected(string table) => RecordCreationService.ProtectedFromMapping(table, RecordTableRules.Get(table), null);

        Protected("sprk_ipright").Should().Contain("sprk_filingdate").And.NotContain("sprk_nationalphaseentrydate").And.NotContain("sprk_targetfilingdate");
        Protected("sprk_ipfamily").Should().NotContain("sprk_filingdate");
    }

    [Fact(DisplayName = "IP filing date: a post-mapping default aimed at it is an argument error, and the create still takes the caller's own")]
    public async Task PostMappingDefault_TheFilingDate_IsAnArgumentError()
    {
        var act = () => Service().CreateAsync(
            Request("sprk_ipright", new Dictionary<string, object?> { ["sprk_name"] = "Widget" }, mapping: true) with
            {
                PostMappingDefaults = new Dictionary<string, object?> { ["sprk_filingdate"] = "2023-06-01" },
            },
            AsCaller(), CancellationToken.None);

        (await act.Should().ThrowAsync<ArgumentException>()).Which.Message.Should().Contain("sprk_filingdate").And.Contain("field mapping never writes it");
        _creates.Should().BeEmpty();
        RecordTableRules.RefuseWriterOnlyColumns("sprk_ipright", ["sprk_filingdate"]).Should().BeNull("a person gives it on the create");
    }
}
