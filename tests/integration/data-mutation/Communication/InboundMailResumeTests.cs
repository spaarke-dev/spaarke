// KEEP path classification (ADR-038 §2 + tests/CLAUDE.md):
//   - Category: `data-mutation`
//   - Path:     `tests/integration/data-mutation/Communication/**`
//   - Justification: #2625 — an inbound email whose processing stopped is finished by the next delivery: every file stored once,
//     nothing overwritten, nothing sent twice, and no missing file reported as success.

using FluentAssertions;
using Microsoft.Extensions.Logging;
using Microsoft.Xrm.Sdk;
using Sprk.Bff.Api.Infrastructure.ExternalAccess;
using Sprk.Bff.Api.Services.Communication;
using Sprk.Bff.Api.Services.Jobs;
using Sprk.Bff.Api.Tests.TestInfrastructure;
using Xunit;
using static Sprk.Bff.Api.Tests.Services.Communication.InboundMailWorld;
using Entity = Microsoft.Xrm.Sdk.Entity;

namespace Sprk.Bff.Api.Tests.Services.Communication;

/// <summary>#2625: finish what an earlier run over an inbound email started. Driven through the real job handler and processor.</summary>
public sealed class InboundMailResumeTests
{
    // ── A normal email ─────────────────────────────────────────────────────────────────────────────────────────────

    [Fact]
    public async Task ANormalEmail_IsFiledStoredAndAnnouncedOnce()
    {
        var world = new InboundMailWorld();

        (await world.DeliverAsync()).Status.Should().Be(JobStatus.Completed);

        var email = world.Communication;
        email.GetAttributeValue<EntityReference>("sprk_regardingmatter").Id.Should().Be(Matter);
        email.GetAttributeValue<EntityReference>("sprk_communicationthread").Id.Should().Be(InboundMailWorld.Thread);
        email.GetAttributeValue<bool>("sprk_isinternalonly").Should().BeFalse("its thread is open and it answers nothing");
        StoredFiles(world).Should().BeEquivalentTo(
            "report.pdf=1", "report (2).pdf=2", "brief.docx=3", $"Archived: {Subject}=eml");
        world.Files.Items.Should().OnlyContain(f => f.Drive == ArchiveDrive);
        world.AttachmentRows.Should().HaveCount(3, "one per stored attachment; the filtered image has none");
        world.AnalysisJobs.Should().BeEquivalentTo(world.Documents.Select(d => d.Id));
        world.IndexJobs.Select(j => j.DocumentId).Should().BeEquivalentTo(world.Documents.Select(d => d.Id.ToString()));
        world.Arrived.Should().ContainSingle();
        world.Notices(MatterOwner).Should().ContainSingle();
        world.Enrichments.Should().ContainSingle().Which.AttachmentText.Should().Contain("text of report.pdf");
        world.ReadMarks.Should().Be(1);
        world.Effects[^1].Should().EndWith(":finished", "the finished marker is the last write of a run");
        world.Locks.LockOf(InboundRun.KeyFor(GraphId)).Should().BeNull("the run released its lock");
        world.Cache.Keys.Should().NotContain(k => k.Contains("report") || k.Contains("brief"), "a stored name is hashed in the cache");
    }

    [Fact]
    public async Task AFinishedEmail_ListedAgain_IsSkipped()
    {
        var world = new InboundMailWorld();
        await world.DeliverAsync();
        var effects = world.Effects.Count;

        (await world.DeliverAsync(jobId: Guid.NewGuid())).Status.Should().Be(JobStatus.Completed);

        world.Effects.Should().HaveCount(effects);
    }

    // ── A stop after each step ─────────────────────────────────────────────────────────────────────────────────────

    /// <summary>
    /// The whole run is ended after each of its effects in turn (every row, file, marker, enqueue, notice), then the message is delivered
    /// again. Whatever the point, the email ends as an email that was never interrupted. This covers the stop between the <c>.eml</c>
    /// document and its enqueues, and the row that was created but never filed.
    /// </summary>
    [Theory]
    [InlineData(RunEnd.HostStops, true)]
    [InlineData(RunEnd.HostStops, false)]
    [InlineData(RunEnd.ProcessDies, true)]
    [InlineData(RunEnd.ProcessDies, false)]
    [InlineData(RunEnd.UnknownError, true)]
    [InlineData(RunEnd.UnknownError, false)]
    public async Task ARunEndedAfterAnyOfItsEffects_IsFinishedByTheNextDelivery(RunEnd end, bool filed)
    {
        InboundMailWorld New() => new() { Match = filed ? new EntityReference("sprk_matter", Matter) : null };
        var undisturbed = New();
        await undisturbed.DeliverAsync();
        undisturbed.Effects.Should().HaveCountGreaterThan(20, "the sweep covers a whole run");

        var broken = new List<string>();
        for (var effect = 0; effect < undisturbed.Effects.Count; effect++)
        {
            var world = New();
            world.EndAfter(effect, end);
            var first = await world.DeliverAsync();
            var after = world.Effects[effect];
            var finished = world.Has(InboundRun.Finished);
            world.Restart();
            var second = await world.DeliverAsync(2);

            var at = $"{effect} \"{after}\"";
            if (first.Status == JobStatus.Poisoned) broken.Add($"{at}: the first delivery was dead-lettered");
            if (end == RunEnd.HostStops && first.Status != (finished ? JobStatus.Completed : JobStatus.Failed))
                broken.Add($"{at}: a stopped run answered {first.Status}");
            if (second.Status != JobStatus.Completed) broken.Add($"{at}: the second delivery answered {second.Status} {second.ErrorMessage}");
            broken.AddRange(Differences(undisturbed, world, after, end).Select(d => $"{at}: {d}"));
        }

        broken.Should().BeEmpty();
    }

    /// <summary>What a resumed email differs in from one that was never interrupted.</summary>
    private static IEnumerable<string> Differences(InboundMailWorld expected, InboundMailWorld actual, string endedAfter, RunEnd end)
    {
        if (actual.All("sprk_communication").Count != 1)
        {
            yield return $"{actual.All("sprk_communication").Count} communications";
            yield break;
        }

        foreach (var column in new[] { "sprk_regardingmatter", "sprk_associationstatus", "sprk_communicationthread", "ownerid", "sprk_deliveredmailboxes" })
        {
            var (want, have) = (Plain(expected.Communication, column), Plain(actual.Communication, column));
            if (want != have) yield return $"{column} is {have}, not {want}";
        }

        var (files, wanted) = (StoredFiles(actual), StoredFiles(expected));
        if (!files.Order().SequenceEqual(wanted.Order())) yield return $"stored [{string.Join(", ", files)}]";
        if (actual.Files.Items.Count != expected.Files.Items.Count) yield return $"{actual.Files.Items.Count} items in the containers";
        if (!actual.AttachmentRows.Select(r => Plain(r, "sprk_document")).Order().SequenceEqual(
                expected.AttachmentRows.Select(r => Plain(r, "sprk_document")).Order()))
            yield return "the attachment rows name other documents";

        // A fault of the queue itself is not retried, as before; every other end leaves both jobs of every document sent.
        if (end != RunEnd.UnknownError || !endedAfter.StartsWith("enqueue", StringComparison.Ordinal))
        {
            var ids = actual.Documents.Select(d => d.Id).ToHashSet();
            if (!ids.SetEquals(actual.AnalysisJobs)) yield return "a document without its analysis job";
            if (!ids.SetEquals(actual.IndexJobs.Select(j => Guid.Parse(j.DocumentId!)))) yield return "a document without its index job";
        }

        if (actual.ReadMarks == 0) yield return "not marked read";
        if (!actual.Has(InboundRun.Finished)) yield return "no finished marker";

        // Once each. At most one is missed: when the run ended between the marker and the act it stands for.
        foreach (var (name, count, marker) in new[]
                 {
                     ("arrived", actual.Arrived.Count, ":arrived"),
                     ("notice", actual.Notices(MatterOwner).Count, ":notified"),
                     ("enrichment", actual.Enrichments.Count, "enrich"),
                 })
        {
            var want = name == "notice" ? expected.Notices(MatterOwner).Count : 1;
            var mayBeMissed = endedAfter.StartsWith("mark ", StringComparison.Ordinal) && endedAfter.Contains(marker, StringComparison.Ordinal);
            if (count > want || (count < want && !mayBeMissed)) yield return $"{name} ran {count} times";
        }
    }

    [Fact]
    public async Task AStopBetweenTheEmlDocumentAndItsEnqueues_TheNextRunSendsItsJobs()
    {
        var world = new InboundMailWorld { Attachments = [] };
        world.EndAfter("create sprk_document", RunEnd.ProcessDies);
        await world.DeliverAsync();
        world.Archives.Should().ContainSingle();
        world.AnalysisJobs.Should().BeEmpty();

        world.Restart();
        (await world.DeliverAsync(2)).Status.Should().Be(JobStatus.Completed);

        world.AnalysisJobs.Should().Equal(world.Archives.Single().Id);
        world.IndexJobs.Should().ContainSingle();
        world.Files.Items.Should().ContainSingle();
    }

    [Fact]
    public async Task AHostStop_IsRedelivered_NeverDeadLettered()
    {
        var world = new InboundMailWorld();
        world.EndAfter("create sprk_document", RunEnd.HostStops);

        // Even on the last delivery: a stop says nothing about the email.
        (await world.DeliverAsync(JobContract.MaxDeliveryCount)).Status.Should().Be(JobStatus.Failed);

        world.Notices(Reader).Should().BeEmpty();
        world.Has(InboundRun.Finished).Should().BeFalse();
    }

    [Fact]
    public async Task AnUnknownFailureAfterTheCreate_IsRetriedToTheLastDelivery_ThenDeadLetteredAndTold()
    {
        var world = new InboundMailWorld();
        world.EndAfter("create sprk_communication", RunEnd.ProcessDies);
        await world.DeliverAsync();
        world.Restart();
        world.Fault = operation => operation == "read sprk_communication" ? new InvalidCastException("unforeseen") : null;

        for (var delivery = 2; delivery < JobContract.MaxDeliveryCount; delivery++)
            (await world.DeliverAsync(delivery)).Status.Should().Be(JobStatus.Failed, "an unknown failure of a filed email is retried");
        world.Notices(Reader).Should().BeEmpty();
        (await world.DeliverAsync(JobContract.MaxDeliveryCount)).Status.Should().Be(JobStatus.Poisoned);
        world.Notices(Reader).Should().ContainSingle();

        // Resubmitted after the cause is gone, it is finished.
        world.Fault = null;
        (await world.DeliverAsync()).Status.Should().Be(JobStatus.Completed);
        StoredFiles(world).Should().HaveCount(4);
    }

    // ── One missing file ───────────────────────────────────────────────────────────────────────────────────────────

    [Fact]
    public async Task OneFileThatCannotBeStored_IsAFailure_TheOthersAreStoredOnce_AndTheMessageStaysUnread()
    {
        var world = WithoutBrief(new InboundMailWorld());

        var outcome = await world.DeliverAsync();

        outcome.Status.Should().Be(JobStatus.Failed);
        StoredFiles(world).Should().BeEquivalentTo("report.pdf=1", "report (2).pdf=2", $"Archived: {Subject}=eml");
        world.ReadMarks.Should().Be(0);
        world.Enrichments.Should().ContainSingle("a file that cannot be stored holds nothing else back");

        world.Fault = null;
        (await world.DeliverAsync(2)).Status.Should().Be(JobStatus.Completed);

        StoredFiles(world).Should().BeEquivalentTo("report.pdf=1", "report (2).pdf=2", "brief.docx=3", $"Archived: {Subject}=eml");
        world.Files.Items.Should().HaveCount(4, "no file was uploaded twice");
        world.ReadMarks.Should().Be(1);
        (world.Arrived.Count, world.Notices(MatterOwner).Count, world.Enrichments.Count).Should().Be((1, 1, 1));
    }

    [Fact]
    public async Task AFileThatCanNeverBeStored_IsDeadLettered_AndToldOnce_AlsoWhenTheEmailIsListedAgain()
    {
        var world = WithoutBrief(new InboundMailWorld());
        world.Access.AnswerAppOnly(Reader, "sprk_communications", Guid.Parse("26250000-0000-4000-8000-000000000001"), Spaarke.Dataverse.AccessRights.Read);

        for (var delivery = 1; delivery < JobContract.MaxDeliveryCount; delivery++)
        {
            (await world.DeliverAsync(delivery)).Status.Should().Be(JobStatus.Failed);
            world.Notices(Reader).Should().BeEmpty("tries are left");
        }

        var last = await world.DeliverAsync(JobContract.MaxDeliveryCount);

        last.Status.Should().Be(JobStatus.Poisoned);
        last.ErrorMessage.Should().Contain("up to 1 file(s)").And.Contain(world.Communication.Id.ToString("D"));
        world.Log.Should().ContainSingle(l => l.Level == LogLevel.Error && l.Text.Contains("dead-lettered")
            && l.Text.Contains(world.Communication.Id.ToString()));
        world.Notices(Reader).Should().ContainSingle();
        world.Notices(NonReader).Should().ContainSingle();
        world.Notices(Reader).Single().GetAttributeValue<string>("body").Should().Contain("up to 1 file(s)");
        world.Notices(Reader).Single().GetAttributeValue<string>("data").Should().Contain("actionUrl", "this person can read the email");
        world.Notices(NonReader).Single().GetAttributeValue<string>("data").Should()
            .NotContain("actionUrl").And.NotContain("regardingId", "nobody is linked to an email they cannot read");

        // Listed again: one more bounded series, no second alert.
        for (var delivery = 1; delivery <= JobContract.MaxDeliveryCount; delivery++)
            await world.DeliverAsync(delivery, Guid.Parse("26250000-0000-4000-8000-0000000000c9"));
        world.Notices(Reader).Should().ContainSingle();
        world.Files.Items.Should().HaveCount(3);
    }

    [Fact]
    public async Task NoAlertDeadLetterOrLogText_HoldsAFileNameASubjectASenderOrARecordName()
    {
        var world = new InboundMailWorld();
        world.Fault = operation => operation.StartsWith("upload", StringComparison.Ordinal) || operation.StartsWith("find 26", StringComparison.Ordinal)
            ? new InvalidOperationException($"{operation}: {Subject} of {Sender} in {MatterName}")
            : null;

        var texts = new List<string>();
        for (var delivery = 1; delivery <= JobContract.MaxDeliveryCount; delivery++)
            texts.Add((await world.DeliverAsync(delivery)).ErrorMessage!);
        texts.AddRange(world.Notices(Reader).Concat(world.Notices(NonReader)).SelectMany(n =>
            new[] { "title", "body", "data" }.Select(column => n.GetAttributeValue<string>(column) ?? "")));
        // The one line that prints the message's subject and sender when it is fetched is older than #2625 and stays as it is.
        texts.AddRange(world.Log.Where(l => !l.Text.StartsWith("Fetched message from Graph", StringComparison.Ordinal))
            .Select(l => $"{l.Text} {l.Exception}"));

        texts.Should().HaveCountGreaterThan(20);
        foreach (var name in new[] { "report", "brief", "logo", "Kestrel", "Harrier", Sender })
            texts.Should().NotContain(t => t.Contains(name, StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public async Task WithNoAdministratorConfigured_TheErrorIsTheAlert()
    {
        var world = WithoutBrief(new InboundMailWorld());
        world.Settings.OwnershipHoldAlertUserIds = [];

        (await world.DeliverAsync(JobContract.MaxDeliveryCount)).Status.Should().Be(JobStatus.Poisoned);

        world.Log.Should().Contain(l => l.Level == LogLevel.Error && l.Text.Contains("dead-lettered"));
        world.All("appnotification").Should().OnlyContain(n => n.GetAttributeValue<EntityReference>("ownerid").Id == MatterOwner);
    }

    // ── What the storage step must not do again ────────────────────────────────────────────────────────────────────

    /// <summary>An unfinished email whose first file's marker is lost: what a person did to that file or to the email stands.</summary>
    [Theory]
    [InlineData("the file markers")]
    [InlineData("every file and upload marker")]
    public async Task AStoredFileWhoseMarkerIsLost_IsNotStoredAgain_WhateverWasDoneToIt(string lost)
    {
        foreach (var change in new[] { "refiled, not moved yet", "moved under another name", "document renamed", "file edited" })
        {
            var world = WithoutBrief(new InboundMailWorld());
            await world.DeliverAsync();
            var document = world.Document("report.pdf");
            var file = world.Files.Item(ArchiveDrive, document.GetAttributeValue<string>("sprk_graphitemid"))!;
            switch (change)
            {
                case "refiled, not moved yet":
                    world.Refile(SecureMatter, SecureTeam);
                    break;
                case "moved under another name":
                    world.Refile(SecureMatter, SecureTeam);
                    world.Files.Items.Remove(file);
                    var moved = world.Put(SecureDrive, "Report as filed.pdf", file.Bytes);
                    world.Change(document, ("sprk_graphdriveid", SecureDrive), ("sprk_graphitemid", moved.Id));
                    break;
                case "document renamed":
                    world.Change(document, ("sprk_documentname", "Opening report"));
                    break;
                default:
                    file.Bytes = Bytes(99);
                    break;
            }

            var (documents, items) = (world.Documents.Count, world.Files.Items.Count);
            world.Cache.Lose(lost == "the file markers" ? ["file:"] : ["file:", "container:"]);
            world.Fault = null;
            (await world.DeliverAsync(2)).Status.Should().Be(JobStatus.Completed, change);

            world.Documents.Should().HaveCount(documents + 1, $"{change}: only the missing file gets a document");
            world.Files.Items.Should().HaveCount(items + 1, $"{change}: only the missing file is uploaded");
            world.AttachmentRows.Should().HaveCount(3, change);
            if (change == "file edited")
                file.Bytes.Should().Equal(Bytes(99), "nothing in a container is overwritten");
        }
    }

    [Theory]
    [InlineData("refiled")]
    [InlineData("renamed")]
    public async Task WithEveryMarkerLost_AnEmailThatWasRefiledOrRenamed_GetsNoSecondCopy(string change)
    {
        var world = WithoutBrief(new InboundMailWorld());
        await world.DeliverAsync();
        if (change == "refiled") world.Refile(SecureMatter, SecureTeam);
        else world.Change(world.Document("report.pdf"), ("sprk_documentname", "Opening report"));
        var effects = world.Effects.Count;
        world.Cache.Lose("comm-inbound:");
        world.Fault = null;

        (await world.DeliverAsync(2)).Status.Should().Be(JobStatus.Completed);

        world.Effects.Should().HaveCount(effects, "nothing says that a run is unfinished, so nothing is written");
        world.Files.Items.Should().HaveCount(3);
    }

    [Fact]
    public async Task AFileUploadedWithoutItsRow_GetsTheRowOnly()
    {
        var world = new InboundMailWorld();
        world.EndAfter("upload", RunEnd.ProcessDies);
        await world.DeliverAsync();
        var item = world.Files.Items.Should().ContainSingle().Subject;
        world.Documents.Should().BeEmpty();

        world.Restart();
        (await world.DeliverAsync(2)).Status.Should().Be(JobStatus.Completed);

        world.Document("report.pdf").GetAttributeValue<string>("sprk_graphitemid").Should().Be(item.Id);
        world.Files.Items.Should().HaveCount(4);
    }

    [Fact]
    public async Task ARowUnderTheFixedIdThatBelongsToAnotherEmail_IsNotTakenAsStored()
    {
        var world = new InboundMailWorld();
        world.EndAfter("create sprk_communication", RunEnd.ProcessDies);
        await world.DeliverAsync();
        var id = InboundRun.RowIdFor(world.Communication.Id, "attachment", "brief.docx");
        var other = world.Seed(new Entity("sprk_document", id)
        {
            ["sprk_relatedcommunication"] = new EntityReference("sprk_communication", Guid.NewGuid()),
            ["sprk_graphitemid"] = "item-of-the-other",
        });

        world.Restart();
        (await world.DeliverAsync(2)).Status.Should().Be(JobStatus.Failed, "the file is not stored");

        world.Files.Items.Should().NotContain(i => i.Name.EndsWith("brief.docx"));
        world.AttachmentRows.Should().NotContain(r => r.GetAttributeValue<EntityReference>("sprk_document").Id == id);
        other.GetAttributeValue<string>("sprk_graphitemid").Should().Be("item-of-the-other");
    }

    [Fact]
    public async Task ADocumentTheOnDemandArchiveMade_ThenRefiled_IsTheFilesOnlyDocument()
    {
        var world = new InboundMailWorld();
        world.EndAfter("create sprk_communication", RunEnd.ProcessDies);
        await world.DeliverAsync();
        var email = world.Communication;
        // The on-demand archive's document: an id of its own, named by the file's attachment row.
        var made = world.Seed(new Entity("sprk_document", Guid.NewGuid()) { ["sprk_graphitemid"] = "item-od", ["sprk_graphdriveid"] = ArchiveDrive });
        world.Seed(new Entity("sprk_communicationattachment", InboundRun.RowIdFor(email.Id, "attachment-row", "brief.docx"))
        {
            ["sprk_communication"] = email.ToEntityReference(),
            ["sprk_document"] = made.ToEntityReference(),
        });
        world.Refile(SecureMatter, SecureTeam);

        world.Restart();
        (await world.DeliverAsync(2)).Status.Should().Be(JobStatus.Completed);

        world.Files.Items.Should().NotContain(i => i.Name.EndsWith("brief.docx"));
        world.AttachmentRows.Should().HaveCount(3);
    }

    [Fact]
    public async Task AKeptFileThatSharesItsNameWithAFilteredOne_KeepsItsName_OnEveryRun()
    {
        var world = new InboundMailWorld
        {
            Attachments = [new("a", "logo.png", Bytes(1, 900)), new("b", "logo.png", Bytes(2)), new("c", "brief.docx", Bytes(3))],
        };
        WithoutBrief(world);
        await world.DeliverAsync();
        world.Files.Items.Should().ContainSingle(i => i.Name == $"{world.Communication.Id:N}_logo.png", "a filtered file takes no name");

        world.Cache.Lose("file:");
        world.Fault = null;
        (await world.DeliverAsync(2)).Status.Should().Be(JobStatus.Completed);

        world.Files.Items.Should().HaveCount(3, "the kept image, the brief and the .eml");
        world.AttachmentRows.Should().HaveCount(2);
    }

    // ── The email changed between the runs ─────────────────────────────────────────────────────────────────────────

    [Fact]
    public async Task RefiledToARestrictedRecordBetweenTheRuns_TheMissingFileGoesWhereTheEmailIsNow()
    {
        var world = WithoutBrief(new InboundMailWorld());
        await world.DeliverAsync();
        var before = world.Files.Items.Count;
        world.Refile(SecureMatter, SecureTeam);

        world.Fault = null;
        (await world.DeliverAsync(2)).Status.Should().Be(JobStatus.Completed);

        var brief = world.Document("brief.docx");
        brief.GetAttributeValue<string>("sprk_graphdriveid").Should().Be(SecureDrive);
        brief.GetAttributeValue<EntityReference>("ownerid").Id.Should().Be(SecureTeam);
        world.AttachmentRows.Single(r => r.GetAttributeValue<EntityReference>("sprk_document").Id == brief.Id)
            .GetAttributeValue<EntityReference>("ownerid").Id.Should().Be(SecureTeam);
        world.Files.Items.Count(i => i.Drive == ArchiveDrive).Should().Be(before, "nothing new reaches the shared container");
        world.Communication.GetAttributeValue<EntityReference>("sprk_regardingmatter").Id.Should().Be(SecureMatter, "a filing is not decided again");
        world.MatchedText.Should().ContainSingle("the association ran in the first run only");
    }

    [Fact]
    public async Task AFileBegunInAnotherContainerBeforeARefile_IsLoggedWithIds()
    {
        var world = new InboundMailWorld();
        world.EndAfter("upload", RunEnd.ProcessDies);
        await world.DeliverAsync();
        world.Refile(SecureMatter, SecureTeam);

        world.Restart();
        (await world.DeliverAsync(2)).Status.Should().Be(JobStatus.Completed);

        world.Log.Should().Contain(l => l.Level == LogLevel.Warning && l.Text.Contains("was begun in another container")
            && l.Text.Contains(world.Communication.Id.ToString()) && l.Text.Contains(world.Document("report.pdf").Id.ToString()));
        world.Document("report.pdf").GetAttributeValue<string>("sprk_graphdriveid").Should().Be(SecureDrive);
    }

    [Fact]
    public async Task InternalOnly_IsNeverLoweredOnAResume()
    {
        var world = WithoutBrief(new InboundMailWorld());
        await world.DeliverAsync();
        world.Communication.GetAttributeValue<bool>("sprk_isinternalonly").Should().BeFalse();
        world.Change(world.Communication, ("sprk_isinternalonly", true)); // a person

        world.Fault = null;
        (await world.DeliverAsync(2)).Status.Should().Be(JobStatus.Completed);

        world.Communication.GetAttributeValue<bool>("sprk_isinternalonly").Should().BeTrue();
        world.ThreadRequests.Should().ContainSingle("the email has its thread");
        world.Log.Should().Contain(l => l.Text.StartsWith("Internal-only is left as it is"));
    }

    [Fact]
    public async Task InternalOnly_IsNotLowered_WhenTheResumeCreatesTheThread()
    {
        var world = new InboundMailWorld();
        world.EndAfter("create sprk_communication", RunEnd.ProcessDies);
        await world.DeliverAsync();
        world.Change(world.Communication, ("sprk_isinternalonly", true)); // a person

        world.Restart();
        (await world.DeliverAsync(2)).Status.Should().Be(JobStatus.Completed);

        world.ThreadRequests.Should().ContainSingle("the resume gave the email its thread");
        world.Communication.GetAttributeValue<bool>("sprk_isinternalonly").Should().BeTrue();
    }

    [Fact]
    public async Task AThreadCreatedOnAResume_IsPrivate_WhenTheEmailIsUnderAServiceRequest()
    {
        var world = new InboundMailWorld { Match = null };
        world.EndAfter("create sprk_communication", RunEnd.ProcessDies);
        await world.DeliverAsync();
        world.Change(world.Communication, ("sprk_regardingservicerequest", new EntityReference("sprk_servicerequest", Guid.NewGuid())));

        world.Restart();
        await world.DeliverAsync(2);

        world.ThreadRequests.Should().ContainSingle().Which.CreatePrivate.Should().BeTrue();
        world.Communication.GetAttributeValue<bool>("sprk_isinternalonly").Should().BeTrue();
    }

    // ── A row that was never judged ────────────────────────────────────────────────────────────────────────────────

    [Fact]
    public async Task ARowNeverJudged_IsFiledOnTheResume_UnlessSomebodyChangedItMeanwhile()
    {
        foreach (var changedMeanwhile in new[] { false, true })
        {
            var world = new InboundMailWorld { Match = null };
            world.EndAfter("create sprk_communication", RunEnd.ProcessDies);
            await world.DeliverAsync();
            world.Restart();
            world.Match = new EntityReference("sprk_matter", Matter);
            if (changedMeanwhile)
            {
                world.During = operation =>
                {
                    if (operation == "associate") world.Refile(SecureMatter, SecureTeam); // a person, between the read and the write
                    return Task.CompletedTask;
                };
            }

            (await world.DeliverAsync(2)).Status.Should().Be(JobStatus.Completed);

            world.Communication.GetAttributeValue<EntityReference>("sprk_regardingmatter").Id
                .Should().Be(changedMeanwhile ? SecureMatter : Matter, "a changed row was decided by somebody else");
            world.MatchedText.Should().HaveCount(2, "no second try");
            if (changedMeanwhile)
                world.Files.Items.Should().OnlyContain(i => i.Drive == SecureDrive);
        }
    }

    /// <summary>The same through the write the host composes: the email-document mirror around it, and the owner step a move of the
    /// regarding pair is routed through. A changed row keeps the other writer's filing and owner.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ARowNeverJudged_IsFiledOnTheResume_ThroughTheMirrorAndTheOwnerStep(bool changedMeanwhile)
    {
        var world = new InboundMailWorld(mirrored: true) { Match = null };
        world.EndAfter("create sprk_communication", RunEnd.ProcessDies);
        await world.DeliverAsync();
        world.Restart();
        world.Match = new EntityReference("sprk_matter", Matter);
        var teamOfTheOther = Guid.NewGuid();
        world.During = operation =>
        {
            if (changedMeanwhile && operation == "associate") world.Refile(OtherMatter, teamOfTheOther);
            return Task.CompletedTask;
        };
        var before = world.Effects.Count;

        (await world.DeliverAsync(2)).Status.Should().Be(JobStatus.Completed);

        var filingWrites = world.Effects.Skip(before).Where(e => e.StartsWith("update sprk_communication ", StringComparison.Ordinal)
            && (e.Contains("sprk_regarding") || e.Contains("ownerid") || e.Contains("sprk_associationstatus"))).ToList();
        if (changedMeanwhile) filingWrites.Should().BeEmpty("the row was decided by somebody else");
        else filingWrites.Should().NotBeEmpty();
        world.Communication.GetAttributeValue<EntityReference>("sprk_regardingmatter").Id.Should().Be(changedMeanwhile ? OtherMatter : Matter);
        world.Communication.GetAttributeValue<EntityReference>("ownerid").Id.Should().Be(changedMeanwhile ? teamOfTheOther : UnitTeam);
        world.Communication.Contains("sprk_associationstatus").Should().Be(!changedMeanwhile);
        world.Log.Should().NotContain(l => l.Level >= LogLevel.Error && l.Text.StartsWith("Association of resumed", StringComparison.Ordinal));
    }

    [Fact]
    public async Task WithoutTheAnswerWhetherThisServerSentIt_NothingIsStored_AndItIsToldOnce()
    {
        var world = new InboundMailWorld { Match = null };
        world.EndAfter("create sprk_communication", RunEnd.ProcessDies);
        await world.DeliverAsync();
        world.Restart();
        world.Cache.Lose("serversend");

        (await world.DeliverAsync(2)).Status.Should().Be(JobStatus.Completed, "no retry brings the answer back");

        world.Files.Items.Should().BeEmpty();
        world.Documents.Should().BeEmpty();
        world.MatchedText[^1].Should().BeNull("the attachment text stays out of the match");
        world.Communication.Contains("sprk_associationstatus").Should().BeTrue("the email itself is judged");
        world.Log.Should().Contain(l => l.Level == LogLevel.Error && l.Text.Contains("whether this server sent it"));
        world.Notices(Reader).Should().ContainSingle();
        world.Has(InboundRun.Finished).Should().BeTrue();
    }

    // ── The record a file is found under in the index: decided from the document's own row when the job runs ────────

    [Fact]
    public async Task AnEmailRefiledWhileItsFilesAreStored_HasEachFileIndexedUnderItsOwnDocumentsRecord()
    {
        var world = new InboundMailWorld();
        world.During = operation =>
        {
            if (operation == "enqueue index" && world.IndexJobs.Count == 0) world.Refile(OtherMatter, UnitTeam);
            return Task.CompletedTask;
        };

        (await world.DeliverAsync()).Status.Should().Be(JobStatus.Completed);

        world.IndexJobs.Should().HaveCount(4);
        foreach (var job in world.IndexJobs.Skip(1))
            (await world.IndexParentAsync(job)).Should().Be(OtherMatter.ToString());
    }

    [Fact]
    public async Task ADocumentAPersonRefiledOnItsOwn_KeepsItsRecordInTheIndex_WhenTheResumeQueuesItAgain()
    {
        var world = WithoutBrief(new InboundMailWorld());
        await world.DeliverAsync();
        var document = world.Document("report.pdf");
        foreach (var link in document.Attributes.Where(a => a.Value is EntityReference { LogicalName: "sprk_matter" }).Select(a => a.Key).ToList())
            world.Change(document, (link, null));
        world.Change(document, ("sprk_matter", new EntityReference("sprk_matter", OtherMatter)));
        world.Cache.Lose("file:");
        world.IndexJobs.Clear();

        world.Fault = null;
        (await world.DeliverAsync(2)).Status.Should().Be(JobStatus.Completed);

        var again = world.IndexJobs.Single(j => j.DocumentId == document.Id.ToString());
        (await world.IndexParentAsync(again)).Should().Be(OtherMatter.ToString());
    }

    [Fact]
    public async Task ADocumentOfAnEmailThatIsNotResolved_IsIndexedUnderTheEmailsRecord()
    {
        var world = new InboundMailWorld { Match = null };
        world.EndAfter("create sprk_communication", RunEnd.ProcessDies);
        await world.DeliverAsync();
        world.Change(world.Communication,
            ("sprk_regardingmatter", new EntityReference("sprk_matter", Matter)),
            ("sprk_associationstatus", new OptionSetValue(Sprk.Bff.Api.Services.Communication.Engine.AssociationStatusCodes.PendingReview)));

        world.Restart();
        (await world.DeliverAsync(2)).Status.Should().Be(JobStatus.Completed);

        world.Documents.Should().HaveCount(4).And.OnlyContain(
            d => !d.Attributes.Values.OfType<EntityReference>().Any(r => r.LogicalName == "sprk_matter"), "such an email files no document");
        world.IndexJobs.Should().HaveCount(4);
        foreach (var job in world.IndexJobs)
            (await world.IndexParentAsync(job)).Should().Be(Matter.ToString());
    }

    // ── Containers ─────────────────────────────────────────────────────────────────────────────────────────────────

    [Fact]
    public async Task AContainerThatCannotBeRead_IsAFailure_AndTheNextRunStoresTheFiles()
    {
        var world = new InboundMailWorld();
        world.Pointers.RetrieveFault = (_, _) => new TimeoutException("Dataverse unavailable");

        (await world.DeliverAsync()).Status.Should().Be(JobStatus.Failed);
        world.Files.Items.Should().BeEmpty();

        world.Pointers.RetrieveFault = null;
        (await world.DeliverAsync(2)).Status.Should().Be(JobStatus.Completed);
        StoredFiles(world).Should().HaveCount(4);
    }

    [Theory]
    [InlineData("brief.docx")]
    [InlineData(".eml")]
    public async Task AnEmailRefiledDuringAnUpload_GetsNoDocumentOverTheEarlierContainer_AndTheNextRunStoresTheFile(string file)
    {
        var world = new InboundMailWorld();
        world.During = operation =>
        {
            if (operation.StartsWith("upload", StringComparison.Ordinal) && operation.EndsWith(file, StringComparison.Ordinal)
                && world.Communication.GetAttributeValue<EntityReference>("sprk_regardingmatter")?.Id != SecureMatter)
                world.Refile(SecureMatter, SecureTeam);
            return Task.CompletedTask;
        };

        (await world.DeliverAsync()).Status.Should().Be(JobStatus.Failed);
        var left = world.Files.Items.Single(i => i.Drive == ArchiveDrive && i.Name.EndsWith(file, StringComparison.Ordinal));
        world.Documents.Should().NotContain(d => d.GetAttributeValue<string>("sprk_graphitemid") == left.Id);

        (await world.DeliverAsync(2)).Status.Should().Be(JobStatus.Completed);
        world.Documents.Should().HaveCount(4);
        var stored = world.Files.Items.Single(i => i.Drive == SecureDrive && i.Name.EndsWith(file, StringComparison.Ordinal));
        world.Documents.Should().ContainSingle(d => d.GetAttributeValue<string>("sprk_graphitemid") == stored.Id);
        world.Log.Should().Contain(l => l.Level == LogLevel.Warning && l.Text.Contains("was begun in another container"));
    }

    [Theory]
    [InlineData(1, LogLevel.Information)]
    [InlineData(2, LogLevel.Warning)]
    public async Task ARowWithoutMarkers_IsLeftAlone_AndARetryThatFindsOneWarns(int delivery, LogLevel level)
    {
        var world = new InboundMailWorld();
        world.Seed(new Entity("sprk_communication", Guid.NewGuid()) { ["sprk_graphmessageid"] = GraphId });

        (await world.DeliverAsync(delivery)).Status.Should().Be(JobStatus.Completed);

        world.Files.Items.Should().BeEmpty();
        world.Log.Should().Contain(l => l.Level == level && l.Text.Contains("no run of it is known to be unfinished"));
    }

    [Fact]
    public async Task APermanentRefusal_FinishesTheEmail_AndIsCounted()
    {
        var world = new InboundMailWorld { Match = new EntityReference("sprk_matter", SecureMatterWithoutContainer) };

        (await world.DeliverAsync()).Status.Should().Be(JobStatus.Completed);

        world.Files.Items.Should().BeEmpty();
        world.Has(InboundRun.Finished).Should().BeTrue();
        world.Notices(Reader).Should().BeEmpty();
        world.Log.Should().Contain(l => l.Text.Contains("Files refused by their container: 4"));
    }

    [Theory]
    [InlineData("not owned")]
    [InlineData("forbidden")]
    public async Task APathThatCannotBeRead_IsNeverReadAsEmpty(string kind)
    {
        var world = new InboundMailWorld();
        world.Fault = operation => !operation.StartsWith("find ", StringComparison.Ordinal) || operation.StartsWith("find sprk_", StringComparison.Ordinal)
            ? null
            : kind == "not owned"
                ? new Sprk.Bff.Api.Infrastructure.Exceptions.SdapProblemException(
                    Sprk.Bff.Api.Infrastructure.Graph.SpeContainerOwnershipGuard.NotOwnedErrorCode, "Not Found", "not found", 404)
                : new Sprk.Bff.Api.Infrastructure.Graph.SpaarkeStorageException("forbidden", statusCode: 403);

        (await world.DeliverAsync()).Status.Should().Be(JobStatus.Failed);

        world.Files.Items.Should().BeEmpty("nothing is uploaded over a path that could not be read");
        world.Documents.Should().BeEmpty();
    }

    // ── Content ────────────────────────────────────────────────────────────────────────────────────────────────────

    [Fact]
    public async Task AnAttachmentListedWithoutContent_IsFetchedOnItsOwn_AndMissingWhenThatFails()
    {
        var large = new MailFile("att-9", "exhibit.pdf", Bytes(9)) { ListedWithoutContent = true, ContentUnreadable = true };
        var world = new InboundMailWorld { Attachments = [new("att-1", "report.pdf", Bytes(1)), large] };

        (await world.DeliverAsync()).Status.Should().Be(JobStatus.Failed, "an attachment without content is never skipped");
        StoredFiles(world).Should().NotContain(f => f.StartsWith("exhibit"));

        large.ContentUnreadable = false;
        (await world.DeliverAsync(2)).Status.Should().Be(JobStatus.Completed);
        StoredFiles(world).Should().Contain("exhibit.pdf=9");
    }

    [Fact]
    public async Task ContentFetchedOnItsOwn_IsInTheEmlToo()
    {
        var world = new InboundMailWorld { Attachments = [new("att-9", "exhibit.pdf", Bytes(9)) { ListedWithoutContent = true }] };

        (await world.DeliverAsync()).Status.Should().Be(JobStatus.Completed);

        FilesInTheEml(world).Should().Equal("exhibit.pdf=9");
    }

    [Fact]
    public async Task TheEml_WaitsForTheContentOfEveryAttachment_FilteredAndStoredOnesToo()
    {
        var signature = new MailFile("att-2", "image001.png", Bytes(2)) { ListedWithoutContent = true, ContentUnreadable = true };
        var world = new InboundMailWorld
        {
            Attachments = [new("att-9", "exhibit.pdf", Bytes(9)) { ListedWithoutContent = true }, signature],
        };

        (await world.DeliverAsync()).Status.Should().Be(JobStatus.Failed);
        StoredFiles(world).Should().Equal(["exhibit.pdf=9"], "an archive without one of its attachments would never be made whole");

        signature.ContentUnreadable = false;
        (await world.DeliverAsync(2)).Status.Should().Be(JobStatus.Completed);
        StoredFiles(world).Should().BeEquivalentTo("exhibit.pdf=9", $"Archived: {Subject}=eml");
        FilesInTheEml(world).Should().BeEquivalentTo("exhibit.pdf=9", "image001.png=2");
    }

    [Theory]
    [InlineData(0, 100)]
    [InlineData(0, 3)]
    [InlineData(2, 100)]
    [InlineData(2, 1)]
    public async Task AMessageThatDoesNotListAllItsAttachments_HasThemReadOnTheirOwn(int listed, int pageSize)
    {
        var world = new InboundMailWorld { ListedWithTheMessage = listed, AttachmentPageSize = pageSize };

        (await world.DeliverAsync()).Status.Should().Be(JobStatus.Completed);

        StoredFiles(world).Should().BeEquivalentTo(
            "report.pdf=1", "report (2).pdf=2", "brief.docx=3", $"Archived: {Subject}=eml");
        FilesInTheEml(world).Should().HaveCount(4, "the .eml holds every attachment, the filtered image too");
    }

    [Fact]
    public async Task AnAttachmentListThatCannotBeRead_IsAFailure_AndTheNextRunStoresTheFilesAndAWholeEml()
    {
        var world = new InboundMailWorld { ListedWithTheMessage = 0, AttachmentPageSize = 3 };
        var pages = 0;
        world.Fault = operation => operation == "list attachments" && ++pages % 2 == 0 ? new HttpRequestException("page 2") : null;

        (await world.DeliverAsync()).Status.Should().Be(JobStatus.Failed, "a list that is read in part is not the list");
        world.Files.Items.Should().BeEmpty("a file would be stored from half a list, and the .eml without its attachments");
        world.Communication.Contains("sprk_associationstatus").Should().BeTrue("the email itself is filed");

        world.Fault = null;
        (await world.DeliverAsync(2)).Status.Should().Be(JobStatus.Completed);
        StoredFiles(world).Should().HaveCount(4);
        FilesInTheEml(world).Should().HaveCount(4);
    }

    [Fact]
    public async Task AMessageThatSaysItHasAttachmentsAndHasNone_Finishes()
    {
        var world = new InboundMailWorld { Attachments = [], SaysItHasAttachments = true };

        (await world.DeliverAsync()).Status.Should().Be(JobStatus.Completed);

        StoredFiles(world).Should().Equal($"Archived: {Subject}=eml");
        world.Log.Should().ContainSingle(l => l.Text.Contains("its message holds none"));
    }

    [Fact]
    public async Task AListInAnotherOrderOnTheNextRun_GivesEveryFileTheSameName()
    {
        var world = new InboundMailWorld();
        world.Fault = operation => operation.StartsWith("upload", StringComparison.Ordinal) && operation.EndsWith("report (2).pdf", StringComparison.Ordinal)
            ? new TimeoutException("storage unavailable")
            : null;
        (await world.DeliverAsync()).Status.Should().Be(JobStatus.Failed);

        world.Fault = null;
        world.Attachments.Reverse();
        world.ListedWithTheMessage = 0;
        (await world.DeliverAsync(2)).Status.Should().Be(JobStatus.Completed);

        StoredFiles(world).Should().BeEquivalentTo(
            "report.pdf=1", "report (2).pdf=2", "brief.docx=3", $"Archived: {Subject}=eml");
    }

    [Theory]
    [InlineData("")]
    [InlineData("  ")]
    public async Task ABlankInternetMessageId_IsNone_AndTheEmlIsArchived(string internetId)
    {
        var world = new InboundMailWorld { InternetMessageId = internetId };

        (await world.DeliverAsync()).Status.Should().Be(JobStatus.Completed);

        world.Archives.Should().ContainSingle();
    }

    [Fact]
    public async Task AnAttachmentOfZeroBytes_FinishesWithoutAnAlert()
    {
        var world = new InboundMailWorld { Attachments = [new("att-1", "empty.txt", []), new("att-2", "report.pdf", Bytes(2))] };

        (await world.DeliverAsync()).Status.Should().Be(JobStatus.Completed);

        StoredFiles(world).Should().BeEquivalentTo("report.pdf=2", $"Archived: {Subject}=eml");
        world.Has(InboundRun.Finished).Should().BeTrue();
        world.Notices(Reader).Should().BeEmpty();
        world.Log.Should().Contain(l => l.Text.Contains("has 0 bytes"));
    }

    // ── Deliveries at the same time ────────────────────────────────────────────────────────────────────────────────

    [Theory]
    [InlineData("another job", null)]
    [InlineData("another job", InternetId)]
    [InlineData("the same job, during a long step", InternetId)]
    public async Task ADeliveryDuringARun_IsRetried_AndDoesNothing(string kind, string? internetId)
    {
        var world = new InboundMailWorld { InternetMessageId = internetId };
        JobOutcome? second = null;
        world.During = async operation =>
        {
            if (kind != "another job")
            {
                // Each step takes almost as long as the lock holds: only the renewals keep it.
                if (operation.StartsWith("upload", StringComparison.Ordinal)) world.Clock.Now += TimeSpan.FromMinutes(4);
                if (!operation.StartsWith("upload", StringComparison.Ordinal) || !operation.EndsWith("brief.docx", StringComparison.Ordinal)) return;
            }
            else if (operation != "create sprk_communication")
            {
                return;
            }

            world.During = null;
            var effects = world.Effects.Count;
            second = await world.DeliverAsync(2, kind == "another job" ? Guid.NewGuid() : null);
            world.Effects.Should().HaveCount(effects, "the second delivery wrote nothing");
        };

        (await world.DeliverAsync()).Status.Should().Be(JobStatus.Completed);

        second!.Status.Should().Be(JobStatus.Failed, "it is delivered again later");
        world.All("sprk_communication").Should().ContainSingle();
        StoredFiles(world).Should().HaveCount(4);
        (await world.DeliverAsync(3)).Status.Should().Be(JobStatus.Completed);
        world.Files.Items.Should().HaveCount(4);
    }

    [Fact]
    public async Task ALockThatIsHeldToTheLastDelivery_IsDeadLettered_WithoutAnAlert()
    {
        var world = new InboundMailWorld();
        JobOutcome? second = null;
        world.During = async operation =>
        {
            if (operation != "create sprk_communication") return;
            world.During = null;
            second = await world.DeliverAsync(JobContract.MaxDeliveryCount, Guid.NewGuid());
        };

        await world.DeliverAsync();

        second!.Status.Should().Be(JobStatus.Poisoned);
        world.Notices(Reader).Should().BeEmpty();
    }

    [Fact]
    public async Task ALockThatCannotBeAskedFor_DoesNotStopTheRun_WhenNobodyElseHoldsIt()
    {
        var world = new InboundMailWorld();
        world.Locks.Refuse = LockRedis.Take; // #4300: the take gets no answer; the renewal's read finds no other run

        (await world.DeliverAsync()).Status.Should().Be(JobStatus.Completed);

        StoredFiles(world).Should().HaveCount(4);
        world.All("sprk_communication").Should().ContainSingle();
    }

    [Fact]
    public async Task ALockThatCannotBeAskedFor_StopsTheRun_WhenAnotherRunHoldsIt()
    {
        var world = new InboundMailWorld();
        (await world.Locks.NewInstance().TryAcquireProcessingLockAsync(InboundRun.KeyFor(GraphId), "another run", InboundRun.LockDuration)).Should().BeTrue();
        world.Locks.Refuse = LockRedis.Take; // #4300: the take gets no answer, then Redis is back for the renewal

        (await world.DeliverAsync()).Status.Should().Be(JobStatus.Failed, "it is delivered again later");

        world.All("sprk_communication").Should().BeEmpty();
        world.Files.Items.Should().BeEmpty();
        world.Locks.LockOf(InboundRun.KeyFor(GraphId)).Should().StartWith("another run|");
    }

    [Fact]
    public async Task ARenewalThatFailsOnACacheFault_DoesNotStopTheRun()
    {
        var world = new InboundMailWorld();
        world.During = operation =>
        {
            if (operation == "create sprk_communication")
                world.Cache.Down = key => key.Contains("lock", StringComparison.OrdinalIgnoreCase);
            return Task.CompletedTask;
        };

        (await world.DeliverAsync()).Status.Should().Be(JobStatus.Completed);

        StoredFiles(world).Should().HaveCount(4);
    }

    [Fact]
    public async Task ACopyInAnotherMailbox_OnlyMergesItsMailbox_AlsoWhileTheFirstIsUnfinished()
    {
        var world = new InboundMailWorld();
        world.EndAfter("create sprk_document", RunEnd.ProcessDies);
        await world.DeliverAsync();
        world.Restart();

        (await world.DeliverAsync(graphId: "graph-msg-copy", mailbox: OtherMailbox)).Status.Should().Be(JobStatus.Completed);

        world.Communication.GetAttributeValue<string>("sprk_deliveredmailboxes").Should().Contain(Mailbox).And.Contain(OtherMailbox);
        world.Documents.Should().ContainSingle("the copy resumes nothing");

        (await world.DeliverAsync(2)).Status.Should().Be(JobStatus.Completed);
        StoredFiles(world).Should().HaveCount(4);
    }

    // ── Which way a delivery goes ──────────────────────────────────────────────────────────────────────────────────

    [Fact]
    public async Task AResubmissionAfterFourDays_Resumes()
    {
        var world = WithoutBrief(new InboundMailWorld());
        for (var delivery = 1; delivery <= JobContract.MaxDeliveryCount; delivery++)
            await world.DeliverAsync(delivery);
        world.Fault = null;
        world.Restart(TimeSpan.FromDays(4));

        (await world.DeliverAsync()).Status.Should().Be(JobStatus.Completed);

        StoredFiles(world).Should().HaveCount(4);
        (world.Arrived.Count, world.Notices(MatterOwner).Count, world.Enrichments.Count).Should().Be((1, 1, 1));
    }

    [Fact]
    public async Task AnOlderRowWithoutMarkers_IsLeftAlone()
    {
        var world = new InboundMailWorld();
        world.Seed(new Entity("sprk_communication", Guid.NewGuid())
        {
            ["sprk_graphmessageid"] = GraphId,
            ["sprk_internetmessageid"] = InternetId,
        });

        (await world.DeliverAsync()).Status.Should().Be(JobStatus.Completed);

        world.Effects.Should().BeEmpty();
        world.Log.Should().Contain(l => l.Text.Contains("no run of it is known to be unfinished"));
    }

    [Theory]
    [InlineData("exists sprk_communication")]
    [InlineData("find sprk_communication by internet id")]
    public async Task ARowLookupThatFails_IsRetried_NeverReadAsNone_AndToldAtTheEnd(string lookup)
    {
        var world = new InboundMailWorld();
        world.Fault = operation => operation == lookup ? new TimeoutException("Dataverse unavailable") : null;

        for (var delivery = 1; delivery < JobContract.MaxDeliveryCount; delivery++)
            (await world.DeliverAsync(delivery)).Status.Should().Be(JobStatus.Failed);
        world.All("sprk_communication").Should().BeEmpty("a second row for one email is never risked");

        (await world.DeliverAsync(JobContract.MaxDeliveryCount)).Status.Should().Be(JobStatus.Poisoned);
        world.Notices(Reader).Should().ContainSingle()
            .Which.GetAttributeValue<string>("title").Should().Be("Inbound email may be missing", "it has a text of its own");
    }

    /// <summary>#4717: any failure before the row is retried, whatever its type, and the administrators are told once at the end.</summary>
    [Theory]
    [InlineData("fetch message")]
    [InlineData("create sprk_communication")]
    public async Task AFailureBeforeTheRow_IsRetriedWhateverItsCause_AndToldAtTheEnd(string step)
    {
        var world = new InboundMailWorld();
        world.Fault = operation => operation == step ? new InvalidOperationException($"unforeseen: {Subject} of {Sender}") : null;

        for (var delivery = 1; delivery < JobContract.MaxDeliveryCount; delivery++)
            (await world.DeliverAsync(delivery)).Status.Should().Be(JobStatus.Failed);
        world.Notices(Reader).Should().BeEmpty("a try is left");

        var last = await world.DeliverAsync(JobContract.MaxDeliveryCount);
        last.Status.Should().Be(JobStatus.Poisoned);
        last.ErrorMessage.Should().NotContain(Subject).And.NotContain(Sender);
        world.Log.Should().NotContain(l => l.Text.Contains("unforeseen"), "a message can carry a name");
        world.Notices(Reader).Should().ContainSingle()
            .Which.GetAttributeValue<string>("body").Should().Contain("may not be in Spaarke").And.Contain("Resubmit its message");

        world.Fault = null;
        (await world.DeliverAsync()).Status.Should().Be(JobStatus.Completed, "resubmitting it files it");
        world.All("sprk_communication").Should().ContainSingle();
        world.Documents.Should().HaveCount(4);
    }

    [Fact]
    public async Task AMessageGoneAtTheFirstDelivery_IsNotRetried_AndOnlyLogged()
    {
        var world = new InboundMailWorld { MessageGone = true };

        (await world.DeliverAsync()).Status.Should().Be(JobStatus.Poisoned);

        world.Notices(Reader).Should().BeEmpty("somebody moved or deleted it before it was processed");
        world.Log.Should().Contain(l => l.Level == LogLevel.Warning && l.Text.Contains("dead-lettered unfinished"))
            .And.NotContain(l => l.Level >= LogLevel.Error);
    }

    [Fact]
    public async Task AMessageGoneOnARetry_IsNotRetriedAgain_AndIsToldOnce()
    {
        var world = new InboundMailWorld { Fault = operation => operation == "fetch message" ? new TimeoutException("Graph unavailable") : null };
        (await world.DeliverAsync()).Status.Should().Be(JobStatus.Failed);
        world.Fault = null;
        world.MessageGone = true;

        (await world.DeliverAsync(2)).Status.Should().Be(JobStatus.Poisoned);
        await world.DeliverAsync(3);

        world.All("sprk_communication").Should().BeEmpty();
        world.Notices(Reader).Should().ContainSingle()
            .Which.GetAttributeValue<string>("body").Should().Contain("before it was processed");
    }

    [Fact]
    public async Task AMailboxThatIsNotFound_IsRetried()
    {
        var world = new InboundMailWorld { MailboxNotFound = "ErrorInvalidUser" };

        (await world.DeliverAsync()).Status.Should().Be(JobStatus.Failed);
    }

    // ── The row was deleted, or the markers do not answer ─────────────────────────────────────────────────────────

    /// <summary>What is marked as done was done for a row. The new row of an email whose row was deleted starts over, and a stop in
    /// that second run is resumed like any other.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task AnEmailWhoseRowWasDeleted_DeliveredAgain_GetsAllItsFilesAndNotices(bool stoppedHalfway)
    {
        var world = new InboundMailWorld();
        await world.DeliverAsync();
        world.Delete(world.Communication);
        foreach (var document in world.Documents.Concat(world.AttachmentRows).ToList()) world.Delete(document);

        if (stoppedHalfway)
        {
            world.EndAfter("upload", RunEnd.ProcessDies);
            await world.DeliverAsync(jobId: Guid.NewGuid());
            world.Documents.Should().BeEmpty();
            world.Restart();
        }

        (await world.DeliverAsync(2)).Status.Should().Be(JobStatus.Completed);

        StoredFiles(world).Should().BeEquivalentTo(
            "report.pdf=1", "report (2).pdf=2", "brief.docx=3", $"Archived: {Subject}=eml");
        world.Documents.Should().OnlyContain(
            d => d.GetAttributeValue<EntityReference>("sprk_relatedcommunication").Id == world.Communication.Id);
        world.AttachmentRows.Should().HaveCount(3);
        world.Arrived.Should().HaveCount(2).And.Contain(world.Communication.Id);
        world.Notices(MatterOwner).Should().HaveCount(2, "one per row");
    }

    [Fact]
    public async Task WhatAnEarlierRunAnsweredAboutADeletedRow_IsForgottenByTheNewOne()
    {
        var world = new InboundMailWorld();
        await world.MarkAsync(InboundRun.ServerSendYes, InboundRun.Finished);
        world.EndAfter("create sprk_communication", RunEnd.ProcessDies);
        await world.DeliverAsync();

        world.Restart();
        (await world.DeliverAsync(2)).Status.Should().Be(JobStatus.Completed);

        StoredFiles(world).Should().HaveCount(4);
    }

    [Fact]
    public async Task AnEmailWhoseStartCannotBeRecorded_IsNotCreated_AndIsToldAtTheEnd()
    {
        var world = new InboundMailWorld();
        world.Cache.Down = _ => true;

        for (var delivery = 1; delivery < JobContract.MaxDeliveryCount; delivery++)
            (await world.DeliverAsync(delivery)).Status.Should().Be(JobStatus.Failed);
        (await world.DeliverAsync(JobContract.MaxDeliveryCount)).Status.Should().Be(JobStatus.Poisoned);

        world.All("sprk_communication").Should().BeEmpty();
        world.Notices(Reader).Should().ContainSingle()
            .Which.GetAttributeValue<string>("title").Should().Be("Inbound email not processed");

        world.Cache.Down = null;
        (await world.DeliverAsync()).Status.Should().Be(JobStatus.Completed);
        StoredFiles(world).Should().HaveCount(4);
    }

    /// <summary>A marker write that fails is not reported. A row created without its markers would pass for an older one.</summary>
    [Theory]
    [InlineData(":started")]
    [InlineData(":serversend:no")]
    public async Task AStartMarkerThatIsNotWritten_MeansNoRowIsCreated_AndTheNextRunIsWhole(string marker)
    {
        var world = new InboundMailWorld();
        world.Cache.WritesDown = key => key.EndsWith(marker, StringComparison.Ordinal);

        (await world.DeliverAsync()).Status.Should().Be(JobStatus.Failed);
        world.All("sprk_communication").Should().BeEmpty();

        world.Cache.WritesDown = null;
        (await world.DeliverAsync(2)).Status.Should().Be(JobStatus.Completed);
        world.All("sprk_communication").Should().ContainSingle();
        StoredFiles(world).Should().HaveCount(4);
    }

    /// <summary>A marker read that fails answers "no marker". The unfinished email is not left for that.</summary>
    [Theory]
    [InlineData(":started")]
    [InlineData(":serversend:no")]
    public async Task AMarkerReadThatFailsOnce_IsReadAgain_AndTheEmailIsFinished(string marker)
    {
        var world = WithoutBrief(new InboundMailWorld());
        await world.DeliverAsync();
        world.Fault = null;
        var failed = false;
        world.Cache.ReadsDown = key => !failed && key.EndsWith(marker, StringComparison.Ordinal) && (failed = true);

        (await world.DeliverAsync(2)).Status.Should().Be(JobStatus.Completed);

        failed.Should().BeTrue();
        StoredFiles(world).Should().Contain("brief.docx=3");
        world.Notices(Reader).Should().BeEmpty();
    }

    [Theory]
    [InlineData("exists sprk_communication")] // before the state is read
    [InlineData("fetch message")] // before the server-send answer is read
    public async Task ACacheThatStopsAnsweringDuringARetry_MakesItRetryAgain_AndTheEmailIsFinished(string from)
    {
        var world = WithoutBrief(new InboundMailWorld());
        await world.DeliverAsync();
        world.Fault = null;
        world.During = operation =>
        {
            if (operation == from) world.Cache.ReadsDown = _ => true;
            return Task.CompletedTask;
        };

        var retry = await world.DeliverAsync(2);

        retry.Status.Should().Be(JobStatus.Failed, "not known is not finished");
        retry.ErrorMessage.Should().Contain("could not be read").And.Contain(world.Communication.Id.ToString("D"));
        (world.During, world.Cache.ReadsDown) = (null, null);
        world.Restart();
        (await world.DeliverAsync(3)).Status.Should().Be(JobStatus.Completed);
        StoredFiles(world).Should().Contain("brief.docx=3");
        world.Notices(Reader).Should().BeEmpty();
    }

    [Fact]
    public async Task ACacheThatIsDownForEveryRetry_EndsInADeadLetter_NotInSuccess()
    {
        var world = WithoutBrief(new InboundMailWorld());
        await world.DeliverAsync();
        world.Cache.Down = _ => true;

        for (var delivery = 2; delivery < JobContract.MaxDeliveryCount; delivery++)
            (await world.DeliverAsync(delivery)).Status.Should().Be(JobStatus.Failed);
        (await world.DeliverAsync(JobContract.MaxDeliveryCount)).Status.Should().Be(JobStatus.Poisoned);

        var notice = world.Notices(Reader).Should().ContainSingle().Subject;
        notice.GetAttributeValue<string>("title").Should().Be("Inbound email may be incomplete");
        notice.GetAttributeValue<string>("body").Should().Contain(world.Communication.Id.ToString("D"));
    }

    [Fact]
    public async Task AStartMarkerTheCacheLost_IsWrittenAgainWhenTheRunEndsUnfinished()
    {
        var world = WithoutBrief(new InboundMailWorld());
        world.During = operation =>
        {
            if (operation == "create sprk_communication")
            {
                world.Has(InboundRun.Started).Should().BeTrue("the row is only created with its markers");
                world.Cache.Lose(":started", ":serversend");
            }

            return Task.CompletedTask;
        };
        (await world.DeliverAsync()).Status.Should().Be(JobStatus.Failed);

        world.Fault = null;
        (await world.DeliverAsync(2)).Status.Should().Be(JobStatus.Completed);

        StoredFiles(world).Should().Contain("brief.docx=3");
    }

    [Theory]
    [InlineData("ErrorInvalidUser")]
    [InlineData("MailboxNotEnabledForRESTAPI")]
    public async Task AMailboxThatIsNotFound_SaysNothingAboutTheMessage_AndIsRetried(string code)
    {
        var world = WithoutBrief(new InboundMailWorld());
        await world.DeliverAsync();
        world.Fault = null;
        world.MailboxNotFound = code;

        (await world.DeliverAsync(2)).Status.Should().Be(JobStatus.Failed);
        world.Has(InboundRun.Finished).Should().BeFalse();

        world.MailboxNotFound = null;
        (await world.DeliverAsync(3)).Status.Should().Be(JobStatus.Completed);
        StoredFiles(world).Should().Contain("brief.docx=3");
    }

    [Fact]
    public async Task AMessageThatLeftTheMailbox_EndsWithAnError_AndNoRetry_AndIsToldOnce()
    {
        var world = WithoutBrief(new InboundMailWorld());
        await world.DeliverAsync();
        world.Fault = null;
        world.MessageGone = true;

        (await world.DeliverAsync(2)).Status.Should().Be(JobStatus.Completed);

        world.Log.Should().Contain(l => l.Level == LogLevel.Error && l.Text.Contains("no longer in the mailbox")
            && l.Text.Contains(world.Communication.Id.ToString()));
        world.Has(InboundRun.Finished).Should().BeTrue();

        await world.DeliverAsync(3);
        world.Notices(Reader).Should().ContainSingle()
            .Which.GetAttributeValue<string>("body").Should().Contain("its message left the mailbox");
    }

    // ── Enrichment and the archive ─────────────────────────────────────────────────────────────────────────────────

    [Fact]
    public async Task EnrichmentThatHadNotRun_StillReadsTheAttachmentsOnTheResume_AndNeverRunsTwice()
    {
        var world = new InboundMailWorld();
        world.EndAfter("mark read", RunEnd.ProcessDies);
        await world.DeliverAsync();
        world.Enrichments.Should().BeEmpty();

        world.Restart();
        await world.DeliverAsync(2);

        world.Enrichments.Should().ContainSingle().Which.AttachmentTexts.Should().HaveCount(4, "a task named only in an attachment is found");
        world.MatchedText.Should().ContainSingle("the text is read for the enrichment, not for a second association");
    }

    [Fact]
    public async Task AnEmailWithReviewRows_IsNotEnrichedOnAResume()
    {
        var world = new InboundMailWorld();
        world.EndAfter("mark read", RunEnd.ProcessDies);
        await world.DeliverAsync();
        world.Seed(new Entity("sprk_emailreviewlog", Guid.NewGuid()) { ["sprk_communication"] = world.Communication.ToEntityReference() });

        world.Restart();
        (await world.DeliverAsync(2)).Status.Should().Be(JobStatus.Completed);

        world.Enrichments.Should().BeEmpty();
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task AnArchiveOfTheEmail_CountsOnlyWhenTheServerMadeIt(bool byTheServer)
    {
        var world = new InboundMailWorld();
        world.EndAfter("create sprk_communication", RunEnd.ProcessDies);
        await world.DeliverAsync();
        var email = world.Communication;
        var file = world.Put(ArchiveDrive, byTheServer ? $"{email.Id:N}_on demand.eml" : "Saved by me.eml", Bytes(7));
        world.Seed(new Entity("sprk_document", Guid.NewGuid())
        {
            ["sprk_relatedcommunication"] = email.ToEntityReference(),
            ["sprk_isemailarchive"] = true,
            ["sprk_graphdriveid"] = ArchiveDrive,
            ["sprk_graphitemid"] = file.Id,
        });

        world.Restart();
        (await world.DeliverAsync(2)).Status.Should().Be(JobStatus.Completed);

        world.Archives.Should().HaveCount(byTheServer ? 1 : 2, "a person's own copy is not the archive");
    }

    [Fact]
    public async Task AnArchiveAPersonSavedWhoseFileIsGone_IsNoArchive()
    {
        var world = new InboundMailWorld();
        world.EndAfter("create sprk_communication", RunEnd.ProcessDies);
        await world.DeliverAsync();
        world.Seed(new Entity("sprk_document", Guid.NewGuid())
        {
            ["sprk_relatedcommunication"] = world.Communication.ToEntityReference(),
            ["sprk_isemailarchive"] = true,
            ["sprk_graphdriveid"] = ArchiveDrive,
            ["sprk_graphitemid"] = "item-deleted",
        });

        world.Restart();
        (await world.DeliverAsync(2)).Status.Should().Be(JobStatus.Completed);

        StoredFiles(world).Should().HaveCount(5).And.Contain($"Archived: {Subject}=eml");
    }

    [Fact]
    public async Task AnArchiveInProgress_IsWaitedForByARetry()
    {
        var world = new InboundMailWorld();
        world.During = async operation =>
        {
            if (operation != "thread") return;
            world.During = null;
            using var scope = Microsoft.Extensions.DependencyInjection.ServiceProviderServiceExtensions.CreateScope(world.Provider);
            var locks = (IIdempotencyService)scope.ServiceProvider.GetService(typeof(IIdempotencyService))!;
            await locks.TryAcquireProcessingLockAsync(CommunicationService.ArchiveLockKeyFor(world.Communication.Id), "a person", TimeSpan.FromMinutes(2));
        };

        (await world.DeliverAsync()).Status.Should().Be(JobStatus.Failed);
        world.Archives.Should().BeEmpty();

        world.Restart();
        (await world.DeliverAsync(2)).Status.Should().Be(JobStatus.Completed);
        world.Archives.Should().ContainSingle();
    }

    // ── The inquiry's To Do ────────────────────────────────────────────────────────────────────────────────────────

    [Fact]
    public async Task AReplyToAnInquiry_RaisesItsToDoOnce_AndItsThreadIsPrivate()
    {
        var world = new InboundMailWorld();
        var request = world.Seed(new Entity("sprk_servicerequest", Guid.NewGuid())
        {
            ["sprk_direction"] = new OptionSetValue(Sprk.Bff.Api.Services.Signals.Actions.BudgetInquiryExecutor.DirectionOutbound),
            ["sprk_regardingmatter"] = new EntityReference("sprk_matter", Matter),
            ["statecode"] = new OptionSetValue(0),
        });
        world.Match = request.ToEntityReference();
        WithoutBrief(world);
        await world.DeliverAsync();
        world.Fault = null;
        await world.DeliverAsync(2);

        world.All("sprk_todo").Should().ContainSingle();
        world.ThreadRequests.Should().ContainSingle().Which.CreatePrivate.Should().BeTrue();
        world.Communication.GetAttributeValue<bool>("sprk_isinternalonly").Should().BeTrue();
    }

    // ── Helpers ────────────────────────────────────────────────────────────────────────────────────────────────────

    /// <summary>The upload of brief.docx fails, and nothing else.</summary>
    private static InboundMailWorld WithoutBrief(InboundMailWorld world)
    {
        world.Fault = operation => operation.StartsWith("upload", StringComparison.Ordinal) && operation.EndsWith("brief.docx", StringComparison.Ordinal)
            ? new TimeoutException("storage unavailable")
            : null;
        return world;
    }

    /// <summary>Each document with the file it names: "name=seed", or "name=eml" for the archive.</summary>
    private static List<string> StoredFiles(InboundMailWorld world) => world.Documents.Select(document =>
    {
        var bytes = world.Files.BytesOf(document.GetAttributeValue<string>("sprk_graphitemid")) ?? [];
        var content = document.GetAttributeValue<bool?>("sprk_isemailarchive") == true
            ? "eml"
            : Enumerable.Range(1, 9).FirstOrDefault(seed => bytes.SequenceEqual(Bytes((byte)seed))).ToString();
        return $"{document.GetAttributeValue<string>("sprk_documentname")}={content}";
    }).ToList();

    /// <summary>Each attachment of the archived <c>.eml</c>, as "name=seed".</summary>
    private static List<string> FilesInTheEml(InboundMailWorld world)
    {
        using var file = new MemoryStream(world.Files.BytesOf(world.Archives.Single().GetAttributeValue<string>("sprk_graphitemid"))!);
        return MimeKit.MimeMessage.Load(file).Attachments.OfType<MimeKit.MimePart>().Select(part =>
        {
            using var content = new MemoryStream();
            part.Content!.DecodeTo(content);
            return $"{part.FileName}={Enumerable.Range(1, 9).FirstOrDefault(seed => content.ToArray().SequenceEqual(Bytes((byte)seed)))}";
        }).ToList();
    }

    private static string Plain(Entity row, string column) => row.Attributes.TryGetValue(column, out var value)
        ? value switch
        {
            EntityReference reference => reference.Id.ToString(),
            OptionSetValue option => option.Value.ToString(),
            _ => value?.ToString() ?? "none",
        }
        : "none";
}
