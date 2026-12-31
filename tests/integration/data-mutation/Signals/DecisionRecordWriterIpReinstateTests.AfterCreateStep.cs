using FluentAssertions;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Messages;
using Moq;
using Sprk.Bff.Api.Services.Dataverse;
using Sprk.Bff.Api.Tests.Integration.DataMutation.CoreAncestorStamping;
using Sprk.Bff.Api.Tests.Services.Signals;
using Xunit;

namespace Sprk.Bff.Api.Tests.Integration.DataMutation.Signals;

/// <summary>#4948: a record committed with the right runs the same after-create step, once, after the commit.</summary>
public sealed partial class DecisionRecordWriterIpReinstateTests
{
    private static readonly Guid AfterCreateNewFamily = Guid.Parse("49480000-0000-4000-8000-0000000000f2");

    /// <summary>The transaction stores the record it creates, as Dataverse does.</summary>
    private static void CommitsInto(DecisionRecordWriterTests.Harness h, StampWorld world) => h.Org
        .Setup(o => o.ExecuteAsync(It.IsAny<ExecuteTransactionRequest>(), It.IsAny<CancellationToken>()))
        .Callback<OrganizationRequest, CancellationToken>((r, _) =>
        {
            var target = ((ExecuteTransactionRequest)r).Requests.OfType<CreateRequest>().Single().Target;
            world.Store(target, target.Id);
        })
        .ReturnsAsync(new ExecuteTransactionResponse());

    /// <summary>The right is in <see cref="AfterCreateNewFamily"/> once the record is committed.</summary>
    private static StampWorld RefiledRight() => new StampWorld()
        .WithColumn("sprk_decisionrecord", "sprk_regardingipright").WithColumn("sprk_decisionrecord", "sprk_regardingipfamily")
        .Row("sprk_ipright", RightId,
            [("sprk_familyid", "sprk_ipfamily", AfterCreateNewFamily), ("sprk_regardingipfamily", "sprk_ipfamily", AfterCreateNewFamily)]);

    [Fact]
    public async Task AfterCommit_TheStepRunsBeforeTheOwnerReadBack()
    {
        var world = RefiledRight();
        var (h, writer) = World(world.AfterWriteRestamp);
        CommitsInto(h, world);
        h.Ownership.Setup(r => r.ResolveOwnerAsync(It.IsAny<RecordOwnershipContext>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((RecordOwnershipContext c, CancellationToken _) =>
                DecisionRecordWriterTests.SecureOwner with { CreatedByPerson = c.RequestedBy?.SystemUserId });
        var record = await writer.BuildIpReinstateDecisionAsync(Facts(), Person, Now, default);
        var seen = DecisionRecordWriterTests.AtTheOwnerReadBack(
            h, () => world.Lookup("sprk_decisionrecord", record.RecordId, "sprk_regardingipfamily"));

        await writer.CommitIpReinstateAsync(record, Opening(), default);

        seen.Should().Equal(AfterCreateNewFamily);
    }

    [Fact]
    public async Task AfterCommit_ARightRefiledDuringIt_TheStampEndsOnItsNewFamily_AndNothingElseIsWritten()
    {
        var world = RefiledRight();
        var (h, writer) = World(world.AfterWriteRestamp);
        CommitsInto(h, world);
        var record = await writer.BuildIpReinstateDecisionAsync(Facts(), Person, Now, default);

        await writer.CommitIpReinstateAsync(record, Opening(), default);

        var created = world.Created.Single();
        created.GetAttributeValue<EntityReference>("sprk_regardingipfamily").Id.Should().Be(FamilyId, "the stamp as derived before the commit");
        var stored = world.RowOf("sprk_decisionrecord", record.RecordId);
        stored.GetAttributeValue<EntityReference>("sprk_regardingipfamily").Id.Should().Be(AfterCreateNewFamily);
        AfterCreateSteps.BesidesTheStamp(stored).Should().BeEquivalentTo(AfterCreateSteps.BesidesTheStamp(created),
            "the recorded core record, the owner and the fact snapshot are the decision's own");
    }

    [Theory]
    [InlineData(AfterCreateSteps.Throws)]
    [InlineData(AfterCreateSteps.Fails)]
    [InlineData(AfterCreateSteps.DoesNotEnd)]
    public async Task AfterCommit_AStepThatDoesNotFinish_LeavesTheCommitAsItIs_WithOneWarning(string state)
    {
        var (h, writer) = World(AfterCreateSteps.Of(state));
        CommitsInto(h, new StampWorld());
        var record = await writer.BuildIpReinstateDecisionAsync(Facts(), Person, Now, default);

        await writer.Awaiting(_ => writer.CommitIpReinstateAsync(record, Opening(), default)).Should().NotThrowAsync();

        h.Org.Verify(o => o.ExecuteAsync(It.IsAny<ExecuteTransactionRequest>(), It.IsAny<CancellationToken>()), Times.Once);
        h.Log.Entries.Where(e => e.Message.Contains("core-ancestor stamp")).Should().ContainSingle()
            .Which.Message.Should().Contain(record.RecordId.ToString()).And.NotContain(AfterCreateSteps.FaultText);
    }
}
