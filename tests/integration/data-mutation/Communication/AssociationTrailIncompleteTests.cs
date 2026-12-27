// KEEP path classification (ADR-038 §2 + tests/CLAUDE.md):
//   - Category: `data-mutation`
//   - Path:     `tests/integration/data-mutation/Communication/**`
//   - Justification: the stored association trail says when it is not complete, and a later filing of the same email keeps that.

using System.Net;
using System.Text;
using System.Text.Json;
using FluentAssertions;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Microsoft.Graph;
using Microsoft.Graph.Models;
using Microsoft.Xrm.Sdk;
using Moq;
using Spaarke.Dataverse;
using Sprk.Bff.Api.Configuration;
using Sprk.Bff.Api.Infrastructure.Graph;
using Sprk.Bff.Api.Models.Ai;
using Sprk.Bff.Api.Services.Ai;
using Sprk.Bff.Api.Services.Communication;
using Sprk.Bff.Api.Services.Communication.Engine;
using Sprk.Bff.Api.Services.Communication.Engine.Rungs;
using Sprk.Bff.Api.Services.Communication.Models;
using Sprk.Bff.Api.Services.Jobs;
using Sprk.Bff.Api.Tests.Services.Communication;
using Sprk.Bff.Api.Tests.TestInfrastructure;
using Xunit;
using Entity = Microsoft.Xrm.Sdk.Entity;
using MailMessage = Microsoft.Graph.Models.Message;

namespace Sprk.Bff.Api.Tests.DataMutation.Communication;

/// <summary>
/// intake-pipeline-r1 task 040: <see cref="AssociationProvenance.Incomplete"/> on the stored trail, from the attachment text of a mailbox
/// email and from the trail an earlier filing left. The real processor step, resolver, mapper and rung 0; Graph, the text extractor and
/// Dataverse are doubled.
/// </summary>
public sealed class AssociationTrailIncompleteTests
{
    private const string TrailColumn = "sprk_associationprovenance";
    private static readonly Guid Row = Guid.Parse("04000000-0000-4000-8000-000000000001");
    private static readonly Guid Matter = Guid.Parse("04000000-0000-4000-8000-00000000000a");

    // ── The attachment text of a mailbox email ───────────────────────────────────

    [Theory]
    [InlineData("every file is read", false)]
    [InlineData("a file has no text of its own", false)] // an image
    [InlineData("a file is of a type without text", false)]
    [InlineData("one file throws", true)]
    [InlineData("one file fails", true)]
    [InlineData("the files cannot be fetched", true)]
    [InlineData("a file came without its content", true)]
    [InlineData("a file is empty", false)]
    [InlineData("the list goes on", true)]
    public async Task AttachmentTextThatFailed_IsSaidOnTheMessage_AndTheOtherTextIsKept(string what, bool incomplete)
    {
        var extractor = new Mock<ITextExtractor>();
        extractor.Setup(t => t.IsSupported(It.IsAny<string>())).Returns((string ext) => ext != ".zip");
        extractor.Setup(t => t.ExtractAsync(It.IsAny<Stream>(), It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((Stream _, string name, CancellationToken _) => (name, what) switch
            {
                ("second.pdf", "one file throws") => throw new IOException("unreadable"),
                ("second.pdf", "one file fails") => TextExtractionResult.Failed("unreadable", TextExtractionMethod.Native),
                ("second.pdf", "a file has no text of its own") => TextExtractionResult.RequiresVision(),
                _ => TextExtractionResult.Succeeded($"text of {name}", TextExtractionMethod.Native),
            });
        var fetched = what != "the files cannot be fetched";
        var message = new MailMessage
        {
            HasAttachments = true,
            Attachments =
            [
                new FileAttachment { Name = "first.pdf", ContentBytes = fetched ? [1] : null },
                new FileAttachment { Name = what == "a file is of a type without text" ? "second.zip" : "second.pdf", ContentBytes = fetched ? [2] : null },
            ],
        };
        if (what is "a file came without its content" or "a file is empty")
            message.Attachments[1] = new FileAttachment { Name = "second.pdf", Size = what == "a file is empty" ? 0 : 7 };
        if (what == "the list goes on")
            message.AdditionalData["attachments@odata.nextLink"] = "https://graph.microsoft.com/v1.0/next";
        var envelope = new NormalizedMessage { Direction = CommunicationDirection.Incoming, Subject = "MAT-4711" };

        var read = await Processor(extractor.Object).AddAttachmentTextAsync(envelope, message, "intake@contoso.example", "graph-1", CancellationToken.None);

        read.MatchSurfaceIncomplete.Should().Be(incomplete);
        if (fetched) read.AttachmentText.Should().StartWith("text of first.pdf");
        else read.AttachmentText.Should().BeNull();
    }

    [Theory]
    [InlineData(true, false)] // the message says it has files and lists none
    [InlineData(false, true)] // the text of attachments is switched off
    public async Task AttachmentsThatAreNotReadAtAll_AreSaidOnTheMessage(bool enabled, bool listed)
    {
        var message = new MailMessage { HasAttachments = true, Attachments = listed ? [new FileAttachment { Name = "a.pdf", ContentBytes = [1] }] : [] };

        var read = await Processor(Mock.Of<ITextExtractor>(), enabled).AddAttachmentTextAsync(
            new NormalizedMessage { Direction = CommunicationDirection.Incoming }, message, "intake@contoso.example", "graph-1", CancellationToken.None);

        read.MatchSurfaceIncomplete.Should().BeTrue();
    }

    /// <summary>The first run ended after the row was created. The next one reads the text only when it knows that this server did not send
    /// the email; otherwise the trail says it is incomplete.</summary>
    [Theory]
    [InlineData(true, true, false)]
    [InlineData(false, true, true)]
    [InlineData(false, false, false)] // no attachments: nothing was left unread
    public async Task AResumedRunThatDoesNotReadTheAttachments_SaysSoOnTheTrail(bool answerIsKnown, bool hasAttachments, bool incomplete)
    {
        var world = new InboundMailWorld { Match = null };
        if (!hasAttachments) world.Attachments = [];
        world.EndAfter("create sprk_communication", RunEnd.ProcessDies);
        await world.DeliverAsync();
        world.Restart();
        world.Match = new EntityReference("sprk_matter", InboundMailWorld.Matter);
        if (!answerIsKnown) world.Cache.Lose("serversend");

        (await world.DeliverAsync(2)).Status.Should().Be(JobStatus.Completed);

        world.Communication.GetAttributeValue<EntityReference>("sprk_regardingmatter").Id.Should().Be(InboundMailWorld.Matter);
        var trail = AssociationProvenanceJson.Read(world.Communication.GetAttributeValue<string>(TrailColumn));
        trail.Should().NotBeNull();
        trail!.Incomplete.Should().Be(incomplete);
    }

    // ── A later filing of an email that has a trail ──────────────────────────────

    [Theory]
    [InlineData(null, false)]
    [InlineData("", false)]
    [InlineData("complete", false)]
    [InlineData("incomplete", true)]
    [InlineData("older", true)] // written before trails said so
    [InlineData("""{"version":3,"candidates":"none"}""", true)] // JSON, but no trail
    [InlineData("not json", true)]
    [InlineData("cannot be read", true)]
    public async Task ALaterFiling_KeepsThatTheStoredTrailIsIncomplete(string? stored, bool incomplete)
    {
        stored = stored switch
        {
            "complete" => AssociationFailedLookupReportTests.StoredTrail(3, incomplete: false),
            "incomplete" => AssociationFailedLookupReportTests.StoredTrail(3, incomplete: true),
            "older" => AssociationFailedLookupReportTests.StoredTrail(2, incomplete: false),
            _ => stored,
        };
        var dataverse = new Mock<IDataverseService>();
        var read = dataverse.Setup(d => d.RetrieveAsync("sprk_communication", Row, It.Is<string[]>(c => c.Contains(TrailColumn)), It.IsAny<CancellationToken>()));
        if (stored == "cannot be read") read.ThrowsAsync(new TimeoutException());
        else read.ReturnsAsync(new Entity("sprk_communication", Row) { [TrailColumn] = stored });
        var writes = new List<Dictionary<string, object>>();
        dataverse.Setup(d => d.UpdateAsync("sprk_communication", Row, It.IsAny<Dictionary<string, object>>(), It.IsAny<CancellationToken>()))
            .Callback((string _, Guid _, Dictionary<string, object> fields, CancellationToken _) => writes.Add(new(fields)))
            .Returns(Task.CompletedTask);
        var resolver = new IncomingAssociationResolver(
            [new ExplicitReferenceRung(dataverse.Object)], dataverse.Object, dataverse.Object, AssociationTestSupport.Mapper(),
            CoreAncestorResolverFixtures.Inert(), new RecordOwnershipResolverDouble(), NullLogger<IncomingAssociationResolver>.Instance);
        var decision = await resolver.EvaluateAsync(
            new NormalizedMessage { Direction = CommunicationDirection.Incoming, Subject = "Closing" },
            new AssociationContext { CallerSuppliedRegarding = [new CommunicationAssociation { EntityType = "sprk_matter", EntityId = Matter }] },
            CancellationToken.None);
        decision.Provenance.Incomplete.Should().BeFalse("precondition: this evaluation is complete");

        (await resolver.ApplyToExistingRecordAsync(Row, decision, Matter, secureExitCaller: null, CancellationToken.None)).Should().BeTrue();

        var written = writes.Should().ContainSingle().Subject;
        ((EntityReference)written["sprk_regardingmatter"]).Id.Should().Be(Matter);
        using var json = JsonDocument.Parse((string)written[TrailColumn]);
        json.RootElement.GetProperty("version").GetInt32().Should().Be(AssociationProvenance.CurrentVersion);
        json.RootElement.TryGetProperty("incomplete", out var flag).Should().Be(incomplete);
        if (incomplete) flag.GetBoolean().Should().BeTrue();
    }

    // ── Doubles ──────────────────────────────────────────────────────────────────

    private sealed class Refusing : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(new HttpResponseMessage(HttpStatusCode.InternalServerError)
            {
                Content = new StringContent("""{"error":{"code":"generalException","message":"fault"}}""", Encoding.UTF8, "application/json"),
            });
    }

    /// <summary>The processor with what its attachment-text step uses; Graph answers every request with a fault.</summary>
    private static IncomingCommunicationProcessor Processor(ITextExtractor extractor, bool enabled = true)
    {
        var graph = new Mock<IGraphClientFactory>();
        graph.Setup(f => f.ForApp()).Returns(new GraphServiceClient(new HttpClient(new Refusing())));
        return new IncomingCommunicationProcessor(
            graph.Object, null!, null!, null!, null!, new GraphMessageNormalizer(), null!, Mock.Of<IServiceScopeFactory>(), null!, null!, null!,
            Options.Create(new CommunicationOptions()), extractor, Options.Create(new AttachmentMatchOptions { Enabled = enabled }),
            new ConfigurationBuilder().Build(), new RecordOwnershipResolverDouble(), NullLogger<IncomingCommunicationProcessor>.Instance);
    }
}
