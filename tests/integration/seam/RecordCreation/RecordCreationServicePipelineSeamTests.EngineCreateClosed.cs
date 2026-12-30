using System.Text.Json;
using FluentAssertions;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Query;
using Moq;
using Spaarke.Dataverse;
using Spaarke.Rules.Model;
using Sprk.Bff.Api.Services.Dataverse;
using Sprk.Bff.Api.Services.Rules.Execution;
using Sprk.Bff.Api.Services.Rules.Execution.Outcomes.Events;
using Xunit;

namespace Sprk.Bff.Api.Tests.Seam.RecordCreation;

/// <summary>
/// spaarke-rules-engine-r1 task 405c: a Task the plan creates closed (the do-not-pay record) is written closed in the ONE server create, by the
/// real engine creator over the real <c>RecordCreationService</c>: it is never open, so no sweep, notice or reader can catch it between two writes.
/// </summary>
public sealed partial class RecordCreationServicePipelineSeamTests
{
    private static readonly Guid EngineApp = Guid.Parse("a0130000-0000-4000-8000-000000405cee");

    private static EngineEventCreate TheClosedRecord() =>
        TheTask(new Dictionary<string, object?> { ["sprk_eventname"] = "Do not pay", [EngineEventColumns.FinalDueDate] = "2027-06-14" }) with
        {
            MemberKey = "period:1/do-not-pay",
            IsTask = true,
            Closed = new EngineEventClosed(ContentCompletionOutcome.Abandoned, new DateTime(2026, 12, 9, 23, 59, 59, DateTimeKind.Utc)),
        };

    private static Mock<IGenericEntityService> ReadsAs(Guid app)
    {
        var reads = TheSourceActionNames(ActionInternalContact);
        reads.Setup(r => r.GetCurrentIdentityIdAsync(It.IsAny<CancellationToken>())).ReturnsAsync(app);
        return reads;
    }

    [Fact(DisplayName = "405c must-fire: a Task planned closed is ONE create that names Closed, Abandoned and the application as its closer; assigned to nobody, with every engine stamp")]
    public async Task EngineCreate_OfAClosedRecord_IsOneCreate_AlreadyClosedByTheSystem()
    {
        TheSourceActionUnder(OrdinaryMatter);
        var reads = ReadsAs(EngineApp);

        var result = await Creator(reads).CreateAsync(EngineRoute, TheClosedRecord(), FixedCorrelation, CancellationToken.None);

        result.Outcome.Should().Be(EngineEventCreateOutcome.Created, result.Code);
        var (_, _, fields) = _creates.Should().ContainSingle("the row and its close are one write").Subject;
        IntOf(fields, EventStateColumns.StatusCode).Should().Be(EventStatusCode.Closed);
        IntOf(fields, EventStateColumns.StateCode).Should().Be(0);
        IntOf(fields, EngineEventColumns.CompletionOutcome).Should().Be(CompletionOutcomeChoice.Of(ContentCompletionOutcome.Abandoned));
        fields.Should().NotContainKey(EventStateColumns.CompletedDate, "nobody completed it");

        var provenance = JsonDocument.Parse(StringOf(fields, EngineEventColumns.FieldProvenance)!).RootElement.GetRawText();
        provenance.Should().Contain(EngineEventColumns.CompletionOutcome).And.Contain(EngineApp.ToString("D")).And.Contain("2026-12-09")
            .And.Contain("2026-12-09T23:59:59Z", "the moment of the decision is kept beside its day")
            .And.Contain(EngineRunId.ToString("D"))
            .And.Contain(EngineEventColumns.FinalDueDate, "the due dates' own provenance is kept beside the close");

        StringOf(fields, EngineEventColumns.IntentKey).Should().Be(EngineIntentKey);
        StringOf(fields, EngineEventColumns.MemberKey).Should().Be("period:1/do-not-pay");
        StringOf(fields, EngineEventColumns.RuleKey).Should().Be(EngineStamp.RuleKey);
        StringOf(fields, EngineEventColumns.ReleaseId).Should().Be(EngineStamp.ReleaseId);
        StringOf(fields, EngineEventColumns.RunId).Should().Be(EngineRunId.ToString("D"));
        IntOf(fields, EngineEventColumns.Source).Should().Be(EngineEventColumns.EngineSourceValue);
        Bind(fields, EngineEventCreator.SourceActionBind).Should().Be($"/sprk_events({ParentEvent:D})");
        Bind(fields, EngineEventCreator.EngineRightBind).Should().Be($"/sprk_iprights({TaskRight:D})");

        fields.Keys.Should().NotContain(k => k.StartsWith("sprk_AssignedTo", StringComparison.OrdinalIgnoreCase), "nobody has to act on it");
        reads.Verify(r => r.RetrieveAsync(It.IsAny<string>(), It.IsAny<Guid>(), It.IsAny<string[]>(), It.IsAny<CancellationToken>()), Times.Never());
    }

    [Fact(DisplayName = "405c must-not-fire: an ordinary Task names no status, outcome or closer, and the application's identity is not read for it")]
    public async Task EngineCreate_OfAnOrdinaryTask_NamesNoStatus()
    {
        TheSourceActionUnder(OrdinaryMatter);
        var reads = ReadsAs(EngineApp);

        await Creator(reads).CreateAsync(EngineRoute, TheTask() with { IsTask = true }, FixedCorrelation, CancellationToken.None);

        var (_, _, fields) = _creates.Should().ContainSingle().Subject;
        fields.Keys.Should().NotContain([EventStateColumns.StatusCode, EventStateColumns.StateCode, EngineEventColumns.CompletionOutcome]);
        reads.Verify(r => r.GetCurrentIdentityIdAsync(It.IsAny<CancellationToken>()), Times.Never());
    }

    [Fact(DisplayName = "405c: when the application's own systemuser cannot be read the closed record is not written, and the run is retried")]
    public async Task EngineCreate_OfAClosedRecord_WithNoKnownCloser_WritesNothing()
    {
        TheSourceActionUnder(OrdinaryMatter);

        var result = await Creator(ReadsAs(Guid.Empty)).CreateAsync(EngineRoute, TheClosedRecord(), FixedCorrelation, CancellationToken.None);

        result.Should().Be(new EngineEventCreateResult(EngineEventCreateOutcome.Unavailable, null, EngineEventCreator.CloserUnknownCode));
        _createAttempts.Should().BeEmpty();
    }

    [Fact(DisplayName = "405c: a second create of the closed record finds its claim held and writes nothing")]
    public async Task EngineCreate_OfAClosedRecord_Twice_IsTheClaimHeld()
    {
        TheSourceActionUnder(OrdinaryMatter);
        var holder = Guid.Parse("a0130000-0000-4000-8000-00000405c0c1");
        var held = new EntityCollection([new Entity("sprk_event", holder) { [EngineEventColumns.RunId] = EngineRunId.ToString("D") }]);
        _createFaults.Enqueue(NumberTaken());
        _readBack.Setup(e => e.RetrieveMultipleAsync(It.Is<QueryExpression>(q => q.EntityName == "sprk_event"), It.IsAny<CancellationToken>())).ReturnsAsync(held);
        var reads = ReadsAs(EngineApp);
        reads.Setup(e => e.RetrieveMultipleAsync(It.IsAny<QueryExpression>(), It.IsAny<CancellationToken>())).ReturnsAsync(held);

        var result = await Creator(reads).CreateAsync(EngineRoute, TheClosedRecord(), FixedCorrelation, CancellationToken.None);

        result.Should().Be(new EngineEventCreateResult(EngineEventCreateOutcome.ClaimHeld, holder));
        _creates.Should().BeEmpty();
    }

    [Fact(DisplayName = "405c must-fire: the create body refuses a close with no closer, on a row that is not an applied Task, or as Completed")]
    public void ClosedBody_RefusesWhatIsNoClosedRecord()
    {
        var record = TheClosedRecord();

        FluentActions.Invoking(() => EngineEventCreator.BodyOf(EngineRoute, record)).Should().Throw<ArgumentException>("no closer");
        FluentActions.Invoking(() => EngineEventCreator.BodyOf(EngineRoute, record with { IsTask = false }, EngineApp)).Should().Throw<ArgumentException>();
        FluentActions.Invoking(() => EngineEventCreator.BodyOf(EngineRoute, record with { Confirmation = EngineConfirmationState.Pending }, EngineApp)).Should().Throw<ArgumentException>();
        FluentActions.Invoking(() => EngineEventCreator.BodyOf(EngineRoute, record with { Closed = new(ContentCompletionOutcome.Completed, new DateTime(2026, 12, 9, 0, 0, 0, DateTimeKind.Utc)) }, EngineApp))
            .Should().Throw<ArgumentException>("Completed needs a completed date nobody gave");
        FluentActions.Invoking(() => EngineEventCreator.BodyOf(EngineRoute, record, EngineApp)).Should().NotThrow();
        FluentActions.Invoking(() => new EngineEventClosed(ContentCompletionOutcome.Abandoned, new DateTime(2026, 12, 9, 0, 0, 0, DateTimeKind.Unspecified)))
            .Should().Throw<ArgumentException>("the day of a moment that is not in UTC depends on the host");
    }
}
