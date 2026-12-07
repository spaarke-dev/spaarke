using System.Text.Json;
using FluentAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using Sprk.Bff.Api.Services.Ai;
using Sprk.Bff.Api.Services.Ai.Context;
using Sprk.Bff.Api.Services.Ai.LinearConsumers;
using Sprk.Bff.Api.Services.Ai.PublicContracts;
using Xunit;

namespace Sprk.Bff.Api.Tests.Services.Ai.PublicContracts;

/// <summary>
/// Issue #2776: the CREATE-TASK-FROM-EMAIL output schema is strict, so <c>dueDate</c> is now a REQUIRED key that is
/// <c>null</c> when the email states no deadline (it used to be omitted). A null <c>dueDate</c> must reach the enrichment
/// step exactly like a missing one: a candidate with NO deadline, which is created immediately rather than held for
/// human confirmation (NFR-06 / ADR-015: only a concretely stated date makes a candidate deadline-bearing).
/// </summary>
public class CommunicationCreateTaskAiDueDateTests
{
    private const string Citation =
        "\"citation\":{\"source\":\"body\",\"locator\":\"body: sentence 1\",\"quotedText\":\"please respond\"}";

    private static async Task<IReadOnlyList<TaskCandidate>?> ExtractAsync(string actionOutputJson)
    {
        var resolver = new Mock<IActionResolver>();
        resolver.Setup(r => r.ResolveAsync(ConsumerTypes.EmailCreateTask, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new AnalysisAction { Id = Guid.NewGuid(), Name = "Create Task From Email" });

        using var output = JsonDocument.Parse(actionOutputJson);
        var runner = new Mock<IActionRunner>();
        runner.Setup(r => r.RunAsync(
                It.IsAny<AnalysisAction>(), It.IsAny<BoundInputs>(), It.IsAny<LinearRunContext>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(output.RootElement.Clone());

        var ai = new CommunicationCreateTaskAi(resolver.Object, runner.Object, NullLogger<CommunicationCreateTaskAi>.Instance);
        return await ai.ExtractAsync(new CommunicationCreateTaskRequest
        {
            EntityLogicalName = "sprk_matter",
            Subject = "Subject",
            BodyText = "please respond",
            TenantId = "t",
        });
    }

    private static string Output(string dueDateMember) =>
        "{\"tasks\":[{\"subject\":\"Reply\",\"description\":\"d\"," + dueDateMember + Citation + ",\"reason\":\"r\",\"confidence\":0.8}]}";

    [Theory]
    [InlineData("\"dueDate\":null,")]   // strict-mode shape: key present, value null
    [InlineData("")]                    // legacy shape: key omitted
    [InlineData("\"dueDate\":\"\",")]   // legacy shape: empty string
    public async Task ExtractAsync_NullMissingOrEmptyDueDate_IsACandidateWithNoDeadline(string dueDateMember)
    {
        var candidates = await ExtractAsync(Output(dueDateMember));

        candidates.Should().ContainSingle();
        candidates![0].Subject.Should().Be("Reply");
        candidates[0].DueDate.Should().BeNull("a candidate with no stated deadline is never deadline-bearing");
    }

    [Fact]
    public async Task ExtractAsync_StatedDueDate_IsDeadlineBearing()
    {
        var candidates = await ExtractAsync(Output("\"dueDate\":\"2026-08-21\","));

        candidates.Should().ContainSingle();
        candidates![0].DueDate.Should().Be(new DateTime(2026, 8, 21));
    }
}
