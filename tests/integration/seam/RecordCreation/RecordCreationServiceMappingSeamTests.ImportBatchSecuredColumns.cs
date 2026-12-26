using FluentAssertions;
using Sprk.Bff.Api.Services.RecordCreation;
using Sprk.Bff.Api.Tests.TestInfrastructure;
using Xunit;

namespace Sprk.Bff.Api.Tests.Seam.RecordCreation;

/// <summary>
/// spaarke-data-onboarding-r1 task 049 (uac-r2 DEF-45): a field mapping at create never fills a column that decides whether an import
/// batch may load. The create of the table is refused before the mapping profile is read, for each column of
/// <see cref="Spaarke.Dataverse.Onboarding.ImportBatchSecuredColumns"/>, whether a rule copies it or sets it as a default.
/// </summary>
public sealed partial class RecordCreationServiceMappingSeamTests
{
    public static TheoryData<string> ImportBatchSecured => ImportBatchSecuredColumnCases.All();

    [Theory(DisplayName = "049 (must fire): a create of an import batch whose mapping profile fills a secured column is refused, the profile unread")]
    [MemberData(nameof(ImportBatchSecured))]
    public async Task CreateAsync_AMappingOntoAnImportBatchesSecuredColumn_IsRefused(string column)
    {
        var type = ImportBatchSecuredColumnCases.LookupOf(column) is null ? Text : Lookup;
        Profile("sprk_matter", ImportBatchSecuredColumnCases.Table,
            Rule("sprk_matterdescription", column, type), Rule(null, column, type, Default, "1"));

        var outcome = await Service().CreateAsync(
            Request(ImportBatchSecuredColumnCases.Table, new Dictionary<string, object?> { ["sprk_name"] = "Batch" },
                mappingSource: ("sprk_matter", OrdinaryMatter)),
            AsCaller(), CancellationToken.None);

        outcome.Succeeded.Should().BeFalse();
        outcome.Refusal!.Code.Should().Be(RecordCreationRefusal.TableUnsupportedCode);
        _creates.Should().BeEmpty();
        _sourceReads.Should().BeEmpty();
        _journal.Should().BeEmpty("neither the profile nor the source is read");
    }
}
