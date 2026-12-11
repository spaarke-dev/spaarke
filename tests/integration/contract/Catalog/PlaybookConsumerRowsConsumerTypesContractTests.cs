using System.Text.Json;
using FluentAssertions;
using Sprk.Bff.Api.Services.Ai.PublicContracts;
using Xunit;

namespace Sprk.Bff.Api.Tests.Contract.Catalog;

/// <summary>
/// Every Binding row the repo knows about has a <see cref="ConsumerTypes"/> constant. Reads the committed
/// <c>infra/dataverse/sprk_playbookconsumer-rows.json</c> mirror (<c>consumerType</c>) and the dev export
/// <c>scripts/seed-data/ai-content/sprk_playbookconsumer.json</c> (<c>sprk_consumertype</c>) and asserts each
/// distinct consumer type is in <see cref="ConsumerTypes.All"/>.
/// </summary>
/// <remarks>
/// <b>Component Justification (CLAUDE.md §11)</b>: (1) <i>Existing</i> — the per-capability contract tests
/// (<c>IntakeHarnessBindingContractTests</c>, <c>CreateMatterCapabilityContractTests</c>, the invoice/agreement
/// Action tests) each check their own key; nothing checks the whole row set. (2) <i>Extension</i> — one narrowly
/// scoped class in the Catalog contract folder, beside those tests. (3) <i>Cost of doing nothing</i> — a row
/// seeded without a constant makes <see cref="RoutingConsumerTypeHealthCheck"/> report Unhealthy at every boot
/// (fix/ai-catalog-boot-drift: list-tasks, create-todo, create-project, compose-make-concise and
/// compose-rewrite-instruction did exactly that), and nothing caught it before deploy.
/// </remarks>
public class PlaybookConsumerRowsConsumerTypesContractTests
{
    [Fact]
    public void EveryConsumerTypeInTheRowsMirror_IsInConsumerTypesAll()
    {
        var consumerTypes = LoadConsumerTypes(
            Path.Combine("infra", "dataverse", "sprk_playbookconsumer-rows.json"), "consumerType");

        consumerTypes.Should().NotBeEmpty("the mirror carries the Binding table's rows");
        consumerTypes.Should().BeSubsetOf(ConsumerTypes.All,
            "RoutingConsumerTypeHealthCheck reports a Binding row whose consumer type is not in All as Unhealthy");
    }

    [Fact]
    public void EveryConsumerTypeInTheDevSeedExport_IsInConsumerTypesAll()
    {
        var consumerTypes = LoadConsumerTypes(
            Path.Combine("scripts", "seed-data", "ai-content", "sprk_playbookconsumer.json"), "sprk_consumertype");

        consumerTypes.Should().NotBeEmpty("the dev export carries the live Binding table's rows");
        consumerTypes.Should().BeSubsetOf(ConsumerTypes.All,
            "RoutingConsumerTypeHealthCheck reports a Binding row whose consumer type is not in All as Unhealthy");
    }

    [Theory]
    [InlineData(ConsumerTypes.ListTasks, "list-tasks")]
    [InlineData(ConsumerTypes.CreateTodo, "create-todo")]
    [InlineData(ConsumerTypes.CreateProject, "create-project")]
    [InlineData(ConsumerTypes.ComposeMakeConcise, "compose-make-concise")]
    [InlineData(ConsumerTypes.ComposeRewriteInstruction, "compose-rewrite-instruction")]
    public void BootDriftConstants_MatchTheirRowKeys_AndAreInAll(string constant, string rowKey)
    {
        constant.Should().Be(rowKey, "the clients dispatch by this exact string");
        ConsumerTypes.All.Should().Contain(constant);
    }

    [Fact]
    public void ConsumerTypesAll_HasNoDuplicates() =>
        ConsumerTypes.All.Should().OnlyHaveUniqueItems();

    // ── Plumbing ───────────────────────────────────────────────────────────────────────────────────

    private static string[] LoadConsumerTypes(string relativePath, string propertyName)
    {
        using var doc = JsonDocument.Parse(File.ReadAllText(Path.Combine(FindRepoRoot(), relativePath)));
        return doc.RootElement.GetProperty("rows").EnumerateArray()
            .Select(r => r.GetProperty(propertyName).GetString())
            .Where(t => !string.IsNullOrWhiteSpace(t))
            .Select(t => t!.Trim())
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .OrderBy(t => t, StringComparer.Ordinal)
            .ToArray();
    }

    private static string FindRepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null)
        {
            if (File.Exists(Path.Combine(dir.FullName, "Spaarke.sln")))
                return dir.FullName;
            dir = dir.Parent;
        }
        throw new InvalidOperationException("Could not locate the repo root (Spaarke.sln).");
    }
}
