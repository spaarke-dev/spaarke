using FluentAssertions;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Time.Testing;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Messages;
using Moq;
using Spaarke.Rules.Data;
using Sprk.Bff.Api.Services.Dataverse;
using Sprk.Bff.Api.Services.Ip;
using Sprk.Bff.Api.Services.Signals;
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

    // ── A reinstatement found stored ─────────────────────────────────────────────────────────────────────────────────────────────

    /// <summary>The record as the trust check hands it over: its own facts and its own person.</summary>
    private static IpReinstatementTrust.Trusted Stored => new(Facts(), Person);

    private const string WrittenLine = "written with the reinstatement of IP right", DidNotRun = "the steps after its commit did not run";

    private static void SecurelyOwned(DecisionRecordWriterTests.Harness h) => h.Ownership
        .Setup(r => r.ResolveOwnerAsync(It.IsAny<RecordOwnershipContext>(), It.IsAny<CancellationToken>()))
        .Callback<RecordOwnershipContext, CancellationToken>((c, _) => h.OwnerAsks.Add(c))
        .ReturnsAsync((RecordOwnershipContext c, CancellationToken _) =>
            DecisionRecordWriterTests.SecureOwner with { CreatedByPerson = c.RequestedBy?.SystemUserId });

    /// <summary>With the record this request built, and with none: the stamp is settled, then the owner is read back, then the one line is logged.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task FoundStored_EachStepRunsOnce_InTheOrderOfACommit_AndNothingIsSent(bool builtByThisRequest)
    {
        var world = RefiledRight();
        var (h, writer) = World(world.AfterWriteRestamp);
        SecurelyOwned(h);
        var record = await writer.BuildIpReinstateDecisionAsync(Facts(), Person, Now, default);
        world.Store(record.Create, record.RecordId);
        h.OwnerAsks.Clear();
        var seen = DecisionRecordWriterTests.AtTheOwnerReadBack(
            h, () => world.Lookup("sprk_decisionrecord", record.RecordId, "sprk_regardingipfamily"));

        await writer.FinishStoredIpReinstateAsync(Stored, builtByThisRequest ? record : null);

        seen.Should().Equal(AfterCreateNewFamily);
        h.Log.Entries.Should().ContainSingle(e => e.Message.Contains(WrittenLine))
            .Which.Message.Should().Contain(record.RecordId.ToString()).And.Contain(RightId.ToString());
        h.Log.Entries.Should().NotContain(e => e.Level >= LogLevel.Warning);
        h.OwnerAsks.Select(a => a.RequestedBy?.SystemUserId).Should().Equal(builtByThisRequest ? [] : new Guid?[] { Person }, "the recorded person is the one asked about");
        var stored = world.RowOf("sprk_decisionrecord", record.RecordId);
        AfterCreateSteps.BesidesTheStamp(stored).Should().BeEquivalentTo(AfterCreateSteps.BesidesTheStamp(record.Create));
        NothingSent(h);
    }

    /// <summary>The expected owner is read back only when it is a Secure Record Owners team, as after a commit.</summary>
    [Fact]
    public async Task FoundStored_ARecordWithAnOrdinaryOwner_IsNotReadBack()
    {
        var world = RefiledRight();
        var (h, writer) = World(world.AfterWriteRestamp);
        var record = await writer.BuildIpReinstateDecisionAsync(Facts(), Person, Now, default);
        world.Store(record.Create, record.RecordId);

        await writer.FinishStoredIpReinstateAsync(Stored, built: null);

        world.Lookup("sprk_decisionrecord", record.RecordId, "sprk_regardingipfamily").Should().Be(AfterCreateNewFamily);
        h.Org.Verify(o => o.RetrieveAsync(It.IsAny<string>(), It.IsAny<Guid>(), It.IsAny<Microsoft.Xrm.Sdk.Query.ColumnSet>(), It.IsAny<CancellationToken>()), Times.Never);
        h.Log.Entries.Should().ContainSingle(e => e.Message.Contains(WrittenLine));
    }

    [Theory]
    [InlineData("the owner is refused", DecisionRecordRefusalReason.OwnerRefused)]
    [InlineData("the owner's look-up faults", DecisionRecordRefusalReason.OwnerResolutionFailed)]
    [InlineData("the right has no family", DecisionRecordRefusalReason.SubjectUnfileable)]
    [InlineData("the look-up does not end", nameof(TaskCanceledException))]
    public async Task FoundStored_ARowThatCannotBeBuiltAgain_RunsNoStep_WithOneWarningOfIdsAndACode(string why, string code)
    {
        var world = new StampWorld();
        var clock = new FakeTimeProvider(Now);
        var (h, writer) = World(world.AfterWriteRestamp, clock);
        var owner = h.Ownership.Setup(r => r.ResolveOwnerAsync(It.IsAny<RecordOwnershipContext>(), It.IsAny<CancellationToken>()));
        switch (why)
        {
            case "the owner is refused": owner.ReturnsAsync(RecordOwnerResolution.Refused(RecordOwnerRefusal.SecureOwnerTeamUnresolved, "scripted")); break;
            case "the owner's look-up faults": owner.ThrowsAsync(new TimeoutException("scripted")); break;
            case "the right has no family": h.Rows[("sprk_ipright", RightId)] = new Entity("sprk_ipright", RightId); break;
            default: owner.Returns(new TaskCompletionSource<RecordOwnerResolution>().Task); break;
        }

        var steps = writer.FinishStoredIpReinstateAsync(Stored, built: null);
        clock.Advance(IpProcessingJobStore.MaxLandingRead);
        await steps.WaitAsync(TimeSpan.FromSeconds(30));

        var line = h.Log.Entries.Should().ContainSingle(why).Which;
        line.Level.Should().Be(LogLevel.Warning);
        line.Message.Should().Contain(DidNotRun).And.Contain(code).And.Contain(RightId.ToString())
            .And.Contain(IpReinstateDecisionKey.RecordIdOf(RightId, Version).ToString()).And.NotContain("scripted");
        h.Org.Verify(o => o.RetrieveAsync(It.IsAny<string>(), It.IsAny<Guid>(), It.IsAny<Microsoft.Xrm.Sdk.Query.ColumnSet>(), It.IsAny<CancellationToken>()), Times.Never);
        world.Probes.Should().BeEmpty("the after-create step did not run");
        NothingSent(h);
    }

    [Fact]
    public async Task FoundStored_ABuildThatFaultsAfterTheTimeLimit_RaisesNoUnobservedTaskException()
    {
        const string marker = "a build that faults after its time limit";
        var unobserved = new System.Collections.Concurrent.ConcurrentQueue<string>();
        void OnUnobserved(object? sender, UnobservedTaskExceptionEventArgs e) => unobserved.Enqueue(e.Exception.ToString());

        TaskScheduler.UnobservedTaskException += OnUnobserved;
        try
        {
            // Everything that references the abandoned build ends with this call.
            await EndTheWaitThenFaultTheBuildAsync(marker);
            for (var i = 0; i < 3; i++)
            {
                GC.Collect();
                GC.WaitForPendingFinalizers();
            }
        }
        finally
        {
            TaskScheduler.UnobservedTaskException -= OnUnobserved;
        }

        unobserved.Should().NotContain(e => e.Contains(marker));
    }

    [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
    private static async Task EndTheWaitThenFaultTheBuildAsync(string marker)
    {
        var clock = new FakeTimeProvider(Now);
        var (h, writer) = World(clock: clock);
        var owner = new TaskCompletionSource<RecordOwnerResolution>();
        h.Ownership.Setup(r => r.ResolveOwnerAsync(It.IsAny<RecordOwnershipContext>(), It.IsAny<CancellationToken>())).Returns(owner.Task);

        var steps = writer.FinishStoredIpReinstateAsync(Stored, built: null);
        clock.Advance(IpProcessingJobStore.MaxLandingRead);
        await steps.WaitAsync(TimeSpan.FromSeconds(30));

        // On a pool thread the build runs on inside SetException, so it has faulted when this returns.
        await Task.Run(() => owner.SetException(new InvalidOperationException(marker)));
    }

    [Theory]
    [InlineData(AfterCreateSteps.Throws)]
    [InlineData(AfterCreateSteps.Fails)]
    [InlineData(AfterCreateSteps.DoesNotEnd)]
    public async Task FoundStored_AStepThatDoesNotFinish_StopsNothing_WithOneWarning(string state)
    {
        var (h, writer) = World(AfterCreateSteps.Of(state));

        await writer.Awaiting(w => w.FinishStoredIpReinstateAsync(Stored, built: null)).Should().NotThrowAsync();

        h.Log.Entries.Should().ContainSingle(e => e.Message.Contains("core-ancestor stamp")).Which.Message.Should().NotContain(AfterCreateSteps.FaultText);
        h.Log.Entries.Should().ContainSingle(e => e.Message.Contains(WrittenLine));
    }
}
