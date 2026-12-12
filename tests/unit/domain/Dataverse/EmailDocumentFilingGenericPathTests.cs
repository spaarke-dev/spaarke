// KEEP path classification (ADR-038 §2 + tests/CLAUDE.md):
//   - Category: `domain`
//   - Path:     `tests/unit/domain/Dataverse/**`
//   - Justification: spaarkeai-word-add-in-r1 task 154 (review findings M3 and R1-K2) — how the two generic update paths (the
//     playbook output mapping's DataverseUpdateHandler and the Update Record node's UpdateRecordActionCore) answer the email-document
//     mirror's two outcomes on a communication re-file.

using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Xrm.Sdk;
using Moq;
using Spaarke.Dataverse;
using Sprk.Bff.Api.Services.Ai.Nodes;
using Sprk.Bff.Api.Services.Communication;
using Sprk.Bff.Api.Services.Communication.Models;
using Sprk.Bff.Api.Services.Dataverse;
using Sprk.Bff.Api.Tests.AccessControl;
using Sprk.Bff.Api.Tests.DataMutation.Communication;
using Sprk.Bff.Api.Tests.TestInfrastructure;
using Xunit;
using FakeDirectory = Sprk.Bff.Api.Tests.TestInfrastructure.OwnershipDirectory;

namespace Sprk.Bff.Api.Tests.Domain.Dataverse;

/// <summary>
/// spaarkeai-word-add-in-r1 task 154: an email communication re-filed through a generic update path.
/// <list type="bullet">
/// <item>Review R1-K2: a re-file refused because the person may not read or append to a record the communication's email documents
/// would be filed to (<see cref="RecordOwnerResolution.MirrorTargetUnavailable"/>) answers exactly as a record this update refers to
/// that is not found (<see cref="DataverseUpdateHandler.RecordNotFoundRefusal"/>), as the field-mapping push answers it, and writes
/// nothing.</item>
/// <item>Review M3: a written re-file whose email documents could not all follow (<see cref="RecordOwnerResolution.DocumentFilingUnfinished"/>)
/// fails the call with <see cref="EmailDocumentFilingMirror.UnfinishedReasonCode"/> and its fixed sentence, after the change was
/// written.</item>
/// </list>
/// </summary>
/// <remarks>The REAL <see cref="RecordOwnershipResolver"/> over <see cref="FakeDirectory"/>; only the mirror's answer is stood in for
/// (a module boundary, ADR-038 §4; the mirror itself is <c>EmailDocumentFilingMirrorTests</c>).</remarks>
public class EmailDocumentFilingGenericPathTests
{
    private static readonly Guid MessageId = Guid.Parse("d1d1d1d1-0054-4054-8054-0000000003b3");
    private static readonly Guid MatterId = Guid.Parse("15415415-0000-4000-8000-0000000000c1");
    private static readonly Guid OtherMatterId = Guid.Parse("15415415-0000-4000-8000-0000000000c2");
    private static readonly Guid Person = FakeDirectory.CallerUserId;

    /// <summary>The refusal the mirror gives before anything is written; its reason names a record, so it must never surface.</summary>
    private static readonly RecordOwnerResolution MirrorRefusal =
        RecordOwnerResolution.Refused(RecordOwnerRefusal.ParentUnresolved, $"test: a record the documents would name {OtherMatterId:D}")
            with
        { MirrorTargetUnavailable = true };

    /// <summary>The body a missing <c>@odata.bind</c> target gets on a person's write (the field-mapping push's wording too).</summary>
    private static readonly string NotFoundBody =
        "The record, or a record this update refers to, was not found or could not be read; nothing was updated (record_owner_record_missing).";

    // ── DataverseUpdateHandler ───────────────────────────────────────────────────────────────────────────────────────────

    [Fact]
    public async Task UpdateHandler_ReFilingUnderARecordTheEmailDocumentsMayNotBeFiledTo_AnswersAsARecordNotFound_AndWritesNothing()
    {
        var world = World();
        var (handler, writes) = UpdateHandler(world, new MirrorAnswering(world.Resolver(), refuseBeforeWrite: MirrorRefusal));

        var act = () => handler.UpdateAsync("sprk_communication", MessageId, ReFile(), ConcurrencyMode.None, maxRetries: 1,
            CancellationToken.None, impersonateSystemUserId: Person);

        var refusal = (await act.Should().ThrowAsync<RecordOwnerUnresolvedException>()).Which;
        refusal.RefusalCode.Should().Be(RecordOwnerRefusal.RecordMissing);
        refusal.Message.Should().Be(NotFoundBody)
            .And.Be(DataverseUpdateHandler.RecordNotFoundRefusal("sprk_communication", Person, refersToOtherRecord: true).Message);
        refusal.Message.Should().NotContain(OtherMatterId.ToString()).And.NotContain("test:");
        writes.Should().BeEmpty("nothing is written, the communication included");
        world.Assignments.Should().BeEmpty();
    }

    [Fact]
    public async Task Control_UpdateHandler_AnOwnerRefusalThatIsNotTheMirrors_KeepsItsOwnCode()
    {
        // Must-not-fire control: only the mirror's refusal is answered as not found.
        var world = World();
        var (handler, writes) = UpdateHandler(world, new MirrorAnswering(world.Resolver(),
            refuseBeforeWrite: RecordOwnerResolution.Refused(RecordOwnerRefusal.ParentUnresolved, "test: another refusal")));

        var act = () => handler.UpdateAsync("sprk_communication", MessageId, ReFile(), ConcurrencyMode.None, maxRetries: 1,
            CancellationToken.None, impersonateSystemUserId: Person);

        (await act.Should().ThrowAsync<RecordOwnerUnresolvedException>()).Which.RefusalCode.Should().Be(RecordOwnerRefusal.ParentUnresolved);
        writes.Should().BeEmpty();
    }

    [Fact]
    public async Task UpdateHandler_WhenTheEmailDocumentsCouldNotAllFollow_FailsWithRefileUnfinished_AfterTheChangeIsWritten()
    {
        var world = World();
        var (handler, writes) = UpdateHandler(world, new MirrorAnswering(world.Resolver(),
            afterWrite: answer => answer with { DocumentFilingUnfinished = true }));

        var act = () => handler.UpdateAsync("sprk_communication", MessageId, ReFile(), ConcurrencyMode.None, maxRetries: 1,
            CancellationToken.None, impersonateSystemUserId: Person);

        var failure = (await act.Should().ThrowAsync<RecordOwnerUnresolvedException>()).Which;
        failure.RefusalCode.Should().Be(EmailDocumentFilingMirror.UnfinishedReasonCode);
        failure.Message.Should().Be(EmailDocumentFilingMirror.UnfinishedMessage);
        writes.Should().ContainSingle("the communication's own change was written and stands");
        FiledTo(world).Should().Be(OtherMatterId);
    }

    [Fact]
    public async Task Control_UpdateHandler_WhenTheEmailDocumentsFollow_Succeeds()
    {
        var world = World();
        var (handler, writes) = UpdateHandler(world, new MirrorAnswering(world.Resolver()));

        await handler.UpdateAsync("sprk_communication", MessageId, ReFile(), ConcurrencyMode.None, maxRetries: 1,
            CancellationToken.None, impersonateSystemUserId: Person);

        writes.Should().ContainSingle();
        FiledTo(world).Should().Be(OtherMatterId);
    }

    // ── UpdateRecordActionCore (the Update Record node) ──────────────────────────────────────────────────────────────────

    [Fact]
    public async Task UpdateRecordNode_ReFilingUnderARecordTheEmailDocumentsMayNotBeFiledTo_AnswersAsARecordNotFound_AndWritesNothing()
    {
        var world = World();
        var writes = new List<Dictionary<string, object?>>();

        var act = () => UpdateRecordCore(world, new MirrorAnswering(world.Resolver(), refuseBeforeWrite: MirrorRefusal), writes)
            .UpdateAsync(ReFileInput(), CancellationToken.None);

        var refusal = (await act.Should().ThrowAsync<RecordOwnerUnresolvedException>()).Which;
        refusal.RefusalCode.Should().Be(RecordOwnerRefusal.RecordMissing);
        refusal.Message.Should().Be(NotFoundBody);
        refusal.Message.Should().NotContain(OtherMatterId.ToString()).And.NotContain("test:");
        writes.Should().BeEmpty();
        world.Assignments.Should().BeEmpty();
    }

    [Fact]
    public async Task Control_UpdateRecordNode_AnOwnerRefusalThatIsNotTheMirrors_KeepsItsOwnCode()
    {
        var world = World();
        var writes = new List<Dictionary<string, object?>>();

        var act = () => UpdateRecordCore(world, new MirrorAnswering(world.Resolver(),
                refuseBeforeWrite: RecordOwnerResolution.Refused(RecordOwnerRefusal.ParentUnresolved, "test: another refusal")), writes)
            .UpdateAsync(ReFileInput(), CancellationToken.None);

        (await act.Should().ThrowAsync<RecordOwnerUnresolvedException>()).Which.RefusalCode.Should().Be(RecordOwnerRefusal.ParentUnresolved);
        writes.Should().BeEmpty();
    }

    [Fact]
    public async Task UpdateRecordNode_WhenTheEmailDocumentsCouldNotAllFollow_FailsWithRefileUnfinished_AfterTheChangeIsWritten()
    {
        var world = World();
        var writes = new List<Dictionary<string, object?>>();

        var act = () => UpdateRecordCore(world, new MirrorAnswering(world.Resolver(),
                afterWrite: answer => answer with { DocumentFilingUnfinished = true }), writes)
            .UpdateAsync(ReFileInput(), CancellationToken.None);

        var failure = (await act.Should().ThrowAsync<RecordOwnerUnresolvedException>()).Which;
        failure.RefusalCode.Should().Be(EmailDocumentFilingMirror.UnfinishedReasonCode);
        failure.Message.Should().Be(EmailDocumentFilingMirror.UnfinishedMessage);
        writes.Should().ContainSingle("the communication's own change was written and stands");
        FiledTo(world).Should().Be(OtherMatterId);
    }

    [Fact]
    public async Task Control_UpdateRecordNode_WhenTheEmailDocumentsFollow_Succeeds()
    {
        var world = World();
        var writes = new List<Dictionary<string, object?>>();

        await UpdateRecordCore(world, new MirrorAnswering(world.Resolver()), writes).UpdateAsync(ReFileInput(), CancellationToken.None);

        writes.Should().ContainSingle();
        FiledTo(world).Should().Be(OtherMatterId);
    }

    // ── Helpers ──────────────────────────────────────────────────────────────────────────────────────────────────────────

    /// <summary>The REAL resolver, with the mirror's answer on the communication's re-file stood in for.</summary>
    private sealed class MirrorAnswering(
        IRecordOwnershipResolver inner,
        Func<RecordOwnerResolution, RecordOwnerResolution>? afterWrite = null,
        RecordOwnerResolution? refuseBeforeWrite = null) : IRecordOwnershipResolver
    {
        public Task<Guid?> ResolveOwningTeamAsync(RecordOwnershipContext context, CancellationToken ct) =>
            inner.ResolveOwningTeamAsync(context, ct);

        public Task<RecordOwnerResolution> ResolveOwnerAsync(RecordOwnershipContext context, CancellationToken ct) =>
            inner.ResolveOwnerAsync(context, ct);

        public async Task<RecordOwnerResolution> ReparentAsync(
            RecordReparent request, Func<CancellationToken, Task> applyChange, CancellationToken ct)
        {
            var isTheCommunication = request.EntityLogicalName == "sprk_communication";
            if (isTheCommunication && refuseBeforeWrite is not null)
                return refuseBeforeWrite;

            var answer = await inner.ReparentAsync(request, applyChange, ct);
            return isTheCommunication && afterWrite is not null ? afterWrite(answer) : answer;
        }
    }

    /// <summary>An email communication filed under <see cref="MatterId"/>, and the ordinary matter it is re-filed to.</summary>
    private static FakeDirectory World() => FakeDirectory.Standard()
        .WithOrdinaryRoot("sprk_matter", MatterId)
        .WithRecord("sprk_matter", OtherMatterId, FakeDirectory.CustomerChildBu, isSecure: false, owningTeam: FakeDirectory.CustomerChildTeam)
        .WithMessageFiledUnder(MatterId, FakeDirectory.ChildBu, FakeDirectory.ChildTeam, type: CommunicationType.Email);

    private static Dictionary<string, object?> ReFile() => new()
    {
        ["sprk_RegardingMatter@odata.bind"] = $"/sprk_matters({OtherMatterId:D})",
    };

    private static UpdateRecordActionInput ReFileInput() => new(
        "sprk_communication", MessageId, FieldMappings: null, LegacyFields: null,
        Lookups: [new RenderedLookup("sprk_RegardingMatter", "sprk_matter", OtherMatterId.ToString("D"))],
        ImpersonateSystemUserId: Person);

    private static Guid? FiledTo(FakeDirectory world) =>
        world.Row("sprk_communication", MessageId).GetAttributeValue<EntityReference>("sprk_regardingmatter")?.Id;

    private static (DataverseUpdateHandler Handler, List<Dictionary<string, object?>> Writes) UpdateHandler(
        FakeDirectory world, IRecordOwnershipResolver resolver)
    {
        var writes = new List<Dictionary<string, object?>>();
        var handler = new DataverseUpdateHandler(
            FieldWrites(world, writes), PrivateMessageGuardFixtures.NoPrivateMessage(),
            new Sprk.Bff.Api.Tests.Integration.DataMutation.CoreAncestorStamping.StampWorld().Restamper,
            resolver, SecureRootFilingGateFixtures.NothingSecure(), NullLogger<DataverseUpdateHandler>.Instance,
            SecureChildReconcilerFixtures.OverEmptyWorld());
        return (handler, writes);
    }

    private static UpdateRecordActionCore UpdateRecordCore(
        FakeDirectory world, IRecordOwnershipResolver resolver, List<Dictionary<string, object?>> writes) =>
        new(
            FieldWrites(world, writes),
            new ServiceCollection()
                .AddSingleton(new Sprk.Bff.Api.Tests.Integration.DataMutation.CoreAncestorStamping.StampWorld().Restamper)
                .AddSingleton(resolver)
                .AddSingleton(EntitySetNameFixtures.Mock().AnsweringNoPrivateMessage().Object)
                .BuildServiceProvider()
                .GetRequiredService<IServiceScopeFactory>(),
            NullLogger.Instance);

    /// <summary>The path's own PATCH, landed on the directory row (the resolver reads the row after it).</summary>
    private static IFieldMappingDataverseService FieldWrites(FakeDirectory world, List<Dictionary<string, object?>> writes)
    {
        var fields = new Mock<IFieldMappingDataverseService>(MockBehavior.Strict);
        fields
            .Setup(f => f.UpdateExistingRecordFieldsAsync(
                It.IsAny<string>(), It.IsAny<Guid>(), It.IsAny<Dictionary<string, object?>>(), It.IsAny<Guid?>(), It.IsAny<CancellationToken>()))
            .Callback<string, Guid, Dictionary<string, object?>, Guid?, CancellationToken>((t, id, f, _, _) =>
            {
                writes.Add(f);
                world.ApplyPatch(t, id, f);
            })
            .Returns(Task.CompletedTask);
        return fields.Object;
    }
}
