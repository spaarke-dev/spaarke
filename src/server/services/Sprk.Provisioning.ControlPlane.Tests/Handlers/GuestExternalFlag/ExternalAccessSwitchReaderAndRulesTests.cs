// -----------------------------------------------------------------------------
// ExternalAccessSwitchReaderAndRulesTests.cs
//
// P2-C (H11b) — the pure rules of the external-access switch write and its read-only Dataverse client over a real
// HttpClient wrapping a hand-written HttpMessageHandler (never Mock<HttpMessageHandler>, ADR-038):
//
//   Rules   the field-security verdict (verified / unsecured / no sprk_accesspermission table / a script column missing),
//           IsOn as the BFF parses it, and the two-slot check (a missing slot is "not on").
//   Client  business records: a metadata discovery of every table carrying sprk_accesspermission (nothing found, a
//           must-include table missing or an unsafe name = NotProven), then one $top=1 GET per discovered table; any row =
//           present; a 400/404 on a discovered table OUTSIDE the must-include set = NotProven (it can never be read); any
//           other failure, and a 400/404 on a must-include table = Failure (never "none");
//           field security: the discovery query per column, then one strong-consistency IsSecured GET per pair; a
//           non-boolean IsSecured, a failed read or a carrying table with an unsafe logical name is a Failure (never
//           "secured"; the name is never put in a URL). Every request is a GET.
// -----------------------------------------------------------------------------

using System.Net;
using System.Text;
using Azure.Core;
using FluentAssertions;
using Microsoft.Extensions.Options;
using Sprk.Provisioning.ControlPlane.Handlers.GuestExternalFlag;
using Sprk.Provisioning.ControlPlane.Handlers.UserProvisioning;
using Xunit;

namespace Sprk.Provisioning.ControlPlane.Tests.Handlers.GuestExternalFlag;

public sealed class ExternalAccessSwitchReaderAndRulesTests
{
    private const string TenantId = "11111111-1111-4111-8111-111111111111";
    private const string EnvUrl = "https://spaarke-acme.crm.dynamics.com/";

    // ---- rules ----------------------------------------------------------------------------------------------------

    private static List<AccessMarkerColumnState> AllSecured()
        => ExternalAccessSwitches.ScriptAccessMarkerPairs.Select(p => new AccessMarkerColumnState(p.Table, p.Column, true)).ToList();

    [Fact]
    public void Evaluate_EveryColumnSecured_IsVerified_IncludingATableTheScriptDoesNotList()
    {
        var columns = AllSecured();
        columns.Add(new AccessMarkerColumnState("sprk_newtable", "sprk_accesspermission", true));

        AccessMarkerFieldSecurityRules.Evaluate(columns).Should().BeEquivalentTo(new AccessMarkerFieldSecurityVerdict.Verified(11));
    }

    [Fact]
    public void Evaluate_AnUnsecuredColumn_OnAnyCarryingTable_IsUnsecured()
    {
        var columns = AllSecured();
        columns.Add(new AccessMarkerColumnState("sprk_newtable", "sprk_accesspermission", false));

        AccessMarkerFieldSecurityRules.Evaluate(columns).Should().BeOfType<AccessMarkerFieldSecurityVerdict.Unsecured>()
            .Which.Columns.Should().Equal("sprk_newtable.sprk_accesspermission");
    }

    [Fact]
    public void Evaluate_NoTableCarryingTheAccessPermission_IsUnverifiable_NeverVerified()
        => AccessMarkerFieldSecurityRules.Evaluate([]).Should().BeOfType<AccessMarkerFieldSecurityVerdict.Unverifiable>();

    [Fact]
    public void Evaluate_AScriptColumnMissing_IsUnverifiable()
        => AccessMarkerFieldSecurityRules.Evaluate(AllSecured().Where(c => c.Column != "sprk_privacystate").ToList())
            .Should().BeOfType<AccessMarkerFieldSecurityVerdict.Unverifiable>()
            .Which.Reason.Should().Contain("sprk_communicationthread.sprk_privacystate");

    [Theory]
    [InlineData("true", true)]
    [InlineData("True", true)]
    [InlineData(" TRUE ", true)]
    [InlineData("false", false)]
    [InlineData("1", false)]
    [InlineData("", false)]
    [InlineData(null, false)]
    public void IsOn_ParsesAsTheBffDoes(string? value, bool on) => ExternalAccessSwitches.IsOn(value).Should().Be(on);

    [Fact]
    public void NotOnBothSlots_AMissingSlotOrSetting_IsNotOn()
    {
        var slots = new Dictionary<string, IReadOnlyDictionary<string, string>>
        {
            ["production"] = new Dictionary<string, string> { ["A"] = "true", ["B"] = "true" },
        };
        ExternalAccessSwitchStep.NotOnBothSlots(slots, ["A", "B"], ExternalAccessSwitches.IsOn).Should().Equal("A", "B");

        var both = new Dictionary<string, IReadOnlyDictionary<string, string>>
        {
            ["production"] = new Dictionary<string, string> { ["A"] = "true", ["B"] = "true" },
            ["staging"] = new Dictionary<string, string> { ["A"] = "true" },
        };
        ExternalAccessSwitchStep.NotOnBothSlots(both, ["A", "B"], ExternalAccessSwitches.IsOn).Should().Equal("B");
    }

    // ---- business records -----------------------------------------------------------------------------------------

    /// <summary>The metadata discovery: every must-include table, one more carrying table, and one that does not carry it.</summary>
    private static string Discovery(IEnumerable<(string Set, string Key)>? tables = null)
    {
        var carrying = (tables ?? ExternalAccessSwitches.BusinessRecordTables.Append(("sprk_newthings", "sprk_newthingid")))
            .Select(t => $"{{\"LogicalName\":\"{t.Set.TrimEnd('s')}\",\"EntitySetName\":\"{t.Set}\",\"PrimaryIdAttribute\":\"{t.Key}\"," +
                         "\"Attributes\":[{\"LogicalName\":\"sprk_accesspermission\"}]}")
            .Append("{\"LogicalName\":\"account\",\"EntitySetName\":\"accounts\",\"PrimaryIdAttribute\":\"accountid\",\"Attributes\":[]}");
        return $"{{\"value\":[{string.Join(",", carrying)}]}}";
    }

    private static bool IsDiscovery(HttpRequestMessage r) => r.RequestUri!.AbsolutePath.EndsWith("/EntityDefinitions", StringComparison.Ordinal);

    [Fact]
    public async Task Probe_NoRowAnywhere_IsNone_OneTopOneGetPerDiscoveredTable_IncludingOneOutsideTheSanitySet()
    {
        var http = new FakeHttp(r => Json(HttpStatusCode.OK, IsDiscovery(r) ? Discovery() : "{\"value\":[]}"));

        var outcome = await Reader(http).ProbeBusinessRecordsAsync(EnvUrl, TenantId, CancellationToken.None);

        var none = outcome.Should().BeOfType<BusinessRecordProbeOutcome.None>().Subject;
        none.EntitySetsRead.Should().HaveCount(ExternalAccessSwitches.BusinessRecordTables.Count + 1).And.Contain("sprk_newthings");
        none.EntitySetsRead.Should().NotContain("accounts", "a table without sprk_accesspermission is not probed");
        http.Requests.Should().HaveCount(1 + ExternalAccessSwitches.BusinessRecordTables.Count + 1);
        http.Requests.Should().OnlyContain(r => r.Method == HttpMethod.Get, "the probe is read-only");
        http.Requests[0].Uri.Should().Contain("EntityDefinitions").And.Contain("EntitySetName").And.Contain("PrimaryIdAttribute")
            .And.Contain("sprk_accesspermission");
        http.Requests.Skip(1).Should().OnlyContain(r => r.Uri.Contains("$top=1"));
        http.Requests.Should().Contain(r => r.Uri.Contains("/api/data/v9.2/sprk_matters?$select=sprk_matterid&$top=1"));
        http.Requests.Should().Contain(r => r.Uri.Contains("/api/data/v9.2/sprk_newthings?$select=sprk_newthingid&$top=1"));
    }

    [Fact]
    public async Task Probe_ARowInADiscoveredTableOutsideTheSanitySet_IsPresent()
    {
        var http = new FakeHttp(r => Json(HttpStatusCode.OK, IsDiscovery(r)
            ? Discovery()
            : r.RequestUri!.AbsolutePath.EndsWith("/sprk_newthings", StringComparison.Ordinal)
                ? "{\"value\":[{\"sprk_newthingid\":\"aaaaaaaa-0000-4000-8000-000000000001\"}]}"
                : "{\"value\":[]}"));

        (await Reader(http).ProbeBusinessRecordsAsync(EnvUrl, TenantId, CancellationToken.None))
            .Should().BeOfType<BusinessRecordProbeOutcome.Present>().Which.EntitySets.Should().Equal("sprk_newthings");
    }

    [Fact]
    public async Task Probe_ARowInOneTable_IsPresent_NamingTheTable()
    {
        var http = new FakeHttp(r => Json(HttpStatusCode.OK, IsDiscovery(r)
            ? Discovery()
            : r.RequestUri!.AbsolutePath.EndsWith("/sprk_documents", StringComparison.Ordinal)
                ? "{\"value\":[{\"sprk_documentid\":\"aaaaaaaa-0000-4000-8000-000000000001\"}]}"
                : "{\"value\":[]}"));

        (await Reader(http).ProbeBusinessRecordsAsync(EnvUrl, TenantId, CancellationToken.None))
            .Should().BeOfType<BusinessRecordProbeOutcome.Present>().Which.EntitySets.Should().Equal("sprk_documents");
    }

    [Fact]
    public async Task Probe_ADiscoveryFindingNothing_IsNotProven_NeverNone()
    {
        var http = new FakeHttp(r => Json(HttpStatusCode.OK, IsDiscovery(r) ? Discovery([]) : "{\"value\":[]}"));

        (await Reader(http).ProbeBusinessRecordsAsync(EnvUrl, TenantId, CancellationToken.None))
            .Should().BeOfType<BusinessRecordProbeOutcome.NotProven>();
        http.Requests.Should().ContainSingle("no table is probed when discovery finds none");
    }

    [Fact]
    public async Task Probe_ADiscoveryMissingASanityTable_IsNotProven_NamingIt()
    {
        var http = new FakeHttp(r => Json(HttpStatusCode.OK, IsDiscovery(r)
            ? Discovery(ExternalAccessSwitches.BusinessRecordTables.Where(t => t.EntitySet != "sprk_events"))
            : "{\"value\":[]}"));

        (await Reader(http).ProbeBusinessRecordsAsync(EnvUrl, TenantId, CancellationToken.None))
            .Should().BeOfType<BusinessRecordProbeOutcome.NotProven>().Which.Reason.Should().Contain("sprk_events");
    }

    [Fact]
    public async Task Probe_ACarryingTableWithAnUnsafeEntitySet_IsNotProven_AndIsNeverPutInAUrl()
    {
        var http = new FakeHttp(r => Json(HttpStatusCode.OK, IsDiscovery(r)
            ? Discovery(ExternalAccessSwitches.BusinessRecordTables.Append(("bad?set", "badid")))
            : "{\"value\":[]}"));

        (await Reader(http).ProbeBusinessRecordsAsync(EnvUrl, TenantId, CancellationToken.None))
            .Should().BeOfType<BusinessRecordProbeOutcome.NotProven>();
        http.Requests.Should().ContainSingle();
    }

    [Theory]
    [InlineData(HttpStatusCode.Forbidden)]
    [InlineData(HttpStatusCode.ServiceUnavailable)]
    public async Task Probe_AFailedDiscovery_IsFailure_NeverNone(HttpStatusCode status)
    {
        var http = new FakeHttp(r => IsDiscovery(r) ? Json(status, "{\"error\":{}}") : Json(HttpStatusCode.OK, "{\"value\":[]}"));

        (await Reader(http).ProbeBusinessRecordsAsync(EnvUrl, TenantId, CancellationToken.None))
            .Should().BeOfType<BusinessRecordProbeOutcome.Failure>();
    }

    [Theory]
    [InlineData(HttpStatusCode.NotFound)]
    [InlineData(HttpStatusCode.Forbidden)]
    [InlineData(HttpStatusCode.ServiceUnavailable)]
    public async Task Probe_AFailedRead_IsFailure_NeverNone(HttpStatusCode status)
    {
        var http = new FakeHttp(r => IsDiscovery(r)
            ? Json(HttpStatusCode.OK, Discovery())
            : r.RequestUri!.AbsolutePath.EndsWith("/sprk_projects", StringComparison.Ordinal)
                ? Json(status, "{\"error\":{}}")
                : Json(HttpStatusCode.OK, "{\"value\":[]}"));

        (await Reader(http).ProbeBusinessRecordsAsync(EnvUrl, TenantId, CancellationToken.None))
            .Should().BeOfType<BusinessRecordProbeOutcome.Failure>().Which.Diagnostic.Should().Contain("sprk_projects");
    }
    [Theory]
    [InlineData(HttpStatusCode.BadRequest)]
    [InlineData(HttpStatusCode.NotFound)]
    public async Task Probe_A400Or404OnADiscoveredTableOutsideTheSanitySet_IsNotProven_NeverARefusal(HttpStatusCode status)
    {
        var http = new FakeHttp(r => IsDiscovery(r)
            ? Json(HttpStatusCode.OK, Discovery())
            : r.RequestUri!.AbsolutePath.EndsWith("/sprk_newthings", StringComparison.Ordinal)
                ? Json(status, "{\"error\":{}}")
                : Json(HttpStatusCode.OK, "{\"value\":[]}"));

        var outcome = await Reader(http).ProbeBusinessRecordsAsync(EnvUrl, TenantId, CancellationToken.None);

        outcome.Should().BeOfType<BusinessRecordProbeOutcome.NotProven>().Which.Reason.Should().Contain("sprk_newthings")
            .And.Contain(((int)status).ToString(System.Globalization.CultureInfo.InvariantCulture));
        http.Requests.Should().HaveCount(1 + ExternalAccessSwitches.BusinessRecordTables.Count + 1, "every other table is still read");
    }

    [Fact]
    public async Task Probe_AnUnreadableDiscoveredTable_AndARowElsewhere_IsPresent()
    {
        var http = new FakeHttp(r => IsDiscovery(r)
            ? Json(HttpStatusCode.OK, Discovery())
            : r.RequestUri!.AbsolutePath.EndsWith("/sprk_newthings", StringComparison.Ordinal)
                ? Json(HttpStatusCode.NotFound, "{\"error\":{}}")
                : r.RequestUri!.AbsolutePath.EndsWith("/sprk_todos", StringComparison.Ordinal)
                    ? Json(HttpStatusCode.OK, "{\"value\":[{\"sprk_todoid\":\"aaaaaaaa-0000-4000-8000-000000000001\"}]}")
                    : Json(HttpStatusCode.OK, "{\"value\":[]}"));

        (await Reader(http).ProbeBusinessRecordsAsync(EnvUrl, TenantId, CancellationToken.None))
            .Should().BeOfType<BusinessRecordProbeOutcome.Present>().Which.EntitySets.Should().Equal("sprk_todos");
    }

    [Theory]
    [InlineData(HttpStatusCode.Unauthorized)]
    [InlineData(HttpStatusCode.Forbidden)]
    [InlineData(HttpStatusCode.RequestTimeout)]
    [InlineData(HttpStatusCode.TooManyRequests)]
    [InlineData(HttpStatusCode.InternalServerError)]
    [InlineData(HttpStatusCode.ServiceUnavailable)]
    public async Task Probe_AnyOtherFailureOnADiscoveredTableOutsideTheSanitySet_IsStillFailure(HttpStatusCode status)
    {
        var http = new FakeHttp(r => IsDiscovery(r)
            ? Json(HttpStatusCode.OK, Discovery())
            : r.RequestUri!.AbsolutePath.EndsWith("/sprk_newthings", StringComparison.Ordinal)
                ? Json(status, "{\"error\":{}}")
                : Json(HttpStatusCode.OK, "{\"value\":[]}"));

        (await Reader(http).ProbeBusinessRecordsAsync(EnvUrl, TenantId, CancellationToken.None))
            .Should().BeOfType<BusinessRecordProbeOutcome.Failure>().Which.Diagnostic.Should().Contain("sprk_newthings");
    }

    [Theory]
    [InlineData(HttpStatusCode.BadRequest)]
    [InlineData(HttpStatusCode.NotFound)]
    public async Task Probe_A400Or404OnASanityTable_IsStillFailure(HttpStatusCode status)
    {
        var http = new FakeHttp(r => IsDiscovery(r)
            ? Json(HttpStatusCode.OK, Discovery())
            : r.RequestUri!.AbsolutePath.EndsWith("/sprk_matters", StringComparison.Ordinal)
                ? Json(status, "{\"error\":{}}")
                : Json(HttpStatusCode.OK, "{\"value\":[]}"));

        (await Reader(http).ProbeBusinessRecordsAsync(EnvUrl, TenantId, CancellationToken.None))
            .Should().BeOfType<BusinessRecordProbeOutcome.Failure>("the must-include tables must be readable")
            .Which.Diagnostic.Should().Contain("sprk_matters");
    }

    [Fact]
    public async Task Probe_NoToken_IsFailure()
    {
        var reader = new DataverseWebApiExternalAccessSwitchReader(new HttpClient(new FakeHttp(_ => throw new InvalidOperationException())),
            Options(), _ => new ThrowingCredential());

        (await reader.ProbeBusinessRecordsAsync(EnvUrl, TenantId, CancellationToken.None)).Should().BeOfType<BusinessRecordProbeOutcome.Failure>();
    }

    // ---- field security -------------------------------------------------------------------------------------------

    private static HttpResponseMessage MetadataResponse(HttpRequestMessage request, Func<string, string, string> isSecured)
    {
        var uri = Uri.UnescapeDataString(request.RequestUri!.PathAndQuery);
        if (uri.Contains("/Attributes(LogicalName=", StringComparison.Ordinal))
        {
            var table = uri.Split("EntityDefinitions(LogicalName='")[1].Split('\'')[0];
            var column = uri.Split("Attributes(LogicalName='")[1].Split('\'')[0];
            return Json(HttpStatusCode.OK, $"{{\"IsSecured\":{isSecured(table, column)}}}");
        }
        var wanted = uri.Split("LogicalName eq '")[1].Split('\'')[0];
        var carriers = ExternalAccessSwitches.ScriptAccessMarkerPairs.Where(p => p.Column == wanted).Select(p => p.Table).ToList();
        var tables = carriers.Select(t => $"{{\"LogicalName\":\"{t}\",\"Attributes\":[{{\"LogicalName\":\"{wanted}\"}}]}}")
            .Append("{\"LogicalName\":\"account\",\"Attributes\":[]}");
        return Json(HttpStatusCode.OK, $"{{\"value\":[{string.Join(",", tables)}]}}");
    }

    [Fact]
    public async Task FieldSecurity_DiscoversEveryCarryingTable_AndReadsEachIsSecured_WithStrongConsistency()
    {
        var http = new FakeHttp(r => MetadataResponse(r, (t, c) => t == "sprk_todo" ? "false" : "true"));

        var outcome = await Reader(http).ReadAccessMarkerFieldSecurityAsync(EnvUrl, TenantId, CancellationToken.None);

        var read = outcome.Should().BeOfType<AccessMarkerFieldSecurityReadOutcome.Read>().Subject;
        read.Columns.Should().HaveCount(10);
        read.Columns.Single(c => c.Table == "sprk_todo").IsSecured.Should().BeFalse();
        read.Columns.Should().NotContain(c => c.Table == "account");
        http.Requests.Should().HaveCount(3 + 10, "one discovery query per column, then one IsSecured read per pair");
        http.Requests.Should().OnlyContain(r => r.Method == HttpMethod.Get, "the check is read-only");
        http.Requests.Should().OnlyContain(r => r.Consistency == "Strong");
        AccessMarkerFieldSecurityRules.Evaluate(read.Columns).Should().BeOfType<AccessMarkerFieldSecurityVerdict.Unsecured>();
    }

    [Fact]
    public async Task FieldSecurity_ANonBooleanIsSecured_IsFailure_NeverSecured()
    {
        var http = new FakeHttp(r => MetadataResponse(r, (_, _) => "null"));

        (await Reader(http).ReadAccessMarkerFieldSecurityAsync(EnvUrl, TenantId, CancellationToken.None))
            .Should().BeOfType<AccessMarkerFieldSecurityReadOutcome.Failure>();
    }

    [Theory]
    [InlineData("\"sprk_bad')/x?y\"")]
    [InlineData("\"\"")]
    [InlineData("null")]
    public async Task FieldSecurity_ACarryingTableWithAnUnsafeLogicalName_IsFailure_AndIsNeverPutInAUrl(string logicalName)
    {
        var http = new FakeHttp(r =>
        {
            var uri = Uri.UnescapeDataString(r.RequestUri!.PathAndQuery);
            if (uri.Contains("/Attributes(LogicalName=", StringComparison.Ordinal) || !uri.Contains("'sprk_accesspermission'", StringComparison.Ordinal))
            {
                return MetadataResponse(r, (_, _) => "true");
            }
            return Json(HttpStatusCode.OK, "{\"value\":[{\"LogicalName\":\"sprk_matter\",\"Attributes\":[{\"LogicalName\":\"sprk_accesspermission\"}]}," +
                $"{{\"LogicalName\":{logicalName},\"Attributes\":[{{\"LogicalName\":\"sprk_accesspermission\"}}]}}]}}");
        });

        (await Reader(http).ReadAccessMarkerFieldSecurityAsync(EnvUrl, TenantId, CancellationToken.None))
            .Should().BeOfType<AccessMarkerFieldSecurityReadOutcome.Failure>().Which.Diagnostic.Should().Contain("logical name");
        http.Requests.Should().NotContain(r => r.Uri.Contains("/Attributes(LogicalName="), "no IsSecured read is made after the unsafe name");
    }

    [Fact]
    public async Task FieldSecurity_AFailedDiscovery_IsFailure()
    {
        var http = new FakeHttp(_ => Json(HttpStatusCode.Forbidden, "{\"error\":{\"message\":\"no\"}}"));

        (await Reader(http).ReadAccessMarkerFieldSecurityAsync(EnvUrl, TenantId, CancellationToken.None))
            .Should().BeOfType<AccessMarkerFieldSecurityReadOutcome.Failure>().Which.Diagnostic.Should().Contain("403");
    }

    // ---- helpers --------------------------------------------------------------------------------------------------

    private static HttpResponseMessage Json(HttpStatusCode status, string body)
        => new(status) { Content = new StringContent(body, Encoding.UTF8, "application/json") };

    private static IOptions<H11UserProvisioningOptions> Options() => Microsoft.Extensions.Options.Options.Create(new H11UserProvisioningOptions());

    private static DataverseWebApiExternalAccessSwitchReader Reader(FakeHttp http)
        => new(new HttpClient(http), Options(), _ => new FakeCredential());

    private sealed class FakeCredential : TokenCredential
    {
        public override AccessToken GetToken(TokenRequestContext requestContext, CancellationToken cancellationToken)
            => new("fake-token", DateTimeOffset.UtcNow.AddHours(1));

        public override ValueTask<AccessToken> GetTokenAsync(TokenRequestContext requestContext, CancellationToken cancellationToken)
            => new(GetToken(requestContext, cancellationToken));
    }

    private sealed class ThrowingCredential : TokenCredential
    {
        public override AccessToken GetToken(TokenRequestContext requestContext, CancellationToken cancellationToken)
            => throw new InvalidOperationException("no identity");

        public override ValueTask<AccessToken> GetTokenAsync(TokenRequestContext requestContext, CancellationToken cancellationToken)
            => throw new InvalidOperationException("no identity");
    }

    /// <summary>Hand-rolled fake handler (NOT Mock&lt;HttpMessageHandler&gt;) recording each request.</summary>
    private sealed class FakeHttp(Func<HttpRequestMessage, HttpResponseMessage> respond) : HttpMessageHandler
    {
        public List<(HttpMethod Method, string Uri, string? Consistency)> Requests { get; } = [];

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            request.Headers.Authorization!.Parameter.Should().Be("fake-token");
            Requests.Add((request.Method, Uri.UnescapeDataString(request.RequestUri!.PathAndQuery),
                request.Headers.TryGetValues("Consistency", out var v) ? v.Single() : null));
            return Task.FromResult(respond(request));
        }
    }
}
