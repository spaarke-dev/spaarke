// KEEP path classification (ADR-038 §2 + tests/CLAUDE.md):
//   - Category: `data-mutation`
//   - Path:     `tests/integration/data-mutation/RecordOwnership/**`
//   - Justification: spaarkeai-word-add-in-r1 task 155e review F6 (#3879) — the archive linkers' hand-over never throws but for
//     cancellation, so cancellation must end its per-document loop and propagate (as its doc comment states), not be logged per
//     document while the loop runs on through up to 201 documents at shutdown.

using FluentAssertions;
using Microsoft.Extensions.Logging;
using Microsoft.Xrm.Sdk;
using Sprk.Bff.Api.Services.Communication;
using Xunit;
using static Sprk.Bff.Api.Tests.Integration.DataMutation.RecordOwnership.EmailFilingMirrorWorld;

namespace Sprk.Bff.Api.Tests.Integration.DataMutation.RecordOwnership;

public sealed partial class EmailArchiveLinkFilingHandoverTests
{
    [Fact]
    public async Task F6_CrossPathLink_ACancelledToken_StopsTheHandOverAfterTheFirstDocument_AndPropagates_WithNoPerDocumentWarnings()
    {
        Communication();
        UnlinkedArchive();
        ChildOf(Child, Archive);
        using var cts = new CancellationTokenSource();
        _world.BeforeMarkerWrite = cts.Cancel; // shutdown begins while the first document's entry is written

        var act = () => CrossPathLink.FindAndLinkArchiveDocumentsAsync(
            _world.AppOnly.Object, Rfc, CommunicationId, _linkLog, cts.Token, _world.NewMirror());

        await act.Should().ThrowAsync<OperationCanceledException>("cancellation ends the hand-over and propagates");
        Held(_world.Row(Archive), "sprk_relatedcommunication").Should().Be(CommunicationId, "the link was written before the stop");
        StoredMarker().Created.Keys.Should().BeEquivalentTo([Archive], "the loop stops after the first document");
        _linkLog.Entries.Should().NotContain(e => e.Level == LogLevel.Warning && e.Message.Contains("FR-C4"),
            "no per-document Warning is logged for a cancelled hand-over");
    }

    [Fact]
    public async Task F6_HandOver_ACancelledToken_StopsAfterTheFirstDocument_AndPropagates_WithNoPerDocumentWarnings()
    {
        Communication();
        UnlinkedArchive(("sprk_relatedcommunication", CommunicationRef));
        ChildOf(Child, Archive);
        ChildOf(LegacyChild, Archive);
        using var cts = new CancellationTokenSource();
        _world.BeforeMarkerWrite = cts.Cancel;

        var act = () => CrossPathLink.HandOverToCommunicationFilingAsync(
            _world.AppOnly.Object, _world.NewMirror(), CommunicationId, Archive, _linkLog, cts.Token);

        await act.Should().ThrowAsync<OperationCanceledException>();
        StoredMarker().Created.Keys.Should().BeEquivalentTo([Archive], "the loop stops after the first document");
        _linkLog.Entries.Should().NotContain(e => e.Level == LogLevel.Warning && e.Message.Contains("FR-C4"));
    }
}
