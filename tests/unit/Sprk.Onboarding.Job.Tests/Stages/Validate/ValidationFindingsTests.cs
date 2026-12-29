using FluentAssertions;
using Sprk.Onboarding.Job.Registry;
using Sprk.Onboarding.Job.Stages.Validate;
using Sprk.Onboarding.Job.Tests.Staging;
using Xunit;

namespace Sprk.Onboarding.Job.Tests.Stages.Validate;

/// <summary>Task 034: a finding stands in the count of a table, or it is not taken.</summary>
public class ValidationFindingsTests
{
    private static RowFinding Finding(string table) =>
        new(table, new StagedRowPosition(0, 1), "1", RowFindingSeverity.Rejected, "sample-code", "Sample reason.");

    [Fact]
    public async Task AFindingForATableOfTheSummary_IsCountedAndListed()
    {
        await using var csv = new RowsCsv(new InMemoryStagingStore(), MappedRowsFixture.Batch);
        var findings = new ValidationFindings(csv, ["sprk_matter"], new HashSet<string>());

        await findings.AddAsync("schema", Finding("sprk_matter"), CancellationToken.None);

        findings.Rejected("sprk_matter").Should().ContainSingle();
        (await csv.WriteAsync(CancellationToken.None)).Rows.Should().Be(1);
    }

    [Fact]
    public async Task AFindingForAnotherTable_Throws_AndIsNotListed()
    {
        await using var csv = new RowsCsv(new InMemoryStagingStore(), MappedRowsFixture.Batch);
        var findings = new ValidationFindings(csv, ["sprk_matter"], new HashSet<string>());

        var add = async () => await findings.AddAsync("schema", Finding("contact"), CancellationToken.None);

        await add.Should().ThrowAsync<InvalidOperationException>();
        (await csv.WriteAsync(CancellationToken.None)).Rows.Should().Be(0);
    }
}
