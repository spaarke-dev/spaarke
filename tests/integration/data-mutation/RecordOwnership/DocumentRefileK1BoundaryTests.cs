// KEEP path classification (ADR-038 §2 + tests/CLAUDE.md):
//   - Category: `data-mutation`
//   - Path:     `tests/integration/data-mutation/RecordOwnership/**`
//   - Justification: spaarkeai-word-add-in-r1 task 154 (uac-r2 review of #3708, K1, binding) — what a document re-file with
//     no caller, or as an impersonated user, may change: refused before anything is read or written, because every later
//     check skips a cleared lookup.
//
// Doubles are module boundaries only (ADR-038 §4): the REAL DocumentRefileCore, SecureChildReconciler and
// CoreAncestorRestamper over task 148's world; the ownership resolver is the module double.

using FluentAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Xrm.Sdk;
using Moq;
using Spaarke.Dataverse;
using Sprk.Bff.Api.Api.Filters;
using Sprk.Bff.Api.Services.Access;
using Sprk.Bff.Api.Services.Dataverse;
using Sprk.Bff.Api.Services.Documents;
using Sprk.Bff.Api.Tests.AccessControl;
using Sprk.Bff.Api.Tests.DataMutation.ExternalAccess;
using Sprk.Bff.Api.Tests.TestInfrastructure;
using Xunit;

namespace Sprk.Bff.Api.Tests.Integration.DataMutation.RecordOwnership;

public sealed class DocumentRefileK1BoundaryTests
{
    private static readonly Guid DocumentId = Guid.Parse("15415415-0000-4000-8000-0000000000b1");
    private static readonly Guid Communication = Guid.Parse("15415415-0000-4000-8000-0000000000b2");
    private static readonly Guid Eml = Guid.Parse("15415415-0000-4000-8000-0000000000b3");
    private static readonly Guid OldMatter = Guid.Parse("15415415-0000-4000-8000-0000000000b4");
    private static readonly Guid NewMatter = Guid.Parse("15415415-0000-4000-8000-0000000000b5");
    private static readonly Guid ActingUser = Guid.Parse("15415415-0000-4000-8000-0000000000b6");

    private static EntityReference Matter(Guid id) => new("sprk_matter", id);

    /// <summary>The core over task 148's world. The document is an attachment of the communication's .eml; the communication is
    /// filed to <see cref="NewMatter"/>.</summary>
    private sealed class Rig
    {
        public SecureChildShareWorld Shares { get; } = SecureChildShareWorld.Standard();
        public SecureChildShareWorld Stamps { get; } = SecureChildShareWorld.Standard();
        public SecureChildShareWorld Filing { get; } = SecureChildShareWorld.Standard();
        public RecordOwnershipResolverDouble Ownership { get; } = new();

        /// <summary>STRICT: an impersonated user's AppendTo is asked only where a test sets it up.</summary>
        public Mock<IDataverseRecordShareService> Access { get; } = new(MockBehavior.Strict);

        public int Writes { get; private set; }

        public Rig()
        {
            Shares.Add("sprk_document", DocumentId,
                ("owningteam", new EntityReference("team", SecureChildShareWorld.GeneralTeam)),
                ("sprk_matter", Matter(OldMatter)));
            Stamps.Add("sprk_document", DocumentId, ("sprk_matter", Matter(OldMatter)));
            Filing.Add("sprk_document", Eml,
                ("sprk_relatedcommunication", new EntityReference("sprk_communication", Communication)),
                ("sprk_isemailarchive", true));
            Filing.Add("sprk_document", DocumentId, ("sprk_parentdocument", new EntityReference("sprk_document", Eml)));
            Filing.Add("sprk_communication", Communication, ("sprk_regardingmatter", Matter(NewMatter)));
        }

        /// <summary>No caller; <paramref name="governing"/> is the communication's governing record as the writer read it
        /// (option A, <see cref="EmailDocumentFilingMap.GoverningOf"/>).</summary>
        public DocumentRefileCaller NoCaller(EntityReference? governing = null) =>
            DocumentRefileCaller.None(Communication, SecureChildShareWorld.EntitiesOver(() => Filing).Object, governing);

        public DocumentRefileCaller Impersonated() => DocumentRefileCaller.ForImpersonatedUser(ActingUser, Access.Object);

        public int Reads => Shares.Queries.Count + Shares.RowReads + Filing.Queries.Count + Filing.RowReads;

        public Task<DocumentRefileOutcome> RefileAsync(DocumentRefileCaller caller, params (string Column, EntityReference? Target)[] changes) =>
            new DocumentRefileCore(
                    Ownership,
                    SecureChildShareWorld.RestamperOver(() => Stamps),
                    SecureChildShareWorld.ReconcilerOver(() => Shares, new FakeRecordShareTable(), null!),
                    NullLogger.Instance)
                .RefileAsync(
                    new DocumentRefileRequest
                    {
                        DocumentId = DocumentId,
                        ParentChanges = changes.ToDictionary(c => c.Column, c => c.Target),
                        Caller = caller,
                        WriteAsync = _ =>
                        {
                            Writes++;
                            return Task.CompletedTask;
                        },
                        RestampColumns = changes.Select(c => c.Column).ToArray(),
                    },
                    CancellationToken.None);

        public void ShouldHaveDoneNothing(DocumentRefileOutcome outcome)
        {
            outcome.IsWritten.Should().BeFalse();
            outcome.DeniedReasonCode.Should().Be(FinanceAuthorizationFilter.NoTargetReasonCode, "the refusal names no target");
            Ownership.Reparents.Should().BeEmpty();
            Writes.Should().Be(0);
            Reads.Should().Be(0, "K1 refuses before anything is read");
        }
    }

    public static TheoryData<string, EntityReference?> ChangesNoCallerMayNotMake => new()
    {
        // Not a column the communication's filing maps to.
        { "sprk_relatedcommunication", null },
        { "sprk_relatedcommunication", new EntityReference("sprk_communication", Guid.Parse("15415415-0000-4000-8000-0000000000b8")) },
        { "sprk_relatedagreement", null },
        { "sprk_email", null },
        // Without the governing-record context (option A, uac-r2 condition 1) a direct column is only cleared, even to the
        // communication's own record.
        { "sprk_matter", Matter(NewMatter) },
        // A related column takes a record of its own table only.
        { "sprk_relatedproject", Matter(NewMatter) },
        // What makes the row an email document is never cleared; the Web API spelling is normalized.
        { "sprk_parentdocument", null },
        { "sprk_ParentDocument@odata.bind", null },
        { "_sprk_parentdocument_value", null },
    };

    [Theory]
    [MemberData(nameof(ChangesNoCallerMayNotMake))]
    public async Task NoCaller_AChangeOutsideTheCommunicationsMapping_IsRefused_BeforeAnythingIsReadOrWritten(
        string column, EntityReference? target)
    {
        var rig = new Rig();

        // Paired with a change the mapping does allow, so the refusal is the one column's.
        var outcome = await rig.RefileAsync(rig.NoCaller(), ("sprk_relatedmatter", Matter(NewMatter)), (column, target));

        rig.ShouldHaveDoneNothing(outcome);
    }

    [Theory]
    [InlineData("sprk_parentdocument")]
    [InlineData("sprk_parentdocument@odata.bind")]
    public async Task ImpersonatedUser_ClearingTheParentDocument_IsRefused_WithoutAskingTheirRights(string column)
    {
        var rig = new Rig();

        var outcome = await rig.RefileAsync(rig.Impersonated(), (column, null));

        rig.ShouldHaveDoneNothing(outcome);
        rig.Access.VerifyNoOtherCalls();
    }

    private static readonly Guid Project = Guid.Parse("15415415-0000-4000-8000-0000000000b9");

    private static EntityReference ProjectRef(Guid id) => new("sprk_project", id);

    /// <summary>Option A (uac-r2 condition 1): with the communication's governing record <see cref="NewMatter"/> as context, a
    /// direct change that is not "that matter into sprk_matter".</summary>
    public static TheoryData<string, EntityReference?> DirectChangesTheGoverningContextDoesNotAllow => new()
    {
        // A direct column of another type than the governing record's.
        { "sprk_project", ProjectRef(Project) },
        { "sprk_workassignment", new EntityReference("sprk_workassignment", NewMatter) },
        // The governing record's own id, in a direct column of another type.
        { "sprk_project", Matter(NewMatter) },
        // The governing record's column, a record of another table.
        { "sprk_matter", ProjectRef(NewMatter) },
        // The governing record's column, a direct id that is not the governing record.
        { "sprk_matter", Matter(OldMatter) },
        { "sprk_Matter@odata.bind", Matter(OldMatter) },
    };

    [Theory]
    [MemberData(nameof(DirectChangesTheGoverningContextDoesNotAllow))]
    public async Task NoCaller_WithTheGoverningContext_ADirectChangeThatIsNotTheGoverningRecordIntoItsOwnColumn_IsRefused_BeforeAnythingIsRead(
        string column, EntityReference? target)
    {
        var rig = new Rig();

        var outcome = await rig.RefileAsync(rig.NoCaller(Matter(NewMatter)), ("sprk_relatedmatter", null), (column, target));

        rig.ShouldHaveDoneNothing(outcome);
    }

    [Fact]
    public async Task NoCaller_AGoverningContextTheCommunicationDoesNotStore_IsDenied_OnTheCoresOwnRead_AndNothingIsWritten()
    {
        // The writer's governing record is never trusted alone: the core reads the communication and its regarding pair names the
        // project (a table with a direct column), so the project governs, the matter may not take the direct column, whatever the
        // writer passed.
        var rig = new Rig();
        rig.Filing.Add("sprk_communication", Communication,
            ("sprk_regardingmatter", Matter(NewMatter)), ("sprk_regardingproject", ProjectRef(Project)),
            ("sprk_regardingrecordid", Project.ToString()));

        var outcome = await rig.RefileAsync(rig.NoCaller(Matter(NewMatter)), ("sprk_matter", Matter(NewMatter)));

        outcome.IsWritten.Should().BeFalse();
        outcome.DeniedReasonCode.Should().Be(FinanceAuthorizationFilter.NoTargetReasonCode);
        rig.Ownership.Reparents.Should().BeEmpty();
        rig.Writes.Should().Be(0);
    }

    private static readonly Guid ServiceRequest = Guid.Parse("15415415-0000-4000-8000-0000000000ba");

    private static EntityReference ServiceRequestRef(Guid id) => new("sprk_servicerequest", id);

    /// <summary>The budget-inquiry shape: the communication's pair names its service request (a table with no direct column),
    /// and it is also filed to <see cref="NewMatter"/> and <see cref="Project"/>. The matter, first in RegardingFieldMap order
    /// of the records with a direct column, governs.</summary>
    private static Rig BudgetInquiryRig()
    {
        var rig = new Rig();
        rig.Filing.Add("sprk_communication", Communication,
            ("sprk_regardingmatter", Matter(NewMatter)),
            ("sprk_regardingproject", ProjectRef(Project)),
            ("sprk_regardingservicerequest", ServiceRequestRef(ServiceRequest)),
            ("sprk_regardingrecordid", ServiceRequest.ToString()));
        return rig;
    }

    [Fact]
    public async Task NoCaller_APrimaryWithNoDirectColumn_ADirectWriteNamingARecordThatIsNotTheFirstMappable_IsDenied_OnTheCoresOwnRead()
    {
        // Must fire: the writer names the project as governing and writes it into sprk_project. K1's first check passes (the
        // change matches the context the writer gave), but the core's own read of the communication chooses the matter — the
        // primary (the service request) has no direct column, and the matter is the first record in RegardingFieldMap order
        // whose table has one — so the project may not take a direct column.
        var rig = BudgetInquiryRig();

        var outcome = await rig.RefileAsync(
            rig.NoCaller(ProjectRef(Project)),
            ("sprk_project", ProjectRef(Project)), ("sprk_relatedmatter", Matter(NewMatter)),
            ("sprk_relatedservicerequest", ServiceRequestRef(ServiceRequest)), ("sprk_matter", null));

        outcome.IsWritten.Should().BeFalse();
        outcome.DeniedReasonCode.Should().Be(FinanceAuthorizationFilter.NoTargetReasonCode);
        rig.Ownership.Reparents.Should().BeEmpty();
        rig.Writes.Should().Be(0);
    }

    [Fact]
    public async Task NoCaller_TheMirrorsOwnShape_IsWritten()
    {
        // Must-not-fire (option A): the communication's governing record into its direct column, with it as context; the stale
        // related value cleared.
        var rig = new Rig();

        var outcome = await rig.RefileAsync(
            rig.NoCaller(Matter(NewMatter)), ("sprk_matter", Matter(NewMatter)), ("sprk_relatedmatter", null), ("sprk_relatedproject", null));

        outcome.IsWritten.Should().BeTrue(outcome.DeniedReasonCode);
        rig.Writes.Should().Be(1);
        rig.Ownership.Reparents.Should().ContainSingle();
    }

    [Fact]
    public async Task NoCaller_APrimaryWithNoDirectColumn_TheFirstMappableRecordDirect_TheOthersRelated_IsWritten()
    {
        // Must-not-fire: the budget-inquiry shape as the mirror writes it — the matter (the governing record) in sprk_matter, the
        // service request and the project in their related columns.
        var rig = BudgetInquiryRig();

        var outcome = await rig.RefileAsync(
            rig.NoCaller(Matter(NewMatter)),
            ("sprk_matter", Matter(NewMatter)), ("sprk_relatedproject", ProjectRef(Project)),
            ("sprk_relatedservicerequest", ServiceRequestRef(ServiceRequest)), ("sprk_relatedmatter", null));

        outcome.IsWritten.Should().BeTrue(outcome.DeniedReasonCode);
        rig.Writes.Should().Be(1);
    }

    private static readonly Guid Event = Guid.Parse("15415415-0000-4000-8000-0000000000bb");
    private static readonly Guid Person = Guid.Parse("15415415-0000-4000-8000-0000000000bc");

    private static EntityReference EventRef(Guid id) => new("sprk_event", id);

    private static EntityReference ContactRef(Guid id) => new("contact", id);

    /// <summary>Review F4: the communication's pair names its EVENT, and it is also filed to <see cref="NewMatter"/>. D-218 links
    /// the event (DocumentAssociationMap maps it, to sprk_relatedevent) and stops: the event governs, and nothing goes direct.</summary>
    private static Rig EventPrimaryRig()
    {
        var rig = new Rig();
        rig.Filing.Add("sprk_communication", Communication,
            ("sprk_regardingmatter", Matter(NewMatter)),
            ("sprk_regardingevent", EventRef(Event)),
            ("sprk_regardingrecordid", Event.ToString()));
        return rig;
    }

    /// <summary>Review F4: the pair names a CONTACT (sprk_regardingperson), and the communication is also filed to
    /// <see cref="Project"/>. The contact governs (mapped to sprk_relatedcontact): nothing goes direct.</summary>
    private static Rig ContactPrimaryRig()
    {
        var rig = new Rig();
        rig.Filing.Add("sprk_communication", Communication,
            ("sprk_regardingproject", ProjectRef(Project)),
            ("sprk_regardingperson", ContactRef(Person)),
            ("sprk_regardingrecordid", Person.ToString()));
        return rig;
    }

    [Fact]
    public async Task NoCaller_AnEventPrimary_ADirectWriteOfTheMatter_IsDenied_OnTheCoresOwnRead()
    {
        // Must fire (review F4): a writer that took the matter as governing (the first record with a direct column) writes it
        // into sprk_matter. K1's first check passes (the change matches the context it gave), but the core's own read chooses
        // the event, as D-218 does — its mapped column is related, so no record may take a direct column.
        var rig = EventPrimaryRig();

        var outcome = await rig.RefileAsync(
            rig.NoCaller(Matter(NewMatter)),
            ("sprk_matter", Matter(NewMatter)), ("sprk_relatedevent", EventRef(Event)), ("sprk_relatedmatter", null));

        outcome.IsWritten.Should().BeFalse();
        outcome.DeniedReasonCode.Should().Be(FinanceAuthorizationFilter.NoTargetReasonCode);
        rig.Ownership.Reparents.Should().BeEmpty();
        rig.Writes.Should().Be(0);
    }

    [Fact]
    public async Task NoCaller_WithAnEventAsTheGoverningContext_ADirectWriteOfTheMatter_IsRefused_BeforeAnythingIsRead()
    {
        // Must fire: with the event as context, no direct column may be set at all (an event's mapped column is related).
        var rig = EventPrimaryRig();

        var outcome = await rig.RefileAsync(
            rig.NoCaller(EventRef(Event)), ("sprk_relatedevent", EventRef(Event)), ("sprk_matter", Matter(NewMatter)));

        rig.ShouldHaveDoneNothing(outcome);
    }

    [Fact]
    public async Task NoCaller_AnEventPrimary_TheEventAndTheMatterInTheirRelatedColumns_NothingDirect_IsWritten()
    {
        // Must not fire: the event-primary shape as the mirror writes it.
        var rig = EventPrimaryRig();

        var outcome = await rig.RefileAsync(
            rig.NoCaller(EventRef(Event)),
            ("sprk_relatedevent", EventRef(Event)), ("sprk_relatedmatter", Matter(NewMatter)), ("sprk_matter", null));

        outcome.IsWritten.Should().BeTrue(outcome.DeniedReasonCode);
        rig.Writes.Should().Be(1);
    }

    [Fact]
    public async Task NoCaller_AContactPrimary_ADirectWriteOfTheProject_IsDenied_OnTheCoresOwnRead()
    {
        // Must fire (review F4): the contact governs (mapped to sprk_relatedcontact), so the project may not take sprk_project.
        var rig = ContactPrimaryRig();

        var outcome = await rig.RefileAsync(
            rig.NoCaller(ProjectRef(Project)),
            ("sprk_project", ProjectRef(Project)), ("sprk_relatedcontact", ContactRef(Person)), ("sprk_relatedproject", null));

        outcome.IsWritten.Should().BeFalse();
        outcome.DeniedReasonCode.Should().Be(FinanceAuthorizationFilter.NoTargetReasonCode);
        rig.Writes.Should().Be(0);
    }

    [Fact]
    public async Task NoCaller_AContactPrimary_TheContactAndTheProjectInTheirRelatedColumns_NothingDirect_IsWritten()
    {
        // Must not fire: the contact-primary shape as the mirror writes it.
        var rig = ContactPrimaryRig();

        var outcome = await rig.RefileAsync(
            rig.NoCaller(ContactRef(Person)),
            ("sprk_relatedcontact", ContactRef(Person)), ("sprk_relatedproject", ProjectRef(Project)), ("sprk_project", null),
            ("sprk_matter", null));

        outcome.IsWritten.Should().BeTrue(outcome.DeniedReasonCode);
        rig.Writes.Should().Be(1);
    }

    private static readonly Guid Organization = Guid.Parse("15415415-0000-4000-8000-0000000000bd");
    private static readonly Guid Invoice = Guid.Parse("15415415-0000-4000-8000-0000000000be");

    /// <summary>Communication shapes (its regarding lookups and pair) the mirror and the core must read alike.</summary>
    public static TheoryData<string, (string Column, EntityReference Record)[], Guid?> FilingShapes => new()
    {
        { "no pair, a matter and a project", [("sprk_regardingproject", ProjectRef(Project)), ("sprk_regardingmatter", Matter(NewMatter))], null },
        { "the pair names the project", [("sprk_regardingmatter", Matter(NewMatter)), ("sprk_regardingproject", ProjectRef(Project))], Project },
        { "a service request primary", [("sprk_regardingservicerequest", ServiceRequestRef(ServiceRequest)), ("sprk_regardingproject", ProjectRef(Project)), ("sprk_regardingmatter", Matter(NewMatter))], ServiceRequest },
        { "an event primary", [("sprk_regardingevent", EventRef(Event)), ("sprk_regardingmatter", Matter(NewMatter))], Event },
        { "a contact primary", [("sprk_regardingperson", ContactRef(Person)), ("sprk_regardingproject", ProjectRef(Project))], Person },
        { "an organization primary", [("sprk_regardingorganization", new EntityReference("sprk_organization", Organization)), ("sprk_regardinginvoice", new EntityReference("sprk_invoice", Invoice))], Organization },
        { "a pair naming no record of the filing", [("sprk_regardingevent", EventRef(Event)), ("sprk_regardinginvoice", new EntityReference("sprk_invoice", Invoice))], Guid.Parse("15415415-0000-4000-8000-0000000000bf") },
    };

    [Theory]
    [MemberData(nameof(FilingShapes))]
    public async Task NoCaller_TheMirrorsTargetsForAnyFiling_AreWritten_BecauseTheCoreReadsTheFilingAsTheMirrorDoes(
        string shape, (string Column, EntityReference Record)[] regarding, Guid? pair)
    {
        // Review adr warning (one shared filing builder): the mirror computes its targets and governing record from its own read
        // of C (EmailDocumentFilingMirror.TargetsOf, EmailDocumentFilingMap.GoverningOf); the core reads C again and must reach
        // the same filing in the same order, or a direct write is denied. Every owned column is sent, cleared ones included.
        var rig = new Rig();
        var columns = regarding.Select(r => (r.Column, (object)r.Record)).ToList();
        if (pair is { } pairId)
            columns.Add(("sprk_regardingrecordid", pairId.ToString()));
        rig.Filing.Add("sprk_communication", Communication, columns.ToArray());
        var asTheMirrorReadsIt = new Entity("sprk_communication", Communication);
        foreach (var (column, value) in columns)
            asTheMirrorReadsIt[column] = value;
        // Task 158 ruling 1: only a Resolved filing is confirmed, so only it has targets.
        asTheMirrorReadsIt["sprk_associationstatus"] = new OptionSetValue(
            Sprk.Bff.Api.Services.Communication.Engine.AssociationStatusCodes.Resolved);

        var targets = Sprk.Bff.Api.Services.Communication.EmailDocumentFilingMirror.TargetsOf(asTheMirrorReadsIt)!;
        var governing = EmailDocumentFilingMap.GoverningOf(
            asTheMirrorReadsIt, Sprk.Bff.Api.Services.Communication.Engine.RegardingFieldMap.All);

        var outcome = await rig.RefileAsync(
            rig.NoCaller(governing), targets.Select(t => (t.Key, t.Value)).ToArray());

        outcome.IsWritten.Should().BeTrue($"{shape}: {outcome.DeniedReasonCode}");
        rig.Writes.Should().Be(1);
    }

    [Fact]
    public async Task NoCaller_AChangeThatLeavesTheDocumentFiledUnderNothing_KeepsItsOwner()
    {
        // Task 154: the communication was unfiled, so the mirror clears the document's filing. There is no person whose team
        // could own it: the reparent is asked to keep the owner it has (#2468's unfiled answer), not to refuse it.
        var rig = new Rig();
        rig.Filing.Add("sprk_communication", Communication);

        var outcome = await rig.RefileAsync(rig.NoCaller(), ("sprk_relatedmatter", null), ("sprk_matter", null));

        outcome.IsWritten.Should().BeTrue(outcome.DeniedReasonCode);
        rig.Ownership.Reparents.Should().ContainSingle().Which.WhenUnfiled.Should().Be(UnfiledOwnership.KeepCreator);
    }

    [Fact]
    public async Task ImpersonatedUser_AChangeThatLeavesTheDocumentFiledUnderNothing_IsAskedAsBefore()
    {
        // Must-not-fire: only the no-caller kind keeps the owner; a person's unfile still takes their team (the default).
        var rig = new Rig();

        var outcome = await rig.RefileAsync(rig.Impersonated(), ("sprk_matter", null));

        outcome.IsWritten.Should().BeTrue(outcome.DeniedReasonCode);
        rig.Ownership.Reparents.Should().ContainSingle().Which.WhenUnfiled.Should().Be(UnfiledOwnership.ActingUserTeam);
    }
}
