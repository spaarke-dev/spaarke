using System.ServiceModel;
using FluentAssertions;
using Microsoft.Xrm.Sdk;
using Moq;
using Sprk.Bff.Api.Infrastructure.ExternalAccess;
using Sprk.Bff.Api.Models;
using Sprk.Bff.Api.Services.Intake;
using Sprk.Bff.Api.Services.Jobs;
using Xunit;

namespace Sprk.Bff.Api.Tests.Integration.DataMutation.Intake;

/// <summary>
/// spaarke-ai-platform-consolidation-r1 task 063d: a run whose first send failed is held (<c>IntakeRunStarter.HoldUnsentRunAsync</c>). When the
/// hold's claim is refused on the row version, the run is read again: what that second read shows decides the answer. The successful retry
/// is in <see cref="FrontDoorIntakeTests"/>.
/// </summary>
/// <remarks>Maintain-class (ADR-038, <c>tests/integration/data-mutation/**</c>).</remarks>
public sealed class IntakeUnsentRunHoldRereadTests
{
    private static readonly Guid Requester = Guid.Parse("063d0000-0000-4000-8000-00000000c0a1");
    private static readonly Guid First = Guid.Parse("063d0000-0000-4000-8000-0000000000d1");
    private static readonly Guid Second = Guid.Parse("063d0000-0000-4000-8000-0000000000d2");

    private static Guid RunId => IntakeRunStore.RunIdFor(IntakeRunTestBed.RequestId, FrontDoorIntake.PassKey);

    private static IntakeRunTestBed Bed()
    {
        var bed = new IntakeRunTestBed(intakeStage: null);
        var request = bed.Dataverse.Get(IntakeRunStore.RequestEntity, IntakeRunTestBed.RequestId);
        request.Attributes.Remove(IntakeRunStore.RequestChannel);
        bed.Dataverse.Seed(request);
        foreach (var documentId in new[] { First, Second })
        {
            bed.Dataverse.Seed(new Entity(IntakeRunStore.DocumentEntity, documentId)
            {
                ["statecode"] = new OptionSetValue(0),
                ["createdon"] = new DateTime(2026, 12, 2, 9, 0, 0, DateTimeKind.Utc),
                [IntakeRunStore.DocumentRequest] = new EntityReference(IntakeRunStore.RequestEntity, IntakeRunTestBed.RequestId),
                [IntakeRunStore.DocumentCreatedByContact] = new EntityReference("contact", Requester),
            });
        }

        return bed;
    }

    private static Task<FrontDoorSubmitResult> Submit(IntakeRunTestBed bed, CancellationToken ct = default) =>
        new FrontDoorIntake(bed.Store, bed.Jobs.Object, bed.CreateClassifier(), bed.Time, bed.Logs.CreateLogger<FrontDoorIntake>()).SubmitAsync(
            IntakeRunTestBed.RequestId,
            new CallerPrincipal
            {
                Plane = CallerPrincipalPlane.Workforce,
                ContactId = Requester,
                SystemUserId = null,
                Email = "staff@customer.test",
                ProjectAccess = Array.Empty<CallerProjectAccess>(),
            },
            [First], [], "trace-1", (_, _) => Task.FromResult<bool?>(true), ct);

    private static void SendFails(IntakeRunTestBed bed, Action before) =>
        bed.Jobs.Setup(j => j.SubmitJobAsync(It.IsAny<JobContract>(), It.IsAny<CancellationToken>()))
            .Callback(before)
            .ThrowsAsync(new InvalidOperationException("synthetic queue fault"));

    /// <summary>After the hold's first read, <paramref name="change"/> is written to the row (its version moves on, so the claim is refused).</summary>
    private static Func<int> ChangeAfterTheFirstRead(IntakeRunTestBed bed, Action<IntakeRunState> change, Exception? secondRead = null)
    {
        var reads = 0;
        bed.Dataverse.RunReadGate = () =>
        {
            var read = Interlocked.Increment(ref reads);
            if (read == 1)
            {
                var row = bed.Dataverse.Get(IntakeRunStore.RunEntity, RunId);
                var state = IntakeRunState.Parse(row.GetAttributeValue<string>(IntakeRunStore.RunState));
                change(state);
                row[IntakeRunStore.RunState] = state.Serialize();
                bed.Dataverse.Seed(row);
            }

            return read == 2 && secondRead is not null ? Task.FromException(secondRead) : Task.CompletedTask;
        };
        return () => reads;
    }

    [Fact]
    public async Task TheRunIsGoneOnTheReread_IsUnavailable_NeverAccepted()
    {
        var bed = Bed();
        Func<int> reads = () => 0;
        SendFails(bed, () => reads = ChangeAfterTheFirstRead(bed, _ => { }, new FaultException<OrganizationServiceFault>(
            new OrganizationServiceFault { ErrorCode = -2147220969 }, "does not exist")));

        var result = await Submit(bed);

        result.Outcome.Should().Be(FrontDoorSubmitOutcome.Unavailable, "no run exists for this submit");
        reads().Should().Be(2);
        bed.Dataverse.RunReadGate = null;
        bed.Run(RunId).State.Held.Should().BeNull();
    }

    [Fact]
    public async Task TheRunHoldsAnotherSubmitsDocumentsOnTheReread_IsUnavailable_AndThatRunIsLeftAlone()
    {
        // #4546, seen only on the second read: Accepted would drop this submit's documents without a word.
        var bed = Bed();
        using var caller = new CancellationTokenSource();
        Func<int> reads = () => 0;
        bed.Dataverse.Mock
            .Setup(s => s.CreateAsync(It.Is<Entity>(e => e.LogicalName == IntakeRunStore.RunEntity), It.IsAny<CancellationToken>()))
            .Returns((Entity entity, CancellationToken _) =>
            {
                bed.Dataverse.Seed(entity);
                reads = ChangeAfterTheFirstRead(bed, state => state.SubjectDocumentIds = [Second]);
                caller.Cancel();
                throw new OperationCanceledException(caller.Token);
            });

        var result = await Submit(bed, caller.Token);

        result.Outcome.Should().Be(FrontDoorSubmitOutcome.Unavailable);
        reads().Should().Be(2);
        bed.Dataverse.RunReadGate = null;
        var run = bed.Run(RunId);
        run.State.SubjectDocumentIds.Should().Equal(Second);
        run.State.Held.Should().BeNull();
        run.State.Claim.Should().BeNull();
    }

    [Fact]
    public async Task ADeliveryHoldsTheRunOnTheReread_IsAccepted_AndNotHeld()
    {
        var bed = Bed();
        var delivery = IntakeRunStore.ClaimOwner(Guid.NewGuid());
        Func<int> reads = () => 0;
        SendFails(bed, () => reads = ChangeAfterTheFirstRead(bed, state => state.Claim = new IntakeRunClaim(delivery, bed.Time.GetUtcNow())));

        var result = await Submit(bed);

        result.Should().Be(FrontDoorSubmitResult.Accepted(RunId));
        reads().Should().BeGreaterThanOrEqualTo(2);
        bed.Dataverse.RunReadGate = null;
        var run = bed.Run(RunId);
        run.State.Held.Should().BeNull();
        run.State.Claim!.Owner.Should().Be(delivery, "the delivery's claim is untouched");
    }
}
