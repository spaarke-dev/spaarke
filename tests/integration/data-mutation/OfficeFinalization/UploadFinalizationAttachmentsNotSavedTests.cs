using System.Text.Json;
using FluentAssertions;
using Microsoft.Extensions.Logging;
using Moq;
using Microsoft.Xrm.Sdk;
using Spaarke.Dataverse;
using Sprk.Bff.Api.Services.Dataverse;
using Sprk.Bff.Api.Infrastructure.Graph;
using Sprk.Bff.Api.Models;
using Sprk.Bff.Api.Services.Jobs;
using Sprk.Bff.Api.Workers.Office;
using Sprk.Bff.Api.Workers.Office.Messages;
using Xunit;
using S = Sprk.Bff.Api.Tests.Integration.DataMutation.OfficeFinalization.UploadFinalizationSameNameAttachmentsTests;

namespace Sprk.Bff.Api.Tests.Integration.DataMutation.OfficeFinalization;

/// <summary>
/// #4848: a first save whose attachments are not all saved is retried for what is still missing, and ends as Failed with their
/// names; before, it read Completed and only the log said so. An attachments-only add keeps its own outcome.
/// </summary>
public class UploadFinalizationAttachmentsNotSavedTests
{
    private const int Completed = 2;
    private const int Failed = 3;
    private const string Other = "Acme settlement.pdf";

    [Fact(DisplayName = "#4848: one attachment that fails once is saved by the retry, the other is not saved twice")]
    public async Task OneFailure_IsRetried_ForTheMissingOneOnly()
    {
        var world = TwoAttachments();
        FailUploads(world, Other, times: 1);
        var message = world.Message(world.Payload(selection: null));

        var first = await world.Worker.ProcessAsync(message, CancellationToken.None);

        first.IsSuccess.Should().BeFalse();
        first.Retryable.Should().BeTrue();
        world.JobUpdates.Should().NotContain(u => u.Status == Completed);
        Artifacts(world).Should().Be(0, "the retry makes it");
        world.Children().Select(c => c.FileName).Should().Equal(S.SameName);

        var second = await world.Worker.ProcessAsync(message with { Attempt = 2 }, CancellationToken.None);

        second.IsSuccess.Should().BeTrue(second.ErrorMessage);
        world.Children().Select(c => c.FileName).Should().BeEquivalentTo(S.SameName, Other);
        world.Created.Should().HaveCount(2);
        world.JobUpdates[^1].Status.Should().Be(Completed);
        Artifacts(world).Should().Be(1);
    }

    [Theory(DisplayName = "#4848: attachments that fail on every attempt end the job as Failed with their names; the email's own work is done")]
    [InlineData(false)]
    [InlineData(true)]
    public async Task FailuresToTheEnd_AreRecordedWithTheNames(bool allFail)
    {
        var log = new ListLogger();
        var world = TwoAttachments(log);
        FailUploads(world, Other, times: int.MaxValue);
        if (allFail)
        {
            FailUploads(world, S.SameName, times: int.MaxValue);
        }

        var payload = JsonSerializer.SerializeToNode(world.Payload(selection: null))!.AsObject();
        payload["TriggerAiProcessing"] = true;
        var message = world.Message(JsonSerializer.SerializeToElement(payload));

        for (var attempt = 1; attempt < message.MaxAttempts; attempt++)
        {
            (await world.Worker.ProcessAsync(message with { Attempt = attempt }, CancellationToken.None)).Retryable.Should().BeTrue();
        }

        var last = await world.Worker.ProcessAsync(message with { Attempt = message.MaxAttempts }, CancellationToken.None);

        last.IsSuccess.Should().BeFalse();
        last.Retryable.Should().BeFalse("the message is then dead-lettered");
        last.ErrorMessage.Should().NotContain(Other, "the dead letter and the log carry no file name");
        world.JobUpdates[^1].Status.Should().Be(Failed);
        world.JobUpdates[^1].ErrorMessage.Should().Contain(Other);
        world.JobUpdates[^1].ErrorMessage!.Contains(S.SameName).Should().Be(allFail, "only what is missing is named");
        world.JobUpdates.Should().NotContain(u => u.Status == Completed);
        world.Created.Should().HaveCount(allFail ? 0 : 1);
        Artifacts(world).Should().Be(1);
        world.Submissions.Verify(
            j => j.SubmitJobAsync(It.Is<JobContract>(c => c.SubjectId == S.EmlDocumentId.ToString()), It.IsAny<CancellationToken>()),
            Times.Once, "the email itself is profiled once");
        log.Lines.Should().NotContain(l => l.Contains(Other));

        // Sent again by hand once the cause is gone: it is not skipped, and only the missing ones are saved.
        FailUploads(world, "nothing", times: 0);
        (await world.Worker.ProcessAsync(message with { Attempt = message.MaxAttempts }, CancellationToken.None)).IsSuccess.Should().BeTrue();
        world.Children().Select(c => c.FileName).Should().BeEquivalentTo(S.SameName, Other);
        Artifacts(world).Should().Be(1, "the email's own record is not made again");
        world.JobUpdates[^1].Status.Should().Be(Completed);
    }

    // Since #4858 no two saves share a key; messages queued by an earlier build still can.
    [Fact(DisplayName = "#4848: another person's save of the same email gets its own email record after the first one failed")]
    public async Task TheSameKeyForAnotherDocument_IsNotTakenForDone()
    {
        var world = TwoAttachments();
        FailUploads(world, Other, times: int.MaxValue);
        var message = world.Message(world.Payload(selection: null)) with { MaxAttempts = 1 };
        await world.Worker.ProcessAsync(message, CancellationToken.None);
        Artifacts(world).Should().Be(1);

        var other = JsonSerializer.SerializeToNode(message.Payload)!.AsObject();
        other["DocumentId"] = Guid.NewGuid();
        await world.Worker.ProcessAsync(message with { Payload = JsonSerializer.SerializeToElement(other) }, CancellationToken.None);

        Artifacts(world).Should().Be(2);
    }

    [Fact(DisplayName = "#4848: a first save whose attachments have no owner team fails with their names; nothing is created without an owner")]
    public async Task NoOwnerTeam_FailsTheFirstSave()
    {
        var world = TwoAttachments();
        var asked = 0; // only the attachments' question has no answer; the email artifact's own has one
        world.OwnerTeams.AnswerFor = _ => asked++ == 0 ? new RecordOwnerResolution(RecordOwnerOutcome.Refused, null, RecordOwnerRefusal.SecureParentNotIsolated, null) : null;
        var payload = JsonSerializer.SerializeToNode(world.Payload(selection: null))!.AsObject();
        payload["OwningTeamId"] = null;
        var message = world.Message(JsonSerializer.SerializeToElement(payload));

        var outcome = await world.Worker.ProcessAsync(message with { MaxAttempts = 1 }, CancellationToken.None);

        outcome.IsSuccess.Should().BeFalse();
        world.Created.Should().BeEmpty();
        world.JobUpdates[^1].Status.Should().Be(Failed);
        world.JobUpdates[^1].ErrorMessage.Should().Contain(Other).And.Contain(S.SameName);
    }

    [Fact(DisplayName = "#4848: an attachment whose document exists is not reported as missing when a step after its create failed")]
    public async Task AFailureAfterTheCreate_IsNotAMissingAttachment()
    {
        var world = TwoAttachments();
        world.FailingUpdates.Add(1);

        (await world.Worker.ProcessAsync(world.Message(world.Payload(selection: null)), CancellationToken.None)).IsSuccess.Should().BeTrue();

        world.Children().Should().HaveCount(2);
    }

    // ── What holds when the retry runs, not when the save queued it ────────────────────────────────────────────────

    [Theory(DisplayName = "#4848: a retry creates the attachment like the email is now: owner team, filing, communication, Access Permission")]
    [InlineData(2, 1)]
    [InlineData(1, 2)] // #4868: the same message, delivered again
    public async Task ARetry_FollowsTheEmailAsItIsNow(int attempt, int deliveryCount)
    {
        var (world, retry) = await FailedOnceAsync();
        var message = retry with { Attempt = attempt, DeliveryCount = deliveryCount };
        var row = Row(world);
        var newTeam = Guid.NewGuid();
        var project = OrdinaryProject(world);
        row["ownerid"] = new EntityReference("team", newTeam);
        row["sprk_matter"] = null;
        row["sprk_project"] = project;
        row["sprk_accesspermission"] = new OptionSetValue(InheritedAccessPermission.Restricted);
        row["sprk_accessinheritance"] = "{\"now\":1}";

        (await world.Worker.ProcessAsync(message, CancellationToken.None)).IsSuccess.Should().BeTrue();

        world.Created.Should().HaveCount(2);
        var child = world.Created[1];
        child.OwningTeamId.Should().Be(newTeam);
        child.Association!.Field.LogicalName.Should().Be("sprk_project");
        child.Association.RecordId.Should().Be(project.Id);
        child.AccessPermission.Should().Be(InheritedAccessPermission.Restricted);
        child.AccessInheritanceRecord.Should().Be("{\"now\":1}");
        child.RelatedCommunicationId.Should().Be(S.World.SavedCommunication);
        child.CreatedByPersonId.Should().Be(world.Created[0].CreatedByPersonId);
    }

    [Theory(DisplayName = "#4848: a narrowed email's attachment is never created wider, also when its filing or level record is gone")]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(false, false)]
    public async Task ARetry_KeepsANarrowedLevel(bool filed, bool linked)
    {
        var (world, message) = await FailedOnceAsync();
        var row = Row(world);
        row["sprk_accesspermission"] = new OptionSetValue(InheritedAccessPermission.Restricted); // no level record
        if (!filed)
        {
            row["sprk_matter"] = null;
        }

        if (!linked)
        {
            row["sprk_relatedcommunication"] = null;
        }

        await world.Worker.ProcessAsync(message, CancellationToken.None);

        var child = world.Created.Should().HaveCount(2).And.Subject.Last();
        child.AccessPermission.Should().Be(InheritedAccessPermission.Restricted);
        child.RelatedCommunicationId.Should().Be(linked ? S.World.SavedCommunication : null);
        (child.Association?.RecordId).Should().Be(filed ? S.World.PickedMatter : null, "it is filed as the email is now");
    }

    [Theory(DisplayName = "#4848: an email saved to a To Do keeps it on an attachment its retry saves")]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ARetry_KeepsAToDo(bool linked)
    {
        var (world, message) = await FailedOnceAsync();
        var todo = Guid.NewGuid();
        world.Pointers.AddOrdinaryRecord("todo", todo);
        var row = Row(world);
        row["sprk_matter"] = null;
        row["sprk_relatedtodo"] = new EntityReference("sprk_todo", todo);
        if (!linked)
        {
            row["sprk_relatedcommunication"] = null;
        }

        (await world.Worker.ProcessAsync(message, CancellationToken.None)).IsSuccess.Should().BeTrue();

        var child = world.Created.Should().HaveCount(2).And.Subject.Last();
        child.Association!.Field.LogicalName.Should().Be("sprk_relatedtodo");
        child.Association.RecordId.Should().Be(todo);
    }

    [Fact(DisplayName = "#4848: a retry of a save filed like its communication still checks whether it was re-filed meanwhile")]
    public async Task ARetry_StillRunsTheAfterCreateCheck()
    {
        const string afterCreate = "no filing mirror is composed here"; // the step's own line in a host without the mirror
        var log = new ListLogger();
        var world = TwoAttachments(log);
        FailUploads(world, Other, times: 1);
        var payload = JsonSerializer.SerializeToNode(world.Payload(selection: null))!.AsObject();
        var link = new RecordLinkPayload { Column = "sprk_matter", LogicalName = "sprk_matter", Id = S.World.PickedMatter };
        payload["EmailFilingDecision"] = JsonSerializer.SerializeToNode(new EmailFilingDecisionPayload
        {
            Outcome = EmailFilingDecisionOutcome.Filed,
            Targets = [link],
            PlannedOn = new CommunicationFilingSnapshotPayload { Regarding = [] },
        });
        var message = world.Message(JsonSerializer.SerializeToElement(payload));
        await world.Worker.ProcessAsync(message, CancellationToken.None);
        log.Lines.Clear();

        (await world.Worker.ProcessAsync(message with { Attempt = 2 }, CancellationToken.None)).IsSuccess.Should().BeTrue();

        world.Created.Should().HaveCount(2);
        log.Lines.Should().ContainSingle(l => l.Contains(afterCreate));
    }

    public static TheoryData<string> Undecidable => new() { "a link no create writes", "to do beside a filing", "related link without a communication", "gone", "unreadable", "no team", "two direct records", "unknown level" };

    [Theory(DisplayName = "#4848: when a retry cannot create the attachment like the email is now, nothing is created and the job says so")]
    [MemberData(nameof(Undecidable))]
    public async Task ARetry_ThatCannotFollowTheEmail_CreatesNothing(string why)
    {
        var (world, message) = await FailedOnceAsync();
        var row = Row(world);
        switch (why)
        {
            case "to do beside a filing":
                var todo = Guid.NewGuid();
                world.Pointers.AddOrdinaryRecord("todo", todo);
                row["sprk_relatedtodo"] = new EntityReference("sprk_todo", todo);
                break;
            case "related link without a communication":
                row["sprk_relatedcommunication"] = null;
                row["sprk_matter"] = null;
                row["sprk_relatedmatter"] = new EntityReference("sprk_matter", S.World.PickedMatter);
                break;
            case "a link no create writes": row["sprk_relatedvendororg"] = new EntityReference("sprk_organization", Guid.NewGuid()); break;
            case "gone": world.Pointers.Rows.Remove(("sprk_document", S.EmlDocumentId)); break;
            case "unreadable": row["ownerid"] = "not a reference"; break;
            case "no team": row["ownerid"] = new EntityReference("systemuser", Guid.NewGuid()); break;
            case "two direct records": row["sprk_project"] = OrdinaryProject(world); break;
            default: row["sprk_accesspermission"] = new OptionSetValue(1); break;
        }

        var outcome = await world.Worker.ProcessAsync(message with { Attempt = message.MaxAttempts }, CancellationToken.None);

        outcome.IsSuccess.Should().BeFalse();
        world.Created.Should().HaveCount(1);
        world.Drive.Paths.Should().HaveCount(1, "no file is stored either");
        world.JobUpdates[^1].Status.Should().Be(Failed);
        world.JobUpdates[^1].ErrorMessage.Should().Contain(Other);
    }

    [Fact(DisplayName = "#4848: a record that became secure between the tries gets no attachment in the old container")]
    public async Task ARetry_AfterTheRecordBecameSecure_StoresNothingInTheOldContainer()
    {
        var (world, message) = await FailedOnceAsync();
        var matter = world.Pointers.Rows.Single(r => r.Key.Item1 == "sprk_matter");
        matter.Value["sprk_issecure"] = true;
        matter.Value["sprk_containerid"] = "b!secure";
        world.Pointers.SecureClaims["b!secure"] = matter.Key;

        (await world.Worker.ProcessAsync(message, CancellationToken.None)).Retryable.Should().BeTrue();

        world.Created.Should().HaveCount(1);
        world.Drive.Paths.Should().HaveCount(1);
    }

    /// <summary>A first save whose second attachment failed, and the message of its retry; the upload works from now on.</summary>
    private static async Task<(S.World World, OfficeJobMessage Retry)> FailedOnceAsync()
    {
        var world = TwoAttachments();
        FailUploads(world, Other, times: 1);
        var message = world.Message(world.Payload(selection: null));
        (await world.Worker.ProcessAsync(message, CancellationToken.None)).Retryable.Should().BeTrue();
        return (world, message with { Attempt = 2 });
    }

    private static EntityReference OrdinaryProject(S.World world)
    {
        var project = Guid.NewGuid();
        world.Pointers.AddOrdinaryRecord("project", project);
        return new EntityReference("sprk_project", project);
    }

    private static Entity Row(S.World world) => world.Pointers.Rows[("sprk_document", S.EmlDocumentId)];

    [Fact(DisplayName = "#4868: a message delivered again follows the email as it is now, like a retry")]
    public async Task ASecondDelivery_AfterTheRecordBecameSecure_StoresNothingInTheOldContainer()
    {
        var (world, retry) = await FailedOnceAsync();
        var matter = world.Pointers.Rows.Single(r => r.Key.Item1 == "sprk_matter");
        matter.Value["sprk_issecure"] = true;
        matter.Value["sprk_containerid"] = "b!secure";
        world.Pointers.SecureClaims["b!secure"] = matter.Key;

        (await world.Worker.ProcessAsync(retry with { Attempt = 1, DeliveryCount = 2 }, CancellationToken.None)).Retryable.Should().BeTrue();

        world.Created.Should().HaveCount(1);
        world.Drive.Paths.Should().HaveCount(1);
    }

    [Theory(DisplayName = "#4868: the delivery count is the broker's: the body cannot set it, and no message carries it")]
    [InlineData(1, false)]
    [InlineData(2, true)]
    public void TheDeliveryCount_IsTheBrokers(int delivered, bool mayHaveRunBefore)
    {
        var world = TwoAttachments();
        var body = System.Text.Json.Nodes.JsonNode.Parse(JsonSerializer.Serialize(world.Message(world.Payload(selection: null))))!.AsObject();
        body.ContainsKey("DeliveryCount").Should().BeFalse("a retry's message starts again");
        body["DeliveryCount"] = 7;
        body["deliveryCount"] = 7;

        var message = UploadFinalizationWorker.ReadMessage(Azure.Messaging.ServiceBus.ServiceBusModelFactory.ServiceBusReceivedMessage(
            BinaryData.FromString(body.ToJsonString()), deliveryCount: delivered))!;

        message.DeliveryCount.Should().Be(delivered);
        message.MayHaveRunBefore.Should().Be(mayHaveRunBefore);
    }

    [Fact(DisplayName = "#4848: an attachments-only add keeps its outcome: recorded as incomplete with the names, not retried")]
    public async Task AnAdd_IsNotRetried()
    {
        var world = TwoAttachments();
        FailUploads(world, Other, times: int.MaxValue);

        var outcome = await world.Worker.ProcessAsync(
            world.Message(world.Payload([Other], attachmentsOnly: true)), CancellationToken.None);

        outcome.IsSuccess.Should().BeTrue();
        world.JobUpdates[^1].Stage.Should().Be("AttachmentsIncomplete");
        world.JobUpdates[^1].ErrorMessage.Should().Contain(Other);
    }

    private static S.World TwoAttachments(ILogger<UploadFinalizationWorker>? logger = null)
    {
        var attachments = new[] { S.Attachment("a1", S.SameName, S.First), S.Attachment("a2", Other, S.Second) };
        return logger is null ? new S.World(attachments) : new S.World(logger, attachments);
    }

    private static int Artifacts(S.World world) => world.Jobs.Invocations.Count(i => i.Method.Name == "CreateEmailArtifactAsync");

    /// <summary>The next <paramref name="times"/> uploads of <paramref name="name"/> fault; every other upload works.</summary>
    private static void FailUploads(S.World world, string name, int times)
    {
        var failing = _failing.GetOrCreateValue(world);
        if (times == 0)
        {
            failing.Clear();
        }
        else
        {
            failing[name] = times;
        }

        world.Spe.Setup(s => s.UploadSmallAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<Stream>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((string _, string path, Stream content, CancellationToken _) =>
            {
                if (failing.Keys.FirstOrDefault(path.EndsWith) is { } key && failing[key]-- > 0)
                {
                    throw new IOException($"Test: the upload of {path} failed.");
                }

                return (FileHandleDto?)world.Drive.Put(path, content);
            });
    }

    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<S.World, Dictionary<string, int>> _failing = new();

    private sealed class ListLogger : ILogger<UploadFinalizationWorker>
    {
        public List<string> Lines { get; } = new();

        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
            => Lines.Add($"{formatter(state, exception)} {exception}");
    }
}
