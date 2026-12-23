using FluentAssertions;
using Microsoft.Extensions.Logging;
using Microsoft.Xrm.Sdk.Query;
using Moq;
using Spaarke.Dataverse;
using Sprk.Bff.Api.Services.Signals;
using Sprk.Bff.Api.Telemetry;
using Sprk.Bff.Api.Tests.Services.Communication; // CapturingLogger<T> (internal, same assembly)
using Xunit;

namespace Sprk.Bff.Api.Tests.Domain.Signals;

/// <summary>
/// ebilling-r1 task 201b (uac-r2; ADR-015): <see cref="SignalClosureService.ReadPolicyPagesAsync"/> (shared by the nightly job and the finance alert
/// read) logs a fault's type name, the label and the counts, never the exception itself (a Dataverse message can carry ids): the entry has no
/// exception attached, and the level and event id are those of the line before. Maintain-class (ADR-038): pure logic over a faked entity service.
/// </summary>
public class ReadPolicyPagesLogTests
{
    [Fact(DisplayName = "201b ADR-015: a faulted policy page logs the exception type name, not the exception or its message; level and event id are kept")]
    public async Task AFaultedPage_LogsTheTypeNameOnly()
    {
        const string Secret = "policy 6f1c2d3e-0000-4000-8000-0000000000aa is locked";
        var entities = new Mock<IGenericEntityService>(MockBehavior.Strict);
        entities.Setup(e => e.RetrieveMultipleAsync(It.IsAny<QueryExpression>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new InvalidOperationException(Secret));
        var log = new CapturingLogger<ReadPolicyPagesLogTests>();

        var read = await SignalClosureService.ReadPolicyPagesAsync(
            entities.Object, log, "enabled policies", new ColumnSet("sprk_policycode"), _ => { }, pageSize: 5, maxPages: 3, CancellationToken.None);

        read.IsComplete.Should().BeFalse();
        var line = log.Entries.Should().ContainSingle().Subject;
        line.Level.Should().Be(LogLevel.Error);
        line.EventId.Id.Should().Be(OntologyWriterEvents.EvaluatorPolicyFailed.Id);
        line.Exception.Should().BeNull("the exception (its message and stack) is not logged: ADR-015");
        line.Field("ExceptionType").Should().Be(nameof(InvalidOperationException));
        line.Message.Should().Contain(nameof(InvalidOperationException)).And.Contain("enabled policies").And.NotContain(Secret).And.NotContain("6f1c2d3e");
        line.Field("RowsRead").Should().Be(0);
    }
}
