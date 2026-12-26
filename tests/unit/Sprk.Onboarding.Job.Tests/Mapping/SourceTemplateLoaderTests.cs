using FluentAssertions;
using Xunit;

namespace Sprk.Onboarding.Job.Tests.Mapping;

/// <summary>Task 032 (spec FR-12): a source template is read from its folder through the definition's own loader.</summary>
public sealed class SourceTemplateLoaderTests : IDisposable
{
    private readonly MappingFixture _fixture = new();

    public void Dispose() => _fixture.Dispose();

    [Fact]
    public async Task LoadAsync_KnownSourceSystem_GivesTheDefinitionAndTheFilesBesideItByName()
    {
        var template = await _fixture.Templates.LoadAsync("sample-system");

        template!.Mapping.Errors.Should().BeEmpty();
        template.Mapping.Definition!.Source.System.Should().Be("sample-system");
        template.Files.Companions.Keys.Should().BeEquivalentTo("docket-crosswalk.yaml", "code-lists/status.yaml");
        template.Files.Companions["docket-crosswalk.yaml"].Should().Contain("sample_renewal");

        (await _fixture.Versions.SaveAsync("acme1", template.Files)).Version!.Version.Should().Be(1, "a template is what a customer's first version starts from");
    }

    [Theory]
    [InlineData("unknown-system")]
    [InlineData("..")]
    [InlineData("sample-system/code-lists")]
    [InlineData("SAMPLE-SYSTEM")]
    [InlineData("")]
    public async Task LoadAsync_NoTemplateOfThatName_GivesNull(string sourceSystem) =>
        (await _fixture.Templates.LoadAsync(sourceSystem)).Should().BeNull();

    [Fact]
    public async Task LoadAsync_InvalidMappingFile_GivesTheLineAndTheReason()
    {
        var template = await _fixture.Templates.LoadAsync("broken-system");

        template!.Mapping.Definition.Should().BeNull();
        var error = template.Mapping.Errors.Should().ContainSingle().Subject;
        error.Line.Should().Be(MappingFixture.LineOf(template.Files.Definition, "no_such_function"));
        error.Reason.Should().StartWith("There is no function 'no_such_function'.");
    }
}
