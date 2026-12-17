using FluentAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using Spaarke.Dataverse;
using Sprk.Bff.Api.Infrastructure.Dataverse;
using Sprk.Bff.Api.Services.Rules.Provenance;
using Xunit;

namespace Sprk.Bff.Api.Tests.Services.Rules.Provenance;

/// <summary>
/// spaarke-rules-engine-r1 task 419: how many Tasks each rule version created and how many are still open (FR-27, FR-39), per caller, after
/// trimming (the uac-r2 absent-record rules). The caller's own Dataverse security context is <see cref="FakeUserClient"/>.
/// </summary>
public sealed class ReportByVersionServiceTests
{
    private const string Pat = "US-PAT-OA-NONFINAL";
    private const string Tm = "US-TM-OA-NONFINAL";
    private const string Release = "docketing/us/2027.Q1-draft";

    private static readonly string[] Everyone = ["insider", "outsider"];
    private static readonly string[] InsidersOnly = ["insider"];

    private static ReportByVersionService Service(FakeUserClient user) => new(user, NullLogger<ReportByVersionService>.Instance);

    /// <summary>The fixture: PAT v6 (3 Tasks, 2 open), PAT v7 (2 Tasks, both open), TM v1 (1 Task, completed), plus one system Action (not a Task).</summary>
    private static FakeUserClient Fixture()
    {
        var user = new FakeUserClient();
        user.Add(Pat, "6", Release, EventStatusCode.Open, Everyone);
        user.Add(Pat, "6", Release, EventStatusCode.OnHold, Everyone);
        user.Add(Pat, "6", Release, EventStatusCode.Completed, Everyone);
        user.Add(Pat, "7", Release, EventStatusCode.Open, Everyone);
        user.Add(Pat, "7", Release, EventStatusCode.Draft, Everyone);
        user.Add(Tm, "1", Release, EventStatusCode.Completed, Everyone);
        user.Add(Pat, "7", Release, EventStatusCode.Open, Everyone, kind: 100000000); // an Action type: not a Task
        return user;
    }

    [Fact(DisplayName = "AC 4: the counts match the fixture (created and still open, per rule version), ordered by key then version")]
    public async Task Counts_MatchTheFixture()
    {
        var result = await Service(Fixture()).ReportAsync(null, CancellationToken.None);

        result.Outcome.Should().Be(ReportOutcome.Ok);
        result.Report!.Versions.Should().Equal(
            new RuleVersionCount(Pat, 6, Release, Created: 3, Open: 2),
            new RuleVersionCount(Pat, 7, Release, Created: 2, Open: 2),
            new RuleVersionCount(Tm, 1, Release, Created: 1, Open: 0));
    }

    [Fact(DisplayName = "Open means not completed, closed, cancelled, transferred or no-further-action; an unreadable status is created but not open")]
    public async Task OpenStatuses()
    {
        var user = new FakeUserClient();
        foreach (var open in new[] { EventStatusCode.Draft, EventStatusCode.Open, EventStatusCode.OnHold, EventStatusCode.Reassigned })
        {
            user.Add(Pat, "1", Release, open, Everyone);
        }

        foreach (var done in new[] { EventStatusCode.Completed, EventStatusCode.Closed, EventStatusCode.Cancelled, EventStatusCode.Transferred, EventStatusCode.NoFurtherAction })
        {
            user.Add(Pat, "1", Release, done, Everyone);
        }

        var result = await Service(user).ReportAsync(null, CancellationToken.None);

        result.Report!.Versions.Should().ContainSingle().Which.Should().Be(new RuleVersionCount(Pat, 1, Release, Created: 9, Open: 4));
    }

    [Fact(DisplayName = "The same rule version in two releases is two rows")]
    public async Task SameVersionTwoReleases_TwoRows()
    {
        var user = new FakeUserClient();
        user.Add(Pat, "6", "docketing/us/a", EventStatusCode.Open, Everyone);
        user.Add(Pat, "6", "docketing/us/b", EventStatusCode.Open, Everyone);
        user.Add(Pat, "6", "docketing/us/b", EventStatusCode.Open, Everyone);

        var result = await Service(user).ReportAsync(null, CancellationToken.None);

        result.Report!.Versions.Should().Equal(
            new RuleVersionCount(Pat, 6, "docketing/us/a", 1, 1),
            new RuleVersionCount(Pat, 6, "docketing/us/b", 2, 2));
    }

    [Fact(DisplayName = "uac-r2 rule 1 (required): an outsider's report equals an insider's minus the walled Tasks, and counts nothing it cannot read")]
    public async Task Outsider_EqualsInsiderMinusTheWalled()
    {
        var user = Fixture();
        user.Add(Pat, "6", Release, EventStatusCode.Open, InsidersOnly);       // walled: a v6 Task
        user.Add(Pat, "6", Release, EventStatusCode.Open, InsidersOnly);       // walled: another
        user.Add("US-DES-OA-FINAL", "2", Release, EventStatusCode.Open, InsidersOnly); // walled: the ONLY Task of a rule version
        var service = Service(user);

        user.Caller = "insider";
        var insider = (await service.ReportAsync(null, CancellationToken.None)).Report!;
        user.Caller = "outsider";
        var outsider = (await service.ReportAsync(null, CancellationToken.None)).Report!;

        insider.Versions.Should().Contain(new RuleVersionCount(Pat, 6, Release, Created: 5, Open: 4));
        insider.Versions.Should().Contain(new RuleVersionCount("US-DES-OA-FINAL", 2, Release, 1, 1));
        outsider.Versions.Should().Equal((await ReportOf(Fixture())).Versions, "the outsider sees exactly what is left when the walled Tasks are not there");
        outsider.Versions.Should().NotContain(v => v.RuleKey == "US-DES-OA-FINAL", "a rule version whose Tasks are all walled is absent, not a row of zeros");
    }

    [Fact(DisplayName = "uac-r2 rule 1: nothing in the answer counts what the caller cannot read: only the report's own fields exist, no total, page count or 'N more'")]
    public void TheAnswerCarriesNoTotal()
    {
        typeof(ByVersionReportResponse).GetProperties().Select(p => p.Name).Should().Equal("Versions");
        typeof(RuleVersionCount).GetProperties().Select(p => p.Name).Should().BeEquivalentTo("RuleKey", "RuleVersion", "ReleaseId", "Created", "Open");
        typeof(ReportResult).GetProperties().Select(p => p.Name).Should().BeEquivalentTo("Outcome", "Report", "ErrorCode");
        typeof(ByVersionReportResponse).GetProperties().Concat(typeof(RuleVersionCount).GetProperties())
            .Should().NotContain(p => p.PropertyType == typeof(Guid) || p.Name.Contains("Task", StringComparison.Ordinal) || p.Name.Contains("Total", StringComparison.Ordinal), "aggregate only: no Task id or total");
    }

    [Fact(DisplayName = "uac-r2: every page is read under the caller's own context and the counts are per request, not shared: A's counts never reach B")]
    public async Task CountsArePerRequest()
    {
        var user = Fixture();
        user.Add(Pat, "6", Release, EventStatusCode.Open, InsidersOnly);
        var service = Service(user);

        user.Caller = "insider";
        var first = (await service.ReportAsync(null, CancellationToken.None)).Report!;
        user.Caller = "outsider";
        var second = (await service.ReportAsync(null, CancellationToken.None)).Report!;
        user.Caller = "insider";
        var third = (await service.ReportAsync(null, CancellationToken.None)).Report!;

        first.Versions.Single(v => v.RuleVersion == 6).Created.Should().Be(4);
        second.Versions.Single(v => v.RuleVersion == 6).Created.Should().Be(3, "the second request is the outsider's own count");
        third.Versions.Should().Equal(first.Versions);
    }

    [Fact(DisplayName = "A caller who may read nothing gets an empty report (not an error, not a count)")]
    public async Task ReadsNothing_IsEmpty()
    {
        var user = Fixture();
        user.Caller = "stranger";

        var result = await Service(user).ReportAsync(null, CancellationToken.None);

        result.Outcome.Should().Be(ReportOutcome.Ok);
        result.Report!.Versions.Should().BeEmpty();
    }

    [Fact(DisplayName = "Paging: every page is read and the counts add up across pages (a link that points elsewhere is followed relative to the API root)")]
    public async Task Pages_AreAllRead()
    {
        var user = Fixture();
        user.PageSize = 2;

        var result = await Service(user).ReportAsync(null, CancellationToken.None);

        user.Paths.Should().HaveCountGreaterThan(2);
        result.Report!.Versions.Should().Equal((await ReportOf(Fixture())).Versions);
    }

    [Fact(DisplayName = "ruleKey narrows the read to that rule (in the query, so other rules are never read), and a bad key is refused before any read")]
    public async Task RuleKeyFilter()
    {
        var user = Fixture();

        var result = await Service(user).ReportAsync(Pat, CancellationToken.None);

        result.Report!.Versions.Should().OnlyContain(v => v.RuleKey == Pat);
        user.Paths.Should().ContainSingle().Which.Should().Contain($"sprk_rulekey eq '{Pat}'");

        var bad = user.Paths.Count;
        await FluentActions.Awaiting(() => Service(user).ReportAsync("x' or 1 eq 1", CancellationToken.None)).Should().ThrowAsync<ArgumentException>();
        user.Paths.Count.Should().Be(bad, "an invalid rule key is never put in a query");
    }

    [Theory(DisplayName = "IsRuleKey: the rule schema's key pattern, nothing else")]
    [InlineData("US-PAT-OA-NONFINAL", true)]
    [InlineData("A-1", true)]
    [InlineData("us-pat", false)]
    [InlineData("US", false)]
    [InlineData("US-PAT'", false)]
    [InlineData("US-PAT OA", false)]
    [InlineData("", false)]
    [InlineData(null, false)]
    public void IsRuleKey(string? key, bool expected) => ReportByVersionService.IsRuleKey(key).Should().Be(expected);

    [Fact(DisplayName = "The query asks Dataverse for engine rows with a rule key, as the caller (the user client), selecting stamps and status only")]
    public async Task TheQuery()
    {
        var user = Fixture();

        await Service(user).ReportAsync(null, CancellationToken.None);

        var path = user.Paths.Should().ContainSingle().Subject;
        path.Should().StartWith("sprk_events?$select=sprk_rulekey,sprk_ruleversion,sprk_releaseid,statuscode");
        path.Should().Contain("sprk_source eq 5").And.Contain("sprk_rulekey ne null");
        path.Should().NotContain("sprk_eventname", "no Task name is read").And.NotContain("sprk_description");
    }

    [Theory(DisplayName = "Fail closed: a read that cannot be answered as the caller returns nothing at all (no partial counts)")]
    [InlineData(DataverseUserClientErrorCodes.UserContextRequired, 0)]
    [InlineData(DataverseUserClientErrorCodes.AccessDenied, 403)]
    [InlineData(DataverseUserClientErrorCodes.RateLimited, 429)]
    [InlineData(DataverseUserClientErrorCodes.ServiceError, 500)]
    public async Task Failure_ReturnsNothing(string code, int status)
    {
        var user = Fixture();
        user.Failure = DataverseUserResponse.Fail(status, code, "the reason");

        var result = await Service(user).ReportAsync(null, CancellationToken.None);

        result.Outcome.Should().Be(ReportOutcome.Unavailable);
        result.ErrorCode.Should().Be(ProvenanceErrors.ReportUnavailable);
        result.Report.Should().BeNull();
    }

    [Fact(DisplayName = "Fail closed: a later page that fails discards the counts of the pages before it")]
    public async Task LaterPageFails_NoPartialCounts()
    {
        var user = Fixture();
        user.PageSize = 2;
        user.FailFromRequest = 2;

        var result = await Service(user).ReportAsync(null, CancellationToken.None);

        result.Outcome.Should().Be(ReportOutcome.Unavailable);
        result.Report.Should().BeNull();
    }

    [Fact(DisplayName = "Fail closed: a next-page link that is not into the Web API is not followed, and the report is Unavailable, not a short count")]
    public async Task UnaddressableNextLink_IsUnavailable()
    {
        var user = Fixture();
        user.PageSize = 2;
        user.NextLinkHost = "https://elsewhere.example.com/other/";

        var result = await Service(user).ReportAsync(null, CancellationToken.None);

        result.Outcome.Should().Be(ReportOutcome.Unavailable);
        result.Report.Should().BeNull();
    }

    [Fact(DisplayName = "Fail closed: more readable rows than the report reads is TooLarge with no counts")]
    public async Task TooManyRows_IsTooLarge()
    {
        var user = new FakeUserClient { PageSize = 5000 };
        for (var i = 0; i < ReportByVersionService.MaxRows + 1; i++)
        {
            user.Add(Pat, "6", Release, EventStatusCode.Open, Everyone);
        }

        var result = await Service(user).ReportAsync(null, CancellationToken.None);

        result.Outcome.Should().Be(ReportOutcome.TooLarge);
        result.ErrorCode.Should().Be(ProvenanceErrors.ReportTooLarge);
        result.Report.Should().BeNull();
    }

    [Fact(DisplayName = "A row with an incomplete stamp (a version that is not a whole number) is left out, not counted under a guess")]
    public async Task IncompleteStamp_IsLeftOut()
    {
        var user = Fixture();
        user.Add(Pat, "v7", Release, EventStatusCode.Open, Everyone);
        user.Add(Pat, "0", Release, EventStatusCode.Open, Everyone);
        user.Add(Pat, "", Release, EventStatusCode.Open, Everyone);

        var result = await Service(user).ReportAsync(null, CancellationToken.None);

        result.Report!.Versions.Should().Equal((await ReportOf(Fixture())).Versions);
    }

    [Fact(DisplayName = "The report never writes (the fake client throws on any write)")]
    public async Task NeverWrites()
    {
        var result = await Service(Fixture()).ReportAsync(null, CancellationToken.None);

        result.Outcome.Should().Be(ReportOutcome.Ok);
    }

    private static async Task<ByVersionReportResponse> ReportOf(FakeUserClient user) =>
        (await Service(user).ReportAsync(null, CancellationToken.None)).Report!;
}
