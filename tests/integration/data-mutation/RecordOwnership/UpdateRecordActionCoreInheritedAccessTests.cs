// KEEP path classification (ADR-038 §2 + tests/CLAUDE.md):
//   - Category: `data-mutation`
//   - Path:     `tests/integration/data-mutation/RecordOwnership/**`
//   - Justification: spaarkeai-word-add-in-r1 task 156c — the Update Record node's own re-file of an ordinary document
//     (UpdateRecordActionCore, the playbook node and ActionSeam's apply) refreshes the document's inherited Access Permission, as
//     the browser re-file routes do (RefileCompletionStep). Before 156c it never did: a document moved from a Standard matter to a
//     Restricted one stayed Standard until the reconcile job's next cycle.
//
// The REAL core, resolver and restamper run over EmailFilingMirrorWorld (Dataverse, the field-mapping write and the person's rights
// are the only doubles, ADR-038 §4).

using FluentAssertions;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Xrm.Sdk;
using Moq;
using Spaarke.Dataverse;
using Sprk.Bff.Api.Infrastructure.ExternalAccess;
using Sprk.Bff.Api.Services.Access;
using Sprk.Bff.Api.Services.Ai.Nodes;
using Sprk.Bff.Api.Services.Communication;
using Sprk.Bff.Api.Services.Dataverse;
using Sprk.Bff.Api.Tests.TestInfrastructure;
using Xunit;
using static Sprk.Bff.Api.Tests.Integration.DataMutation.RecordOwnership.EmailFilingMirrorWorld;

namespace Sprk.Bff.Api.Tests.Integration.DataMutation.RecordOwnership;

public sealed class UpdateRecordActionCoreInheritedAccessTests
{
    private static readonly Guid Person = OwnershipDirectory.CallerUserId;
    private static readonly Guid Ordinary = Guid.Parse("15615615-0000-4000-8000-000000000c11");
    private const AccessRights ReadAndAppendTo = AccessRights.Read | AccessRights.AppendTo;

    private readonly EmailFilingMirrorWorld _world = new();
    private readonly List<(string Table, Guid Id)> _writes = new();

    public UpdateRecordActionCoreInheritedAccessTests()
    {
        _world.AppOnly
            .Setup(e => e.GetEntitySetNameAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .Returns((string table, CancellationToken _) => Task.FromResult(table + "s"));
    }

    /// <summary>An ordinary document on <see cref="OldMatter"/>, both matters at the given levels, the document inheriting
    /// <paramref name="oldLevel"/> (its record says so).</summary>
    private void OrdinaryDocumentBetween(int oldLevel, int newLevel)
    {
        _world.Document(Ordinary, ("sprk_matter", MatterRef(OldMatter)));
        _world.Stamps
            .Add("sprk_matter", OldMatter, ("sprk_accesspermission", new OptionSetValue(oldLevel)))
            .Add("sprk_matter", NewMatter, ("sprk_accesspermission", new OptionSetValue(newLevel)));
        _world.Stamps.Set("sprk_document", Ordinary, "sprk_accesspermission", new OptionSetValue(oldLevel));
        _world.Stamps.Set("sprk_document", Ordinary, AccessInheritance.Column,
            new AccessInheritance([], false, oldLevel, false, null).Serialize());
    }

    /// <summary>The field-mapping write: lands on the world's row and, for the matter bind, in the stamp world.</summary>
    private IFieldMappingDataverseService FieldWrites()
    {
        var fields = new Mock<IFieldMappingDataverseService>(MockBehavior.Strict);
        fields
            .Setup(f => f.UpdateExistingRecordFieldsAsync(
                It.IsAny<string>(), It.IsAny<Guid>(), It.IsAny<Dictionary<string, object?>>(), It.IsAny<Guid?>(), It.IsAny<CancellationToken>()))
            .Callback<string, Guid, Dictionary<string, object?>, Guid?, CancellationToken>((table, id, payload, _, _) =>
            {
                _writes.Add((table, id));
                _world.Directory.ApplyPatch(table, id, payload);
                if (table == "sprk_document" && payload.ContainsKey("sprk_Matter@odata.bind"))
                    _world.Stamps.Set(table, id, "sprk_matter", MatterRef(NewMatter));
            })
            .Returns(Task.CompletedTask);
        return fields.Object;
    }

    private UpdateRecordActionCore Core()
    {
        var services = new ServiceCollection()
            .AddSingleton<IRecordOwnershipResolver>(_world.Resolver)
            .AddSingleton(_world.AppOnly.Object)
            .AddSingleton(_world.RightsOf(ReadAndAppendTo))
            .AddScoped(_ => _world.NewMirror())
            // Task 156c: a document's link change is read as the person, then asked the email-document write gate.
            .AddSingleton(EmailDocumentWriteGateFixtures.SeesEveryDocument())
            .AddScoped(_ => new EmailDocumentWriteGate(_world.AppOnly.Object, NullLogger<EmailDocumentWriteGate>.Instance));
        services.AddSingleton(_world.Restamper);
        return new UpdateRecordActionCore(
            FieldWrites(), services.BuildServiceProvider().GetRequiredService<IServiceScopeFactory>(), NullLogger.Instance);
    }

    // #4817: a person's confirmed update of a table that carries a standing grant makes the request forget its access reads.
    [Theory]
    [InlineData("sprk_organization", false, true)]
    [InlineData("sprk_organization", true, true)]
    [InlineData("sprk_document", false, false)]
    public async Task AWriteOfAnOrganization_MakesTheRequestForgetItsAccessReads_AlsoWhenTheWriteThrows(
        string table, bool writeThrows, bool forgets)
    {
        var fields = new Mock<IFieldMappingDataverseService>(MockBehavior.Strict);
        fields
            .Setup(f => f.UpdateExistingRecordFieldsAsync(
                table, Ordinary, It.IsAny<Dictionary<string, object?>>(), Person, It.IsAny<CancellationToken>()))
            .Returns(writeThrows ? Task.FromException(new HttpRequestException("the write timed out")) : Task.CompletedTask);
        var request = new DefaultHttpContext();
        var memo = RequestAccessMemo.For(request)!;
        await memo.GetOrReadAsync(
            RequestAccessMemo.StandingGrantKey("sprk_organization", Ordinary), _ => Task.FromResult(StandingGrantState.NotHeld),
            standing => standing.IsProven, CancellationToken.None);
        var accessor = new Mock<IHttpContextAccessor>();
        accessor.SetupGet(a => a.HttpContext).Returns(request);
        var scopes = new ServiceCollection().AddSingleton(accessor.Object).BuildServiceProvider().GetRequiredService<IServiceScopeFactory>();

        var update = () => new UpdateRecordActionCore(fields.Object, scopes, NullLogger.Instance).UpdateAsync(
            new UpdateRecordActionInput(table, Ordinary, FieldMappings: null,
                LegacyFields: new Dictionary<string, string?> { ["sprk_description"] = "Renamed" }, Lookups: null,
                ImpersonateSystemUserId: Person, PayloadSource: UpdateRecordPayloadSource.ConfirmedProposal),
            CancellationToken.None);
        if (writeThrows)
        {
            await update.Should().ThrowAsync<HttpRequestException>();
        }
        else
        {
            await update();
        }

        fields.Invocations.Should().ContainSingle("the write was attempted");
        memo.Count.Should().Be(forgets ? 0 : 1);
    }

    private static UpdateRecordActionInput MoveToNewMatter(Guid? person) => new(
        "sprk_document", Ordinary, FieldMappings: null, LegacyFields: null,
        Lookups: [new RenderedLookup("sprk_Matter", "sprk_matter", NewMatter.ToString("D"))],
        ImpersonateSystemUserId: person, PayloadSource: UpdateRecordPayloadSource.ConfirmedProposal);

    [Theory]
    [InlineData(Standard, Restricted)]
    [InlineData(Restricted, Standard)]
    public async Task AnOrdinaryDocumentsOwnReFile_TakesTheAccessPermissionOfItsNewParent(int oldLevel, int newLevel)
    {
        // Must fire: before task 156c the core's own re-file never refreshed it, so the document kept its old parent's value.
        OrdinaryDocumentBetween(oldLevel, newLevel);

        await Core().UpdateAsync(MoveToNewMatter(Person), CancellationToken.None);

        _writes.Should().ContainSingle(w => w.Table == "sprk_document" && w.Id == Ordinary);
        Held(_world.Row(Ordinary), "sprk_matter").Should().Be(NewMatter);
        _world.StampedAccess("sprk_document", Ordinary).Should().Be(newLevel, "an inherited value follows the new parent");
    }

    [Fact]
    public async Task B6_ADocumentNarrowedByHand_ReFiledByTheCore_ToAStandardMatter_StaysRestricted()
    {
        // Must not loosen: the core's re-file refreshes through the step, which keeps the document's own narrowing.
        OrdinaryDocumentBetween(Standard, Standard);
        _world.NarrowedByHand(Ordinary, OldMatter);

        await Core().UpdateAsync(MoveToNewMatter(Person), CancellationToken.None);

        _writes.Should().ContainSingle(w => w.Table == "sprk_document" && w.Id == Ordinary);
        Held(_world.Row(Ordinary), "sprk_matter").Should().Be(NewMatter);
        _world.StampedAccess("sprk_document", Ordinary).Should().Be(Restricted, "its own narrowing is never loosened");
        _world.OwnNarrowingRecorded(Ordinary).Should().Be(Restricted, "the own narrowing is still recorded");
        _world.Stamps.AccessPermissionWrites.Should().NotContain(w => w.Table == "sprk_document" && w.Id == Ordinary && w.Value != Restricted);
    }

    [Fact]
    public async Task AWriteThatIsNoReFile_RefreshesNothing()
    {
        // Must-not-fire control: a plain column write reaches no reparent, so no Access Permission is written.
        OrdinaryDocumentBetween(Standard, Restricted);

        await Core().UpdateAsync(
            new UpdateRecordActionInput("sprk_document", Ordinary, FieldMappings: null,
                LegacyFields: new Dictionary<string, string?> { ["sprk_documentdescription"] = "Renamed" }, Lookups: null,
                ImpersonateSystemUserId: Person, PayloadSource: UpdateRecordPayloadSource.ConfirmedProposal),
            CancellationToken.None);

        _world.StampedAccess("sprk_document", Ordinary).Should().Be(Standard);
        _world.Stamps.AccessPermissionWrites.Should().BeEmpty();
    }
}
