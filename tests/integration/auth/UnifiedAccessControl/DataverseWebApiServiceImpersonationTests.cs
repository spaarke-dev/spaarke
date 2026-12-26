using System.Net;
using System.Net.Http;
using System.Text;
using Azure.Core;
using FluentAssertions;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using Spaarke.Dataverse;
using Xunit;

namespace Sprk.Bff.Api.Tests.AccessControl;

/// <summary>
/// What <see cref="DataverseWebApiService"/> actually SENDS on its app-only and impersonated paths
/// (unified-access-control-r2 task 104, #990).
/// </summary>
/// <remarks>
/// <para><see cref="DataverseImpersonationHelperTests"/> pins the helper's header contract. These tests pin that
/// the production request builder uses it correctly:
/// <list type="bullet">
///   <item>an app-only request carries exactly the headers it always did, and none that names a user;</item>
///   <item>an impersonated one carries exactly one impersonation header;</item>
///   <item>an empty caller id is refused by the request builder itself, before the write is sent. That builder
///     is the one place every impersonated request passes through, so it is tested directly rather than behind a
///     method-level guard that would mask it.</item>
/// </list></para>
/// <para>A recording handler captures each request. It is a hand-written test double, not
/// <c>Mock&lt;HttpMessageHandler&gt;</c>, and it asserts on what was sent rather than on how; the headers are the
/// contract under test. A static credential stands in for the network token, supplied through the service's
/// protected test constructor (which dependency injection cannot reach).</para>
/// </remarks>
public class DataverseWebApiServiceImpersonationTests
{
    private static readonly Guid CallerSystemUserId = Guid.Parse("44444444-4444-4444-4444-444444444444");

    private static readonly string[] AppOnlyHeaders = { "Authorization", "Accept", "OData-MaxVersion", "OData-Version" };

    /// <summary>
    /// The regression guard for every existing app-only read: exactly the headers it sent before task 104
    /// (token + OData defaults), nothing that names a user.
    /// </summary>
    [Fact]
    public async Task GetEntitySetNameAsync_AppOnly_SendsExactlyTheTokenAndODataHeaders()
    {
        var handler = new RecordingHandler(EntitySetNameResponse);
        var sut = new OfflineService(handler);

        await sut.GetEntitySetNameAsync("sprk_matter");

        var sent = handler.Requests.Should().ContainSingle().Subject;
        sent.Method.Should().Be(HttpMethod.Get);
        sent.Headers.Keys.Should().BeEquivalentTo(AppOnlyHeaders);
        sent.Values("Authorization").Should().ContainSingle().Which.Should().Be("Bearer test-token");
    }

    /// <summary>The same guard for an app-only write: a null caller id leaves the PATCH app-only and unchanged.</summary>
    [Fact]
    public async Task UpdateRecordFieldsAsync_AppOnly_PatchSendsExactlyTheTokenAndODataHeaders()
    {
        var handler = new RecordingHandler(PatchOrEntitySetName);
        var sut = new OfflineService(handler);

        await sut.UpdateRecordFieldsAsync(
            "sprk_matter", Guid.NewGuid(), new Dictionary<string, object?> { ["sprk_name"] = "renamed" },
            CancellationToken.None, impersonateSystemUserId: null);

        var patch = handler.Requests.Should().ContainSingle(r => r.Method == HttpMethod.Patch).Subject;
        patch.Headers.Keys.Should().BeEquivalentTo(AppOnlyHeaders);
    }

    [Fact]
    public async Task RetrieveMultipleImpersonatedAsync_WithCallerId_SendsExactlyOneMscrmCallerIdHeader()
    {
        var handler = new RecordingHandler(_ => Json("{\"value\":[]}"));
        var sut = new OfflineService(handler);

        await sut.RetrieveMultipleImpersonatedAsync("sprk_matters", "$select=sprk_matterid", CallerSystemUserId);

        var sent = handler.Requests.Should().ContainSingle().Subject;
        sent.Values("MSCRMCallerID").Should().ContainSingle().Which.Should().Be(CallerSystemUserId.ToString());
        sent.Headers.Keys.Should().NotContain("CallerObjectId");
    }

    /// <summary>
    /// field-mapping-server-write-path-r1 task 071 fix round 1: a 403 from the impersonated read keeps Dataverse's error code
    /// and message (<see cref="DataverseForbiddenException"/>), so the family reader can tell a missing table privilege from
    /// every other refusal; it is still an <see cref="HttpRequestException"/> with status 403 and the usual message.
    /// </summary>
    [Fact]
    public async Task RetrieveMultipleImpersonatedAsync_Forbidden_ThrowsWithDataversesErrorCodeAndMessage()
    {
        const string body = "{\"error\":{\"code\":\"0x80040220\",\"message\":\"Principal user (Id=44444444-4444-4444-4444-444444444444, "
                            + "type=8, roleCount=3), is missing prvReadsprk_Policy privilege on OTC=10234.\"}}";
        var handler = new RecordingHandler(_ => new HttpResponseMessage(HttpStatusCode.Forbidden)
        {
            Content = new StringContent(body, Encoding.UTF8, "application/json"),
        });
        var sut = new OfflineService(handler);

        var act = () => sut.RetrieveMultipleImpersonatedAsync("sprk_policies", "$select=sprk_policyid", CallerSystemUserId);

        var thrown = (await act.Should().ThrowAsync<DataverseForbiddenException>()).Which;
        thrown.StatusCode.Should().Be(HttpStatusCode.Forbidden);
        thrown.Message.Should().Be("Response status code does not indicate success: 403 (Forbidden).",
            "the Dataverse text names the principal; it is kept out of the message");
        thrown.ErrorCode.Should().Be(DataverseWebApiService.AccessCheckDeniedErrorCode);
        thrown.IsMissingReadPrivilegeOn("sprk_policy").Should().BeTrue();
        thrown.IsMissingReadPrivilegeOn("sprk_policyversion").Should().BeFalse("another table's privilege is not this one");
    }

    /// <summary>
    /// A 403 whose body cannot be read or decoded (a stream fault, or the decoder's own <see cref="InvalidOperationException"/>
    /// for a bad charset) still throws the 403, with no code or message — never the decoder's exception. The same tolerated set
    /// as <c>DataverseWebApiClient.CreateFailureAsync</c>.
    /// </summary>
    [Theory]
    [InlineData("io")]
    [InlineData("invalid-operation")]
    [InlineData("http-request")]
    public async Task RetrieveMultipleImpersonatedAsync_ForbiddenWithAnUnreadableBody_StillThrowsTheForbidden(string fault)
    {
        Exception thrown = fault switch
        {
            "io" => new IOException("The stream was reset."),
            "invalid-operation" => new InvalidOperationException("The character set provided in ContentType is invalid."),
            _ => new HttpRequestException("The response ended prematurely."),
        };
        var handler = new RecordingHandler(_ => new HttpResponseMessage(HttpStatusCode.Forbidden) { Content = new FaultingContent(thrown) });
        var sut = new OfflineService(handler);

        var act = () => sut.RetrieveMultipleImpersonatedAsync("sprk_policies", "$select=sprk_policyid", CallerSystemUserId);

        var forbidden = (await act.Should().ThrowAsync<DataverseForbiddenException>()).Which;
        forbidden.StatusCode.Should().Be(HttpStatusCode.Forbidden);
        forbidden.ErrorCode.Should().BeNull();
        forbidden.ErrorMessage.Should().BeNull();
        forbidden.IsMissingReadPrivilegeOn("sprk_policy").Should().BeFalse("an unreadable refusal is never a missing-privilege answer");
    }

    [Fact]
    public async Task RetrieveMultipleImpersonatedAsync_OtherFailure_ThrowsAPlainHttpRequestException()
    {
        var handler = new RecordingHandler(_ => new HttpResponseMessage(HttpStatusCode.InternalServerError));
        var sut = new OfflineService(handler);

        var act = () => sut.RetrieveMultipleImpersonatedAsync("sprk_policies", "$select=sprk_policyid", CallerSystemUserId);

        var thrown = (await act.Should().ThrowAsync<HttpRequestException>()).Which;
        thrown.Should().NotBeOfType<DataverseForbiddenException>();
        thrown.StatusCode.Should().Be(HttpStatusCode.InternalServerError);
    }

    /// <summary>
    /// The Job B apply path (task 031): the PATCH runs as the confirming user. The EntitySetName lookup before it
    /// is environment metadata and stays app-only.
    /// </summary>
    [Fact]
    public async Task UpdateRecordFieldsAsync_WithCallerId_ImpersonatesOnlyThePatch()
    {
        var handler = new RecordingHandler(PatchOrEntitySetName);
        var sut = new OfflineService(handler);

        await sut.UpdateRecordFieldsAsync(
            "sprk_matter", Guid.NewGuid(), new Dictionary<string, object?> { ["sprk_name"] = "renamed" },
            CancellationToken.None, CallerSystemUserId);

        handler.Requests.Should().HaveCount(2);
        handler.Requests[0].Method.Should().Be(HttpMethod.Get);
        handler.Requests[0].Headers.Keys.Should().NotContain("MSCRMCallerID");
        handler.Requests[1].Method.Should().Be(HttpMethod.Patch);
        handler.Requests[1].Values("MSCRMCallerID")
            .Should().ContainSingle().Which.Should().Be(CallerSystemUserId.ToString());
    }

    /// <summary>
    /// Before task 104 an empty id sent this PATCH app-only: the write succeeded with the application's rights,
    /// not the caller's. The request builder now refuses it (the helper's fail-closed error), so the write is
    /// never sent. Only the app-only metadata lookup, which names no user, may precede the refusal.
    /// </summary>
    [Fact]
    public async Task UpdateRecordFieldsAsync_WithEmptyCallerId_RequestBuilderRefusesAndNoWriteIsSent()
    {
        var handler = new RecordingHandler(PatchOrEntitySetName);
        var sut = new OfflineService(handler);

        var act = () => sut.UpdateRecordFieldsAsync(
            "sprk_matter", Guid.NewGuid(), new Dictionary<string, object?> { ["sprk_name"] = "renamed" },
            CancellationToken.None, Guid.Empty);

        (await act.Should().ThrowAsync<ArgumentException>().WithMessage("*fail closed*"))
            .Which.ParamName.Should().Be("systemUserId");
        handler.Requests.Should().NotContain(r => r.Method == HttpMethod.Patch);
        handler.Requests.Should().OnlyContain(r => !r.Headers.ContainsKey("MSCRMCallerID"));
    }

    // ── ebilling-r1 #2081 round 3: the update-only write (UpdateExistingRecordFieldsAsync, impersonation overload) ─
    //
    // The invoice-family guard stops a generic write from CREATING a row (a PATCH without If-Match is an upsert) and
    // keeps the write running as the caller. Every other test of that path mocks the service interface, so these pin
    // what actually goes on the wire: dropping the If-Match line or the impersonation argument must fail here.

    private static readonly Dictionary<string, object?> RenamedField = new() { ["sprk_name"] = "renamed" };

    private static SentRequest PatchOf(RecordingHandler handler) =>
        handler.Requests.Should().ContainSingle(r => r.Method == HttpMethod.Patch).Subject;

    /// <summary>1. PATCH, aimed at the entity set and the row id (not a POST, not a collection URL).</summary>
    [Fact]
    public async Task UpdateExistingRecordFieldsAsync_SendsAPatchToTheEntitySetAndId()
    {
        var handler = new RecordingHandler(PatchOrEntitySetName);
        var sut = new OfflineService(handler);
        var recordId = Guid.NewGuid();

        await sut.UpdateExistingRecordFieldsAsync("sprk_matter", recordId, RenamedField, CallerSystemUserId);

        handler.Requests.Should().NotContain(r => r.Method == HttpMethod.Post);
        var patch = PatchOf(handler);
        patch.Target!.ToString().Should().EndWith($"sprk_matters({recordId})");
    }

    /// <summary>2. The update-only header: without it the Web API creates the row when it is missing.</summary>
    [Fact]
    public async Task UpdateExistingRecordFieldsAsync_SendsIfMatchStar()
    {
        var handler = new RecordingHandler(PatchOrEntitySetName);
        var sut = new OfflineService(handler);

        await sut.UpdateExistingRecordFieldsAsync("sprk_matter", Guid.NewGuid(), RenamedField, CallerSystemUserId);

        PatchOf(handler).Values("If-Match").Should().ContainSingle().Which.Should().Be("*");
    }

    /// <summary>3a. The write runs as the caller: exactly one MSCRMCallerID, equal to the id.</summary>
    [Fact]
    public async Task UpdateExistingRecordFieldsAsync_WithCallerId_ImpersonatesTheWrite()
    {
        var handler = new RecordingHandler(PatchOrEntitySetName);
        var sut = new OfflineService(handler);

        await sut.UpdateExistingRecordFieldsAsync("sprk_matter", Guid.NewGuid(), RenamedField, CallerSystemUserId);

        var patch = PatchOf(handler);
        patch.Values("MSCRMCallerID").Should().ContainSingle().Which.Should().Be(CallerSystemUserId.ToString());
        patch.Headers.Keys.Should().NotContain("CallerObjectId");
        handler.Requests.Where(r => r.Method != HttpMethod.Patch)
            .Should().OnlyContain(r => !r.Headers.ContainsKey("MSCRMCallerID"), "the metadata lookup stays app-only");
    }

    /// <summary>3b. The app-only call (null caller): no header names a user, and the write is still update-only.</summary>
    [Fact]
    public async Task UpdateExistingRecordFieldsAsync_WithNullCaller_IsAppOnlyButStillIfMatchStar()
    {
        var handler = new RecordingHandler(PatchOrEntitySetName);
        var sut = new OfflineService(handler);

        await sut.UpdateExistingRecordFieldsAsync("sprk_matter", Guid.NewGuid(), RenamedField, impersonateSystemUserId: null);

        var patch = PatchOf(handler);
        patch.Headers.Keys.Should().NotContain("MSCRMCallerID").And.NotContain("CallerObjectId");
        patch.Values("If-Match").Should().ContainSingle().Which.Should().Be("*");
    }

    /// <summary>The no-caller convenience overload is the same app-only update-only write.</summary>
    [Fact]
    public async Task UpdateExistingRecordFieldsAsync_WithoutACallerOverload_IsAppOnlyAndIfMatchStar()
    {
        var handler = new RecordingHandler(PatchOrEntitySetName);
        var sut = new OfflineService(handler);

        await sut.UpdateExistingRecordFieldsAsync("sprk_matter", Guid.NewGuid(), RenamedField);

        var patch = PatchOf(handler);
        patch.Headers.Keys.Should().NotContain("MSCRMCallerID");
        patch.Values("If-Match").Should().ContainSingle().Which.Should().Be("*");
    }

    /// <summary>
    /// 4. An empty caller id is refused before the write is sent. Only the app-only metadata lookup runs first: the
    /// builder is reached after it, so the assertion is "no PATCH, and no request names a user".
    /// </summary>
    [Fact]
    public async Task UpdateExistingRecordFieldsAsync_WithEmptyCallerId_ThrowsAndSendsNoWrite()
    {
        var handler = new RecordingHandler(PatchOrEntitySetName);
        var sut = new OfflineService(handler);

        var act = () => sut.UpdateExistingRecordFieldsAsync("sprk_matter", Guid.NewGuid(), RenamedField, Guid.Empty);

        (await act.Should().ThrowAsync<ArgumentException>().WithMessage("*fail closed*"))
            .Which.ParamName.Should().Be("systemUserId");
        handler.Requests.Should().NotContain(r => r.Method == HttpMethod.Patch);
        handler.Requests.Should().OnlyContain(r => !r.Headers.ContainsKey("MSCRMCallerID"));
    }

    /// <summary>5. A missing row (404 under If-Match: *) is KeyNotFound, not a generic HTTP failure.</summary>
    [Fact]
    public async Task UpdateExistingRecordFieldsAsync_On404_ThrowsKeyNotFound()
    {
        var handler = new RecordingHandler(r => r.Method == HttpMethod.Patch
            ? new HttpResponseMessage(HttpStatusCode.NotFound) : EntitySetNameResponse(r));
        var sut = new OfflineService(handler);

        var act = () => sut.UpdateExistingRecordFieldsAsync("sprk_matter", Guid.NewGuid(), RenamedField, CallerSystemUserId);

        await act.Should().ThrowAsync<KeyNotFoundException>();
    }

    /// <summary>6. A precondition failure (412) is treated the same: never a silent success or a retry that creates.</summary>
    [Fact]
    public async Task UpdateExistingRecordFieldsAsync_On412_ThrowsKeyNotFound()
    {
        var handler = new RecordingHandler(r => r.Method == HttpMethod.Patch
            ? new HttpResponseMessage(HttpStatusCode.PreconditionFailed) : EntitySetNameResponse(r));
        var sut = new OfflineService(handler);

        var act = () => sut.UpdateExistingRecordFieldsAsync("sprk_matter", Guid.NewGuid(), RenamedField, CallerSystemUserId);

        await act.Should().ThrowAsync<KeyNotFoundException>();
    }

    /// <summary>7. A 204 succeeds.</summary>
    [Fact]
    public async Task UpdateExistingRecordFieldsAsync_On204_Succeeds()
    {
        var handler = new RecordingHandler(PatchOrEntitySetName);
        var sut = new OfflineService(handler);

        var act = () => sut.UpdateExistingRecordFieldsAsync("sprk_matter", Guid.NewGuid(), RenamedField, CallerSystemUserId);

        await act.Should().NotThrowAsync();
    }

    /// <summary>Anything but 404/412 is still a failure the caller sees (a 400 or 403 is not "not found").</summary>
    [Theory]
    [InlineData(HttpStatusCode.BadRequest)]
    [InlineData(HttpStatusCode.Forbidden)]
    [InlineData(HttpStatusCode.InternalServerError)]
    public async Task UpdateExistingRecordFieldsAsync_OnOtherFailures_ThrowsHttpRequestException(HttpStatusCode status)
    {
        var handler = new RecordingHandler(r => r.Method == HttpMethod.Patch
            ? new HttpResponseMessage(status) : EntitySetNameResponse(r));
        var sut = new OfflineService(handler);

        var act = () => sut.UpdateExistingRecordFieldsAsync("sprk_matter", Guid.NewGuid(), RenamedField, CallerSystemUserId);

        await act.Should().ThrowAsync<HttpRequestException>();
    }

    /// <summary>The failure carries Dataverse's error code, and nothing of its message.</summary>
    [Fact]
    public async Task UpdateExistingRecordFieldsAsync_OnARefusal_TheExceptionCarriesTheErrorCodeOnly()
    {
        var handler = new RecordingHandler(r => r.Method == HttpMethod.Patch
            ? new HttpResponseMessage(HttpStatusCode.Forbidden)
            {
                Content = new StringContent("{\"error\":{\"code\":\"0x80040220\",\"message\":\"says renamed\"}}", System.Text.Encoding.UTF8, "application/json"),
            }
            : EntitySetNameResponse(r));
        var sut = new OfflineService(handler);

        var act = () => sut.UpdateExistingRecordFieldsAsync("sprk_matter", Guid.NewGuid(), RenamedField, CallerSystemUserId);

        var thrown = (await act.Should().ThrowAsync<HttpRequestException>()).Which;
        thrown.StatusCode.Should().Be(HttpStatusCode.Forbidden);
        DataverseWebApiClient.ErrorCodeOf(thrown).Should().Be("0x80040220");
        thrown.ToString().Should().NotContain("renamed");
    }

    // ── unified-access-control-r2 task 159 (#1098): the trimmed GET /api/v1/events ──────────────────────────────

    /// <summary>The caller-scoped event query runs AS the caller: exactly one MSCRMCallerID, and it still counts.</summary>
    [Fact]
    public async Task QueryEventsAsCallerAsync_SendsExactlyOneMscrmCallerIdHeader_AndCountsTheTrimmedSet()
    {
        var handler = new RecordingHandler(_ => Json("{\"value\":[],\"@odata.count\":0}"));
        var sut = new OfflineService(handler);

        await sut.QueryEventsAsCallerAsync(CallerSystemUserId, mine: new EventOwnershipScope(CallerSystemUserId, null, null));

        var sent = handler.Requests.Should().ContainSingle().Subject;
        sent.Values("MSCRMCallerID").Should().ContainSingle().Which.Should().Be(CallerSystemUserId.ToString());
        sent.Headers.Keys.Should().NotContain("CallerObjectId");
        Uri.UnescapeDataString(sent.Target!.ToString()).Should().Contain("$count=true");
    }

    /// <summary>The background (TodoGenerationService) event query stays app-only: no header names a user.</summary>
    [Fact]
    public async Task QueryEventsAsync_AppOnly_SendsNoImpersonationHeader()
    {
        var handler = new RecordingHandler(_ => Json("{\"value\":[],\"@odata.count\":0}"));
        var sut = new OfflineService(handler);

        await sut.QueryEventsAsync(top: 100);

        var sent = handler.Requests.Should().ContainSingle().Subject;
        sent.Headers.Keys.Should().NotContain("MSCRMCallerID").And.NotContain("CallerObjectId");
    }

    /// <summary>An empty caller is refused before the URL is built or anything is sent — never an app-only list.</summary>
    [Fact]
    public async Task QueryEventsAsCallerAsync_WithEmptyCallerId_ThrowsAndSendsNothing()
    {
        var handler = new RecordingHandler(_ => Json("{\"value\":[],\"@odata.count\":0}"));
        var sut = new OfflineService(handler);

        var act = () => sut.QueryEventsAsCallerAsync(Guid.Empty);

        (await act.Should().ThrowAsync<ArgumentException>().WithMessage("*fail closed*"))
            .Which.ParamName.Should().Be("callerSystemUserId");
        handler.Requests.Should().BeEmpty();
    }

    // ── unified-access-control-r2 (live on dev 2026-10-06): the record owner's own share ───────────────────────────
    //
    // Dataverse refuses an app-only RevokeAccess of the share held by the record's CURRENT owning user (400 0x80040223
    // "Only owner can revoke access to the owner") and accepts it sent as that user. The owner-aware revoke stamps
    // MSCRMCallerID for exactly that case; every other revoke is the app-only request it always was.

    private static readonly Guid OtherUserId = Guid.Parse("55555555-5555-5555-5555-555555555555");

    /// <summary>The owner's own share is revoked AS the owner: one MSCRMCallerID, naming the revokee, and no CallerObjectId.</summary>
    [Fact]
    public async Task RevokeAccessAsync_OfTheOwningUsersOwnShare_RunsAsThatUser()
    {
        var handler = new RecordingHandler(_ => new HttpResponseMessage(HttpStatusCode.NoContent));
        var sut = new OfflineService(handler);
        var owner = DataversePrincipalRef.User(CallerSystemUserId);

        await sut.RevokeAccessAsync("sprk_matters", Guid.NewGuid(), owner, recordOwner: owner);

        var sent = handler.Requests.Should().ContainSingle().Subject;
        sent.Method.Should().Be(HttpMethod.Post);
        sent.Target!.ToString().Should().EndWith("RevokeAccess");
        sent.Values("MSCRMCallerID").Should().ContainSingle().Which.Should().Be(CallerSystemUserId.ToString());
        sent.Headers.Keys.Should().NotContain("CallerObjectId");
    }

    /// <summary>
    /// Every other principal / owner pairing stays app-only — exactly the headers an app-only request carries. A user who
    /// does not own the record, a team that owns it (Dataverse's rule is about the owning USER), a user principal whose id
    /// equals the owning TEAM's, and a team principal whose id equals the owning user's: none is ever impersonated.
    /// </summary>
    [Theory]
    [InlineData("other-user-on-user-owned")]
    [InlineData("team-on-own-team")]
    [InlineData("user-id-of-owning-team")]
    [InlineData("team-id-of-owning-user")]
    public async Task RevokeAccessAsync_OfAnyShareButTheOwningUsersOwn_IsAppOnly(string pairing)
    {
        var handler = new RecordingHandler(_ => new HttpResponseMessage(HttpStatusCode.NoContent));
        var sut = new OfflineService(handler);
        var (principal, owner) = pairing switch
        {
            "other-user-on-user-owned" => (DataversePrincipalRef.User(OtherUserId), DataversePrincipalRef.User(CallerSystemUserId)),
            "team-on-own-team" => (DataversePrincipalRef.Team(OtherUserId), DataversePrincipalRef.Team(OtherUserId)),
            "user-id-of-owning-team" => (DataversePrincipalRef.User(OtherUserId), DataversePrincipalRef.Team(OtherUserId)),
            "team-id-of-owning-user" => (DataversePrincipalRef.Team(OtherUserId), DataversePrincipalRef.User(OtherUserId)),
            _ => throw new ArgumentOutOfRangeException(nameof(pairing), pairing, null),
        };

        await sut.RevokeAccessAsync("sprk_matters", Guid.NewGuid(), principal, recordOwner: owner);

        var sent = handler.Requests.Should().ContainSingle().Subject;
        sent.Headers.Keys.Should().BeEquivalentTo(AppOnlyHeaders, "only the owning user's own share is sent as a user");
    }

    /// <summary>The revoke that names no owner is unchanged: app-only even for the owner's share (Dataverse then refuses it).</summary>
    [Fact]
    public async Task RevokeAccessAsync_WithoutAnOwner_IsAppOnly()
    {
        var handler = new RecordingHandler(_ => new HttpResponseMessage(HttpStatusCode.NoContent));
        var sut = new OfflineService(handler);

        await sut.RevokeAccessAsync("sprk_matters", Guid.NewGuid(), DataversePrincipalRef.User(CallerSystemUserId));

        var sent = handler.Requests.Should().ContainSingle().Subject;
        sent.Headers.Keys.Should().BeEquivalentTo(AppOnlyHeaders);
    }

    /// <summary>
    /// The owner-aware revoke is still a share write that fails loud: Dataverse's refusal (here, as if the impersonated
    /// owner were refused) surfaces as an exception, so a caller's read-back / completeness report never counts it.
    /// </summary>
    [Fact]
    public async Task RevokeAccessAsync_AsTheOwner_WhenDataverseRefuses_Throws()
    {
        var handler = new RecordingHandler(_ => new HttpResponseMessage(HttpStatusCode.BadRequest));
        var sut = new OfflineService(handler);
        var owner = DataversePrincipalRef.User(CallerSystemUserId);

        var act = () => sut.RevokeAccessAsync("sprk_matters", Guid.NewGuid(), owner, recordOwner: owner);

        await act.Should().ThrowAsync<HttpRequestException>();
    }

    // ── spaarke-rules-engine-r1 task 407b (uac-r2 option A): the create-only write (CreateRecordFieldsOnlyAsync) ─────────
    //
    // A PATCH by id is an upsert; If-None-Match: * makes it create-only, so a row that already holds the id is refused (412) and
    // never updated. Dropping the header line, or adding an If-Match, must fail here.

    /// <summary>1. One app-only PATCH to the entity set and id, carrying If-None-Match: * and no If-Match and no caller header.</summary>
    [Fact]
    public async Task CreateRecordFieldsOnlyAsync_SendsOnePatch_WithIfNoneMatchStarOnly_AppOnly()
    {
        var handler = new RecordingHandler(PatchOrEntitySetName);
        var sut = new OfflineService(handler);
        var recordId = Guid.NewGuid();

        await sut.CreateRecordFieldsOnlyAsync("sprk_matter", recordId, RenamedField);

        var patch = PatchOf(handler);
        patch.Target!.ToString().Should().EndWith($"sprk_matters({recordId})");
        patch.Values("If-None-Match").Should().ContainSingle().Which.Should().Be("*");
        patch.Headers.Keys.Should().NotContain("If-Match").And.NotContain("MSCRMCallerID").And.NotContain("CallerObjectId");
        handler.Requests.Should().NotContain(r => r.Method == HttpMethod.Post);
    }

    /// <summary>
    /// 2. A held id (412 with the probed code 0x80040237) is the typed id-taken answer, with one PATCH: never a retry, never an update.
    /// </summary>
    [Fact]
    public async Task CreateRecordFieldsOnlyAsync_On412_ThrowsRecordIdTaken_AndSendsNothingElse()
    {
        var handler = new RecordingHandler(r => r.Method == HttpMethod.Patch ? Precondition412(ProbedIdTakenCode) : EntitySetNameResponse(r));
        var sut = new OfflineService(handler);
        var recordId = Guid.NewGuid();

        var act = () => sut.CreateRecordFieldsOnlyAsync("sprk_matter", recordId, RenamedField);

        (await act.Should().ThrowAsync<RecordIdTakenException>()).Which.RecordId.Should().Be(recordId);
        handler.Requests.Count(r => r.Method == HttpMethod.Patch).Should().Be(1);
        handler.Requests.Single(r => r.Method == HttpMethod.Patch).Headers.Keys.Should().NotContain("If-Match");
    }

    /// <summary>3. Any other failure is a plain HTTP failure (the caller's fault path), not id-taken.</summary>
    [Fact]
    public async Task CreateRecordFieldsOnlyAsync_OnAnotherFailure_ThrowsHttpRequestException()
    {
        var handler = new RecordingHandler(r => r.Method == HttpMethod.Patch
            ? new HttpResponseMessage(HttpStatusCode.BadRequest) : EntitySetNameResponse(r));
        var sut = new OfflineService(handler);

        var act = () => sut.CreateRecordFieldsOnlyAsync("sprk_matter", Guid.NewGuid(), RenamedField);

        await act.Should().ThrowAsync<HttpRequestException>();
    }

    /// <summary>The code the F1-a DEV probe saw on the second create-only PATCH (spaarkedev1, 2026-12-13).</summary>
    private const string ProbedIdTakenCode = "0x80040237";

    /// <summary>
    /// 4. uac-r2 F1-a: the one id-taken check, narrowed to the probed code. Must fire: a 412 with 0x80040237 (any hex case). Must not
    /// fire: a 412 with any other code or no readable code, and any other status with the code.
    /// </summary>
    [Fact]
    public void IsCreateOnlyIdTaken_IsOnlyA412WithTheProbedCode()
    {
        DataverseWebApiService.CreateOnlyIdTakenErrorCode.Should().Be(ProbedIdTakenCode, "the F1-a DEV probe's code (notes: F1-a DEV probe)");

        DataverseWebApiService.IsCreateOnlyIdTaken(HttpStatusCode.PreconditionFailed, "0x80040237").Should().BeTrue();
        DataverseWebApiService.IsCreateOnlyIdTaken(HttpStatusCode.PreconditionFailed, "0X80040237").Should().BeTrue("hex case is ignored");

        DataverseWebApiService.IsCreateOnlyIdTaken(HttpStatusCode.PreconditionFailed, "0x80060892").Should().BeFalse("another 412 is a create fault");
        DataverseWebApiService.IsCreateOnlyIdTaken(HttpStatusCode.PreconditionFailed, "0x80040238").Should().BeFalse();
        DataverseWebApiService.IsCreateOnlyIdTaken(HttpStatusCode.PreconditionFailed, null).Should().BeFalse("no readable code is a create fault");
        DataverseWebApiService.IsCreateOnlyIdTaken(HttpStatusCode.BadRequest, "0x80040237").Should().BeFalse();
        DataverseWebApiService.IsCreateOnlyIdTaken(HttpStatusCode.Conflict, "0x80040237").Should().BeFalse();
    }

    /// <summary>
    /// 5. Must not fire, on the wire: a 412 with another code, or with no body, is a plain HTTP failure (a create fault: fail closed),
    /// never id taken; one PATCH, never a second write.
    /// </summary>
    [Theory]
    [InlineData("0x80060892")]
    [InlineData(null)]
    public async Task CreateRecordFieldsOnlyAsync_On412WithAnotherCode_IsACreateFault_NotIdTaken(string? code)
    {
        var handler = new RecordingHandler(r => r.Method == HttpMethod.Patch ? Precondition412(code) : EntitySetNameResponse(r));
        var sut = new OfflineService(handler);

        var act = () => sut.CreateRecordFieldsOnlyAsync("sprk_matter", Guid.NewGuid(), RenamedField);

        (await act.Should().ThrowAsync<HttpRequestException>()).Which.StatusCode.Should().Be(HttpStatusCode.PreconditionFailed);
        handler.Requests.Count(r => r.Method == HttpMethod.Patch).Should().Be(1);
        handler.Requests.Should().NotContain(r => r.Method == HttpMethod.Post || r.Method == HttpMethod.Put);
    }

    private static HttpResponseMessage Precondition412(string? code) =>
        code is null
            ? new HttpResponseMessage(HttpStatusCode.PreconditionFailed)
            : new HttpResponseMessage(HttpStatusCode.PreconditionFailed)
            {
                Content = new StringContent($"{{\"error\":{{\"code\":\"{code}\",\"message\":\"A record with matching key values already exists.\"}}}}",
                    Encoding.UTF8, "application/json"),
            };

    private static HttpResponseMessage PatchOrEntitySetName(HttpRequestMessage request) =>
        request.Method == HttpMethod.Patch
            ? new HttpResponseMessage(HttpStatusCode.NoContent)
            : EntitySetNameResponse(request);

    private static HttpResponseMessage EntitySetNameResponse(HttpRequestMessage _) =>
        Json("{\"EntitySetName\":\"sprk_matters\"}");

    private static HttpResponseMessage Json(string body) =>
        new(HttpStatusCode.OK) { Content = new StringContent(body, Encoding.UTF8, "application/json") };

    /// <summary>The production service, built through its protected test constructor with a static token.</summary>
    private sealed class OfflineService(RecordingHandler handler) : DataverseWebApiService(
        new HttpClient(handler),
        new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Dataverse:ServiceUrl"] = "https://test.crm.dynamics.com",
        }).Build(),
        NullLogger<DataverseWebApiService>.Instance,
        new Sprk.Bff.Api.Services.Ai.Membership.NullMembershipCacheInvalidator(
            NullLogger<Sprk.Bff.Api.Services.Ai.Membership.NullMembershipCacheInvalidator>.Instance),
        confidentialClients: null,
        credential: new StaticTokenCredential())
    {
        // These tests count the requests of one read; the landing-column metadata probe (data onboarding task 016) is its own
        // question, answered in TolerantLandingReadTests, so here it answers "present" without a request.
        protected override Task<bool> LandingColumnExistsAsync(string table, string column, CancellationToken ct) => Task.FromResult(true);
    }

    /// <summary>A request as it left the client: method, target and every header, copied before disposal.</summary>
    private sealed record SentRequest(HttpMethod Method, Uri? Target, IReadOnlyDictionary<string, string[]> Headers)
    {
        public IReadOnlyCollection<string> Values(string header) =>
            Headers.TryGetValue(header, out var values) ? values : Array.Empty<string>();
    }

    /// <summary>A response body whose read throws <paramref name="fault"/>.</summary>
    private sealed class FaultingContent(Exception fault) : HttpContent
    {
        protected override Task SerializeToStreamAsync(Stream stream, TransportContext? context) => Task.FromException(fault);

        protected override bool TryComputeLength(out long length)
        {
            length = 0;
            return false;
        }
    }

    private sealed class RecordingHandler(Func<HttpRequestMessage, HttpResponseMessage> respond) : HttpMessageHandler
    {
        public List<SentRequest> Requests { get; } = new();

        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Requests.Add(new SentRequest(
                request.Method,
                request.RequestUri,
                request.Headers.ToDictionary(h => h.Key, h => h.Value.ToArray(), StringComparer.OrdinalIgnoreCase)));
            return Task.FromResult(respond(request));
        }
    }

    private sealed class StaticTokenCredential : TokenCredential
    {
        private static readonly AccessToken Token = new("test-token", DateTimeOffset.MaxValue);

        public override AccessToken GetToken(TokenRequestContext requestContext, CancellationToken cancellationToken)
            => Token;

        public override ValueTask<AccessToken> GetTokenAsync(
            TokenRequestContext requestContext, CancellationToken cancellationToken)
            => new(Token);
    }
}
