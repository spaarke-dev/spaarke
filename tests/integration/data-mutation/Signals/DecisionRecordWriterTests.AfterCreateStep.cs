using FluentAssertions;
using Microsoft.Extensions.Logging;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Query;
using Moq;
using Sprk.Bff.Api.Services.Dataverse;
using Sprk.Bff.Api.Services.Signals;
using Sprk.Bff.Api.Services.Signals.Actions;
using Sprk.Bff.Api.Tests.Integration.DataMutation.CoreAncestorStamping;
using Sprk.Bff.Api.Tests.Services.Communication;
using Xunit;

namespace Sprk.Bff.Api.Tests.Services.Signals;

/// <summary>
/// #4948: a Decision Record created directly runs the same after-create step: its stamp ends on the subject's root as it is after the create,
/// nothing else of the record is written, and the step's outcome never changes the write's result.
/// </summary>
public sealed partial class DecisionRecordWriterTests
{
    private static readonly Guid AfterCreateCommunication = Guid.Parse("49480000-0000-4000-8000-0000000000c1");
    private static readonly Guid AfterCreateNewMatter = Guid.Parse("49480000-0000-4000-8000-0000000000a2");

    /// <summary>The subject is read under <c>MatterId</c>, and is under <see cref="AfterCreateNewMatter"/> once the record is created.</summary>
    private static (Harness H, StampWorld World) RefiledDuringTheCreate(RecordOwnerResolution? owner = null)
    {
        var world = new StampWorld().Row(
            "sprk_communication", AfterCreateCommunication, [("sprk_regardingmatter", "sprk_matter", AfterCreateNewMatter)]);
        var h = new Harness(owner, restamp: world.AfterWriteRestamp);
        h.Rows[("sprk_communication", AfterCreateCommunication)] = new Entity("sprk_communication", AfterCreateCommunication)
        {
            ["sprk_regardingmatter"] = new EntityReference("sprk_matter", MatterId),
        };
        h.BeforeCreate = e => world.Store(e, h.NewId);
        return (h, world);
    }

    [Fact]
    public async Task AfterCreate_ASubjectRefiledDuringTheCreate_TheStampEndsOnItsNewRoot_AndNothingElseIsWritten()
    {
        var (h, world) = RefiledDuringTheCreate();

        var result = await h.Writer.WriteAsync(Request(subject: new DecisionRecordRef("sprk_communication", AfterCreateCommunication)));

        result.RecordId.Should().Be(h.NewId);
        var created = world.Created.Single();
        created.GetAttributeValue<EntityReference>("sprk_regardingmatter").Id.Should().Be(MatterId, "the stamp as derived before the create");
        created.Attributes.Keys.Should().Contain(["sprk_corerecordtype", "sprk_corerecordid", "sprk_matter", "ownerid", "sprk_factsnapshot"]);

        var stored = world.RowOf("sprk_decisionrecord", h.NewId);
        stored.GetAttributeValue<EntityReference>("sprk_regardingmatter").Id.Should().Be(AfterCreateNewMatter);
        AfterCreateSteps.BesidesTheStamp(stored).Should().BeEquivalentTo(AfterCreateSteps.BesidesTheStamp(created),
            "the recorded core record, the matter, the owner and the fact snapshot are the decision's own");
    }

    /// <summary>What <paramref name="read"/> gives when the writer reads the record's owner back.</summary>
    internal static List<Guid?> AtTheOwnerReadBack(Harness h, Func<Guid?> read)
    {
        var seen = new List<Guid?>();
        h.Org.Setup(o => o.RetrieveAsync("sprk_decisionrecord", It.IsAny<Guid>(), It.IsAny<ColumnSet>(), It.IsAny<CancellationToken>()))
            .Callback(() => seen.Add(read()))
            .ReturnsAsync(() => new Entity("sprk_decisionrecord") { ["owningteam"] = new EntityReference("team", SecureTeam) });
        return seen;
    }

    internal static RecordOwnerResolution SecureOwner => Secure();

    [Fact]
    public async Task AfterCreate_TheStepRunsBeforeTheOwnerReadBack()
    {
        var (h, world) = RefiledDuringTheCreate(Secure());
        var seen = AtTheOwnerReadBack(h, () => world.Lookup("sprk_decisionrecord", h.NewId, "sprk_regardingmatter"));

        await h.Writer.WriteAsync(Request(subject: new DecisionRecordRef("sprk_communication", AfterCreateCommunication)));

        seen.Should().Equal(AfterCreateNewMatter);
    }

    [Fact]
    public async Task AfterCreate_ASubjectThatIsItselfACoreRecord_IsNotWrittenAgain()
    {
        var world = new StampWorld();
        var h = new Harness(restamp: world.AfterWriteRestamp);
        h.BeforeCreate = e => world.Store(e, h.NewId);

        await h.Writer.WriteAsync(Request(subject: new DecisionRecordRef("sprk_matter", MatterId)));

        world.Created.Single().GetAttributeValue<EntityReference>("sprk_regardingmatter").Id.Should().Be(MatterId);
        world.Patches.Should().BeEmpty();
    }

    [Theory]
    [InlineData(AfterCreateSteps.Throws, "InvalidOperationException")]
    [InlineData(AfterCreateSteps.Fails, "failures=1")]
    [InlineData(AfterCreateSteps.DoesNotEnd, "TimeoutException")]
    public async Task AfterCreate_AStepThatDoesNotFinish_LeavesTheResultAsItIs_WithOneWarning(string state, string named)
    {
        var h = new Harness(restamp: AfterCreateSteps.Of(state));

        var result = await h.Writer.WriteAsync(Request());

        result.RecordId.Should().Be(h.NewId);
        result.ResolvedSignalIds.Should().Equal(SignalA);
        h.Created.Should().ContainSingle();
        h.Log.Entries.Where(e => e.Message.Contains("core-ancestor stamp")).Should().ContainSingle()
            .Which.Should().Match<LogEntry>(e => e.Level == LogLevel.Warning
                && e.Message.Contains(named) && e.Message.Contains(h.NewId.ToString()) && !e.Message.Contains(AfterCreateSteps.FaultText));
    }

    /// <summary>The create reports this call's own derived id as taken (a create that committed and was sent again): the step runs as after a
    /// create. A record another attempt stored under another id is finished by whoever created it.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task AfterCreate_ACreateWhoseDerivedIdIsTaken_RunsTheStepForThisCallsOwnRecordOnly(bool own)
    {
        var world = new StampWorld().Row("sprk_invoice", InvoiceId, [("sprk_matter", "sprk_matter", AfterCreateNewMatter)]);
        var h = BillingHarness(derivedRecordIds: DerivedIdOptIn, restamp: world.AfterWriteRestamp);
        var storedId = Guid.Empty;
        h.BeforeCreate = e =>
        {
            storedId = own ? e.Id : Guid.NewGuid();
            var stored = WithId(StoredBillingRow(DecisionRecordWriter.BillingDecisionHash(Billing())), storedId);
            stored["sprk_regardingmatter"] = new EntityReference("sprk_matter", MatterId);
            world.Store(stored, storedId);
            h.Seeded.Add(stored);
            if (!own) throw Harness.DuplicateRecordFault();
        };

        var result = await h.Writer.WriteBillingDecisionAsync(Billing());

        result.AlreadyRecorded.Should().BeTrue();
        result.RecordId.Should().Be(storedId);
        world.RowOf("sprk_decisionrecord", storedId).GetAttributeValue<EntityReference>("sprk_regardingmatter").Id
            .Should().Be(own ? AfterCreateNewMatter : MatterId);
    }
}
