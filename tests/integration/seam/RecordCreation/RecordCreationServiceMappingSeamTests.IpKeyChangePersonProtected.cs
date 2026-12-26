using FluentAssertions;
using Sprk.Bff.Api.Services.Ip;
using Xunit;

namespace Sprk.Bff.Api.Tests.Seam.RecordCreation;

/// <summary>spaarke-ip-module-r1 "last changed by": the person who changed a right (<see cref="IpKeyChangePerson"/>) is mapping-protected, so a
/// post-mapping default aimed at it is an argument error, as for the closed reason.</summary>
public sealed partial class RecordCreationServiceMappingSeamTests
{
    [Fact(DisplayName = "Key change person: a post-mapping default aimed at the person is an argument error (mapping never writes it)")]
    public async Task PostMappingDefault_TheKeyChangePerson_IsAnArgumentError()
    {
        var act = () => Service().CreateAsync(
            Request("sprk_ipright", new Dictionary<string, object?> { ["sprk_name"] = "Widget" }, mapping: true) with
            {
                PostMappingDefaults = new Dictionary<string, object?> { [IpKeyChangePerson.Column] = Guid.NewGuid() },
            },
            AsCaller(), CancellationToken.None);

        (await act.Should().ThrowAsync<ArgumentException>()).Which.Message.Should()
            .Contain(IpKeyChangePerson.Column).And.Contain("field mapping never writes it");
        _creates.Should().BeEmpty();
    }
}
