// KEEP path classification (ADR-038 §2 + tests/CLAUDE.md):
//   - Category: `data-mutation`
//   - Path:     `tests/integration/data-mutation/Communication/**`
//   - Justification: spaarkeai-word-add-in-r1 task 154 (review R2-S8) — an inbound filing has nobody to answer, so a re-file
//     whose email documents could not all follow the communication is logged CRITICAL, with ids only.

using FluentAssertions;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Query;
using Moq;
using Spaarke.Dataverse;
using Sprk.Bff.Api.Configuration;
using Sprk.Bff.Api.Services.Communication;
using Sprk.Bff.Api.Services.Communication.Engine;
using Sprk.Bff.Api.Services.Dataverse;
using Sprk.Bff.Api.Tests.TestInfrastructure;
using Xunit;

namespace Sprk.Bff.Api.Tests.DataMutation.Communication;

public sealed class IncomingAssociationUnfinishedDocumentFilingLogTests
{
    private static readonly Guid Row = Guid.Parse("15415415-0000-4000-8000-0000000000c1");
    private static readonly Guid Matter = Guid.Parse("15415415-0000-4000-8000-0000000000c2");
    private static readonly Guid Team = Guid.Parse("15415415-0000-4000-8000-0000000000c3");

    private readonly Mock<IDataverseService> _dataverse = new();
    private readonly List<Dictionary<string, object>> _updates = new();
    private readonly ListLogger _log = new();

    public IncomingAssociationUnfinishedDocumentFilingLogTests()
    {
        _dataverse.Setup(d => d.RetrieveMultipleAsync(It.IsAny<QueryExpression>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new EntityCollection(new List<Entity> { new("sprk_communication", Row) }));
        _dataverse.Setup(d => d.UpdateAsync(It.IsAny<string>(), It.IsAny<Guid>(), It.IsAny<Dictionary<string, object>>(), It.IsAny<CancellationToken>()))
            .Callback((string _, Guid __, Dictionary<string, object> fields, CancellationToken ___) => _updates.Add(new Dictionary<string, object>(fields)))
            .Returns(Task.CompletedTask);
        _dataverse.Setup(d => d.RetrieveAsync(It.IsAny<string>(), It.IsAny<Guid>(), It.IsAny<string[]>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((string name, Guid id, string[] _, CancellationToken __) => new Entity(name, id));
    }

    /// <summary>The module double for the resolver: runs the change, then answers as the mirror left it.</summary>
    private sealed class ReparentAnswering(bool documentFilingUnfinished) : IRecordOwnershipResolver
    {
        public Task<Guid?> ResolveOwningTeamAsync(RecordOwnershipContext context, CancellationToken ct) =>
            Task.FromResult<Guid?>(Team);

        public Task<RecordOwnerResolution> ResolveOwnerAsync(RecordOwnershipContext context, CancellationToken ct) =>
            Task.FromResult(RecordOwnerResolution.Owned(Team));

        public async Task<RecordOwnerResolution> ReparentAsync(
            RecordReparent request, Func<CancellationToken, Task> applyChange, CancellationToken ct)
        {
            await applyChange(ct);
            return RecordOwnerResolution.Owned(Team) with { DocumentFilingUnfinished = documentFilingUnfinished };
        }
    }

    private IncomingAssociationResolver Resolver(bool documentFilingUnfinished)
    {
        var options = new AutoFileOptions { Enabled = true, Threshold = 0.85 };
        var monitor = Mock.Of<IOptionsMonitor<AutoFileOptions>>(m => m.CurrentValue == options);
        return new IncomingAssociationResolver(
            Array.Empty<IAssociationRung>(), _dataverse.Object, _dataverse.Object,
            new AssociationStatusMapper(new AutoFileGate(monitor), NullLogger<AssociationStatusMapper>.Instance),
            CoreAncestorResolverFixtures.Inert(), new ReparentAnswering(documentFilingUnfinished), _log);
    }

    /// <summary>A decision that files the row to <see cref="Matter"/> (an ownership parent, so the write is a reparent).</summary>
    private static AssociationDecision FiledToTheMatter() => new()
    {
        Status = AssociationStatusCodes.Resolved,
        RegardingWrites = new Dictionary<string, EntityReference> { ["sprk_regardingmatter"] = new("sprk_matter", Matter) },
        AutoFiled = true,
        Provenance = new AssociationProvenance
        {
            Direction = "Incoming",
            Decision = new AssociationDecisionTrace
            {
                Status = "Resolved",
                AutoFiled = true,
                KillSwitchEnabled = true,
                AutoFileThreshold = 0.85,
                TopDeterministicConfidence = 1,
                TopConfidence = 1,
                AiInvolved = false,
                Reason = "test",
            },
            RungsFired = Array.Empty<string>(),
            Candidates = Array.Empty<CandidateTrace>(),
            Signals = Array.Empty<SignalTrace>(),
        },
    };

    [Fact]
    public async Task AnInboundFiling_WhoseDocumentsCouldNotAllFollow_LogsOneCritical_NamingOnlyTheCommunication()
    {
        var written = await Resolver(documentFilingUnfinished: true)
            .ApplyToExistingRecordAsync(Row, FiledToTheMatter(), Matter, secureExitCaller: null, CancellationToken.None);

        written.Should().BeTrue("the communication's own filing stands");
        _updates.Should().ContainSingle().Which.Should().ContainKey("sprk_regardingmatter");
        var critical = _log.Entries.Where(e => e.Level == LogLevel.Critical).Should().ContainSingle().Subject;
        critical.Message.Should().Contain(Row.ToString()).And.Contain(EmailDocumentFilingMirror.UnfinishedReasonCode);
        critical.Message.Should().NotContain(Matter.ToString(), "ids of the communication only, never the record");
    }

    [Fact]
    public async Task AnInboundFiling_WhoseDocumentsFollowed_LogsNoCritical()
    {
        await Resolver(documentFilingUnfinished: false)
            .ApplyToExistingRecordAsync(Row, FiledToTheMatter(), Matter, secureExitCaller: null, CancellationToken.None);

        _updates.Should().ContainSingle();
        _log.Entries.Should().NotContain(e => e.Level == LogLevel.Critical);
    }

    private sealed class ListLogger : ILogger<IncomingAssociationResolver>
    {
        public List<(LogLevel Level, string Message)> Entries { get; } = new();

        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter) =>
            Entries.Add((logLevel, formatter(state, exception)));
    }
}
