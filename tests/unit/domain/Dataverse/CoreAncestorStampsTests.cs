using FluentAssertions;
using Microsoft.Xrm.Sdk;
using Spaarke.Dataverse;
using Xunit;

namespace Sprk.Bff.Api.Tests.Domain.Dataverse;

/// <summary>
/// The stamp rule shared by the BFF single path (<c>CoreAncestorResolver.ApplyStamps</c>) and the onboarding bulk path,
/// pinned as it moved to <c>Spaarke.Dataverse</c> (data-onboarding task 015 step 3). <c>CoreAncestorResolverTests</c>
/// covers the BFF callers (both <c>ApplyStamps</c> overloads and <c>DeriveForHostAsync</c>) and their FR-26 gap warning.
/// </summary>
/// <remarks>Pure, no I/O: <c>tests/unit/domain/**</c> (ADR-038 §2 path 6).</remarks>
public class CoreAncestorStampsTests
{
    private static readonly Guid Matter = Guid.Parse("11111111-1111-1111-1111-111111111111");
    private static readonly Guid Project = Guid.Parse("22222222-2222-2222-2222-222222222222");
    private static readonly Guid ServiceRequest = Guid.Parse("33333333-3333-3333-3333-333333333333");

    private static readonly CoreAncestorStamp MatterStamp = new("sprk_matter", "sprk_regardingmatter", Matter);
    private static readonly CoreAncestorStamp ProjectStamp = new("sprk_project", "sprk_regardingproject", Project);
    private static readonly CoreAncestorStamp ServiceRequestStamp =
        new("sprk_servicerequest", "sprk_regardingservicerequest", ServiceRequest);

    [Fact(DisplayName = "Task 015 step 3: writes each stamp the host can store, skips the bound target (any case), returns the rest in order")]
    public void Apply_WritesSkipsAndReturnsUnstampable()
    {
        var written = new List<(string Column, EntityReference Reference)>();
        var hostColumns = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "sprk_regardingmatter", "sprk_regardingproject" };

        var unstampable = CoreAncestorStamps.Apply(
            [ProjectStamp, ServiceRequestStamp, MatterStamp],
            hostColumns,
            skipEntityType: "SPRK_PROJECT",
            (column, reference) => written.Add((column, reference)));

        written.Should().ContainSingle();
        written[0].Column.Should().Be("sprk_regardingmatter");
        written[0].Reference.LogicalName.Should().Be("sprk_matter");
        written[0].Reference.Id.Should().Be(Matter);
        unstampable.Should().Equal(ServiceRequestStamp);
    }

    [Fact(DisplayName = "Task 015 step 3: with no skip, every stamp the host can store is written and none is returned")]
    public void Apply_NoSkip_WritesEveryStorableStamp()
    {
        var row = new Entity("sprk_event");
        var hostColumns = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
            { "sprk_regardingmatter", "sprk_regardingproject", "sprk_regardingservicerequest" };

        var unstampable = CoreAncestorStamps.Apply(
            [MatterStamp, ProjectStamp], hostColumns, skipEntityType: null, (column, reference) => row[column] = reference);

        unstampable.Should().BeEmpty();
        row.GetAttributeValue<EntityReference>("sprk_regardingmatter").Id.Should().Be(Matter);
        row.GetAttributeValue<EntityReference>("sprk_regardingproject").Id.Should().Be(Project);
        row.Attributes.Should().HaveCount(2);
    }

    [Fact(DisplayName = "Task 015 step 3: a host with none of the columns writes nothing and returns every stamp")]
    public void Apply_HostWithoutColumns_ReturnsEveryStamp()
    {
        var writes = 0;

        var unstampable = CoreAncestorStamps.Apply(
            [MatterStamp, ProjectStamp], new HashSet<string>(), skipEntityType: null, (_, _) => writes++);

        writes.Should().Be(0);
        unstampable.Should().Equal(MatterStamp, ProjectStamp);
    }
}
