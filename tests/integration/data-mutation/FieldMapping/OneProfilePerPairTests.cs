using System.Data.SqlTypes;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Azure.Core;
using FluentAssertions;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Spaarke.Dataverse;
using Xunit;

namespace Sprk.Bff.Api.Tests.Integration.DataMutation.FieldMapping;

/// <summary>
/// #4672: with two active field-mapping profiles for one table pair, every create, Repair, send and push uses the same
/// one (the oldest, then by id), and the log names the others.
/// </summary>
/// <remarks>The production <see cref="DataverseWebApiService"/> over a stand-in for Dataverse that, like Dataverse, returns
/// rows in no useful order unless the request asks for one.</remarks>
[Trait("status", "new")]
public sealed class OneProfilePerPairTests
{
    // Dataverse compares ids by their last bytes first (seen on dev, 2026-12-25), so ...0001 comes before ...0002 although
    // "bbbb" sorts after "aaaa" as text.
    private const string Older = "bbbbbbbb-0000-4000-8000-000000000001";
    private const string Newer = "aaaaaaaa-0000-4000-8000-000000000002";
    private const string SourceRef = "11111111-0000-4000-8000-000000000001";
    private const string TargetRef = "11111111-0000-4000-8000-000000000002";

    private static readonly string[] Reads = ["with rules", "without expand", "expand refused"];

    public static TheoryData<string, bool> EveryReadInBothStoredOrders()
    {
        var data = new TheoryData<string, bool>();
        foreach (var read in Reads)
        {
            data.Add(read, true);
            data.Add(read, false);
        }

        return data;
    }

    [Theory]
    [MemberData(nameof(EveryReadInBothStoredOrders))]
    public async Task TwoActiveProfiles_TheOlderOneApplies_AndTheOtherIsNamedInAWarning(string read, bool newerFirst)
    {
        var older = Profile(Older, "2026-01-01T00:00:00Z");
        var newer = Profile(Newer, "2026-06-01T00:00:00Z");
        var log = new WarningLog();

        var profile = await ReadAsync(read, log, newerFirst ? [newer, older] : [older, newer]);

        profile!.Id.Should().Be(Guid.Parse(Older));
        profile.Rules.Should().ContainSingle().Which.Name.Should().Be("rule of " + Older, "the rules come from the applied profile");
        log.Warnings.Should().ContainSingle(w => w.Contains("Applied: " + Older) && w.Contains("Not applied: " + Newer));
    }

    [Theory]
    [MemberData(nameof(EveryReadInBothStoredOrders))]
    public async Task TwoActiveProfilesCreatedAtTheSameTime_TheIdDecides(string read, bool firstByIdStoredFirst)
    {
        var first = Profile(Older, "2026-01-01T00:00:00Z");
        var second = Profile(Newer, "2026-01-01T00:00:00Z");

        var profile = await ReadAsync(read, new WarningLog(), firstByIdStoredFirst ? [first, second] : [second, first]);

        profile!.Id.Should().Be(Guid.Parse(Older));
    }

    [Fact]
    public async Task OneActiveProfile_IsAppliedWithoutAWarning()
    {
        var log = new WarningLog();

        var profile = await ReadAsync("with rules", log, [Profile(Older, "2026-01-01T00:00:00Z")]);

        profile!.Id.Should().Be(Guid.Parse(Older));
        log.Warnings.Should().BeEmpty();
    }

    private static Task<FieldMappingProfileEntity?> ReadAsync(string read, WarningLog log, JsonObject[] stored)
    {
        var service = new OfflineService(new FakeDataverse(stored, refuseExpand: read == "expand refused"), log);
        return read == "without expand"
            ? service.GetFieldMappingProfileAsync("sprk_matter", "sprk_event")
            : service.GetFieldMappingProfileWithRulesAsync("sprk_matter", "sprk_event");
    }

    private static JsonObject Profile(string id, string createdOn) => new()
    {
        ["sprk_fieldmappingprofileid"] = id,
        ["sprk_name"] = "profile " + id,
        ["createdon"] = createdOn,
        ["_sprk_sourcerecordtype_value"] = SourceRef,
        ["_sprk_targetrecordtype_value"] = TargetRef,
        ["statecode"] = 0,
    };

    private static JsonObject Rule(string profileId) => new()
    {
        ["sprk_fieldmappingruleid"] = Guid.NewGuid().ToString(),
        ["sprk_name"] = "rule of " + profileId,
        ["_sprk_fieldmappingprofile_value"] = profileId,
        ["sprk_sourcefield"] = "sprk_name",
        ["sprk_targetfield"] = "sprk_description",
        ["sprk_isactive"] = true,
    };

    private sealed class FakeDataverse(JsonObject[] stored, bool refuseExpand) : HttpMessageHandler
    {
        private const string RulesExpand = "sprk_fieldmappingrule_FieldMappingProfile_sprk_fieldmappingprofile";

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var uri = request.RequestUri!;
            var query = Uri.UnescapeDataString(uri.Query);
            var table = uri.Segments[^1];

            if (table == "sprk_recordtype_refs")
            {
                return Rows(
                    new JsonObject { ["sprk_recordtype_refid"] = SourceRef, ["sprk_recordlogicalname"] = "sprk_matter" },
                    new JsonObject { ["sprk_recordtype_refid"] = TargetRef, ["sprk_recordlogicalname"] = "sprk_event" });
            }

            if (table == "sprk_fieldmappingrules")
            {
                var owner = stored.Select(p => (string)p["sprk_fieldmappingprofileid"]!).Single(id => query.Contains(id));
                return Rows(Rule(owner));
            }

            if (table != "sprk_fieldmappingprofiles")
            {
                throw new InvalidOperationException("Unexpected request: " + uri);
            }

            query.Should().Contain("statecode eq 0", "only active profiles count");
            var expand = query.Contains("$expand=", StringComparison.Ordinal);
            if (expand && refuseExpand)
            {
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.BadRequest));
            }

            var rows = Ordered(query).Select(p => (JsonObject)p.DeepClone()).ToArray();
            if (expand)
            {
                foreach (var row in rows)
                {
                    row[RulesExpand] = new JsonArray(Rule((string)row["sprk_fieldmappingprofileid"]!));
                }
            }

            return Rows(rows);
        }

        /// <summary>The stored rows, sorted by the profile query's own $orderby (not the expand's) when it has one.</summary>
        private IEnumerable<JsonObject> Ordered(string query)
        {
            var orderBy = query.TrimStart('?').Split('&').FirstOrDefault(o => o.StartsWith("$orderby=", StringComparison.Ordinal));
            IOrderedEnumerable<JsonObject>? sorted = null;
            foreach (var term in orderBy?["$orderby=".Length..].Split(',') ?? [])
            {
                var column = term.Split(' ')[0];
                term.Should().EndWith(" asc");
                stored.Should().OnlyContain(p => p.ContainsKey(column), "Dataverse refuses an order on a column the table does not have");
                sorted = sorted is null
                    ? stored.OrderBy(p => SortKey(p, column))
                    : sorted.ThenBy(p => SortKey(p, column));
            }

            return sorted ?? stored.AsEnumerable();
        }

        private static IComparable SortKey(JsonObject row, string column) =>
            Guid.TryParse((string)row[column]!, out var id) ? new SqlGuid(id) : DateTimeOffset.Parse((string)row[column]!);

        private static Task<HttpResponseMessage> Rows(params JsonObject[] rows) =>
            Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(
                    JsonSerializer.Serialize(new { value = rows }), Encoding.UTF8, "application/json"),
            });
    }

    private sealed class WarningLog : ILogger<DataverseWebApiService>
    {
        private readonly List<string> _warnings = [];

        /// <summary>Warnings about more than one profile; the refused expand logs one of its own.</summary>
        public IEnumerable<string> Warnings => _warnings.Where(w => !w.StartsWith("$expand failed", StringComparison.Ordinal));

        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(
            LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
        {
            if (logLevel >= LogLevel.Warning)
            {
                _warnings.Add(formatter(state, exception));
            }
        }
    }

    private sealed class OfflineService(HttpMessageHandler handler, ILogger<DataverseWebApiService> logger) : DataverseWebApiService(
        new HttpClient(handler),
        new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Dataverse:ServiceUrl"] = "https://test.crm.dynamics.com",
        }).Build(),
        logger,
        new Sprk.Bff.Api.Services.Ai.Membership.NullMembershipCacheInvalidator(
            NullLogger<Sprk.Bff.Api.Services.Ai.Membership.NullMembershipCacheInvalidator>.Instance),
        confidentialClients: null,
        credential: new StaticToken());

    private sealed class StaticToken : TokenCredential
    {
        private static readonly AccessToken Token = new("test-token", DateTimeOffset.MaxValue);

        public override AccessToken GetToken(TokenRequestContext requestContext, CancellationToken cancellationToken) => Token;

        public override ValueTask<AccessToken> GetTokenAsync(TokenRequestContext requestContext, CancellationToken cancellationToken) => new(Token);
    }
}
