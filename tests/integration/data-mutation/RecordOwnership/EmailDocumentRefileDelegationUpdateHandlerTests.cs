// KEEP path classification (ADR-038 §2 + tests/CLAUDE.md):
//   - Category: `data-mutation`
//   - Path:     `tests/integration/data-mutation/RecordOwnership/**`
//   - Justification: spaarkeai-word-add-in-r1 task 156c part 3 (notes D4) — the playbook output mapping
//     (DataverseUpdateHandler) never moves an email document: a link change on a document is asked THE email-document write
//     gate first, and only a document that is no email document goes on. Everything else is refused before anything is
//     written, with words that name no communication; a host without the gate, and a gate fault, refuse too.
//
// The REAL handler, the REAL gate and the REAL resolver run over EmailFilingMirrorWorld (Dataverse and the caller's rights are
// the only doubles, ADR-038 §4).

using FluentAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Xrm.Sdk;
using Moq;
using Spaarke.Dataverse;
using Sprk.Bff.Api.Services.Communication;
using Sprk.Bff.Api.Services.Dataverse;
using Sprk.Bff.Api.Tests.TestInfrastructure;
using Xunit;
using static Sprk.Bff.Api.Tests.Integration.DataMutation.RecordOwnership.EmailFilingMirrorWorld;

namespace Sprk.Bff.Api.Tests.Integration.DataMutation.RecordOwnership;

public sealed class EmailDocumentRefileDelegationUpdateHandlerTests
{
    private static readonly Guid Person = OwnershipDirectory.CallerUserId;

    /// <summary>A document linked to no communication, filed under the old matter.</summary>
    private static readonly Guid Ordinary = Guid.Parse("15615615-0000-4000-8000-000000000c01");

    private const AccessRights ReadAndAppendTo = AccessRights.Read | AccessRights.AppendTo;

    private readonly EmailFilingMirrorWorld _world = new();
    private readonly List<(string Table, Guid Id, Dictionary<string, object?> Fields)> _writes = new();

    public EmailDocumentRefileDelegationUpdateHandlerTests()
    {
        _world.AppOnly
            .Setup(e => e.GetEntitySetNameAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .Returns((string table, CancellationToken _) => Task.FromResult(table + "s"));
        _world.StandardDocuments();
        _world.Document(Ordinary, ("sprk_matter", MatterRef(OldMatter)));
    }

    private IFieldMappingDataverseService FieldWrites()
    {
        var fields = new Mock<IFieldMappingDataverseService>(MockBehavior.Strict);
        fields
            .Setup(f => f.UpdateExistingRecordFieldsAsync(
                It.IsAny<string>(), It.IsAny<Guid>(), It.IsAny<Dictionary<string, object?>>(), It.IsAny<Guid?>(), It.IsAny<CancellationToken>()))
            .Callback<string, Guid, Dictionary<string, object?>, Guid?, CancellationToken>((table, id, payload, _, _) =>
            {
                _writes.Add((table, id, new Dictionary<string, object?>(payload)));
                _world.Directory.ApplyPatch(table, id, payload);
            })
            .Returns(Task.CompletedTask);
        return fields.Object;
    }

    /// <summary>Documents the person cannot see (task 156c: the impersonated read finds no row).</summary>
    private readonly HashSet<Guid> _invisible = new();

    /// <summary>When set, the impersonated read faults.</summary>
    private Exception? _readFault;

    private int _personReads;

    /// <summary>The impersonated read (MSCRMCallerID), as the person: a row for every document but the invisible ones.</summary>
    private IImpersonatedCommunicationQuery ReadAsPerson()
    {
        var query = new Mock<IImpersonatedCommunicationQuery>(MockBehavior.Strict);
        query
            .Setup(q => q.QueryAsync("sprk_documents", It.IsAny<string?>(), Person, It.IsAny<CancellationToken>()))
            .Returns((string _, string? odata, Guid _, CancellationToken _) =>
            {
                _personReads++;
                if (_readFault is not null)
                    throw _readFault;
                var id = Guid.Parse(odata!.Split("eq ")[1].Trim());
                IReadOnlyList<Dictionary<string, System.Text.Json.JsonElement>> rows = _invisible.Contains(id)
                    ? []
                    : [new() { ["sprk_documentid"] = System.Text.Json.JsonSerializer.SerializeToElement(id) }];
                return Task.FromResult(rows);
            });
        return query.Object;
    }

    private DataverseUpdateHandler Handler(bool withGate = true, EmailDocumentWriteGate? gate = null) => new(
        FieldWrites(), _world.AppOnly.Object, _world.Restamper, _world.Resolver, SecureRootFilingGateFixtures.NothingSecure(),
        NullLogger<DataverseUpdateHandler>.Instance, _world.Children, shares: _world.RightsOf(ReadAndAppendTo),
        readAsPerson: ReadAsPerson(),
        mirror: _world.NewMirror(),
        emailDocumentGate: withGate
            ? gate ?? new EmailDocumentWriteGate(_world.AppOnly.Object, NullLogger<EmailDocumentWriteGate>.Instance)
            : null);

    private static Dictionary<string, object?> MoveToNewMatter() =>
        new() { ["sprk_Matter@odata.bind"] = $"/sprk_matters({NewMatter:D})" };

    private Task Update(DataverseUpdateHandler handler, Guid document, Dictionary<string, object?> fields) =>
        handler.UpdateAsync("sprk_document", document, fields, ConcurrencyMode.None, maxRetries: 1, CancellationToken.None,
            impersonateSystemUserId: Person);

    private static void NamesNoCommunication(RecordOwnerUnresolvedException refusal)
    {
        refusal.Message.Should().NotContainEquivalentOf("communication");
        refusal.Message.Should().NotContain(CommunicationId.ToString("D"));
    }

    [Theory]
    [InlineData("eml")]
    [InlineData("attachment")]
    [InlineData("saved-attachment")]
    public async Task AnEmailDocumentsFilingChange_IsRefused_AndNothingIsWritten(string which)
    {
        var document = which switch { "eml" => Eml, "attachment" => Attachment, _ => SavedAttachment };

        var act = () => Update(Handler(), document, MoveToNewMatter());

        var refusal = (await act.Should().ThrowAsync<RecordOwnerUnresolvedException>()).Which;
        refusal.RefusalCode.Should().Be(DataverseUpdateHandler.EmailDocumentLinkRefusedCode);
        NamesNoCommunication(refusal);
        refusal.Message.Should().NotContainEquivalentOf("email", "the refusal does not say what kind of document it is");
        _writes.Should().BeEmpty();
        _world.DocumentWrites.Should().BeEmpty();
        Held(_world.Row(document), "sprk_matter").Should().NotBe(NewMatter);
    }

    [Fact]
    public async Task AnOrdinaryDocumentsFilingChange_IsWritten_AsBefore()
    {
        await Update(Handler(), Ordinary, MoveToNewMatter());

        _writes.Should().ContainSingle(w => w.Table == "sprk_document" && w.Id == Ordinary);
        Held(_world.Row(Ordinary), "sprk_matter").Should().Be(NewMatter);
    }

    [Fact]
    public async Task AChangeOfNoLinkColumn_OnAnEmailDocument_IsWritten_AsBefore()
    {
        await Update(Handler(), Attachment, new() { ["sprk_documentname"] = "Renamed" });

        _writes.Should().ContainSingle(w => w.Table == "sprk_document" && w.Id == Attachment);
    }

    [Fact]
    public async Task AnIdentityLink_IsRefused_OnAnOrdinaryDocument()
    {
        var act = () => Update(Handler(), Ordinary, new() { [EmailDocumentCommunicationLink.EmailArchiveColumn] = true });

        var refusal = (await act.Should().ThrowAsync<RecordOwnerUnresolvedException>()).Which;
        NamesNoCommunication(refusal);
        _writes.Should().BeEmpty();
    }

    [Theory]
    [InlineData("email-document")]
    [InlineData("ordinary")]
    public async Task AHostWithoutTheGate_RefusesEveryDocumentLinkChange(string which)
    {
        var act = () => Update(Handler(withGate: false), which == "ordinary" ? Ordinary : Attachment, MoveToNewMatter());

        var refusal = (await act.Should().ThrowAsync<RecordOwnerUnresolvedException>()).Which;
        refusal.RefusalCode.Should().Be(DataverseUpdateHandler.EmailDocumentLinkRefusedCode);
        _writes.Should().BeEmpty();
    }

    [Fact]
    public async Task AGateFault_IsRefused_NeverTheHandlersOwnPath()
    {
        var faulting = new Mock<IGenericEntityService>(MockBehavior.Strict);
        faulting
            .Setup(e => e.RetrieveAsync(It.IsAny<string>(), It.IsAny<Guid>(), It.IsAny<string[]>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new TimeoutException("dataverse is slow"));
        var gate = new EmailDocumentWriteGate(faulting.Object, NullLogger<EmailDocumentWriteGate>.Instance);

        var act = () => Update(Handler(gate: gate), Ordinary, MoveToNewMatter());

        var refusal = (await act.Should().ThrowAsync<RecordOwnerUnresolvedException>()).Which;
        refusal.RefusalCode.Should().Be(DataverseUpdateHandler.EmailDocumentLinkRefusedCode);
        _writes.Should().BeEmpty();
    }

    [Fact]
    public async Task ALinkValueOfNoReadableShape_IsRefused()
    {
        var act = () => Update(Handler(), Ordinary, new() { ["sprk_Matter@odata.bind"] = "not-a-bind" });

        await act.Should().ThrowAsync<RecordOwnerUnresolvedException>();
        _writes.Should().BeEmpty();
    }

    // ── task 156c (uac-r2 ruling): visibility as the person comes before the gate's app-only read ─────────────────────────

    /// <summary>A gate whose app-only reader has no setups: any question it asks is recorded (and faults).</summary>
    private static (EmailDocumentWriteGate Gate, Mock<IGenericEntityService> Reader) WatchedGate()
    {
        var reader = new Mock<IGenericEntityService>(MockBehavior.Strict);
        return (new EmailDocumentWriteGate(reader.Object, NullLogger<EmailDocumentWriteGate>.Instance), reader);
    }

    [Fact]
    public async Task AnInvisibleEmailDocument_AndAnInvisibleOrdinaryDocument_GetTheSameNotFound_AndTheGateIsNeverAsked()
    {
        _invisible.Add(Attachment);
        _invisible.Add(Ordinary);
        var (gate, reader) = WatchedGate();

        var email = (await FluentActions.Awaiting(() => Update(Handler(gate: gate), Attachment, MoveToNewMatter()))
            .Should().ThrowAsync<RecordOwnerUnresolvedException>()).Which;
        var ordinary = (await FluentActions.Awaiting(() => Update(Handler(gate: gate), Ordinary, MoveToNewMatter()))
            .Should().ThrowAsync<RecordOwnerUnresolvedException>()).Which;

        email.RefusalCode.Should().Be(RecordOwnerRefusal.RecordMissing);
        email.RefusalCode.Should().Be(ordinary.RefusalCode);
        email.Message.Should().Be(ordinary.Message);
        email.Message.Should().Be(DataverseUpdateHandler.RecordNotFoundRefusal(
            "sprk_document", Person, DataverseUpdateHandler.CarriesLookupBind(MoveToNewMatter().Keys)).Message);
        reader.Invocations.Should().BeEmpty("the gate reads app-only, so it is never asked about a document the person cannot see");
        _writes.Should().BeEmpty();
        _world.DocumentWrites.Should().BeEmpty();
    }

    [Theory]
    [InlineData("fault")]
    [InlineData("no reader")]
    public async Task AVisibilityThatCannotBeTold_IsTheSameNotFound_AndTheGateIsNeverAsked(string why)
    {
        var (gate, reader) = WatchedGate();
        _readFault = why == "fault" ? new HttpRequestException("dataverse") : null;
        var handler = why == "fault"
            ? Handler(gate: gate)
            : new DataverseUpdateHandler(
                FieldWrites(), _world.AppOnly.Object, _world.Restamper, _world.Resolver, SecureRootFilingGateFixtures.NothingSecure(),
                NullLogger<DataverseUpdateHandler>.Instance, _world.Children, shares: _world.RightsOf(ReadAndAppendTo),
                mirror: _world.NewMirror(), emailDocumentGate: gate);

        var refusal = (await FluentActions.Awaiting(() => Update(handler, Attachment, MoveToNewMatter()))
            .Should().ThrowAsync<RecordOwnerUnresolvedException>()).Which;

        refusal.RefusalCode.Should().Be(RecordOwnerRefusal.RecordMissing);
        reader.Invocations.Should().BeEmpty();
        _writes.Should().BeEmpty();
    }

    [Fact]
    public async Task AVisibleDocument_IsReadAsThePersonOnce_ThenAskedTheGate()
    {
        await Update(Handler(), Ordinary, MoveToNewMatter());

        _personReads.Should().Be(1);
        Held(_world.Row(Ordinary), "sprk_matter").Should().Be(NewMatter);
    }

    [Fact]
    public async Task AnAppOnlyRun_ReadsNoVisibility_AndKeepsTheGatesAnswer()
    {
        await Handler().UpdateAsync("sprk_document", Ordinary, MoveToNewMatter(), ConcurrencyMode.None, maxRetries: 1,
            CancellationToken.None, impersonateSystemUserId: null);

        _personReads.Should().Be(0);
        Held(_world.Row(Ordinary), "sprk_matter").Should().Be(NewMatter);
    }
}
