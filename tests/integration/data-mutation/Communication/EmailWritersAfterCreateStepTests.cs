using FluentAssertions;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Microsoft.Graph.Models;
using Microsoft.Xrm.Sdk;
using Moq;
using Spaarke.Dataverse;
using Sprk.Bff.Api.Configuration;
using Sprk.Bff.Api.Infrastructure.Graph;
using Sprk.Bff.Api.Models.Office;
using Sprk.Bff.Api.Services.Communication;
using Sprk.Bff.Api.Services.Communication.Engine;
using Sprk.Bff.Api.Services.Communication.Engine.Rungs;
using Sprk.Bff.Api.Services.Communication.Models;
using Sprk.Bff.Api.Services.Dataverse;
using Sprk.Bff.Api.Tests.Integration.DataMutation.CoreAncestorStamping;
using Sprk.Bff.Api.Tests.Services.Communication;
using Sprk.Bff.Api.Tests.TestInfrastructure;
using Xunit;
using DataverseEntity = Microsoft.Xrm.Sdk.Entity;

namespace Sprk.Bff.Api.Tests.Integration.DataMutation.Communication;

/// <summary>
/// #5023: the communication an incoming or an uploaded email becomes runs the shared after-create step (#4948), once, after its create, and the
/// step's outcome never changes the writer's answer. An email that reconciles to a row that already exists runs none.
/// KEEP path: tests/integration/data-mutation (ADR-038).
/// </summary>
public sealed class EmailWritersAfterCreateStepTests
{
    public enum Writer { Incoming, Uploaded }

    private const string MessageId = "<5023@other.example>";
    private const string StepLine = "core-ancestor stamp";
    private static readonly Guid Invoice = Guid.Parse("50230000-0000-4000-8000-000000000011");
    private static readonly Guid Matter = Guid.Parse("50230000-0000-4000-8000-0000000000a1");
    private static readonly Guid NewMatter = Guid.Parse("50230000-0000-4000-8000-0000000000a2");
    private static readonly Guid Row = Guid.Parse("50230000-0000-4000-8000-0000000000c2");

    private readonly StampWorld _world = new();
    private readonly CapturingLogger<IncomingCommunicationProcessor> _incomingLog = new();
    private readonly CapturingLogger<EmailUploadCaptureService> _uploadLog = new();
    private int _creates;

    [Theory]
    [InlineData(Writer.Incoming)]
    [InlineData(Writer.Uploaded)]
    public async Task ARecordRefiledDuringTheCreate_TheStampEndsOnItsNewRoot_AndNothingElseIsWritten(Writer writer)
    {
        _world.Row("sprk_invoice", Invoice, [("sprk_matter", "sprk_matter", NewMatter)]);

        (await RunAsync(writer, _world.AfterWriteRestamp)).Should().Be((Row, false));

        var created = _world.Created.Single();
        created.GetAttributeValue<EntityReference>("sprk_regardingmatter").Id.Should().Be(Matter, "the stamp as derived before the create");
        var stored = _world.RowOf("sprk_communication", Row);
        stored.GetAttributeValue<EntityReference>("sprk_regardingmatter").Id.Should().Be(NewMatter);
        AfterCreateSteps.BesidesTheStamp(stored).Should().BeEquivalentTo(AfterCreateSteps.BesidesTheStamp(created));
        _world.Patches.Should().ContainSingle("the step runs once per created row");
    }

    [Theory]
    [InlineData(Writer.Incoming, AfterCreateSteps.Throws)]
    [InlineData(Writer.Incoming, AfterCreateSteps.Fails)]
    [InlineData(Writer.Incoming, AfterCreateSteps.DoesNotEnd)]
    [InlineData(Writer.Uploaded, AfterCreateSteps.Throws)]
    [InlineData(Writer.Uploaded, AfterCreateSteps.Fails)]
    [InlineData(Writer.Uploaded, AfterCreateSteps.DoesNotEnd)]
    public async Task AStepThatDoesNotFinish_LeavesTheAnswerAsItIs_WithOneRowAndOneWarning(Writer writer, string state)
    {
        (await RunAsync(writer, AfterCreateSteps.Of(state)).WaitAsync(TimeSpan.FromSeconds(30))).Should().Be((Row, false));

        _creates.Should().Be(1);
        StepLines(writer).Should().ContainSingle().Which.Should().Match<LogEntry>(
            e => e.Level == LogLevel.Warning && e.Message.Contains(Row.ToString()) && !e.Message.Contains(AfterCreateSteps.FaultText));
    }

    [Theory]
    [InlineData(Writer.Incoming)]
    [InlineData(Writer.Uploaded)]
    public async Task AnEmailThatIsAlreadyThere_RunsNoStep(Writer writer)
    {
        (await RunAsync(writer, AfterCreateSteps.Of(AfterCreateSteps.Fails), alreadyThere: true)).Should().Be((Row, true));

        StepLines(writer).Should().BeEmpty();
    }

    private IEnumerable<LogEntry> StepLines(Writer writer) =>
        (writer == Writer.Incoming ? _incomingLog.Entries : _uploadLog.Entries).Where(e => e.Message.Contains(StepLine));

    private async Task<(Guid? Id, bool WasDuplicate)> RunAsync(Writer writer, CoreAncestorAfterWriteRestamp restamp, bool alreadyThere = false)
    {
        var dataverse = new Mock<IDataverseService>();
        dataverse.Setup(d => d.CreateCommunicationRaceProofAsync(It.IsAny<DataverseEntity>(), MessageId, It.IsAny<CancellationToken>()))
            .Callback<DataverseEntity, string?, CancellationToken>((e, _, _) =>
            {
                _creates++;
                if (!alreadyThere)
                    _world.Store(e, Row);
            })
            .ReturnsAsync((Row, alreadyThere));
        var associations = new IncomingAssociationResolver(
            [FiledUnderTheInvoice()], dataverse.Object, dataverse.Object, MapperFilingInvoices(),
            CoreAncestorResolverFixtures.WithAncestors(("sprk_regardingmatter", Matter)), new RecordOwnershipResolverDouble(),
            NullLogger<IncomingAssociationResolver>.Instance);

        if (writer == Writer.Uploaded)
        {
            var saved = await new EmailUploadCaptureService(
                    dataverse.Object, associations, EmailCaptureEnrichmentQueue.Accepting(), EmailCaptureEnrichmentQueue.NoScope,
                    new RecordOwnershipResolverDouble(), _uploadLog, restamp: restamp)
                .CaptureWithOutcomeAsync(Upload(), "user-1", CancellationToken.None);
            return (saved?.CommunicationId, saved is { ReconciledToExisting: true });
        }

        var processor = new IncomingCommunicationProcessor(
            graphClientFactory: null!, communicationService: dataverse.Object, genericEntityService: dataverse.Object, accountService: null!,
            associationResolver: associations, messageNormalizer: new GraphMessageNormalizer(), emlConverter: null!, scopeFactory: null!,
            jobSubmissionService: null!, notificationService: null!, enrichmentService: null!, options: Options.Create(new CommunicationOptions()),
            textExtractor: null!, attachmentMatchOptions: Options.Create(new AttachmentMatchOptions { Enabled = false }),
            configuration: new ConfigurationBuilder().Build(), ownership: new RecordOwnershipResolverDouble(), logger: _incomingLog,
            restamp: restamp);
        var (_, owner, filing, _) = await processor.ResolveInboundFilingAsync(
            new NormalizedMessage { Direction = CommunicationDirection.Incoming, From = "billing@other.example", To = ["intake@contoso.com"] },
            account: null, "graph-5023", CancellationToken.None);
        return await processor.CreateCommunicationRecordAsync(
            new Message { Subject = "Invoice", InternetMessageId = MessageId, ToRecipients = [] }, "intake@contoso.com", "graph-5023",
            owner, filing, CancellationToken.None);
    }

    private static IAssociationRung FiledUnderTheInvoice()
    {
        var rung = new Mock<IAssociationRung>();
        rung.SetupGet(r => r.Kind).Returns(RungKind.ExplicitReference);
        rung.Setup(r => r.EvaluateAsync(It.IsAny<NormalizedMessage>(), It.IsAny<AssociationContext>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync([new RungMatch
            {
                RegardingFieldName = "sprk_regardinginvoice", Target = new EntityReference("sprk_invoice", Invoice), Confidence = 0.99,
                Provenance = "test", Rung = RungKind.ExplicitReference,
            }]);
        return rung.Object;
    }

    private static SaveRequest Upload() => new()
    {
        ContentType = SaveContentType.Email,
        Email = new EmailMetadata
        {
            Subject = "Invoice",
            SenderEmail = "billing@other.example",
            InternetMessageId = MessageId,
            Body = "Attached.",
            IsBodyHtml = false,
        },
    };

    /// <summary>A tenant whose emails are filed to invoices: a record whose stamp is a copy.</summary>
    private static AssociationStatusMapper MapperFilingInvoices()
    {
        var options = new AutoFileOptions { Enabled = true, Threshold = 0.85, CoreWritableEntities = ["sprk_matter", "sprk_invoice"] };
        return new AssociationStatusMapper(
            new AutoFileGate(Mock.Of<IOptionsMonitor<AutoFileOptions>>(m => m.CurrentValue == options)),
            NullLogger<AssociationStatusMapper>.Instance);
    }
}
