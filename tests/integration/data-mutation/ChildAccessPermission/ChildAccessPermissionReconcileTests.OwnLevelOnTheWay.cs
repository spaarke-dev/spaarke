using System.Text.Json;
using FluentAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Xrm.Sdk;
using Spaarke.Dataverse;
using Sprk.Bff.Api.Services.Access;
using Sprk.Bff.Api.Services.Dataverse;
using Sprk.Bff.Api.Tests.DataMutation.ExternalAccess;
using Xunit;

namespace Sprk.Bff.Api.Tests.DataMutation.ChildAccessPermission;

/// <summary>
/// unified-access-control-r2: the own level of every record on the way counts. What a row's parents give it is the most restrictive of
/// the levels at the top of its filing and the OWN narrowing of every communication and document between
/// (<see cref="InheritedAccessPermission.ResolveAsync"/>); a level such a record only inherited gives nothing itself. Through the job
/// exactly as the scheduler runs it, and through the create and update decisions of <see cref="CoreAncestorResolver"/>.
/// </summary>
public partial class ChildAccessPermissionReconcileTests
{
    private const string Communication = "sprk_communication";

    private static Harness WithCommunicationRecords()
    {
        var job = new Harness();
        job.World.CommunicationsHaveAccessRecordColumn = true;
        return job;
    }

    private static Guid MessageUnder(Harness job, Guid matter, int stored, AccessInheritance? record)
    {
        var message = job.Child(Communication, stored, ("sprk_regardingmatter", "sprk_matter", matter));
        if (record is not null)
            job.World.Set(Communication, message, AccessInheritance.Column, record.Serialize());
        return message;
    }

    private static Guid DocumentOf(Harness job, Guid message, int stored = Standard) =>
        job.Child("sprk_document", stored, ("sprk_relatedcommunication", Communication, message));

    /// <summary>The record of a row that holds no narrowing of its own and last inherited <paramref name="floor"/>.</summary>
    private static AccessInheritance OnlyInherited(int floor) => new([], false, floor, false, null);

    private static void SetByHand(Harness job, string table, Guid id, int value)
    {
        job.World.Set(table, id, Column, new OptionSetValue(value));
        job.World.Modified(table, id, job.Now.UtcDateTime);
    }

    /// <summary>A write moves <c>modifiedon</c> in Dataverse, which lists the row in the next run; this world leaves it to the test.</summary>
    private static void TheWriteLists(Harness job, Guid document) =>
        job.World.Modified("sprk_document", document, job.Now.UtcDateTime);

    [Fact]
    public async Task OnTheWay_ACommunicationsOwnRestricted_ReachesItsDocumentInTheSameRun_AndTheDocumentFollowsBack()
    {
        var job = WithCommunicationRecords();
        var matter = job.Root("sprk_matter", Standard);
        var message = MessageUnder(job, matter, Standard, null);
        var document = DocumentOf(job, message);
        var beside = DocumentOf(job, MessageUnder(job, matter, Standard, null));
        await job.RunAsync();
        ValueOf(job, document).Should().Be(Standard);

        SetByHand(job, Communication, message, Restricted);
        await job.RunAsync();

        ValueOf(job, document).Should().Be(Restricted, "the message's own level counts, and its change lists the document below it");
        RecordOf(job, document).OwnPermission.Should().BeNull("it is inherited, not the document's own");
        RecordOf(job, document).FloorPermission.Should().Be(Restricted);
        ValueOf(job, beside).Should().Be(Standard, "the document of another message under the same matter");

        SetByHand(job, Communication, message, Standard);
        await job.RunAsync();

        ValueOf(job, document).Should().Be(Standard, "the message holds no narrowing any more");
        RecordOf(job, document).FloorPermission.Should().Be(Standard);
    }

    [Theory]
    [InlineData(Standard, Limited, Limited)]
    [InlineData(Limited, Restricted, Restricted)]
    [InlineData(Restricted, Limited, Restricted)]
    public async Task OnTheWay_TheMostRestrictiveOfTheMatterAndTheCommunicationsOwnLevel_IsGiven(int matterLevel, int own, int expected)
    {
        var job = WithCommunicationRecords();
        var matter = job.Root("sprk_matter", matterLevel);
        var document = DocumentOf(job, MessageUnder(job, matter, own, AccessInheritance.OwnNarrowing(own)));

        await job.RunAsync();

        ValueOf(job, document).Should().Be(expected);
        RecordOf(job, document).OwnPermission.Should().BeNull();
    }

    [Fact]
    public async Task OnTheWay_AParentDocumentsOwnRestricted_ReachesEveryLevelBelowIt()
    {
        var job = new Harness();
        var matter = job.Root("sprk_matter", Standard);
        var eml = job.Child("sprk_document", Restricted, ("sprk_matter", "sprk_matter", matter));
        job.World.Set("sprk_document", eml, Record, AccessInheritance.OwnNarrowing(Restricted).Serialize());
        var child = job.Child("sprk_document", Standard, ("sprk_parentdocument", "sprk_document", eml));
        var grandchild = job.Child("sprk_document", Standard, ("sprk_parentdocument", "sprk_document", child));
        var todo = job.Child("sprk_todo", Standard, ("sprk_regardingdocument", "sprk_document", grandchild));

        await job.RunAsync();

        ValueOf(job, child).Should().Be(Restricted);
        ValueOf(job, grandchild).Should().Be(Restricted);
        job.World.ValueOf<OptionSetValue>("sprk_todo", todo, Column)!.Value.Should().Be(Restricted, "a to-do shows what its filing gives");
    }

    [Fact]
    public async Task OnTheWay_ALevelTheCommunicationOnlyInheritedFromARecordItHasLeft_GivesNothing()
    {
        var job = WithCommunicationRecords();
        var matter = job.Root("sprk_matter", Standard); // the message was filed to a Restricted record before
        var message = MessageUnder(job, matter, Restricted, OnlyInherited(Restricted));
        var document = DocumentOf(job, message, Restricted);
        job.World.Set("sprk_document", document, Record, OnlyInherited(Restricted).Serialize());

        await job.RunAsync();

        ValueOf(job, document).Should().Be(Standard, "the message's record says its Restricted was only inherited");
        job.World.ValueOf<OptionSetValue>(Communication, message, Column)!.Value.Should().Be(Standard);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task OnTheWay_ACommunicationWithNoRecord_StricterThanItsMatter_CountsAsItsOwn(bool columnExists)
    {
        var job = new Harness();
        job.World.CommunicationsHaveAccessRecordColumn = columnExists;
        var matter = job.Root("sprk_matter", Standard);
        var document = DocumentOf(job, MessageUnder(job, matter, Restricted, null));

        await job.RunAsync();

        ValueOf(job, document).Should().Be(Restricted, "the backfill rule");
    }

    [Fact]
    public async Task OnTheWay_ALevelStoredOnAnEvent_GivesNothing_AnEventRecordsNoNarrowingOfItsOwn()
    {
        var job = new Harness();
        var matter = job.Root("sprk_matter", Standard);
        var evt = job.Child("sprk_event", Restricted, ("sprk_regardingmatter", "sprk_matter", matter));
        var todo = job.Child("sprk_todo", Restricted, ("sprk_regardingevent", "sprk_event", evt));

        await job.RunAsync();

        job.World.ValueOf<OptionSetValue>("sprk_todo", todo, Column)!.Value.Should().Be(Standard);
    }

    [Fact]
    public async Task OnTheWay_AnIdenticalCopyInAnotherMatter_TakesTheOwnLevelOfTheDocumentItIsACopyOf()
    {
        var job = new Harness();
        var original = job.Child("sprk_document", Restricted, ("sprk_matter", "sprk_matter", job.Root("sprk_matter", Standard)));
        job.World.Set("sprk_document", original, Record, AccessInheritance.OwnNarrowing(Restricted).Serialize());
        var copy = job.Child("sprk_document", Standard,
            ("sprk_matter", "sprk_matter", job.Root("sprk_matter", Standard)), ("sprk_canonicaldocument", "sprk_document", original));

        await job.RunAsync();

        ValueOf(job, copy).Should().Be(Restricted, "it is the same content, and it already took the level of the original's matter");
        RecordOf(job, copy).OwnPermission.Should().BeNull();
    }

    [Fact]
    public async Task OnTheWay_ACommunicationWhoseRecordCannotBeRead_GivesItsStoredLevel()
    {
        var job = WithCommunicationRecords();
        var matter = job.Root("sprk_matter", Standard);
        var message = MessageUnder(job, matter, Limited, null);
        job.World.Set(Communication, message, AccessInheritance.Column, """{"v":99}""");
        var document = DocumentOf(job, message);

        await job.RunAsync();

        ValueOf(job, document).Should().Be(Limited);
    }

    [Fact]
    public async Task OnTheWay_AnUnknownStoredLevel_LeavesTheDocumentUndetermined_AndWritesNothing()
    {
        var job = WithCommunicationRecords();
        var matter = job.Root("sprk_matter", Standard);
        var message = MessageUnder(job, matter, 100000099, OnlyInherited(Standard));
        var document = DocumentOf(job, message, Limited);

        var report = (await job.RunAsync()).GetProperty("accessPermission");

        ValueOf(job, document).Should().Be(Limited);
        job.World.AccessPermissionWrites.Should().BeEmpty();
        report.GetProperty("problems").EnumerateArray().Select(p => p.GetString()).Should().ContainSingle(p =>
            p!.StartsWith($"sprk_document {document:D}") && p.Contains($"{Communication} {message:D}") && p.Contains("not Standard, Limited or Restricted"));
    }

    [Fact]
    public async Task OnTheWay_AnUnknownStoredLevel_BelowARestrictedMatter_IsStillRestricted()
    {
        var job = WithCommunicationRecords();
        var matter = job.Root("sprk_matter", Restricted);
        var message = MessageUnder(job, matter, 100000099, OnlyInherited(Standard));
        var evt = job.Child("sprk_event", Standard, ("sprk_regardingcommunication", Communication, message));
        var document = DocumentOf(job, message);

        await job.RunAsync();

        ValueOf(job, document).Should().Be(Restricted, "nothing is stricter than what the matter gives");
        job.World.ValueOf<OptionSetValue>("sprk_event", evt, Column)!.Value.Should().Be(Restricted);
    }

    [Theory]
    [InlineData(100000099)]
    [InlineData(Restricted)]
    public async Task OnTheWay_AMessageBelowARecordWithAnUnknownOrOwnRestrictedLevel_IsBarred(int levelAbove)
    {
        // The message is filed on an event, the event on a message that holds the level itself.
        var job = WithCommunicationRecords();
        var (matter, message, _) = SharedMessageUnderAStandardMatter(job);
        var above = MessageUnder(job, matter, levelAbove, AccessInheritance.OwnNarrowing(Restricted));
        var evt = job.Child("sprk_event", Standard, ("sprk_regardingcommunication", Communication, above));
        job.World.Set(Communication, message, "sprk_regardingevent", new EntityReference("sprk_event", evt));

        await job.RunAsync();

        Holds(job, Communication, message, ExternalUser).Should().BeFalse("every record was read and one ranks as Restricted");
        Holds(job, Communication, message, InternalUser).Should().BeTrue();
        job.World.AccessPermissionWrites.Any(w => w.Id == message).Should().Be(levelAbove == Restricted, "an unknown level writes nothing");
    }

    [Fact]
    public async Task OnTheWay_AMessageOnAThreadFiledUnderNothing_OwnRestricted_ReachesItsDocument()
    {
        var job = WithCommunicationRecords();
        var (message, _) = SharedThreadedDirectMessage(job, Restricted);
        var document = DocumentOf(job, message);

        await job.RunAsync();

        ValueOf(job, document).Should().Be(Restricted);
    }

    [Fact]
    public async Task OnTheWay_AMessageUnfiledFromARestrictedRecord_KeepsItsDocumentRestricted_InEveryRun()
    {
        // Un-filed outside the BFF: only the thread is left, and the message's record still says its level was inherited.
        var job = WithCommunicationRecords();
        var (message, _) = SharedThreadedDirectMessage(job, Restricted);
        job.World.Set(Communication, message, AccessInheritance.Column, OnlyInherited(Restricted).Serialize());
        var document = DocumentOf(job, message, Restricted);
        job.World.Set("sprk_document", document, Record, OnlyInherited(Restricted).Serialize());

        await job.RunAsync();
        ValueOf(job, document).Should().Be(Restricted, "a message filed under nothing holds its level itself");

        await job.RunAsync();
        ValueOf(job, document).Should().Be(Restricted);
        job.World.AccessPermissionWrites.Where(w => w.Id == document).Should().BeEmpty("it never went looser in between");
    }

    [Fact]
    public async Task OnTheWay_AFilingThatLeadsBackToTheRow_Ends_AndNeverCountsTheRowItself()
    {
        var job = new Harness();
        var matter = job.Root("sprk_matter", Standard);
        var a = job.Child("sprk_document", Restricted);
        job.World.Set("sprk_document", a, Record, AccessInheritance.OwnNarrowing(Restricted).Serialize());
        var b = job.Child("sprk_document", Standard, ("sprk_parentdocument", "sprk_document", a), ("sprk_matter", "sprk_matter", matter));
        job.World.Set("sprk_document", a, "sprk_parentdocument", new EntityReference("sprk_document", b));

        await job.RunAsync();

        RecordOf(job, a).FloorPermission.Should().Be(Standard, "its own level is not what its filing gives it");
        RecordOf(job, a).OwnPermission.Should().Be(Restricted);
        ValueOf(job, b).Should().Be(Restricted, "a is on b's way to the matter");

        SetByHand(job, "sprk_document", a, Standard);
        await job.RunAsync();

        ValueOf(job, a).Should().Be(Standard);
        ValueOf(job, b).Should().Be(Standard, "neither holds the other at a level nobody set any more");
    }

    [Fact]
    public async Task OnTheWay_AProvisionalEml_HoldsItsChildUntilTheRunAfterItsRelease()
    {
        var job = new Harness();
        var (_, communication) = CommunicationUnder(job, Standard);
        var eml = SavedUnidentified(job);
        var child = job.Child("sprk_document", Standard, ("sprk_parentdocument", "sprk_document", eml));
        Link(job, eml, communication);

        await job.RunAsync();

        ValueOf(job, eml).Should().Be(Standard, "released by its link");
        ValueOf(job, child).Should().Be(Restricted, "the provisional narrowing stood when the run read it");
        RecordOf(job, child).OwnPermission.Should().BeNull();

        TheWriteLists(job, eml);
        await job.RunAsync();

        ValueOf(job, child).Should().Be(Standard);
    }

    [Fact]
    public async Task OnTheWay_TheCreateAndTheUpdateDecision_GiveWhatTheReconcilerGives()
    {
        var job = WithCommunicationRecords();
        var matter = job.Root("sprk_matter", Standard);
        var message = MessageUnder(job, matter, Restricted, AccessInheritance.OwnNarrowing(Restricted));
        var reconciled = DocumentOf(job, message);
        var updated = job.Child("sprk_document", Standard);
        var link = new Dictionary<string, object> { ["sprk_relatedcommunication"] = new EntityReference(Communication, message) };
        var resolver = SecureChildShareWorld.CoreAncestorsOver(() => job.World);

        var create = await resolver.DecideNewDocumentAccessPermissionAsync("sprk_document", link, own: null);
        var update = await resolver.DecideUpdatedDocumentAccessPermissionAsync("sprk_document", updated, link);
        await job.RunAsync();

        ValueOf(job, reconciled).Should().Be(Restricted);
        var record = job.World.ValueOf<string>("sprk_document", reconciled, Record);
        create.Should().Be(new CoreAncestorResolver.NewDocumentAccessPermission(Restricted, Restricted, record));
        update.Should().Be(new CoreAncestorResolver.NewDocumentAccessPermission(Restricted, Restricted, record));
    }

    [Fact]
    public async Task OnTheWay_TheAnswerNamesTheRecordThatDecidedTheLevel_AndTheTopsStayTheTops()
    {
        var job = WithCommunicationRecords();
        var matter = job.Root("sprk_matter", Standard);
        var message = MessageUnder(job, matter, Restricted, AccessInheritance.OwnNarrowing(Restricted));

        var answer = await InheritedAccessPermission.ResolveAsync(
            ParentLineageWalk.ForAccessPermission(SecureChildShareWorld.EntitiesOver(() => job.World).Object, SecureChildShareWorld.ColumnProbe()),
            [(Communication, message)], default);

        answer.Tops.Should().ContainSingle().Which.Id.Should().Be(matter);
        answer.AnyTopRanksAsRestricted.Should().BeTrue();
        InheritedAccessPermission.Describe(answer).Should().Be(
            $"sprk_matter {matter:D}; decided on the way by {Communication} {message:D}");
    }

    [Theory]
    [InlineData(InheritedAccessPermission.Column)]
    [InlineData(AccessInheritance.Column)]
    public async Task ResolveAsync_RefusesAWalkThatDoesNotAskForBothColumns(string onlyColumn)
    {
        var job = new Harness();
        var walk = new ParentLineageWalk(
            SecureChildShareWorld.EntitiesOver(() => job.World).Object, SecureChildShareWorld.ColumnProbe(), [onlyColumn]);

        var resolve = () => InheritedAccessPermission.ResolveAsync(walk, [("sprk_matter", job.Root("sprk_matter", Standard))], default);

        await resolve.Should().ThrowAsync<ArgumentException>().WithParameterName("walk");
    }
}
