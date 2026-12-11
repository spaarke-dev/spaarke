using FluentAssertions;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging;
using Moq;
using Spaarke.Dataverse;
using Sprk.Bff.Api.Services.RecordCreation;
using Xunit;

namespace Sprk.Bff.Api.Tests.Seam.RecordCreation;

/// <summary>
/// spaarke-ip-module-r1 task 051 (FR-12; coordinator review of 2026-12-11): a table's <see cref="RecordTableRule.PostCreateRules"/> run
/// AFTER the one app-only create, on the row as written, and a refusal (or a fault) removes the row again and is the create's
/// refusal: the way two creates that each passed a "no other row yet" pre-write rule at the same moment cannot both stay. The rule is a
/// fixture rule on the event table, in the order the real service runs it; the real IP rule's decisions are in
/// <c>IpClassDesignPostCreateTests</c>. A PARTIAL of the pipeline seam fixture.
/// </summary>
public sealed partial class RecordCreationServicePipelineSeamTests
{
    private readonly List<Guid> _removedAfterCreate = [];

    private List<PostCreateRow> WithPostCreateRule(Func<PostCreateRow, Task<PreWriteResult>> decide, bool deleteFaults = false)
    {
        var asked = new List<PostCreateRow>();
        var rule = RecordTableRules.Get("sprk_event") with
        {
            PostCreateRules =
            [
                new PostCreateRule(new NamedRule("SeamPostCreateRule", "A fixture rule standing in for the IP class and design rule."),
                    (row, _) =>
                    {
                        _journal.Add("postcreate");
                        asked.Add(row);
                        return decide(row);
                    }),
            ],
        };
        _tableRules = t => t == "sprk_event" ? rule : RecordTableRules.Find(t);
        _readBack
            .Setup(e => e.DeleteAsync("sprk_event", It.IsAny<Guid>(), It.IsAny<CancellationToken>()))
            .Returns((string _, Guid id, CancellationToken _) =>
            {
                _journal.Add("delete");
                if (deleteFaults)
                    throw new InvalidOperationException("scripted delete fault");

                _removedAfterCreate.Add(id);
                return Task.CompletedTask;
            });
        return asked;
    }

    [Fact]
    public async Task CreateAsync_APostCreateRuleThatRefuses_RemovesTheRowJustWritten_AndRefusesWithItsCode_BeforeAnyLaterStep()
    {
        var asked = WithPostCreateRule(_ => Task.FromResult(PreWriteResult.Refuse(PreWriteRefusal.Refused("ip_single_class_exceeded", "a second row landed"))));

        var outcome = await Service().CreateAsync(EventRequest(OrdinaryMatter), AsCaller(), CancellationToken.None);

        outcome.Succeeded.Should().BeFalse();
        outcome.Refusal!.Code.Should().Be("ip_single_class_exceeded");
        var (_, id, _) = _creates.Should().ContainSingle().Subject;
        _removedAfterCreate.Should().Equal([id], "the row the create wrote is the row removed");
        asked.Should().ContainSingle().Which.Id.Should().Be(id, "the rule is asked about the row as created");
        Journal().Should().ContainInOrder("create", "postcreate", "delete");
        Journal().Should().NotContain(new[] { "restamp", "mirror" }, "a removed row is never stamped or shared");
    }

    [Fact]
    public async Task CreateAsync_APostCreateRuleThatAdmits_KeepsTheRow_AndTheCreateSucceeds()
    {
        WithPostCreateRule(_ => Task.FromResult(PreWriteResult.Admit));

        var outcome = await Service().CreateAsync(EventRequest(OrdinaryMatter), AsCaller(), CancellationToken.None);

        outcome.Succeeded.Should().BeTrue(outcome.Refusal?.Detail);
        _removedAfterCreate.Should().BeEmpty();
        Journal().Should().ContainInOrder("create", "postcreate", "restamp");
    }

    [Fact]
    public async Task CreateAsync_APostCreateRuleThatFaults_FailsClosed_RemovesTheRow_AndNeverLeaksTheFault()
    {
        WithPostCreateRule(_ => throw new InvalidOperationException("rule-internal-secret: the read model is offline"));

        var outcome = await Service().CreateAsync(EventRequest(OrdinaryMatter), AsCaller(), CancellationToken.None);

        outcome.Refusal!.Kind.Should().Be(RecordCreationRefusalKind.Unavailable);
        outcome.Refusal.Code.Should().Be(RecordCreationRefusal.CheckFailedCode);
        outcome.Refusal.Detail.Should().NotContain("rule-internal-secret");
        _removedAfterCreate.Should().ContainSingle();
    }

    [Fact]
    public async Task CreateAsync_WhenTheRefusedRowCannotBeRemoved_StillRefuses_AndLogsTheIdAtError()
    {
        WithPostCreateRule(_ => Task.FromResult(PreWriteResult.Refuse(PreWriteRefusal.Refused("ip_single_class_exceeded", "a second row landed"))),
            deleteFaults: true);

        var outcome = await Service().CreateAsync(EventRequest(OrdinaryMatter), AsCaller(), CancellationToken.None);

        outcome.Refusal!.Code.Should().Be("ip_single_class_exceeded", "a row that could not be removed is still not a successful create");
        var (_, id, _) = _creates.Should().ContainSingle().Subject;
        _logger.Entries.Should().Contain(e => e.Level == LogLevel.Error && e.Message.Contains(id.ToString("D")) && e.Message.Contains("could not be removed"));
    }

    [Fact]
    public async Task CreateAsync_ATableWithNoPostCreateRule_NeverCallsDelete()
    {
        var outcome = await Service().CreateAsync(EventRequest(OrdinaryMatter), AsCaller(), CancellationToken.None);

        outcome.Succeeded.Should().BeTrue(outcome.Refusal?.Detail);
        Journal().Should().NotContain("delete");
    }

    // =====================================================================================
    // Task 051: a create rejected by one of the table's alternate keys is the table's declared 409, not a raw fault
    // =====================================================================================

    /// <summary>The event table, as a stand-in for a table with a declared duplicate-key refusal (no autonumber to retry).</summary>
    private void WithDuplicateKeyRefusal(bool declared = true)
    {
        var rule = RecordTableRules.Get("sprk_event") with
        {
            AutonumberColumn = null,
            AlternateKeyDuplicate = declared ? new AlternateKeyConflict("ip_class_number_duplicate", "That class number is already on this right.") : null,
        };
        _tableRules = t => t == "sprk_event" ? rule : RecordTableRules.Find(t);
    }

    private static HttpRequestException PreconditionFailed() => new("duplicate key", null, System.Net.HttpStatusCode.PreconditionFailed);

    [Fact]
    public async Task CreateAsync_ADuplicateAlternateKey_OnATableThatDeclaresARefusal_Is409WithItsCode_AndWritesNothing()
    {
        WithDuplicateKeyRefusal();
        _createFaults.Enqueue(PreconditionFailed());

        var outcome = await Service().CreateAsync(EventRequest(OrdinaryMatter), AsCaller(), CancellationToken.None);

        outcome.Refusal!.Kind.Should().Be(RecordCreationRefusalKind.Conflict);
        outcome.Refusal.Code.Should().Be("ip_class_number_duplicate");
        Problem(outcome, "sprk_event").Status.Should().Be(StatusCodes.Status409Conflict);
        _creates.Should().BeEmpty("Dataverse rejected the create whole");
        _createAttempts.Should().ContainSingle("a duplicate is never retried");
        Journal().Should().NotContain(new[] { "restamp", "mirror", "delete" });
    }

    [Fact]
    public async Task CreateAsync_ADuplicateAlternateKey_OnATableThatDeclaresNone_StillPropagatesTheFault()
    {
        WithDuplicateKeyRefusal(declared: false);
        _createFaults.Enqueue(PreconditionFailed());

        await FluentActions.Awaiting(() => Service().CreateAsync(EventRequest(OrdinaryMatter), AsCaller(), CancellationToken.None))
            .Should().ThrowAsync<HttpRequestException>();
    }

    [Fact]
    public async Task CreateAsync_AFaultThatIsNotADuplicateKey_OnATableThatDeclaresARefusal_StillPropagates()
    {
        WithDuplicateKeyRefusal();
        _createFaults.Enqueue(new InvalidOperationException("some other fault"));

        await FluentActions.Awaiting(() => Service().CreateAsync(EventRequest(OrdinaryMatter), AsCaller(), CancellationToken.None))
            .Should().ThrowAsync<InvalidOperationException>();
    }
}
