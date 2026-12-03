using System.Text.Json.Nodes;
using FluentAssertions;
using Sprk.Bff.Api.Services.Finance;
using Sprk.Bff.Api.Services.Signals;
using Sprk.Bff.Api.Tests.Services.Finance;
using Xunit;
using World = Sprk.Bff.Api.Tests.Services.Finance.SubmissionOverrideServiceTests.World;

namespace Sprk.Bff.Api.Tests.Integration.Regression;

/// <summary>
/// #2145 (ebilling-r1 DEF-030): an Override or Return of a blocked submission stores the Signals it resolves before its Decision Record. When
/// one of them is deleted in between, the writer refuses the record (owner_refused: a listed Signal does not exist), and every retry replayed
/// the same stored set, so the decision was refused 409 <c>record_refused</c> for good. The fix gives <see cref="SubmissionOverrideService"/>
/// the automatic rejection's shrink path: only the missing Signals are removed, the smaller set is stored for the decision, and the record is
/// tried once more. Runs over the service's own test world: the real <c>BillingDecisionRecorder</c> and the Decision Record writer's harness,
/// which refuses a record naming a Signal that is not there.
/// </summary>
public sealed class Issue2145_OverrideSignalDeletedBeforeRecordTests
{
    private const string Reason = "Negotiated rate is not yet in the rate card.";

    private static async Task<(World W, Guid OnInvoice, Guid OnLine, Guid Acknowledged)> WorldWithSignalsAsync()
    {
        var w = await World.CreateAsync();
        var line = w.AddLine();
        var onInvoice = w.AddSignal("sprk_invoice", World.InvoiceId, "EB-AGE");
        var onLine = w.AddSignal("sprk_billingevent", line, "EB-RATE");
        var acknowledged = w.AddSignal("sprk_billingevent", line, "EB-TASK", SignalWriter.SignalStatusAcknowledged);
        return (w, onInvoice, onLine, acknowledged);
    }

    /// <summary>Deletes the Signal everywhere the world keeps it: the service's reads and the record writer's harness.</summary>
    private static void DeleteSignal(World w, Guid signalId)
    {
        w.Signals.RemoveAll(s => s.Id == signalId);
        w.Records.Rows.Remove(("sprk_signal", signalId));
    }

    private static Task<BlockedDecisionResult> Decide(World w, string verb) => verb == "override" ? w.OverrideAsync(Reason) : w.ReturnAsync(Reason);

    private static IEnumerable<Guid> StoredSetIds(World w) =>
        JsonNode.Parse(w.FindingsJson)![SubmissionOverrideService.HumanDecisionSetMember]!["signals"]!.AsArray()
            .Select(s => Guid.Parse(s!["id"]!.GetValue<string>()));

    [Theory(DisplayName = "#2145 must-fire: a Signal deleted after the set is stored and before the record no longer blocks the decision; it is dropped from the set and the record is tried once more")]
    [InlineData("override")]
    [InlineData("return")]
    public async Task Decide_WhenAStoredSignalIsDeletedBeforeTheRecord_DropsIt_AndDecides(string verb)
    {
        var (w, onInvoice, onLine, acknowledged) = await WorldWithSignalsAsync();
        w.OnStore = () =>
        {
            w.OnStore = null;
            DeleteSignal(w, onLine);
        };

        var result = await Decide(w, verb);

        result.Kind.Should().Be(BlockedDecisionKind.Decided, "before the fix this was 409 record_refused on every attempt");
        w.Recorded.Should().HaveCount(2, "the refused attempt, then one more with the smaller set");
        w.Recorded.Last().ResolvedSignalIds.Should().BeEquivalentTo([onInvoice, acknowledged]);
        w.RecordCreates.Should().Be(1);
        w.Closes.Select(c => c.SignalId).Should().BeEquivalentTo([onInvoice, acknowledged], "the deleted Signal has nothing to close");
        StoredSetIds(w).Should().BeEquivalentTo([onInvoice, acknowledged], "the smaller set is stored, so a later retry replays it");
        w.SetStores.Should().HaveCount(2, "the first set, then the smaller one");
    }

    [Fact(DisplayName = "#2145 must-fire: a submission whose stored set names a Signal deleted since (the stuck state) is decided by the next retry")]
    public async Task Override_RetryOfAStoredSetNamingADeletedSignal_DropsIt_AndDecides()
    {
        var (w, onInvoice, onLine, acknowledged) = await WorldWithSignalsAsync();
        w.RecordFault = new TimeoutException("dataverse");
        var failed = await w.OverrideAsync(Reason);
        failed.StatusCode.Should().Be(503);
        StoredSetIds(w).Should().BeEquivalentTo([onInvoice, onLine, acknowledged], "the set was stored before the record failed");
        w.RecordFault = null;
        DeleteSignal(w, onLine);

        var retried = await w.OverrideAsync(Reason);

        retried.Kind.Should().Be(BlockedDecisionKind.Decided);
        w.Recorded.Last().ResolvedSignalIds.Should().BeEquivalentTo([onInvoice, acknowledged]);
        w.RecordCreates.Should().Be(1);
        StoredSetIds(w).Should().BeEquivalentTo([onInvoice, acknowledged]);
    }

    [Fact(DisplayName = "#2145: when every listed Signal is deleted, the set shrinks to empty and the decision is recorded with no Signal to close")]
    public async Task Override_WhenEveryStoredSignalIsDeleted_DecidesWithAnEmptySet()
    {
        var (w, onInvoice, onLine, acknowledged) = await WorldWithSignalsAsync();
        w.OnStore = () =>
        {
            w.OnStore = null;
            DeleteSignal(w, onInvoice);
            DeleteSignal(w, onLine);
            DeleteSignal(w, acknowledged);
        };

        var result = await w.OverrideAsync(Reason);

        result.Kind.Should().Be(BlockedDecisionKind.Decided);
        (w.Recorded.Last().ResolvedSignalIds ?? []).Should().BeEmpty();
        w.RecordCreates.Should().Be(1);
        w.Closes.Should().BeEmpty();
        StoredSetIds(w).Should().BeEmpty();
    }

    [Fact(DisplayName = "#2145: a concurrent change while the smaller set is stored stops the decision with nothing recorded")]
    public async Task Override_WhenTheSubmissionChangesWhileTheSmallerSetIsStored_RecordsNothing()
    {
        var (w, _, onLine, _) = await WorldWithSignalsAsync();
        w.OnStore = () =>
        {
            DeleteSignal(w, onLine);
            w.OnStore = () =>
            {
                w.OnStore = null;
                w.Submission["versionnumber"] = w.Submission.GetAttributeValue<long>("versionnumber") + 1;
            };
        };

        var result = await w.OverrideAsync(Reason);

        result.StatusCode.Should().Be(409);
        w.RecordCreates.Should().Be(0);
        w.Closes.Should().BeEmpty();
        w.Updates.Should().BeEmpty("the state is never changed");
    }

    [Fact(DisplayName = "#2145: a refusal of the second attempt is answered as any refusal (409 record_refused); the record is tried only once more")]
    public async Task Override_WhenTheSecondAttemptIsRefusedToo_IsRecordRefused()
    {
        var (w, _, onLine, _) = await WorldWithSignalsAsync();
        w.RecordFault = new DecisionRecordRefusedException(DecisionRecordRefusalReason.OwnerRefused, "refused");
        w.OnStore = () =>
        {
            w.OnStore = null;
            DeleteSignal(w, onLine);
        };

        var result = await w.OverrideAsync(Reason);

        result.StatusCode.Should().Be(409);
        result.ErrorCode.Should().Be(BlockedSubmissionErrors.RecordRefused);
        w.Recorded.Should().HaveCount(2, "the first attempt, then exactly one more with the smaller set");
        w.SetStores.Should().HaveCount(2);
        w.RecordCreates.Should().Be(0);
        w.Closes.Should().BeEmpty();
    }

    [Fact(DisplayName = "#2145 must-not-fire: owner_refused while every listed Signal still exists stands as 409 record_refused, with no second attempt and no second store")]
    public async Task Override_OwnerRefusedWithNoSignalMissing_StaysRefused()
    {
        var (w, _, _, _) = await WorldWithSignalsAsync();
        w.RecordFault = new DecisionRecordRefusedException(DecisionRecordRefusalReason.OwnerRefused, "refused");

        var result = await w.OverrideAsync(Reason);

        result.StatusCode.Should().Be(409);
        result.ErrorCode.Should().Be(BlockedSubmissionErrors.RecordRefused);
        w.Recorded.Should().ContainSingle("nothing is missing, so the record is not tried again");
        w.SetStores.Should().ContainSingle("the set is not stored again");
        w.RecordCreates.Should().Be(0);
        w.Closes.Should().BeEmpty();
    }
}
