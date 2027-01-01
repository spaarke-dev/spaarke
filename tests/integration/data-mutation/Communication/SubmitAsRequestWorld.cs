using System.Security.Claims;
using FluentAssertions;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Xrm.Sdk;
using Moq;
using Spaarke.Core.Auth;
using Sprk.Bff.Api.Api.Intake;
using Sprk.Bff.Api.Infrastructure.Dataverse;
using Sprk.Bff.Api.Infrastructure.ExternalAccess;
using Sprk.Bff.Api.Models;
using Sprk.Bff.Api.Services.Ai.Context;
using Sprk.Bff.Api.Services.Ai.PublicContracts;
using Sprk.Bff.Api.Services.Communication;
using Sprk.Bff.Api.Services.Communication.Engine;
using Sprk.Bff.Api.Services.Dataverse;
using Sprk.Bff.Api.Services.Identity;
using Sprk.Bff.Api.Services.Intake;
using Sprk.Bff.Api.Tests.DataMutation.ExternalAccess;
using Sprk.Bff.Api.Tests.Integration.DataMutation.Intake;

namespace Sprk.Bff.Api.Tests.Services.Communication;

/// <summary>
/// spaarke-intake-pipeline-r1 task 041: one stored email with two attachment documents and its open "Submit as request" suggestion, and the
/// people who act on it. The REAL proposal service, accept, filing rules, submit service, run starter, run store and container resolver.
/// </summary>
internal sealed class SubmitAsRequestWorld
{
    public const string ReviewLog = "sprk_emailreviewlog";
    public const string Communication = "sprk_communication";
    public const string Attachment = "sprk_communicationattachment";
    public const string Matter = "sprk_matter";
    public const string OfficeMailbox = "office@firm.example";
    public const string Subject = "PRIVATE-SUBJECT-LINE";
    public const string Sender = "private.sender@example.com";
    public const string FirstName = "PRIVATE-first.docx";
    public const string SecondName = "PRIVATE-second.pdf";
    private const string Drive = "b!drive-of-the-email";
    private const string Token = "token-of-the-person";

    public static readonly Guid Email = Guid.Parse("04100000-0000-4000-8000-0000000000e1");
    public static readonly Guid Account = Guid.Parse("04100000-0000-4000-8000-0000000000b1");
    public static readonly Guid FirstDocument = Guid.Parse("04100000-0000-4000-8000-0000000000d1");
    public static readonly Guid SecondDocument = Guid.Parse("04100000-0000-4000-8000-0000000000d2");
    public static readonly Guid SecureMatter = Guid.Parse("04100000-0000-4000-8000-0000000000f1");
    public static readonly Guid RestrictedMatter = Guid.Parse("04100000-0000-4000-8000-0000000000f2");
    public static readonly Guid RequestId = IntakeRequestSubmitService.MailRequestIdFor(Email);
    public static readonly Guid RunId = IntakeRunStore.RunIdFor(RequestId, IntakeMailboxStep.PassFor(Email).PassKey);
    public static readonly Guid Suggestion = SubmitAsRequest.ProposalIdFor(Email);

    public static readonly AuthorizationResult Allowed = new() { IsAllowed = true, ReasonCode = "test.allow", RuleName = "test" };
    public static readonly AuthorizationResult Denied = new() { IsAllowed = false, ReasonCode = "test.deny", RuleName = "test" };

    public sealed record Person(string Oid, Guid SystemUserId, Guid TeamId);

    public static readonly Person Alex = new(IntakeSubmitTestWorld.Oid, IntakeSubmitTestWorld.SystemUserId, IntakeSubmitTestWorld.TeamId);
    public static readonly Person Robin = new("04100000-0000-4000-8000-000000000001", Guid.Parse("04100000-0000-4000-8000-0000000000a2"),
        Guid.Parse("04100000-0000-4000-8000-0000000000a1"));

    public IntakeSubmitTestWorld Intake { get; } = new();
    public InMemoryDataverse Dataverse => Intake.Bed.Dataverse;
    public Mock<IActionSeam> ActionSeam { get; } = new(MockBehavior.Strict);
    public Dictionary<string, CallerPrivilegeAnswer> Privileges { get; } = new(StringComparer.Ordinal);
    public Func<Guid, AuthorizationResult>? DocumentRead { get; set; }
    public bool HasToken { get; set; } = true;
    public TestRecordContainerResolver.DocumentPointerWorld Pointers { get; set; } = new() { RootClaims = drive => drive == Drive };

    /// <summary>Runs once, while the first of the email's files is read (before the request is made).</summary>
    public Func<Task>? DuringTheRead { get; set; }

    /// <summary>Runs once, when the request's owner is asked: the last question before its create.</summary>
    public Func<Task>? BeforeTheRequestIsCreated { get; set; }

    /// <summary>Runs once, when the owner of a decision's row is asked.</summary>
    public Func<Task>? BeforeTheDecisionIsWritten { get; set; }

    public RecordOwnerResolution? RequestOwner { get; set; }
    public RecordOwnerResolution? DecisionOwner { get; set; }
    public Exception? DecisionFault { get; set; }
    public Func<string, Stream?>? Download { get; set; }

    /// <summary>The person is external (task 044).</summary>
    public bool IsExternal { get; set; }

    /// <summary>The stored size SharePoint answers for a file; null: there is no such file (task 044).</summary>
    public Func<string, long?> SizeOf { get; set; } = item => ("BYTES-OF-" + item).Length;

    public SubmitAsRequestWorld(bool on = true)
    {
        if (on)
            Intake.Bed.Options.CurrentValue.Doors[IntakeSubmitEndpoints.DoorName] = true;
        IReadOnlySet<string> roots = new HashSet<string>(StringComparer.Ordinal) { "sprk_project", Matter, "sprk_workassignment" };
        Intake.Registry.Setup(r => r.GetSecurableEntitiesAsync(It.IsAny<CancellationToken>())).ReturnsAsync(roots);
        Intake.Registry.Setup(r => r.GetSecurableContainerOwnersAsync(It.IsAny<CancellationToken>())).ReturnsAsync(roots);
        Intake.Registry.Setup(r => r.ClassifyEntityAsync(Matter, It.IsAny<CancellationToken>())).ReturnsAsync(EntitySecurability.Securable);
        Intake.Owners.Setup(o => o.ResolveOwnerAsync(It.IsAny<RecordOwnershipContext>(), It.IsAny<CancellationToken>()))
            .Returns((RecordOwnershipContext question, CancellationToken _) => OwnerOfAsync(question));
        Intake.Spe.Setup(s => s.DownloadFileAsync(Drive, It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .Returns((string _, string item, CancellationToken _) => ReadFileAsync(item));
        Intake.Spe.Setup(s => s.GetFileMetadataUncachedAsync(Drive, It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((string _, string item, CancellationToken _) => SizeOf(item) is { } size
                ? new FileHandleDto(item, item, null, size, DateTimeOffset.UnixEpoch, DateTimeOffset.UnixEpoch, null, false, null)
                : null);
        Dataverse.Mock.Setup(d => d.CreateAsync(It.Is<Entity>(e => e.LogicalName == ReviewLog && DecisionFault != null), It.IsAny<CancellationToken>()))
            .Returns(() => Task.FromException<Guid>(DecisionFault!));
        foreach (var person in new[] { Alex, Robin })
            Dataverse.Seed(new Entity("systemuser", person.SystemUserId)
            {
                ["azureactivedirectoryobjectid"] = Guid.Parse(person.Oid),
                ["businessunitid"] = new EntityReference("businessunit", IntakeSubmitTestWorld.BusinessUnitId),
                ["domainname"] = "person@firm.example",
                ["isdisabled"] = false,
                ["accessmode"] = new OptionSetValue(0),
            });
        SeedTheEmail();
    }

    private void SeedTheEmail()
    {
        Dataverse.Seed(new Entity(IntakeMailboxStep.MailboxEntity, Account)
        {
            [IntakeMailboxStep.MailboxAddress] = OfficeMailbox,
            [IntakeMailboxStep.IsIntakeMailbox] = false,
        });
        Dataverse.Seed(new Entity(Communication, Email)
        {
            ["sprk_direction"] = new OptionSetValue(100000000),
            ["sprk_subject"] = Subject,
            ["sprk_from"] = Sender,
            ["sprk_hasattachments"] = true,
            [DeliveryContextMerge.DeliveredMailboxesAttribute] = OfficeMailbox,
            ["sprk_associationprovenance"] = IntakeMailboxStepTests.Trail(),
        });
        SeedAttachment(FirstDocument, FirstName);
        SeedAttachment(SecondDocument, SecondName);
        Dataverse.Seed(new Entity(ReviewLog, Suggestion)
        {
            [Communication] = new EntityReference(Communication, Email),
            ["sprk_action"] = new OptionSetValue(100000001),
            ["sprk_targetentity"] = SubmitAsRequest.TargetEntity,
            ["sprk_targetfield"] = SubmitAsRequest.TargetField,
            ["createdon"] = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc),
        });
        Dataverse.Seed(new Entity(Matter, SecureMatter) { ["sprk_issecure"] = true, ["sprk_containerid"] = "b!secure" });
        Dataverse.Seed(new Entity(Matter, RestrictedMatter)
        {
            ["sprk_issecure"] = false,
            ["sprk_accesspermission"] = new OptionSetValue(InheritedAccessPermission.Restricted),
        });
    }

    private async Task<RecordOwnerResolution> OwnerOfAsync(RecordOwnershipContext question)
    {
        Intake.OwnerQuestions.Add(question);
        if (IntakeRunTestBed.ParentsAsked(question).Count == 0)
        {
            await OnceAsync(BeforeTheRequestIsCreated, () => BeforeTheRequestIsCreated = null);
            return RequestOwner ?? RecordOwnerResolution.Owned(question.CallerObjectId?.ToString("D") == Robin.Oid ? Robin.TeamId : Alex.TeamId);
        }

        if (IntakeRunTestBed.ParentsAsked(question).Any(p => p.EntityLogicalName == Communication))
        {
            await OnceAsync(BeforeTheDecisionIsWritten, () => BeforeTheDecisionIsWritten = null);
            return DecisionOwner ?? RecordOwnerResolution.Owned(Alex.TeamId);
        }

        return RecordOwnerResolution.Owned(Alex.TeamId);
    }

    private async Task<Stream?> ReadFileAsync(string item)
    {
        await OnceAsync(DuringTheRead, () => DuringTheRead = null);
        return Download is { } download ? download(item) : new MemoryStream(System.Text.Encoding.UTF8.GetBytes("BYTES-OF-" + item));
    }

    private static async Task OnceAsync(Func<Task>? hook, Action clear)
    {
        if (hook is null)
            return;
        clear();
        await hook();
    }

    /// <summary>A stored document that names no record (task 044).</summary>
    public void SeedDocument(Guid document, string name) =>
        Dataverse.Seed(new Entity(IntakeRunStore.DocumentEntity, document)
        {
            ["statecode"] = new OptionSetValue(0),
            ["sprk_filename"] = name,
            ["sprk_documentname"] = name,
            ["sprk_mimetype"] = "application/octet-stream",
            ["sprk_graphdriveid"] = Drive,
            ["sprk_graphitemid"] = ItemOf(document),
        });

    public void SeedAttachment(Guid document, string name)
    {
        SeedDocument(document, name);
        Set(IntakeRunStore.DocumentEntity, document, CrossPathLink.LinkedCommunicationAttribute, new EntityReference(Communication, Email));
        Dataverse.Seed(new Entity(Attachment, Guid.NewGuid())
        {
            [Communication] = new EntityReference(Communication, Email),
            [IntakeRunStore.DocumentEntity] = new EntityReference(IntakeRunStore.DocumentEntity, document),
        });
    }

    public static string ItemOf(Guid document) => $"item-{document:N}";

    public void Set(string table, Guid id, string column, object? value)
    {
        var row = Dataverse.Get(table, id);
        if (value is null)
            row.Attributes.Remove(column);
        else
            row[column] = value;
        Dataverse.Seed(row);
    }

    public void FileUnder(string table, Guid id, Guid matter) =>
        Set(table, id, table == Communication ? "sprk_regardingmatter" : "sprk_matter", new EntityReference(Matter, matter));

    /// <summary>A read of this row answers a fault.</summary>
    public void Unreadable(string table, Guid id) =>
        Dataverse.Mock.Setup(d => d.RetrieveAsync(table, id, It.IsAny<string[]>(), It.IsAny<CancellationToken>())).ThrowsAsync(new TimeoutException(Subject));

    /// <summary>A query of this table answers a fault.</summary>
    public void Unlisted(string table) =>
        Dataverse.Mock.Setup(d => d.RetrieveMultipleAsync(It.Is<Microsoft.Xrm.Sdk.Query.QueryExpression>(q => q.EntityName == table), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new TimeoutException(Subject));

    public IReadOnlyList<Entity> Requests => Dataverse.All(IntakeRunStore.RequestEntity).Where(r => r.Id != IntakeRunTestBed.RequestId).ToList();

    public IReadOnlyList<Entity> Runs => Dataverse.All(IntakeRunStore.RunEntity);

    /// <summary>The review-log rows beside the suggestion itself.</summary>
    public IReadOnlyList<Entity> Decisions => Dataverse.All(ReviewLog).Where(r => r.Id != Suggestion).ToList();

    public static int ActionOf(Entity row) => row.GetAttributeValue<OptionSetValue>("sprk_action").Value;

    public IntakeMailboxStep Step()
    {
        var records = new RecordContainerResolver(Intake.Registry.Object, Dataverse.Object, Intake.Bed.Logs.CreateLogger<RecordContainerResolver>());
        return new IntakeMailboxStep(
            Intake.Service(), Dataverse.Object,
            new CommunicationContainerResolver(records, Intake.Registry.Object, Intake.Bed.Logs.CreateLogger<CommunicationContainerResolver>()),
            records, SecureChildShareWorld.ColumnProbe(), Intake.Bed.Options, Intake.Bed.Time, Intake.Bed.Logs.CreateLogger<IntakeMailboxStep>());
    }

    public SubmitAsRequestAccept Accept(Person? person = null)
    {
        var acting = person ?? Alex;
        return new SubmitAsRequestAccept(
            new HttpContextAccessor { HttpContext = Http(acting) }, Intake.Bed.Options, Reads(acting), new PrivilegeProbe(this), Dataverse.Object, Intake.Owners.Object,
            Intake.Service(), Step(), Pointers.Build(), Intake.Spe.Object, Intake.Bed.Logs.CreateLogger<SubmitAsRequestAccept>());
    }

    /// <summary>The filing question over the real container rules.</summary>
    public IntakeFilingQuestion Filing()
    {
        var records = new RecordContainerResolver(Intake.Registry.Object, Dataverse.Object, Intake.Bed.Logs.CreateLogger<RecordContainerResolver>());
        return new IntakeFilingQuestion(
            Dataverse.Object,
            new CommunicationContainerResolver(records, Intake.Registry.Object, Intake.Bed.Logs.CreateLogger<CommunicationContainerResolver>()),
            records, SecureChildShareWorld.ColumnProbe(), Intake.Bed.Logs.CreateLogger<IntakeFilingQuestion>());
    }

    /// <summary>The submit of a stored document from Copilot (task 044).</summary>
    public IntakeDocumentSubmit DocumentSubmit(Person? person = null) => new(
        Intake.Bed.Options, Reads(person ?? Alex), new PrivilegeProbe(this), Dataverse.Object, Filing(), Intake.Service(), Pointers.Build(), Intake.Spe.Object,
        Intake.Bed.Logs.CreateLogger<IntakeDocumentSubmit>());

    public Task<IntakeDocumentSubmitResult> SubmitDocumentAsync(Guid document, Guid cardKey, int? type = FrontDoorIntake.NdaRequestType, Person? person = null, string token = Token) =>
        DocumentSubmit(person).SubmitAsync(Http(person ?? Alex), CallerOf(person ?? Alex), token, document, type, cardKey, CancellationToken.None);

    public Task<IntakeDocumentRead> MayReadDocumentAsync(Guid document, Person? person = null) =>
        DocumentSubmit(person).MayReadAsync(Http(person ?? Alex), CallerOf(person ?? Alex), Token, document, CancellationToken.None);

    public static IntakeSubmitCaller CallerOf(Person person) => new(person.Oid, IntakeSubmitTestWorld.TenantOid);

    public DefaultHttpContext Http(Person acting)
    {
        var caller = new Mock<ICallerSystemUserResolver>();
        caller.Setup(c => c.ResolveAsync(It.IsAny<ClaimsPrincipal?>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(CallerSystemUserResolution.Resolved(acting.SystemUserId.ToString("D")));
        var identity = new Mock<ISystemUserIdentityResolver>();
        identity.Setup(i => i.IsExternalAsync(It.IsAny<Guid>(), It.IsAny<CancellationToken>())).ReturnsAsync(IsExternal);
        var http = new DefaultHttpContext
        {
            RequestServices = new ServiceCollection().AddSingleton(caller.Object).AddSingleton(identity.Object).BuildServiceProvider(),
            User = Principal(acting),
        };
        if (HasToken)
            http.Request.Headers.Authorization = "Bearer " + Token;
        return http;
    }

    private IAuthorizationService Reads(Person acting)
    {
        var reads = new Mock<IAuthorizationService>();
        reads.Setup(a => a.AuthorizeAsync(It.IsAny<AuthorizationContext>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((AuthorizationContext question, CancellationToken _) =>
                question.UserId == acting.Oid && question.UserAccessToken == Token && question.Operation == "read"
                    ? DocumentRead?.Invoke(Guid.Parse(question.ResourceId)) ?? Allowed
                    : Denied);
        return reads.Object;
    }

    private static ClaimsPrincipal Principal(Person person) => new(new ClaimsIdentity(
        [new Claim("oid", person.Oid), new Claim("tid", IntakeSubmitTestWorld.TenantOid)], "test"));

    public CommunicationProposalApplyService Proposals(Person? person = null, bool isKnown = true)
    {
        var caller = new Mock<ICallerSystemUserResolver>();
        caller.Setup(c => c.ResolveAsync(It.IsAny<ClaimsPrincipal?>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(isKnown ? CallerSystemUserResolution.Resolved((person ?? Alex).SystemUserId.ToString("D")) : CallerSystemUserResolution.Unresolved("test"));
        return new CommunicationProposalApplyService(
            caller.Object, Dataverse.Object, ActionSeam.Object, new Mock<ICommunicationEnvelopeReader>(MockBehavior.Strict).Object, Intake.Owners.Object,
            Accept(person), Intake.Bed.Logs.CreateLogger<CommunicationProposalApplyService>());
    }

    public Task<ApplyProposalResult> AcceptAsync(Person? person = null, string? value = null) =>
        Proposals(person).ApplyAsync(Suggestion, value is null ? null : new ApplyProposalRequest(value), Principal(person ?? Alex), CancellationToken.None);

    public Task<DismissProposalResult> DismissAsync(Person? person = null) =>
        Proposals(person).DismissAsync(Suggestion, Principal(person ?? Alex), CancellationToken.None);

    /// <summary>Alex's attempt stops while the first file is copied: the request exists, its run does not.</summary>
    public async Task LeaveARequestWithoutARunAsync()
    {
        Intake.UploadFault = _ => new TimeoutException("down");
        (await SubmitAsRequestProposalTests.RefusalOf(() => AcceptAsync(Alex))).StatusCode.Should().Be(503);
        Intake.UploadFault = null;
        Requests.Should().ContainSingle();
        Runs.Should().BeEmpty();
    }

    /// <summary>Alex's attempt stops right after the run's create: the run exists, it is not the current one, and no job was sent.</summary>
    public async Task LeaveARunThatWasNotSentAsync()
    {
        await LeaveARequestWithoutARunAsync();
        (await Intake.Bed.Store.OpenRequestAsync(RequestId, IntakeChannels.Console, CancellationToken.None)).Should().Be(IntakeRequestOpenOutcome.Open);
        await Intake.Bed.Store.CreateRunAsync(
            RequestId, IntakeMailboxStep.PassFor(Email).PassKey, [], Email.ToString("D"), Alex.SystemUserId, CancellationToken.None);
        Intake.RunJobsSent.Should().Be(0);
    }

    /// <summary>What deactivating the request on its form writes.</summary>
    public void EndTheRequest() => Set(IntakeRunStore.RequestEntity, RequestId, "statecode", new OptionSetValue(1));

    private sealed class PrivilegeProbe(SubmitAsRequestWorld world)
        : CallerRecordAccessProbe(new HttpClient(), new ConfigurationBuilder().Build(), NullLogger<CallerRecordAccessProbe>.Instance)
    {
        public override Task<CallerPrivilegeAnswer> CallerPrivilegeAnswerAsync(string? callerBearerToken, string privilegeName, CancellationToken ct = default) =>
            Task.FromResult(callerBearerToken != Token ? CallerPrivilegeAnswer.NotHeld
                : world.Privileges.TryGetValue(privilegeName, out var answer) ? answer : CallerPrivilegeAnswer.Held);
    }
}
