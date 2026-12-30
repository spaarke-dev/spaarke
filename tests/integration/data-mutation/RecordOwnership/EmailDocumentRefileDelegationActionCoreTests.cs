// KEEP path classification (ADR-038 §2 + tests/CLAUDE.md):
//   - Category: `data-mutation`
//   - Path:     `tests/integration/data-mutation/RecordOwnership/**`
//   - Justification: spaarkeai-word-add-in-r1 task 156c (invariant E-1; access reviewer ruling "(a)") — the Update Record node and
//     ActionSeam's apply (UpdateRecordActionCore) never move an email document: a link change on a document is asked THE
//     email-document write gate first. Only a write that changes no link and a document that is no email document go on; a
//     delegation (move or unfile), an identity link, a refusal and a gate fault are refused with the chat tool's code and words,
//     with nothing written to the document or its communication. On a run AS a person the document is read as that person first,
//     so an invisible email document and an invisible ordinary document get the same not-found.
//
// The REAL core, gate, resolver and mirror run over EmailFilingMirrorWorld (Dataverse, the field-mapping write, the impersonated
// read and the person's rights are the only doubles, ADR-038 §4).

using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using Spaarke.Dataverse;
using Sprk.Bff.Api.Infrastructure.Dataverse;
using Sprk.Bff.Api.Services.Ai.Nodes;
using Sprk.Bff.Api.Services.Communication;
using Sprk.Bff.Api.Services.Dataverse;
using Sprk.Bff.Api.Services.RecordCreation;
using Sprk.Bff.Api.Tests.TestInfrastructure;
using Xunit;
using static Sprk.Bff.Api.Tests.Integration.DataMutation.RecordOwnership.EmailFilingMirrorWorld;

namespace Sprk.Bff.Api.Tests.Integration.DataMutation.RecordOwnership;

public sealed class EmailDocumentRefileDelegationActionCoreTests
{
    private static readonly Guid Person = OwnershipDirectory.CallerUserId;

    /// <summary>A document linked to no communication, filed under the old matter.</summary>
    private static readonly Guid Ordinary = Guid.Parse("15615615-0000-4000-8000-000000000c21");

    private const AccessRights ReadAndAppendTo = AccessRights.Read | AccessRights.AppendTo;

    private readonly EmailFilingMirrorWorld _world = new();
    private readonly List<(string Table, Guid Id)> _writes = new();
    private readonly DecisionLog _log = new();

    /// <summary>Documents the person cannot see (the impersonated read finds no row).</summary>
    private readonly HashSet<Guid> _invisible = new();

    private int _personReads;

    public EmailDocumentRefileDelegationActionCoreTests()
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
                _writes.Add((table, id));
                _world.Directory.ApplyPatch(table, id, payload);
            })
            .Returns(Task.CompletedTask);
        return fields.Object;
    }

    /// <summary>The impersonated read (MSCRMCallerID), as the person: a row for every document but the invisible ones.</summary>
    private IImpersonatedCommunicationQuery ReadAsPerson()
    {
        var query = new Mock<IImpersonatedCommunicationQuery>(MockBehavior.Strict);
        query
            .Setup(q => q.QueryAsync("sprk_documents", It.IsAny<string?>(), Person, It.IsAny<CancellationToken>()))
            .Returns((string _, string? odata, Guid _, CancellationToken _) =>
            {
                _personReads++;
                var id = Guid.Parse(odata!.Split("eq ")[1].Trim());
                IReadOnlyList<Dictionary<string, System.Text.Json.JsonElement>> rows = _invisible.Contains(id)
                    ? []
                    : [new() { ["sprk_documentid"] = System.Text.Json.JsonSerializer.SerializeToElement(id) }];
                return Task.FromResult(rows);
            });
        return query.Object;
    }

    private UpdateRecordActionCore Core(bool withGate = true, EmailDocumentWriteGate? gate = null)
    {
        var services = new ServiceCollection()
            .AddSingleton<IRecordOwnershipResolver>(_world.Resolver)
            .AddSingleton(_world.AppOnly.Object)
            .AddSingleton(_world.RightsOf(ReadAndAppendTo))
            .AddSingleton(ReadAsPerson())
            .AddScoped(_ => _world.NewMirror());
        services.AddSingleton(_world.Restamper);
        if (withGate)
            services.AddScoped(_ => gate ?? new EmailDocumentWriteGate(_world.AppOnly.Object, NullLogger<EmailDocumentWriteGate>.Instance));
        return new UpdateRecordActionCore(
            FieldWrites(), services.BuildServiceProvider().GetRequiredService<IServiceScopeFactory>(), _log);
    }

    private static UpdateRecordActionInput Input(
        Guid document, Guid? person, IReadOnlyList<RenderedLookup>? lookups = null, Dictionary<string, string?>? fields = null) => new(
        "sprk_document", document, FieldMappings: null, LegacyFields: fields, Lookups: lookups,
        ImpersonateSystemUserId: person, PayloadSource: UpdateRecordPayloadSource.ConfirmedProposal);

    private static UpdateRecordActionInput MoveToNewMatter(Guid document, Guid? person = null) =>
        Input(document, person, lookups: [new RenderedLookup("sprk_Matter", "sprk_matter", NewMatter.ToString("D"))]);

    /// <summary>Refused with the chat tool's code and words, nothing written to the document or the communication.</summary>
    private void RefusedLikeTheChatTool(RecordOwnerUnresolvedException refusal, long communicationVersion, Guid document)
    {
        refusal.RefusalCode.Should().Be(DataverseUserClientErrorCodes.AccessDenied);
        refusal.Message.Should().Be(RecordCreationService.NotAvailableToFileUnder);
        refusal.Message.Should().NotContainEquivalentOf("communication");
        refusal.Message.Should().NotContain(CommunicationId.ToString("D"));
        _writes.Should().BeEmpty("nothing is written: not the document, not the communication");
        _world.DocumentWrites.Should().BeEmpty();
        _world.Directory.Version("sprk_communication", CommunicationId).Should().Be(communicationVersion);
        Held(_world.CommunicationRow, "sprk_regardingmatter").Should().Be(OldMatter);
        Held(_world.Row(document), "sprk_matter").Should().Be(OldMatter);
    }

    private async Task<RecordOwnerUnresolvedException> Refused(UpdateRecordActionCore core, UpdateRecordActionInput input) =>
        (await FluentActions.Awaiting(() => core.UpdateAsync(input, CancellationToken.None))
            .Should().ThrowAsync<RecordOwnerUnresolvedException>()).Which;

    // ═════════════════════════════════════════════════════════════════════════════════════════════════════════════
    // Every decision but Unchanged / OwnRefile is refused
    // ═════════════════════════════════════════════════════════════════════════════════════════════════════════════

    [Theory]
    [InlineData("eml", "person")]
    [InlineData("attachment", "person")]
    [InlineData("saved-attachment", "person")]
    [InlineData("attachment", "app-only")]
    public async Task ADelegatedMove_IsRefused_AndNothingIsWritten(string which, string identity)
    {
        // Must fire: before task 156c the core re-filed an email document on its own, apart from its communication.
        var document = which switch { "eml" => Eml, "attachment" => Attachment, _ => SavedAttachment };
        var version = _world.Directory.Version("sprk_communication", CommunicationId);

        var refusal = await Refused(Core(), MoveToNewMatter(document, identity == "person" ? Person : null));

        _log.Decided(EmailDocumentWriteDecision.DelegateToCommunication).Should().BeTrue();
        RefusedLikeTheChatTool(refusal, version, document);
        if (identity == "app-only")
            _personReads.Should().Be(0, "a run with no person reads no visibility; the gate reads app-only");
    }

    [Theory]
    [InlineData("person")]
    [InlineData("app-only")]
    public async Task Message3880_AMessageAttachmentsDelegatedMove_IsRefused_AndNothingIsWritten(string identity)
    {
        // #3880: a Message's attachment moves with its Message as an email attachment does, so a playbook's re-file of it is the
        // same delegation, refused on this path.
        _world.MessageWithAttachment();
        var version = _world.Directory.Version("sprk_communication", CommunicationId);

        var refusal = await Refused(Core(), MoveToNewMatter(MessageAttachment, identity == "person" ? Person : null));

        _log.Decided(EmailDocumentWriteDecision.DelegateToCommunication).Should().BeTrue();
        RefusedLikeTheChatTool(refusal, version, MessageAttachment);
    }

    [Theory]
    [InlineData("message-attachment-to-user-upload")]
    [InlineData("message-attachment-cleared")]
    [InlineData("ordinary-to-message-attachment")]
    public async Task Message3880_ASourceTypeChangeToOrFromMessageAttachment_IsRefused_AndNothingIsWritten(string which)
    {
        // Must fire (#3880 integration): before it the gate's source-type rule knew only Email Archive and Email Attachment.
        _world.MessageWithAttachment();
        var version = _world.Directory.Version("sprk_communication", CommunicationId);
        var (document, value) = which switch
        {
            "message-attachment-to-user-upload" => (MessageAttachment, "659490000"),
            "message-attachment-cleared" => (MessageAttachment, (string?)null),
            _ => (Ordinary, EmailDocumentClassifier.SourceTypeMessageAttachment.ToString(System.Globalization.CultureInfo.InvariantCulture)),
        };

        var refusal = await Refused(Core(), Input(document, Person, fields: new() { [EmailDocumentClassifier.SourceTypeColumn] = value }));

        _log.Decided(EmailDocumentWriteDecision.RefuseIdentityLink).Should().BeTrue();
        RefusedLikeTheChatTool(refusal, version, document);
    }

    [Fact]
    public async Task ADelegatedUnfile_IsRefused_AndNothingIsWritten()
    {
        var version = _world.Directory.Version("sprk_communication", CommunicationId);

        var refusal = await Refused(Core(), Input(Eml, Person, fields: new() { ["sprk_matter"] = null }));

        _log.Decided(EmailDocumentWriteDecision.DelegateToCommunication).Should().BeTrue();
        RefusedLikeTheChatTool(refusal, version, Eml);
    }

    [Theory]
    [InlineData("ordinary")]
    [InlineData("email-document")]
    public async Task AnIdentityLink_IsRefused_OnAnyDocument_AndNothingIsWritten(string which)
    {
        var document = which == "ordinary" ? Ordinary : Attachment;
        var version = _world.Directory.Version("sprk_communication", CommunicationId);

        var refusal = await Refused(Core(), Input(document, Person,
            fields: new() { [EmailDocumentCommunicationLink.EmailArchiveColumn] = "true" }));

        _log.Decided(EmailDocumentWriteDecision.RefuseIdentityLink).Should().BeTrue();
        RefusedLikeTheChatTool(refusal, version, document);
    }

    [Fact]
    public async Task AWriteThatIsNotOneReFile_IsRefused_AndNothingIsWritten()
    {
        // Several records named: the gate's Refuse (C moves to one record).
        var version = _world.Directory.Version("sprk_communication", CommunicationId);

        var refusal = await Refused(Core(), Input(Attachment, Person, lookups:
        [
            new RenderedLookup("sprk_Matter", "sprk_matter", NewMatter.ToString("D")),
            new RenderedLookup("sprk_Project", "sprk_project", Project.ToString("D")),
        ]));

        _log.Decided(EmailDocumentWriteDecision.Refuse).Should().BeTrue();
        RefusedLikeTheChatTool(refusal, version, Attachment);
    }

    [Theory]
    [InlineData("email-document")]
    [InlineData("ordinary")]
    public async Task AGateFault_IsRefused_NeverTheCoresOwnPath(string which)
    {
        var document = which == "ordinary" ? Ordinary : Attachment;
        var faulting = new Mock<IGenericEntityService>(MockBehavior.Strict);
        faulting
            .Setup(e => e.RetrieveAsync(It.IsAny<string>(), It.IsAny<Guid>(), It.IsAny<string[]>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new TimeoutException("dataverse is slow"));
        var gate = new EmailDocumentWriteGate(faulting.Object, NullLogger<EmailDocumentWriteGate>.Instance);
        var version = _world.Directory.Version("sprk_communication", CommunicationId);

        var refusal = await Refused(Core(gate: gate), MoveToNewMatter(document, Person));

        _log.Messages.Should().Contain(m => m.Contains("faulted"));
        RefusedLikeTheChatTool(refusal, version, document);
    }

    // ── Task 156 review: a playbook never re-parents a document; one value per column ─────────────────────────────

    /// <summary>A document the person cannot see, linked to no communication.</summary>
    private static readonly Guid HiddenOrdinary = Guid.Parse("15615615-0000-4000-8000-000000000c22");

    /// <summary>A document id no row has.</summary>
    private static readonly Guid MissingDocument = Guid.Parse("15615615-0000-4000-8000-000000000c23");

    [Fact]
    public async Task AParentDocumentBind_ToAHiddenEmailArchive_AHiddenOrdinaryDocument_OrAMissingRow_GetsByteIdenticalRefusals()
    {
        // Must fire: before the review fix a confirmed proposal written AS its person reached the gate's parent-document rule,
        // which reads the new parent app-only: an email archive (or a missing row) was refused there, an ordinary document went
        // on to the core's own path, so the answer told the kinds apart (uac-r2 condition 4).
        _world.Document(HiddenOrdinary, ("sprk_matter", MatterRef(OldMatter)));
        _invisible.Add(Eml);
        _invisible.Add(HiddenOrdinary);
        var version = _world.Directory.Version("sprk_communication", CommunicationId);
        var reader = new Mock<IGenericEntityService>(MockBehavior.Strict);
        var gate = new EmailDocumentWriteGate(reader.Object, NullLogger<EmailDocumentWriteGate>.Instance);

        var refusals = new List<RecordOwnerUnresolvedException>();
        foreach (var parent in new[] { Eml, HiddenOrdinary, MissingDocument })
        {
            refusals.Add(await Refused(Core(gate: gate), Input(Ordinary, Person,
                lookups: [new RenderedLookup("sprk_ParentDocument", "sprk_document", parent.ToString("D"))])));
        }

        refusals.Select(r => (r.RefusalCode, r.Message, r.GetType())).Distinct().Should().ContainSingle("no answer tells the kinds apart");
        RefusedLikeTheChatTool(refusals[0], version, Ordinary);
        reader.Invocations.Should().BeEmpty("the new parent is never read: the change is refused before the gate");
        Held(_world.Row(Ordinary), "sprk_parentdocument").Should().BeNull();
    }

    [Fact]
    public async Task AColumnNamedTwice_APlainKeyBesideItsBind_IsRefused_AndNothingIsWritten()
    {
        // Must fire: before the review fix the change set held both spellings; the gate decided on the ordinary document's own
        // path and the core wrote a payload that both clears and binds sprk_matter.
        var version = _world.Directory.Version("sprk_communication", CommunicationId);

        var refusal = await Refused(Core(), Input(Ordinary, Person,
            lookups: [new RenderedLookup("sprk_Matter", "sprk_matter", NewMatter.ToString("D"))],
            fields: new() { ["sprk_matter"] = null }));

        RefusedLikeTheChatTool(refusal, version, Ordinary);
    }

    [Fact]
    public async Task AHostWithoutTheGate_RefusesADocumentLinkChange()
    {
        var version = _world.Directory.Version("sprk_communication", CommunicationId);

        var refusal = await Refused(Core(withGate: false), MoveToNewMatter(Ordinary, Person));

        RefusedLikeTheChatTool(refusal, version, Ordinary);
    }

    // ═════════════════════════════════════════════════════════════════════════════════════════════════════════════
    // Unchanged and OwnRefile keep the core's own path
    // ═════════════════════════════════════════════════════════════════════════════════════════════════════════════

    [Fact]
    public async Task AnOrdinaryDocumentsReFile_IsWritten_AsBefore()
    {
        await Core().UpdateAsync(MoveToNewMatter(Ordinary, Person), CancellationToken.None);

        _log.Decided(EmailDocumentWriteDecision.DelegateToCommunication).Should().BeFalse();
        _writes.Should().ContainSingle(w => w.Table == "sprk_document" && w.Id == Ordinary);
        Held(_world.Row(Ordinary), "sprk_matter").Should().Be(NewMatter);
        _personReads.Should().Be(1, "a person's link change reads the document as them once, before the gate");
    }

    [Fact]
    public async Task ARenameOfAnEmailDocument_IsWritten_AsBefore()
    {
        await Core().UpdateAsync(Input(Attachment, Person, fields: new() { ["sprk_documentname"] = "Renamed" }), CancellationToken.None);

        _writes.Should().ContainSingle(w => w.Table == "sprk_document" && w.Id == Attachment);
        _personReads.Should().Be(0, "a write that changes no link reads nothing more");
        Held(_world.Row(Attachment), "sprk_matter").Should().Be(OldMatter);
    }

    // ═════════════════════════════════════════════════════════════════════════════════════════════════════════════
    // Visibility as the person comes before the gate's app-only read
    // ═════════════════════════════════════════════════════════════════════════════════════════════════════════════

    [Fact]
    public async Task AnInvisibleEmailDocument_AndAnInvisibleOrdinaryDocument_GetTheSameNotFound_AndTheGateIsNeverAsked()
    {
        _invisible.Add(Attachment);
        _invisible.Add(Ordinary);
        var reader = new Mock<IGenericEntityService>(MockBehavior.Strict);
        var gate = new EmailDocumentWriteGate(reader.Object, NullLogger<EmailDocumentWriteGate>.Instance);

        var email = await Refused(Core(gate: gate), MoveToNewMatter(Attachment, Person));
        var ordinary = await Refused(Core(gate: gate), MoveToNewMatter(Ordinary, Person));

        email.RefusalCode.Should().Be(RecordOwnerRefusal.RecordMissing);
        email.RefusalCode.Should().Be(ordinary.RefusalCode);
        email.Message.Should().Be(ordinary.Message);
        email.Message.Should().Be(DataverseUpdateHandler.RecordNotFoundRefusal(
            "sprk_document", Person, DataverseUpdateHandler.CarriesLookupBind(["sprk_Matter@odata.bind"])).Message);
        reader.Invocations.Should().BeEmpty("the gate reads app-only, so it is never asked about a document the person cannot see");
        _writes.Should().BeEmpty();
        _world.DocumentWrites.Should().BeEmpty();
    }

    /// <summary>The core's log, formatted: which gate decision it refused on.</summary>
    private sealed class DecisionLog : ILogger
    {
        public List<string> Messages { get; } = new();

        public bool Decided(EmailDocumentWriteDecision decision) =>
            Messages.Any(m => m.Contains("write gate (" + decision + ")", StringComparison.Ordinal));

        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(
            LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter) =>
            Messages.Add(formatter(state, exception));
    }
}
