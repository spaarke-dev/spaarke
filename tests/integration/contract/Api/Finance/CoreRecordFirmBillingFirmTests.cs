using FluentAssertions;
using Microsoft.AspNetCore.Http;
using Microsoft.Xrm.Sdk;
using Sprk.Bff.Api.Services.Finance;
using Sprk.Bff.Api.Services.Finance.Submission;
using Xunit;
using World = Sprk.Bff.Api.Tests.Api.Finance.CoreRecordFirmEndpointContractTests.FirmWorld;

namespace Sprk.Bff.Api.Tests.Api.Finance;

/// <summary>
/// ebilling-r1 DEF-073 (GitHub #3364): the firm-assign route also sets the record's Billing firm (<c>sprk_billingfirm</c>) to the added firm
/// WHEN it is empty, in the SAME conditional write as the slot. Never overwrites a non-empty Billing firm; a remove never touches it; the
/// 200 body is the one the route always answered. Runs the REAL <see cref="CoreRecordFirmAssignmentService"/> over the 095g firm world.
/// </summary>
public sealed class CoreRecordFirmBillingFirmTests
{
    private static readonly Guid MatterId = CoreRecordFirmEndpointContractTests.MatterId;
    private static readonly Guid FirmA = CoreRecordFirmEndpointContractTests.FirmA;
    private static readonly Guid FirmB = CoreRecordFirmEndpointContractTests.FirmB;
    private static readonly Guid CallerOid = Guid.Parse("095f0000-0000-4000-8000-0000000000aa");

    private static string BillingColumn => CoreRecordFirmAssignmentService.BillingFirmColumn;

    private static Task<CoreRecordFirmAssignResult> Assign(
        World world, Guid? add, Guid? remove = null, Guid? confirmRevoke = null,
        InvoiceCoreRecordKind kind = InvoiceCoreRecordKind.Matter, Guid? recordId = null) =>
        world.Service().AssignFirmAsync(
            new InvoiceCoreRecord(kind, recordId ?? MatterId), add, remove, confirmRevoke, CallerOid.ToString("D"),
            (_, _) => Task.FromResult<bool?>(true), CancellationToken.None);

    private static Guid? BillingOf(Dictionary<string, object> fields) =>
        fields.TryGetValue(BillingColumn, out var value) && value is EntityReference reference ? reference.Id : null;

    // ── must fire ──

    [Fact(DisplayName = "DEF-073 must-fire: an add onto a record with no Billing firm sets it to the added firm, in the SAME single write as the slot")]
    public async Task Add_WithNoBillingFirm_SetsItInTheSameWrite()
    {
        var world = new World();
        world.Matter(MatterId);

        var result = await Assign(world, add: FirmA);

        result.Status.Should().Be(StatusCodes.Status200OK);
        result.Body!.Changed.Should().BeTrue();
        var write = world.Writes.Should().ContainSingle("one conditional write carries the slot and the Billing firm").Subject;
        write.Fields.Should().ContainKey(CoreRecordFirmAssignmentService.Slot1Column);
        BillingOf(write.Fields).Should().Be(FirmA);
        world.SlotsOf(MatterId).Should().Be((FirmA, null));
        world.BillingFirmOf(MatterId).Should().Be(FirmA);
    }

    [Fact(DisplayName = "DEF-073 must-fire: the 200 body is the same shape (the slots, the firms, the notice); nothing new in it")]
    public async Task Add_Answer_HasTheSameShape()
    {
        var world = new World();
        world.Matter(MatterId);

        var result = await Assign(world, add: FirmA);

        var body = result.Body!;
        body.Assigned.Should().ContainSingle().Which.FirmId.Should().Be(FirmA);
        body.Firms.Should().NotBeNull();
        body.Notice.Should().Contain("Firm A");
        typeof(CoreRecordFirmAssignResponse).GetProperties().Select(p => p.Name)
            .Should().BeEquivalentTo("Changed", "Firms", "Assigned", "Access", "RecordActive", "Notice");
    }

    [Theory(DisplayName = "DEF-073 must-fire: matter, project and work assignment each get the Billing firm")]
    [InlineData(InvoiceCoreRecordKind.Matter)]
    [InlineData(InvoiceCoreRecordKind.Project)]
    [InlineData(InvoiceCoreRecordKind.WorkAssignment)]
    public async Task Add_SetsBillingFirm_OnEveryCoreRecordKind(InvoiceCoreRecordKind kind)
    {
        var world = new World();
        var id = kind switch
        {
            InvoiceCoreRecordKind.Matter => MatterId,
            InvoiceCoreRecordKind.Project => CoreRecordFirmEndpointContractTests.ProjectId,
            _ => CoreRecordFirmEndpointContractTests.WorkAssignmentId,
        };
        world.Matter(MatterId);
        world.FiledMatter(CoreRecordFirmEndpointContractTests.ParentMatterId, secure: false);
        if (kind == InvoiceCoreRecordKind.Project)
        {
            world.Project(id, CoreRecordFirmEndpointContractTests.ParentMatterId);
        }
        else if (kind == InvoiceCoreRecordKind.WorkAssignment)
        {
            world.WorkAssignment(id, CoreRecordFirmEndpointContractTests.ParentMatterId);
        }

        var result = await Assign(world, add: FirmA, kind: kind, recordId: id);

        result.Status.Should().Be(StatusCodes.Status200OK);
        world.BillingFirmOf(id).Should().Be(FirmA);
        world.Writes.Should().ContainSingle().Which.Fields.Should().ContainKey(BillingColumn);
    }

    [Fact(DisplayName = "DEF-073 must-fire: a replace onto a record with no Billing firm sets it to the NEW firm (it is an add that lands in a slot)")]
    public async Task Replace_WithNoBillingFirm_SetsItToTheNewFirm()
    {
        var world = new World();
        world.Matter(MatterId, slot1: FirmA);

        var result = await Assign(world, add: FirmB, remove: FirmA, confirmRevoke: FirmA);

        result.Status.Should().Be(StatusCodes.Status200OK);
        world.SlotsOf(MatterId).Should().Be((FirmB, null));
        world.BillingFirmOf(MatterId).Should().Be(FirmB);
    }

    // ── must not fire ──

    [Fact(DisplayName = "DEF-073 must-not-fire: a Billing firm that is already set is never overwritten (the slot is still written)")]
    public async Task Add_WithABillingFirm_LeavesItAlone()
    {
        var world = new World();
        world.Matter(MatterId);
        world.SetBillingFirm(MatterId, FirmB);

        var result = await Assign(world, add: FirmA);

        result.Status.Should().Be(StatusCodes.Status200OK);
        var write = world.Writes.Should().ContainSingle().Subject;
        write.Fields.Should().ContainKey(CoreRecordFirmAssignmentService.Slot1Column).And.NotContainKey(BillingColumn);
        world.SlotsOf(MatterId).Should().Be((FirmA, null));
        world.BillingFirmOf(MatterId).Should().Be(FirmB);
    }

    [Fact(DisplayName = "DEF-073 must-not-fire: a replace never overwrites a Billing firm, even the replaced firm's")]
    public async Task Replace_WithABillingFirm_LeavesItAlone()
    {
        var world = new World();
        world.Matter(MatterId, slot1: FirmA);
        world.SetBillingFirm(MatterId, FirmA);

        var result = await Assign(world, add: FirmB, remove: FirmA, confirmRevoke: FirmA);

        result.Status.Should().Be(StatusCodes.Status200OK);
        world.SlotsOf(MatterId).Should().Be((FirmB, null));
        world.BillingFirmOf(MatterId).Should().Be(FirmA, "the owner's rule is empty-only; a replace is not a reason to change a set Billing firm");
        world.Writes.Should().ContainSingle().Which.Fields.Should().NotContainKey(BillingColumn);
    }

    [Theory(DisplayName = "DEF-073 must-not-fire: a remove (clear) never touches the Billing firm, empty or set")]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Remove_NeverTouchesTheBillingFirm(bool billingSet)
    {
        var world = new World();
        world.Matter(MatterId, slot1: FirmA);
        if (billingSet)
        {
            world.SetBillingFirm(MatterId, FirmA);
        }

        var result = await Assign(world, add: null, remove: FirmA, confirmRevoke: FirmA);

        result.Status.Should().Be(StatusCodes.Status200OK);
        world.SlotsOf(MatterId).Should().Be((null, null));
        world.Writes.Should().ContainSingle().Which.Fields.Should().NotContainKey(BillingColumn);
        world.BillingFirmOf(MatterId).Should().Be(billingSet ? FirmA : null);
    }

    [Fact(DisplayName = "DEF-073 must-not-fire: a repeat of an add that is already in the slot writes nothing (no Billing firm write of its own)")]
    public async Task Repeat_OfAnAdd_WritesNothing()
    {
        var world = new World();
        world.Matter(MatterId, slot1: FirmA);

        var result = await Assign(world, add: FirmA);

        result.Status.Should().Be(StatusCodes.Status200OK);
        result.Body!.Changed.Should().BeFalse();
        world.Writes.Should().BeEmpty();
        world.BillingFirmOf(MatterId).Should().BeNull();
    }

    [Fact(DisplayName = "DEF-073 must-not-fire: a refusal writes neither the slot nor the Billing firm")]
    public async Task Refusal_WritesNothing()
    {
        var world = new World();
        world.Matter(MatterId, slot1: FirmB, slot2: CoreRecordFirmEndpointContractTests.FirmC);

        var result = await Assign(world, add: FirmA);

        result.Status.Should().Be(StatusCodes.Status409Conflict);
        result.Code.Should().Be(CoreRecordFirmCodes.SlotsFull);
        world.Writes.Should().BeEmpty();
        world.BillingFirmOf(MatterId).Should().BeNull();
    }

    [Fact(DisplayName = "DEF-073: a Billing firm another writer sets between the read and the write is not overwritten (the re-plan reads it again)")]
    public async Task ConcurrentBillingFirm_IsNotOverwritten()
    {
        var world = new World();
        world.Matter(MatterId);
        world.BeforeWrite = attempt =>
        {
            if (attempt == 1)
            {
                world.SetBillingFirm(MatterId, FirmB);
                world.BumpVersion(MatterId);
            }
        };

        var result = await Assign(world, add: FirmA);

        result.Status.Should().Be(StatusCodes.Status200OK);
        world.WriteAttempts.Should().Be(2, "the first write mismatched, the re-plan wrote once");
        world.Writes.Should().ContainSingle().Which.Fields.Should().NotContainKey(BillingColumn);
        world.SlotsOf(MatterId).Should().Be((FirmA, null));
        world.BillingFirmOf(MatterId).Should().Be(FirmB);
    }
}
