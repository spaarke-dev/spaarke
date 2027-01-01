using FluentAssertions;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Query;
using Moq;
using Spaarke.Dataverse;
using Sprk.Bff.Api.Infrastructure.Dataverse;
using Sprk.Bff.Api.Services.Communication;
using Sprk.Bff.Api.Services.Communication.Engine;
using Sprk.Bff.Api.Services.Communication.Models;
using Sprk.Bff.Api.Services.Communication.Threads;
using Sprk.Bff.Api.Services.Dataverse;
using Sprk.Bff.Api.Services.Intake;
using Sprk.Bff.Api.Tests.DataMutation.ExternalAccess;
using Sprk.Bff.Api.Tests.Integration.DataMutation.Intake;
using Xunit;
using World = Sprk.Bff.Api.Tests.Services.Communication.SubmitAsRequestWorld;

namespace Sprk.Bff.Api.Tests.Services.Communication;

/// <summary>The email door asks the shared level function (<see cref="FiledAccessLevel"/>) about an email, a document and a candidate, and stops
/// when a record that one of them names was not read.</summary>
public sealed class IntakeMailboxStepFiledLevelTests
{
    [Theory(DisplayName = "A document of a request is taken only when the request's pair does not hold a type without a record")]
    [InlineData(null, false, true)]
    [InlineData(null, true, false)]
    [InlineData(InheritedAccessPermission.Restricted, false, false)]
    [InlineData(InheritedAccessPermission.Restricted, true, false)]
    public async Task ADocumentOfARequest(int? requestLevel, bool hasTypeOnly, bool isOrdinary)
    {
        var world = new World();
        world.Set(IntakeRunStore.RequestEntity, IntakeRunTestBed.RequestId, "sprk_accesspermission", requestLevel is { } level ? new OptionSetValue(level) : null);
        if (hasTypeOnly)
            world.Set(IntakeRunStore.RequestEntity, IntakeRunTestBed.RequestId, "sprk_regardingrecordtype", new EntityReference("sprk_recordtype_ref", Guid.NewGuid()));
        world.Set(IntakeRunStore.DocumentEntity, World.FirstDocument, "sprk_relatedservicerequest",
            new EntityReference(IntakeRunStore.RequestEntity, IntakeRunTestBed.RequestId));

        (await Door(world).MayBeAcceptedAsync(World.Email, [World.FirstDocument], CancellationToken.None)).Should().Be(isOrdinary);

        // The request is really asked on its own: the test would prove nothing without that.
        (await FiledAccessLevel.ReadAsync(world.Dataverse.Object, Columns, (IntakeRunStore.DocumentEntity, World.FirstDocument), NullLogger.Instance, CancellationToken.None))
            .Should().BeOfType<FiledAccessLevel.Answer.Told>().Which.RequestsNotRead.Should().Equal(IntakeRunTestBed.RequestId);
    }

    [Theory(DisplayName = "A type without a record in the pair of a record on the way: not taken, a no and not a fault; taken once it is cleared")]
    [InlineData(World.Communication, "sprk_regardingrecordtype")]
    [InlineData("sprk_event", "sprk_regardingrecordtype")]
    [InlineData("a candidate", "sprk_regardingrecordtype")]
    [InlineData("sprk_communicationthread", "sprk_regardingrecordtype_ref")]
    public async Task ATypeWithoutARecord(string on, string column)
    {
        var world = new World();
        var row = Put(world, on switch { "sprk_event" => Place.ADocumentsEvent, "a candidate" => Place.ACandidate, _ => Place.TheEmail });
        if (on == "sprk_communicationthread")
        {
            row = (on, Guid.NewGuid());
            world.Dataverse.Seed(new Entity(on, row.Id));
            world.Set(World.Communication, World.Email, "sprk_communicationthread", new EntityReference(on, row.Id));
        }

        world.Set(row.Table, row.Id, column, new EntityReference("sprk_recordtype_ref", Guid.NewGuid()));
        await ShouldAnswerAsync(world, false);

        world.Set(row.Table, row.Id, column, null);
        await ShouldAnswerAsync(world, true);
    }

    [Theory(DisplayName = "A project above the email: not taken when its pair holds a type and no record; with neither or a whole pair as before")]
    [InlineData("neither", true)]
    [InlineData("a type and no record", false)]
    [InlineData("a whole pair, the matter is ordinary", true)]
    [InlineData("a whole pair, the matter is Restricted", false)]
    public async Task AProjectAboveTheEmail(string pair, bool isOrdinary)
    {
        var world = new World();
        world.Intake.Registry.Setup(r => r.ClassifyEntityAsync("sprk_project", It.IsAny<CancellationToken>())).ReturnsAsync(EntitySecurability.Securable);
        var project = ("sprk_project", Guid.NewGuid());
        world.Dataverse.Seed(new Entity(project.Item1, project.Item2) { ["sprk_issecure"] = false });
        world.Set(World.Communication, World.Email, "sprk_regardingproject", new EntityReference(project.Item1, project.Item2));
        if (pair == "a type and no record")
            world.Set(project.Item1, project.Item2, "sprk_regardingrecordtype", new EntityReference("sprk_recordtype_ref", Guid.NewGuid()));
        else if (pair != "neither")
            SetPair(world, project, World.Matter, SeedMatter(world, pair.EndsWith("Restricted", StringComparison.Ordinal) ? InheritedAccessPermission.Restricted : null));

        await ShouldAnswerAsync(world, isOrdinary);
    }

    [Fact(DisplayName = "A document filed under a record that does not exist: the door cannot tell now, which is not a no")]
    public async Task ADocumentUnderAMissingRecord()
    {
        var world = new World();
        world.Set(IntakeRunStore.DocumentEntity, World.FirstDocument, "sprk_matter", new EntityReference("sprk_matter", Guid.NewGuid()));

        var ask = () => Door(world).MayBeAcceptedAsync(World.Email, [World.FirstDocument], CancellationToken.None);

        await ask.Should().ThrowAsync<IntakeMailUnfinishedException>();
    }

    public enum Place
    {
        TheEmail,
        ADocumentsEvent,
        ACandidate,
    }

    private static readonly Guid Event = Guid.Parse("04100000-0000-4000-8000-0000000000e5");
    private static readonly Guid Request = IntakeRunTestBed.RequestId;

    public static TheoryData<Place, int?, string, bool?> PairsOfARecord()
    {
        var data = new TheoryData<Place, int?, string, bool?>();
        foreach (var place in Enum.GetValues<Place>())
        {
            foreach (int? level in new int?[] { null, InheritedAccessPermission.Limited, InheritedAccessPermission.Restricted })
                data.Add(place, level, "alone", null);
            data.Add(place, null, "repeats a lookup", true);
            data.Add(place, InheritedAccessPermission.Restricted, "repeats a lookup", false);
        }

        return data;
    }

    [Theory(DisplayName = "A record whose regarding pair alone names a matter: not known. A pair that repeats a lookup changes nothing")]
    [MemberData(nameof(PairsOfARecord))]
    public async Task APair(Place place, int? matterLevel, string pair, bool? isOrdinary)
    {
        var world = new World();
        var matter = SeedMatter(world, matterLevel);
        var row = Put(world, place);
        SetPair(world, row, World.Matter, matter);
        if (pair != "alone")
            world.Set(row.Table, row.Id, "sprk_regardingmatter", new EntityReference(World.Matter, matter));

        await ShouldAnswerAsync(world, isOrdinary);
    }

    [Theory(DisplayName = "The regarding pair of a request is read: the level of the matter it names decides")]
    [InlineData(null, true)]
    [InlineData(InheritedAccessPermission.Restricted, false)]
    public async Task ThePairOfARequest(int? matterLevel, bool isOrdinary)
    {
        var world = new World();
        SetPair(world, (IntakeRunStore.RequestEntity, Request), World.Matter, SeedMatter(world, matterLevel));
        world.Set(IntakeRunStore.DocumentEntity, World.FirstDocument, "sprk_relatedservicerequest", new EntityReference(IntakeRunStore.RequestEntity, Request));

        await ShouldAnswerAsync(world, isOrdinary);
    }

    [Theory(DisplayName = "A request that a record on the way names is asked about too")]
    [InlineData(Place.ADocumentsEvent, "nothing", true)]
    [InlineData(Place.ADocumentsEvent, "the request is Restricted", false)]
    [InlineData(Place.ADocumentsEvent, "the request does not exist", null)]
    [InlineData(Place.ACandidate, "nothing", true)]
    [InlineData(Place.ACandidate, "the request is Restricted", false)]
    [InlineData(Place.TheEmail, "nothing", true)]
    [InlineData(Place.TheEmail, "the request is Restricted", false)]
    public async Task ARequestOnTheWay(Place place, string shape, bool? isOrdinary)
    {
        // The container rules pass a request that names only the matter of the record that names it.
        var world = new World();
        var matter = SeedMatter(world, null);
        var request = shape == "the request does not exist" ? Guid.NewGuid() : Request;
        var row = Put(world, place);
        world.Set(row.Table, row.Id, "sprk_regardingmatter", new EntityReference(World.Matter, matter));
        world.Set(row.Table, row.Id, "sprk_regardingservicerequest", new EntityReference(IntakeRunStore.RequestEntity, request));
        world.Set(IntakeRunStore.RequestEntity, Request, "sprk_regardingmatter", new EntityReference(World.Matter, matter));
        if (shape == "the request is Restricted")
            world.Set(IntakeRunStore.RequestEntity, Request, InheritedAccessPermission.Column, new OptionSetValue(InheritedAccessPermission.Restricted));

        await ShouldAnswerAsync(world, isOrdinary);
    }

    [Theory(DisplayName = "A reply filed on its own request passes; a pair of that request that names an unread record, or holds only one of its halves, stops it")]
    [InlineData("nothing", true)]
    [InlineData("a type without a record", false)]
    [InlineData("a record without a type", false)]
    public async Task AReplyOnItsRequest(string pair, bool mayCopy)
    {
        var world = new World();
        world.Set(World.Communication, World.Email, "sprk_regardingservicerequest", new EntityReference(IntakeRunStore.RequestEntity, Request));
        world.Set(World.Communication, World.Email, "sprk_regardingrecordid", Request.ToString("D"));
        if (pair == "a type without a record")
            world.Set(IntakeRunStore.RequestEntity, Request, "sprk_regardingrecordtype", new EntityReference("sprk_recordtype_ref", Guid.NewGuid()));
        if (pair == "a record without a type")
            world.Set(IntakeRunStore.RequestEntity, Request, "sprk_regardingrecordid", SeedMatter(world, null).ToString("D"));

        (await Door(world).MayStillRunAsync(World.Email, Request, CancellationToken.None)).Should().Be(mayCopy);
    }

    [Theory(DisplayName = "Accept refuses a type without a record and a Restricted record alike, whichever is asked first")]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ARestrictedDocumentBesideABrokenOne(bool isBrokenFirst)
    {
        var world = new World();
        var broken = Put(world, Place.ADocumentsEvent);
        world.Set(broken.Table, broken.Id, "sprk_regardingrecordtype", new EntityReference("sprk_recordtype_ref", Guid.NewGuid()));
        world.Set(IntakeRunStore.DocumentEntity, World.SecondDocument, "sprk_matter",
            new EntityReference(World.Matter, SeedMatter(world, InheritedAccessPermission.Restricted)));
        Guid[] documents = isBrokenFirst ? [World.FirstDocument, World.SecondDocument] : [World.SecondDocument, World.FirstDocument];

        (await Door(world).MayBeAcceptedAsync(World.Email, documents, CancellationToken.None)).Should().BeFalse();
    }

    [Fact(DisplayName = "A read of the filing that fails: the door cannot tell now, which is not a no")]
    public async Task AFailedRead()
    {
        var world = new World();
        world.Set(World.Communication, World.Email, "sprk_regardingmatter", new EntityReference(World.Matter, SeedMatter(world, null)));
        CoreAncestorResolver.EntityColumnProbe down = (table, ct) => table == World.Matter ? throw new TimeoutException("down") : Columns(table, ct);

        var ask = () => Door(world, down).MayBeAcceptedAsync(World.Email, [], CancellationToken.None);

        (await ask.Should().ThrowAsync<IntakeMailUnfinishedException>()).Which.Outcome.Should().Be(IntakeSubmitOutcome.ContainerRefused);
    }

    [Theory(DisplayName = "A document whose columns the application is not proven to read: neither taken nor refused for good; taken once it is proven")]
    [InlineData("sprk_accesspermission")]
    [InlineData("sprk_parentdocument")]
    public async Task ADocumentWithoutAProof(string column)
    {
        var world = new World();
        var isAdministrator = false;
        world.Dataverse.Mock.Setup(d => d.GetColumnMetadataAsync(IntakeRunStore.DocumentEntity, It.IsAny<CancellationToken>()))
            .ReturnsAsync(UnsecuredFilingColumns.With(new Dictionary<string, ColumnMetadata> { [column] = new(column, "Lookup", true, true, null) }));
        world.Dataverse.Mock.Setup(d => d.RetrieveMultipleAsync(
                It.Is<QueryExpression>(q => q.Criteria.Conditions.Any(c => c.Operator == ConditionOperator.EqualUserId)), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new EntityCollection([new Entity("systemuser", Guid.NewGuid())]));
        world.Dataverse.Mock.Setup(d => d.RetrieveMultipleAsync(It.Is<QueryExpression>(q => q.EntityName == "fieldpermission"), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new EntityCollection());
        world.Dataverse.Mock.Setup(d => d.RetrieveMultipleAsync(It.Is<QueryExpression>(q => q.EntityName == "role"), It.IsAny<CancellationToken>()))
            .ReturnsAsync(() => new EntityCollection(isAdministrator ? [new Entity("role", Guid.NewGuid())] : []));
        var ask = () => Door(world).MayBeAcceptedAsync(World.Email, [World.FirstDocument], CancellationToken.None);

        await ask.Should().ThrowAsync<IntakeMailUnfinishedException>();

        isAdministrator = true;
        (await ask()).Should().BeTrue();
    }

    [Fact(DisplayName = "A work assignment made from the email names the email back: the email has been read, so nothing is unread")]
    public async Task ARecordThatNamesTheEmailBack()
    {
        var world = new World();
        var assignment = Guid.NewGuid();
        world.Dataverse.Seed(new Entity("sprk_workassignment", assignment)
        {
            ["sprk_issecure"] = false,
            ["sprk_regardingcommunication"] = new EntityReference(World.Communication, World.Email),
        });
        world.Intake.Registry.Setup(r => r.ClassifyEntityAsync("sprk_workassignment", It.IsAny<CancellationToken>())).ReturnsAsync(EntitySecurability.Securable);
        world.Set(World.Communication, World.Email, "sprk_regardingworkassignment", new EntityReference("sprk_workassignment", assignment));

        await ShouldAnswerAsync(world, true);
    }

    [Fact(DisplayName = "An email filed under a matter, with a thread of that matter and a person in its pair, is ordinary")]
    public async Task AnOrdinaryEmail()
    {
        var world = new World();
        var matter = SeedMatter(world, InheritedAccessPermission.Limited);
        var (thread, person) = (Guid.NewGuid(), Guid.NewGuid());
        world.Dataverse.Seed(new Entity("sprk_communicationthread", thread) { ["sprk_regardingmatter"] = new EntityReference(World.Matter, matter) });
        world.Set(World.Communication, World.Email, "sprk_communicationthread", new EntityReference("sprk_communicationthread", thread));
        world.Set(World.Communication, World.Email, "sprk_regardingmatter", new EntityReference(World.Matter, matter));
        world.Set(World.Communication, World.Email, "sprk_regardingperson", new EntityReference("contact", person));
        world.Set(World.Communication, World.Email, "sprk_regardingrecordid", person.ToString("D"));

        await ShouldAnswerAsync(world, true);
    }

    [Theory(DisplayName = "An email that is filed nowhere, in the default thread the thread resolver makes for its owner")]
    [InlineData("the type names a user", true)]
    [InlineData("the type names a user, a lookup names a Restricted matter", false)]
    [InlineData("the type names a user, the thread is Limited", true)]
    [InlineData("the type names a user, the thread is Restricted", false)]
    [InlineData("the type row does not exist", null)]
    [InlineData("the type names a matter", null)]
    [InlineData("as it is made", true)]
    [InlineData("as it is made, its owner is a disabled user", true)]
    [InlineData("as it is made, no user has its owner's id", null)]
    [InlineData("as it is made, users cannot be read", null)]
    [InlineData("as it is made, a lookup names a Restricted matter", false)]
    [InlineData("as it is made, the thread is Limited", true)]
    [InlineData("as it is made, the thread is Restricted", false)]
    public async Task TheDefaultThreadOfAnUnfiledEmail(string shape, bool? isOrdinary)
    {
        var world = new World();
        var owner = shape.EndsWith("no user has its owner's id", StringComparison.Ordinal) ? Guid.NewGuid() : World.Alex.SystemUserId;
        world.Set(World.Communication, World.Email, "ownerid", new EntityReference("systemuser", owner));
        world.Dataverse.Mock.Setup(d => d.CreateAsync(It.Is<Entity>(e => e.LogicalName == "sprk_communicationthread"), It.IsAny<CancellationToken>()))
            .ReturnsAsync((Entity created, CancellationToken _) =>
            {
                created.Id = Guid.NewGuid();
                world.Dataverse.Seed(created);
                return created.Id;
            });
        await new ThreadResolver([new NoThreadOfItsOwn()], world.Dataverse.Object, world.Intake.Owners.Object, NullLogger<ThreadResolver>.Instance)
            .ResolveAndAssignAsync(new ThreadResolutionRequest
            {
                CommunicationId = World.Email,
                ChannelType = CommunicationType.Email,
                Direction = CommunicationDirection.Incoming,
                Message = new NormalizedMessage { Direction = CommunicationDirection.Incoming },
            }, CancellationToken.None);
        var thread = world.Dataverse.All("sprk_communicationthread").Should().ContainSingle().Subject;
        thread.GetAttributeValue<string>("sprk_regardingrecordid").Should().Be(owner.ToString("D"));
        thread.Contains("sprk_regardingrecordtype_ref").Should().BeFalse();
        world.Dataverse.Get(World.Communication, World.Email).GetAttributeValue<EntityReference>("sprk_communicationthread").Id.Should().Be(thread.Id);

        if (shape.EndsWith("a disabled user", StringComparison.Ordinal))
            world.Set("systemuser", owner, "isdisabled", true);
        if (shape.EndsWith("users cannot be read", StringComparison.Ordinal))
            world.Unlisted("systemuser");
        if (!shape.StartsWith("as it is made", StringComparison.Ordinal))
        {
            var type = Guid.NewGuid();
            if (shape != "the type row does not exist")
                world.Dataverse.Seed(new Entity("sprk_recordtype_ref", type) { ["sprk_recordlogicalname"] = shape == "the type names a matter" ? World.Matter : "systemuser" });
            world.Set("sprk_communicationthread", thread.Id, "sprk_regardingrecordtype_ref", new EntityReference("sprk_recordtype_ref", type));
        }

        if (shape.EndsWith("a Restricted matter", StringComparison.Ordinal))
            world.Set("sprk_communicationthread", thread.Id, "sprk_regardingmatter", new EntityReference(World.Matter, World.RestrictedMatter));
        if (shape.Contains("the thread is", StringComparison.Ordinal))
            world.Set("sprk_communicationthread", thread.Id, InheritedAccessPermission.Column, new OptionSetValue(
                shape.EndsWith("Limited", StringComparison.Ordinal) ? InheritedAccessPermission.Limited : InheritedAccessPermission.Restricted));

        await ShouldAnswerAsync(world, isOrdinary);
    }

    private sealed class NoThreadOfItsOwn : IThreadKeyStrategy
    {
        public CommunicationType SupportedType => CommunicationType.Email;

        public Task<ThreadKeyResolution> ResolveAsync(ThreadResolutionRequest request, CancellationToken ct) => Task.FromResult(ThreadKeyResolution.Skip);

        public Task OnThreadCreatedAsync(Guid threadId, ThreadResolutionRequest request, CancellationToken ct) => Task.CompletedTask;
    }

    [Fact(DisplayName = "A document of a request whose pair names a contact is ordinary")]
    public async Task ARequestWhosePairNamesAContact()
    {
        var world = new World();
        SetPair(world, (IntakeRunStore.RequestEntity, Request), "contact", Guid.NewGuid());
        world.Set(IntakeRunStore.DocumentEntity, World.FirstDocument, "sprk_relatedservicerequest", new EntityReference(IntakeRunStore.RequestEntity, Request));

        await ShouldAnswerAsync(world, true);
    }

    /// <summary>The door's answer for the email with its first document; null: it cannot be told now.</summary>
    private static async Task ShouldAnswerAsync(World world, bool? isOrdinary)
    {
        var ask = () => Door(world).MayBeAcceptedAsync(World.Email, [World.FirstDocument], CancellationToken.None);
        if (isOrdinary is { } expected)
            (await ask()).Should().Be(expected);
        else
            (await ask.Should().ThrowAsync<IntakeMailUnfinishedException>()).Which.Outcome.Should().Be(IntakeSubmitOutcome.ContainerRefused);
    }

    /// <summary>The record the case is about: the email itself, or an event the document is filed under or the email may belong to.</summary>
    private static (string Table, Guid Id) Put(World world, Place place)
    {
        if (place == Place.TheEmail)
            return (World.Communication, World.Email);

        world.Dataverse.Seed(new Entity("sprk_event", Event));
        if (place == Place.ADocumentsEvent)
            world.Set(IntakeRunStore.DocumentEntity, World.FirstDocument, "sprk_relatedevent", new EntityReference("sprk_event", Event));
        else
            world.Set(World.Communication, World.Email, "sprk_associationprovenance", IntakeMailboxStepTests.Trail(candidates: ("sprk_regardingevent", "sprk_event", Event)));
        return ("sprk_event", Event);
    }

    private static Guid SeedMatter(World world, int? level)
    {
        var matter = new Entity(World.Matter, Guid.NewGuid()) { ["sprk_issecure"] = false };
        if (level is { } value)
            matter[InheritedAccessPermission.Column] = new OptionSetValue(value);
        world.Dataverse.Seed(matter);
        return matter.Id;
    }

    private static void SetPair(World world, (string Table, Guid Id) row, string namedTable, Guid named)
    {
        var type = Guid.NewGuid();
        world.Dataverse.Seed(new Entity("sprk_recordtype_ref", type) { ["sprk_recordlogicalname"] = namedTable });
        world.Set(row.Table, row.Id, "sprk_regardingrecordid", named.ToString("D"));
        world.Set(row.Table, row.Id, "sprk_regardingrecordtype", new EntityReference("sprk_recordtype_ref", type));
    }

    private static readonly CoreAncestorResolver.EntityColumnProbe Columns = SecureChildShareWorld.ColumnProbe();

    internal static IntakeMailboxStep Door(World world, CoreAncestorResolver.EntityColumnProbe? columns = null)
    {
        var logs = world.Intake.Bed.Logs;
        var records = new RecordContainerResolver(world.Intake.Registry.Object, world.Dataverse.Object, logs.CreateLogger<RecordContainerResolver>());
        return new IntakeMailboxStep(
            world.Intake.Service(), world.Dataverse.Object,
            new CommunicationContainerResolver(records, world.Intake.Registry.Object, logs.CreateLogger<CommunicationContainerResolver>()),
            records, columns ?? Columns, world.Intake.Bed.Options, world.Intake.Bed.Time, logs.CreateLogger<IntakeMailboxStep>());
    }
}
