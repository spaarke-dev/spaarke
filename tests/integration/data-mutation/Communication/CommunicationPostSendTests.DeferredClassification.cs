using FluentAssertions;
using Microsoft.Extensions.Logging;
using Microsoft.Xrm.Sdk;
using Moq;
using Sprk.Bff.Api.Models.Ai.Communication;
using Sprk.Bff.Api.Services.Communication;
using Sprk.Bff.Api.Services.Communication.Models;
using Sprk.Bff.Api.Services.Jobs;
using Xunit;
using JobStatus = Sprk.Bff.Api.Services.Jobs.JobStatus;

namespace Sprk.Bff.Api.Tests.Services.Communication;

/// <summary>
/// spaarkeai-word-add-in-r1 task 167: the save of an Outlook email no longer waits for the AI classification (association rung 5). The
/// REAL save, job handler, resolver and rung 5 run over the harness's stateful row; only the AI facade and enrichment are doubled.
/// </summary>
public partial class CommunicationPostSendTests
{
    private const string TrailColumn = "sprk_associationprovenance";

    /// <summary>The classifier answers one label; the row carries a version, and a conditional write lands only at that version.</summary>
    private static Harness BuildClassifying(Func<CancellationToken, CommunicationClassificationResult?>? classify = null)
    {
        var h = Build();
        h.Classifier
            .Setup(c => c.ClassifyAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .Returns((string _, string _, CancellationToken ct) => Task.FromResult(classify is null ? CourtNotice : classify(ct)));
        h.Entities
            .Setup(e => e.UpdateIfRowVersionMatchesAsync(
                "sprk_communication", It.IsAny<Guid>(), It.IsAny<string>(), It.IsAny<Dictionary<string, object>>(), It.IsAny<CancellationToken>()))
            .Returns((string _, Guid id, string version, Dictionary<string, object> fields, CancellationToken _) =>
            {
                var row = h.Rows[id];
                version.Should().Be(row.GetAttributeValue<long>("versionnumber").ToString());
                foreach (var (k, v) in fields) row[k] = v;
                row["versionnumber"] = row.GetAttributeValue<long>("versionnumber") + 1;
                return Task.CompletedTask;
            });
        return h;
    }

    private static CommunicationClassificationResult CourtNotice => new()
    {
        Category = "court-notice",
        Urgency = "urgent",
        CandidateRecordTypes = ["sprk_matter"],
        Obligations = ["deadline-response"],
        Rationale = "Mentions a filing deadline.",
    };

    private static int ClassifierCalls(Harness h) => h.Classifier.Invocations.Count;

    /// <summary>Saves the email and gives its row the trail and version Dataverse would hold.</summary>
    private static async Task<(Guid Id, JobContract Job)> SaveAsync(Harness h)
    {
        var id = (await CaptureOver(h).Capture.CaptureAsync(SavedEmail(), "user-1", CancellationToken.None))!.Value;
        h.Rows[id].GetAttributeValue<string>(TrailColumn).Should().NotBeNullOrEmpty("the save writes the association trail");
        h.Rows[id]["versionnumber"] = 1L;
        return (id, h.PostSendJobs.Single());
    }

    private static CommunicationClassificationResult? StoredLabels(Harness h, Guid id) =>
        PersistedClassificationSignalReader.TryReadFromProvenanceJson(h.Rows[id].GetAttributeValue<string>(TrailColumn));

    [Fact]
    public async Task SavedEmail_TheSaveMakesNoClassificationCall_AndTheJobStoresTheLabelsBeforeEnrichmentReadsThem()
    {
        var h = BuildClassifying();
        var (id, job) = await SaveAsync(h);
        ClassifierCalls(h).Should().Be(0, "the save does not wait for the AI classification");
        StoredLabels(h, id).Should().BeNull();
        CommunicationClassificationResult? seenByEnrichment = null;
        h.Enrichment
            .Setup(e => e.EnrichAsync(It.IsAny<Guid>(), It.IsAny<CommunicationDirection>(), It.IsAny<NormalizedMessage>(), It.IsAny<Guid?>(),
                It.IsAny<Sprk.Bff.Api.Services.Dataverse.RecordOwnerLookupCache?>(), It.IsAny<CancellationToken>()))
            .Callback(() => seenByEnrichment = StoredLabels(h, id))
            .Returns(Task.CompletedTask);

        (await h.Handler().ProcessAsync(job, CancellationToken.None)).Status.Should().Be(JobStatus.Completed);

        ClassifierCalls(h).Should().Be(1);
        seenByEnrichment.Should().NotBeNull("triage reads the labels from the row");
        seenByEnrichment!.Category.Should().Be("court-notice");
        seenByEnrichment.Urgency.Should().Be("urgent");
        seenByEnrichment.Obligations.Should().Equal("deadline-response");
        var (subject, body) = ((string)h.Classifier.Invocations[0].Arguments[0], (string)h.Classifier.Invocations[0].Arguments[1]);
        subject.Should().Contain("Re: Acme acquisition");
        body.Should().Contain("Please").And.NotContain("<b>", "the job classifies the same text the save used to");
    }

    [Fact]
    public async Task SavedEmail_ARedeliveredJob_ClassifiesNothingAgain()
    {
        var h = BuildClassifying();
        var (_, job) = await SaveAsync(h);
        await h.Handler().ProcessAsync(job, CancellationToken.None);

        await h.Handler().ProcessAsync(job, CancellationToken.None);
        h.Idempotency.Forget(); // the labels on the row are the durable evidence
        await h.Handler().ProcessAsync(job, CancellationToken.None);

        ClassifierCalls(h).Should().Be(1);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)] // only the review row is left as evidence
    public async Task SavedEmail_EnrichmentWasStartedBefore_TheJobClassifiesNothing(bool byReviewRow)
    {
        var h = BuildClassifying();
        var (id, job) = await SaveAsync(h);
        if (byReviewRow)
            lock (h.Created) h.Created.Add((new Entity("sprk_emailreviewlog") { ["sprk_communication"] = new EntityReference("sprk_communication", id) }, Guid.NewGuid()));
        else
            await h.Idempotency.MarkEventAsProcessedAsync(CommunicationPostSendJobHandler.EnrichStartedKeyFor(id), TimeSpan.FromHours(1));

        await h.Handler().ProcessAsync(job, CancellationToken.None);

        ClassifierCalls(h).Should().Be(0);
        h.EnrichCalls.Should().Be(0);
    }

    [Fact]
    public async Task SavedEmail_TheHostStopsDuringTheClassification_NothingIsMarked_AndTheRedeliveryDoesAllOfIt()
    {
        using var host = new CancellationTokenSource();
        var stopping = true;
        var h = BuildClassifying(ct =>
        {
            if (!stopping) return CourtNotice;
            host.Cancel();
            ct.ThrowIfCancellationRequested();
            return null;
        });
        var (id, job) = await SaveAsync(h);

        var stopped = () => h.Handler().ProcessAsync(job, host.Token);
        await stopped.Should().ThrowAsync<OperationCanceledException>("an unsettled job is redelivered");
        h.EnrichCalls.Should().Be(0);
        (await h.Idempotency.IsEventProcessedAsync(CommunicationPostSendJobHandler.EnrichStartedKeyFor(id))).Should().BeFalse();

        stopping = false;
        (await h.Handler().ProcessAsync(job, CancellationToken.None)).Status.Should().Be(JobStatus.Completed);
        StoredLabels(h, id)!.Category.Should().Be("court-notice");
        h.EnrichCalls.Should().Be(1);
    }

    [Fact]
    public async Task SavedEmail_TheQueueFails_TheFallbackInTheSaveStoresTheLabelsToo()
    {
        var h = BuildClassifying();
        var create = CaptureOver(h, _ =>
        {
            h.Rows.Values.Single(r => r.LogicalName == "sprk_communication")["versionnumber"] = 1L;
            throw new InvalidOperationException("Service Bus is down");
        });

        var id = await create.Capture.CaptureAsync(SavedEmail(), "user-1", CancellationToken.None);

        StoredLabels(h, id!.Value)!.Category.Should().Be("court-notice");
        h.EnrichCalls.Should().Be(1);
    }

    [Theory]
    [InlineData("ai")]
    [InlineData("write")]
    [InlineData("conflict")]
    public async Task SavedEmail_TheLabelsCannotBeMadeOrStored_OneWarning_AndTheOtherStepsRun(string fault)
    {
        var h = BuildClassifying(fault == "ai" ? _ => throw new InvalidOperationException("the model is down") : null);
        if (fault != "ai")
        {
            h.Entities
                .Setup(e => e.UpdateIfRowVersionMatchesAsync(
                    It.IsAny<string>(), It.IsAny<Guid>(), It.IsAny<string>(), It.IsAny<Dictionary<string, object>>(), It.IsAny<CancellationToken>()))
                .ThrowsAsync(fault == "write" ? new InvalidOperationException("Dataverse is down") : new System.Data.DBConcurrencyException("the row changed"));
        }
        var (id, job) = await SaveAsync(h);

        (await h.Handler().ProcessAsync(job, CancellationToken.None)).Status.Should().Be(JobStatus.Completed);

        StoredLabels(h, id).Should().BeNull();
        h.EnrichCalls.Should().Be(1, "text indexing and the other steps do not need the labels");
        h.AssociationLog.At(LogLevel.Warning).Where(l => !l.StartsWith("Rung telemetry")).Should().ContainSingle().Which.Should().Contain(id.ToString());
    }
}
