// KEEP path classification (ADR-038 §2 + tests/CLAUDE.md):
//   - Category: `data-mutation`
//   - Path:     `tests/integration/data-mutation/RecordOwnership/**`
//   - Justification: spaarkeai-word-add-in-r1 #3880 — a Message's attachments follow it as an email's do: the one classifier
//     calls a Message Attachment a follower, the mirror's gates admit a Message (and only an Email or a Message), the manual
//     backfill lists Message communications, a re-file of the message moves its attachment and is refused with the email route's
//     words, a hand-linked document is never moved, and production composes the materializer with the filing.
//
// The REAL resolver, mirror, restamper and reconciler over EmailFilingMirrorWorld; Dataverse and the caller's rights are the
// only doubles (ADR-038 §4).

using FluentAssertions;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Query;
using Moq;
using Spaarke.Dataverse;
using Sprk.Bff.Api.Infrastructure.DI;
using Sprk.Bff.Api.Services.Communication;
using Sprk.Bff.Api.Services.Communication.Engine;
using Sprk.Bff.Api.Services.Communication.Models;
using Sprk.Bff.Api.Services.Dataverse;
using Xunit;
using static Sprk.Bff.Api.Tests.Integration.DataMutation.RecordOwnership.EmailFilingMirrorWorld;
using static Sprk.Bff.Api.Tests.Integration.DataMutation.RecordOwnership.MessageAttachmentFilingRig;

namespace Sprk.Bff.Api.Tests.Integration.DataMutation.RecordOwnership;

public sealed class MessageAttachmentFilingFollowTests
{
    private const AccessRights ReadAndAppendTo = AccessRights.Read | AccessRights.AppendTo;
    private static readonly Guid OtherAttachment = Guid.Parse("38803880-0000-4000-8000-0000000000a2");
    private static readonly Guid HandLinkedToMessage = Guid.Parse("38803880-0000-4000-8000-0000000000a3");

    private static EntityReference CommunicationRef => new("sprk_communication", CommunicationId);

    // ═════════════════════════════════════════════════════════════════════════════════════════════════════════════
    // The one classifier and the one "has followers" rule
    // ═════════════════════════════════════════════════════════════════════════════════════════════════════════════

    [Fact]
    public void Classifier_AMessageAttachmentLinkedToItsMessage_Follows()
    {
        var document = new Entity("sprk_document", NewAttachment)
        {
            ["sprk_relatedcommunication"] = CommunicationRef,
            ["sprk_sourcetype"] = new OptionSetValue(659490007),
        };

        EmailDocumentClassifier.Classify([document], CommunicationId)[NewAttachment]
            .Should().Be(EmailDocumentClass.EmailAttachment, "659490007 follows its message as an email attachment does");
    }

    [Fact]
    public void Classifier_ADocumentLinkedToTheMessageWithNoSourceType_StaysLinkedOnly()
    {
        var document = new Entity("sprk_document", HandLinkedToMessage) { ["sprk_relatedcommunication"] = CommunicationRef };

        EmailDocumentClassifier.Classify([document], CommunicationId)[HandLinkedToMessage].Should().Be(EmailDocumentClass.LinkedOnly);
    }

    [Theory]
    [InlineData(CommunicationType.Email, true)]
    [InlineData(CommunicationType.Message, true)]
    [InlineData(CommunicationType.TeamsMessage, false)]
    [InlineData(CommunicationType.SMS, false)]
    [InlineData(CommunicationType.Notification, false)]
    public void HasFollowers_IsAnEmailOrAMessage_AndNothingElse(CommunicationType type, bool follows)
    {
        var communication = new Entity("sprk_communication", CommunicationId)
        {
            ["sprk_communicationtype"] = new OptionSetValue((int)type),
            ["sprk_associationstatus"] = new OptionSetValue(AssociationStatusCodes.Resolved),
        };

        EmailDocumentClassifier.HasFollowers(communication).Should().Be(follows);
        EmailDocumentFilingMirror.IsParked(communication).Should().Be(!follows, "a Resolved communication is parked only for its type");
    }

    // ═════════════════════════════════════════════════════════════════════════════════════════════════════════════
    // A re-file of the message moves its attachment; a hand-linked document never moves; a Teams message stays parked
    // ═════════════════════════════════════════════════════════════════════════════════════════════════════════════

    [Fact]
    public async Task MustFire_AReFileOfTheMessage_MovesItsAttachment_AndNotADocumentHandLinkedToIt()
    {
        var rig = new MessageAttachmentFilingRig(thread: GroupThread);
        await rig.Materializer().MaterializeAsync(rig.Send());
        rig.World.Document(HandLinkedToMessage, ("sprk_relatedcommunication", CommunicationRef), ("sprk_matter", MatterRef(OldMatter)));
        var handLinkedVersion = rig.World.Directory.Version("sprk_document", HandLinkedToMessage);

        var answer = await rig.World.RefileAsync(MoveTo(NewMatter, rig.World.Caller(ReadAndAppendTo)));

        answer.IsRefused.Should().BeFalse(answer.Reason);
        Held(rig.World.Row(NewAttachment), "sprk_matter").Should().Be(NewMatter, "the attachment follows its message");
        Held(rig.World.Row(HandLinkedToMessage), "sprk_matter").Should().Be(OldMatter, "a hand-linked document is never moved");
        rig.World.Directory.Version("sprk_document", HandLinkedToMessage).Should().Be(handLinkedVersion);
        rig.World.DocumentWrites.Should().NotContain(w => w.Id == HandLinkedToMessage);
    }

    [Fact]
    public async Task MustNotFire_ATeamsMessagesDocument_StaysParked_OnAReFile()
    {
        var rig = new MessageAttachmentFilingRig(type: CommunicationType.TeamsMessage, thread: GroupThread);
        rig.World.Document(OtherAttachment,
            ("sprk_relatedcommunication", CommunicationRef), MessageAttachmentSource, ("sprk_matter", MatterRef(OldMatter)));

        var answer = await rig.World.RefileAsync(MoveTo(NewMatter, rig.World.Caller(ReadAndAppendTo)));

        answer.IsRefused.Should().BeFalse();
        Held(rig.World.Row(OtherAttachment), "sprk_matter").Should().Be(OldMatter, "a Teams message has no followers");
        rig.World.DocumentWrites.Should().BeEmpty();
    }

    // ═════════════════════════════════════════════════════════════════════════════════════════════════════════════
    // uac-r2: a Message re-file's refusals are the email route's, exactly (they name no communication, record or id)
    // ═════════════════════════════════════════════════════════════════════════════════════════════════════════════

    [Fact]
    public async Task AMessageReFile_IsRefusedWithTheEmailRoutesWords_NamingNoRecordOrId()
    {
        var message = new MessageAttachmentFilingRig(thread: GroupThread);
        message.World.Document(OtherAttachment,
            ("sprk_relatedcommunication", CommunicationRef), MessageAttachmentSource, ("sprk_matter", MatterRef(OldMatter)));
        var email = new MessageAttachmentFilingRig(type: CommunicationType.Email);
        email.World.Document(OtherAttachment,
            ("sprk_relatedcommunication", CommunicationRef), EmailAttachmentSource, ("sprk_matter", MatterRef(OldMatter)));

        var refusedMessage = await message.World.RefileAsync(MoveTo(NewMatter, message.World.Caller(AccessRights.Read)));
        var refusedEmail = await email.World.RefileAsync(MoveTo(NewMatter, email.World.Caller(AccessRights.Read)));

        refusedEmail.IsRefused.Should().BeTrue("control: the email route refuses a caller without AppendTo on the new record");
        refusedMessage.IsRefused.Should().BeTrue();
        refusedMessage.RefusalCode.Should().Be(refusedEmail.RefusalCode);
        refusedMessage.Reason.Should().Be(refusedEmail.Reason).And.Be(EmailDocumentFilingMirror.TargetUnavailableReason);
        foreach (var id in new[] { CommunicationId, NewMatter, OldMatter, OtherAttachment })
            refusedMessage.Reason.Should().NotContain(id.ToString()).And.NotContain(id.ToString("N"));
        Held(message.World.Row(OtherAttachment), "sprk_matter").Should().Be(OldMatter, "nothing was written");
    }

    // ═════════════════════════════════════════════════════════════════════════════════════════════════════════════
    // Production composes the materializer WITH the create-time filing (the optional parameter is never left null)
    // ═════════════════════════════════════════════════════════════════════════════════════════════════════════════

    [Fact]
    public void Production_ComposesTheMaterializer_WithTheModulesFilingMirror()
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddCommunicationModule(new ConfigurationBuilder().Build());

        var mirror = services.Should().ContainSingle(d => d.ServiceType == typeof(EmailDocumentFilingMirror)).Subject;
        mirror.Lifetime.Should().Be(ServiceLifetime.Scoped);
        var materializer = services.Should().ContainSingle(d => d.ServiceType == typeof(MessageAttachmentMaterializer)).Subject;
        materializer.Lifetime.Should().Be(ServiceLifetime.Scoped);
        materializer.ImplementationType.Should().Be(typeof(MessageAttachmentMaterializer),
            "the container builds it, so it injects every optional dependency it has registered (a factory could drop the mirror)");

        // The container's own construction, with the materializer's other dependencies stood in: the mirror is injected.
        var composed = new ServiceCollection();
        composed.AddLogging();
        ((ICollection<ServiceDescriptor>)composed).Add(materializer);
        var instance = (EmailDocumentFilingMirror)System.Runtime.CompilerServices.RuntimeHelpers.GetUninitializedObject(typeof(EmailDocumentFilingMirror));
        composed.AddScoped(_ => instance);
        composed.AddSingleton(Mock.Of<Sprk.Bff.Api.Infrastructure.Graph.ISpeFileOperations>());
        composed.AddSingleton(Mock.Of<IGenericEntityService>());
        composed.AddSingleton(Microsoft.Extensions.Options.Options.Create(new Sprk.Bff.Api.Configuration.CommunicationOptions
        {
            ApprovedSenders = Array.Empty<Sprk.Bff.Api.Configuration.ApprovedSenderConfig>(),
        }));
        composed.AddSingleton(Mock.Of<IRecordOwnershipResolver>());
        composed.AddSingleton(Sprk.Bff.Api.Tests.Services.Communication.SpeScopeFactoryStub.NonSecureContainerResolver());
        using var provider = composed.BuildServiceProvider();
        using var scope = provider.CreateScope();

        var built = scope.ServiceProvider.GetRequiredService<MessageAttachmentMaterializer>();

        typeof(MessageAttachmentMaterializer)
            .GetField("_filingMirror", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!
            .GetValue(built).Should().BeSameAs(instance);
    }
}
