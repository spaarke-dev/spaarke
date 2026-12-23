using System.Security.Claims;
using FluentAssertions;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Caching.Distributed;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Xrm.Sdk;
using Moq;
using Spaarke.Dataverse;
using Sprk.Bff.Api.Configuration;
using Sprk.Bff.Api.Models.Office;
using Sprk.Bff.Api.Services.Communication;
using Sprk.Bff.Api.Services.Communication.Channels;
using Sprk.Bff.Api.Services.Communication.Engine;
using Sprk.Bff.Api.Services.Communication.Engine.Rungs;
using Sprk.Bff.Api.Services.Communication.Models;
using Sprk.Bff.Api.Tests.DataMutation.ExternalAccess;
using Sprk.Bff.Api.Tests.Services.Communication;
using Xunit;

namespace Sprk.Bff.Api.Tests.Integration.DataMutation.RecordOwnership;

/// <summary>
/// GitHub #4331 — a message that JOINS a record thread is re-filed under the thread's record
/// (<c>ThreadResolver.JoinThreadAsync</c>, S6 / #2091), but the join does not refresh the message's inherited Access Permission
/// (<c>sprk_accesspermission</c>) as the other re-file writers do (<c>CoreAncestorResolver.RefreshInheritedAccessPermissionAsync</c>:
/// <c>ChildRecordEndpoints</c>' re-file, <c>RecordCreationService</c>, <c>EmailDocumentFilingMirror</c>). A Standard message that
/// joins a Restricted matter's thread keeps Standard until the secure-child reconcile job runs.
/// </summary>
/// <remarks>
/// <para>Same world as <see cref="ThreadJoin_IntoASecureMattersThread_RunsEveryStepAfterARefile_ButTheThreadReconcile"/> (the REAL
/// resolver and the REAL reconciler over <see cref="ShareWorld"/>), with one more matter: <see cref="LeveledMatter"/>, an ordinary
/// (not Secure) matter that carries an Access Permission, and a thread anchored to it. The message stays filed under
/// <see cref="OrdinaryMatter"/> (Standard), so its parents after the join are that matter and the thread, and what they give is the
/// most restrictive of the two.</para>
/// <para>Three entry points reach the join: <c>ThreadResolver.ResolveAndAssignAsync</c> (the resolver itself, the mailbox and
/// the capture's route), <c>CommunicationService.SendAsync</c> with <c>ThreadId</c> (respond into a thread; a Message is the non-email
/// type that route sends) and <c>EmailUploadCaptureService.CaptureAsync</c> (an email, the only type that path handles).
/// The controls (a Standard matter) pass today and must keep passing: the join must not tighten a message that nothing tightens.</para>
/// <para>No test here asserts anything about a message that was narrowed by hand (owner ruling on #4311).</para>
/// </remarks>
public sealed partial class SecureChildOwnershipAiToolTests
{
    /// <summary>An ordinary matter (not Secure) whose Access Permission a test sets: the matter the joined thread is anchored to.</summary>
    private static readonly Guid LeveledMatter = Guid.Parse("a4331000-0000-4000-8000-0000000000a1");

    private const string AccessPermissionColumn = "sprk_accesspermission";
    private const int StandardLevel = 100000000;
    private const int RestrictedLevel = 100000002;

    /// <summary>
    /// The joining message (Standard, filed under the Standard <see cref="OrdinaryMatter"/>) and a thread anchored to
    /// <see cref="LeveledMatter"/>, which holds <paramref name="matterLevel"/>.
    /// </summary>
    private void AStandardMessage_AndAThreadOfAMatterAt(int matterLevel)
    {
        _world.WithOrdinaryRoot("sprk_matter", LeveledMatter);
        ShareWorld.OrdinaryRoot("sprk_matter", LeveledMatter);
        ShareWorld.Set("sprk_matter", LeveledMatter, AccessPermissionColumn, new OptionSetValue(matterLevel));
        AMessageFiledUnderTheOrdinaryMatter_AndAThreadOf(LeveledMatter);
        ShareWorld.Set("sprk_matter", OrdinaryMatter, AccessPermissionColumn, new OptionSetValue(StandardLevel));
        ShareWorld.Set("sprk_communication", JoiningMessage, AccessPermissionColumn, new OptionSetValue(StandardLevel));
    }

    private int? JoiningMessageAccessPermission() =>
        ShareWorld.ValueOf<OptionSetValue>("sprk_communication", JoiningMessage, AccessPermissionColumn)?.Value;

    /// <summary>
    /// The host's scope for the step after a join: the reconciler (as <see cref="StepScopes"/>), and the core-ancestor resolver
    /// and restamper the host registers, over the same world — so a refresh wired through any of them lands here.
    /// </summary>
    private IServiceScopeFactory StepScopesWithTheAncestorServices() =>
        new ServiceCollection()
            .AddScoped(_ => Children(_stepThreads.Object))
            .AddScoped(_ => SecureChildShareWorld.CoreAncestorsOver(() => ShareWorld))
            .AddScoped(_ => SecureChildShareWorld.RestamperOver(() => ShareWorld))
            .BuildServiceProvider(new ServiceProviderOptions { ValidateScopes = true })
            .GetRequiredService<IServiceScopeFactory>();

    // ── ThreadResolver (the join itself) ─────────────────────────────────────────────────────────────────────────

    [Fact(DisplayName = "#4331: a Standard message JOINING a Restricted matter's thread (ThreadResolver) ends with inherited Access Permission Restricted")]
    public async Task ThreadJoin_IntoARestrictedMattersThread_RefreshesTheMessagesInheritedAccessPermission_4331()
    {
        AStandardMessage_AndAThreadOfAMatterAt(RestrictedLevel);

        var assignment = await JoiningResolver(StepScopesWithTheAncestorServices()).ResolveAndAssignAsync(JoinRequest(), CancellationToken.None);

        assignment.Should().Be(ThreadAssignment.Anchored(JoinedThread, "sprk_matter", LeveledMatter), "the join landed: the message is in the thread");
        _threadStamps.Should().ContainSingle("the join wrote the thread lookup");
        var inheritedAccessPermission = JoiningMessageAccessPermission();
        inheritedAccessPermission.Should().Be(RestrictedLevel,
            "the join filed the message under a Restricted matter's thread, so its inherited Access Permission must be refreshed to Restricted in the same step; " +
            "today it keeps Standard until the secure-child reconcile job runs");
    }

    [Fact(DisplayName = "#4331 control: a Standard message joining a STANDARD matter's thread stays Standard (the join does not tighten it)")]
    public async Task ThreadJoin_IntoAStandardMattersThread_LeavesTheMessageStandard_4331()
    {
        AStandardMessage_AndAThreadOfAMatterAt(StandardLevel);

        var assignment = await JoiningResolver(StepScopesWithTheAncestorServices()).ResolveAndAssignAsync(JoinRequest(), CancellationToken.None);

        assignment.Should().Be(ThreadAssignment.Anchored(JoinedThread, "sprk_matter", LeveledMatter));
        _threadStamps.Should().ContainSingle();
        var inheritedAccessPermission = JoiningMessageAccessPermission();
        inheritedAccessPermission.Should().Be(StandardLevel, "nothing above the message is Restricted");
    }

    // ── CommunicationService: respond into a thread (a non-email Message) ─────────────────────────────────────────

    [Fact(DisplayName = "#4331: a non-email Message sent into a Restricted matter's thread (CommunicationService, ThreadId) ends with inherited Access Permission Restricted")]
    public async Task RespondIntoThread_AMessageJoiningARestrictedMattersThread_EndsRestricted_4331()
    {
        AStandardMessage_AndAThreadOfAMatterAt(RestrictedLevel);

        var response = await SendingMessages(StepScopesWithTheAncestorServices()).SendAsync(
            MessageIntoTheThread(), SignedInCaller(), CancellationToken.None);

        response.CommunicationId.Should().Be(JoiningMessage);
        _threadStamps.Should().ContainSingle("the respond path joined the message to the thread (one thread-lookup write)");
        var inheritedAccessPermission = JoiningMessageAccessPermission();
        inheritedAccessPermission.Should().Be(RestrictedLevel,
            "respond-into-thread joins the message to a Restricted matter's thread, so its inherited Access Permission must be refreshed to Restricted; " +
            "today it keeps Standard until the secure-child reconcile job runs");
    }

    [Fact(DisplayName = "#4331 control: a non-email Message sent into a STANDARD matter's thread stays Standard")]
    public async Task RespondIntoThread_AMessageJoiningAStandardMattersThread_StaysStandard_4331()
    {
        AStandardMessage_AndAThreadOfAMatterAt(StandardLevel);

        var response = await SendingMessages(StepScopesWithTheAncestorServices()).SendAsync(
            MessageIntoTheThread(), SignedInCaller(), CancellationToken.None);

        response.CommunicationId.Should().Be(JoiningMessage);
        _threadStamps.Should().ContainSingle();
        var inheritedAccessPermission = JoiningMessageAccessPermission();
        inheritedAccessPermission.Should().Be(StandardLevel, "nothing above the message is Restricted");
    }

    // ── EmailUploadCaptureService (the Outlook "Save to Spaarke" capture: an email) ───────────────────────────────

    [Fact(DisplayName = "#4331: an email captured by the upload path that joins a Restricted matter's thread ends with inherited Access Permission Restricted")]
    public async Task UploadCapture_AnEmailJoiningARestrictedMattersThread_EndsRestricted_4331()
    {
        AStandardMessage_AndAThreadOfAMatterAt(RestrictedLevel);

        var captured = await UploadCaptureOverTheJoiningResolver(StepScopesWithTheAncestorServices())
            .CaptureAsync(EmailSave(), userId: null, CancellationToken.None);

        captured.Should().Be(JoiningMessage);
        _threadStamps.Should().ContainSingle("the capture joined the email to the thread its conversation key found");
        var inheritedAccessPermission = JoiningMessageAccessPermission();
        inheritedAccessPermission.Should().Be(RestrictedLevel,
            "the capture joins the email to a Restricted matter's thread, so its inherited Access Permission must be refreshed to Restricted; " +
            "today it keeps Standard until the secure-child reconcile job runs");
    }

    [Fact(DisplayName = "#4331 control: an email captured by the upload path that joins a STANDARD matter's thread stays Standard")]
    public async Task UploadCapture_AnEmailJoiningAStandardMattersThread_StaysStandard_4331()
    {
        AStandardMessage_AndAThreadOfAMatterAt(StandardLevel);

        var captured = await UploadCaptureOverTheJoiningResolver(StepScopesWithTheAncestorServices())
            .CaptureAsync(EmailSave(), userId: null, CancellationToken.None);

        captured.Should().Be(JoiningMessage);
        _threadStamps.Should().ContainSingle();
        var inheritedAccessPermission = JoiningMessageAccessPermission();
        inheritedAccessPermission.Should().Be(StandardLevel, "nothing above the email is Restricted");
    }

    // ── compositions ──────────────────────────────────────────────────────────────────────────────────────────────

    /// <summary>
    /// A Message sent into <see cref="JoinedThread"/>, filed (by its own association) to the Standard <see cref="OrdinaryMatter"/>:
    /// the thread's matter is therefore not what the message was created under, and the join is what adds it.
    /// </summary>
    private static SendCommunicationRequest MessageIntoTheThread() => new()
    {
        To = new[] { "recipient@contoso.com" },
        Subject = "Re: filing",
        Body = "hello there",
        BodyFormat = BodyFormat.HTML,
        CommunicationType = CommunicationType.Message,
        ThreadId = JoinedThread,
        Associations = new[] { new CommunicationAssociation { EntityType = "sprk_matter", EntityId = OrdinaryMatter, EntityName = "Matter" } },
        CorrelationId = "corr-4331",
    };

    private HttpContext SignedInCaller() => new DefaultHttpContext
    {
        User = new ClaimsPrincipal(new ClaimsIdentity(
            new[] { new Claim("oid", CallerOid.ToString()), new Claim("preferred_username", "user@contoso.com") }, "test")),
    };

    /// <summary>The outbound Message send (Spaarke-native: nothing is transmitted), whose ThreadId joins <see cref="JoinedThread"/>.</summary>
    private CommunicationService SendingMessages(IServiceScopeFactory scopes)
    {
        const string mailbox = "noreply@contoso.com";
        var options = new CommunicationOptions
        {
            ApprovedSenders = new[] { new ApprovedSenderConfig { Email = mailbox, DisplayName = "Contoso", IsDefault = true } },
            DefaultMailbox = mailbox,
        };
        var validator = new ApprovedSenderValidator(
            Microsoft.Extensions.Options.Options.Create(options), null!, Mock.Of<IDistributedCache>(), Mock.Of<ILogger<ApprovedSenderValidator>>());
        var dispatcher = new CommunicationChannelDispatcher(
            new ICommunicationChannelSender[] { new SentMessage() }, Array.Empty<ICommunicationArchiver>());
        var communications = new Mock<ICommunicationDataverseService>();
        communications
            .Setup(c => c.QuerySystemUserByAzureAdOidAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(Caller);
        return new CommunicationService(
            dispatcher, validator, communications.Object, JoinRows().Object, Mock.Of<IDocumentDataverseService>(),
            null!, null!, Mock.Of<ICommunicationEnrichmentService>(), Microsoft.Extensions.Options.Options.Create(options),
            SecureChildShareWorld.CoreAncestorsOver(() => ShareWorld), _world.Resolver(), Mock.Of<ILogger<CommunicationService>>(),
            threadResolver: new Mock<IThreadResolver>(MockBehavior.Strict).Object, scopeFactory: scopes);
    }

    /// <summary>Spaarke's Message channel sender: transmits nothing and answers success.</summary>
    private sealed class SentMessage : ICommunicationChannelSender
    {
        public CommunicationType SupportedType => CommunicationType.Message;

        public Task<ChannelSendResult> SendAsync(ChannelSendRequest request, CancellationToken cancellationToken = default) =>
            Task.FromResult(new ChannelSendResult { FromAddress = request.FromAddress });
    }

    /// <summary>
    /// The upload capture whose thread seam is the REAL resolver over this world (<see cref="JoiningResolver"/>: its conversation key
    /// finds <see cref="JoinedThread"/>); the create answers <see cref="JoiningMessage"/>, the row this world holds.
    /// </summary>
    private EmailUploadCaptureService UploadCaptureOverTheJoiningResolver(IServiceScopeFactory scopes)
    {
        var dv = new Mock<IDataverseService>();
        dv.Setup(d => d.CreateCommunicationRaceProofAsync(It.IsAny<Entity>(), It.IsAny<string?>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((JoiningMessage, false));
        var associations = new IncomingAssociationResolver(
            new IAssociationRung[]
            {
                new ExplicitReferenceRung(dv.Object),
                new ThreadContinuityRung(dv.Object),
                new ParticipantCorrelationRung(dv.Object),
            },
            dv.Object, dv.Object,
            AssociationTestSupport.Mapper(),
            Sprk.Bff.Api.Tests.TestInfrastructure.CoreAncestorResolverFixtures.Inert(),
            new Sprk.Bff.Api.Tests.TestInfrastructure.RecordOwnershipResolverDouble(),
            NullLogger<IncomingAssociationResolver>.Instance);
        return new EmailUploadCaptureService(
            dv.Object, associations, Sprk.Bff.Api.Tests.TestInfrastructure.EmailCaptureEnrichmentQueue.Accepting(),
            Sprk.Bff.Api.Tests.TestInfrastructure.EmailCaptureEnrichmentQueue.NoScope,
            new Sprk.Bff.Api.Tests.TestInfrastructure.RecordOwnershipResolverDouble(),
            NullLogger<EmailUploadCaptureService>.Instance,
            JoiningResolver(scopes), directThreadAccess: null, genericEntityService: null);
    }

    private static SaveRequest EmailSave() => new()
    {
        ContentType = SaveContentType.Email,
        Email = new EmailMetadata
        {
            Subject = "Re: filing",
            SenderEmail = "jane@external.com",
            InternetMessageId = "<m4331@x.com>",
            Body = "Please file this.",
            IsBodyHtml = false,
        },
    };
}
