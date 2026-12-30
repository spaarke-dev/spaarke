// KEEP path classification (ADR-038 §2 + tests/CLAUDE.md):
//   - Category: `data-mutation`
//   - Path:     `tests/integration/data-mutation/Communication/**`
//   - Justification: spaarke-intake-pipeline-r1 task 040 (FR-17, NFR-04) — the email door over the REAL inbound job handler and processor, the
//     REAL step, submit service, run starter, run store and container resolver; in-memory only at the module boundaries.

using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Microsoft.Xrm.Sdk;
using Moq;
using Sprk.Bff.Api.Configuration;
using Sprk.Bff.Api.Models;
using Sprk.Bff.Api.Infrastructure.Dataverse;
using Sprk.Bff.Api.Services.Communication;
using Sprk.Bff.Api.Services.Communication.Engine;
using Sprk.Bff.Api.Services.Dataverse;
using Sprk.Bff.Api.Services.Intake;
using Sprk.Bff.Api.Services.Jobs;
using Sprk.Bff.Api.Tests.Integration.DataMutation.Intake;
using Sprk.Bff.Api.Tests.DataMutation.ExternalAccess;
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

        /// <summary>A fault while the host builds the step.</summary>
        public Exception? BuildFault { get; set; }

        /// <summary>A fault while the door's switch is read.</summary>
        public Exception? SwitchFault { get; set; }

        public DoorWorld(bool on = true)
        {
            if (on)
                Intake.Bed.Options.CurrentValue.Doors["Email"] = true;
            Mail = new InboundMailWorld(services: s =>
            {
                s.AddScoped<IOptionsMonitor<IntakePipelineOptions>>(_ => SwitchFault is { } fault ? throw fault : Intake.Bed.Options);
                s.AddScoped<IntakeMailboxStep>(_ => BuildFault is { } fault ? throw fault : new StepOverBothWorlds(this));
            })
            { Match = null };
            IReadOnlySet<string> roots = new HashSet<string>(StringComparer.Ordinal) { "sprk_project", "sprk_matter", "sprk_workassignment" };
            Intake.Registry.Setup(r => r.GetSecurableEntitiesAsync(It.IsAny<CancellationToken>())).ReturnsAsync(roots);
            Intake.Registry.Setup(r => r.GetSecurableContainerOwnersAsync(It.IsAny<CancellationToken>())).ReturnsAsync(roots);
            Intake.Registry.Setup(r => r.ClassifyEntityAsync("sprk_matter", It.IsAny<CancellationToken>())).ReturnsAsync(EntitySecurability.Securable);
            SetMailbox(InboundMailWorld.MailboxId, intake: true);
            SetMailbox(InboundMailWorld.OtherMailboxId, intake: false);
            foreach (var thread in new[] { InboundMailWorld.Thread, SecondThread })
                Intake.Bed.Dataverse.Seed(new Entity("sprk_communicationthread", thread));
        }

        public void SetMailbox(Guid id, bool intake, int? type = Nda)
        {
            var row = new Entity("sprk_communicationaccount", id)
            {
                ["sprk_isintakemailbox"] = intake,
                ["sprk_emailaddress"] = id == InboundMailWorld.MailboxId ? InboundMailWorld.Mailbox : InboundMailWorld.OtherMailbox,
            };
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
            world.Intake.Service(), world.Intake.Bed.Dataverse.Object, Containers(world), Records(world), SecureChildShareWorld.ColumnProbe(),
            world.Intake.Bed.Options, world.Intake.Bed.Time, world.Intake.Bed.Logs.CreateLogger<IntakeMailboxStep>())
        {
            private static RecordContainerResolver Records(DoorWorld world) => new(
                world.Intake.Registry.Object, world.Intake.Bed.Dataverse.Object, world.Intake.Bed.Logs.CreateLogger<RecordContainerResolver>());

            private static CommunicationContainerResolver Containers(DoorWorld world) => new(
                Records(world), world.Intake.Registry.Object, world.Intake.Bed.Logs.CreateLogger<CommunicationContainerResolver>());

            public override Task<IntakeMailResult> RunAsync(IntakeMail mail, CancellationToken ct)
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

    // ── #4825: a job sent again after the markers of its run expired ───────────────────────────────────────────────

    [Theory]
    [InlineData(true, false)]
    [InlineData(true, true)]
    [InlineData(false, false)]
    [InlineData(false, true)]
    public async Task AnUnfinishedEmail_SentAgainAfterItsMarkersExpired_IsNeverDone_WhateverTheDoorDidMeanwhile(bool intake, bool duplicateBefore)
    {
        var (world, madeAt) = await UnfinishedAndExpiredAsync(intake);
        var stepRuns = world.StepRuns;
        if (duplicateBefore)
        {
            // The mailbox lists the email once more: a new job, so an ordinary duplicate. It says nothing about the first run.
            (await world.Mail.DeliverAsync(jobId: Guid.NewGuid())).Status.Should().Be(JobStatus.Completed);
            world.Mail.Restart();
        }

        (await world.Mail.DeliverAsync(createdAt: madeAt)).Status.Should().Be(JobStatus.Poisoned);
        world.Mail.Restart();
        (await world.Mail.DeliverAsync(createdAt: madeAt)).Status.Should().Be(JobStatus.Poisoned);

        world.Mail.Has(InboundRun.Finished).Should().BeFalse();
        (world.StepRuns - stepRuns).Should().Be(intake ? 1 : 0, "the door is asked once for an email whose run is not repeated");
    }

    [Fact]
    public async Task AResendThatTheMailboxDidNotAnswer_StillTellsThatTheNextOneIsTooLate()
    {
        var (world, madeAt) = await UnfinishedAndExpiredAsync(intake: true);
        world.Mail.MailboxNotFound = "MailboxNotEnabledForRESTAPI";
        (await world.Mail.DeliverAsync(JobContract.MaxDeliveryCount, createdAt: madeAt)).Status.Should().Be(JobStatus.Poisoned);
        world.Mail.MailboxNotFound = null;
        world.Mail.Restart();

        (await world.Mail.DeliverAsync(createdAt: madeAt)).Status.Should().Be(JobStatus.Poisoned);

        world.Mail.Notices(InboundMailWorld.Reader).Should().Contain(n => n.GetAttributeValue<string>("body").Contains("too late"));
    }

    /// <summary>An email filed without one of its files, dead-lettered; storage works again and its markers have expired.</summary>
    private static async Task<(DoorWorld World, DateTimeOffset MadeAt)> UnfinishedAndExpiredAsync(bool intake)
    {
        var world = new DoorWorld();
        world.SetMailbox(InboundMailWorld.MailboxId, intake);
        world.Mail.Fault = operation => operation.StartsWith("upload", StringComparison.Ordinal) && operation.EndsWith("brief.docx", StringComparison.Ordinal)
            ? new TimeoutException("storage unavailable")
            : null;
        var madeAt = world.Mail.Clock.Now;
        for (var delivery = 1; delivery <= JobContract.MaxDeliveryCount; delivery++)
            await world.Mail.DeliverAsync(delivery, createdAt: madeAt);
        world.Mail.Has(InboundRun.Started).Should().BeTrue();
        world.Mail.Fault = null;
        world.Mail.Restart(InboundRun.MarkerRetention + TimeSpan.FromDays(1));
        return (world, madeAt);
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

    /// <summary>Task 041: no job finishes the request a person started from the answered email, so the reply does not wait for it.</summary>
    [Fact]
    public async Task AReplyToAnEmailWhoseAcceptedRequestIsHalfMade_IsFiledOnly()
    {
        var world = new DoorWorld();
        SeedReceived(world, world.Intake.Bed.Time.GetUtcNow().UtcDateTime);
        var answered = world.Mail.All("sprk_communication").Single().Id;
        world.Intake.Bed.Dataverse.Seed(new Entity(IntakeRunStore.RequestEntity, IntakeRequestSubmitService.MailRequestIdFor(answered))
        {
            [IntakeRunStore.RequestChannel] = new OptionSetValue(IntakeChannels.Console),
            [IntakeRequestSubmitService.RequestCommunication] = new EntityReference("sprk_communication", answered),
        });

        var outcome = await world.DeliverNextAsync("reply-1", InboundMailWorld.Thread, reply: true, answers: "<earlier@firm.example>");

        outcome.Status.Should().Be(JobStatus.Completed);
        world.Requests.Should().ContainSingle();
        world.Runs.Should().BeEmpty();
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
    public async Task ARefusedEmailThatLeftAPartOnARequest_IsAlwaysTold_WithTheRequestAndTheEmailUncut()
    {
        var world = new DoorWorld();
        var (email, request) = (Guid.NewGuid(), Guid.NewGuid());
        await world.Mail.Processor.AlertIntakeRefusedAsync("a", email, "sender", 0, CancellationToken.None);

        await world.Mail.Processor.AlertIntakeRefusedAsync("a", email, "sender", 12, CancellationToken.None, request);

        var body = world.Mail.All("appnotification").Last().GetAttributeValue<string>("body");
        body.Should().Contain(request.ToString("D")).And.EndWith(email.ToString("D"), "a longer text is cut at its end");
    }

    [Theory(DisplayName = "A regarding type without a record: a person is told at once which record to repair, and nothing is tried again")]
    [InlineData("sprk_communication")]
    [InlineData("sprk_communicationthread")]
    [InlineData("sprk_event")]
    public async Task ARegardingTypeWithoutARecord(string on)
    {
        var world = new DoorWorld();
        var type = new EntityReference("sprk_recordtype_ref", Guid.NewGuid()) { Name = "Matter Type Name" };
        var row = Guid.NewGuid();
        world.Filed = email =>
        {
            email["sprk_regardingrecordname"] = "The Name Of A Record";
            if (on == "sprk_communication")
            {
                row = email.Id;
                email["sprk_regardingrecordtype"] = type;
                return;
            }

            world.Intake.Bed.Dataverse.Seed(new Entity(on, row)
            {
                [on == "sprk_event" ? "sprk_regardingrecordtype" : "sprk_regardingrecordtype_ref"] = type,
                ["sprk_name"] = "The Name Of A Record",
            });
            if (on == "sprk_event")
                email["sprk_associationprovenance"] = Trail(candidates: ("sprk_regardingevent", on, row));
            else
                email["sprk_communicationthread"] = new EntityReference(on, row);
        };

        await ShouldStartNothingAndTellAPersonAsync(world, world.Mail.DeliverAsync());

        var body = world.Mail.All("appnotification").Last().GetAttributeValue<string>("body");
        body.Should().Contain($"{on} {row:D} has a record type but no record").And.EndWith(world.Mail.Communication.Id.ToString("D"));
        body.Should().NotContain("Name").And.NotContain(type.Id.ToString("D"));
        string.Join("\n", world.Mail.Log).Should().Contain($"does not take it ({nameof(IntakeMailOutcome.RegardingWithoutRecord)}: {on} {row:D})");
    }

    [Fact(DisplayName = "The record to repair is told once per sender and day, apart from the sender's other emails, and always without a sender; the text is never cut")]
    public async Task TheRecordToRepair_IsToldOnceADay()
    {
        var world = new DoorWorld();
        (string, Guid) first = ("sprk_communicationthread", Guid.NewGuid()), second = ("sprk_servicerequest", Guid.NewGuid());
        Task Tell(string id, Guid email, string? sender, (string, Guid)? record, int missing = 0, Guid? left = null) =>
            world.Mail.Processor.AlertIntakeRefusedAsync(id, email, sender, missing, CancellationToken.None, left, record);
        int Told() => world.Mail.All("appnotification").Count;

        await Tell("a", Guid.NewGuid(), "sender", null);
        var each = Told();
        await Tell("b", Guid.NewGuid(), "sender", first);
        Told().Should().Be(2 * each, "this sender was announced today, this record was not");
        await Tell("c", Guid.NewGuid(), "sender", first);
        Told().Should().Be(2 * each, "the same sender and record");
        await Tell("d", Guid.NewGuid(), "another", first);
        Told().Should().Be(3 * each, "another sender's email is told too");
        await Tell("e", Guid.NewGuid(), "sender", second);
        Told().Should().Be(4 * each, "another record");
        await Tell("f", Guid.NewGuid(), null, first);
        await Tell("g", Guid.NewGuid(), null, first);
        Told().Should().Be(6 * each, "an email without a sender is always told");
        await Tell("h", Guid.NewGuid(), "another", null);
        Told().Should().Be(7 * each, "a told record does not announce its sender");

        var (email, left) = (Guid.NewGuid(), Guid.NewGuid());
        await Tell("i", email, "sender", first, missing: 12, left);
        Told().Should().Be(8 * each);
        world.Mail.All("appnotification").Last().GetAttributeValue<string>("body")
            .Should().Contain(left.ToString("D")).And.Contain(first.Item2.ToString("D"))
            .And.Contain("Further ones of this sender are told again only after a day.").And.EndWith(email.ToString("D"), "a longer text is cut at its end");
    }

    public enum Beside
    {
        ARestrictedMatter,
        AnUnreadName,
        ABrokenEvent,
    }

    [Theory(DisplayName = "A Restricted record beside a regarding type without a record: the email is refused as Restricted, whichever is asked first")]
    [InlineData("the thread is broken", Beside.ARestrictedMatter)]
    [InlineData("the thread is broken, the email answers a Restricted email")]
    [InlineData("nothing else is broken", Beside.ABrokenEvent, Beside.ARestrictedMatter)]
    [InlineData("nothing else is broken", Beside.ARestrictedMatter, Beside.ABrokenEvent)]
    [InlineData("the thread is broken", Beside.ABrokenEvent, Beside.ARestrictedMatter)]
    public async Task ARestrictedRecordBesideARecordToRepair(string shape, params Beside[] candidates)
    {
        var world = new DoorWorld();
        if (shape.EndsWith("a Restricted email", StringComparison.Ordinal))
        {
            SeedReceived(world, world.Intake.Bed.Time.GetUtcNow().UtcDateTime - TimeSpan.FromHours(1));
            var earlier = world.Mail.All("sprk_communication").Single();
            earlier["sprk_accesspermission"] = new OptionSetValue(100000002);
            world.Mail.Seed(earlier);
            world.Mail.InternetMessageId = "<reply-1@firm.example>";
            world.Mail.Headers.Add(("In-Reply-To", "<earlier@firm.example>"));
        }

        FileBeside(world, shape.StartsWith("the thread is broken", StringComparison.Ordinal), candidates);

        (await world.Mail.DeliverAsync()).Status.Should().Be(JobStatus.Completed);

        world.Requests.Should().BeEmpty();
        world.Intake.Uploads.Should().BeEmpty();
        string.Join("\n", world.Mail.Log).Should().Contain($"does not take it ({nameof(IntakeMailOutcome.ContainerRefused)})")
            .And.NotContain(nameof(IntakeMailOutcome.RegardingWithoutRecord));
        world.Mail.All("appnotification").Last().GetAttributeValue<string>("body").Should().NotContain("record type");
    }

    [Theory(DisplayName = "An unread name beside a regarding type without a record: the email is retried, whichever is asked first")]
    [InlineData(Beside.ABrokenEvent, Beside.AnUnreadName)]
    [InlineData(Beside.AnUnreadName, Beside.ABrokenEvent)]
    public async Task AnUnreadNameBesideARecordToRepair(params Beside[] candidates)
    {
        var world = new DoorWorld();
        FileBeside(world, isThreadBroken: false, candidates);

        (await world.Mail.DeliverAsync()).Status.Should().Be(JobStatus.Failed);

        world.Requests.Should().BeEmpty();
        world.Intake.Uploads.Should().BeEmpty();
    }

    [Fact(DisplayName = "An email that answers one whose regarding type has no record: a person is told which record to repair")]
    public async Task AnAnsweredEmailWithARegardingTypeWithoutARecord()
    {
        var world = new DoorWorld();
        SeedReceived(world, world.Intake.Bed.Time.GetUtcNow().UtcDateTime - TimeSpan.FromHours(1));
        var earlier = world.Mail.All("sprk_communication").Single();
        earlier["sprk_regardingrecordtype"] = new EntityReference("sprk_recordtype_ref", Guid.NewGuid());
        world.Mail.Seed(earlier);
        world.Mail.InternetMessageId = "<reply-1@firm.example>";
        world.Mail.Headers.Add(("In-Reply-To", "<earlier@firm.example>"));

        (await world.Mail.DeliverAsync()).Status.Should().Be(JobStatus.Completed);

        world.Requests.Should().BeEmpty();
        world.Mail.All("appnotification").Last().GetAttributeValue<string>("body")
            .Should().Contain($"sprk_communication {earlier.Id:D} has a record type but no record");
    }

    /// <summary>Files the email on a thread, broken or not, with these records as its candidates, in this order.</summary>
    private static void FileBeside(DoorWorld world, bool isThreadBroken, IReadOnlyList<Beside> candidates) => world.Filed = email =>
    {
        var rows = world.Intake.Bed.Dataverse;
        var type = new EntityReference("sprk_recordtype_ref", Guid.NewGuid());
        if (isThreadBroken)
        {
            var thread = new Entity("sprk_communicationthread", Guid.NewGuid()) { ["sprk_regardingrecordtype_ref"] = type };
            rows.Seed(thread);
            email["sprk_communicationthread"] = thread.ToEntityReference();
        }

        email["sprk_associationprovenance"] = Trail(candidates: [.. candidates.Select(candidate =>
        {
            var row = candidate switch
            {
                Beside.ARestrictedMatter => new Entity("sprk_matter", Guid.NewGuid()) { ["sprk_issecure"] = false, ["sprk_accesspermission"] = new OptionSetValue(100000002) },
                Beside.ABrokenEvent => new Entity("sprk_event", Guid.NewGuid()) { ["sprk_regardingrecordtype"] = type },
                _ => new Entity("sprk_event", Guid.NewGuid()) { ["sprk_regardingrecordid"] = Guid.NewGuid().ToString("D") },
            };
            rows.Seed(row);
            return (row.LogicalName == "sprk_matter" ? "sprk_regardingmatter" : "sprk_regardingevent", row.LogicalName, row.Id);
        })]);
    };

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
    private static void SeedSent(DoorWorld world, Guid request, string to = InboundMailWorld.Sender) => world.Mail.Seed(
        new Entity("sprk_communication", Guid.Parse("04000000-0000-4000-8000-0000000000d1"))
        {
            ["sprk_internetmessageid"] = SentId,
            ["sprk_direction"] = new OptionSetValue(100000001),
            ["sprk_to"] = $"first@firm.example; {to}",
            ["sprk_regardingservicerequest"] = new EntityReference(IntakeRunStore.RequestEntity, request),
        });

    /// <summary>A received email the door has not answered for.</summary>
    private static void SeedReceived(DoorWorld world, DateTime createdOn) => world.Mail.Seed(
        new Entity("sprk_communication", Guid.Parse("04000000-0000-4000-8000-0000000000d2"))
        {
            ["sprk_internetmessageid"] = "<earlier@firm.example>",
            ["sprk_direction"] = new OptionSetValue(100000000),
            ["createdon"] = createdOn,
            ["sprk_associationprovenance"] = Trail(),
        });

    /// <summary>The trail of a filing that considered these records and lost none.</summary>
    internal static string Trail(bool incomplete = false, params (string Field, string Table, Guid Id)[] candidates) =>
        System.Text.Json.JsonSerializer.Serialize(new AssociationProvenance
        {
            Direction = "Incoming",
            Incomplete = incomplete,
            Decision = new AssociationDecisionTrace
            {
                Status = "Pending",
                AutoFiled = false,
                KillSwitchEnabled = true,
                AutoFileThreshold = 0.9,
                TopDeterministicConfidence = 0,
                TopConfidence = 0,
                AiInvolved = false,
                Reason = "test",
            },
            RungsFired = [],
            Candidates = [.. candidates.Select(c => new CandidateTrace
            {
                Field = c.Field, TargetEntity = c.Table, TargetId = c.Id.ToString("D"), ReinforcedConfidence = 0.6, DeterministicConfidence = 0.6,
                Written = false, Conflict = false, Contributors = [],
            })],
            Signals = [],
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
    public async Task ANewEmailWhoseRunLostTheReviewSlotToAReply_IsHeld_NotSent()
    {
        var world = new DoorWorld();
        // The run is created; making it current fails, and with it the first delivery.
        world.Intake.Bed.Dataverse.BeforeConditionalUpdate = (table, _) =>
        {
            if (table == IntakeRunStore.RequestEntity && world.Runs.Count > 0)
                throw new TimeoutException("down");
        };
        (await world.Mail.DeliverAsync()).Status.Should().Be(JobStatus.Failed, "a run that is not current can never be approved, so it is not sent");
        world.Intake.Bed.Dataverse.BeforeConditionalUpdate = null;
        var first = world.Runs.Should().ContainSingle().Subject.Id;
        world.Intake.RunJobsSent.Should().Be(0);

        (await world.DeliverNextAsync("reply-1", InboundMailWorld.Thread, reply: true)).Status.Should().Be(JobStatus.Completed);
        var reply = world.Runs.Single(r => r.Id != first).Id;

        world.Mail.InternetMessageId = InboundMailWorld.InternetId;
        world.Mail.Headers.Clear();
        world.Mail.Restart();
        (await world.Mail.DeliverAsync(delivery: 2)).Status.Should().Be(JobStatus.Completed);

        world.Requests.Should().ContainSingle().Which.GetAttributeValue<EntityReference>(IntakeRunStore.RequestCurrentRun).Id.Should().Be(reply);
        world.Intake.RunJobsSent.Should().Be(1, "only the reply's review runs");
        world.Intake.Bed.Run(first).State.Held!.Code.Should().Be(IntakeRunCodes.ReplyWaitsForOpenReview, "a held run can be re-driven later");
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

    public enum AcceptedEmail
    {
        WithoutARun,
        Old,
        WithTooManyFiles,
        UnderASecureMatter,
        WithARunThatWasNotSent,
        WithItsCurrentRun,
    }

    /// <summary>Task 041: a person accepted the email's suggestion before the door took it. The request is that person's, whatever else holds.</summary>
    [Theory]
    [InlineData(AcceptedEmail.WithoutARun)]
    [InlineData(AcceptedEmail.Old)]
    [InlineData(AcceptedEmail.WithTooManyFiles)]
    [InlineData(AcceptedEmail.UnderASecureMatter)]
    [InlineData(AcceptedEmail.WithARunThatWasNotSent)]
    [InlineData(AcceptedEmail.WithItsCurrentRun)]
    public async Task MailThatAPersonSubmitted_IsFiledOnly(AcceptedEmail shape)
    {
        var world = new DoorWorld();
        SeedSecureMatter(world);
        if (shape == AcceptedEmail.Old)
            world.Mail.ReceivedAt = DaysAgo(world, 4);
        if (shape == AcceptedEmail.WithTooManyFiles)
            world.Mail.Attachments = [.. Enumerable.Range(1, IntakeMailboxStep.MaxFiles + 1).Select(i =>
                new InboundMailWorld.MailFile($"att-{i:D2}", $"file-{i:D2}.pdf", InboundMailWorld.Bytes((byte)i)))];
        world.Filed = email =>
        {
            if (shape is AcceptedEmail.UnderASecureMatter or AcceptedEmail.WithARunThatWasNotSent)
                email["sprk_regardingmatter"] = new EntityReference("sprk_matter", InboundMailWorld.SecureMatter);
            var request = new Entity(IntakeRunStore.RequestEntity, IntakeRequestSubmitService.MailRequestIdFor(email.Id))
            {
                [IntakeRunStore.RequestChannel] = new OptionSetValue(IntakeChannels.Console),
                [IntakeRequestSubmitService.RequestCommunication] = new EntityReference("sprk_communication", email.Id),
            };
            if (shape == AcceptedEmail.WithItsCurrentRun)
                request[IntakeRunStore.RequestCurrentRun] = new EntityReference(IntakeRunStore.RunEntity, Guid.NewGuid());
            world.Intake.Bed.Dataverse.Seed(request);
            if (shape == AcceptedEmail.WithARunThatWasNotSent)
                world.Intake.Bed.Store.CreateRunAsync(request.Id, IntakeMailboxStep.PassFor(email.Id).PassKey, [], email.Id.ToString("D"),
                    IntakeSubmitTestWorld.SystemUserId, CancellationToken.None).GetAwaiter().GetResult();
        };

        var outcome = await world.Mail.DeliverAsync();

        outcome.Status.Should().Be(JobStatus.Completed);
        world.Mail.Communication.Should().NotBeNull();
        NeedsAPerson(world).Should().BeFalse();
        world.Requests.Should().ContainSingle().Which.GetAttributeValue<OptionSetValue>(IntakeRunStore.RequestChannel).Value.Should().Be(IntakeChannels.Console);
        world.Intake.Uploads.Should().BeEmpty();
        world.Intake.RunJobsSent.Should().Be(0);
        world.Runs.Should().HaveCount(shape == AcceptedEmail.WithARunThatWasNotSent ? 1 : 0);
        foreach (var run in world.Runs)
            world.Intake.Bed.Run(run.Id).State.Held.Should().BeNull("the run is the person's, not the door's to hold");
        world.Intake.Bed.Logs.AllText().Contains("which has no current run", StringComparison.Ordinal).Should().Be(shape != AcceptedEmail.WithItsCurrentRun);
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
    [InlineData("Precedence", "bulk")]
    [InlineData("Precedence", "list")]
    [InlineData("List-Id", "<news.firm.example>")]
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

    private static Entity SeedMatter(DoorWorld world, Guid id, int? accessPermission = null)
    {
        var matter = new Entity("sprk_matter", id) { ["sprk_issecure"] = false };
        if (accessPermission is { } value)
            matter["sprk_accesspermission"] = new OptionSetValue(value);
        world.Intake.Bed.Dataverse.Seed(matter);
        return matter;
    }

    private static async Task ShouldStartNothingAndTellAPersonAsync(DoorWorld world, Task<JobOutcome> delivery)
    {
        (await delivery).Status.Should().Be(JobStatus.Completed, "a retry cannot change it");
        world.Mail.Communication.Should().NotBeNull();
        NeedsAPerson(world).Should().BeTrue();
        world.Requests.Should().BeEmpty();
        world.Runs.Should().BeEmpty();
        world.Intake.Uploads.Should().BeEmpty();
    }

    // ── The emails it answers are asked the same questions ────────────────────────────────────────────────────────────

    public enum Earlier
    {
        Ordinary,
        FiledUnderASecureMatter,
        MayBelongToASecureMatter,
        FiledUnderASecureProject,
        ItselfRestricted,
        WithAnIncompleteFiling,
        FiledBeforeTrailsSaidSo,
        OnlyNamedInReferences,
    }

    [Theory]
    [InlineData(Earlier.Ordinary, true)]
    [InlineData(Earlier.FiledUnderASecureMatter, false)]
    [InlineData(Earlier.MayBelongToASecureMatter, false)]
    [InlineData(Earlier.FiledUnderASecureProject, false)]
    [InlineData(Earlier.ItselfRestricted, false)]
    [InlineData(Earlier.WithAnIncompleteFiling, false)]
    [InlineData(Earlier.FiledBeforeTrailsSaidSo, false)]
    [InlineData(Earlier.OnlyNamedInReferences, false)]
    public async Task MailThatAnswersAStoredEmail_IsTaken_OnlyWhenThatEmailCouldBeTakenToo(Earlier earlier, bool taken)
    {
        var world = new DoorWorld();
        SeedSecureMatter(world);
        var project = Guid.Parse("04000000-0000-4000-8000-0000000000e1");
        world.Intake.Registry.Setup(r => r.ClassifyEntityAsync("sprk_project", It.IsAny<CancellationToken>())).ReturnsAsync(EntitySecurability.Securable);
        world.Intake.Bed.Dataverse.Seed(new Entity("sprk_project", project) { ["sprk_issecure"] = true, ["sprk_containerid"] = InboundMailWorld.SecureDrive });
        SeedReceived(world, world.Intake.Bed.Time.GetUtcNow().UtcDateTime - TimeSpan.FromHours(1));
        var email = world.Mail.All("sprk_communication").Single();
        switch (earlier)
        {
            case Earlier.FiledUnderASecureMatter or Earlier.OnlyNamedInReferences:
                email["sprk_regardingmatter"] = new EntityReference("sprk_matter", InboundMailWorld.SecureMatter);
                break;
            case Earlier.MayBelongToASecureMatter:
                email["sprk_associationprovenance"] = Trail(candidates: ("sprk_regardingmatter", "sprk_matter", InboundMailWorld.SecureMatter));
                break;
            case Earlier.FiledUnderASecureProject:
                email["sprk_regardingproject"] = new EntityReference("sprk_project", project);
                break;
            case Earlier.ItselfRestricted:
                email["sprk_accesspermission"] = new OptionSetValue(100000002);
                break;
            case Earlier.WithAnIncompleteFiling:
                email["sprk_associationprovenance"] = Trail(incomplete: true);
                break;
            case Earlier.FiledBeforeTrailsSaidSo:
                email["sprk_associationprovenance"] = Trail().Replace("\"Version\":3", "\"Version\":2", StringComparison.Ordinal);
                break;
        }

        world.Mail.Seed(email);
        world.Mail.InternetMessageId = "<reply-1@firm.example>";
        world.Mail.Headers.Add(earlier == Earlier.OnlyNamedInReferences
            ? ("References", "<earlier@firm.example> <unknown@firm.example>")
            : ("In-Reply-To", "<earlier@firm.example>"));

        (await world.Mail.DeliverAsync()).Status.Should().Be(JobStatus.Completed);

        NeedsAPerson(world).Should().Be(!taken);
        world.Requests.Should().HaveCount(taken ? 1 : 0);
        world.Intake.Uploads.Should().HaveCount(taken ? 3 : 0);
    }

    [Fact]
    public async Task MailThatAnswersAnEmailWhoseFilingIsNotWritten_IsRetried_AndThenHandedToAPerson()
    {
        var world = new DoorWorld();
        SeedReceived(world, world.Intake.Bed.Time.GetUtcNow().UtcDateTime - TimeSpan.FromHours(1));
        world.Mail.All("sprk_communication").Single().Attributes.Remove("sprk_associationprovenance");
        Task<JobOutcome> Deliver(int delivery) =>
            world.DeliverNextAsync("reply-1", InboundMailWorld.Thread, reply: true, delivery, answers: "<earlier@firm.example>");

        (await Deliver(1)).Status.Should().Be(JobStatus.Failed);
        world.Mail.Restart();
        (await Deliver(5)).Status.Should().Be(JobStatus.Poisoned);

        world.Requests.Should().BeEmpty();
        NeedsAPerson(world).Should().BeTrue();
    }

    [Fact]
    public async Task AReplyToAStatusEmail_IsNotTaken_WhenThatEmailIsAlsoUnderASecureMatter()
    {
        var world = new DoorWorld();
        await world.Mail.DeliverAsync();
        world.EndRun(world.Runs.Single().Id);
        SeedSecureMatter(world);
        SeedSent(world, world.Requests.Single().Id);
        world.Mail.All("sprk_communication").Single(e => e.GetAttributeValue<string>("sprk_internetmessageid") == SentId)["sprk_regardingmatter"] =
            new EntityReference("sprk_matter", InboundMailWorld.SecureMatter);

        (await world.DeliverNextAsync("reply-1", SecondThread, reply: true, answers: SentId)).Status.Should().Be(JobStatus.Completed);

        world.Runs.Should().ContainSingle();
        NeedsAPerson(world).Should().BeTrue();
    }

    // ── A run that was never sent, and a request that ends meanwhile ──────────────────────────────────────────────────

    /// <summary>The run is made; its place on the request cannot be written, so it is not sent.</summary>
    private static async Task StopBeforeTheRunIsSentAsync(DoorWorld world, Func<Task<JobOutcome>> deliver)
    {
        var runs = world.Runs.Count;
        world.Intake.Bed.Dataverse.BeforeConditionalUpdate = (table, _) =>
        {
            if (table == IntakeRunStore.RequestEntity && world.Runs.Count > runs)
                throw new TimeoutException("down");
        };
        (await deliver()).Status.Should().Be(JobStatus.Failed);
        world.Intake.Bed.Dataverse.BeforeConditionalUpdate = null;
        world.Runs.Should().HaveCount(runs + 1);
        world.Mail.Restart();
    }

    private static void End(DoorWorld world, Guid request)
    {
        var row = world.Intake.Bed.Dataverse.Get(IntakeRunStore.RequestEntity, request);
        row[IntakeRunStore.RequestIntakeStage] = new OptionSetValue(IntakeRequestStages.Closed);
        world.Intake.Bed.Dataverse.Seed(row);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ARunThatWasNeverSent_IsAskedEverythingAgain(bool requestEnded)
    {
        var world = new DoorWorld();
        SeedSecureMatter(world);
        await StopBeforeTheRunIsSentAsync(world, () => world.Mail.DeliverAsync());
        var request = world.Requests.Single().Id;
        if (requestEnded)
            End(world, request);
        else
            world.Filed = email => email["sprk_regardingmatter"] = new EntityReference("sprk_matter", InboundMailWorld.SecureMatter);

        (await world.Mail.DeliverAsync(delivery: 2)).Status.Should().Be(JobStatus.Completed);

        world.Intake.RunJobsSent.Should().Be(0);
        NeedsAPerson(world).Should().BeTrue();
        world.Mail.All("appnotification").Should().OnlyContain(n =>
            n.GetAttributeValue<string>("body").Contains(request.ToString("D"), StringComparison.Ordinal));
        var run = world.Intake.Bed.Run(world.Runs.Single().Id);
        run.Status.Should().Be((int)ProcessingJobStatus.Pending);
        run.State.Held!.Code.Should().Be(IntakeRunCodes.EmailNotTaken, "only a held run can be re-driven, which asks the door again");
    }

    [Fact]
    public async Task ARefusedRunWhoseHoldIsNotWritten_IsRetried()
    {
        var world = new DoorWorld();
        await StopBeforeTheRunIsSentAsync(world, () => world.Mail.DeliverAsync());
        End(world, world.Requests.Single().Id);
        world.Intake.Bed.Dataverse.RunWriteHook = (_, _) => new TimeoutException("down");

        (await world.Mail.DeliverAsync(delivery: 2)).Status.Should().Be(JobStatus.Failed);

        world.Intake.Bed.Dataverse.RunWriteHook = null;
        world.Mail.Restart();
        (await world.Mail.DeliverAsync(delivery: 3)).Status.Should().Be(JobStatus.Completed);
        world.Intake.Bed.Run(world.Runs.Single().Id).State.Held!.Code.Should().Be(IntakeRunCodes.EmailNotTaken);
        world.Intake.RunJobsSent.Should().Be(0);
    }

    [Fact]
    public async Task ARepliesRunThatWasNeverSent_IsAskedEverythingAgain()
    {
        var world = new DoorWorld();
        await world.Mail.DeliverAsync();
        world.EndRun(world.Runs.Single().Id);
        var request = world.Requests.Single().Id;
        Task<JobOutcome> Reply(int delivery) => world.DeliverNextAsync("reply-1", InboundMailWorld.Thread, reply: true, delivery);
        await StopBeforeTheRunIsSentAsync(world, () => Reply(1));
        End(world, request);

        (await Reply(2)).Status.Should().Be(JobStatus.Completed);

        world.Intake.RunJobsSent.Should().Be(1, "only the first email's run");
        NeedsAPerson(world).Should().BeTrue();
    }

    [Fact]
    public async Task ARequestThatEndsWhileAReplyIsCopied_StopsTheCopy_AndStaysEnded()
    {
        var world = new DoorWorld();
        await world.Mail.DeliverAsync();
        world.EndRun(world.Runs.Single().Id);
        var request = world.Requests.Single().Id;
        var uploaded = world.Intake.Uploads.Count;
        world.Intake.UploadFault = _ =>
        {
            End(world, request);
            return null;
        };

        (await world.DeliverNextAsync("reply-1", InboundMailWorld.Thread, reply: true)).Status.Should().Be(JobStatus.Failed);
        world.Mail.Restart();
        (await world.DeliverNextAsync("reply-1", InboundMailWorld.Thread, reply: true, delivery: 2)).Status.Should().Be(JobStatus.Completed);

        world.Intake.Uploads.Should().HaveCount(uploaded + 1);
        world.Runs.Should().ContainSingle();
        world.Requests.Single().GetAttributeValue<OptionSetValue>(IntakeRunStore.RequestIntakeStage).Value.Should().Be(IntakeRequestStages.Closed);
        world.Mail.All("appnotification").Should().Contain(n =>
            n.GetAttributeValue<string>("body").Contains(request.ToString("D"), StringComparison.Ordinal), "a part of the reply is on it");
    }

    [Fact]
    public async Task AReplyWhoseProcessDiedWhileItWasCopied_NamesItsRequest_WhenItIsRefusedLater()
    {
        var world = new DoorWorld();
        await world.Mail.DeliverAsync();
        world.EndRun(world.Runs.Single().Id);
        var request = world.Requests.Single().Id;
        var before = world.Intake.Uploads.Count;
        world.Intake.UploadFault = _ =>
        {
            if (world.Intake.Uploads.Count <= before)
                return null;
            world.Mail.Cache.WritesDown = _ => true; // a dead process writes nothing more
            return new OperationCanceledException("the process is gone");
        };
        (await world.DeliverNextAsync("reply-1", InboundMailWorld.Thread, reply: true)).Status.Should().Be(JobStatus.Failed);
        world.Intake.UploadFault = null;
        world.Mail.Cache.WritesDown = null;
        End(world, request);

        world.Mail.Restart();
        await world.DeliverNextAsync("reply-1", InboundMailWorld.Thread, reply: true, delivery: 2);

        world.Mail.All("appnotification").Should().Contain(n =>
            n.GetAttributeValue<string>("body").Contains(request.ToString("D"), StringComparison.Ordinal));
    }

    // ── A person is really told ───────────────────────────────────────────────────────────────────────────────────────

    [Fact]
    public async Task WithNoAdministratorToTell_TheDoorTakesNothing_AndTheMailIsRetried()
    {
        var world = new DoorWorld();
        world.Mail.Settings.OwnershipHoldAlertUserIds = [];

        (await world.Mail.DeliverAsync()).Status.Should().Be(JobStatus.Failed);

        world.Mail.Communication.Should().NotBeNull("the email is filed all the same");
        world.Requests.Should().BeEmpty();
    }

    [Fact]
    public async Task EveryRefusedEmailWithoutASender_IsTold()
    {
        var world = new DoorWorld { Filed = email => email["sprk_accesspermission"] = new OptionSetValue(100000002) };
        world.Mail.From = null;

        await world.DeliverNextAsync("a", InboundMailWorld.Thread, reply: false);
        var told = world.Mail.All("appnotification").Count;
        await world.DeliverNextAsync("b", InboundMailWorld.Thread, reply: false);

        told.Should().BePositive();
        world.Mail.All("appnotification").Should().HaveCount(2 * told);
    }

    [Fact]
    public async Task AnEmailWhoseFilingFailed_IsStillTakenWhenItIsResubmittedDaysLater()
    {
        var world = new DoorWorld();
        world.Mail.ReceivedAt = DaysAgo(world, 0);
        world.Mail.Fault = operation => operation == "create sprk_communication" ? new TimeoutException("down") : null;
        (await world.Mail.DeliverAsync(delivery: 5)).Status.Should().Be(JobStatus.Poisoned);
        world.StepRuns.Should().Be(0, "the case is a failure before the door");

        world.Mail.Fault = null;
        world.Intake.Bed.Time.Advance(TimeSpan.FromDays(5));
        world.Mail.Restart(TimeSpan.FromDays(5));
        (await world.Mail.DeliverAsync(jobId: Guid.NewGuid())).Status.Should().Be(JobStatus.Completed);

        world.Requests.Should().ContainSingle();
    }

    // ── The filing decides first (through the real association decision and its written trail) ─────────────────────────

    [Fact]
    public async Task MailThatMayBelongToAnOrdinaryMatter_GetsItsRequest()
    {
        var world = new DoorWorld();
        world.Mail.Match = new EntityReference("sprk_matter", InboundMailWorld.Matter);
        world.Mail.FurtherMatches.Add(new EntityReference("sprk_matter", InboundMailWorld.OtherMatter));
        SeedMatter(world, InboundMailWorld.Matter);
        SeedMatter(world, InboundMailWorld.OtherMatter);

        (await world.Mail.DeliverAsync()).Status.Should().Be(JobStatus.Completed);

        world.Requests.Should().ContainSingle();
        world.Runs.Should().ContainSingle();
    }

    [Fact]
    public async Task MailThatMayBelongToASecureMatter_WhichTheFilingLeftOpen_IsHandedToAPerson()
    {
        var world = new DoorWorld();
        world.Mail.Match = new EntityReference("sprk_matter", InboundMailWorld.Matter);
        world.Mail.FurtherMatches.Add(new EntityReference("sprk_matter", InboundMailWorld.SecureMatter));
        SeedMatter(world, InboundMailWorld.Matter);
        SeedSecureMatter(world);

        await ShouldStartNothingAndTellAPersonAsync(world, world.Mail.DeliverAsync());

        world.Mail.Communication.GetAttributeValue<EntityReference>("sprk_regardingmatter")?.Id
            .Should().NotBe(InboundMailWorld.SecureMatter, "the case is the candidate that was not written");
    }

    [Fact]
    public async Task MailWhoseCandidateCannotBeRead_IsRetried_AndThenHandedToAPerson()
    {
        var world = new DoorWorld();
        world.Mail.Match = new EntityReference("sprk_matter", InboundMailWorld.Matter); // the door's world does not know it

        (await world.Mail.DeliverAsync()).Status.Should().Be(JobStatus.Failed);
        world.Mail.Restart();
        (await world.Mail.DeliverAsync(delivery: 5)).Status.Should().Be(JobStatus.Poisoned);

        world.Requests.Should().BeEmpty();
        world.Intake.Uploads.Should().BeEmpty();
        world.Mail.All("appnotification").Should().NotBeEmpty();
    }

    [Fact]
    public async Task MailWhoseFilingLostOneOfItsSteps_IsHandedToAPerson()
    {
        var world = new DoorWorld();
        world.Mail.Fault = operation => operation == "associate" ? new TimeoutException("search is down") : null;

        await ShouldStartNothingAndTellAPersonAsync(world, world.Mail.DeliverAsync());
    }

    [Fact]
    public async Task MailWhoseFilingIsNotWritten_IsRetried_AndThenHandedToAPerson()
    {
        var world = new DoorWorld { Filed = email => email.Attributes.Remove("sprk_associationprovenance") };

        (await world.Mail.DeliverAsync()).Status.Should().Be(JobStatus.Failed);
        world.Mail.Restart();
        (await world.Mail.DeliverAsync(delivery: 5)).Status.Should().Be(JobStatus.Poisoned);

        world.Requests.Should().BeEmpty();
        NeedsAPerson(world).Should().BeTrue();
    }

    [Theory]
    [InlineData(100000002, false)]
    [InlineData(100000000, true)]
    [InlineData(null, true)]
    public async Task MailThatMayBelongToARestrictedMatter_IsHandedToAPerson(int? accessPermission, bool taken)
    {
        var world = new DoorWorld();
        world.Mail.Match = new EntityReference("sprk_matter", InboundMailWorld.Matter);
        SeedMatter(world, InboundMailWorld.Matter, accessPermission);

        if (!taken)
        {
            await ShouldStartNothingAndTellAPersonAsync(world, world.Mail.DeliverAsync());
            return;
        }

        (await world.Mail.DeliverAsync()).Status.Should().Be(JobStatus.Completed);
        world.Requests.Should().ContainSingle();
    }

    [Fact]
    public async Task MailThatIsItselfRestricted_IsHandedToAPerson()
    {
        var world = new DoorWorld { Filed = email => email["sprk_accesspermission"] = new OptionSetValue(100000002) };

        await ShouldStartNothingAndTellAPersonAsync(world, world.Mail.DeliverAsync());
    }

    [Fact]
    public async Task MailThatIsFiledToASecureMatterWhileItIsCopied_StopsThere_AndThePersonIsToldWhichRequest()
    {
        var world = new DoorWorld();
        SeedSecureMatter(world);
        void FileToTheSecureMatter(Entity email) => email["sprk_regardingmatter"] = new EntityReference("sprk_matter", InboundMailWorld.SecureMatter);
        world.Intake.UploadFault = _ =>
        {
            world.Filed = FileToTheSecureMatter;
            var email = world.Intake.Bed.Dataverse.Get("sprk_communication", world.Mail.Communication.Id);
            FileToTheSecureMatter(email);
            world.Intake.Bed.Dataverse.Seed(email);
            return null;
        };

        (await world.Mail.DeliverAsync()).Status.Should().Be(JobStatus.Failed);

        world.Intake.Uploads.Should().ContainSingle("the other files are not copied any more");
        world.Runs.Should().BeEmpty();
        var request = world.Requests.Should().ContainSingle().Subject;
        request.GetAttributeValue<string>("sprk_name").Should().Be(IntakeRequestSubmitService.NeutralMailRequestName);

        world.Mail.Restart();
        (await world.Mail.DeliverAsync(delivery: 2)).Status.Should().Be(JobStatus.Completed);

        world.Intake.Uploads.Should().ContainSingle();
        world.Runs.Should().BeEmpty();
        world.Mail.All("appnotification").Should().Contain(n =>
            n.GetAttributeValue<string>("body").Contains(request.Id.ToString("D"), StringComparison.Ordinal));
    }

    [Fact]
    public async Task ARequestCarriesItsFirstFilesName_OnlyWhenTheFilesAreStored()
    {
        var world = new DoorWorld();
        var during = new List<string>();
        world.Intake.UploadFault = _ =>
        {
            during.Add(world.Requests.Single().GetAttributeValue<string>("sprk_name"));
            return null;
        };

        await world.Mail.DeliverAsync();

        during.Should().HaveCount(3).And.OnlyContain(name => name == IntakeRequestSubmitService.NeutralMailRequestName);
        world.Requests.Single().GetAttributeValue<string>("sprk_name").Should().Contain("brief");
    }

    // ── The copies take over the email's Access Permission ──────────────────────────────────────────────────────

    private static void HaveLevel(DoorWorld world, int? level) =>
        world.Filed = email =>
        {
            if (level is { } value)
                email["sprk_accesspermission"] = new OptionSetValue(value);
        };

    private static void ShouldBeAt(Spaarke.Dataverse.CreateDocumentRequest copy, int? level)
    {
        copy.AccessPermission.Should().Be(level);
        copy.AccessInheritanceRecord.Should().Be(
            level is { } own ? Sprk.Bff.Api.Services.Access.AccessInheritance.OwnNarrowing(own).Serialize() : null, "the level goes with its record");
    }

    private static string NameOf(Entity request) => request.GetAttributeValue<string>("sprk_name");

    [Theory]
    [InlineData(null, null)]
    [InlineData(InheritedAccessPermission.Standard, null)]
    [InlineData(InheritedAccessPermission.Limited, InheritedAccessPermission.Limited)]
    public async Task EveryCopy_StartsWithTheEmailsLevel(int? emailLevel, int? copyLevel)
    {
        var world = new DoorWorld();
        HaveLevel(world, emailLevel);

        (await world.Mail.DeliverAsync()).Status.Should().Be(JobStatus.Completed);

        world.Intake.DocumentCreates.Should().HaveCount(3);
        foreach (var copy in world.Intake.DocumentCreates)
            ShouldBeAt(copy, copyLevel);
        world.Intake.RunJobsSent.Should().Be(1);
    }

    [Theory]
    [InlineData(Nda, "NDA Assessment request")]
    [InlineData(null, "Email request")]
    public async Task ARequestWithLimitedCopies_IsNamedByItsTypeAndDay_NotAfterAFile(int? type, string expected)
    {
        var world = new DoorWorld();
        world.SetMailbox(InboundMailWorld.MailboxId, intake: true, type);
        HaveLevel(world, InheritedAccessPermission.Limited);

        await world.Mail.DeliverAsync();

        var request = world.Requests.Should().ContainSingle().Subject;
        NameOf(request).Should().Be($"{expected} {request.GetAttributeValue<DateTime>("createdon"):yyyy-MM-dd}");
    }

    [Theory]
    [InlineData("a fault")]
    [InlineData("restricted")]
    [InlineData("no known level")]
    public async Task AnEmailWhoseLevelCannotBeToldWhenItIsCopied_CopiesNothing_AndIsRetried(string shape)
    {
        var world = new DoorWorld();
        var isDown = true;
        world.Intake.Bed.Dataverse.Mock.Setup(d => d.RetrieveAsync("sprk_communication", It.IsAny<Guid>(),
                It.Is<string[]>(columns => isDown && columns.SequenceEqual(new[] { InheritedAccessPermission.Column })), It.IsAny<CancellationToken>()))
            .Returns((string table, Guid id, string[] _, CancellationToken _) => shape == "a fault"
                ? Task.FromException<Entity>(new TimeoutException("down"))
                : Task.FromResult(new Entity(table, id)
                {
                    [InheritedAccessPermission.Column] = new OptionSetValue(shape == "restricted" ? InheritedAccessPermission.Restricted : 42),
                }));

        (await world.Mail.DeliverAsync()).Status.Should().Be(JobStatus.Failed);

        world.Intake.Uploads.Should().BeEmpty();
        world.Intake.DocumentCreates.Should().BeEmpty();
        world.Runs.Should().BeEmpty();

        isDown = false;
        world.Mail.Restart();
        (await world.Mail.DeliverAsync(delivery: 2)).Status.Should().Be(JobStatus.Completed);
        world.Intake.DocumentCreates.Should().HaveCount(3);
        world.Runs.Should().ContainSingle();
    }

    [Theory]
    [InlineData(null, InheritedAccessPermission.Limited)]
    [InlineData(InheritedAccessPermission.Limited, null)]
    public async Task ACopyOfAReply_StartsWithTheReplysLevel_NotWithTheAnsweredEmails(int? firstLevel, int? replyLevel)
    {
        var world = new DoorWorld();
        HaveLevel(world, firstLevel);
        await world.Mail.DeliverAsync();
        if (firstLevel is { } stored)
            world.Mail.Communication["sprk_accesspermission"] = new OptionSetValue(stored);
        world.EndRun(world.Runs.Single().Id);
        var name = NameOf(world.Requests.Single());
        world.Intake.DocumentCreates.Clear();
        HaveLevel(world, replyLevel);

        (await world.DeliverNextAsync("reply-1", InboundMailWorld.Thread, reply: true)).Status.Should().Be(JobStatus.Completed);

        world.Runs.Should().HaveCount(2);
        world.Intake.DocumentCreates.Should().NotBeEmpty();
        foreach (var copy in world.Intake.DocumentCreates)
            ShouldBeAt(copy, replyLevel);
        NameOf(world.Requests.Single()).Should().Be(name, "a reply never names the request");
    }

    [Fact]
    public async Task ARetryAfterTheEmailWasLoosened_StillNamesTheRequestNeutrally_WhenAnEarlierCopyIsLimited()
    {
        var world = new DoorWorld();
        HaveLevel(world, InheritedAccessPermission.Limited);
        var uploads = 0;
        world.Intake.UploadFault = _ => ++uploads == 2 ? new InvalidOperationException("storage is down") : null;
        (await world.Mail.DeliverAsync()).Status.Should().Be(JobStatus.Failed);

        HaveLevel(world, null);
        world.Mail.Restart();
        (await world.Mail.DeliverAsync(delivery: 2)).Status.Should().Be(JobStatus.Completed);

        world.Intake.DocumentCreates.Select(c => c.AccessPermission).Should().Equal(InheritedAccessPermission.Limited, null, null);
        NameOf(world.Requests.Single()).Should().StartWith("NDA Assessment request ");
    }

    // ── Attachments, replies and our own mail ─────────────────────────────────────────────────────────────────────────

    [Theory]
    [InlineData("itemAttachment")]
    [InlineData("referenceAttachment")]
    public async Task MailWithAnAttachmentThatIsNoFile_IsHandedToAPerson(string kind)
    {
        var world = new DoorWorld();
        world.Mail.Attachments = [.. world.Mail.Attachments, new("att-9", "forwarded", InboundMailWorld.Bytes(9)) { Kind = kind }];

        await ShouldStartNothingAndTellAPersonAsync(world, world.Mail.DeliverAsync());
    }

    [Fact]
    public async Task AReplyBySomebodyWhoWasNotPartOfTheEmail_AddsNothing_AndIsHandedToAPerson()
    {
        var world = new DoorWorld();
        await world.Mail.DeliverAsync();
        world.EndRun(world.Runs.Single().Id);
        var uploaded = world.Intake.Uploads.Count;
        SeedSent(world, world.Requests.Single().Id, to: "x" + InboundMailWorld.Sender);

        var outcome = await world.DeliverNextAsync("reply-1", SecondThread, reply: true, answers: SentId);

        outcome.Status.Should().Be(JobStatus.Completed);
        NeedsAPerson(world).Should().BeTrue();
        world.Requests.Should().ContainSingle();
        world.Runs.Should().ContainSingle();
        world.Intake.Uploads.Should().HaveCount(uploaded);
    }

    [Theory]
    [InlineData(IntakeRequestStages.Closed, 0)]
    [InlineData(IntakeRequestStages.Returned, 0)]
    [InlineData(IntakeRequestStages.InReview, 1)]
    public async Task AReplyOnARequestThatHasEnded_DoesNotReopenIt_AndIsHandedToAPerson(int stage, int state)
    {
        var world = new DoorWorld();
        await world.Mail.DeliverAsync();
        world.EndRun(world.Runs.Single().Id);
        var uploaded = world.Intake.Uploads.Count;
        var request = world.Requests.Single();
        request[IntakeRunStore.RequestIntakeStage] = new OptionSetValue(stage);
        request["statecode"] = new OptionSetValue(state);
        world.Intake.Bed.Dataverse.Seed(request);

        var outcome = await world.DeliverNextAsync("reply-1", InboundMailWorld.Thread, reply: true);

        outcome.Status.Should().Be(JobStatus.Completed);
        NeedsAPerson(world).Should().BeTrue();
        world.Runs.Should().ContainSingle();
        world.Intake.Uploads.Should().HaveCount(uploaded);
        world.Requests.Should().ContainSingle().Which.GetAttributeValue<OptionSetValue>(IntakeRunStore.RequestIntakeStage).Value.Should().Be(stage);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task OurOwnMail_IsFiled_AndStartsNothing(bool storedAsOutgoing)
    {
        var world = new DoorWorld();
        if (storedAsOutgoing)
            world.Filed = email => email["sprk_direction"] = new OptionSetValue(100000001);
        else
            world.Intake.Bed.Dataverse.Seed(new Entity("sprk_communicationaccount", Guid.NewGuid()) { ["sprk_emailaddress"] = InboundMailWorld.Sender });

        (await world.Mail.DeliverAsync()).Status.Should().Be(JobStatus.Completed);

        world.StepRuns.Should().Be(1);
        world.Requests.Should().BeEmpty();
        NeedsAPerson(world).Should().BeFalse();
    }

    // ── The switch ────────────────────────────────────────────────────────────────────────────────────────────────────

    [Theory]
    [InlineData(false, false)] // off, and the step cannot be built
    [InlineData(true, true)] // the switch itself cannot be read
    public async Task ADoorThatIsOffOrUnreadable_NeverHoldsUpTheFiling(bool on, bool switchFaults)
    {
        var world = new DoorWorld(on) { BuildFault = new InvalidOperationException("a part of the door is missing") };
        if (switchFaults)
            world.SwitchFault = new InvalidOperationException("bad configuration");

        (await world.Mail.DeliverAsync()).Status.Should().Be(JobStatus.Completed);

        world.Mail.AttachmentRows.Should().NotBeEmpty();
        world.StepRuns.Should().Be(0);
    }

    [Fact]
    public async Task ADoorThatIsOnButCannotBeBuilt_IsRetried()
    {
        var world = new DoorWorld { BuildFault = new InvalidOperationException("a part of the door is missing") };
        (await world.Mail.DeliverAsync()).Status.Should().Be(JobStatus.Failed);

        world.BuildFault = null;
        world.Mail.Restart();
        (await world.Mail.DeliverAsync(delivery: 2)).Status.Should().Be(JobStatus.Completed);

        world.Requests.Should().ContainSingle();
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
