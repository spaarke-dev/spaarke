// Tests: spaarkeai-word-add-in-r1 task 154 (R1-2) — the external gate's reading of the document-filing retry marker, now a
// Multiline Text (JSON) column: only an explicit JSON null reads as finished.
//   - Justification: the marker changed type; the gate must hide on any value (a listed marker, the overflow marker, an empty or
//     unreadable string) and on a column the answer does not carry, and must show on a null.
//   - Lifecycle: maintain (the gate is the access-model read of the column).
//   - Must fire: a listed marker, the overflow marker, an empty string, a number, an absent column and an undefined element hide.
//   - Must not fire: an explicit null shows the communication (a finished re-file), and the same communication shows with the
//     marker column NOT asked for (the 065 rule unchanged).

using System.Text.Json;
using FluentAssertions;
using Sprk.Bff.Api.Services.Communication;
using Xunit;

namespace Sprk.Bff.Api.Tests.Services.Communication;

public sealed class CommunicationOpenThreadGatePendingMarkerTests
{
    private const string Marker = EmailDocumentFilingMirror.PendingMarkerColumn;
    private const string Listed =
        "{\"since\":\"2026-12-06T10:30:00.0000000Z\",\"prior\":[],\"pending\":[\"22222222-0000-4000-8000-00000000000a\"]}";
    private const string Overflow = "{\"since\":\"2026-12-06T10:30:00.0000000Z\",\"prior\":[],\"pending\":\"overflow\"}";

    private static async Task<bool> IsVisibleAsync(Action<Dictionary<string, JsonElement>> shape, bool hideRestrictedAccess = true)
    {
        var thread = Guid.NewGuid();
        var communication = Guid.NewGuid();
        var row = new Dictionary<string, JsonElement>
        {
            [CommunicationOpenThreadGate.CommunicationPkField] = JsonSerializer.SerializeToElement(communication.ToString()),
            ["sprk_isinternalonly"] = JsonSerializer.SerializeToElement(false),
            [CommunicationOpenThreadGate.MessageThreadLookupValue] = JsonSerializer.SerializeToElement(thread.ToString()),
            ["sprk_accesspermission"] = JsonSerializer.SerializeToElement<object?>(null),
        };
        shape(row);

        var open = new Dictionary<string, JsonElement>
        {
            [CommunicationOpenThreadGate.ThreadPkField] = JsonSerializer.SerializeToElement(thread.ToString()),
            ["sprk_privacystate"] = JsonSerializer.SerializeToElement(100000000),
        };

        var visible = await CommunicationOpenThreadGate.ReadVisibleCommunicationIdsAsync(
            [communication],
            (entitySet, _, _) => Task.FromResult<IReadOnlyList<Dictionary<string, JsonElement>>>(
                entitySet == CommunicationOpenThreadGate.CommunicationSet ? [row] : [open]),
            CancellationToken.None,
            hideRestrictedAccess);
        return visible.Contains(communication);
    }

    [Fact]
    public async Task ANullMarker_IsFinished_TheCommunicationShows() =>
        (await IsVisibleAsync(row => row[Marker] = JsonSerializer.SerializeToElement<object?>(null))).Should().BeTrue();

    [Theory]
    [InlineData(Listed)]
    [InlineData(Overflow)]
    [InlineData("")]
    [InlineData("not json at all")]
    public async Task AnyStringMarker_ListedOverflowEmptyOrUnreadable_HidesTheCommunication(string value) =>
        (await IsVisibleAsync(row => row[Marker] = JsonSerializer.SerializeToElement(value))).Should().BeFalse();

    [Fact]
    public async Task ANumberOrABoolean_HidesTheCommunication()
    {
        (await IsVisibleAsync(row => row[Marker] = JsonSerializer.SerializeToElement(7))).Should().BeFalse();
        (await IsVisibleAsync(row => row[Marker] = JsonSerializer.SerializeToElement(false))).Should().BeFalse();
    }

    [Fact]
    public async Task AnAbsentMarkerColumn_HidesTheCommunication() =>
        (await IsVisibleAsync(_ => { })).Should().BeFalse("a read that does not carry the column cannot say the re-file is finished");

    [Fact]
    public async Task AnUndefinedMarkerElement_HidesTheCommunication() =>
        (await IsVisibleAsync(row => row[Marker] = default)).Should().BeFalse();

    [Fact]
    public async Task WithoutTheOptInVeto_TheMarkerIsNotAsked_AndTheCommunicationShowsOnTheOldRule() =>
        (await IsVisibleAsync(row => row[Marker] = JsonSerializer.SerializeToElement(Listed), hideRestrictedAccess: false))
            .Should().BeTrue("the 065 rule reads no marker");
}
