using System.Text.Json;
using FluentAssertions;
using Microsoft.Extensions.Logging;
using Microsoft.Xrm.Sdk.Query;
using NodaTime;
using Spaarke.Dataverse;
using Spaarke.Dataverse.Ip;
using Sprk.Bff.Api.Services.Ip;
using Sprk.Bff.Api.Services.Ip.Renewals;
using Sprk.Bff.Api.Services.Rules.Facts;
using Sprk.Bff.Api.Tests.Integration.DataMutation.Ip;
using Sprk.Bff.Api.Tests.Shared.Ip;
using Sprk.Bff.Api.Tests.TestInfrastructure;
using Xunit;
using static Sprk.Bff.Api.Tests.Shared.Ip.IpFactHarness;

namespace Sprk.Bff.Api.Tests.Auth.Ip;

/// <summary>
/// spaarke-ip-module-r1 task 063b (uac-r2 ruling 2026-12-17 (1), condition 1 without <c>sprk_accesspermission</c>): the one BFF read that
/// returns renewal data to a person, the fact document (<c>GET /api/ip/rights/{id}/facts</c>, <see cref="IpFactSource"/>), takes a renewal's
/// effective Secure or Restricted state from the RIGHT it belongs to (the caller's own Read on that right, which the family wall and the
/// right's owner decide), never from a column of the renewal: renewal rows are read only for a right the caller may read, after that check,
/// and a right the caller may not read contributes nothing. Fails closed: an unanswered question is no access.
/// </summary>
/// <remarks>Over the in-memory Dataverse boundary and the access probe double (ADR-038), as <c>IpFactSourceRelatedRightAccessTests</c>.</remarks>
public class IpRenewalReadAccessTests
{
    private static readonly Instant Now = Instant.FromUtc(2026, 12, 17, 9, 0);
    private const string RightSet = "sprk_iprights";

    /// <summary>The open right's parent is the walled right; each has a recorded (paid) W3 renewal row: the parent period 5, the subject period 2.</summary>
    private static IpFactsScenario WalledParentWithRenewals()
    {
        var s = new IpFactsScenario();
        s.World.Row("sprk_ipright", IpFactsScenario.Open)["sprk_parentrightid"] = InMemoryEntityWorld.Ref("sprk_ipright", IpFactsScenario.Walled);
        AddPaidW3Row(s, IpFactsScenario.Walled, 5);
        AddPaidW3Row(s, IpFactsScenario.Open, 2);
        return s;
    }

    private static void AddPaidW3Row(IpFactsScenario s, Guid right, int period) =>
        s.World.Add("sprk_iprenewal", IpRenewalRowId.RowIdOf(right, null, period), ("sprk_rightid", InMemoryEntityWorld.Ref("sprk_ipright", right)),
            ("sprk_periodnumber", period), ("sprk_outcome", InMemoryEntityWorld.Opt(100000000)), ("sprk_paidon", InMemoryEntityWorld.Day("2026-10-05")),
            ("createdby", InMemoryEntityWorld.Ref("systemuser", InMemoryEntityWorld.ApplicationIdentity)));

    private static async Task<JsonElement> ReadOpenAsync(
        IpFactsScenario scenario, Func<IpFactsScenario, CallerRecordAccessProbeDouble> probe, ILogger<IpFactSource>? log = null)
    {
        var (source, _) = SourceFor(scenario, probe, log);
        var result = await source.ReadAsync(IpFactsScenario.Open, Now, UserCaller());
        result.Status.Should().Be(IpFactReadStatus.Found);
        return result.Document!.Value;
    }

    [Fact(DisplayName = "063b: a walled parent's renewal history never reaches an outsider's document; an insider and a reader granted the parent see it")]
    public async Task AWalledParentsRenewals_AreShownOnlyToAReaderOfTheParent()
    {
        var insider = await ReadOpenAsync(WalledParentWithRenewals(), s => s.Insider());
        var granted = await ReadOpenAsync(WalledParentWithRenewals(),
            s => s.Outsider().AnswerAppOnly(IpFactsScenario.CallerSystemUser, RightSet, IpFactsScenario.Walled, AccessRights.Read));
        var outsider = await ReadOpenAsync(WalledParentWithRenewals(), s => s.Outsider());

        insider.GetProperty("parent").GetProperty("lastPaidPeriod").GetInt32().Should().Be(5, "must fire: the insider reads the parent's history");
        granted.GetProperty("parent").GetProperty("lastPaidPeriod").GetInt32().Should().Be(5, "must not over-hide: Read on the parent shows it");
        outsider.GetProperty("parent").ValueKind.Should().Be(JsonValueKind.Null, "the parent the caller cannot read, and its renewals, are absent");
        outsider.GetProperty("renewal").GetProperty("lastPaidPeriod").GetInt32().Should().Be(2, "the subject's own history is the subject's alone");
    }

    [Fact(DisplayName = "A walled parent whose renewal history cannot be read: its rows are neither read nor judged, nothing about it is logged, and the document is the one with no parent")]
    public async Task AWalledParentsUnreadableHistory_LeavesNoTrace()
    {
        // The parent holds a row that cannot be read as history, and a person's row that is reported in the log. The subject holds a paid row.
        (IpFactsScenario Scenario, Guid[] ParentRows) Build(bool withParent)
        {
            var s = new IpFactsScenario();
            IpRenewalHistoryCases.StoreUsers(s.World);
            AddPaidW3Row(s, IpFactsScenario.Open, 2);
            var ofParent = new[]
            {
                IpRenewalHistoryCases.Row(IpFactsScenario.Walled, 4, creator: IpRenewalHistoryCases.OtherApplication),
                IpRenewalHistoryCases.With(IpRenewalHistoryCases.Row(IpFactsScenario.Walled, 5, creator: IpRenewalHistoryCases.Person),
                    "createdonbehalfby", InMemoryEntityWorld.Ref("systemuser", IpRenewalHistoryCases.OtherApplication)),
            };
            if (withParent)
            {
                s.World.Row("sprk_ipright", IpFactsScenario.Open)["sprk_parentrightid"] = InMemoryEntityWorld.Ref("sprk_ipright", IpFactsScenario.Walled);
                foreach (var row in ofParent)
                    s.World.Add(row.LogicalName, row.Id, row.Attributes.Select(a => (a.Key, (object?)a.Value)).ToArray());
            }

            return (s, ofParent.Select(r => r.Id).ToArray());
        }

        // Every id the renewal queries ask for: the rights, and the computed ids of their rows.
        static HashSet<Guid> Asked(IpFactsScenario s) => s.World.Entities.Invocations.SelectMany(i => i.Arguments).OfType<QueryExpression>()
            .Where(q => q.EntityName == "sprk_iprenewal").SelectMany(q => q.Criteria.Filters.Append(q.Criteria)).SelectMany(f => f.Conditions)
            .SelectMany(c => c.Values).OfType<Guid>().ToHashSet();
        var parentIds = IpRenewalPeriodRules.PeriodsById(IpFactsScenario.Walled, null).Keys.Append(IpFactsScenario.Walled).ToList();

        var (scenario, parentRows) = Build(withParent: true);
        var log = new IpCreatingActionRaiseTests.ListLogger<IpFactSource>();
        var outsider = await ReadOpenAsync(scenario, s => s.Outsider(), log);
        var (alone, _) = Build(withParent: false);
        var aloneLog = new IpCreatingActionRaiseTests.ListLogger<IpFactSource>();
        var withoutParent = await ReadOpenAsync(alone, s => s.Outsider(), aloneLog);

        outsider.GetRawText().Should().Be(withoutParent.GetRawText(), "byte for byte the document of a right with no parent");
        Asked(scenario).Should().Contain(IpFactsScenario.Open).And.NotIntersectWith(parentIds);
        scenario.World.UsersRead.Should().BeEmpty("no creator of the parent's rows is looked up");
        log.Entries.Should().Equal(aloneLog.Entries);
        log.Entries.Should().NotContain(e => e.Level >= LogLevel.Warning);
        foreach (var id in parentRows.Append(IpFactsScenario.Walled))
            log.Messages.Should().NotContain(m => m.Contains(id.ToString("D"), StringComparison.OrdinalIgnoreCase));

        // Must fire: for a caller who may read the parent, all of it is there.
        var (open, _) = Build(withParent: true);
        var insiderLog = new IpCreatingActionRaiseTests.ListLogger<IpFactSource>();
        var insider = await ReadOpenAsync(open, s => s.Insider(), insiderLog);
        insider.GetProperty("unavailableFacts").EnumerateArray().Select(f => f.GetString()).Should().Equal("parent.lastPaidPeriod", "parent.lastPaidOn");
        Asked(open).Should().Contain(parentIds);
        open.World.UsersRead.Should().NotBeEmpty();
        insiderLog.Entries.Count(e => e.Level == LogLevel.Warning && e.Message.Contains(IpFactsScenario.Walled.ToString("D"))).Should().Be(2);
    }

    [Fact(DisplayName = "063b: the renewal rows of a right the caller cannot read are never read; the answer is Forbidden, never a document")]
    public async Task ARightTheCallerCannotRead_HasItsRenewalsNeverRead()
    {
        var scenario = WalledParentWithRenewals();
        var (source, _) = SourceFor(scenario, s => s.Outsider());

        var result = await source.ReadAsync(IpFactsScenario.Walled, Now, UserCaller());

        result.Status.Should().Be(IpFactReadStatus.Forbidden);
        result.Document.Should().BeNull();
        scenario.World.Queried.Should().NotContain("sprk_iprenewal", "the right's access is decided before any renewal row is read");
    }

    [Fact(DisplayName = "063b: an unanswered access question on the parent fails closed: no document and no renewal read (never read as access)")]
    public async Task AnUnansweredQuestion_FailsClosed()
    {
        var scenario = WalledParentWithRenewals();
        var (source, _) = SourceFor(scenario,
            s => s.Insider().AnswerAppOnly(IpFactsScenario.CallerSystemUser, RightSet, IpFactsScenario.Walled, null));

        (await source.ReadAsync(IpFactsScenario.Open, Now, UserCaller())).Status.Should().Be(IpFactReadStatus.Forbidden);
        scenario.World.Queried.Should().NotContain("sprk_iprenewal");
    }

    [Fact(DisplayName = "063b: the renewal read selects no access, owner or secure column of the renewal: its state is never taken from the row")]
    public void TheRenewalRead_SelectsNoAccessColumn()
    {
        IpFactSource.RenewalColumns.Should().NotContain(c =>
            c == "ownerid" || c == "owningteam" || c == "owninguser" || c == "owningbusinessunit" || c.Contains("access", StringComparison.OrdinalIgnoreCase)
            || c.Contains("secure", StringComparison.OrdinalIgnoreCase) || c == "sprk_regardingipfamily");
    }
}
