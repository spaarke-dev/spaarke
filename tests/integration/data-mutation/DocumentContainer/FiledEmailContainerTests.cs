// KEEP path classification (ADR-038 §2 + tests/CLAUDE.md):
//   - Category: `data-mutation`
//   - Path:     `tests/integration/data-mutation/DocumentContainer/**`
//   - Justification: word-add-in-r1 task 172. Container permissions are additive-only, so an email's file written to the wrong container
//     stays readable there: a narrowed email in the record's container, or a secure record's email in a shared one.

using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Microsoft.Xrm.Sdk;
using Moq;
using Sprk.Bff.Api.Configuration;
using Sprk.Bff.Api.Infrastructure.Dataverse;
using Sprk.Bff.Api.Infrastructure.Exceptions;
using Sprk.Bff.Api.Infrastructure.Startup;
using Sprk.Bff.Api.Services.Communication.Engine;
using Sprk.Bff.Api.Services.Communication.Models;
using Sprk.Bff.Api.Services.Dataverse;
using Sprk.Bff.Api.Services.Documents;
using Xunit;
using World = TestRecordContainerResolver.DocumentPointerWorld;

namespace Sprk.Bff.Api.Tests.DataMutation.DocumentContainer;

/// <summary>
/// word-add-in-r1 task 172, slice 1: the container of a FILED email's files, for the first write
/// (<see cref="CommunicationContainerResolver.ResolveContainerAsync"/>) and for the derivations the pointer check and the moves use.
/// The REAL resolvers and Access Permission walk over <see cref="World"/>.
/// </summary>
public sealed class FiledEmailContainerTests
{
    private const string Archive = "b!archive";
    private const string UnitOne = "b!unit-one";
    private const string UnitTwo = "b!unit-two";
    private const string SecureContainer = "b!secure-matter";
    private const string Since = "2026-12-01T00:00:00Z";
    private const string Unverifiable = "container_ancestor_unverifiable";
    private const int EmailArchiveSource = 659490003;
    private const int EmailAttachmentSource = 659490004;

    private static readonly DateTime After = new(2026, 12, 2, 0, 0, 0, DateTimeKind.Utc);
    private static readonly Guid One = Guid.Parse("17200000-0000-4000-8000-0000000000b1");
    private static readonly Guid Two = Guid.Parse("17200000-0000-4000-8000-0000000000b2");
    private static readonly Guid Bare = Guid.Parse("17200000-0000-4000-8000-0000000000b3");
    private static readonly Guid Matter = Guid.Parse("17200000-0000-4000-8000-0000000000a1");
    private static readonly Guid MatterTwo = Guid.Parse("17200000-0000-4000-8000-0000000000a2");
    private static readonly Guid MatterBare = Guid.Parse("17200000-0000-4000-8000-0000000000a3");
    private static readonly Guid SecureMatter = Guid.Parse("17200000-0000-4000-8000-0000000000a4");
    private static readonly Guid Invoice = Guid.Parse("17200000-0000-4000-8000-0000000000a5");
    private static readonly Guid WorkAssignment = Guid.Parse("17200000-0000-4000-8000-0000000000a6");
    private static readonly Guid Contact = Guid.Parse("17200000-0000-4000-8000-0000000000a7");
    private static readonly Guid Event = Guid.Parse("17200000-0000-4000-8000-0000000000a8");
    private static readonly Guid ServiceRequest = Guid.Parse("17200000-0000-4000-8000-0000000000aa");
    private static readonly Guid Thread = Guid.Parse("17200000-0000-4000-8000-0000000000a9");
    private static readonly Guid MatterType = Guid.Parse("17200000-0000-4000-8000-0000000000f1");
    private static readonly Guid Email = Guid.Parse("17200000-0000-4000-8000-0000000000e1");
    private static readonly Guid Document = Guid.Parse("17200000-0000-4000-8000-0000000000d1");

    // ── The first write ────────────────────────────────────────────────────────────────────────────────────────────

    [Fact]
    public async Task AnEmailFiledToAnOrdinaryRecord_GoesToThatRecordsContainer() =>
        (await WriteAsync(Environment())).Should().Be(UnitOne);

    public static TheoryData<string> StaysInTheArchive => new(
        "setting unset", "setting is not a UTC time", "setting without the time zone", "a message", "no type", "not confirmed",
        "created before", "no created date", "filed to nothing", "filed to a contact only", "no container on the unit",
        "own Limited", "own Restricted", "matter Limited", "matter Restricted", "second record Limited", "unknown level",
        "invoice's matter Limited", "work assignment's matter Limited", "a pair no lookup repeats", "no column probe", "probe faults",
        "level read faults", "a file narrowed itself", "thread's matter Restricted", "event's matter Limited, named in its pair only",
        "the thread does not exist", "event's pair has a type and no id",
        "matter Restricted above the thread's service request",
        "matter Restricted above a service request the thread names in its lookup only");

    [Theory]
    [MemberData(nameof(StaysInTheArchive))]
    public async Task OneConditionMissing_TheFilesStayInTheArchive(string missing)
    {
        var world = Environment();
        var email = world.Rows[("sprk_communication", Email)];
        var matter = world.Rows[("sprk_matter", Matter)];
        switch (missing)
        {
            case "setting unset": world.FiledEmailContainerSince = null; break;
            case "setting is not a UTC time": world.FiledEmailContainerSince = "1 December 2026"; break;
            case "setting without the time zone": world.FiledEmailContainerSince = "2026-12-01T00:00:00"; break;
            case "a message": email["sprk_communicationtype"] = new OptionSetValue((int)CommunicationType.Message); break;
            case "no type": email.Attributes.Remove("sprk_communicationtype"); break;
            case "not confirmed": email["sprk_associationstatus"] = new OptionSetValue(AssociationStatusCodes.Resolved + 1); break;
            case "created before": email["createdon"] = After.AddDays(-2); break;
            case "no created date": email.Attributes.Remove("createdon"); break;
            case "filed to nothing": FileTo(world, null); break;
            case "filed to a contact only":
                FileTo(world, null);
                email["sprk_regardingperson"] = new EntityReference("contact", Contact);
                email["sprk_regardingrecordid"] = Contact.ToString();
                break;
            case "no container on the unit": FileTo(world, "sprk_matter", MatterBare); break;
            case "own Limited": Level(email, InheritedAccessPermission.Limited); break;
            case "own Restricted": Level(email, InheritedAccessPermission.Restricted); break;
            case "matter Limited": Level(matter, InheritedAccessPermission.Limited); break;
            case "matter Restricted": Level(matter, InheritedAccessPermission.Restricted); break;
            case "unknown level": Level(matter, 4711); break;
            case "second record Limited":
                email["sprk_regardinginvoice"] = new EntityReference("sprk_invoice", Invoice);
                Level(world.Rows[("sprk_invoice", Invoice)], InheritedAccessPermission.Limited);
                break;
            case "invoice's matter Limited":
                FileTo(world, "sprk_invoice", Invoice);
                Level(matter, InheritedAccessPermission.Limited);
                break;
            case "work assignment's matter Limited":
                FileTo(world, "sprk_workassignment", WorkAssignment);
                Level(matter, InheritedAccessPermission.Limited);
                break;
            case "a pair no lookup repeats": email["sprk_regardingrecordid"] = MatterTwo.ToString(); break;
            case "no column probe": world.NoColumnProbe = true; break;
            case "probe faults": world.ColumnsOf = _ => throw new TimeoutException("metadata"); break;
            case "level read faults": world.FaultQueriesOf = "sprk_communication"; break;
            case "a file narrowed itself": break;
            case "thread's matter Restricted":
                AddThread(world, MatterTwo);
                Level(world.Rows[("sprk_matter", MatterTwo)], InheritedAccessPermission.Restricted);
                break;
            case "the thread does not exist":
                AddThread(world, MatterTwo);
                world.Rows.Remove(("sprk_communicationthread", Thread));
                break;
            case "event's matter Limited, named in its pair only":
                FileToEvent(world, withLookup: false);
                Level(matter, InheritedAccessPermission.Limited);
                break;
            case "matter Restricted above the thread's service request":
                AddServiceRequest(world, MatterTwo);
                AddThread(world, ServiceRequest, "sprk_servicerequest");
                Level(world.Rows[("sprk_matter", MatterTwo)], InheritedAccessPermission.Restricted);
                break;
            case "matter Restricted above a service request the thread names in its lookup only":
                AddServiceRequest(world, MatterTwo);
                AddThread(world, ServiceRequest, "sprk_servicerequest");
                world.Rows[("sprk_communicationthread", Thread)].Attributes.Remove("sprk_regardingrecordid");
                Level(world.Rows[("sprk_matter", MatterTwo)], InheritedAccessPermission.Restricted);
                break;
            case "event's pair has a type and no id":
                FileToEvent(world, withLookup: true);
                world.Rows[("sprk_event", Event)].Attributes.Remove("sprk_regardingrecordid");
                break;
            default: throw new ArgumentOutOfRangeException(nameof(missing), missing, null);
        }

        if (missing == "a pair no lookup repeats")
        {
            // The secure walk itself refuses this row: stricter than the archive, and never the record's container.
            await FluentActions.Awaiting(() => WriteAsync(world)).Should().ThrowAsync<Exception>();
            return;
        }

        (await WriteAsync(world, narrowedFile: missing == "a file narrowed itself")).Should().Be(Archive);
    }

    [Theory]
    [InlineData("sprk_invoice")]
    [InlineData("sprk_workassignment")]
    public async Task Control_FiledUnderARecordThatIsItselfFiled_WithNothingNarrowed_GoesToTheRecordsContainer(string table)
    {
        var world = Environment();
        FileTo(world, table, table == "sprk_invoice" ? Invoice : WorkAssignment);

        (await WriteAsync(world)).Should().Be(UnitOne);
    }

    [Theory]
    [InlineData("a thread of another matter")]
    [InlineData("a thread of a service request")]
    [InlineData("an event of a service request")]
    [InlineData("an event whose pair repeats its lookup")]
    [InlineData("an event whose pair names its contact")]
    [InlineData("created at the start time itself")]
    public async Task Control_WithNothingNarrowed_GoesToTheRecordsContainer(string shape)
    {
        var world = Environment();
        switch (shape)
        {
            case "a thread of another matter": AddThread(world, MatterTwo); break;
            case "a thread of a service request":
                AddServiceRequest(world, MatterTwo);
                AddThread(world, ServiceRequest, "sprk_servicerequest");
                break;
            case "an event of a service request": FileToEventOfServiceRequest(world); break;
            case "an event whose pair repeats its lookup": FileToEvent(world, withLookup: true); break;
            case "an event whose pair names its contact":
                FileToEvent(world, withLookup: true);
                var row = world.Rows[("sprk_event", Event)];
                row[CoreAncestorResolver.PartyRegardingColumns["sprk_event"].First(p => p.Target == "contact").Column] = new EntityReference("contact", Contact);
                row["sprk_regardingrecordid"] = Contact.ToString();
                break;
            default: world.Rows[("sprk_communication", Email)]["createdon"] = new DateTime(2026, 12, 1, 0, 0, 0, DateTimeKind.Utc); break;
        }

        (await WriteAsync(world)).Should().Be(UnitOne);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ASecureRecordsEmail_GoesToItsOwnContainer_WhateverTheSetting(bool on)
    {
        var world = Environment();
        world.FiledEmailContainerSince = on ? Since : null;
        FileTo(world, "sprk_matter", SecureMatter);

        (await WriteAsync(world)).Should().Be(SecureContainer);
    }

    [Fact]
    public async Task SecureOnlyThroughTheRecordAboveItsOwn_GoesToTheSecureContainer()
    {
        var world = Environment();
        FileTo(world, "sprk_workassignment", WorkAssignment);
        world.Rows[("sprk_workassignment", WorkAssignment)]["sprk_regardingmatter"] = new EntityReference("sprk_matter", SecureMatter);

        (await WriteAsync(world)).Should().Be(SecureContainer);
    }

    [Fact]
    public async Task FiledToAServiceRequestOfASecureMatter_GoesToTheSecureContainer()
    {
        var world = Environment();
        FileToSecureServiceRequest(world);
        world.Rows[("sprk_communication", Email)]["sprk_regardingmatter"] = new EntityReference("sprk_matter", SecureMatter); // the stamp

        (await WriteAsync(world)).Should().Be(SecureContainer);
    }

    [Theory]
    [InlineData("the email does not name the secure matter above its service request", Unverifiable)]
    [InlineData("the email's invoice was moved to a secure matter since", "container_ancestor_stale")]
    public async Task ACopyOnTheEmailThatNoLongerFitsItsRecord_IsRefused_AndNeverTheArchive(string shape, string code)
    {
        var world = Environment();
        if (code == Unverifiable)
        {
            FileToSecureServiceRequest(world);
        }
        else
        {
            FileTo(world, "sprk_invoice", Invoice);
            world.Rows[("sprk_invoice", Invoice)]["sprk_matter"] = new EntityReference("sprk_matter", SecureMatter);
        }

        await FluentActions.Awaiting(() => WriteAsync(world)).Should().ThrowAsync<SdapProblemException>(shape).Where(e => e.Code == code);
    }

    [Theory]
    [InlineData("sprk_communication")]
    [InlineData("businessunit")]
    public async Task AFailedReadOfTheFilingOrTheContainer_IsNotReadAsTheArchive(string table)
    {
        var world = Environment();
        world.RetrieveFault = (entity, columns) => entity == table && (table == "businessunit" || columns.Contains("createdon"))
            ? new TimeoutException("Dataverse unavailable")
            : null;

        await FluentActions.Awaiting(() => WriteAsync(world)).Should().ThrowAsync<Exception>();
    }

    // ── A record whose filing cannot be verified ──────────────────────────────────────────────────────────────────

    [Theory]
    [InlineData(EmailArchiveSource)]
    [InlineData(EmailAttachmentSource)]
    public async Task FiledToAWorkAssignmentMadeFromTheEmailItself_TheFilesGoToTheArchive_AndMayBeThere(int source)
    {
        var world = Environment();
        FileToOwnWorkAssignment(world);
        AddDocument(world, source, matter: null);
        world.Rows[("sprk_document", Document)]["sprk_workassignment"] = new EntityReference("sprk_workassignment", WorkAssignment);

        await FluentActions.Awaiting(() => world.Build().ResolveForRecordAsync("sprk_workassignment", WorkAssignment))
            .Should().ThrowAsync<SdapProblemException>("the record itself stays refused").Where(e => e.Code == Unverifiable);
        (await WriteAsync(world)).Should().Be(Archive);

        var derived = await world.Build().DeriveDocumentContainersAsync(Document);
        derived.Decided.Should().BeTrue(derived.Reason);
        derived.AllowedContainers.Should().Equal(Archive);
        derived.PrimaryContainer.Should().Be(Archive);
    }

    [Fact]
    public async Task ADocumentNotOfTheEmail_LinkedToSuchAWorkAssignment_StaysRefused()
    {
        var world = Environment();
        FileToOwnWorkAssignment(world);
        AddDocument(world, source: null, matter: null);
        world.Rows[("sprk_document", Document)]["sprk_workassignment"] = new EntityReference("sprk_workassignment", WorkAssignment);

        (await world.Build().DeriveDocumentContainersAsync(Document)).Decided.Should().BeFalse();
    }

    [Theory]
    [InlineData("another such work assignment")]
    [InlineData("a secure matter")]
    public async Task AFileOfSuchAnEmail_AlsoLinkedToSomethingElse_IsNotDecidedAsTheArchive(string alsoLinkedTo)
    {
        // The archive is the answer for the email's own record only, and only while nothing on the document is secure.
        var world = Environment();
        FileToOwnWorkAssignment(world);
        AddDocument(world, EmailAttachmentSource, matter: alsoLinkedTo == "a secure matter" ? SecureMatter : null);
        var row = world.Rows[("sprk_document", Document)];
        row["sprk_workassignment"] = new EntityReference("sprk_workassignment", WorkAssignment);
        if (alsoLinkedTo != "a secure matter")
        {
            // The document names a work assignment that the email is not filed to.
            FileTo(world, "sprk_matter", Matter);
        }

        var derived = await world.Build().DeriveDocumentContainersAsync(Document);

        derived.Decided.Should().BeFalse(derived.Reason);
        derived.AllowedContainers.Should().BeEmpty();
    }

    [Fact]
    public async Task ASecureMatterAboveSuchAWorkAssignment_TheFilesNeverGoToTheArchive()
    {
        var world = Environment();
        FileToOwnWorkAssignment(world);
        world.Rows[("sprk_workassignment", WorkAssignment)]["sprk_regardingmatter"] = new EntityReference("sprk_matter", SecureMatter);
        AddDocument(world, EmailArchiveSource, matter: null);

        (await WriteAsync(world)).Should().Be(SecureContainer);
        (await world.Build().DeriveDocumentContainersAsync(Document)).AllowedContainers.Should().Equal(SecureContainer);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task AFailedReadUnderTheRecord_IsNotTakenForAFilingThatCannotBeVerified(bool fails)
    {
        // The event names a service request beside its matter, which is read live. When that read fails, the resolver refuses with the
        // same code as for a filing it cannot verify.
        var world = Environment();
        FileToEvent(world, withLookup: true);
        world.Rows[("sprk_event", Event)]["sprk_regardingservicerequest"] = new EntityReference("sprk_servicerequest", ServiceRequest);
        world.Rows[("sprk_servicerequest", ServiceRequest)] =
            new Entity("sprk_servicerequest", ServiceRequest) { ["sprk_regardingmatter"] = new EntityReference("sprk_matter", Matter) };
        var reads = 0;
        world.RetrieveFault = (entity, _) => fails && entity == "sprk_servicerequest" && ++reads > 1
            ? new TimeoutException("Dataverse unavailable")
            : null;

        if (!fails)
        {
            (await WriteAsync(world)).Should().Be(UnitOne);
            return;
        }

        var refusal = (await FluentActions.Awaiting(() => WriteAsync(world)).Should().ThrowAsync<SdapProblemException>()).Which;
        refusal.Code.Should().Be(Unverifiable);
        refusal.InnerException.Should().BeOfType<TimeoutException>();
        reads.Should().Be(2, "the email's own walk read it, and the record's own read failed");
    }

    // ── Where a file may be, and where it belongs ─────────────────────────────────────────────────────────────────

    [Theory]
    [InlineData(Since, false, UnitOne)]
    [InlineData(Since, true, Archive)]
    [InlineData(null, false, Archive)]
    public async Task TheEmailsContainers_AreTheArchiveAndTheRecords_AndOnlyThePrimaryFollowsTheSettingAndTheLevel(
        string? since, bool narrowed, string primary)
    {
        var world = Environment();
        world.FiledEmailContainerSince = since;
        if (narrowed)
        {
            Level(world.Rows[("sprk_matter", Matter)], InheritedAccessPermission.Restricted);
        }

        var derived = await world.Build().DeriveCommunicationContainersAsync(Email);

        derived.Decided.Should().BeTrue(derived.Reason);
        derived.IsSecure.Should().BeFalse();
        derived.AllowedContainers.Should().BeEquivalentTo(Archive, UnitOne);
        derived.PrimaryContainer.Should().Be(primary);

        // An Office add of attachments beside its .eml: in the archive always, in the record's container only while files go there.
        (await world.Build().IsWhereSpaarkeStoresTheEmailAsync(Email, Archive)).Should().BeTrue();
        (await world.Build().IsWhereSpaarkeStoresTheEmailAsync(Email, UnitOne)).Should().Be(primary == UnitOne);
        (await world.Build().IsWhereSpaarkeStoresTheEmailAsync(Email, UnitTwo)).Should().BeFalse();
    }

    [Theory]
    [InlineData(EmailArchiveSource, false)]
    [InlineData(EmailArchiveSource, true)]
    [InlineData(EmailAttachmentSource, false)]
    [InlineData(EmailAttachmentSource, true)]
    public async Task AnEmailDocument_BelongsInTheRecordsContainer_AndMayStillBeInTheArchive(int source, bool carriesTheRecord)
    {
        var world = Environment();
        AddDocument(world, source, carriesTheRecord ? Matter : null);

        var derived = await world.Build().DeriveDocumentContainersAsync(Document);

        derived.AllowedContainers.Should().BeEquivalentTo(Archive, UnitOne);
        derived.PrimaryContainer.Should().Be(UnitOne);
    }

    [Theory]
    [InlineData("the matter")]
    [InlineData("the document")]
    public async Task ANarrowedEmailDocument_BelongsInTheArchive_AndMayStillBeInTheRecordsContainer(string narrowed)
    {
        var world = Environment();
        AddDocument(world, EmailArchiveSource, Matter);
        Level(narrowed == "the matter" ? world.Rows[("sprk_matter", Matter)] : world.Rows[("sprk_document", Document)],
            InheritedAccessPermission.Restricted);

        var derived = await world.Build().DeriveDocumentContainersAsync(Document);

        derived.PrimaryContainer.Should().Be(Archive);
        derived.AllowedContainers.Should().Contain(UnitOne, "it stays openable until it is moved");
    }

    [Theory]
    [InlineData(true, UnitOne)]
    [InlineData(false, Archive)]
    public async Task WithTheSettingOff_AnEmailDocumentsPrimary_IsTheOneItHadBefore(bool carriesTheRecord, string primary)
    {
        var world = Environment();
        world.FiledEmailContainerSince = null;
        AddDocument(world, EmailArchiveSource, carriesTheRecord ? Matter : null);

        (await world.Build().DeriveDocumentContainersAsync(Document)).PrimaryContainer.Should().Be(primary);
    }

    [Theory]
    [InlineData(Since)]
    [InlineData(null)]
    public async Task ANarrowedEmailDocument_BelongsInTheArchive_AlsoWithTheSettingOff(string? since)
    {
        var world = Environment();
        world.FiledEmailContainerSince = since;
        Level(world.Rows[("sprk_matter", Matter)], InheritedAccessPermission.Limited);
        AddDocument(world, EmailAttachmentSource, Matter);

        var derived = await world.Build().DeriveDocumentContainersAsync(Document);

        derived.PrimaryContainer.Should().Be(Archive);
        derived.AllowedContainers.Should().BeEquivalentTo(Archive, UnitOne);
    }

    [Theory]
    [InlineData(false, UnitTwo)]
    [InlineData(true, Archive)]
    public async Task AnEmailOlderThanTheStartDate_RefiledToAnotherUnit_ItsEmlAndItsAttachmentBelongTogether(bool narrowed, string primary)
    {
        var world = Environment();
        world.Rows[("sprk_communication", Email)]["createdon"] = After.AddDays(-2);
        FileTo(world, "sprk_matter", MatterTwo);
        if (narrowed)
        {
            Level(world.Rows[("sprk_matter", MatterTwo)], InheritedAccessPermission.Restricted);
        }

        foreach (var source in new[] { EmailArchiveSource, EmailAttachmentSource })
        {
            AddDocument(world, source, MatterTwo);
            var derived = await world.Build().DeriveDocumentContainersAsync(Document);

            derived.PrimaryContainer.Should().Be(primary);
            derived.Allows(UnitOne).Should().BeFalse("the unit it left");
        }
    }

    [Theory]
    [InlineData("the matter cannot be read")]
    [InlineData("the document's own level cannot be read")]
    public async Task ALevelThatCannotBeRead_MovesNothing_AndRefusesNoFileWhereItMayBe(string fault)
    {
        var world = Environment();
        FileTo(world, "sprk_matter", MatterTwo);
        AddDocument(world, EmailArchiveSource, MatterTwo);
        var row = world.Rows[("sprk_document", Document)];
        row["sprk_graphdriveid"] = UnitOne;
        row["sprk_graphitemid"] = "01ITEM";
        world.FaultQueriesOf = fault == "the matter cannot be read" ? "sprk_matter" : "sprk_document";

        var derived = await world.Build().DeriveDocumentContainersAsync(Document);
        derived.Decided.Should().BeTrue("the containers it may be in are known");
        derived.AllowedContainers.Should().BeEquivalentTo(Archive, UnitTwo);
        derived.PrimaryContainer.Should().BeNull();

        var rig = new DocumentContainerRelocatorTests.Rig(world);
        var outcome = await rig.Relocator.RelocateIfMisplacedAsync(Document, apply: true, RelocationPurpose.Refile);
        outcome.State.Should().Be(RelocationState.Undecidable, outcome.Detail);
        rig.Steps.Should().BeEmpty();
    }

    [Theory]
    [InlineData(null)]
    [InlineData((int)CommunicationType.Message)]
    public async Task TheFilesOfAMessage_OrOfNoKnownType_KeepTheirRule(int? type)
    {
        var world = Environment();
        var email = world.Rows[("sprk_communication", Email)];
        email["sprk_communicationtype"] = type is { } value ? new OptionSetValue(value) : null;
        AddDocument(world, EmailAttachmentSource, matter: null);

        (await world.Build().DeriveDocumentContainersAsync(Document)).AllowedContainers.Should().Equal(Archive);
        (await world.Build().DeriveCommunicationContainersAsync(Email)).AllowedContainers.Should().Equal(Archive);
    }

    [Theory]
    [InlineData(true, Archive)]
    [InlineData(false, UnitOne)]
    public async Task WithTheSettingOffAgain_AFileInItsPlace_IsNotMoved_HoweverOftenItIsAsked(bool narrowed, string drive)
    {
        var world = Environment();
        world.FiledEmailContainerSince = null;
        if (narrowed)
        {
            Level(world.Rows[("sprk_matter", Matter)], InheritedAccessPermission.Restricted);
        }

        AddDocument(world, EmailArchiveSource, Matter);
        var row = world.Rows[("sprk_document", Document)];
        row["sprk_graphdriveid"] = drive;
        row["sprk_graphitemid"] = "01ITEM";
        var rig = new DocumentContainerRelocatorTests.Rig(world);

        for (var run = 0; run < 2; run++)
        {
            var outcome = await rig.Relocator.RelocateIfMisplacedAsync(Document, apply: true, RelocationPurpose.Refile);
            outcome.State.Should().Be(RelocationState.InPlace, outcome.Detail);
        }

        rig.Steps.Should().BeEmpty();
    }

    [Fact]
    public async Task ADocumentLinkedToTheEmailByHand_KeepsItsRule()
    {
        // Condition D: sprk_relatedcommunication alone does not make a document a file of the email; sprk_sourcetype does.
        var world = Environment();
        AddDocument(world, source: null, matter: null);

        var derived = await world.Build().DeriveDocumentContainersAsync(Document);

        derived.AllowedContainers.Should().Equal(Archive);
        derived.PrimaryContainer.Should().Be(Archive);
    }

    [Fact]
    public async Task AnEmailDocumentAlsoFiledElsewhere_KeepsItsOwnRecordsContainerAsPrimary()
    {
        var world = Environment();
        AddDocument(world, EmailAttachmentSource, MatterTwo);

        var derived = await world.Build().DeriveDocumentContainersAsync(Document);

        derived.PrimaryContainer.Should().Be(UnitTwo);
        derived.AllowedContainers.Should().BeEquivalentTo(UnitTwo, UnitOne, Archive);
    }

    [Fact]
    public async Task RefiledFromOneUnitToAnother_TheFirstUnitsContainerIsNoLongerAllowed()
    {
        var world = Environment();
        AddDocument(world, EmailArchiveSource, MatterTwo);
        FileTo(world, "sprk_matter", MatterTwo);

        var derived = await world.Build().DeriveDocumentContainersAsync(Document);

        derived.PrimaryContainer.Should().Be(UnitTwo);
        derived.AllowedContainers.Should().BeEquivalentTo(UnitTwo, Archive);
    }

    [Fact]
    public async Task AnEmailOfASecureRecord_HasOnlyTheSecureContainer()
    {
        var world = Environment();
        FileTo(world, "sprk_matter", SecureMatter);
        AddDocument(world, EmailArchiveSource, SecureMatter);

        (await world.Build().DeriveDocumentContainersAsync(Document)).AllowedContainers.Should().Equal(SecureContainer);
        (await world.Build().DeriveCommunicationContainersAsync(Email)).AllowedContainers.Should().Equal(SecureContainer);
        (await world.Build().IsWhereSpaarkeStoresTheEmailAsync(Email, SecureContainer)).Should().BeFalse("the secure path decides that");
        (await world.Build().IsWhereSpaarkeStoresTheEmailAsync(Email, Archive)).Should().BeFalse();
    }

    // ── Wiring ─────────────────────────────────────────────────────────────────────────────────────────────────────

    [Theory]
    [InlineData(null, 0)]
    [InlineData(Since, 0)]
    [InlineData("1 December 2026", 1)]
    [InlineData("2026-12-01T00:00:00+01:00", 1)]
    public async Task Startup_ReportsAMalformedStartDateOnce(string? since, int errors)
    {
        var logger = new Mock<ILogger<StartupValidationService>>();
        var sut = new StartupValidationService(
            logger.Object, Options.Create(new GraphOptions()), Options.Create(new DataverseOptions()),
            Options.Create(new ServiceBusOptions()), Options.Create(new RedisOptions()),
            Options.Create(new CommunicationOptions { FiledEmailContainerSince = since }));

        await sut.StartAsync(CancellationToken.None);

        logger.Invocations.Count(i => i.Method.Name == nameof(ILogger.Log) && i.Arguments[0] is LogLevel.Error).Should().Be(errors);
    }

    // ── The world ──────────────────────────────────────────────────────────────────────────────────────────────────

    /// <summary>Two units with a container each and one without; an email filed to a matter of the first, all Standard.</summary>
    private static World Environment()
    {
        var root = TestRecordContainerResolver.PointerWorldRootBusinessUnit;
        var world = new World { ArchiveContainerId = Archive, FiledEmailContainerSince = Since, OnlyRequestedColumns = true };
        world.BusinessUnits[One] = (root, UnitOne);
        world.BusinessUnits[Two] = (root, UnitTwo);
        world.BusinessUnits[Bare] = (root, null);
        world.SecureClaims[SecureContainer] = ("sprk_matter", SecureMatter);
        Add("sprk_matter", Matter, One, secure: false);
        Add("sprk_matter", MatterTwo, Two, secure: false);
        Add("sprk_matter", MatterBare, Bare, secure: false);
        Add("sprk_matter", SecureMatter, One, secure: true)["sprk_containerid"] = SecureContainer;
        Add("sprk_invoice", Invoice, One)["sprk_matter"] = new EntityReference("sprk_matter", Matter);
        Add("sprk_workassignment", WorkAssignment, One, secure: false)["sprk_regardingmatter"] = new EntityReference("sprk_matter", Matter);
        var email = Add("sprk_communication", Email, One);
        email["sprk_communicationtype"] = new OptionSetValue((int)CommunicationType.Email);
        email["sprk_associationstatus"] = new OptionSetValue(AssociationStatusCodes.Resolved);
        email["createdon"] = After;
        FileTo(world, "sprk_matter", Matter);
        return world;

        Entity Add(string table, Guid id, Guid unit, bool? secure = null)
        {
            var row = new Entity(table, id) { ["owningbusinessunit"] = new EntityReference("businessunit", unit) };
            if (secure is { } flag)
            {
                row["sprk_issecure"] = flag;
            }

            return world.Rows[(table, id)] = row;
        }
    }

    /// <summary>Files the email to one record (lookup and pair), or to none.</summary>
    private static void FileTo(World world, string? table, Guid id = default)
    {
        var email = world.Rows[("sprk_communication", Email)];
        foreach (var column in RegardingFieldMap.FilingRegardingFields.Append("sprk_regardingrecordid"))
        {
            email.Attributes.Remove(column);
        }

        if (table is not null)
        {
            email[RegardingFieldMap.All.Single(x => x.EntityLogicalName == table).RegardingField] = new EntityReference(table, id);
            email["sprk_regardingrecordid"] = id.ToString();
            if (table == "sprk_invoice")
            {
                email["sprk_regardingmatter"] = new EntityReference("sprk_matter", Matter); // the stamp of the invoice's matter
            }
        }
    }

    /// <summary>Files the email to an event of the matter, which names it in its pair, and in its lookup when asked.</summary>
    private static void FileToEvent(World world, bool withLookup)
    {
        var row = new Entity("sprk_event", Event)
        {
            ["owningbusinessunit"] = new EntityReference("businessunit", One),
            ["sprk_regardingrecordid"] = Matter.ToString(),
            ["sprk_regardingrecordtype"] = new EntityReference("sprk_recordtype_ref", MatterType),
        };
        if (withLookup)
        {
            row["sprk_regardingmatter"] = new EntityReference("sprk_matter", Matter);
        }

        world.Rows[("sprk_event", Event)] = row;
        world.Rows[("sprk_recordtype_ref", MatterType)] = new Entity("sprk_recordtype_ref", MatterType) { ["sprk_recordlogicalname"] = "sprk_matter" };
        FileTo(world, "sprk_event", Event);
        if (withLookup)
        {
            world.Rows[("sprk_communication", Email)]["sprk_regardingmatter"] = new EntityReference("sprk_matter", Matter); // the stamp
        }
    }

    /// <summary>Files the email to an event of its matter that names the matter's service request in its lookup and its pair.</summary>
    private static void FileToEventOfServiceRequest(World world)
    {
        FileToEvent(world, withLookup: true);
        AddServiceRequest(world, Matter);
        var row = world.Rows[("sprk_event", Event)];
        row["sprk_regardingservicerequest"] = new EntityReference("sprk_servicerequest", ServiceRequest);
        row["sprk_regardingrecordid"] = ServiceRequest.ToString();
        world.Rows[("sprk_recordtype_ref", MatterType)]["sprk_recordlogicalname"] = "sprk_servicerequest";
    }

    private static void AddServiceRequest(World world, Guid matter) =>
        world.Rows[("sprk_servicerequest", ServiceRequest)] = new Entity("sprk_servicerequest", ServiceRequest)
        {
            ["owningbusinessunit"] = new EntityReference("businessunit", One),
            ["sprk_regardingmatter"] = new EntityReference("sprk_matter", matter),
        };

    /// <summary>Puts the email in a thread filed to a record, in its lookup and its pair id, as ThreadResolver writes it.</summary>
    private static void AddThread(World world, Guid record, string table = "sprk_matter")
    {
        world.Rows[("sprk_communicationthread", Thread)] = new Entity("sprk_communicationthread", Thread)
        {
            [RegardingFieldMap.All.Single(x => x.EntityLogicalName == table).RegardingField] = new EntityReference(table, record),
            ["sprk_regardingrecordid"] = record.ToString(),
        };
        world.Rows[("sprk_communication", Email)]["sprk_communicationthread"] = new EntityReference("sprk_communicationthread", Thread);
    }

    private static void FileToSecureServiceRequest(World world)
    {
        world.Rows[("sprk_servicerequest", ServiceRequest)] = new Entity("sprk_servicerequest", ServiceRequest)
        {
            ["owningbusinessunit"] = new EntityReference("businessunit", One),
            ["sprk_regardingmatter"] = new EntityReference("sprk_matter", SecureMatter),
        };
        FileTo(world, "sprk_servicerequest", ServiceRequest);
    }

    /// <summary>Files the email to a work assignment that was made from it: the work assignment names the email back.</summary>
    private static void FileToOwnWorkAssignment(World world)
    {
        FileTo(world, "sprk_workassignment", WorkAssignment);
        world.Rows[("sprk_workassignment", WorkAssignment)]["sprk_regardingcommunication"] = new EntityReference("sprk_communication", Email);
    }

    private static void Level(Entity row, int level) => row["sprk_accesspermission"] = new OptionSetValue(level);

    private static void AddDocument(World world, int? source, Guid? matter)
    {
        var row = World.Document(Document, owningBusinessUnit: One);
        row["sprk_relatedcommunication"] = new EntityReference("sprk_communication", Email);
        if (source is { } type)
        {
            row["sprk_sourcetype"] = new OptionSetValue(type);
        }

        if (matter is { } id)
        {
            row["sprk_matter"] = new EntityReference("sprk_matter", id);
        }

        world.Rows[("sprk_document", Document)] = row;
    }

    private static Task<string?> WriteAsync(World world, bool narrowedFile = false)
    {
        IReadOnlySet<string> roots = new HashSet<string>(StringComparer.Ordinal) { "sprk_project", "sprk_matter", "sprk_workassignment" };
        var registry = new Mock<ISecurableEntityRegistry>();
        registry.Setup(r => r.GetSecurableEntitiesAsync(It.IsAny<CancellationToken>())).ReturnsAsync(roots);
        registry.Setup(r => r.GetSecurableContainerOwnersAsync(It.IsAny<CancellationToken>())).ReturnsAsync(roots);
        return new CommunicationContainerResolver(world.Build(), registry.Object, NullLogger<CommunicationContainerResolver>.Instance)
            .ResolveContainerAsync(Email, Archive, contentIsNarrowed: narrowedFile);
    }
}

/// <summary>The host gives the resolver its column probe; without it no email would ever leave the archive, silently.</summary>
public sealed class FiledEmailContainerRegistrationTests(CustomWebAppFactory factory) : IClassFixture<CustomWebAppFactory>
{
    [Fact]
    public void TheRealContainer_GivesTheResolverTheColumnProbe()
    {
        using var scope = factory.Services.CreateScope();
        var resolver = scope.ServiceProvider.GetRequiredService<RecordContainerResolver>();

        typeof(RecordContainerResolver).GetField("_coreAncestors", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!
            .GetValue(resolver).Should().NotBeNull();
    }
}
