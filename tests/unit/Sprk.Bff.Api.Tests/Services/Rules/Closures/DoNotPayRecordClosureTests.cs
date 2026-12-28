using FluentAssertions;
using Microsoft.AspNetCore.Http;
using Sprk.Bff.Api.Services.Rules.Closures;
using Sprk.Bff.Api.Services.Rules.Evaluation;
using Sprk.Bff.Api.Services.Rules.Store;
using Sprk.Bff.Api.Tests.Services.Rules.Store;
using Xunit;

namespace Sprk.Bff.Api.Tests.Services.Rules.Closures;

/// <summary>
/// spaarke-rules-engine-r1 task 405c (uac-r2): the engine's close never takes a reopened do-not-pay record Task (<c>period:N/do-not-pay</c>) for a
/// renewal deadline: the release names no close mode for that member, so the close is refused and no completion Action (a decision) is filed.
/// </summary>
public sealed class DoNotPayRecordClosureTests
{
    [Fact(DisplayName = "405c: no CycleSchedule rule of the committed release answers a close mode for a do-not-pay record; its /due Task still does")]
    public async Task TheRelease_NamesNoCloseMode_ForTheRecord()
    {
        var rig = new RulesStoreRig();
        (await rig.ImportAsync()).Outcome.Should().Be(ReleaseImportOutcome.Applied);
        var load = await rig.Store.LoadCurrentAsync(EvaluateActionJobHandler.TenantKey, EvaluateActionJobHandler.UnversionedSettings, CancellationToken.None);
        var release = ClosureRelease.From(load.Index!.Content);
        var cycles = load.Index.Content.Rules.Select(r => r.Document).Where(d => d.Cycle is not null).ToList();

        cycles.Should().NotBeEmpty();
        cycles.Should().OnlyContain(r => release.FindLoneMember(r.RuleKey, r.Version, "period:3/do-not-pay") == null);
        cycles.Should().OnlyContain(r => release.FindLoneMember(r.RuleKey, r.Version, "period:3/due") != null);
    }

    [Fact(DisplayName = "405c must-not-fire: closing a reopened do-not-pay record through the engine's close is refused member_unknown; nothing is written and no completion is filed")]
    public async Task ClosingAReopenedRecord_IsRefused()
    {
        var rig = new ClosureTestRig();
        var record = Guid.Parse("405c0000-0000-4000-8000-0000000000d1");
        rig.Rows[record] = ClosureTestRig.RenewalTask(record, "period:3/do-not-pay");

        var result = await rig.Service().CloseAsync(record, ClosureTestRig.Request(), rig.Caller(), false, "corr-405c", CancellationToken.None);

        result.Refusal!.Status.Should().Be(StatusCodes.Status422UnprocessableEntity);
        result.Refusal.ErrorCode.Should().Be(ClosureCodes.MemberUnknown);
        rig.Writes.Should().BeEmpty();
        rig.Submitted.Should().BeEmpty();
    }
}
