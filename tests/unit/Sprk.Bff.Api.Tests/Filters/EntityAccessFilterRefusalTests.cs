using FluentAssertions;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.AspNetCore.Mvc;
using Sprk.Bff.Api.Api.Filters;
using Xunit;

namespace Sprk.Bff.Api.Tests.Filters;

/// <summary>
/// The 403 that <see cref="EntityAccessFilter"/> answers when a caller lacks the rights to file a document against a record
/// (<see cref="EntityAccessFilter.InsufficientRightsProblem"/>). The Office task pane keys its notification title off
/// <c>errorCode</c> and shows <c>detail</c>; support reads <c>entityType</c> and <c>correlationId</c>. A refusal that drops any of
/// those still answers 403, so it is pinned here field by field rather than by status alone (#1821).
/// </summary>
public class EntityAccessFilterRefusalTests
{
    private const string CorrelationId = "0HN7-trace-1821";

    private static ProblemDetails Refusal(string? entityType = "sprk_matter")
    {
        var result = EntityAccessFilter.InsufficientRightsProblem(entityType, CorrelationId);

        var problem = result.Should().BeOfType<ProblemHttpResult>().Subject;
        problem.StatusCode.Should().Be(StatusCodes.Status403Forbidden);
        return problem.ProblemDetails;
    }

    [Fact(DisplayName = "Insufficient rights: the refusal is titled Forbidden")]
    public void InsufficientRights_TitleIsForbidden() =>
        Refusal().Title.Should().Be("Forbidden");

    [Fact(DisplayName = "Insufficient rights: the refusal carries the RFC 7231 403 type")]
    public void InsufficientRights_TypeIsRfc7231Forbidden() =>
        Refusal().Type.Should().Be("https://tools.ietf.org/html/rfc7231#section-6.5.3");

    [Fact(DisplayName = "Insufficient rights: errorCode is OFFICE_009, the code the task pane maps to Access Denied")]
    public void InsufficientRights_ErrorCodeExtension() =>
        Refusal().Extensions.Should().ContainKey("errorCode").WhoseValue.Should().Be("OFFICE_009");

    [Fact(DisplayName = "Insufficient rights: reasonCode names the denial reason")]
    public void InsufficientRights_ReasonCodeExtension() =>
        Refusal().Extensions.Should().ContainKey("reasonCode").WhoseValue.Should().Be("insufficient_rights");

    [Fact(DisplayName = "Insufficient rights: entityType echoes the type the request named")]
    public void InsufficientRights_EntityTypeExtension() =>
        Refusal("sprk_project").Extensions.Should().ContainKey("entityType").WhoseValue.Should().Be("sprk_project");

    [Fact(DisplayName = "Insufficient rights: correlationId is the request's trace identifier")]
    public void InsufficientRights_CorrelationIdExtension() =>
        Refusal().Extensions.Should().ContainKey("correlationId").WhoseValue.Should().Be(CorrelationId);

    [Fact(DisplayName = "Insufficient rights: detail names the missing Append To permission and a remedy")]
    public void InsufficientRights_DetailNamesPermissionAndRemedy()
    {
        var detail = Refusal().Detail;

        detail.Should().Contain("Append To");
        detail.Should().ContainAny("administrator", "owner");
    }

    [Fact(DisplayName = "Insufficient rights: exactly the four documented extensions are published, none under an empty key")]
    public void InsufficientRights_PublishesExactlyTheDocumentedExtensions() =>
        Refusal().Extensions.Keys.Should().BeEquivalentTo(
            new[] { "errorCode", "reasonCode", "entityType", "correlationId" });
}
