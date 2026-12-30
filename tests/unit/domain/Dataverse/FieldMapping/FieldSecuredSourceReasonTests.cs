using System.Text.Json;
using FluentAssertions;
using Moq;
using Spaarke.Dataverse;
using Spaarke.Dataverse.FieldMapping;
using Sprk.Bff.Api.Infrastructure.Dataverse;
using Sprk.Bff.Api.Services.Dataverse.FieldMapping;
using Sprk.Bff.Api.Services.RecordCreation;
using Xunit;

namespace Sprk.Bff.Api.Tests.Domain.Dataverse.FieldMapping;

/// <summary>
/// field-mapping-server-write-path-r1 DI-052 (#3280) — the create's step-3 warning for a value that is not copied from a rule's
/// SOURCE column says WHY: a column the source table does not have ("not found") is no longer called field-secured. What is
/// copied does not change: both reasons put the column in the not-copied set (fail closed). One test per reason, each driving
/// the real metadata read (<c>RecordCreationService.SecuredColumnsAsync</c>) and the words the warning takes from the answer.
/// </summary>
public class FieldSecuredSourceReasonTests
{
    private const string Table = "sprk_matter";

    private static FieldMappingRuleEntity Rule(string source, string target) => new()
    {
        Id = Guid.NewGuid(),
        Name = target,
        SourceField = source,
        TargetField = target,
        MappingType = CreateTimeFieldMapping.MappingTypeCopy,
        IsActive = true,
    };

    private static IDataverseUserClient MetadataAnswering(params object[] attributes)
    {
        var body = JsonSerializer.SerializeToElement(new { value = attributes });
        var user = new Mock<IDataverseUserClient>();
        user.Setup(u => u.GetAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(DataverseUserResponse.Ok(200, body));
        return user.Object;
    }

    [Fact]
    public async Task ASourceColumnTheTableDoesNotHave_IsNotCopied_AndTheWarningSaysItWasNotFound()
    {
        var user = MetadataAnswering(new { LogicalName = "sprk_realcolumn", IsSecured = false });
        var rules = new[] { Rule("sprk_missing", "sprk_description") };

        var answer = await RecordCreationService.SecuredColumnsAsync(user, Table, ["sprk_missing"], CancellationToken.None);

        answer.Should().NotBeNull();
        answer!.Secured.Should().Contain("sprk_missing", "a column that cannot be found is still not copied (fail closed)");
        answer.NotFound.Should().Contain("sprk_missing");
        FieldSecuredSourceRule.NotCopiedReasonFor(rules, "sprk_description", answer)
            .Should().Be(FieldSecuredSourceRule.SourceColumnNotFoundReason)
            .And.NotContain("field-secured");
    }

    [Fact]
    public async Task AFieldSecuredSourceColumn_IsNotCopied_AndTheWarningSaysItIsFieldSecured()
    {
        var user = MetadataAnswering(new { LogicalName = "sprk_secret", IsSecured = true });
        var rules = new[] { Rule("sprk_secret", "sprk_description") };

        var answer = await RecordCreationService.SecuredColumnsAsync(user, Table, ["sprk_secret"], CancellationToken.None);

        answer.Should().NotBeNull();
        answer!.Secured.Should().Contain("sprk_secret");
        answer.NotFound.Should().BeEmpty("the table has the column; it is secured, not missing");
        FieldSecuredSourceRule.NotCopiedReasonFor(rules, "sprk_description", answer)
            .Should().Be(FieldSecuredSourceRule.NotCopiedReason);
    }

    [Fact]
    public async Task AColumnAnsweredWithoutIsSecured_StillReadsAsFieldSecured_NotAsMissing()
    {
        var user = MetadataAnswering(new { LogicalName = "sprk_unstated" });
        var rules = new[] { Rule("sprk_unstated", "sprk_description") };

        var answer = await RecordCreationService.SecuredColumnsAsync(user, Table, ["sprk_unstated"], CancellationToken.None);

        answer!.Secured.Should().Contain("sprk_unstated");
        answer.NotFound.Should().BeEmpty();
        FieldSecuredSourceRule.NotCopiedReasonFor(rules, "sprk_description", answer)
            .Should().Be(FieldSecuredSourceRule.NotCopiedReason);
    }
}
