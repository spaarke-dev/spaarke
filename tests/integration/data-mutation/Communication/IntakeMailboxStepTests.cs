// KEEP path classification (ADR-038 §2 + tests/CLAUDE.md):
//   - Category: `data-mutation`
//   - Path:     `tests/integration/data-mutation/Communication/**`
//   - Justification: spaarke-intake-pipeline-r1 task 040 (FR-17, NFR-04) — the email door over the REAL inbound job handler and processor, the
//     REAL step, submit service, run starter, run store and container resolver; in-memory only at the module boundaries.

using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Xrm.Sdk;
using Moq;
using Sprk.Bff.Api.Models;
using Sprk.Bff.Api.Infrastructure.Dataverse;
using Sprk.Bff.Api.Services.Communication.Engine;
using Sprk.Bff.Api.Services.Dataverse;
using Sprk.Bff.Api.Services.Intake;
using Sprk.Bff.Api.Services.Jobs;
using Sprk.Bff.Api.Tests.Integration.DataMutation.Intake;
using Xunit;

namespace Sprk.Bff.Api.Tests.Services.Communication;

public sealed class IntakeMailboxStepTests
{
    private const int Nda = 100000000;
    private static readonly Guid SecondThread = Guid.Parse("04000000-0000-4000-8000-0000000000e2");

    /// <summary>The inbound mail world with the door's own rows beside it; the step sees the filed emails as they are when it runs.</summary>
    private sealed class DoorWorld
    {
        public IntakeSubmitTestWorld Intake { get; } = new();
        public InboundMailWorld Mail { get; }
        public int StepRuns { get; private set; }

        /// <summary>How the filing left the email beyond what the mail world does.</summary>
        public Action<Entity>? Filed { get; set; }

        public DoorWorld(bool on = true)
        {
            if (on)
                Intake.Bed.Options.CurrentValue.Doors["Email"] = true;
            Mail = new InboundMailWorld(services: s => s.AddScoped<IntakeMailboxStep>(_ => new StepOverBothWorlds(this))) { Match = null };
            IReadOnlySet<string> roots = new HashSet<string>(StringComparer.Ordinal) { "sprk_project", "sprk_matter", "sprk_workassignment" };
            Intake.Registry.Setup(r => r.GetSecurableEntitiesAsync(It.IsAny<CancellationToken>())).ReturnsAsync(roots);
            Intake.Registry.Setup(r => r.GetSecurableContainerOwnersAsync(It.IsAny<CancellationToken>())).ReturnsAsync(roots);
            Intake.Registry.Setup(r => r.ClassifyEntityAsync("sprk_matter", It.IsAny<CancellationToken>())).ReturnsAsync(EntitySecurability.Securable);
            SetMailbox(InboundMailWorld.MailboxId, intake: true);
            SetMailbox(InboundMailWorld.OtherMailboxId, intake: false);
        }

        public void SetMailbox(Guid id, bool intake, int? type = Nda)
        {
            var row = new Entity("sprk_communicationaccount", id) { ["sprk_isintakemailbox"] = intake };
            if (type is { } value)
                row["sprk_intakedefaultrequesttype"] = new OptionSetValue(value);
            Intake.Bed.Dataverse.Seed(row);
        }

        public IReadOnlyList<Entity> Requests => Intake.Bed.Dataverse.All(IntakeRunStore.RequestEntity)
            .Where(r => r.Id != IntakeRunTestBed.RequestId).ToList();

        public IReadOnlyList<Entity> Runs => Intake.Bed.Dataverse.All(IntakeRunStore.RunEntity);

        /// <summary>A further message: its own ids, on <paramref name="thread"/>.</summary>
        public Task<JobOutcome> DeliverNextAsync(string id, Guid? thread, bool reply, int delivery = 1, string answers = InboundMailWorld.InternetId)
        {
            Mail.InternetMessageId = $"<{id}@firm.example>";
            Mail.GivenThread = thread;
            Mail.Headers.Clear();
            if (reply)
                Mail.Headers.Add(("In-Reply-To", answers));
            return Mail.DeliverAsync(delivery, Guid.NewGuid(), graphId: id);
        }

        public void EndRun(Guid runId)
        {
            var row = Intake.Bed.Dataverse.Get(IntakeRunStore.RunEntity, runId);
            row[IntakeRunStore.RunStatus] = new OptionSetValue((int)ProcessingJobStatus.Completed);
            Intake.Bed.Dataverse.Seed(row);
        }

        private sealed class StepOverBothWorlds(DoorWorld world) : IntakeMailboxStep(
            world.Intake.Service(), world.Intake.Bed.Dataverse.Object, Containers(world), world.Intake.Bed.Options, world.Intake.Bed.Time,
            world.Intake.Bed.Logs.CreateLogger<IntakeMailboxStep>())
        {
            private static CommunicationContainerResolver Containers(DoorWorld world) => new(
                new RecordContainerResolver(
                    world.Intake.Registry.Object, world.Intake.Bed.Dataverse.Object, world.Intake.Bed.Logs.CreateLogger<RecordContainerResolver>()),
                world.Intake.Registry.Object, world.Intake.Bed.Logs.CreateLogger<CommunicationContainerResolver>());

            public override Task<IntakeMailOutcome> RunAsync(IntakeMail mail, CancellationToken ct)
            {
                world.StepRuns++;
                foreach (var email in world.Mail.All("sprk_communication"))
                {
                    var copy = new Entity(email.LogicalName, email.Id) { ["createdon"] = world.Intake.Bed.Time.GetUtcNow().UtcDateTime };
                    foreach (var (column, value) in email.Attributes)
                        copy[column] = value;
                    if (email.Id == mail.CommunicationId)
                        world.Filed?.Invoke(copy);
                    world.Intake.Bed.Dataverse.Seed(copy);
                }

                return base.RunAsync(mail, ct);
            }
        }
    }

    [Fact]
    public async Task NewMail_IsFiled_AndGivesOneEmailRequestWithItsOwnFilesAndOneRun()
    {
        var world = new DoorWorld();

        var outcome = await world.Mail.DeliverAsync();

        outcome.Status.Should().Be(JobStatus.Completed);
        var email = world.Mail.Communication;
        var request = world.Requests.Should().ContainSingle().Subject;
        request.GetAttributeValue<OptionSetValue>(IntakeRunStore.RequestChannel).Value.Should().Be(IntakeChannels.Email);
        request.GetAttributeValue<OptionSetValue>(IntakeRunStore.RequestType).Value.Should().Be(Nda);
        request.GetAttributeValue<OptionSetValue>(IntakeRunStore.RequestIntakeStage).Value.Should().Be(IntakeRequestStages.Submitted);
        request.GetAttributeValue<bool>(IntakeStatusNotifier.RequestSendEmailUpdates).Should().BeTrue();
        request.GetAttributeValue<EntityReference>("sprk_regardingcommunication").Id.Should().Be(email.Id);
        email.Contains("sprk_regardingservicerequest").Should().BeFalse("the filed email itself is left as it was filed");

        var run = world.Runs.Should().ContainSingle().Subject;
        run.GetAttributeValue<string>(IntakeRunStore.RunCorrelation).Should().Be(email.Id.ToString("D"));
        request.GetAttributeValue<EntityReference>(IntakeRunStore.RequestCurrentRun).Id.Should().Be(run.Id);
        world.Intake.RunJobsSent.Should().Be(1);

        // Both files named report.pdf and the brief; the filtered logo is no file of the request.
        world.Intake.Uploads.Select(u => u.Bytes).Should().BeEquivalentTo(
            [InboundMailWorld.Bytes(1), InboundMailWorld.Bytes(2), InboundMailWorld.Bytes(3)]);
        world.Intake.Uploads.Select(u => u.Path).Should().OnlyHaveUniqueItems();
        world.Intake.DocumentCreates.Should().HaveCount(3).And.OnlyContain(d => d.RelatedServiceRequestId == request.Id);

        // The owner is asked over the mailbox and nothing else.
        world.Intake.OwnerQuestions.Should().Contain(q =>
            q.TargetEntityLogicalName == "sprk_communicationaccount" && q.TargetRecordId == InboundMailWorld.MailboxId);
    }

    [Fact]
    public async Task ATypeWithAClassifier_SelectsItsOwnSubjects()
    {
        var world = new DoorWorld();

        await world.Mail.DeliverAsync();

        var run = world.Intake.Bed.Run(world.Runs.Single().Id);
        run.State.ContentDocumentIds.Should().HaveCount(3);
        run.State.SubjectDocumentIds.Should().BeNullOrEmpty("the NDA run classifies the files and picks among them");
    }

    [Fact]
    public async Task AFaultHalfwayThroughTheFiles_IsRetried_AndEndsInOneRequestAndOneRun()
    {
        var world = new DoorWorld();
        var uploads = 0;
        world.Intake.UploadFault = _ => ++uploads == 2 ? new InvalidOperationException("storage is down") : null;

        var first = await world.Mail.DeliverAsync();

        first.Status.Should().Be(JobStatus.Failed);
        world.Mail.Communication.Should().NotBeNull("the filing never waits for the request");
        world.Mail.AttachmentRows.Should().NotBeEmpty();
        world.Runs.Should().BeEmpty();

        world.Mail.Restart();
        var second = await world.Mail.DeliverAsync(delivery: 2);

        second.Status.Should().Be(JobStatus.Completed);
        world.Requests.Should().ContainSingle();
        world.Runs.Should().ContainSingle();
        world.Intake.RunJobsSent.Should().Be(1);
        world.Intake.Bed.Dataverse.All(IntakeRunStore.DocumentEntity).Count(d => d.Id != IntakeRunTestBed.DocumentId).Should().Be(3);
    }

    [Fact]
    public async Task AProcessThatDiesAfterTheRunStarted_LeavesOneRequestAndOneRunOnRedelivery()
    {
        var world = new DoorWorld();
        await world.Mail.DeliverAsync();
        world.Mail.Cache.Lose(""); // nothing is known of the first run any more

        world.Mail.Restart();
        await world.Mail.DeliverAsync(delivery: 2);

        world.StepRuns.Should().Be(2, "the door ran again and found what it had made");
        world.Mail.All("sprk_communication").Should().ContainSingle();
        world.Requests.Should().ContainSingle();
        world.Runs.Should().ContainSingle();
        world.Intake.RunJobsSent.Should().Be(1);
    }

    [Fact]
    public async Task ARequestHalfMadeWhenEverythingKnownOfTheRunIsLost_IsCompleted()
    {
        var world = new DoorWorld();
        world.Intake.UploadFault = _ => new InvalidOperationException("storage is down");
        await world.Mail.DeliverAsync();
        world.Runs.Should().BeEmpty();
        world.Intake.UploadFault = null;
        world.Mail.Cache.Lose("");

        world.Mail.Restart();
        var outcome = await world.Mail.DeliverAsync(delivery: 2);

        outcome.Status.Should().Be(JobStatus.Completed);
        world.Requests.Should().ContainSingle();
        world.Runs.Should().ContainSingle();
    }

    [Fact]
    public async Task AMailboxWhoseAccountCannotBeRead_IsRetried_NotTakenForNone()
    {
        var world = new DoorWorld();
        world.Mail.AccountsDown = true;
        (await world.Mail.DeliverAsync()).Status.Should().Be(JobStatus.Failed);
        world.Mail.Communication.Should().NotBeNull();

        world.Mail.AccountsDown = false;
        world.Mail.Restart();
        (await world.Mail.DeliverAsync(delivery: 2)).Status.Should().Be(JobStatus.Completed);

        world.Requests.Should().ContainSingle();
        world.Runs.Should().ContainSingle();
    }

    [Fact]
    public async Task OldMail_IsFiledOnly()
    {
        var world = new DoorWorld();
        world.Mail.ReceivedAt = world.Intake.Bed.Time.GetUtcNow().AddDays(-4).ToString("yyyy-MM-ddTHH:mm:ssZ", System.Globalization.CultureInfo.InvariantCulture);

        var outcome = await world.Mail.DeliverAsync();

        outcome.Status.Should().Be(JobStatus.Completed);
        world.Mail.Communication.Should().NotBeNull();
        world.Requests.Should().BeEmpty();
    }

    [Fact]
    public async Task ALateRepeatOfTheFirstEmail_DoesNotReplaceTheNewerReview()
    {
        var world = new DoorWorld();
        await world.Mail.DeliverAsync();
        var first = world.Runs.Single().Id;
        world.EndRun(first);
        await world.DeliverNextAsync("reply-1", InboundMailWorld.Thread, reply: true);
        var second = world.Runs.Single(r => r.Id != first).Id;
        world.EndRun(second);
        world.Mail.Cache.Lose("");

        world.Mail.InternetMessageId = InboundMailWorld.InternetId;
        world.Mail.Headers.Clear();
        await world.Mail.DeliverAsync(jobId: Guid.NewGuid());

        world.StepRuns.Should().Be(3);
        world.Requests.Single().GetAttributeValue<EntityReference>(IntakeRunStore.RequestCurrentRun).Id.Should().Be(second);
        world.Runs.Should().HaveCount(2);
    }

    [Fact]
    public async Task MailThatOnlyQuotesARequest_NeverJoinsIt_AndIsHandedToAPerson()
    {
        var world = new DoorWorld();
        await world.Mail.DeliverAsync();
        world.EndRun(world.Runs.Single().Id);
        var request = world.Requests.Single().Id;
        var uploaded = world.Intake.Uploads.Count;
        // The filing found the request's number in the text and filed the email on it.
        world.Filed = email => email["sprk_regardingservicerequest"] = new EntityReference(IntakeRunStore.RequestEntity, request);

        var outcome = await world.DeliverNextAsync("stranger-1", InboundMailWorld.Thread, reply: false);

        outcome.Status.Should().Be(JobStatus.Failed);
        world.Mail.Restart();
        (await world.DeliverNextAsync("stranger-1", InboundMailWorld.Thread, reply: false, delivery: 5)).Status.Should().Be(JobStatus.Poisoned);
        world.Runs.Should().ContainSingle();
        world.Requests.Should().ContainSingle();
        world.Intake.Uploads.Should().HaveCount(uploaded);
        NeedsAPerson(world).Should().BeTrue();
    }

    [Fact]
    public async Task AReplyToAnEmailWeSentAboutTheRequest_IsARunOfIt()
    {
        var world = new DoorWorld();
        await world.Mail.DeliverAsync();
        world.EndRun(world.Runs.Single().Id);
        SeedSent(world, world.Requests.Single().Id);

        await world.DeliverNextAsync("reply-1", SecondThread, reply: true, answers: SentId);

        world.Requests.Should().ContainSingle();
        world.Runs.Should().HaveCount(2);
    }

    [Fact]
    public async Task AReplyWhileTheAnsweredEmailIsStillBeingProcessed_Waits()
    {
        var world = new DoorWorld();
        SeedReceived(world, world.Intake.Bed.Time.GetUtcNow().UtcDateTime - TimeSpan.FromMinutes(13)); // its fourth retry is still to come

        var outcome = await world.DeliverNextAsync("reply-1", InboundMailWorld.Thread, reply: true, answers: "<earlier@firm.example>");

        outcome.Status.Should().Be(JobStatus.Failed);
        world.Requests.Should().BeEmpty();
        IntakeMailboxStep.AnsweredWait.Should().BeLessThan(JobContract.RetryWindow, "the last delivery must no longer wait");
    }

    [Fact]
    public async Task AnOldReply_DoesNotWait_AndStartsNothing()
    {
        var world = new DoorWorld();
        world.Mail.ReceivedAt = DaysAgo(world, 4);
        SeedReceived(world, world.Intake.Bed.Time.GetUtcNow().UtcDateTime);

        var outcome = await world.DeliverNextAsync("reply-1", InboundMailWorld.Thread, reply: true, answers: "<earlier@firm.example>");

        outcome.Status.Should().Be(JobStatus.Completed);
        world.Requests.Should().BeEmpty();
    }

    [Fact]
    public async Task AnOldEmailTheDoorFailedOn_StaysOld()
    {
        var world = new DoorWorld();
        world.Mail.ReceivedAt = DaysAgo(world, 4);
        world.Mail.AccountsDown = true;
        (await world.Mail.DeliverAsync()).Status.Should().Be(JobStatus.Failed);

        world.Mail.AccountsDown = false;
        world.Mail.Restart();
        var outcome = await world.Mail.DeliverAsync(delivery: 2);

        outcome.Status.Should().Be(JobStatus.Completed);
        world.StepRuns.Should().Be(1);
        world.Requests.Should().BeEmpty();
    }

    [Fact]
    public async Task ARefusedEmailWithMissingFiles_IsToldEvenIfItsSenderWasAnnouncedToday()
    {
        var world = new DoorWorld();
        Task Tell(string id, int missing) => world.Mail.Processor.AlertIntakeRefusedAsync(id, Guid.NewGuid(), "sender", missing, CancellationToken.None);

        await Tell("a", 0);
        var told = world.Mail.All("appnotification").Count;
        told.Should().BePositive();
        await Tell("b", 0);
        world.Mail.All("appnotification").Should().HaveCount(told);
        await Tell("c", 1);
        world.Mail.All("appnotification").Should().HaveCount(2 * told);
    }

    [Fact]
    public async Task ASenderIsNotCountedAsAnnounced_WhenNobodyCouldBeTold()
    {
        var world = new DoorWorld();
        world.Mail.Fault = operation => operation == "create appnotification" ? new TimeoutException() : null;
        await world.Mail.Processor.AlertIntakeRefusedAsync("a", Guid.NewGuid(), "sender", 0, CancellationToken.None);
        world.Mail.All("appnotification").Should().BeEmpty();

        world.Mail.Fault = null;
        await world.Mail.Processor.AlertIntakeRefusedAsync("b", Guid.NewGuid(), "sender", 0, CancellationToken.None);

        world.Mail.All("appnotification").Should().NotBeEmpty();
    }

    private static string DaysAgo(DoorWorld world, int days) =>
        world.Intake.Bed.Time.GetUtcNow().AddDays(-days).ToString("yyyy-MM-ddTHH:mm:ssZ", System.Globalization.CultureInfo.InvariantCulture);

    [Fact]
    public async Task AReplyToAnOlderEmailThatStartedNothing_IsANewRequest()
    {
        var world = new DoorWorld();
        SeedReceived(world, world.Intake.Bed.Time.GetUtcNow().UtcDateTime - IntakeMailboxStep.AnsweredWait - TimeSpan.FromMinutes(1));

        await world.DeliverNextAsync("reply-1", InboundMailWorld.Thread, reply: true, answers: "<earlier@firm.example>");

        world.Requests.Should().ContainSingle();
    }

    [Fact]
    public async Task AnEmailTheDoorFailedOn_IsStillTakenWhenItIsResubmittedDaysLater()
    {
        var world = new DoorWorld();
        world.Mail.ReceivedAt = world.Intake.Bed.Time.GetUtcNow().ToString("yyyy-MM-ddTHH:mm:ssZ", System.Globalization.CultureInfo.InvariantCulture);
        world.Intake.Owner = new RecordOwnerResolution(RecordOwnerOutcome.Refused, null, "unreadable", "test");
        await world.Mail.DeliverAsync(delivery: 5);
        world.Requests.Should().BeEmpty();

        world.Intake.Owner = null;
        world.Intake.Bed.Time.Advance(TimeSpan.FromDays(5));
        world.Mail.Restart(TimeSpan.FromDays(5));
        var outcome = await world.Mail.DeliverAsync(jobId: Guid.NewGuid());

        outcome.Status.Should().Be(JobStatus.Completed);
        world.Requests.Should().ContainSingle();
        world.Runs.Should().ContainSingle();
    }

    [Theory]
    [InlineData(InboundMailWorld.Mailbox)]
    [InlineData(InboundMailWorld.OtherMailbox)]
    public async Task AFinishedEmailThatIsMovedLongAfter_RaisesNoAlert(string mailbox)
    {
        var world = new DoorWorld();
        await world.Mail.DeliverAsync(mailbox: mailbox);
        world.Mail.Cache.Lose("");
        world.Mail.MessageGone = true;

        var outcome = await world.Mail.DeliverAsync(jobId: Guid.NewGuid(), mailbox: mailbox);

        outcome.Status.Should().Be(JobStatus.Completed);
        world.Mail.All("appnotification").Should().NotContain(n => n.GetAttributeValue<string>("title") == "Inbound email not finished");
        world.Mail.Log.Any(l => l.ToString()!.Contains("whether the email door owed it a request", StringComparison.Ordinal))
            .Should().Be(mailbox == InboundMailWorld.Mailbox, "at a mailbox that is no intake mailbox the message is not even fetched");
    }

    private const string SentId = "<status-1@spaarke.example>";

    /// <summary>An email this server sent about the request (a status email).</summary>
    private static void SeedSent(DoorWorld world, Guid request) => world.Mail.Seed(
        new Entity("sprk_communication", Guid.Parse("04000000-0000-4000-8000-0000000000d1"))
        {
            ["sprk_internetmessageid"] = SentId,
            ["sprk_direction"] = new OptionSetValue(100000001),
            ["sprk_regardingservicerequest"] = new EntityReference(IntakeRunStore.RequestEntity, request),
        });

    /// <summary>A received email the door has not answered for.</summary>
    private static void SeedReceived(DoorWorld world, DateTime createdOn) => world.Mail.Seed(
        new Entity("sprk_communication", Guid.Parse("04000000-0000-4000-8000-0000000000d2"))
        {
            ["sprk_internetmessageid"] = "<earlier@firm.example>",
            ["sprk_direction"] = new OptionSetValue(100000000),
            ["createdon"] = createdOn,
        });

    [Fact]
    public async Task MailOnAThreadItSharesWithAnotherRequest_IsItsOwnRequest()
    {
        var world = new DoorWorld();
        await world.Mail.DeliverAsync();

        await world.DeliverNextAsync("other-1", InboundMailWorld.Thread, reply: true, answers: "<elsewhere@other.example>");

        world.Requests.Should().HaveCount(2);
        world.Runs.Should().HaveCount(2);
    }

    [Fact]
    public async Task AReplyToAReply_IsARunOfTheSameRequest()
    {
        var world = new DoorWorld();
        await world.Mail.DeliverAsync();
        world.EndRun(world.Runs.Single().Id);
        await world.DeliverNextAsync("reply-1", InboundMailWorld.Thread, reply: true);

        await world.DeliverNextAsync("reply-2", SecondThread, reply: true, answers: "<reply-1@firm.example>");

        world.Requests.Should().ContainSingle();
        world.Runs.Should().HaveCount(3);
    }

    [Fact]
    public async Task AReplyToAnEmailWhoseRequestIsHalfMade_WaitsForIt()
    {
        var world = new DoorWorld();
        world.Intake.UploadFault = _ => new InvalidOperationException("storage is down");
        await world.Mail.DeliverAsync();
        world.Intake.UploadFault = null;

        (await world.DeliverNextAsync("reply-1", InboundMailWorld.Thread, reply: true)).Status.Should().Be(JobStatus.Failed);

        world.Requests.Should().ContainSingle();
        world.Runs.Should().BeEmpty();
    }

    [Fact]
    public async Task MailWithTooManyFiles_IsFiled_AndHandedToAPerson()
    {
        var world = new DoorWorld();
        world.Mail.Attachments = [.. Enumerable.Range(1, IntakeMailboxStep.MaxFiles + 1).Select(i =>
            new InboundMailWorld.MailFile($"att-{i:D2}", $"file-{i:D2}.pdf", InboundMailWorld.Bytes((byte)i)))];

        var outcome = await world.Mail.DeliverAsync();

        outcome.Status.Should().Be(JobStatus.Completed);
        world.Requests.Should().BeEmpty();
        world.Intake.Uploads.Should().BeEmpty();
        NeedsAPerson(world).Should().BeTrue();

        // Anyone can send such emails without end: a sender is announced once a day.
        var told = world.Mail.All("appnotification").Count;
        await world.DeliverNextAsync("many-2", SecondThread, reply: false);
        world.Mail.All("appnotification").Should().HaveCount(told);
    }

    private static bool NeedsAPerson(DoorWorld world) => world.Mail.All("appnotification").Any(n =>
        n.GetAttributeValue<string>("title") == "Inbound email needs an intake request by hand");

    [Fact]
    public async Task AReplyAfterTheReviewEnded_StartsASecondRunOnTheSameRequest()
    {
        var world = new DoorWorld();
        await world.Mail.DeliverAsync();
        var first = world.Runs.Single();
        world.EndRun(first.Id);

        var outcome = await world.DeliverNextAsync("reply-1", InboundMailWorld.Thread, reply: true);

        outcome.Status.Should().Be(JobStatus.Completed);
        var request = world.Requests.Should().ContainSingle().Subject;
        world.Runs.Should().HaveCount(2);
        world.Intake.RunJobsSent.Should().Be(2);
        request.GetAttributeValue<EntityReference>(IntakeRunStore.RequestCurrentRun).Id.Should().NotBe(first.Id);
    }

    [Fact]
    public async Task AReplyDuringAnOpenReview_IsHeld_AndLeavesTheOpenReviewCurrent()
    {
        var world = new DoorWorld();
        await world.Mail.DeliverAsync();
        var first = world.Runs.Single();

        var outcome = await world.DeliverNextAsync("reply-1", InboundMailWorld.Thread, reply: true);

        outcome.Status.Should().Be(JobStatus.Completed);
        var request = world.Requests.Should().ContainSingle().Subject;
        request.GetAttributeValue<EntityReference>(IntakeRunStore.RequestCurrentRun).Id.Should().Be(first.Id);
        var held = world.Intake.Bed.Run(world.Runs.Single(r => r.Id != first.Id).Id);
        held.State.Held!.Code.Should().Be(IntakeRunCodes.ReplyWaitsForOpenReview);
        world.Intake.RunJobsSent.Should().Be(1, "the held run waits for a re-drive");
    }

    [Fact]
    public async Task AReplyWhoseReviewSlotIsTakenWhileItIsPrepared_IsHeld_NotSent()
    {
        var world = new DoorWorld();
        await world.Mail.DeliverAsync();
        var first = world.Runs.Single();
        world.EndRun(first.Id);
        var requestId = world.Requests.Single().Id;
        var other = Guid.Parse("04000000-0000-4000-8000-0000000000f1");
        void AnotherReplyTakesTheSlot()
        {
            var run = new Entity(IntakeRunStore.RunEntity, other);
            foreach (var (column, value) in world.Intake.Bed.Dataverse.Get(IntakeRunStore.RunEntity, first.Id).Attributes)
                run[column] = value;
            run[IntakeRunStore.RunStatus] = new OptionSetValue((int)ProcessingJobStatus.Pending);
            world.Intake.Bed.Dataverse.Seed(run);
            var request = world.Intake.Bed.Dataverse.Get(IntakeRunStore.RequestEntity, requestId);
            request[IntakeRunStore.RequestCurrentRun] = new EntityReference(IntakeRunStore.RunEntity, other);
            world.Intake.Bed.Dataverse.Seed(request);
        }

        world.Intake.UploadFault = _ =>
        {
            AnotherReplyTakesTheSlot();
            return null;
        };

        var outcome = await world.DeliverNextAsync("reply-1", InboundMailWorld.Thread, reply: true);

        outcome.Status.Should().Be(JobStatus.Completed);
        world.Intake.RunJobsSent.Should().Be(1, "only the first review was sent; a run that is not current can never be approved");
        world.Requests.Single().GetAttributeValue<EntityReference>(IntakeRunStore.RequestCurrentRun).Id.Should().Be(other);
        var reply = world.Runs.Single(r => r.Id != first.Id && r.Id != other);
        world.Intake.Bed.Run(reply.Id).State.Held!.Code.Should().Be(IntakeRunCodes.ReplyWaitsForOpenReview);
    }

    [Fact]
    public async Task AReplyWhoseHoldBrokeOffAfterItsClaim_IsRetried_UntilTheClaimIsOld_AndThenHeld()
    {
        var world = new DoorWorld();
        await world.Mail.DeliverAsync();
        var first = world.Runs.Single();
        // The hold's claim is written; its hold and its release are not.
        world.Intake.Bed.Dataverse.RunWriteHook = (state, _) => state.Held is not null || state.Claim is null ? new TimeoutException("down") : null;
        (await world.DeliverNextAsync("reply-1", InboundMailWorld.Thread, reply: true)).Status.Should().Be(JobStatus.Failed);
        world.Intake.Bed.Dataverse.RunWriteHook = null;
        var reply = world.Runs.Single(r => r.Id != first.Id).Id;
        world.Intake.Bed.Run(reply).State.Claim.Should().NotBeNull();

        world.Mail.Restart();
        var early = await world.DeliverNextAsync("reply-1", InboundMailWorld.Thread, reply: true, delivery: 2);
        world.Mail.Restart();
        world.Intake.Bed.Time.Advance(IntakeRunStore.ClaimLease);
        var last = await world.DeliverNextAsync("reply-1", InboundMailWorld.Thread, reply: true, delivery: 3);

        early.Status.Should().Be(JobStatus.Failed, "an email has no second submit: a completed job would leave the run unsent for good");
        last.Status.Should().Be(JobStatus.Completed);
        world.Intake.Bed.Run(reply).State.Held!.Code.Should().Be(IntakeRunCodes.ReplyWaitsForOpenReview);
    }

    [Fact]
    public async Task FilesOfOneNameAndSize_AreAllCopied_WhenAnotherMailboxFinishesTheRequest()
    {
        var world = new DoorWorld();
        world.SetMailbox(InboundMailWorld.OtherMailboxId, intake: true);
        byte[]? failed = null;
        var uploads = 0;
        world.Intake.UploadFault = file => ++uploads == 3 ? Fail(file.Content) : null;
        Exception Fail(byte[] content)
        {
            failed = content;
            return new InvalidOperationException("storage is down");
        }

        (await world.Mail.DeliverAsync(graphId: "copy-1", mailbox: InboundMailWorld.OtherMailbox)).Status.Should().Be(JobStatus.Failed);
        world.Intake.Uploads.Clear();

        // The other mailbox's copy: the same files, other attachment ids, listed the other way round.
        world.Mail.Attachments = [.. world.Mail.Attachments.AsEnumerable().Reverse().Select((file, i) => file with { Id = $"other-{i}" })];
        world.Mail.Restart();
        (await world.Mail.DeliverAsync(jobId: Guid.NewGuid())).Status.Should().Be(JobStatus.Completed);

        world.Intake.Uploads.Should().ContainSingle().Which.Bytes.Should().Equal(failed, "the two finished files are not copied again");
        world.Runs.Should().ContainSingle();
    }

    [Fact]
    public async Task AReplyToAnEmailWeNeverReceived_IsANewRequest()
    {
        var world = new DoorWorld();

        var outcome = await world.DeliverNextAsync("reply-1", thread: null, reply: true, answers: "<elsewhere@other.example>");

        outcome.Status.Should().Be(JobStatus.Completed);
        world.Requests.Should().ContainSingle();
    }

    [Fact]
    public async Task ANewMailWithNoThread_IsANewRequest()
    {
        var world = new DoorWorld();

        await world.DeliverNextAsync("new-1", thread: null, reply: false);

        world.Requests.Should().ContainSingle();
    }

    [Fact]
    public async Task AReplyOnAnotherDoorsRequest_IsFiledOnly()
    {
        var world = new DoorWorld();
        await world.Mail.DeliverAsync();
        var request = world.Requests.Single();
        request[IntakeRunStore.RequestChannel] = new OptionSetValue(IntakeChannels.Console);
        request.Attributes.Remove("sprk_regardingcommunication"); // no email started it; we only wrote about it
        world.Intake.Bed.Dataverse.Seed(request);
        SeedSent(world, request.Id);

        var outcome = await world.DeliverNextAsync("reply-1", InboundMailWorld.Thread, reply: true, answers: SentId);

        outcome.Status.Should().Be(JobStatus.Completed);
        world.Mail.All("sprk_communication").Should().HaveCount(3);
        world.Requests.Should().ContainSingle();
        world.Runs.Should().ContainSingle();
    }

    [Fact]
    public async Task MailOverTheSendersCap_IsFiled_WithoutRequestOrRun_AndWarnsWithoutTheAddress()
    {
        var world = new DoorWorld();
        world.Intake.Bed.Options.CurrentValue.Email.PerSenderDailyCap = 1;
        await world.Mail.DeliverAsync();

        var outcome = await world.DeliverNextAsync("new-2", SecondThread, reply: false);

        outcome.Status.Should().Be(JobStatus.Completed, "over the cap is a decision, not a fault to retry");
        world.Mail.All("sprk_communication").Should().HaveCount(2);
        world.Requests.Should().ContainSingle();
        world.Runs.Should().ContainSingle();
        var log = world.Intake.Bed.Logs.AllText();
        log.Should().Contain("Intake.SenderCapExceeded").And.Contain(IntakeMailboxStep.SenderHash(InboundMailWorld.Sender));
    }

    [Fact]
    public async Task TheCapCountsOnlyToday()
    {
        var world = new DoorWorld();
        world.Intake.Bed.Options.CurrentValue.Email.PerSenderDailyCap = 1;
        await world.Mail.DeliverAsync();
        world.Mail.Change(world.Mail.Communication, ("createdon", world.Intake.Bed.Time.GetUtcNow().UtcDateTime.AddDays(-1)));

        await world.DeliverNextAsync("new-2", SecondThread, reply: false);

        world.Requests.Should().HaveCount(2);
    }

    [Fact]
    public async Task MailAtAMailboxThatIsNotAnIntakeMailbox_StartsNothing()
    {
        var world = new DoorWorld();

        var outcome = await world.Mail.DeliverAsync(mailbox: InboundMailWorld.OtherMailbox);

        outcome.Status.Should().Be(JobStatus.Completed);
        world.StepRuns.Should().Be(1, "the step ran and decided");
        world.Mail.Communication.Should().NotBeNull();
        world.Requests.Should().BeEmpty();
        world.Runs.Should().BeEmpty();
    }

    [Fact]
    public async Task AMailboxThatCannotBeRead_IsRetried_NotTakenForAnOrdinaryOne()
    {
        var world = new DoorWorld();
        world.Intake.Bed.Dataverse.Mock
            .Setup(d => d.RetrieveAsync("sprk_communicationaccount", It.IsAny<Guid>(), It.IsAny<string[]>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new TimeoutException());

        (await world.Mail.DeliverAsync()).Status.Should().Be(JobStatus.Failed);

        world.Mail.Communication.Should().NotBeNull();
    }

    [Fact]
    public async Task WithTheDoorOff_NothingIsReadForIt_AndTheMailIsFiledAsBefore()
    {
        var world = new DoorWorld(on: false);

        var outcome = await world.Mail.DeliverAsync();

        outcome.Status.Should().Be(JobStatus.Completed);
        world.StepRuns.Should().Be(0);
        world.Mail.AttachmentRows.Should().NotBeEmpty();
        world.Requests.Should().BeEmpty();
        world.Intake.Bed.Dataverse.Mock.Invocations.Should().BeEmpty("the mailbox's intake columns may not exist while the door is off");
    }

    [Theory]
    [InlineData("Auto-Submitted", "auto-replied")]
    [InlineData("X-Autoreply", "yes")]
    public async Task AutomaticMail_IsFiled_AndStartsNothing(string header, string value)
    {
        var world = new DoorWorld();
        world.Mail.Headers.Add((header, value));

        var outcome = await world.Mail.DeliverAsync();

        outcome.Status.Should().Be(JobStatus.Completed);
        world.Mail.Communication.Should().NotBeNull();
        world.Requests.Should().BeEmpty();
    }

    [Fact]
    public async Task AnEmailAnotherMailboxCapturedFirst_StillGivesItsRequest_Once()
    {
        var world = new DoorWorld();
        await world.Mail.DeliverAsync(graphId: "copy-1", mailbox: InboundMailWorld.OtherMailbox);
        world.Requests.Should().BeEmpty();

        await world.Mail.DeliverAsync(jobId: Guid.NewGuid());
        await world.Mail.DeliverAsync(delivery: 2, jobId: Guid.NewGuid());

        world.Mail.All("sprk_communication").Should().ContainSingle();
        world.Requests.Should().ContainSingle();
        world.Runs.Should().ContainSingle();
        world.Intake.RunJobsSent.Should().Be(1);
    }

    [Fact]
    public async Task AnEmailFiledToASecureMatter_CopiesNothing_AndIsHandedToAPerson()
    {
        var world = new DoorWorld();
        world.Mail.Match = new EntityReference("sprk_matter", InboundMailWorld.SecureMatter);
        SeedSecureMatter(world);

        var outcome = await world.Mail.DeliverAsync();

        outcome.Status.Should().Be(JobStatus.Completed, "a retry cannot change it");
        NeedsAPerson(world).Should().BeTrue();
        world.Intake.Uploads.Should().BeEmpty();
        world.Intake.DocumentCreates.Should().BeEmpty();
        world.Requests.Should().BeEmpty("a request would carry the secure email's file name");
        world.Runs.Should().BeEmpty();
    }

    private static void SeedSecureMatter(DoorWorld world) =>
        world.Intake.Bed.Dataverse.Seed(new Entity("sprk_matter", InboundMailWorld.SecureMatter)
        {
            ["sprk_issecure"] = true,
            ["sprk_containerid"] = InboundMailWorld.SecureDrive,
        });

    /// <summary>A reply to a status email inherits that email's filing: the request itself.</summary>
    [Theory]
    [InlineData(false, 2)]
    [InlineData(true, 1)] // it also names a secure matter: nothing is copied out of it
    public async Task AReplyFiledOnItsRequest_StartsARun_UnlessItIsAlsoUnderASecureRecord(bool secureMatterToo, int runs)
    {
        var world = new DoorWorld();
        await world.Mail.DeliverAsync();
        world.EndRun(world.Runs.Single().Id);
        SeedSecureMatter(world);
        var request = world.Requests.Single().Id;
        var uploaded = world.Intake.Uploads.Count;
        world.Filed = email =>
        {
            email["sprk_regardingservicerequest"] = new EntityReference(IntakeRunStore.RequestEntity, request);
            email["sprk_regardingrecordid"] = request.ToString("D");
            if (secureMatterToo)
                email["sprk_regardingmatter"] = new EntityReference("sprk_matter", InboundMailWorld.SecureMatter);
        };

        var outcome = await world.DeliverNextAsync("reply-1", InboundMailWorld.Thread, reply: true);

        outcome.Status.Should().Be(JobStatus.Completed);
        NeedsAPerson(world).Should().Be(secureMatterToo);
        world.Requests.Should().ContainSingle();
        world.Runs.Should().HaveCount(runs);
        if (secureMatterToo)
            world.Intake.Uploads.Should().HaveCount(uploaded);
    }

    [Fact]
    public async Task ARequestThatCanNeverBeCompleted_EndsAsADeadLetterThatTellsTheAdministrators()
    {
        var world = new DoorWorld();
        world.Intake.Owner = new RecordOwnerResolution(RecordOwnerOutcome.Refused, null, "unreadable", "test");

        var outcome = await world.Mail.DeliverAsync(delivery: 5);

        outcome.Status.Should().Be(JobStatus.Poisoned);
        world.Mail.Communication.Should().NotBeNull();
        world.Requests.Should().BeEmpty();
        world.Mail.All("appnotification").Should().Contain(n =>
            n.GetAttributeValue<string>("title") == "Inbound email filed without its intake request");
    }

    [Fact]
    public async Task TheDoorsLogsAndJobs_CarryNoSenderSubjectOrFileName()
    {
        var world = new DoorWorld();
        await world.Mail.DeliverAsync();
        await world.DeliverNextAsync("reply-1", InboundMailWorld.Thread, reply: true);

        var written = world.Intake.Bed.Logs.AllText()
            + string.Concat(world.Intake.Bed.Enqueued.Select(j => j.Payload?.RootElement.GetRawText()));
        written.Should().NotContain(InboundMailWorld.Sender).And.NotContain(InboundMailWorld.Subject)
            .And.NotContain("report.pdf").And.NotContain("brief.docx");
    }
}
