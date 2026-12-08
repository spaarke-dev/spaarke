using System.Net;
using System.Text.Json;
using FluentAssertions;
using Microsoft.Xrm.Sdk;
using Moq;
using Spaarke.Dataverse;
using Sprk.Bff.Api.Api.Filters;
using Sprk.Bff.Api.Services.Communication.Engine;
using Xunit;
using static Sprk.Bff.Api.Tests.Api.Communication.CommunicationRecordAuthorizationHost;
using DataverseEntity = Microsoft.Xrm.Sdk.Entity;

namespace Sprk.Bff.Api.Tests.Api.Communication;

/// <summary>
/// spaarkeai-word-add-in-r1 task 158 part 3b (owner ruling 2; uac-r2 conditions a and b): <c>PATCH /api/communications/{id}/filing</c>
/// takes ONE alternative to a filing body — <c>sprk_associationstatus</c> alone, a defined option value or null — on the same
/// route value (<see cref="CommunicationRecordRoute.Refile"/>). The shape is decided first, with no Dataverse call: the status
/// beside anything else stays 400 <c>child_record.not_filing</c>, and any other value is 400. Then Write on the communication, as
/// the caller, on the SAME filter path as a filing body (task 158 part 3c, uac-r2's corrected condition a, NFR-01): an unknown, an
/// unreadable and a Read-only caller all get the filing body's one 403, status and body alike, so the status-only body cannot be
/// used to learn whether an id exists. Exercised through the REAL
/// endpoint mappers (<see cref="CommunicationRecordAuthorizationHost"/>); what a permitted status change writes is
/// <c>CommunicationStatusOnlyFilingPatchTests</c>.
/// </summary>
[Trait("Category", "Security")]
public class CommunicationStatusOnlyFilingAuthorizationContractTests : IClassFixture<CommunicationRecordAuthorizationHost>
{
    private const string CommunicationSet = "sprk_communications";

    private readonly CommunicationRecordAuthorizationHost _host;

    public CommunicationStatusOnlyFilingAuthorizationContractTests(CommunicationRecordAuthorizationHost host)
    {
        _host = host;
        _host.Reset();
    }

    private static JsonElement Json(string raw) => JsonDocument.Parse(raw).RootElement.Clone();

    private static JsonElement StatusOnly(int? status) =>
        Json(status is { } value ? $"{{\"sprk_associationstatus\":{value}}}" : "{\"sprk_associationstatus\":null}");

    // ═════════════════════════════════════════════════════════════════════════════════════════════════════════════
    // Rights: Write on the communication, as the caller
    // ═════════════════════════════════════════════════════════════════════════════════════════════════════════════

    [Theory]
    [InlineData(AssociationStatusCodes.Resolved)]
    [InlineData(AssociationStatusCodes.Suggested)]
    [InlineData(null)]
    public async Task StatusOnly_ByAReadOnlyCaller_Is403_InTheFamilysShape_AndNothingIsPatched(int? status)
    {
        var id = Guid.NewGuid();
        VisibleCommunication(id);
        _host.Probe.Grant(CommunicationSet, id, AccessRights.Read | AccessRights.AppendTo);

        var denied = await _host.SendAsync(Request(HttpMethod.Patch, $"/api/communications/{id}/filing", StatusOnly(status)));

        denied.StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await denied.Content.ReadAsStringAsync()).Should().Contain(CommunicationRecordAuthorizationFilter.RefileDenyCode);
        AssertNothingDownstream();
    }

    private static readonly Dictionary<string, object?> FilingBody = new()
    {
        ["sprk_RegardingMatter@odata.bind"] = null,
        ["sprk_regardingrecordid"] = null,
    };

    /// <summary>
    /// Task 158 part 3c (uac-r2's corrected condition a, NFR-01): an unknown id, an unreadable id and a Read-only caller each get,
    /// for a status-only body, exactly the filing body's denial — the same status and the same body, never a 404 — and nothing is
    /// patched.
    /// </summary>
    [Fact]
    public async Task StatusOnly_UnknownUnreadableAndReadOnly_GetTheFilingBodysOne403_SameStatusAndBody_Never404()
    {
        // The reference: a filing body from a Read-only caller.
        var readOnly = Guid.NewGuid();
        VisibleCommunication(readOnly);
        _host.Probe.Grant(CommunicationSet, readOnly, AccessRights.Read | AccessRights.AppendTo);
        var filingDenied = await _host.SendAsync(Request(HttpMethod.Patch, $"/api/communications/{readOnly}/filing", FilingBody));
        filingDenied.StatusCode.Should().Be(HttpStatusCode.Forbidden);
        var expected = await NormalizedBodyAsync(filingDenied);
        expected.Should().Contain(CommunicationRecordAuthorizationFilter.RefileDenyCode);

        // An unknown id: never seen, no rights.
        var unknown = Guid.NewGuid();

        // An unreadable id: it exists, but the caller cannot see it.
        var unreadable = Guid.NewGuid();
        _host.Probe.Grant(CommunicationSet, unreadable, AccessRights.None);

        foreach (var (id, label) in new[] { (readOnly, "Read-only"), (unknown, "unknown"), (unreadable, "unreadable") })
        {
            var response = await _host.SendAsync(
                Request(HttpMethod.Patch, $"/api/communications/{id}/filing", StatusOnly(AssociationStatusCodes.Resolved)));

            response.StatusCode.Should().Be(HttpStatusCode.Forbidden, $"a {label} id answers as a filing body does");
            (await NormalizedBodyAsync(response)).Should().Be(expected, $"a {label} id gets the filing body's denial, word for word");
            (await response.Content.ReadAsStringAsync()).Should().NotContain("COMMUNICATION_NOT_FOUND");
        }

        AssertNothingDownstream();
    }

    // ═════════════════════════════════════════════════════════════════════════════════════════════════════════════
    // Shape, before any rights question: exactly one alternative
    // ═════════════════════════════════════════════════════════════════════════════════════════════════════════════

    public static TheoryData<string> StatusBesideAnotherKey => new()
    {
        "{\"sprk_associationstatus\":100000000,\"sprk_regardingrecordid\":null}",
        "{\"sprk_associationstatus\":100000000,\"sprk_RegardingMatter@odata.bind\":null}",
        "{\"sprk_associationstatus\":100000000,\"@odata.etag\":\"W/\\\"1\\\"\"}",
        "{\"sprk_associationstatus\":100000000,\"sprk_overridereason\":\"x\"}",
        "{\"sprk_associationstatus\":100000000,\"sprk_associationstatus\":100000003}",
        "{\"Sprk_AssociationStatus\":100000000}",
    };

    [Theory]
    [MemberData(nameof(StatusBesideAnotherKey))]
    public async Task TheStatusBesideAnyOtherKey_Is400NotFiling_BeforeAnyDataverseCall(string body)
    {
        var id = Guid.NewGuid();
        VisibleCommunication(id);
        _host.Probe.Grant(CommunicationSet, id, AccessRights.Read | AccessRights.Write);

        var response = await _host.SendAsync(Request(HttpMethod.Patch, $"/api/communications/{id}/filing", Json(body)));

        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await response.Content.ReadAsStringAsync()).Should().Contain("child_record.not_filing");
        _host.Probe.Calls.Should().BeEmpty("the shape is answered before any Dataverse question");
        AssertNothingDownstream();
    }

    public static TheoryData<string> NotAnOptionValue => new()
    {
        "100000099",
        "-1",
        "\"100000000\"",
        "true",
        "1.5",
        "{}",
        "[]",
    };

    [Theory]
    [MemberData(nameof(NotAnOptionValue))]
    public async Task AValueThatIsNoDefinedOption_Is400_BeforeAnyDataverseCall(string value)
    {
        var id = Guid.NewGuid();
        VisibleCommunication(id);
        _host.Probe.Grant(CommunicationSet, id, AccessRights.Read | AccessRights.Write);

        var response = await _host.SendAsync(
            Request(HttpMethod.Patch, $"/api/communications/{id}/filing", Json($"{{\"sprk_associationstatus\":{value}}}")));

        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await response.Content.ReadAsStringAsync()).Should().Contain("child_record.invalid_payload");
        _host.Probe.Calls.Should().BeEmpty("the value is answered before any Dataverse question");
        AssertNothingDownstream();
    }

    // ═════════════════════════════════════════════════════════════════════════════════════════════════════════════
    // Helpers (as CommunicationRecordAuthorizationContractTests')
    // ═════════════════════════════════════════════════════════════════════════════════════════════════════════════

    private void AssertNothingDownstream()
    {
        _host.EmailSender.Sent.Should().BeEmpty("SendAsync must not run");
        _host.Entities.Verify(e => e.CreateAsync(It.IsAny<DataverseEntity>(), It.IsAny<CancellationToken>()), Times.Never);
        _host.Entities.Verify(e => e.UpdateAsync(It.IsAny<string>(), It.IsAny<Guid>(), It.IsAny<Dictionary<string, object>>(), It.IsAny<CancellationToken>()), Times.Never);
        _host.Rung.Evaluations.Should().Be(0, "the Association Engine must not run");
        _host.FieldMapping.Invocations.Should().BeEmpty("no record is written as the caller on a deny");
    }

    private void VisibleCommunication(Guid id)
    {
        var columns = new Dictionary<string, object?>
        {
            ["sprk_communicationid"] = id.ToString(),
            ["sprk_isinternalonly"] = false,
            ["sprk_privilegeclassification"] = 100000000,
        };
        foreach (var (_, field) in RegardingFieldMap.All)
            columns[$"_{field}_value"] = null;
        _host.Query.Visible(CommunicationSet, id, JsonSerializer.Serialize(columns));
    }
}
