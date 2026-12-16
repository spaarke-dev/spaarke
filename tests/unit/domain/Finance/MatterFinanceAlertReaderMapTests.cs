using FluentAssertions;
using Sprk.Bff.Api.Services.Finance;
using Sprk.Bff.Api.Services.Signals;
using Xunit;

namespace Sprk.Bff.Api.Tests.Domain.Finance;

/// <summary>
/// ebilling-r1 task 201b (uac-r2, mutant M8): <see cref="MatterFinanceAlertReader.Map"/> lists a row only when the Signal's policy is a finance policy
/// of the read; a row of any other policy is skipped. Across the reads of a chunked read a Signal id is listed once and the order is kept
/// (Critical first, then newest). Maintain-class (ADR-038): pure logic.
/// </summary>
public class MatterFinanceAlertReaderMapTests
{
    private static readonly Guid FinancePolicy = Guid.NewGuid();
    private static readonly Guid OtherPolicy = Guid.NewGuid();
    private static readonly Dictionary<Guid, string> Fields = new() { [FinancePolicy] = FinanceBaseValues.SpendColumn };

    private static (WorklistItemRow Row, KeyValuePair<Guid, WorklistItemExtras> Extra) Item(
        Guid signalId, Guid? policy, int severity, string raised, string sentence) =>
        (new WorklistItemRow(signalId, "decide", null, null, null, null, null, string.Empty, DateTimeOffset.Parse(raised), null, null, null, Sentence: sentence),
         new(signalId, new WorklistItemExtras(new RankKey(severity, false, DateTimeOffset.Parse(raised)), WorkItemPrivilegeSources.None, policy)));

    private static (WorklistResponse Response, IReadOnlyDictionary<Guid, WorklistItemExtras> Extras) Read(
        params (WorklistItemRow Row, KeyValuePair<Guid, WorklistItemExtras> Extra)[] items) =>
        (new WorklistResponse("lanes", [new WorklistLaneGroups("decide", [new WorklistGroup(null, true, [.. items.Select(i => i.Row)])])]),
         items.ToDictionary(i => i.Extra.Key, i => i.Extra.Value));

    [Fact(DisplayName = "201b M8: a row whose policy is not a finance policy of the read is not listed; one that is, is")]
    public void ARowOfAnotherPolicy_IsSkipped()
    {
        var (response, extras) = Read(
            Item(Guid.NewGuid(), OtherPolicy, 0, "2026-11-01T00:00:00Z", "not finance"),
            Item(Guid.NewGuid(), null, 0, "2026-11-01T00:00:00Z", "no policy"),
            Item(Guid.NewGuid(), FinancePolicy, 0, "2026-11-02T00:00:00Z", "finance"));

        var alerts = MatterFinanceAlertReader.Map(response, extras, Fields);

        alerts.Should().ContainSingle().Which.Message.Should().Be("finance");
    }

    [Fact(DisplayName = "201b: the rows of two chunked reads are merged, a Signal read twice is listed once, Critical first then newest")]
    public void ChunkedReads_AreMerged_OneRowPerSignal_AndOrdered()
    {
        var twice = Guid.NewGuid();
        var first = Read(
            Item(twice, FinancePolicy, 1, "2026-11-01T00:00:00Z", "warning old"),
            Item(Guid.NewGuid(), FinancePolicy, 0, "2026-11-03T00:00:00Z", "critical new"));
        var second = Read(
            Item(twice, FinancePolicy, 1, "2026-11-01T00:00:00Z", "warning old"),
            Item(Guid.NewGuid(), FinancePolicy, 0, "2026-11-05T00:00:00Z", "critical newest"),
            Item(Guid.NewGuid(), FinancePolicy, 1, "2026-11-04T00:00:00Z", "warning new"));

        var alerts = MatterFinanceAlertReader.Map([first, second], Fields);

        alerts.Select(a => a.Message).Should().Equal("critical newest", "critical new", "warning new", "warning old");
    }
}
