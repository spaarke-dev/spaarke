using System.Net;
using System.Text;
using System.Text.Json.Nodes;
using Azure.Core;
using FluentAssertions;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using Spaarke.Dataverse;
using Sprk.Bff.Api.Services.Ai.Membership;
using Xunit;

namespace Sprk.Bff.Api.Tests.Seam.RecordCreation;

/// <summary>
/// spaarke-ip-module-r1 task 034 (FR-20; review F2): the purpose key at the Dataverse seam, through the REAL
/// <see cref="DataverseWebApiService"/> over a hand-written Web API double that applies the purpose filter the way Dataverse
/// does. The pair reads every consumer uses (create, Repair, /push, send-time mapping, GET /profiles/{s}/{t}) return the pair's
/// BLANK profile only, never a purpose profile, whatever order Dataverse returns the rows in; the purpose read returns the named
/// purpose's and the blank profiles, with the key; a key that is not a lower-case code never reaches Dataverse.
/// </summary>
/// <remarks>The double answers a profile query with every row when its filter does not name the purpose column, so a pair read
/// that loses its <c>sprk_purposekey eq null</c> clause fails here (it would return the divisional profile, listed first).
/// No <c>Mock&lt;HttpMessageHandler&gt;</c> (ADR-038 B1).</remarks>
public class FieldMappingProfilePurposeReadSeamTests
{
    private const string Right = "sprk_ipright";

    [Fact]
    public async Task PairReadWithRules_ReturnsTheBlankProfile_NeverAPurposeProfileListedFirst()
    {
        var dataverse = new FakeProfiles(("divisional copy", "divisional"), ("general copy", null));

        var profile = await new OfflineService(dataverse).GetFieldMappingProfileWithRulesAsync(Right, Right);

        profile!.Name.Should().Be("general copy");
        dataverse.ProfileQueries.Should().ContainSingle().Which.Should().Contain("sprk_purposekey eq null");
    }

    [Fact]
    public async Task PairRead_ReturnsTheBlankProfile_NeverAPurposeProfileListedFirst()
    {
        var dataverse = new FakeProfiles(("divisional copy", "divisional"), ("general copy", null));

        var profile = await new OfflineService(dataverse).GetFieldMappingProfileAsync(Right, Right);

        profile!.Name.Should().Be("general copy");
    }

    [Fact]
    public async Task PairRead_APairWithOnlyPurposeProfiles_HasNoProfile()
    {
        var dataverse = new FakeProfiles(("divisional copy", "divisional"));

        (await new OfflineService(dataverse).GetFieldMappingProfileWithRulesAsync(Right, Right)).Should().BeNull();
    }

    [Fact]
    public async Task PurposeRead_ReturnsTheNamedPurposesAndTheBlankProfiles_WithTheirKeys()
    {
        var dataverse = new FakeProfiles(("national copy", "pct-national-entry"), ("divisional copy", "divisional"), ("general copy", null));

        var profiles = await new OfflineService(dataverse).GetFieldMappingProfilesForPurposeWithRulesAsync(Right, Right, "divisional");

        profiles.Select(p => (p.Name, p.PurposeKey)).Should().BeEquivalentTo(new[]
        {
            ("divisional copy", (string?)"divisional"),
            ("general copy", (string?)null),
        });
        profiles.Should().OnlyContain(p => p.SourceEntity == Right && p.TargetEntity == Right && p.Rules != null);
        dataverse.ProfileQueries.Should().ContainSingle().Which.Should().Contain("$orderby=createdon asc,sprk_fieldmappingprofileid asc");
        dataverse.ProfileQueries.Should().ContainSingle().Which.Should().Contain("$select=").And.Contain(",sprk_purposekey");
    }

    [Theory]
    [InlineData("divisional' or sprk_name ne 'x")]
    [InlineData("Divisional")]
    [InlineData("")]
    public async Task PurposeRead_AKeyThatIsNotALowerCaseCode_IsRefused_BeforeAnythingIsSent(string key)
    {
        var dataverse = new FakeProfiles(("general copy", null));

        var read = () => new OfflineService(dataverse).GetFieldMappingProfilesForPurposeWithRulesAsync(Right, Right, key);

        await read.Should().ThrowAsync<ArgumentException>();
        dataverse.Requests.Should().Be(0);
    }

    /// <summary>
    /// A Dataverse Web API double for the reads the profile queries make: the record-type catalog (one row for
    /// <c>sprk_ipright</c>), <c>sprk_fieldmappingprofiles</c> filtered on the purpose key as Dataverse would (<c>eq null</c>;
    /// <c>eq 'x' or eq null</c>; no purpose clause: every row), and <c>sprk_fieldmappingrules</c> (none). Anything else is refused.
    /// </summary>
    private sealed class FakeProfiles(params (string Name, string? Purpose)[] rows) : HttpMessageHandler
    {
        private static readonly Guid RightTypeId = Guid.Parse("6f1c1f3e-34b6-4f63-9d0c-1b2c3d4e5f60");

        public List<string> ProfileQueries { get; } = [];

        public int Requests { get; private set; }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Requests++;
            var path = Uri.UnescapeDataString(request.RequestUri!.AbsolutePath);
            var query = Uri.UnescapeDataString(request.RequestUri.Query);

            if (request.Method == HttpMethod.Get && path.EndsWith("/sprk_recordtype_refs", StringComparison.Ordinal))
            {
                return Json(new JsonObject
                {
                    ["value"] = new JsonArray(new JsonObject
                    {
                        ["sprk_recordtype_refid"] = RightTypeId.ToString("D"),
                        ["sprk_recordlogicalname"] = Right,
                    }),
                });
            }

            if (request.Method == HttpMethod.Get && path.EndsWith("/sprk_fieldmappingprofiles", StringComparison.Ordinal))
            {
                ProfileQueries.Add(query);
                var named = System.Text.RegularExpressions.Regex.Match(query, @"sprk_purposekey eq '([^']*)'");
                var visible = rows.Where(r =>
                    named.Success ? r.Purpose is null || r.Purpose == named.Groups[1].Value
                    : query.Contains("sprk_purposekey eq null", StringComparison.Ordinal) ? r.Purpose is null
                    : true);
                return Json(new JsonObject
                {
                    ["value"] = new JsonArray(visible.Select(r => (JsonNode)Row(r.Name, r.Purpose)).ToArray()),
                });
            }

            // The rules-less pair read asks for the chosen profile's rules separately: none here.
            if (request.Method == HttpMethod.Get && path.EndsWith("/sprk_fieldmappingrules", StringComparison.Ordinal))
                return Json(new JsonObject { ["value"] = new JsonArray() });

            throw new InvalidOperationException($"FakeProfiles does not answer {request.Method} {path}{query}.");
        }

        private static JsonObject Row(string name, string? purpose) => new()
        {
            ["sprk_fieldmappingprofileid"] = Guid.NewGuid().ToString("D"),
            ["sprk_name"] = name,
            ["_sprk_sourcerecordtype_value"] = RightTypeId.ToString("D"),
            ["_sprk_targetrecordtype_value"] = RightTypeId.ToString("D"),
            ["statecode"] = 0,
            ["sprk_purposekey"] = purpose,
            ["sprk_fieldmappingrule_FieldMappingProfile_sprk_fieldmappingprofile"] = new JsonArray(),
        };

        private static Task<HttpResponseMessage> Json(JsonNode body) => Task.FromResult(
            new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(body.ToJsonString(), Encoding.UTF8, "application/json"),
            });
    }

    /// <summary>The real <see cref="DataverseWebApiService"/> over <see cref="FakeProfiles"/>, through its test constructor.</summary>
    private sealed class OfflineService(FakeProfiles dataverse) : DataverseWebApiService(
        new HttpClient(dataverse),
        new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Dataverse:ServiceUrl"] = "https://test.crm.dynamics.com",
        }).Build(),
        NullLogger<DataverseWebApiService>.Instance,
        new NullMembershipCacheInvalidator(NullLogger<NullMembershipCacheInvalidator>.Instance),
        confidentialClients: null,
        credential: new StaticTokenCredential());

    private sealed class StaticTokenCredential : TokenCredential
    {
        private static readonly AccessToken Token = new("app-token", DateTimeOffset.MaxValue);

        public override AccessToken GetToken(TokenRequestContext requestContext, CancellationToken cancellationToken) => Token;

        public override ValueTask<AccessToken> GetTokenAsync(TokenRequestContext requestContext, CancellationToken cancellationToken) =>
            new(Token);
    }
}
