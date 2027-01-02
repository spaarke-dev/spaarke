using FluentAssertions;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Query;
using Moq;
using Spaarke.Dataverse;
using Sprk.Bff.Api.Infrastructure.ExternalAccess;
using Sprk.Bff.Api.Services;
using Sprk.Bff.Api.Services.Ai.Nodes;
using Sprk.Bff.Api.Services.Ai.PublicContracts;
using Sprk.Bff.Api.Services.Communication.Access;
using Sprk.Bff.Api.Services.Dataverse;
using Sprk.Bff.Api.Services.Identity;
using Sprk.Bff.Api.Tests.AccessControl;
using Sprk.Bff.Api.Tests.AccessControl.IdentityBinding;
using Sprk.Bff.Api.Tests.DataMutation.ExternalAccess;
using Sprk.Bff.Api.Tests.TestInfrastructure;
using Xunit;

namespace Sprk.Bff.Api.Tests.Services.Ai.Nodes;

/// <summary>
/// GitHub #1548 (D-98): an appnotification names a record only to a recipient who could read it. Each test runs the write path
/// (<see cref="NotificationActionCore"/>, or <see cref="ActionSeam"/> over it) with the REAL <see cref="NotificationRecipientAccess"/>
/// over the REAL No Access guard (<see cref="SecureShareNoAccessGuard"/>, and its parent walk), the REAL core-ancestor resolver and
/// the REAL thread filing (<see cref="RecordThreadFiling"/>), all reading one Dataverse-level fake (<see cref="SecureChildShareWorld"/>).
/// Doubled: the principal-access probe, the deny-list query, the identity store, the externality flag, the external visibility
/// seam and the Direct thread's participant list.
/// </summary>
public sealed class NotificationRecipientAccessTests
{
    private const string Matter = "sprk_matter";
    private const string Invoice = "sprk_invoice";
    private const string WorkAssignment = "sprk_workassignment";
    private const string Thread = "sprk_communicationthread";
    private const string Message = "sprk_communication";
    private const string Signal = "sprk_signal";
    private const string Organization = "sprk_organization";
    private const string Renewal = "sprk_iprenewal";
    private const string Family = "sprk_ipfamily";
    private const int RecordThreadType = 100000000;
    private const int DirectThreadType = 100000001;

    private static readonly Guid Recipient = Guid.Parse("15480000-0000-4000-8000-000000000001");
    private static readonly Guid OtherRecipient = Guid.Parse("15480000-0000-4000-8000-000000000002");
    private static readonly Guid SecureMatter = Guid.Parse("15480000-0000-4000-8000-0000000000a1");
    private static readonly Guid OrdinaryMatter = Guid.Parse("15480000-0000-4000-8000-0000000000a2");
    private static readonly Guid SecureInvoice = Guid.Parse("15480000-0000-4000-8000-0000000000b1");
    private static readonly Guid OrdinaryInvoice = Guid.Parse("15480000-0000-4000-8000-0000000000b2");
    private static readonly Guid WorkAssignmentUnderSecureMatter = Guid.Parse("15480000-0000-4000-8000-0000000000c1");
    private static readonly Guid RecordThreadOfSecureMatter = Guid.Parse("15480000-0000-4000-8000-0000000000d1");
    private static readonly Guid DirectThread = Guid.Parse("15480000-0000-4000-8000-0000000000d2");
    private static readonly Guid UnfiledRecordThread = Guid.Parse("15480000-0000-4000-8000-0000000000d3");
    private static readonly Guid DirectMasterThread = Guid.Parse("15480000-0000-4000-8000-0000000000d4");
    private static readonly Guid DirectThreadNamingAMatter = Guid.Parse("15480000-0000-4000-8000-0000000000d5");
    private static readonly Guid MessageInTheSecureMattersThread = Guid.Parse("15480000-0000-4000-8000-0000000000e1");
    private static readonly Guid SignalAboutTheSecureMatter = Guid.Parse("15480000-0000-4000-8000-0000000000f1");
    private static readonly Guid AnOrganization = Guid.Parse("15480000-0000-4000-8000-0000000000f2");
    private static readonly Guid AnOrdinaryFamily = Guid.Parse("15480000-0000-4000-8000-0000000000f3");
    private static readonly Guid ARenewalOfItsRight = Guid.Parse("15480000-0000-4000-8000-0000000000f4");

    // ── Must fire: no notification ──────────────────────────────────────────────────────────────────────────────────

    [Fact]
    public async Task RecipientWithoutRead_IsRefused()
    {
        var rig = new Rig();
        rig.Rights[OrdinaryInvoice] = AccessRights.None;

        var (result, created) = await rig.CreateAsync(Input(Invoice, OrdinaryInvoice));

        AssertRefused(result, created);
    }

    [Fact]
    public async Task NoAccessEntryOnTheSecureGoverningMatter_TheInvoiceBellIsWithheld()
    {
        var rig = new Rig();
        rig.DenyList.DenySystemUserOnRecord(Recipient, SecureMatter);

        var (result, created) = await rig.CreateAsync(Input(Invoice, SecureInvoice));

        AssertRefused(result, created);
    }

    [Fact]
    public async Task WalledOnTheSecureMatter_AWorkAssignmentFiledUnderIt_IsWithheld_ThroughTheRealParentWalk()
    {
        var rig = new Rig();
        rig.DenyList.DenySystemUserOnRecord(Recipient, SecureMatter);

        var (result, created) = await rig.CreateAsync(Input(WorkAssignment, WorkAssignmentUnderSecureMatter));

        AssertRefused(result, created);
        rig.World.QueriedTables.Should().Contain(WorkAssignment, "the guard walked the work assignment's filing");
    }

    [Fact]
    public async Task WalledOnTheSecureMatter_ItsRecordThread_IsWithheld_ThroughTheRealThreadFiling()
    {
        var rig = new Rig();
        rig.DenyList.DenySystemUserOnRecord(Recipient, SecureMatter);

        var (result, created) = await rig.CreateAsync(Input(Thread, RecordThreadOfSecureMatter));

        AssertRefused(result, created);
        rig.World.QueriedTables.Should().Contain(Thread, "the thread's filing was read");
    }

    [Fact]
    public async Task WalledOnTheSecureMatter_AMessageWithNoStampsOfItsOwn_InItsRecordThread_IsWithheld()
    {
        var rig = new Rig();
        rig.DenyList.DenySystemUserOnRecord(Recipient, SecureMatter);

        var (result, created) = await rig.CreateAsync(Input(Message, MessageInTheSecureMattersThread));

        AssertRefused(result, created);
        rig.World.QueriedTables.Should().Contain(Thread, "the message took its thread's filing");
    }

    [Fact]
    public async Task WalledOnTheSecureMatter_ASignalStampedWithIt_IsWithheld()
    {
        var rig = new Rig();
        rig.DenyList.DenySystemUserOnRecord(Recipient, SecureMatter);

        var (result, created) = await rig.CreateAsync(Input(Signal, SignalAboutTheSecureMatter));

        AssertRefused(result, created);
    }

    [Fact]
    public async Task ARecordOfATableTheResolverCannotClassify_IsUnverified_NotGovernedByNothing()
    {
        var rig = new Rig();

        var (result, created) = await rig.CreateAsync(Input(Organization, AnOrganization));

        AssertUnverified(result, created);
    }

    /// <summary>A renewal period is stamped outside the access taxonomy like a Signal, but its stamp isn't read here: a notification that names one
    /// stays withheld, for a recipient who could read the row and its family.</summary>
    [Fact]
    public async Task ARenewalPeriod_StampedWithAnOrdinaryFamily_IsUnverified_ForARecipientWhoCouldReadBoth()
    {
        var rig = new Rig();
        rig.Rights[ARenewalOfItsRight] = AccessRights.Read;
        rig.Rights[AnOrdinaryFamily] = AccessRights.Read;

        var (result, created) = await rig.CreateAsync(Input(Renewal, ARenewalOfItsRight));

        AssertUnverified(result, created);
        CoreAncestorResolver.StampedOutsideAccessTaxonomy.Should().Contain(Renewal, "it is stamped, and that alone answers nothing here");
        NotificationRecipientAccess.GovernedByTheirStamp.Should().Equal(Signal, "sprk_decisionrecord");
    }

    [Fact]
    public async Task FlaggedExternalRecipient_OnARestrictedRecord_IsRefused()
    {
        var rig = new Rig { RecipientIsExternal = true };
        rig.Visibility.Set(Invoice, OrdinaryInvoice, ExternalVisibilityVerdict.Hidden, ExternalVisibilityReason.RootRestricted);

        var (result, created) = await rig.CreateAsync(Input(Invoice, OrdinaryInvoice));

        AssertRefused(result, created);
        rig.Visibility.Calls.Should().ContainSingle();
    }

    [Fact]
    public async Task FlaggedExternalRecipient_OnARecordThreadThatReachesNoRoot_IsWithheld()
    {
        var rig = new Rig { RecipientIsExternal = true };
        rig.Visibility.Set(Thread, UnfiledRecordThread, ExternalVisibilityVerdict.Undecided, ExternalVisibilityReason.NoRoot);
        rig.Participants[UnfiledRecordThread] = new[] { Recipient };

        var (result, created) = await rig.CreateAsync(Input(Thread, UnfiledRecordThread));

        AssertRefused(result, created);
    }

    [Fact]
    public async Task FlaggedExternalRecipient_OnADirectThread_TheyAreNotAParticipantOf_IsWithheld()
    {
        var rig = new Rig { RecipientIsExternal = true };
        rig.Visibility.Set(Thread, DirectThread, ExternalVisibilityVerdict.Undecided, ExternalVisibilityReason.NoRoot);
        rig.Participants[DirectThread] = new[] { OtherRecipient };

        var (result, created) = await rig.CreateAsync(Input(Thread, DirectThread));

        AssertRefused(result, created);
    }

    [Fact]
    public async Task FlaggedExternalParticipant_OfTheDirectMasterThread_IsWithheld()
    {
        var rig = new Rig { RecipientIsExternal = true };
        rig.Visibility.Set(Thread, DirectMasterThread, ExternalVisibilityVerdict.Undecided, ExternalVisibilityReason.NoRoot);
        rig.Participants[DirectMasterThread] = new[] { Recipient };

        var (result, created) = await rig.CreateAsync(Input(Thread, DirectMasterThread));

        AssertRefused(result, created);
    }

    [Fact]
    public async Task FlaggedExternalParticipant_OfADirectThreadThatNamesARegardingRecord_IsWithheld()
    {
        var rig = new Rig { RecipientIsExternal = true };
        rig.Visibility.Set(Thread, DirectThreadNamingAMatter, ExternalVisibilityVerdict.Undecided, ExternalVisibilityReason.NoRoot);
        rig.Participants[DirectThreadNamingAMatter] = new[] { Recipient };

        var (result, created) = await rig.CreateAsync(Input(Thread, DirectThreadNamingAMatter));

        AssertRefused(result, created);
    }

    [Fact]
    public async Task PrincipalAccessReadThrows_IsUnverified()
    {
        var rig = new Rig { ProbeThrows = new HttpRequestException("dataverse unavailable") };

        var (result, created) = await rig.CreateAsync(Input(Invoice, OrdinaryInvoice));

        AssertUnverified(result, created);
    }

    [Fact]
    public async Task PrincipalAccessUnanswered_IsUnverified()
    {
        var rig = new Rig();
        rig.Rights[OrdinaryInvoice] = null;

        var (result, created) = await rig.CreateAsync(Input(Invoice, OrdinaryInvoice));

        AssertUnverified(result, created);
    }

    [Fact]
    public async Task ExternalVisibilityUndecided_ForATransientReason_IsUnverified()
    {
        var rig = new Rig { RecipientIsExternal = true };
        rig.Visibility.Set(Invoice, OrdinaryInvoice, ExternalVisibilityVerdict.Undecided, ExternalVisibilityReason.ReadFailed);

        var (result, created) = await rig.CreateAsync(Input(Invoice, OrdinaryInvoice));

        AssertUnverified(result, created);
    }

    [Fact]
    public async Task ExternalVisibilityFaulted_IsUnverified_EvenForARowItCalledVisible()
    {
        var rig = new Rig { RecipientIsExternal = true };
        rig.Visibility.Faulted = true;

        var (result, created) = await rig.CreateAsync(Input(Invoice, OrdinaryInvoice));

        AssertUnverified(result, created);
    }

    [Fact]
    public async Task NoAccessListReadFailsClosed_OnASecureRoot_IsUnverified()
    {
        var rig = new Rig();
        rig.DenyList.Faults = true;

        var (result, created) = await rig.CreateAsync(Input(Invoice, SecureInvoice));

        AssertUnverified(result, created);
    }

    [Fact]
    public async Task RecipientsNoAccessSubjectsUnreadable_OnASecureRoot_IsUnverified()
    {
        var rig = new Rig { SeedRecipientIdentity = false };

        var (result, created) = await rig.CreateAsync(Input(Invoice, SecureInvoice));

        AssertUnverified(result, created);
    }

    [Fact]
    public async Task GoverningDerivationFails_IsUnverified()
    {
        var rig = new Rig();
        rig.World.FailingRowReadsOf(Thread, RecordThreadOfSecureMatter);

        var (result, created) = await rig.CreateAsync(Input(Thread, RecordThreadOfSecureMatter));

        AssertUnverified(result, created);
    }

    [Fact]
    public async Task MissingRegardingType_IsUnverified()
    {
        var rig = new Rig();

        var (result, created) = await rig.CreateAsync(Input(null, OrdinaryInvoice));

        AssertUnverified(result, created);
    }

    [Fact]
    public async Task AFault_IsNotMemoized_ASecondAskReadsAgain()
    {
        var rig = new Rig();
        var calls = 0;
        rig.RightsFor = _ => ++calls == 1 ? throw new HttpRequestException("transient") : AccessRights.Read;
        var created = new List<Entity>();
        var entities = rig.Entities(created);
        var access = rig.Access(entities.Object);
        var core = new NotificationActionCore(entities.Object, () => access, NullLogger.Instance);

        var first = await core.CreateAsync(Input(Invoice, OrdinaryInvoice), CancellationToken.None);
        var second = await core.CreateAsync(Input(Invoice, OrdinaryInvoice), CancellationToken.None);

        first.RecipientAccessUnverified.Should().BeTrue();
        second.RecipientAccessUnverified.Should().BeFalse();
        second.Skipped.Should().BeFalse();
        calls.Should().Be(2, "the fault was not kept; the second ask read again");
        created.Should().ContainSingle();
    }

    [Fact]
    public async Task OfThreeNotificationsInOneRun_TheOneUnreadableIsRefused_AndTheOtherTwoAreSent()
    {
        var readable2 = Guid.NewGuid();
        var rig = new Rig();
        rig.World.OrdinaryChild(Invoice, readable2, ("sprk_matter", Matter, OrdinaryMatter));
        rig.Rights[SecureInvoice] = AccessRights.None;
        var created = new List<Entity>();
        var entities = rig.Entities(created);
        var access = rig.Access(entities.Object);
        var core = new NotificationActionCore(entities.Object, () => access, NullLogger.Instance);

        var results = new List<NotificationActionResult>();
        foreach (var invoice in new[] { OrdinaryInvoice, SecureInvoice, readable2 })
            results.Add(await core.CreateAsync(Input(Invoice, invoice), CancellationToken.None));

        results.Select(r => r.Skipped).Should().Equal(false, true, false);
        created.Select(e => (string)e["sprk_regardingid"]).Should().BeEquivalentTo(OrdinaryInvoice.ToString(), readable2.ToString());
    }

    [Fact]
    public async Task ThroughActionSeam_AWithheldNotification_IsASkipWithTheRefusalReason()
    {
        var rig = new Rig();
        rig.Rights[OrdinaryInvoice] = AccessRights.None;
        var created = new List<Entity>();
        var entities = rig.Entities(created);
        var seam = rig.Seam(entities.Object);

        var result = await seam.CreateNotificationAsync(Request(OrdinaryInvoice), CancellationToken.None);

        result.Should().Be(new CreateNotificationResult(true, null, true, null, NotificationRecipientAccess.SkipReason));
        created.Should().BeEmpty();
    }

    [Fact]
    public async Task ThroughActionSeam_AnUnverifiedCheck_IsAFailureWithItsCode()
    {
        var rig = new Rig { ProbeThrows = new HttpRequestException("dataverse unavailable") };
        var created = new List<Entity>();
        var entities = rig.Entities(created);
        var seam = rig.Seam(entities.Object);

        var result = await seam.CreateNotificationAsync(Request(OrdinaryInvoice), CancellationToken.None);

        result.Should().Be(new CreateNotificationResult(false, null, false, CreateNotificationResult.RecipientAccessUnverified));
        created.Should().BeEmpty();
    }

    // ── Must not fire: the notification is written ──────────────────────────────────────────────────────────────────

    [Fact]
    public async Task RecipientWithRead_GetsTheNotification()
    {
        var rig = new Rig();

        var (result, created) = await rig.CreateAsync(Input(Invoice, OrdinaryInvoice));

        AssertWritten(result, created);
    }

    [Theory]
    [InlineData(Invoice, "15480000-0000-4000-8000-0000000000b1")] // SecureInvoice
    [InlineData(WorkAssignment, "15480000-0000-4000-8000-0000000000c1")] // WorkAssignmentUnderSecureMatter
    [InlineData(Thread, "15480000-0000-4000-8000-0000000000d1")] // RecordThreadOfSecureMatter
    [InlineData(Message, "15480000-0000-4000-8000-0000000000e1")] // MessageInTheSecureMattersThread
    [InlineData(Signal, "15480000-0000-4000-8000-0000000000f1")] // SignalAboutTheSecureMatter
    public async Task ReadableRecipient_WithNoEntry_OnARecordUnderTheSecureMatter_GetsTheBell(string table, string id)
    {
        var rig = new Rig();
        rig.DenyList.DenySystemUserOnRecord(OtherRecipient, SecureMatter); // someone else's entry walls only them

        var (result, created) = await rig.CreateAsync(Input(table, Guid.Parse(id)));

        AssertWritten(result, created);
    }

    [Fact]
    public async Task InternalApprover_WithAnEntryOnANonSecureMatter_StillGetsTheInvoiceBell()
    {
        var rig = new Rig();
        rig.DenyList.DenySystemUserOnRecord(Recipient, OrdinaryMatter);

        var (result, created) = await rig.CreateAsync(Input(Invoice, OrdinaryInvoice));

        AssertWritten(result, created);
    }

    [Fact]
    public async Task FlaggedExternalParticipant_OfADirectThread_GetsTheBell()
    {
        var rig = new Rig { RecipientIsExternal = true };
        rig.Visibility.Set(Thread, DirectThread, ExternalVisibilityVerdict.Undecided, ExternalVisibilityReason.NoRoot);
        rig.Participants[DirectThread] = new[] { OtherRecipient, Recipient };

        var (result, created) = await rig.CreateAsync(Input(Thread, DirectThread));

        AssertWritten(result, created);
    }

    [Fact]
    public async Task NotificationWithNoRegardingRecord_IsUnchanged_AndAsksNothing()
    {
        var created = new List<Entity>();
        var entities = new Rig().Entities(created);
        var core = new NotificationActionCore(
            entities.Object, () => throw new InvalidOperationException("must not be asked"), NullLogger.Instance);

        var result = await core.CreateAsync(Input(null, null), CancellationToken.None);

        AssertWritten(result, created);
    }

    [Fact]
    public async Task UnflaggedInternalRecipient_OnARestrictedRecordTheyCanRead_GetsTheNotification()
    {
        var rig = new Rig { RecipientIsExternal = false };
        // The predicate would hide it from an external recipient; an internal one is never asked.
        rig.Visibility.Set(Invoice, OrdinaryInvoice, ExternalVisibilityVerdict.Hidden, ExternalVisibilityReason.RootRestricted);

        var (result, created) = await rig.CreateAsync(Input(Invoice, OrdinaryInvoice));

        AssertWritten(result, created);
        rig.Visibility.Calls.Should().BeEmpty();
    }

    // ── Cost: within ONE decision (one seam call decides one recipient), a part two steps need is read once ─────────

    [Fact]
    public async Task OneDecision_OnADirectThread_ReadsTheThreadRowOnce_ForItsRootsAndTheParticipantException()
    {
        var rig = new Rig { RecipientIsExternal = true };
        rig.Visibility.Set(Thread, DirectThread, ExternalVisibilityVerdict.Undecided, ExternalVisibilityReason.NoRoot);
        rig.Participants[DirectThread] = new[] { Recipient };

        var (result, created) = await rig.CreateAsync(Input(Thread, DirectThread));

        AssertWritten(result, created);
        rig.World.Queries.Count(q => q.EntityName == Thread)
            .Should().Be(1, "the governing roots and the Direct-thread exception share the decision's one thread read");
    }

    // ── Helpers ─────────────────────────────────────────────────────────────────────────────────────────────────────

    private static void AssertRefused(NotificationActionResult result, List<Entity> created)
    {
        result.Skipped.Should().BeTrue();
        result.RecipientAccessUnverified.Should().BeFalse();
        result.NotificationId.Should().BeNull();
        result.SkipReason.Should().Be(NotificationRecipientAccess.SkipReason);
        created.Should().BeEmpty();
    }

    private static void AssertUnverified(NotificationActionResult result, List<Entity> created)
    {
        result.RecipientAccessUnverified.Should().BeTrue();
        result.Skipped.Should().BeFalse();
        result.NotificationId.Should().BeNull();
        created.Should().BeEmpty();
    }

    private static void AssertWritten(NotificationActionResult result, List<Entity> created)
    {
        result.Skipped.Should().BeFalse();
        result.RecipientAccessUnverified.Should().BeFalse();
        created.Should().ContainSingle();
    }

    private static NotificationActionInput Input(string? regardingType, Guid? regardingId) => new(
        Title: "Invoice ready for your review", Body: "b", Category: "ebilling-approver",
        Priority: AppNotificationOptions.Priority.Normal, ToastType: AppNotificationOptions.ToastType.Timed, ActionUrl: null,
        RecipientId: Recipient, RegardingId: regardingId, RegardingType: regardingType, DueDate: null,
        RegardingName: null, SourceEntityType: null, SourceId: null, SourceModifiedOn: null, SourceOwningUser: null,
        ViaMatterId: null, ViaMatterName: null, ViaMatterMemberships: null, Source: "test", CorrelationId: "run");

    private static CreateNotificationRequest Request(Guid invoice) => new()
    {
        Title = "Invoice ready for your review",
        Body = "b",
        Category = "ebilling-approver",
        RecipientId = Recipient,
        RegardingId = invoice,
        RegardingType = Invoice,
    };

    /// <summary>
    /// The check's world. A secure matter (an invoice, a work assignment, a record thread with a stampless message in it, and a
    /// Signal stamped with it), an ordinary matter (an invoice), three Direct threads (plain, the master, one naming a matter), a
    /// record thread filed under nothing and an organization. Defaults: the recipient reads everything, is
    /// internal, and is walled off nothing.
    /// </summary>
    private sealed class Rig
    {
        public Rig()
        {
            World = SecureChildShareWorld.Standard()
                .SecureRoot(Matter, SecureMatter)
                .OrdinaryRoot(Matter, OrdinaryMatter)
                .SecureChild(Invoice, SecureInvoice, ("sprk_matter", Matter, SecureMatter))
                .OrdinaryChild(Invoice, OrdinaryInvoice, ("sprk_matter", Matter, OrdinaryMatter))
                .Add(WorkAssignment, WorkAssignmentUnderSecureMatter,
                    ("owningteam", new EntityReference("team", SecureChildShareWorld.GeneralTeam)),
                    ("sprk_issecure", false),
                    ("sprk_regardingmatter", new EntityReference(Matter, SecureMatter)))
                .Add(Thread, RecordThreadOfSecureMatter,
                    ("sprk_threadtype", new OptionSetValue(RecordThreadType)),
                    ("sprk_regardingmatter", new EntityReference(Matter, SecureMatter)))
                .Add(Thread, DirectThread, ("sprk_threadtype", new OptionSetValue(DirectThreadType)))
                .Add(Thread, UnfiledRecordThread, ("sprk_threadtype", new OptionSetValue(RecordThreadType)))
                .Add(Thread, DirectMasterThread,
                    ("sprk_threadtype", new OptionSetValue(DirectThreadType)), ("sprk_isdefaultthread", true))
                .Add(Thread, DirectThreadNamingAMatter,
                    ("sprk_threadtype", new OptionSetValue(DirectThreadType)),
                    ("sprk_regardingmatter", new EntityReference(Matter, OrdinaryMatter)))
                // A message with no stamps of its own, in the secure matter's record thread.
                .Add(Message, MessageInTheSecureMattersThread,
                    ("sprk_communicationthread", new EntityReference(Thread, RecordThreadOfSecureMatter)))
                .Add(Signal, SignalAboutTheSecureMatter, ("sprk_regardingmatter", new EntityReference(Matter, SecureMatter)))
                .Add(Organization, AnOrganization)
                .OrdinaryRoot(Family, AnOrdinaryFamily)
                .Add(Renewal, ARenewalOfItsRight, ("sprk_regardingipfamily", new EntityReference(Family, AnOrdinaryFamily)));
            Flags.Flags[SecureMatter] = new RootRecordFlags(IsSecure: true, IsRestricted: false);
        }

        public SecureChildShareWorld World { get; }
        public GrantPolicyTestDoubles.FlagStubParticipationService Flags { get; } = new(defaultFlags: RootRecordFlags.None);
        public GrantPolicyTestDoubles.SeamNoAccessListReader DenyList { get; } = new();
        public InMemoryContactIdentityStore Identity { get; } = new();
        public Dictionary<Guid, AccessRights?> Rights { get; } = new();
        public Func<Guid, AccessRights?>? RightsFor { get; set; }
        public Dictionary<Guid, IReadOnlyList<Guid>> Participants { get; } = new();
        public bool RecipientIsExternal { get; init; }
        public bool SeedRecipientIdentity { get; init; } = true;
        public Exception? ProbeThrows { get; init; }
        public ExternalVisibilitySeamStub Visibility { get; } = new();

        public Mock<IGenericEntityService> Entities(List<Entity> created)
        {
            var entities = SecureChildShareWorld.EntitiesOver(() => World);
            entities.Setup(e => e.GetEntitySetNameAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()))
                .ReturnsAsync((string table, CancellationToken _) => table + "s");
            entities.Setup(e => e.CreateAsync(It.IsAny<Entity>(), It.IsAny<CancellationToken>()))
                .Callback<Entity, CancellationToken>((e, _) => created.Add(e))
                .ReturnsAsync(Guid.NewGuid);
            return entities;
        }

        public NotificationRecipientAccess Access(IGenericEntityService entities)
        {
            if (SeedRecipientIdentity)
                Identity.AddSystemUser(Recipient, oid: null, email: null);

            var probe = new Mock<CallerRecordAccessProbe>(
                new HttpClient(), new ConfigurationBuilder().Build(), NullLogger<CallerRecordAccessProbe>.Instance, null!, null!);
            probe.Setup(p => p.GetPrincipalRightsAppOnlyOrUnknownAsync(
                    It.IsAny<Guid>(), It.IsAny<string>(), It.IsAny<Guid>(), It.IsAny<CancellationToken>()))
                .Returns((Guid _, string _, Guid id, CancellationToken _) =>
                {
                    if (ProbeThrows is not null)
                        return Task.FromException<AccessRights?>(ProbeThrows);
                    if (RightsFor is not null)
                        return Task.FromResult(RightsFor(id));
                    return Task.FromResult(Rights.TryGetValue(id, out var r) ? r : AccessRights.Read);
                });

            var guard = new SecureShareNoAccessGuard(Flags, DenyList, Identity, entities, NullLogger<SecureShareNoAccessGuard>.Instance);

            // The real resolver over the same world.
            var resolver = new CoreAncestorResolver(
                SecureChildShareWorld.EntitiesOver(() => World).Object, CoreAncestorResolverFixtures.ProbeReturning(CoreAncestorResolverFixtures.AllRootColumns),
                NullLogger<CoreAncestorResolver>.Instance);

            var identities = new Mock<ISystemUserIdentityResolver>();
            identities.Setup(i => i.IsExternalAsync(It.IsAny<Guid>(), It.IsAny<CancellationToken>())).ReturnsAsync(RecipientIsExternal);

            var directThreads = new Mock<IDirectThreadAccessService>();
            directThreads.Setup(d => d.GetParticipantSystemUserIdsAsync(It.IsAny<Guid>(), It.IsAny<CancellationToken>()))
                .ReturnsAsync((Guid thread, CancellationToken _) =>
                    Participants.TryGetValue(thread, out var people) ? people : Array.Empty<Guid>());

            return new NotificationRecipientAccess(
                probe.Object, guard, resolver, identities.Object, Visibility.Seam, directThreads.Object, entities,
                NullLogger<NotificationRecipientAccess>.Instance);
        }

        public IActionSeam Seam(IGenericEntityService entities) => new ActionSeam(
            entities,
            Mock.Of<IFieldMappingDataverseService>(),
            NotificationRecipientAccessDoubles.ScopeFactoryWith(Access(entities)),
            CoreAncestorResolverFixtures.Inert(),
            new RecordOwnershipResolverDouble(),
            IdentityNormalizationFixtures.NoLinkedContact(),
            Mock.Of<ICommunicationDataverseService>(),
            NullLogger<ActionSeam>.Instance, new Sprk.Bff.Api.Tests.Integration.DataMutation.CoreAncestorStamping.StampWorld().AfterWriteRestamp);

        public async Task<(NotificationActionResult Result, List<Entity> Created)> CreateAsync(NotificationActionInput input)
        {
            var created = new List<Entity>();
            var entities = Entities(created);
            var access = Access(entities.Object);
            var result = await new NotificationActionCore(entities.Object, () => access, NullLogger.Instance)
                .CreateAsync(input, CancellationToken.None);
            return (result, created);
        }
    }
}
