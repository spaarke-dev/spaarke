using FluentAssertions;
using Microsoft.Xrm.Sdk;
using Spaarke.Dataverse;
using Sprk.Bff.Api.Services.Rules.Evaluation;
using Sprk.Bff.Api.Services.Rules.Execution;
using Sprk.Bff.Api.Tests.TestInfrastructure;
using Xunit;

namespace Sprk.Bff.Api.Tests.Services.Rules.Execution;

/// <summary>
/// spaarke-rules-engine-r1 task 411-pre (task 411 design decision 1; uac-r2 condition 2026-12-11): <see cref="EngineEventColumns.ReadOfficeTimeZone"/>
/// gives the office zone of an engine-stamped Task this application created for nobody only (uac-r2 pass 1 F), and fails closed with a reason for a row that is not one or a zone that is empty,
/// malformed or unknown. It never gives UTC or the server's zone in place of a bad value. Seeding proofs are in
/// <c>projects/spaarke-rules-engine-r1/notes/task-411p-office-timezone.md</c>.
/// </summary>
public sealed class OfficeTimeZoneReaderTests
{
    private const string Hash = "sha256:0123456789abcdef0123456789abcdef0123456789abcdef0123456789abcdef";

    /// <summary>This application's own systemuser (the creator of every engine row).</summary>
    private static readonly Guid App = Guid.Parse("411f0000-0000-4000-8000-0000000000a9");

    private static readonly Guid Person = Guid.Parse("411f0000-0000-4000-8000-0000000000b1");

    [Theory(DisplayName = "411-pre must-not-fire: an engine Task's IANA zone is read as that zone, canonical or alias")]
    [InlineData("America/New_York")]
    [InlineData("Europe/Berlin")]
    [InlineData("Europe/Zurich")]
    [InlineData("Asia/Tokyo")]
    [InlineData("US/Eastern")]
    public void AnEngineTasksZone_IsRead(string id)
    {
        var read = EngineEventColumns.ReadOfficeTimeZone(EngineTask(id), App);

        read.ReasonCode.Should().BeNull(id);
        read.Zone.Should().NotBeNull(id);
        read.Zone!.Id.Should().Be(id);
    }

    [Fact(DisplayName = "411-pre must-fire: a row that is not engine-stamped gives no zone, whatever it carries")]
    public void ARowThatIsNotAnEngineTask_GivesNoZone()
    {
        var personsRow = EngineTask("Europe/Berlin");
        personsRow[EngineEventColumns.Source] = new OptionSetValue(0);
        var unstamped = EngineTask("Europe/Berlin");
        unstamped.Attributes.Remove(EngineEventColumns.ContentHash);
        var bare = new Entity(EngineEventColumns.Table, Guid.NewGuid()) { [EngineEventColumns.OfficeTimeZone] = "Europe/Berlin" };

        foreach (var row in new[] { personsRow, unstamped, bare })
        {
            var read = EngineEventColumns.ReadOfficeTimeZone(row, App);
            read.Zone.Should().BeNull();
            read.ReasonCode.Should().Be(EngineEventColumns.OfficeZoneNotEngineTaskCode);
        }
    }

    [Fact(DisplayName = "411-pre pass 1 must-fire: a stamped row a person created (createdby a person, or on a person's behalf) gives no zone, whatever zone it carries")]
    public void AStampedRowAPersonCreated_GivesNoZone()
    {
        // A Core User can POST a sprk_event with origin Engine, the four stamps and a zone of their own: the stamps are not field-secured.
        var byAPerson = EngineTask("Pacific/Kiritimati");
        byAPerson[RunRecorder.CreatedByColumn] = new EntityReference("systemuser", Person);
        var onBehalf = EngineTask("Pacific/Kiritimati");
        onBehalf[RunRecorder.CreatedOnBehalfByColumn] = new EntityReference("systemuser", Person);
        var noCreator = EngineTask("Pacific/Kiritimati");
        noCreator.Attributes.Remove(RunRecorder.CreatedByColumn);

        foreach (var row in new[] { byAPerson, onBehalf, noCreator })
        {
            EngineEventColumns.IsEngineStamped(row).Should().BeTrue("the test's premise: the row carries every stamp");
            var read = EngineEventColumns.ReadOfficeTimeZone(row, App);
            read.Zone.Should().BeNull();
            read.ReasonCode.Should().Be(EngineEventColumns.OfficeZoneNotEngineTaskCode);
        }

        EngineEventColumns.ReadOfficeTimeZone(EngineTask("Europe/Berlin"), Guid.Empty).ReasonCode
            .Should().Be(EngineEventColumns.OfficeZoneNotEngineTaskCode, "no application identity, no engine row");
    }

    [Fact(DisplayName = "411-pre pass 1 must-fire: a stamped row the BFF created FOR a person (sprk_createdbyperson set) gives no zone")]
    public void AStampedRowCreatedForAPerson_GivesNoZone()
    {
        var forAPerson = EngineTask("Pacific/Kiritimati");
        forAPerson[RecordCreatorPersonColumn.LogicalName] = new EntityReference("systemuser", Person);

        var read = EngineEventColumns.ReadOfficeTimeZone(forAPerson, App);

        read.Zone.Should().BeNull();
        read.ReasonCode.Should().Be(EngineEventColumns.OfficeZoneNotEngineTaskCode);
    }

    [Theory(DisplayName = "411-pre must-fire: an engine Task with no zone gives none (a Task created before the column, or zone unknown at create)")]
    [InlineData(null)]
    [InlineData("")]
    public void AMissingZone_GivesNone(string? id)
    {
        var read = EngineEventColumns.ReadOfficeTimeZone(EngineTask(id), App);

        read.Zone.Should().BeNull("there is no UTC or server-zone fallback");
        read.ReasonCode.Should().Be(EngineEventColumns.OfficeZoneMissingCode);
    }

    [Theory(DisplayName = "411-pre must-fire: a malformed zone gives none, never trimmed or case-folded into a zone")]
    [InlineData(" Europe/Berlin")]
    [InlineData("Europe/Berlin ")]
    [InlineData("   ")]
    [InlineData("Europe/Berlin\n")]
    [InlineData("Europe\\Berlin")]
    [InlineData("Europe/Berlin;UTC")]
    [InlineData("Europe/Bérlin")]
    public void AMalformedZone_GivesNone(string id)
    {
        var read = EngineEventColumns.ReadOfficeTimeZone(EngineTask(id), App);

        read.Zone.Should().BeNull(id);
        read.ReasonCode.Should().Be(EngineEventColumns.OfficeZoneInvalidCode, id);
    }

    [Fact(DisplayName = "411-pre must-fire: a value longer than the column gives none")]
    public void ATooLongZone_GivesNone()
    {
        var id = "Europe/" + new string('A', EngineEventColumns.OfficeTimeZoneMaxLength);

        EngineEventColumns.ReadOfficeTimeZone(EngineTask(id), App).ReasonCode.Should().Be(EngineEventColumns.OfficeZoneInvalidCode);
    }

    [Theory(DisplayName = "411-pre must-fire: an id that is not a zone of the pinned TZDB gives none, and never UTC or the server's zone")]
    [InlineData("Europe/Atlantis")]
    [InlineData("europe/berlin")]
    [InlineData("EUROPE/BERLIN")]
    [InlineData("UTC+01")]
    [InlineData("UTC+01:00")]
    [InlineData("Eastern Standard Time")]
    [InlineData("Local")]
    public void AnUnknownZone_GivesNone(string id)
    {
        var read = EngineEventColumns.ReadOfficeTimeZone(EngineTask(id), App);

        read.Zone.Should().BeNull(id);
        read.ReasonCode.Should().BeOneOf([EngineEventColumns.OfficeZoneUnknownCode, EngineEventColumns.OfficeZoneInvalidCode], id);
    }

    [Fact(DisplayName = "411-pre: the stamp column is writer-only and as wide as the calendar loader's zone limit")]
    public void TheColumn_IsWriterOnlyAndSized()
    {
        EngineEventColumns.OfficeTimeZone.Should().Be("sprk_officetimezone");
        EngineEventColumns.WriterOnly.Should().Contain("sprk_officetimezone");
        EngineEventColumns.OfficeTimeZoneMaxLength.Should().Be(64);
    }

    /// <summary>
    /// A stored engine Task (origin Engine and the four required stamps, created by <see cref="App"/> for nobody) carrying <paramref name="zone"/>,
    /// or no zone column for null.
    /// </summary>
    private static Entity EngineTask(string? zone)
    {
        var row = new Entity(EngineEventColumns.Table, Guid.NewGuid())
        {
            [EngineEventColumns.Source] = new OptionSetValue(EngineEventColumns.EngineSourceValue),
            [EngineEventColumns.RuleKey] = "US-PAT-NONFINAL-RESPONSE",
            [EngineEventColumns.RuleVersion] = "3",
            [EngineEventColumns.ReleaseId] = "docketing/us/2027.Q1.1",
            [EngineEventColumns.ContentHash] = Hash,
            [RunRecorder.CreatedByColumn] = new EntityReference("systemuser", App),
        };
        if (zone is not null)
            row[EngineEventColumns.OfficeTimeZone] = zone;
        return row.Sealed();
    }
}
