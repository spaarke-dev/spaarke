using FluentAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using NodaTime;
using Sprk.Bff.Api.Services.Ip;
using Sprk.Bff.Api.Services.Rules.Facts;
using Sprk.Bff.Api.Tests.Shared.Ip;
using Sprk.Bff.Api.Tests.TestInfrastructure;
using Xunit;

namespace Sprk.Bff.Api.Tests.Contract.Api.Ip;

/// <summary>
/// spaarke-ip-module-r1 task 061 (rules engine <c>linksPending</c>; task 037b run row): the fact source answers <c>linksPending: true</c> with
/// per-fact unavailable answers for a right whose creating wizard run has not completed its links, and nothing of the kind otherwise. The
/// signal is the run row (<c>sprk_ipwizardrun</c>) the right's filing batch id names: Started, Completing and Failed are pending; Completed,
/// no run row and a batch id that is not a run id are not. Must-fire (not Completed) and must-not-fire (Completed, none) for each.
/// </summary>
/// <remarks>Scope (one justification line): the stated signal and its two halves; the document's own pending shape is in <c>IpFactReadModelTests</c>.</remarks>
public class IpFactSourceLinksPendingTests
{
    private static readonly Instant Now = Instant.FromUtc(2026, 12, 13, 9, 0);
    private static readonly Guid RunId = Guid.Parse("a0610000-0000-4000-8000-0000000000c9");

    [Theory]
    [InlineData(100000000)]
    [InlineData(100000001)]
    [InlineData(100000003)]
    public async Task ARightWhoseRunHasNotCompleted_AnswersLinksPending_WithItsLinksAndPriorityUnavailable(int status)
    {
        var document = await ReadAsync(runStatus: status, batchId: RunId.ToString("D"));

        document.GetProperty("linksPending").GetBoolean().Should().BeTrue();
        document.GetProperty("unavailableFacts").EnumerateArray().Select(f => f.GetString()).Should().Equal("links", "dates.earliestPriority");
        document.GetProperty("links").GetArrayLength().Should().Be(0, "the link rows exist in the table, but a half-written set is not answered");
        document.GetProperty("dates").GetProperty("earliestPriority").ValueKind.Should().Be(System.Text.Json.JsonValueKind.Null);
    }

    [Theory]
    [InlineData(100000002)]
    [InlineData(null)]
    public async Task ARightWhoseRunCompleted_OrWithNoRunRow_IsNotPending(int? status)
    {
        var document = await ReadAsync(runStatus: status, batchId: RunId.ToString("D"));

        document.GetProperty("linksPending").GetBoolean().Should().BeFalse();
        document.TryGetProperty("unavailableFacts", out var _unavailable).Should().BeFalse();
        document.GetProperty("links").GetArrayLength().Should().Be(2);
        document.GetProperty("dates").GetProperty("earliestPriority").GetString().Should().Be("2024-01-15");
    }

    [Theory]
    [InlineData(100000000)]
    [InlineData(100000001)]
    [InlineData(100000003)]
    public async Task ARightWhoseBatchIdNamesAnotherFamilysRun_IsNotPending_NoMatterTheRunsStatus(int status)
    {
        var document = await ReadAsync(runStatus: status, batchId: RunId.ToString("D"), runFamily: IpFactsScenario.OtherFamilyId);

        document.GetProperty("linksPending").GetBoolean().Should().BeFalse("a foreign run's status says nothing about this right and is never answered");
        document.TryGetProperty("unavailableFacts", out var _unavailable).Should().BeFalse();
        document.GetProperty("links").GetArrayLength().Should().Be(2);
    }

    [Fact]
    public async Task ARightWithNoFilingBatch_OrABatchThatIsNotARunId_IsNotPending_AndNoRunIsRead()
    {
        var none = await ReadAsync(runStatus: 100000000, batchId: null);
        var text = await ReadAsync(runStatus: 100000000, batchId: "not-a-run-id");

        none.GetProperty("linksPending").GetBoolean().Should().BeFalse();
        text.GetProperty("linksPending").GetBoolean().Should().BeFalse();
    }

    [Theory]
    [InlineData(100000001)]
    [InlineData(100000002)]
    public async Task TheFactsOfARightWhoseRunRecordsACompleter_NeverShowTheCompleter_PendingOrCompleted(int status)
    {
        // task 037b b2c, uac-r2 pass 1 rulings round 2 (point 1): the run row's sprk_completedbyid is the pending completer while the run is
        // Completing and the completer once Completed. The fact read takes the run's status alone: neither shows up in the document.
        var completer = Guid.Parse("a0610000-0000-4000-8000-0000000000bb");

        var document = await ReadAsync(runStatus: status, batchId: RunId.ToString("D"), completer: completer);

        document.GetProperty("linksPending").GetBoolean().Should().Be(status != 100000002);
        document.GetRawText().Should().NotContain(completer.ToString()).And.NotContainEquivalentOf("completedBy");
    }

    private static async Task<System.Text.Json.JsonElement> ReadAsync(int? runStatus, string? batchId, Guid? runFamily = null, Guid? completer = null)
    {
        var scenario = new IpFactsScenario();
        scenario.AddRight(Guid.Parse("a0610000-0000-4000-8000-0000000000a9"), IpFactsScenario.FamilyId, "2026-09-01", ("sprk_filingbatchid", batchId));
        var rightId = Guid.Parse("a0610000-0000-4000-8000-0000000000a9");
        foreach (var link in new[] { IpFactsScenario.ReadableTarget, IpFactsScenario.WalledTarget })
        {
            scenario.World.Add("sprk_iprightlink", Guid.NewGuid(), ("sprk_fromrightid", InMemoryEntityWorld.Ref("sprk_ipright", rightId)),
                ("sprk_torightid", InMemoryEntityWorld.Ref("sprk_ipright", link)),
                ("sprk_linktypeid", InMemoryEntityWorld.Ref("sprk_iplinktype_ref", IpFactsScenario.PriorityType)), ("sprk_claimed", true));
        }

        if (runStatus is { } status)
        {
            scenario.World.Add("sprk_ipwizardrun", Guid.NewGuid(), ("sprk_runid", RunId.ToString("D")),
                ("sprk_status", InMemoryEntityWorld.Opt(status)), ("sprk_linkspending", status != 100000002),
                ("sprk_regardingipfamily", InMemoryEntityWorld.Ref("sprk_ipfamily", runFamily ?? IpFactsScenario.FamilyId)),
                ("sprk_completedbyid", completer is { } by ? InMemoryEntityWorld.Ref("systemuser", by) : null));
        }

        var runs = new IpWizardRunWriter(scenario.World.Entities.Object, new RecordOwnershipResolverDouble(), TimeProvider.System,
            NullLogger<IpWizardRunWriter>.Instance);
        var source = new IpFactSource(scenario.World.Entities.Object, new CallerRecordAccessProbeDouble(), runs,
            IpReinstatementSamples.Reader(scenario.World.Entities.Object), NullLogger<IpFactSource>.Instance);

        var result = await source.ReadAsync(rightId, Now, FactCaller.ForBackgroundRun());

        result.Status.Should().Be(IpFactReadStatus.Found);
        return result.Document!.Value;
    }
}
