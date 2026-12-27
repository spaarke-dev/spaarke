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

    /// <summary>#4682: a table listed twice. The active row is used, or the first by id when both are active, whatever the order
    /// they are stored in, and the log names the other one.</summary>
    [Theory]
    [InlineData(true, true)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(false, false)]
    public async Task ATableListedTwice_UsesTheActiveOrFirstRow_AndNamesTheOtherInAWarning(bool otherIsActive, bool otherStoredFirst)
    {
        // The other row comes after SourceRef by id when it is active, and before it when it is not.
        var other = otherIsActive ? "00000000-0000-4000-8000-000000000009" : "99999999-0000-4000-8000-000000000000";
        var used = RecordType(SourceRef, "sprk_matter");
        var twin = RecordType(other, "sprk_matter", otherIsActive ? 0 : 1);
        var log = new WarningLog();

        var profile = await ReadAsync(
            "with rules", log, [Profile(Older, "2026-01-01T00:00:00Z")],
            [.. otherStoredFirst ? new[] { twin, used } : [used, twin], RecordType(TargetRef, "sprk_event")]);

        profile.Should().NotBeNull("the profile is on the row that is used");
        profile!.Id.Should().Be(Guid.Parse(Older));
        log.Warnings.Should().ContainSingle().Which.Should().Contain("sprk_matter")
            .And.Contain("Used for field mapping: " + SourceRef).And.Contain("Not used: " + other);
    }

    /// <summary>#4682, must not change: a table whose only row is inactive keeps its mapping.</summary>
    [Fact]
    public async Task ATableWhoseOnlyRowIsInactive_KeepsItsMapping()
    {
        var log = new WarningLog();

        var profile = await ReadAsync(
            "with rules", log, [Profile(Older, "2026-01-01T00:00:00Z")],
            [RecordType(SourceRef, "sprk_matter", stateCode: 1), RecordType(TargetRef, "sprk_event")]);

        profile!.Id.Should().Be(Guid.Parse(Older));
        log.Warnings.Should().BeEmpty();
    }

    private static Task<FieldMappingProfileEntity?> ReadAsync(
        string read, WarningLog log, JsonObject[] stored, JsonObject[]? recordTypes = null)
    {
        var service = new OfflineService(
            new FakeDataverse(
                stored,
                recordTypes ?? [RecordType(SourceRef, "sprk_matter"), RecordType(TargetRef, "sprk_event")],
                refuseExpand: read == "expand refused"),
            log);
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

    private static JsonObject RecordType(string id, string table, int stateCode = 0) => new()
    {
        ["sprk_recordtype_refid"] = id,
        ["sprk_recordlogicalname"] = table,
        ["statecode"] = stateCode,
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

    private sealed class FakeDataverse(JsonObject[] stored, JsonObject[] recordTypes, bool refuseExpand) : HttpMessageHandler
    {
        private const string RulesExpand = "sprk_fieldmappingrule_FieldMappingProfile_sprk_fieldmappingprofile";

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var uri = request.RequestUri!;
            var query = Uri.UnescapeDataString(uri.Query);
            var table = uri.Segments[^1];

            if (table == "sprk_recordtype_refs")
            {
                return Rows(Ordered(recordTypes, query).Select(t => (JsonObject)t.DeepClone()).ToArray());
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

            var rows = Ordered(stored, query)
                .Where(p => query.Contains("_sprk_sourcerecordtype_value eq " + (string)p["_sprk_sourcerecordtype_value"]!))
                .Select(p => (JsonObject)p.DeepClone())
                .ToArray();
            if (expand)
            {
                foreach (var row in rows)
                {
                    row[RulesExpand] = new JsonArray(Rule((string)row["sprk_fieldmappingprofileid"]!));
                }
            }

            return Rows(rows);
        }

        /// <summary>The stored rows, sorted by the query's own $orderby (not the expand's) when it has one.</summary>
        private IEnumerable<JsonObject> Ordered(JsonObject[] rows, string query)
        {
            var orderBy = query.TrimStart('?').Split('&').FirstOrDefault(o => o.StartsWith("$orderby=", StringComparison.Ordinal));
            IOrderedEnumerable<JsonObject>? sorted = null;
            foreach (var term in orderBy?["$orderby=".Length..].Split(',') ?? [])
            {
                var column = term.Split(' ')[0];
                term.Should().EndWith(" asc");
                rows.Should().OnlyContain(p => p.ContainsKey(column), "Dataverse refuses an order on a column the table does not have");
                sorted = sorted is null
                    ? rows.OrderBy(p => SortKey(p, column))
                    : sorted.ThenBy(p => SortKey(p, column));
            }

            return sorted ?? rows.AsEnumerable();
        }

        private static IComparable SortKey(JsonObject row, string column) =>
            row[column]!.GetValueKind() == JsonValueKind.Number ? (int)row[column]!
            : Guid.TryParse((string)row[column]!, out var id) ? new SqlGuid(id) : DateTimeOffset.Parse((string)row[column]!);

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
