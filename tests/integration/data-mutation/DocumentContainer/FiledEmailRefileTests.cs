// KEEP path classification (ADR-038 §2 + tests/CLAUDE.md):
//   - Category: `data-mutation`
//   - Path:     `tests/integration/data-mutation/DocumentContainer/**`
//   - Justification: word-add-in-r1 task 172, slice 2: which files of a filed email the re-file pass moves between the archive and
//     the record's container, and which it never moves. The same doubles as RefileFileRelocationTests: the real resolver, relocator
//     and job over in-memory worlds.

using System.Text.Json;
using FluentAssertions;
using Microsoft.Xrm.Sdk;
using Sprk.Bff.Api.Tests.DataMutation.ExternalAccess;
using Sprk.Bff.Api.Models;
using Sprk.Bff.Api.Services.Communication.Engine;
using Sprk.Bff.Api.Services.Communication.Models;
using Sprk.Bff.Api.Services.Documents;
using Xunit;
using R = Sprk.Bff.Api.Tests.DataMutation.DocumentContainer.RefileFileRelocationTests;
using T = Sprk.Bff.Api.Tests.DataMutation.DocumentContainer.DocumentContainerRelocatorTests;
using World = TestRecordContainerResolver.DocumentPointerWorld;

namespace Sprk.Bff.Api.Tests.DataMutation.DocumentContainer;

public class FiledEmailRefileTests
{
    private const string Since = "2026-12-01T00:00:00Z";
    private const string Later = "2027-06-01T00:00:00Z";
    private const string Archive = T.ArchiveContainer;
    private const string RecordContainer = T.CustomerA1Container;
    private const int EmlSource = 659490003;
    private const int AttachmentSource = 659490004;

    /// <summary>The <c>.eml</c> of an Outlook save: marked as the archive, without a source type.</summary>
    private const int OutlookEml = -1;
    private const int Limited = 100000001;
    private const int Restricted = 100000002;

    private static readonly Guid Email = Guid.Parse("17200000-0000-4000-8000-0000000000e2");
    private static readonly Guid Eml = Guid.Parse("17200000-0000-4000-8000-0000000000d1");

    // ── Which files move ───────────────────────────────────────────────────────────────────────────────────────────

    [Theory(DisplayName = "Task 172 slice 2: a filed email's file moves to where it belongs, and only while the setting is set")]
    [InlineData(Since, true, null, Archive, RecordContainer)] // filed after it was stored
    [InlineData(Since, true, null, RecordContainer, RecordContainer)]
    [InlineData(Since, false, null, Archive, Archive)] // an email older than the start date stays
    [InlineData(null, true, null, Archive, Archive)]
    [InlineData(Since, true, Limited, RecordContainer, Archive)] // the way back
    [InlineData(Since, true, Restricted, RecordContainer, Archive)]
    [InlineData(Since, false, Restricted, RecordContainer, Archive)]
    [InlineData(Later, true, Restricted, RecordContainer, Archive)] // a future date keeps the way back
    [InlineData(Later, true, null, Archive, Archive)]
    [InlineData(Since, true, Restricted, Archive, Archive)]
    [InlineData(null, true, Restricted, RecordContainer, RecordContainer)] // never switched on: nothing moves
    public async Task TheJob_MovesAFiledEmailsFile_OnlyWhereItBelongs(string? since, bool isNew, int? level, string from, string to)
    {
        foreach (var source in new[] { EmlSource, AttachmentSource, OutlookEml })
        {
            var world = Environment(since, isNew);
            AddFile(world, T.DocumentId, source, from);
            if (level is { } narrowed)
            {
                Level(world.Rows[("sprk_matter", T.PlainMatter)], narrowed);
            }

            var rig = new T.Rig(world);
            var (result, refile, _) = await new R.JobHarness(R.JobWorld((T.DocumentId, from, false)), rig).RunAsync();

            result.Success.Should().BeTrue(result.ErrorMessage);
            rig.DriveOf(T.DocumentId).Should().Be(to);
            refile.GetProperty("moved").GetInt32().Should().Be(from == to ? 0 : 1);
            refile.GetProperty("inPlace").GetInt32().Should().Be(from == to ? 1 : 0);

            var again = await rig.Relocator.RelocateIfMisplacedAsync(T.DocumentId, apply: true, RelocationPurpose.Refile);
            again.State.Should().Be(RelocationState.InPlace, "a moved file is not moved again");
        }
    }

    [Fact(DisplayName = "Task 172 slice 2: a file whose own level is narrowed goes back alone")]
    public async Task ANarrowedFile_GoesBack_WhileTheEmailIsStandard()
    {
        var world = Environment();
        Level(AddFile(world, T.DocumentId, EmlSource, RecordContainer), Restricted);
        var rig = new T.Rig(world);

        (await RefileAsync(rig)).State.Should().Be(RelocationState.Relocated);
        rig.DriveOf(T.DocumentId).Should().Be(Archive);
    }

    // ── Which files never move ─────────────────────────────────────────────────────────────────────────────────────

    [Fact(DisplayName = "Task 172 slice 2, condition D: a document linked to the email by hand stays")]
    public async Task ADocumentLinkedByHand_Stays()
    {
        var world = Environment();
        AddFile(world, T.DocumentId, source: null, Archive);
        var rig = new T.Rig(world);

        (await RefileAsync(rig)).State.Should().Be(RelocationState.InPlace);
        rig.Steps.Should().BeEmpty();
    }

    [Fact(DisplayName = "Task 172 slice 2, condition D: an email file also filed to a record the email is not filed to stays")]
    public async Task AnEmailFileAlsoFiledElsewhere_Stays()
    {
        var other = Guid.Parse("17200000-0000-4000-8000-0000000000f2");
        var world = Environment();
        world.Rows[("sprk_matter", other)] = new Entity("sprk_matter", other)
        {
            ["sprk_issecure"] = false,
            ["owningbusinessunit"] = new EntityReference("businessunit", T.CustomerA),
        };
        AddFile(world, T.DocumentId, AttachmentSource, Archive)["sprk_relatedmatter"] = new EntityReference("sprk_matter", other);
        var rig = new T.Rig(world);

        (await RefileAsync(rig)).State.Should().Be(RelocationState.InPlace);
        rig.Steps.Should().BeEmpty();
    }

    [Theory(DisplayName = "Task 172 slice 2: only a re-file moves between two allowed containers")]
    [InlineData(RelocationPurpose.MakeSecure)]
    [InlineData(RelocationPurpose.LegacyMigration)]
    public async Task AnotherPurpose_LeavesTheFile(RelocationPurpose purpose)
    {
        var world = Environment();
        AddFile(world, T.DocumentId, EmlSource, Archive);
        R.Own(world, T.DocumentId, isolated: false);
        var rig = new T.Rig(world);

        (await rig.Relocator.RelocateIfMisplacedAsync(T.DocumentId, apply: true, purpose)).State.Should().Be(RelocationState.InPlace);
        rig.Steps.Should().BeEmpty();
    }

    [Theory(DisplayName = "Task 172 slice 2, condition C: every hold still stops the move")]
    [InlineData("isolated", RelocationState.HeldIsolated)]
    [InlineData("checked out", RelocationState.CheckedOut)]
    [InlineData("another person's upload", RelocationState.SourceUnverified)]
    [InlineData("too large", RelocationState.Failed)]
    public async Task AHold_StopsTheMove(string hold, RelocationState state)
    {
        var world = Environment();
        var row = AddFile(world, T.DocumentId, EmlSource, Archive);
        switch (hold)
        {
            case "checked out":
                row["sprk_checkedoutdate"] = DateTime.UtcNow;
                break;
            case "another person's upload":
                world.Items[(Archive, R.Item)] = new SpeItemCreator("m.eml", T.OtherPersonObjectId.ToString("D"), null, 10, "h");
                break;
            case "too large":
                world.Items[(Archive, R.Item)] = new SpeItemCreator("m.eml", null, T.BffApplication, long.MaxValue, "h");
                break;
        }

        var rig = new T.Rig(world);

        (await RefileAsync(rig, isolated: hold == "isolated")).State.Should().Be(state);
        rig.DriveOf(T.DocumentId).Should().Be(Archive);
        rig.Steps.Should().BeEmpty();
    }

    // ── An email whose filing is not confirmed ─────────────────────────────────────────────────────────────────────

    [Theory(DisplayName = "Task 172 slice 2: the file of an unconfirmed email goes back when it is narrowed, and never to a record's container")]
    [InlineData(Since, Restricted, RecordContainer, Archive)]
    [InlineData(Since, Limited, RecordContainer, Archive)]
    [InlineData(Later, Restricted, RecordContainer, Archive)]
    [InlineData(Since, null, RecordContainer, RecordContainer)]
    [InlineData(Since, null, Archive, Archive)]
    [InlineData(null, Restricted, RecordContainer, RecordContainer)]
    public async Task AnUnconfirmedEmailsFile_OnlyGoesBack(string? since, int? level, string from, string to)
    {
        foreach (var status in new int?[] { null, AssociationStatusCodes.Suggested })
        {
            var world = Environment(since);
            world.Rows[("sprk_communication", Email)]["sprk_associationstatus"] = status is { } s ? new OptionSetValue(s) : null;
            var row = AddFile(world, T.DocumentId, OutlookEml, from);
            if (level is { } narrowed)
            {
                Level(row, narrowed);
            }

            var rig = new T.Rig(world);
            var outcome = await RefileAsync(rig);

            outcome.State.Should().Be(from == to ? RelocationState.InPlace : RelocationState.Relocated, outcome.Detail);
            rig.DriveOf(T.DocumentId).Should().Be(to);
        }
    }

    [Theory(DisplayName = "Task 172 slice 2: while the setting is unset the place of a narrowed unconfirmed email's file is the answer from before")]
    [InlineData(null, RecordContainer)]
    [InlineData(Since, Archive)]
    public async Task ANarrowedUnconfirmedEmailsPlace_DependsOnTheSetting(string? since, string primary)
    {
        var world = Environment(since);
        world.Rows[("sprk_communication", Email)]["sprk_associationstatus"] = new OptionSetValue(AssociationStatusCodes.Suggested);
        Level(AddFile(world, T.DocumentId, OutlookEml, RecordContainer), Restricted);

        (await world.Build().DeriveDocumentContainersAsync(T.DocumentId)).PrimaryContainer.Should().Be(primary);
    }

    [Fact(DisplayName = "Task 172 slice 2: a stored level that is no known level is asked again, for a confirmed email and an unconfirmed one")]
    public async Task AnUnknownStoredLevel_IsUndecidable()
    {
        foreach (var status in new[] { AssociationStatusCodes.Resolved, AssociationStatusCodes.Suggested })
        {
            var world = Environment();
            world.Rows[("sprk_communication", Email)]["sprk_associationstatus"] = new OptionSetValue(status);
            Level(AddFile(world, T.DocumentId, OutlookEml, RecordContainer), 100000009);
            var rig = new T.Rig(world);

            (await RefileAsync(rig)).State.Should().Be(RelocationState.Undecidable);
            rig.Steps.Should().BeEmpty();
        }
    }

    [Fact(DisplayName = "Task 172 slice 2: an attachment without own links reaches an unconfirmed email through its parent .eml")]
    public async Task AChildOfAnUnconfirmedEmailsEml_GoesBack()
    {
        var world = Environment();
        world.Rows[("sprk_communication", Email)]["sprk_associationstatus"] = new OptionSetValue(AssociationStatusCodes.Suggested);
        AddFile(world, Eml, OutlookEml, RecordContainer)["sprk_graphitemid"] = "01THEEML";
        var child = AddFile(world, T.DocumentId, AttachmentSource, RecordContainer);
        child.Attributes.Remove("sprk_matter");
        child.Attributes.Remove("sprk_relatedcommunication");
        child["sprk_parentdocument"] = new EntityReference("sprk_document", Eml);
        Level(child, Restricted);
        var rig = new T.Rig(world);

        (await RefileAsync(rig)).State.Should().Be(RelocationState.Relocated);
        rig.DriveOf(T.DocumentId).Should().Be(Archive);
    }

    [Theory(DisplayName = "Task 172 slice 2: a level raised later reaches the file by itself: the job writes the document, and its re-file pass moves the file")]
    [InlineData("sprk_communication", true)]
    [InlineData("sprk_matter", true)]
    [InlineData("sprk_communication", false)]
    [InlineData("sprk_matter", false)]
    public async Task ALevelRaisedLater_MovesTheFile_WithoutAReFile(string raised, bool confirmed)
    {
        var world = Environment();
        world.Rows[("sprk_communication", Email)]["sprk_associationstatus"] =
            new OptionSetValue(confirmed ? AssociationStatusCodes.Resolved : AssociationStatusCodes.Suggested);
        var file = AddFile(world, T.DocumentId, OutlookEml, RecordContainer);
        var rig = new T.Rig(world);

        // The job's own view of the same records. Only the raised record was modified in its window.
        var jobWorld = SecureChildShareWorld.Standard();
        jobWorld.Add("businessunit", T.CustomerA, ("sprk_containerid", T.CustomerAContainer));
        jobWorld.OrdinaryRoot("sprk_matter", T.PlainMatter);
        jobWorld.OrdinaryChild("sprk_communication", Email, ("sprk_regardingmatter", "sprk_matter", T.PlainMatter));
        jobWorld.OrdinaryChild("sprk_document", T.DocumentId,
            ("sprk_matter", "sprk_matter", T.PlainMatter), ("sprk_relatedcommunication", "sprk_communication", Email));
        jobWorld.Set("sprk_document", T.DocumentId, "sprk_graphdriveid", RecordContainer);
        var id = raised == "sprk_matter" ? T.PlainMatter : Email;
        jobWorld.Set(raised, id, "sprk_accesspermission", new OptionSetValue(Restricted));
        jobWorld.Modified(raised, id, DateTime.UtcNow);
        Level(world.Rows[(raised, id)], Restricted);
        var harness = new R.JobHarness(jobWorld, rig);

        await harness.RunAsync();
        var written = jobWorld.ValueOf<OptionSetValue>("sprk_document", T.DocumentId, "sprk_accesspermission");
        written?.Value.Should().Be(Restricted, "the job writes the document's stored level");

        // What Dataverse does with that write: the value is stored and modifiedon moves.
        file["sprk_accesspermission"] = written;
        jobWorld.Modified("sprk_document", T.DocumentId, DateTime.UtcNow);
        await harness.RunAsync();

        rig.DriveOf(T.DocumentId).Should().Be(Archive);
    }

    // ── What the Make Secure backstop saw first ────────────────────────────────────────────────────────────────────

    [Fact(DisplayName = "Task 172 slice 2: a file whose old source is kept for another record still goes back when it is narrowed")]
    public async Task TheBackstopsInPlace_DoesNotStopTheWayBack()
    {
        var world = Environment();
        var row = AddFile(world, T.DocumentId, EmlSource, Archive);
        var stranger = Guid.Parse("17200000-0000-4000-8000-0000000000e3");
        world.Rows[("sprk_communication", stranger)] = new Entity("sprk_communication", stranger)
        {
            ["owningbusinessunit"] = new EntityReference("businessunit", T.CustomerA1),
        };
        AttachmentRow(world, stranger);
        var rig = new T.Rig(world);
        (await RefileAsync(rig)).State.Should().Be(RelocationState.RelocatedSourceKeptForOtherRecords);
        rig.DriveOf(T.DocumentId).Should().Be(RecordContainer);

        Level(row, Restricted);
        var jobWorld = SecureChildShareWorld.Standard();
        jobWorld.Add("businessunit", T.CustomerA, ("sprk_containerid", T.CustomerAContainer));
        jobWorld.Add("sprk_document", T.DocumentId,
            ("owningteam", new EntityReference("team", SecureChildShareWorld.GeneralTeam)),
            ("sprk_graphdriveid", RecordContainer),
            (DocumentContainerRelocator.RelocationLedgerColumn, "{\"v\":1}"));
        jobWorld.Modified("sprk_document", T.DocumentId, DateTime.UtcNow);

        var (_, refile, makeSecure) = await new R.JobHarness(jobWorld, rig).RunAsync();

        makeSecure.GetProperty("ledgerOwing").GetInt32().Should().Be(1, "the backstop looked at it first");
        refile.GetProperty("moved").GetInt32().Should().Be(1);
        rig.DriveOf(T.DocumentId).Should().Be(Archive);
    }

    // ── The level cannot be told ───────────────────────────────────────────────────────────────────────────────────

    [Fact(DisplayName = "Task 172 slice 2: a file whose level could not be read is carried, and moved once it can be read")]
    public async Task TheJob_ALevelThatCannotBeRead_IsAskedAgain()
    {
        var world = Environment();
        AddFile(world, T.DocumentId, EmlSource, Archive);
        world.FaultQueriesOf = "sprk_matter";
        var rig = new T.Rig(world);
        var jobWorld = R.JobWorld((T.DocumentId, Archive, false));
        var harness = new R.JobHarness(jobWorld, rig);

        var (_, first, _) = await harness.RunAsync();
        first.GetProperty("undecidable").GetInt32().Should().Be(1);
        first.GetProperty("inPlace").GetInt32().Should().Be(0);
        first.GetProperty("carried").GetInt32().Should().Be(1);
        rig.Steps.Should().BeEmpty();
        (await RefileAsync(rig)).State.Should().Be(RelocationState.Undecidable);

        world.FaultQueriesOf = null;
        jobWorld.Modified("sprk_document", T.DocumentId, new DateTime(2020, 1, 1, 0, 0, 0, DateTimeKind.Utc));
        var (_, second, _) = await harness.RunAsync();
        second.GetProperty("moved").GetInt32().Should().Be(1);
        rig.DriveOf(T.DocumentId).Should().Be(RecordContainer);
    }

    [Fact(DisplayName = "Task 172 slice 2: with the setting off a level that cannot be read holds up no run")]
    public async Task TheJob_WithTheSettingOff_AnUnreadableLevelIsInPlace()
    {
        var world = Environment(since: null);
        AddFile(world, T.DocumentId, EmlSource, Archive);
        world.FaultQueriesOf = "sprk_matter";
        var rig = new T.Rig(world);

        var (result, refile, _) = await new R.JobHarness(R.JobWorld((T.DocumentId, Archive, false)), rig).RunAsync();

        result.Success.Should().BeTrue(result.ErrorMessage);
        refile.GetProperty("inPlace").GetInt32().Should().Be(1);
    }

    // ── A child document without own links ─────────────────────────────────────────────────────────────────────────

    [Theory(DisplayName = "Task 172 slice 2: a child of the .eml without own links follows it, by its own level and source type")]
    [InlineData(AttachmentSource, false, Archive, RecordContainer)]
    [InlineData(AttachmentSource, true, RecordContainer, Archive)]
    [InlineData(AttachmentSource, true, Archive, Archive)]
    [InlineData(null, false, Archive, Archive)] // put under the .eml by hand
    [InlineData(null, true, RecordContainer, RecordContainer)]
    public async Task AChildWithoutOwnLinks(int? source, bool narrowed, string from, string to)
    {
        var world = Environment();
        AddFile(world, Eml, EmlSource, RecordContainer)["sprk_graphitemid"] = "01THEEML";
        var child = AddFile(world, T.DocumentId, source, from);
        child.Attributes.Remove("sprk_matter");
        child.Attributes.Remove("sprk_relatedcommunication");
        child["sprk_parentdocument"] = new EntityReference("sprk_document", Eml);
        if (narrowed)
        {
            Level(child, Restricted);
        }

        var rig = new T.Rig(world);

        var outcome = await RefileAsync(rig);

        outcome.State.Should().Be(from == to ? RelocationState.InPlace : RelocationState.Relocated, outcome.Detail);
        rig.DriveOf(T.DocumentId).Should().Be(to);
    }

    // ── Another row on the same file ───────────────────────────────────────────────────────────────────────────────

    [Theory(DisplayName = "Task 172 slice 2: an email's file is not taken along into the record's container when it is narrowed or its level is unknown")]
    [InlineData("narrowed", true)]
    [InlineData("unknown", true)]
    [InlineData("standard", false)]
    public async Task TheMigration_TakesAnEmailAlong_OnlyWhereItBelongs(string level, bool stays)
    {
        var world = Environment();
        world.Rows[("sprk_document", T.DocumentId)] = R.Doc(T.DocumentId, T.PlainMatter, T.CustomerBContainer);
        var email = AddFile(world, T.OtherDocumentId, EmlSource, T.CustomerBContainer);
        if (level == "narrowed")
        {
            Level(email, Restricted);
        }
        else if (level == "unknown")
        {
            world.FaultQueriesOf = "sprk_matter";
        }

        R.Own(world, T.DocumentId, isolated: false);
        R.Own(world, T.OtherDocumentId, isolated: false);
        var rig = new T.Rig(world);

        var outcome = await rig.Relocator.RelocateIfMisplacedAsync(T.DocumentId, apply: true, RelocationPurpose.LegacyMigration);

        rig.DriveOf(T.DocumentId).Should().Be(RecordContainer, outcome.Detail);
        rig.DriveOf(T.OtherDocumentId).Should().Be(stays ? T.CustomerBContainer : RecordContainer);
        outcome.State.Should().Be(stays ? RelocationState.RelocatedSourceKeptForOtherRecords : RelocationState.Relocated);
    }

    [Theory(DisplayName = "Task 172 slice 2: another email's attachment record follows a file into the record's container only when that email is Standard")]
    [InlineData("standard", true)]
    [InlineData("standard, older than the start date", true)]
    [InlineData("standard, start date in the future", true)]
    [InlineData("narrowed", false)]
    [InlineData("setting off", true)]
    public async Task AnotherEmailsAttachmentRow_FollowsOnlyAStandardEmail(string other, bool follows)
    {
        // A document filed to the matter by hand, whose file moves in from another business unit's container.
        var world = Environment(
            other == "setting off" ? null : other.EndsWith("future", StringComparison.Ordinal) ? Later : Since,
            isNew: !other.Contains("older", StringComparison.Ordinal));
        world.Rows[("sprk_document", T.DocumentId)] = R.Doc(T.DocumentId, T.PlainMatter, T.CustomerBContainer);
        var row = AttachmentRow(world, Email, T.CustomerBContainer);
        if (!other.StartsWith("standard", StringComparison.Ordinal))
        {
            Level(world.Rows[("sprk_communication", Email)], Restricted);
        }

        var rig = new T.Rig(world);
        var outcome = await RefileAsync(rig);

        rig.DriveOf(T.DocumentId).Should().Be(RecordContainer, outcome.Detail);
        row.GetAttributeValue<string>("sprk_graphdriveid").Should().Be(follows ? RecordContainer : T.CustomerBContainer);
        outcome.State.Should().Be(follows ? RelocationState.Relocated : RelocationState.RelocatedSourceKeptForOtherRecords);
    }

    [Fact(DisplayName = "Task 172 slice 2: an attachment record whose email's level cannot be told is asked again; the source stays")]
    public async Task AnAttachmentRowOfAnUnknownLevel_IsPending()
    {
        var world = Environment();
        world.Rows[("sprk_document", T.DocumentId)] = R.Doc(T.DocumentId, T.PlainMatter, T.CustomerBContainer);
        var row = AttachmentRow(world, Email, T.CustomerBContainer);
        world.FaultQueriesOf = "sprk_matter";
        var rig = new T.Rig(world);

        var outcome = await RefileAsync(rig);

        outcome.Pending.Should().Contain(p => p.Contains($"sprk_communicationattachment {row.Id}", StringComparison.Ordinal));
        row.GetAttributeValue<string>("sprk_graphdriveid").Should().Be(T.CustomerBContainer);
    }

    // ── The world ──────────────────────────────────────────────────────────────────────────────────────────────────

    /// <summary>An email filed to the plain matter, created a day after or before the start date <see cref="Since"/>.</summary>
    private static World Environment(string? since = Since, bool isNew = true)
    {
        var world = R.Env();
        world.OnlyRequestedColumns = true;
        world.FiledEmailContainerSince = since;
        world.Rows[("sprk_communication", Email)] = new Entity("sprk_communication", Email)
        {
            ["sprk_communicationtype"] = new OptionSetValue((int)CommunicationType.Email),
            ["sprk_associationstatus"] = new OptionSetValue(AssociationStatusCodes.Resolved),
            ["createdon"] = new DateTime(2026, 12, 1, 0, 0, 0, DateTimeKind.Utc).AddDays(isNew ? 1 : -1),
            ["owningbusinessunit"] = new EntityReference("businessunit", T.CustomerA1),
            ["sprk_regardingmatter"] = new EntityReference("sprk_matter", T.PlainMatter),
            ["sprk_regardingrecordid"] = T.PlainMatter.ToString(),
        };
        return world;
    }

    private static Entity AddFile(World world, Guid id, int? source, string drive)
    {
        var row = R.Doc(id, T.PlainMatter, drive);
        row["sprk_relatedcommunication"] = new EntityReference("sprk_communication", Email);
        if (source == OutlookEml)
        {
            row["sprk_isemailarchive"] = true;
        }
        else if (source is { } type)
        {
            row["sprk_sourcetype"] = new OptionSetValue(type);
        }

        return world.Rows[("sprk_document", id)] = row;
    }

    /// <summary>An attachment record of <paramref name="email"/> that names the file and no document.</summary>
    private static Entity AttachmentRow(World world, Guid email, string drive = Archive)
    {
        var id = Guid.Parse("17200000-0000-4000-8000-0000000000a1");
        return world.Rows[("sprk_communicationattachment", id)] = new Entity("sprk_communicationattachment", id)
        {
            ["sprk_graphdriveid"] = drive,
            ["sprk_graphitemid"] = R.Item,
            ["sprk_communication"] = new EntityReference("sprk_communication", email),
        };
    }

    private static void Level(Entity row, int level) => row["sprk_accesspermission"] = new OptionSetValue(level);

    private static Task<DocumentRelocationOutcome> RefileAsync(T.Rig rig, bool isolated = false)
    {
        R.Own(rig.World, T.DocumentId, isolated);
        return rig.Relocator.RelocateIfMisplacedAsync(T.DocumentId, apply: true, RelocationPurpose.Refile);
    }
}
