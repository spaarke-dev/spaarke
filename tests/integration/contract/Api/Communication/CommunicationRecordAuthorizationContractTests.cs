using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using FluentAssertions;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Query;
using Moq;
using Spaarke.Dataverse;
using Sprk.Bff.Api.Api.Filters;
using Sprk.Bff.Api.Infrastructure.Dataverse;
using Sprk.Bff.Api.Services.Ai.Context;
using Sprk.Bff.Api.Services.Ai.Delivery;
using Sprk.Bff.Api.Services.Communication.Engine;
using Xunit;
using static Sprk.Bff.Api.Tests.Api.Communication.CommunicationRecordAuthorizationHost;
using DataverseEntity = Microsoft.Xrm.Sdk.Entity;

namespace Sprk.Bff.Api.Tests.Api.Communication;

/// <summary>
/// unified-access-control-r2 task 161 — every <c>/api/communications</c> route that acts on a caller-named record
/// asks Dataverse, AS THE CALLER, about that exact record before the handler runs
/// (<see cref="CommunicationRecordAuthorizationFilter"/>). Exercised through the REAL endpoint mappers
/// (<see cref="CommunicationRecordAuthorizationHost"/>): a filter tested in isolation, or a test that only asserts a
/// mock was called, would not show the gate is attached to the route.
/// </summary>
/// <remarks>
/// Unknown equals denied (owner round 9): each route-id deny is compared against the body the HANDLER itself returns
/// for a record that is genuinely absent, so "denied" and "does not exist" are proven byte-identical apart from the
/// correlation id — not merely both 404.
/// </remarks>
[Trait("Category", "Security")]
public class CommunicationRecordAuthorizationContractTests : IClassFixture<CommunicationRecordAuthorizationHost>
{
    private const string CommunicationSet = "sprk_communications";
    private const string ThreadSet = "sprk_communicationthreads";
    private const string MatterSet = "sprk_matters";
    private const string AccountSet = "sprk_communicationaccounts";
    private const int ReviewActionProposed = 100000001;

    private readonly CommunicationRecordAuthorizationHost _host;

    public CommunicationRecordAuthorizationContractTests(CommunicationRecordAuthorizationHost host)
    {
        _host = host;
        _host.Reset();
    }

    // =============================================================================================
    // Live-verified names (task-161 note §2) — a wrong set or privilege name denies every caller silently
    // =============================================================================================

    [Fact]
    public void TheEntitySetAndPrivilegeNames_AreTheLiveVerifiedValues()
    {
        CommunicationRecordAuthorizationFilter.CommunicationEntitySet.Should().Be("sprk_communications");
        CommunicationRecordAuthorizationFilter.ThreadEntitySet.Should().Be("sprk_communicationthreads");
        CommunicationRecordAuthorizationFilter.CommunicationAccountEntitySet.Should().Be("sprk_communicationaccounts");
        CommunicationRecordAuthorizationFilter.TemplateEntitySet.Should().Be("templates");
        CommunicationRecordAuthorizationFilter.EmailReviewLogEntity.Should().Be("sprk_emailreviewlog");
        CommunicationRecordAuthorizationFilter.CreateEventPrivilege.Should().Be("prvCreatesprk_Event");
        CommunicationRecordAuthorizationFilter.AssignEventPrivilege.Should().Be("prvAssignsprk_Event");
        CommunicationRecordAuthorizationFilter.CreateDocumentPrivilege.Should().Be("prvCreatesprk_Document");
    }

    // =============================================================================================
    // GET /{id}/status — DELETED (owner round 10 item 1: no caller in the repo, in no published API description)
    // =============================================================================================

    [Fact]
    public async Task Status_TheDeletedRoute_AnswersNobody_AndReadsNothing()
    {
        // Even a caller who can see the communication gets no route: the app-only status read (S-79) is gone, not gated.
        var id = Guid.NewGuid();
        VisibleCommunication(id);
        AppOnlyCommunication(id);

        var response = await _host.SendAsync(Request(HttpMethod.Get, $"/api/communications/{id}/status"));

        response.StatusCode.Should().BeOneOf(HttpStatusCode.NotFound, HttpStatusCode.MethodNotAllowed);
        (await response.Content.ReadAsStringAsync()).Should().NotContain("graphMessageId");
        AssertNoAppOnlyDataverseCall("no handler reads the communication any more");
    }

    // =============================================================================================
    // POST /{id}/archive — visibility, AppendTo on the communication, Create on sprk_document
    // =============================================================================================

    [Fact]
    public async Task Archive_InvisibleOrInternalOnlyCommunication_GetsTheHandlersOwnNotFound_AndNothingIsArchived()
    {
        var hidden = Guid.NewGuid();
        AppOnlyCommunication(hidden);
        var internalOnly = Guid.NewGuid();
        VisibleCommunication(internalOnly, internalOnly: true);
        _host.Identity.Setup(i => i.IsExternalAsync(CallerSystemUserId, It.IsAny<CancellationToken>())).ReturnsAsync(true);
        GrantArchiveRights(hidden);
        GrantArchiveRights(internalOnly);

        var deniedHidden = await _host.SendAsync(Request(HttpMethod.Post, $"/api/communications/{hidden}/archive"));
        var deniedInternal = await _host.SendAsync(Request(HttpMethod.Post, $"/api/communications/{internalOnly}/archive"));

        AssertNoAppOnlyDataverseCall("ArchiveExistingAsync must not run (no SPE upload, no sprk_document create)");
        _host.Downloads.Should().BeEmpty();

        _host.Reset();
        VisibleCommunication(hidden);
        GrantArchiveRights(hidden);
        _host.Entities.Setup(e => e.RetrieveAsync("sprk_communication", hidden, It.IsAny<string[]>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new InvalidOperationException("does not exist"));
        var absent = await _host.SendAsync(Request(HttpMethod.Post, $"/api/communications/{hidden}/archive"));

        deniedHidden.StatusCode.Should().Be(HttpStatusCode.NotFound);
        (await NormalizedBodyAsync(deniedHidden)).Should().Be(await NormalizedBodyAsync(absent));
        deniedInternal.StatusCode.Should().Be(HttpStatusCode.NotFound);
        (await NormalizedBodyAsync(deniedInternal)).Should().Be(
            (await NormalizedBodyAsync(absent)).Replace(hidden.ToString(), internalOnly.ToString()));
    }

    [Theory]
    [InlineData("no AppendTo")]
    [InlineData("no Create privilege")]
    public async Task Archive_VisibleButWithoutTheRightToFileAgainstIt_Is403AndNothingIsWritten(string missing)
    {
        var id = Guid.NewGuid();
        VisibleCommunication(id);
        if (missing != "no AppendTo")
            _host.Probe.Grant(CommunicationSet, id, AccessRights.Read | AccessRights.AppendTo);
        if (missing != "no Create privilege")
            _host.Probe.Hold(CommunicationRecordAuthorizationFilter.CreateDocumentPrivilege);

        var response = await _host.SendAsync(Request(HttpMethod.Post, $"/api/communications/{id}/archive"));

        response.StatusCode.Should().Be(HttpStatusCode.Forbidden);
        await ShouldCarryReasonCode(response, CommunicationRecordAuthorizationFilter.ArchiveDenyReasonCode);
        AssertNoAppOnlyDataverseCall("nothing may be archived");
    }

    [Fact]
    public async Task Archive_AuthorizedCaller_ArchivesAsToday()
    {
        var id = Guid.NewGuid();
        var existingArchive = Guid.NewGuid();
        VisibleCommunication(id);
        GrantArchiveRights(id);
        AppOnlyCommunication(id);
        _host.Entities.Setup(e => e.RetrieveMultipleAsync(
                It.Is<QueryExpression>(q => q.EntityName == "sprk_document"), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new EntityCollection(new List<DataverseEntity> { new("sprk_document", existingArchive) }));

        var response = await _host.SendAsync(Request(HttpMethod.Post, $"/api/communications/{id}/archive"));

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        var json = await response.Content.ReadFromJsonAsync<JsonElement>();
        json.GetProperty("archiveDocumentId").GetGuid().Should().Be(existingArchive);
        json.GetProperty("alreadyArchived").GetBoolean().Should().BeTrue();
    }

    // =============================================================================================
    // POST /{id}/suggest-associations — visibility, then candidates trimmed BEFORE the ladder decides
    // =============================================================================================

    [Fact]
    public async Task SuggestAssociations_InvisibleCommunication_GetsTheHandlersOwnNotFound_AndTheEngineNeverRuns()
    {
        var id = Guid.NewGuid();
        AppOnlyCommunication(id);

        var denied = await _host.SendAsync(Request(HttpMethod.Post, $"/api/communications/{id}/suggest-associations"));
        _host.Rung.Evaluations.Should().Be(0, "the Association Engine must not evaluate a communication the caller cannot see");

        _host.Reset();
        VisibleCommunication(id);
        _host.Entities.Setup(e => e.RetrieveAsync("sprk_communication", id, It.IsAny<string[]>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new InvalidOperationException("does not exist"));
        var absent = await _host.SendAsync(Request(HttpMethod.Post, $"/api/communications/{id}/suggest-associations"));

        denied.StatusCode.Should().Be(HttpStatusCode.NotFound);
        (await NormalizedBodyAsync(denied)).Should().Be(await NormalizedBodyAsync(absent));
    }

    [Fact]
    public async Task SuggestAssociations_ACandidateTheCallerCannotRead_IsAbsentEverywhere_AndTheStatusIsDecidedWithoutIt()
    {
        var id = Guid.NewGuid();
        var readable = Guid.NewGuid();
        var hidden = Guid.NewGuid();
        VisibleCommunication(id);
        AppOnlyCommunication(id);
        ScriptTwoConflictingMatters(readable, hidden);

        // Control: both readable → the engine sees a high-confidence conflict.
        UserCanRead(readable, "Acme v Widgets");
        UserCanRead(hidden, "Secure Matter");
        var both = await (await _host.SendAsync(Request(HttpMethod.Post, $"/api/communications/{id}/suggest-associations")))
            .Content.ReadFromJsonAsync<JsonElement>();
        both.GetProperty("status").GetString().Should().Be("Ambiguous");

        // The caller cannot read one of them.
        _host.UserClient.Reset();
        UserCanRead(readable, "Acme v Widgets");
        UserCannotRead(hidden);
        var response = await _host.SendAsync(Request(HttpMethod.Post, $"/api/communications/{id}/suggest-associations"));

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        var text = await response.Content.ReadAsStringAsync();
        text.Should().NotContain(hidden.ToString(), "no trace of a hidden candidate — candidate, signal or provenance");
        text.Should().NotContain(hidden.ToString("N"));
        var json = JsonDocument.Parse(text).RootElement;
        var candidates = json.GetProperty("candidates").EnumerateArray().ToList();
        candidates.Should().ContainSingle().Which.GetProperty("targetId").GetString().Should().Be(readable.ToString());
        candidates[0].GetProperty("conflict").GetBoolean().Should().BeFalse("the conflict existed only with the hidden record");
        json.GetProperty("status").GetString().Should().Be("Resolved",
            "decided over the readable set alone, one core match ≥ the threshold auto-files — an Ambiguous status would reveal a hidden second candidate");
        json.GetProperty("autoFileEligible").GetBoolean().Should().BeTrue();
    }

    [Fact]
    public async Task SuggestAssociations_WithoutABearerToken_FailsTheRequest_NotAnEmptyList()
    {
        var id = Guid.NewGuid();
        VisibleCommunication(id);
        AppOnlyCommunication(id);
        ScriptTwoConflictingMatters(Guid.NewGuid(), Guid.NewGuid());
        _host.UserClient
            .Setup(u => u.GetAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(DataverseUserResponse.Fail(0, DataverseUserClientErrorCodes.UserContextRequired, "no user context"));

        var response = await _host.SendAsync(Request(HttpMethod.Post, $"/api/communications/{id}/suggest-associations", withToken: false));

        ((int)response.StatusCode).Should().BeGreaterThanOrEqualTo(400);
    }

    // =============================================================================================
    // POST /{id}/confirm-affinity — the never-fails contract: every deny is the 200 no-op
    // =============================================================================================

    [Theory]
    [InlineData("invisible")]
    [InlineData("non-existent")]
    [InlineData("regarding names another record")]
    [InlineData("no Write")]
    [InlineData("regarding column not returned")]
    [InlineData("regarding column explicit null")]
    public async Task ConfirmAffinity_EveryDeny_IsTheZeroSignalsNoOp_AndAffinityIsNeverWritten(string reason)
    {
        var id = Guid.NewGuid();
        var target = Guid.NewGuid();
        switch (reason)
        {
            case "invisible":
                AppOnlyCommunication(id, from: "client@outside.com");
                _host.Probe.Grant(CommunicationSet, id, AccessRights.Read | AccessRights.Write);
                break;
            case "non-existent":
                break;
            case "regarding names another record":
                VisibleCommunication(id, regardingMatter: Guid.NewGuid());
                AppOnlyCommunication(id, from: "client@outside.com");
                _host.Probe.Grant(CommunicationSet, id, AccessRights.Read | AccessRights.Write);
                break;
            case "no Write":
                VisibleCommunication(id, regardingMatter: target);
                AppOnlyCommunication(id, from: "client@outside.com");
                _host.Probe.Grant(CommunicationSet, id, AccessRights.Read);
                break;
            case "regarding column not returned":
                // Fix round 3e: a column the read did not return is unreadable, never "filed to the target".
                _host.Query.Visible(CommunicationSet, id, JsonSerializer.Serialize(new Dictionary<string, object?>
                {
                    ["sprk_communicationid"] = id.ToString(),
                }));
                AppOnlyCommunication(id, from: "client@outside.com");
                _host.Probe.Grant(CommunicationSet, id, AccessRights.Read | AccessRights.Write);
                break;
            case "regarding column explicit null":
                VisibleCommunication(id); // every selected regarding lookup comes back as an explicit null: not filed to the target
                AppOnlyCommunication(id, from: "client@outside.com");
                _host.Probe.Grant(CommunicationSet, id, AccessRights.Read | AccessRights.Write);
                break;
        }

        var response = await _host.SendAsync(Request(HttpMethod.Post, $"/api/communications/{id}/confirm-affinity",
            new { targetEntityType = "sprk_matter", targetRecordId = target.ToString() }));

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        (await response.Content.ReadAsStringAsync()).Should().Be("{\"recordedSignals\":0}");
        AssertNoAppOnlyDataverseCall("AffinityStore must never be reached on a deny");
    }

    [Fact]
    public async Task ConfirmAffinity_AuthorizedCaller_RecordsSignalsAsToday()
    {
        var id = Guid.NewGuid();
        var target = Guid.NewGuid();
        VisibleCommunication(id, regardingMatter: target);
        AppOnlyCommunication(id, from: "client@outside.com");
        _host.Probe.Grant(CommunicationSet, id, AccessRights.Read | AccessRights.Write);

        var response = await _host.SendAsync(Request(HttpMethod.Post, $"/api/communications/{id}/confirm-affinity",
            new { targetEntityType = "sprk_matter", targetRecordId = target.ToString() }));

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        var json = await response.Content.ReadFromJsonAsync<JsonElement>();
        json.GetProperty("recordedSignals").GetInt32().Should().BeGreaterThan(0);
    }

    // =============================================================================================
    // POST /threads — Read and AppendTo on the regarding record (#4641); the record's own name, read as the caller
    // =============================================================================================

    [Fact]
    public async Task CreateRecordThread_WithoutAppendTo_Is403_AndANonExistentRecordGetsTheSameAnswer()
    {
        var existing = Guid.NewGuid();
        _host.Probe.Grant(MatterSet, existing, AccessRights.Read); // readable, but not attachable

        var denied = await _host.SendAsync(Request(HttpMethod.Post, "/api/communications/threads",
            new { regardingEntityType = "sprk_matter", regardingRecordId = existing }));
        var unknown = await _host.SendAsync(Request(HttpMethod.Post, "/api/communications/threads",
            new { regardingEntityType = "sprk_matter", regardingRecordId = Guid.NewGuid() }));

        denied.StatusCode.Should().Be(HttpStatusCode.Forbidden);
        await ShouldCarryReasonCode(denied, CommunicationRecordAuthorizationFilter.ThreadCreateDenyReasonCode);
        (await NormalizedBodyAsync(unknown)).Should().Be(await NormalizedBodyAsync(denied));
        AssertNoCreate("sprk_communicationthread");
    }

    [Theory]
    [InlineData(AccessRights.AppendTo)]
    [InlineData(AccessRights.Read)]
    public async Task CreateRecordThread_WithOnlyOneOfReadAndAppendTo_Is403_AndNothingIsCreated(AccessRights held)
    {
        var matter = Guid.NewGuid();
        _host.Probe.Grant(MatterSet, matter, held);

        var response = await _host.SendAsync(Request(HttpMethod.Post, "/api/communications/threads",
            new { regardingEntityType = "sprk_matter", regardingRecordId = matter }));

        response.StatusCode.Should().Be(HttpStatusCode.Forbidden);
        await ShouldCarryReasonCode(response, CommunicationRecordAuthorizationFilter.ThreadCreateDenyReasonCode);
        AssertNoCreate("sprk_communicationthread");
    }

    [Fact]
    public async Task CreateRecordThread_WhoseRightsAreNotAnswered_Is503TryAgain_AndNothingIsCreated()
    {
        var matter = Guid.NewGuid();
        _host.Probe.Grant(MatterSet, matter, AccessRights.Read | AccessRights.AppendTo);
        _host.Probe.DoNotAnswer(matter);

        var response = await _host.SendAsync(Request(HttpMethod.Post, "/api/communications/threads",
            new { regardingEntityType = "sprk_matter", regardingRecordId = matter }));

        await ShouldBeTheAccessCheckUnavailable(response, matter);
        AssertNoCreate("sprk_communicationthread");
    }

    [Fact]
    public async Task CreateRecordThread_TypeWithNoEntitySet_Is400BeforeAnyDataverseCall()
    {
        var response = await _host.SendAsync(Request(HttpMethod.Post, "/api/communications/threads",
            new { regardingEntityType = "sprk_communication", regardingRecordId = Guid.NewGuid() }));

        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await response.Content.ReadAsStringAsync()).Should().Contain("VALIDATION_ERROR");
        AssertNoDataverseCallAtAll("an unsupported type is a 400 decided from the body alone");
    }

    [Fact]
    public async Task CreateRecordThread_AuthorizedCaller_NamesTheThreadWithTheRecordsOwnName_NotTheBodys()
    {
        var matter = Guid.NewGuid();
        _host.Probe.Grant(MatterSet, matter, AccessRights.Read | AccessRights.AppendTo);
        _host.Query.Visible(MatterSet, matter, """{ "sprk_mattername": "Acme v Widgets (as the caller reads it)" }""");
        DataverseEntity? created = null;
        _host.Entities.Setup(e => e.CreateAsync(It.IsAny<DataverseEntity>(), It.IsAny<CancellationToken>()))
            .Callback<DataverseEntity, CancellationToken>((entity, _) => created = entity)
            .ReturnsAsync(Guid.NewGuid());

        // Mixed case: authorized as sprk_matter.
        var response = await _host.SendAsync(Request(HttpMethod.Post, "/api/communications/threads",
            new { regardingEntityType = "sprk_Matter", regardingRecordId = matter, regardingRecordName = "SPOOFED NAME" }));

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        _host.Probe.Calls.Should().Contain($"rights {MatterSet}({matter})");
        created.Should().NotBeNull();
        ((string)created!["sprk_regardingrecordname"]).Should().Be("Acme v Widgets (as the caller reads it)");
        ((string)created["sprk_name"]).Should().Be("Acme v Widgets (as the caller reads it)");
        created.Attributes.Values.OfType<string>().Should().NotContain("SPOOFED NAME");
        created.GetAttributeValue<EntityReference>("sprk_regardingmatter").LogicalName.Should().Be("sprk_matter");
    }

    // =============================================================================================
    // POST /{communicationId}/create-task — visibility, Read + AppendTo (#3317), Create (+ Assign) on sprk_event
    // =============================================================================================

    [Fact]
    public async Task CreateAdHocTask_InvisibleCommunication_IsTheNotFoundANonExistentIdGets()
    {
        var hidden = Guid.NewGuid();
        AppOnlyCommunication(hidden);
        var matter = Guid.NewGuid();
        GrantTaskRights(matter);

        var denied = await _host.SendAsync(Request(HttpMethod.Post, $"/api/communications/{hidden}/create-task", AdHocBody(matter)));
        var unknownId = Guid.NewGuid();
        var unknown = await _host.SendAsync(Request(HttpMethod.Post, $"/api/communications/{unknownId}/create-task", AdHocBody(matter)));

        denied.StatusCode.Should().Be(HttpStatusCode.NotFound);
        (await NormalizedBodyAsync(denied)).Should().Contain("COMMUNICATION_NOT_FOUND");
        (await NormalizedBodyAsync(unknown)).Should().Be((await NormalizedBodyAsync(denied)).Replace(hidden.ToString(), unknownId.ToString()));
        AssertNoCreate("sprk_event");
    }

    [Theory]
    [InlineData("no AppendTo")]
    [InlineData("no Read (#3317)")]
    [InlineData("non-existent regarding")]
    [InlineData("type with no entity set")]
    [InlineData("no Create privilege")]
    [InlineData("assigned to someone else without Assign")]
    public async Task CreateAdHocTask_EachMissingRight_Is403_AndNothingIsCreated(string missing)
    {
        var id = Guid.NewGuid();
        VisibleCommunication(id);
        var matter = Guid.NewGuid();
        GrantTaskRights(matter);
        object body = AdHocBody(matter);
        switch (missing)
        {
            case "no AppendTo": _host.Probe.Grant(MatterSet, matter, AccessRights.Read); break;
            case "non-existent regarding": body = AdHocBody(Guid.NewGuid()); break;
            case "type with no entity set": body = AdHocBody(matter, regardingEntity: "sprk_recordtype_ref"); break;
            case "no Read (#3317)": _host.Probe.Grant(MatterSet, matter, AccessRights.AppendTo); break;
            case "no Create privilege": _host.Probe.Reset(); _host.Probe.Grant(MatterSet, matter, AccessRights.Read | AccessRights.AppendTo); break;
            case "assigned to someone else without Assign": body = AdHocBody(matter, assignedTo: Guid.NewGuid()); break;
        }

        var response = await _host.SendAsync(Request(HttpMethod.Post, $"/api/communications/{id}/create-task", body));

        response.StatusCode.Should().Be(HttpStatusCode.Forbidden);
        await ShouldCarryReasonCode(response, CommunicationRecordAuthorizationFilter.CreateTaskDenyReasonCode);
        AssertNoCreate("sprk_event");
        AssertNoCreate("sprk_emailreviewlog");
    }

    // spaarke-ip-module-r1 task 032 (uac-r2 review): the HTTP routes keep refusing an IP regarding, even for a caller holding every
    // right on the IP record, because RegardingNameFields.EntitySetName lists no IP table until the association-engine vocabulary
    // admits them (task 032b). Pins of today's refusal: they passed before task 032 and must keep passing.

    [Theory]
    [InlineData("sprk_ipfamily", "sprk_ipfamilies")]
    [InlineData("sprk_ipright", "sprk_iprights")]
    public async Task CreateAdHocTask_AnIpRegarding_Is403EvenWithEveryRight_AndNothingIsCreated(string table, string entitySet)
    {
        var id = Guid.NewGuid();
        VisibleCommunication(id);
        var record = Guid.NewGuid();
        _host.Probe.Grant(entitySet, record, AccessRights.Read | AccessRights.AppendTo);
        _host.Probe.Hold(CommunicationRecordAuthorizationFilter.CreateEventPrivilege);

        var response = await _host.SendAsync(
            Request(HttpMethod.Post, $"/api/communications/{id}/create-task", AdHocBody(record, regardingEntity: table)));

        response.StatusCode.Should().Be(HttpStatusCode.Forbidden);
        await ShouldCarryReasonCode(response, CommunicationRecordAuthorizationFilter.CreateTaskDenyReasonCode);
        AssertNoCreate("sprk_event");
        AssertNoCreate("sprk_emailreviewlog");
    }

    [Theory]
    [InlineData("sprk_ipfamily", "sprk_ipfamilies")]
    [InlineData("sprk_ipright", "sprk_iprights")]
    public async Task Send_AnIpAssociation_IsRefusedEvenWithEveryRight_AsAnUnaddressableTargetIs_AndNothingIsSent(
        string table, string entitySet)
    {
        var record = Guid.NewGuid();
        _host.Probe.Grant(entitySet, record, AccessRights.Read | AccessRights.AppendTo);

        var ip = await _host.SendAsync(Request(HttpMethod.Post, "/api/communications/send", SendBody(association: (table, record))));
        var unaddressable = await _host.SendAsync(
            Request(HttpMethod.Post, "/api/communications/send", SendBody(association: ("sprk_recordtype_ref", record))));

        ip.StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await NormalizedBodyAsync(ip)).Should().Be(await NormalizedBodyAsync(unaddressable));
        AssertNothingSent();
    }

    [Fact]
    public async Task CreateAdHocTask_DeniedAndNonExistentRegarding_AreByteIdentical()
    {
        var id = Guid.NewGuid();
        VisibleCommunication(id);
        var matter = Guid.NewGuid();
        GrantTaskRights(matter);
        _host.Probe.Grant(MatterSet, matter, AccessRights.Read); // denied: no AppendTo

        var denied = await _host.SendAsync(Request(HttpMethod.Post, $"/api/communications/{id}/create-task", AdHocBody(matter)));
        var unknown = await _host.SendAsync(Request(HttpMethod.Post, $"/api/communications/{id}/create-task", AdHocBody(Guid.NewGuid())));

        (await NormalizedBodyAsync(unknown)).Should().Be(await NormalizedBodyAsync(denied));
    }

    // #3317 (the owner's D-3181 rule extended): the create copies the regarding record's name onto the task app-only, so a caller who
    // may attach to the record but not read it is refused, with the answer a record that does not exist gets, and nothing is created.
    [Fact]
    public async Task CreateAdHocTask_AppendToWithoutRead_Is403_ByteIdenticalToANonExistentRegarding_AndNothingIsCreated()
    {
        var id = Guid.NewGuid();
        VisibleCommunication(id);
        var matter = Guid.NewGuid();
        GrantTaskRights(matter);
        _host.Probe.Grant(MatterSet, matter, AccessRights.AppendTo); // denied: no Read

        var denied = await _host.SendAsync(Request(HttpMethod.Post, $"/api/communications/{id}/create-task", AdHocBody(matter)));
        var unknown = await _host.SendAsync(Request(HttpMethod.Post, $"/api/communications/{id}/create-task", AdHocBody(Guid.NewGuid())));

        denied.StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await NormalizedBodyAsync(unknown)).Should().Be(await NormalizedBodyAsync(denied));
        AssertNoCreate("sprk_event");
    }

    // Task 066 F2-A: an old client still sends the retired `status` (deprecated 0-7 vocabulary, whose 1 and 2 are valid
    // statuscodes too). Over HTTP the body is refused 422 STATUS_FIELD_RETIRED and NOTHING is created; `statusCode` is accepted.
    [Fact]
    public async Task CreateAdHocTask_WithTheRetiredStatusField_Is422_AndNothingIsCreated_WhileStatusCodeIsAccepted()
    {
        var id = Guid.NewGuid();
        VisibleCommunication(id);
        var matter = Guid.NewGuid();
        GrantTaskRights(matter);

        var oldShape = await _host.SendAsync(Request(HttpMethod.Post, $"/api/communications/{id}/create-task",
            new { subject = "Old client", regardingEntity = "sprk_matter", regardingRecordId = matter, status = 2 }));

        oldShape.StatusCode.Should().Be((HttpStatusCode)422);
        (await oldShape.Content.ReadAsStringAsync()).Should().Contain("STATUS_FIELD_RETIRED");
        AssertNoCreate("sprk_event");
        AssertNoCreate("sprk_emailreviewlog");

        var newShape = await _host.SendAsync(Request(HttpMethod.Post, $"/api/communications/{id}/create-task",
            new { subject = "New client", regardingEntity = "sprk_matter", regardingRecordId = matter, statusCode = 659490002 }));

        newShape.StatusCode.Should().Be(HttpStatusCode.OK, await newShape.Content.ReadAsStringAsync());
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task CreateAdHocTask_AuthorizedCaller_CreatesAsToday_AndNamingOneselfNeedsNoAssign(bool assignToSelf)
    {
        var id = Guid.NewGuid();
        VisibleCommunication(id);
        var matter = Guid.NewGuid();
        GrantTaskRights(matter); // Create held; Assign deliberately NOT held

        var response = await _host.SendAsync(Request(HttpMethod.Post, $"/api/communications/{id}/create-task",
            AdHocBody(matter, assignedTo: assignToSelf ? CallerSystemUserId : null)));

        response.StatusCode.Should().Be(HttpStatusCode.OK, await response.Content.ReadAsStringAsync());
        _host.Probe.Calls.Should().NotContain($"privilege {CommunicationRecordAuthorizationFilter.AssignEventPrivilege}");
        _host.Entities.Verify(e => e.CreateAsync(It.Is<DataverseEntity>(x => x.LogicalName == "sprk_event"), It.IsAny<CancellationToken>()), Times.Once);
    }

    // =============================================================================================
    // Proposals — dismiss / apply / undo / create-task/apply: proposal visibility via its communication
    // =============================================================================================

    [Theory]
    [InlineData("dismiss")]
    [InlineData("apply")]
    [InlineData("undo")]
    [InlineData("create-task/apply")]
    public async Task Proposal_WhoseCommunicationTheCallerCannotSee_GetsTheServicesOwnNotFound_AndNothingIsWritten(string action)
    {
        var reviewLogId = Guid.NewGuid();
        var communication = Guid.NewGuid();
        var matter = Guid.NewGuid();
        ProposalRow(reviewLogId, communication, matter, createTask: action == "create-task/apply");
        GrantTaskRights(matter);

        var denied = await _host.SendAsync(Request(HttpMethod.Post, $"/api/communications/proposals/{reviewLogId}/{action}", new { }));
        AssertNoCreate("sprk_emailreviewlog");
        AssertNoCreate("sprk_event");
        AssertNoImpersonatedWrite();

        // The service's own answer for an unknown reviewLogId.
        _host.Reset();
        VisibleCommunication(communication);
        _host.Entities.Setup(e => e.RetrieveAsync("sprk_emailreviewlog", reviewLogId, It.IsAny<string[]>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new InvalidOperationException("does not exist"));
        var unknown = await _host.SendAsync(Request(HttpMethod.Post, $"/api/communications/proposals/{reviewLogId}/{action}", new { }));

        denied.StatusCode.Should().Be(HttpStatusCode.NotFound);
        (await NormalizedBodyAsync(denied)).Should().Contain("PROPOSAL_NOT_FOUND");
        (await NormalizedBodyAsync(denied)).Should().Be(await NormalizedBodyAsync(unknown));
    }

    [Fact]
    public async Task ProposalDismiss_AuthorizedCaller_DismissesAsToday()
    {
        var reviewLogId = Guid.NewGuid();
        var communication = Guid.NewGuid();
        ProposalRow(reviewLogId, communication, Guid.NewGuid(), createTask: false);
        VisibleCommunication(communication);
        OpenProposal(reviewLogId);

        var response = await _host.SendAsync(Request(HttpMethod.Post, $"/api/communications/proposals/{reviewLogId}/dismiss"));

        response.StatusCode.Should().Be(HttpStatusCode.OK, await response.Content.ReadAsStringAsync());
        _host.Entities.Verify(e => e.CreateAsync(It.Is<DataverseEntity>(x => x.LogicalName == "sprk_emailreviewlog"), It.IsAny<CancellationToken>()), Times.Once);
    }

    [Theory]
    [InlineData("apply", "after")]
    [InlineData("undo", "before")]
    public async Task ProposalApplyAndUndo_AuthorizedCaller_WriteTheTargetAsTheCallerAsToday(string action, string expectedValue)
    {
        // A visible proposal passes the gate and the service runs to completion exactly as it does today: the
        // target field is written UNDER THE CALLER'S impersonation (apply writes newValue, undo restores oldValue)
        // and one audit row is appended.
        var reviewLogId = Guid.NewGuid();
        var communication = Guid.NewGuid();
        var matter = Guid.NewGuid();
        ProposalRow(reviewLogId, communication, matter, createTask: false,
            suggestion: """{"oldValue":"before","newValue":"after","citation":{"quotedText":"the matter"}}""");
        VisibleCommunication(communication);
        AppOnlyCommunication(communication, subject: "Re: the matter");
        OpenProposal(reviewLogId);
        AllowListedTextField("sprk_matter", "sprk_description");

        var response = await _host.SendAsync(Request(HttpMethod.Post, $"/api/communications/proposals/{reviewLogId}/{action}"));

        response.StatusCode.Should().Be(HttpStatusCode.OK, await response.Content.ReadAsStringAsync());
        (await response.Content.ReadAsStringAsync()).Should().Contain(reviewLogId.ToString());
        _host.FieldMapping.Verify(f => f.UpdateExistingRecordFieldsAsync(
                "sprk_matter",
                matter,
                It.Is<Dictionary<string, object?>>(d => d.Count == 1 && Equals(d["sprk_description"], expectedValue)),
                CallerSystemUserId,
                It.IsAny<CancellationToken>()),
            Times.Once);
        _host.Entities.Verify(e => e.CreateAsync(It.Is<DataverseEntity>(x => x.LogicalName == "sprk_emailreviewlog"), It.IsAny<CancellationToken>()), Times.Once);
    }

    [Theory]
    [InlineData("no AppendTo on the target")]
    [InlineData("no Read on the target (#3317)")]
    [InlineData("no Create privilege")]
    [InlineData("assigned to someone else without Assign")]
    public async Task ProposalCreateTaskApply_VisibleButMissingARight_Is403_AndNothingIsCreated(string missing)
    {
        var reviewLogId = Guid.NewGuid();
        var communication = Guid.NewGuid();
        var matter = Guid.NewGuid();
        ProposalRow(reviewLogId, communication, matter, createTask: true);
        VisibleCommunication(communication);
        GrantTaskRights(matter);
        object body = new { };
        switch (missing)
        {
            case "no AppendTo on the target": _host.Probe.Grant(MatterSet, matter, AccessRights.Read); break;
            case "no Read on the target (#3317)": _host.Probe.Grant(MatterSet, matter, AccessRights.AppendTo); break;
            case "no Create privilege": _host.Probe.Reset(); _host.Probe.Grant(MatterSet, matter, AccessRights.Read | AccessRights.AppendTo); break;
            case "assigned to someone else without Assign": body = new { assignedTo = Guid.NewGuid() }; break;
        }

        var response = await _host.SendAsync(Request(HttpMethod.Post, $"/api/communications/proposals/{reviewLogId}/create-task/apply", body));

        response.StatusCode.Should().Be(HttpStatusCode.Forbidden);
        await ShouldCarryReasonCode(response, CommunicationRecordAuthorizationFilter.CreateTaskApplyDenyReasonCode);
        AssertNoCreate("sprk_event");
        AssertNoCreate("sprk_emailreviewlog");
    }

    [Fact]
    public async Task ProposalCreateTaskApply_AuthorizedCaller_CreatesAsToday()
    {
        var reviewLogId = Guid.NewGuid();
        var communication = Guid.NewGuid();
        var matter = Guid.NewGuid();
        ProposalRow(reviewLogId, communication, matter, createTask: true);
        VisibleCommunication(communication);
        AppOnlyCommunication(communication, subject: "Please file the reply brief by Friday");
        GrantTaskRights(matter);
        OpenProposal(reviewLogId);

        var response = await _host.SendAsync(Request(HttpMethod.Post, $"/api/communications/proposals/{reviewLogId}/create-task/apply", new { }));

        response.StatusCode.Should().Be(HttpStatusCode.OK, await response.Content.ReadAsStringAsync());
        _host.Entities.Verify(e => e.CreateAsync(It.Is<DataverseEntity>(x => x.LogicalName == "sprk_event"), It.IsAny<CancellationToken>()), Times.Once);
    }

    /// <summary>A task found in an attachment is confirmed against the attachment's text, read as the person confirming sees it.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ProposalCreateTaskApply_QuoteOnlyInAnAttachment_IsConfirmedOnlyWhenTheCallerCanReadIt(bool documentVisible)
    {
        var reviewLogId = Guid.NewGuid();
        var communication = Guid.NewGuid();
        var matter = Guid.NewGuid();
        var document = Guid.NewGuid();
        ProposalRow(reviewLogId, communication, matter, createTask: true, targetField: "__attach_action__:abcd1234",
            suggestion: """{"subject":"Countersign","citation":{"source":"attachment","quotedText":"countersign by Friday"}}""");
        VisibleCommunication(communication);
        AppOnlyCommunication(communication, subject: "Please see the attached notice");
        GrantTaskRights(matter);
        OpenProposal(reviewLogId);
        _host.Query.Visible("sprk_communicationattachments", communication,
            $$"""{"sprk_communicationattachmentid":"{{Guid.NewGuid()}}","_sprk_document_value":"{{document}}","sprk_name":"notice.txt"}""");
        if (documentVisible)
        {
            _host.Query.Visible("sprk_documents", document,
                $$"""{"sprk_documentid":"{{document}}","sprk_graphdriveid":"b!drive-161","sprk_graphitemid":"item-notice","sprk_filename":"notice.txt"}""");
        }

        _host.DownloadContent = System.Text.Encoding.UTF8.GetBytes("NOTICE. Please countersign by Friday.");

        var response = await _host.SendAsync(Request(HttpMethod.Post, $"/api/communications/proposals/{reviewLogId}/create-task/apply", new { }));

        var body = await response.Content.ReadAsStringAsync();
        response.StatusCode.Should().Be(documentVisible ? HttpStatusCode.OK : HttpStatusCode.UnprocessableEntity, body);
        if (!documentVisible)
            body.Should().Contain("https://spaarke.com/errors/ATTACHMENT_UNREADABLE", "the Tasks tab reads this type");
        _host.Entities.Verify(e => e.CreateAsync(It.Is<DataverseEntity>(x => x.LogicalName == "sprk_event"), It.IsAny<CancellationToken>()),
            documentVisible ? Times.Once() : Times.Never());
    }

    // =============================================================================================
    // POST /{communicationId}/tasks/{taskId}/undo — communication visibility
    // =============================================================================================

    [Fact]
    public async Task TaskUndo_InvisibleCommunication_IsTheNotFoundANonExistentIdGets_BeforeAnyWrite()
    {
        var hidden = Guid.NewGuid();
        AppOnlyCommunication(hidden);
        var unknownId = Guid.NewGuid();

        var denied = await _host.SendAsync(Request(HttpMethod.Post, $"/api/communications/{hidden}/tasks/{Guid.NewGuid()}/undo"));
        var unknown = await _host.SendAsync(Request(HttpMethod.Post, $"/api/communications/{unknownId}/tasks/{Guid.NewGuid()}/undo"));

        denied.StatusCode.Should().Be(HttpStatusCode.NotFound);
        (await NormalizedBodyAsync(denied)).Should().Contain("COMMUNICATION_NOT_FOUND");
        (await NormalizedBodyAsync(unknown)).Should().Be((await NormalizedBodyAsync(denied)).Replace(hidden.ToString(), unknownId.ToString()));
        AssertNoCreate("sprk_emailreviewlog");
        AssertNoImpersonatedWrite();
    }

    [Fact]
    public async Task TaskUndo_AuthorizedCaller_CancelsTheTaskAsTheCallerAsToday()
    {
        // A visible communication passes the gate and the service runs to completion exactly as it does today: the
        // task is soft-cancelled UNDER THE CALLER'S impersonation and one compensating audit row names the communication.
        var id = Guid.NewGuid();
        var taskId = Guid.NewGuid();
        VisibleCommunication(id);

        var response = await _host.SendAsync(Request(HttpMethod.Post, $"/api/communications/{id}/tasks/{taskId}/undo"));

        response.StatusCode.Should().Be(HttpStatusCode.OK, await response.Content.ReadAsStringAsync());
        (await response.Content.ReadAsStringAsync()).Should().Contain(taskId.ToString());
        _host.FieldMapping.Verify(f => f.UpdateExistingRecordFieldsAsync(
                "sprk_event",
                taskId,
                // Task 066 (D-28): the soft-cancel writes statuscode = Cancelled WITH its statecode (Inactive); never the deprecated column.
                It.Is<Dictionary<string, object?>>(d => d.Count == 2 && Equals(d["statuscode"], 659490004) && Equals(d["statecode"], 1)),
                CallerSystemUserId,
                It.IsAny<CancellationToken>()),
            Times.Once);
        _host.Entities.Verify(e => e.CreateAsync(
                It.Is<DataverseEntity>(x => x.LogicalName == "sprk_emailreviewlog"
                                            && x.GetAttributeValue<EntityReference>("sprk_communication").Id == id),
                It.IsAny<CancellationToken>()),
            Times.Once);
    }

    // =============================================================================================
    // POST /accounts/{id}/verify — Write on the account, before any Graph call or write
    // =============================================================================================

    [Fact]
    public async Task VerifyAccount_WithoutWrite_GetsTheHandlersOwnNotFound_AndNoGraphOrWrite()
    {
        var id = Guid.NewGuid();
        _host.Probe.Grant(AccountSet, id, AccessRights.Read);
        Account(id);

        var denied = await _host.SendAsync(Request(HttpMethod.Post, $"/api/communications/accounts/{id}/verify"));
        _host.Graph.Verify(g => g.ForApp(), Times.Never);
        AssertNoAppOnlyDataverseCall("the account must not be read or updated");

        _host.Reset();
        _host.Probe.Grant(AccountSet, id, AccessRights.Read | AccessRights.Write);
        _host.Entities.Setup(e => e.RetrieveAsync("sprk_communicationaccount", id, It.IsAny<string[]>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new InvalidOperationException("does not exist"));
        var absent = await _host.SendAsync(Request(HttpMethod.Post, $"/api/communications/accounts/{id}/verify"));

        denied.StatusCode.Should().Be(HttpStatusCode.NotFound);
        (await NormalizedBodyAsync(denied)).Should().Be(await NormalizedBodyAsync(absent));
    }

    [Fact]
    public async Task VerifyAccount_WithWrite_VerifiesAsToday()
    {
        var id = Guid.NewGuid();
        _host.Probe.Grant(AccountSet, id, AccessRights.Read | AccessRights.Write);
        Account(id);

        var response = await _host.SendAsync(Request(HttpMethod.Post, $"/api/communications/accounts/{id}/verify"));

        response.StatusCode.Should().Be(HttpStatusCode.OK, await response.Content.ReadAsStringAsync());
    }

    // =============================================================================================
    // Thread / message writes (amendment: Write, not just Read, on the shared record)
    // =============================================================================================

    [Theory]
    [InlineData("rename")]
    [InlineData("pin")]
    [InlineData("deactivate")]
    public async Task ThreadWrite_ByAReadOnlyCaller_Is403_AndTheThreadIsNotWritten(string route)
    {
        var threadId = Guid.NewGuid();
        _host.Query.Visible(ThreadSet, threadId);           // the caller can SEE it
        _host.Probe.Grant(ThreadSet, threadId, AccessRights.Read); // but not write it

        var response = await _host.SendAsync(ThreadWriteRequest(route, threadId));

        response.StatusCode.Should().Be(HttpStatusCode.Forbidden);
        _host.Entities.Verify(e => e.UpdateAsync(It.IsAny<string>(), It.IsAny<Guid>(), It.IsAny<Dictionary<string, object>>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Theory]
    [InlineData("rename")]
    [InlineData("pin")]
    [InlineData("deactivate")]
    public async Task ThreadWrite_ByAWriter_WritesAsToday(string route)
    {
        var threadId = Guid.NewGuid();
        _host.Query.Visible(ThreadSet, threadId);
        _host.Probe.Grant(ThreadSet, threadId, AccessRights.Read | AccessRights.Write);

        var response = await _host.SendAsync(ThreadWriteRequest(route, threadId));

        ((int)response.StatusCode).Should().BeInRange(200, 204, await response.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task MessageDeactivate_ByAReadOnlyCaller_Is403_AndAWriterDeactivates()
    {
        var id = Guid.NewGuid();
        VisibleCommunication(id);
        _host.Probe.Grant(CommunicationSet, id, AccessRights.Read);

        var denied = await _host.SendAsync(Request(HttpMethod.Delete, $"/api/communications/{id}"));
        denied.StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await denied.Content.ReadAsStringAsync()).Should().Contain("MESSAGE_DELETE_FORBIDDEN");

        _host.Probe.Grant(CommunicationSet, id, AccessRights.Read | AccessRights.Write);
        var allowed = await _host.SendAsync(Request(HttpMethod.Delete, $"/api/communications/{id}"));
        allowed.StatusCode.Should().Be(HttpStatusCode.NoContent);
    }

    // =============================================================================================
    // PATCH /{id}/filing — task 147 r1c (owner round 36 item 2): the re-file, in 161's family
    // =============================================================================================

    private static readonly Dictionary<string, object?> FilingBody = new()
    {
        ["sprk_RegardingMatter@odata.bind"] = null,
        ["sprk_regardingrecordid"] = null,
    };

    [Fact]
    public async Task Filing_ABodyNamingAnythingButTheFiling_Is400_BeforeAnyRightsQuestion()
    {
        var id = Guid.NewGuid();
        VisibleCommunication(id);
        _host.Probe.Grant(CommunicationSet, id, AccessRights.Read | AccessRights.Write);

        var response = await _host.SendAsync(Request(HttpMethod.Patch, $"/api/communications/{id}/filing",
            new Dictionary<string, object?> { ["sprk_RegardingMatter@odata.bind"] = null, ["sprk_associationstatus"] = null }));

        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await response.Content.ReadAsStringAsync()).Should().Contain("child_record.not_filing");
        _host.Probe.Calls.Should().BeEmpty("the shape is answered before any Dataverse question");
        AssertNothingDownstream();
    }

    [Fact]
    public async Task Filing_ByAReadOnlyCaller_Is403_InTheFamilysOwnShape_AndNothingDownstreamRuns()
    {
        var id = Guid.NewGuid();
        VisibleCommunication(id);
        _host.Probe.Grant(CommunicationSet, id, AccessRights.Read | AccessRights.AppendTo);

        var denied = await _host.SendAsync(Request(HttpMethod.Patch, $"/api/communications/{id}/filing", FilingBody));

        denied.StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await denied.Content.ReadAsStringAsync()).Should().Contain(CommunicationRecordAuthorizationFilter.RefileDenyCode);
        AssertNothingDownstream();
    }

    // =============================================================================================
    // POST /send and /send-bulk — every body id, on every type and mode, once, before the first send
    // =============================================================================================

    [Theory]
    [InlineData("SharedMailbox")]
    [InlineData("User")]
    public async Task Send_AnAttachmentTheCallerCannotRead_Is403_AndUnknownOrUnparseableIdsGetTheSameAnswer(string sendMode)
    {
        var denied = Guid.NewGuid();
        await _host.SeedAttachmentAsync(denied, "b!drive-161", "item-denied"); // it exists — the caller just cannot read it
        _host.Access.GrantDocument(denied, AccessRights.None);

        var deniedResponse = await _host.SendAsync(Request(HttpMethod.Post, "/api/communications/send",
            SendBody(sendMode: sendMode, attachments: new[] { denied.ToString() })));
        var unknownResponse = await _host.SendAsync(Request(HttpMethod.Post, "/api/communications/send",
            SendBody(sendMode: sendMode, attachments: new[] { Guid.NewGuid().ToString() })));
        var unparseableResponse = await _host.SendAsync(Request(HttpMethod.Post, "/api/communications/send",
            SendBody(sendMode: sendMode, attachments: new[] { "not-a-guid" })));

        deniedResponse.StatusCode.Should().Be(HttpStatusCode.Forbidden);
        await ShouldCarryReasonCode(deniedResponse, CommunicationRecordAuthorizationFilter.SendDenyReasonCode);
        var deniedBody = await NormalizedBodyAsync(deniedResponse);
        (await NormalizedBodyAsync(unknownResponse)).Should().Be(deniedBody);
        (await NormalizedBodyAsync(unparseableResponse)).Should().Be(deniedBody);
        AssertNothingSent();
    }

    /// <summary>
    /// messaging-communication-app-r4 task 004: a Message now uses its named documents (it copies them to every reader of the
    /// message), so the filter's attachment check is the gate for Message sends too: the same 403, and the service never runs.
    /// </summary>
    [Fact]
    public async Task Send_AMessageNamingAnAttachmentTheCallerCannotRead_Is403_AndNothingIsSentOrRead()
    {
        var denied = Guid.NewGuid();
        await _host.SeedAttachmentAsync(denied, "b!drive-161", "item-denied"); // it exists — the caller just cannot read it
        _host.Access.GrantDocument(denied, AccessRights.None);

        var response = await _host.SendAsync(Request(HttpMethod.Post, "/api/communications/send",
            SendBody(type: "Message", attachments: new[] { denied.ToString() })));

        response.StatusCode.Should().Be(HttpStatusCode.Forbidden);
        await ShouldCarryReasonCode(response, CommunicationRecordAuthorizationFilter.SendDenyReasonCode);
        AssertNothingSent();
    }

    [Fact]
    public async Task Send_AThreadTheCallerCannotSee_Is403ForAMessage_AndAnUnknownThreadGetsTheSameAnswer()
    {
        var hiddenThread = Guid.NewGuid(); // exists app-only; not in the caller's impersonated view

        var denied = await _host.SendAsync(Request(HttpMethod.Post, "/api/communications/send",
            SendBody(type: "Message", threadId: hiddenThread)));
        var unknown = await _host.SendAsync(Request(HttpMethod.Post, "/api/communications/send",
            SendBody(type: "Message", threadId: Guid.NewGuid())));

        denied.StatusCode.Should().Be(HttpStatusCode.Forbidden);
        await ShouldCarryReasonCode(denied, CommunicationRecordAuthorizationFilter.SendDenyReasonCode);
        (await NormalizedBodyAsync(unknown)).Should().Be(await NormalizedBodyAsync(denied));
        AssertNothingSent();
    }

    [Fact]
    public async Task Send_AnInheritFromCommunicationTheCallerCannotSee_Is403_AndAnUnknownOneGetsTheSameAnswer()
    {
        var hidden = Guid.NewGuid();
        AppOnlyCommunication(hidden);

        var denied = await _host.SendAsync(Request(HttpMethod.Post, "/api/communications/send", SendBody(inheritFrom: hidden)));
        var unknown = await _host.SendAsync(Request(HttpMethod.Post, "/api/communications/send", SendBody(inheritFrom: Guid.NewGuid())));

        denied.StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await NormalizedBodyAsync(unknown)).Should().Be(await NormalizedBodyAsync(denied));
        AssertNothingSent();
    }

    [Fact]
    public async Task Send_AnAssociationWithoutAppendTo_Is403_AndUnknownOrUnaddressableTargetsGetTheSameAnswer()
    {
        var matter = Guid.NewGuid();
        _host.Probe.Grant(MatterSet, matter, AccessRights.Read); // readable, not attachable

        var denied = await _host.SendAsync(Request(HttpMethod.Post, "/api/communications/send", SendBody(association: ("sprk_matter", matter))));
        var unknown = await _host.SendAsync(Request(HttpMethod.Post, "/api/communications/send", SendBody(association: ("sprk_matter", Guid.NewGuid()))));
        var unaddressable = await _host.SendAsync(Request(HttpMethod.Post, "/api/communications/send", SendBody(association: ("sprk_recordtype_ref", matter))));

        denied.StatusCode.Should().Be(HttpStatusCode.Forbidden);
        var deniedBody = await NormalizedBodyAsync(denied);
        (await NormalizedBodyAsync(unknown)).Should().Be(deniedBody);
        (await NormalizedBodyAsync(unaddressable)).Should().Be(deniedBody);
        AssertNothingSent();
    }

    [Fact]
    public async Task Send_AVisibleInheritFromCommunicationWhoseRegardingTheCallerCannotAttachTo_Is403()
    {
        var source = Guid.NewGuid();
        var securedMatter = Guid.NewGuid();
        VisibleCommunication(source, regardingMatter: securedMatter); // the caller can read the email…
        _host.Probe.Grant(MatterSet, securedMatter, AccessRights.Read); // …but may not file against its matter

        var response = await _host.SendAsync(Request(HttpMethod.Post, "/api/communications/send", SendBody(inheritFrom: source)));

        response.StatusCode.Should().Be(HttpStatusCode.Forbidden);
        await ShouldCarryReasonCode(response, CommunicationRecordAuthorizationFilter.SendDenyReasonCode);
        AssertNothingSent();
    }

    // Task 065 fix round 3 (F3): a send into a thread is checked against the thread's regarding record, so the route asks
    // AppendTo on THAT record, read as the caller, in the priority order the send uses (CommunicationService.ApplyTargetThreadAsync).

    private static IEnumerable<string> ThreadRegardingColumns() => RegardingFieldMap.All
        .Where(x => x.RegardingField != "sprk_regardingreportcard")
        .Select(x => $"_{x.RegardingField}_value");

    private void VisibleThreadAnchoredTo(Guid thread, params (string Column, Guid RecordId)[] regarding)
    {
        var columns = new Dictionary<string, object?> { ["sprk_communicationthreadid"] = thread.ToString() };
        // Fix round 3e: a Web API row lists an unset lookup as an explicit null, so the double returns every selected regarding column.
        foreach (var column in ThreadRegardingColumns())
            columns[column] = null;
        foreach (var (column, recordId) in regarding)
        {
            columns[$"_{column}_value"] = recordId.ToString();
        }

        _host.Query.Visible(ThreadSet, thread, JsonSerializer.Serialize(columns));

        // The same thread as the BFF's own identity reads it: a record thread naming the same records, or a Direct thread.
        var row = new DataverseEntity("sprk_communicationthread", thread)
        {
            ["sprk_threadtype"] = new OptionSetValue(regarding.Length > 0 ? 100000000 : 100000001),
        };
        foreach (var (column, recordId) in regarding)
            row[column] = new EntityReference(RegardingFieldMap.All.First(x => x.RegardingField == column).EntityLogicalName, recordId);
        _host.Entities
            .Setup(e => e.RetrieveAsync("sprk_communicationthread", thread, It.IsAny<string[]>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(row);
    }

    [Fact]
    public async Task Send_AMessageIntoARecordThreadWithoutAppendToOnItsRecord_Is403_AndNothingIsSent()
    {
        var thread = Guid.NewGuid();
        var matter = Guid.NewGuid();
        VisibleThreadAnchoredTo(thread, ("sprk_regardingmatter", matter));
        _host.Probe.Grant(MatterSet, matter, AccessRights.Read); // may read the matter, may not file against it

        var response = await _host.SendAsync(Request(HttpMethod.Post, "/api/communications/send",
            SendBody(type: "Message", threadId: thread)));

        response.StatusCode.Should().Be(HttpStatusCode.Forbidden);
        await ShouldCarryReasonCode(response, CommunicationRecordAuthorizationFilter.SendDenyReasonCode);
        _host.Probe.Calls.Should().Contain($"rights {MatterSet}({matter})");
        AssertNothingSent();
    }

    [Fact]
    public async Task Send_AMessageIntoARecordThreadWithAppendToOnItsRecord_IsSent()
    {
        var thread = Guid.NewGuid();
        var matter = Guid.NewGuid();
        VisibleThreadAnchoredTo(thread, ("sprk_regardingmatter", matter));
        _host.Probe.Grant(MatterSet, matter, AccessRights.Read | AccessRights.AppendTo);

        var response = await _host.SendAsync(Request(HttpMethod.Post, "/api/communications/send",
            SendBody(type: "Message", threadId: thread)));

        response.StatusCode.Should().Be(HttpStatusCode.OK, await response.Content.ReadAsStringAsync());
        _host.MessageSender.Sent.Should().ContainSingle();
    }

    // #4319: a Message is read through the record it is filed under, so its sender also needs Read on the thread's record.
    // (send-bulk names no thread, so the rule never applies to it.)

    [Fact]
    public async Task Send_AMessageIntoARecordThreadWithAppendToButNotReadOnItsRecord_Is403_AndNothingIsSent()
    {
        var thread = Guid.NewGuid();
        var matter = Guid.NewGuid();
        VisibleThreadAnchoredTo(thread, ("sprk_regardingmatter", matter));
        _host.Probe.Grant(MatterSet, matter, AccessRights.AppendTo);

        var response = await _host.SendAsync(Request(HttpMethod.Post, "/api/communications/send",
            SendBody(type: "Message", threadId: thread)));

        response.StatusCode.Should().Be(HttpStatusCode.Forbidden);
        await ShouldCarryReasonCode(response, CommunicationRecordAuthorizationFilter.SendDenyReasonCode);
        AssertNothingSent();
    }

    [Fact]
    public async Task Send_AnEmailIntoARecordThreadWithAppendToButNotReadOnItsRecord_IsSent()
    {
        var thread = Guid.NewGuid();
        var matter = Guid.NewGuid();
        VisibleThreadAnchoredTo(thread, ("sprk_regardingmatter", matter));
        _host.Probe.Grant(MatterSet, matter, AccessRights.AppendTo);

        var response = await _host.SendAsync(Request(HttpMethod.Post, "/api/communications/send",
            SendBody(type: "Email", threadId: thread)));

        response.StatusCode.Should().Be(HttpStatusCode.OK, await response.Content.ReadAsStringAsync());
        _host.Probe.Calls.Should().Contain($"rights {MatterSet}({matter})", "AppendTo on the thread's record is still asked");
    }

    [Fact]
    public async Task Send_AMessageIntoARecordThreadWhenTheRightsCheckFaults_Is403_AndNothingIsSent()
    {
        var thread = Guid.NewGuid();
        var matter = Guid.NewGuid();
        VisibleThreadAnchoredTo(thread, ("sprk_regardingmatter", matter));
        _host.Probe.Grant(MatterSet, matter, AccessRights.Read | AccessRights.AppendTo);
        _host.Probe.ThrowOnEveryCall = new HttpRequestException("RetrievePrincipalAccess faulted");

        var response = await _host.SendAsync(Request(HttpMethod.Post, "/api/communications/send",
            SendBody(type: "Message", threadId: thread)));

        response.StatusCode.Should().Be(HttpStatusCode.Forbidden);
        await ShouldCarryReasonCode(response, CommunicationRecordAuthorizationFilter.SendDenyReasonCode);
        AssertNothingSent();
    }

    /// <summary>The inherited message's record needs AppendTo only, unless it is also the thread's: then the stricter rule holds.</summary>
    [Theory]
    [InlineData(false, HttpStatusCode.OK)]
    [InlineData(true, HttpStatusCode.Forbidden)]
    public async Task Send_AMessageInheritingFromARecordItsSenderCannotRead_IsRefusedOnlyWhenItIsTheThreadsRecord(
        bool sameRecord, HttpStatusCode expected)
    {
        var thread = Guid.NewGuid();
        var source = Guid.NewGuid();
        var inheritedMatter = Guid.NewGuid();
        var threadMatter = sameRecord ? inheritedMatter : Guid.NewGuid();
        VisibleThreadAnchoredTo(thread, ("sprk_regardingmatter", threadMatter));
        VisibleCommunication(source, regardingMatter: inheritedMatter);
        AppOnlyCommunication(source);
        _host.Probe.Grant(MatterSet, threadMatter, AccessRights.Read | AccessRights.AppendTo);
        _host.Probe.Grant(MatterSet, inheritedMatter, AccessRights.AppendTo);

        var response = await _host.SendAsync(Request(HttpMethod.Post, "/api/communications/send",
            SendBody(type: "Message", threadId: thread, inheritFrom: source)));

        response.StatusCode.Should().Be(expected, await response.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task Send_IntoAThreadWhoseRegardingCannotBeRead_Is403_AndNothingIsSent()
    {
        var thread = Guid.NewGuid();
        var matter = Guid.NewGuid();
        VisibleThreadAnchoredTo(thread, ("sprk_regardingmatter", matter));
        _host.Probe.Grant(MatterSet, matter, AccessRights.Read | AccessRights.AppendTo); // would be allowed if it were read
        // The thread is visible (the existence probe selects only the key); the READ of its regarding lookups faults.
        _host.Query.ThrowWhenQueryContains = "_sprk_regardingmatter_value";

        var response = await _host.SendAsync(Request(HttpMethod.Post, "/api/communications/send",
            SendBody(type: "Message", threadId: thread)));

        response.StatusCode.Should().Be(HttpStatusCode.Forbidden);
        await ShouldCarryReasonCode(response, CommunicationRecordAuthorizationFilter.SendDenyReasonCode);
        AssertNothingSent();
    }

    // ── Fix round 3e: a regarding column the read did not return is UNKNOWN, so the send is refused (never "no regarding") ─────

    [Fact]
    public async Task Send_IntoAThreadWhoseRegardingColumnWasNotReturned_Is403_AndNothingIsSent()
    {
        var thread = Guid.NewGuid();
        var columns = new Dictionary<string, object?> { ["sprk_communicationthreadid"] = thread.ToString() };
        foreach (var column in ThreadRegardingColumns().Where(c => c != "_sprk_regardingmatter_value"))
            columns[column] = null; // every column but one is returned as an explicit null
        _host.Query.Visible(ThreadSet, thread, JsonSerializer.Serialize(columns));

        var response = await _host.SendAsync(Request(HttpMethod.Post, "/api/communications/send",
            SendBody(type: "Message", threadId: thread)));

        response.StatusCode.Should().Be(HttpStatusCode.Forbidden);
        await ShouldCarryReasonCode(response, CommunicationRecordAuthorizationFilter.SendDenyReasonCode);
        AssertNothingSent();
    }

    [Fact]
    public async Task Send_IntoAThread_ReadsEveryRegardingColumn()
    {
        var thread = Guid.NewGuid();
        VisibleThreadAnchoredTo(thread);

        await _host.SendAsync(Request(HttpMethod.Post, "/api/communications/send", SendBody(type: "Message", threadId: thread)));

        var read = _host.Query.Calls.Where(c => c.Set == ThreadSet && (c.OData ?? string.Empty).Contains("_sprk_regarding")).ToList();
        read.Should().ContainSingle("the thread's anchor is read once, by one select");
        read[0].OData.Should().NotBeNull();
        var select = read[0].OData!.Split("$select=")[1].Split('&')[0].Split(',');
        select.Should().Contain(ThreadRegardingColumns());
    }

    [Fact]
    public async Task Send_InheritingFromACommunicationWhoseRegardingColumnWasNotReturned_Is403_AndNothingIsSent()
    {
        var thread = Guid.NewGuid();
        var source = Guid.NewGuid();
        var matter = Guid.NewGuid();
        VisibleThreadAnchoredTo(thread);
        var columns = new Dictionary<string, object?>
        {
            ["sprk_communicationid"] = source.ToString(),
            ["sprk_isinternalonly"] = false,
            ["sprk_privilegeclassification"] = 100000000,
        };
        // The source is filed to a matter the caller may not attach to; the column naming it is the one the read did not return.
        foreach (var field in RegardingFieldMap.FilingRegardingFields.Where(f => f != "sprk_regardingmatter"))
            columns[$"_{field}_value"] = null;
        _host.Query.Visible(CommunicationSet, source, JsonSerializer.Serialize(columns));
        AppOnlyCommunication(source);
        _host.Probe.Grant(MatterSet, matter, AccessRights.Read | AccessRights.AppendTo);

        var response = await _host.SendAsync(Request(HttpMethod.Post, "/api/communications/send",
            SendBody(type: "Message", threadId: thread, inheritFrom: source)));

        response.StatusCode.Should().Be(HttpStatusCode.Forbidden);
        await ShouldCarryReasonCode(response, CommunicationRecordAuthorizationFilter.SendDenyReasonCode);
        AssertNothingSent();
    }

    /// <summary>
    /// A reply takes every record its source is filed under. An IP right or an IP family is a record the send cannot address (until
    /// #4023), so a source filed under one is refused with the send's one 403 before anything is sent, a Message and an email alike,
    /// also when the source is filed under a matter the caller may use as well. The control: the matter alone is sent.
    /// </summary>
    [Theory]
    [InlineData("sprk_regardingipfamily", false, "Message", HttpStatusCode.Forbidden)]
    [InlineData("sprk_regardingipright", false, "Message", HttpStatusCode.Forbidden)]
    [InlineData("sprk_regardingipfamily", true, "Message", HttpStatusCode.Forbidden)]
    [InlineData("sprk_regardingipright", true, "Message", HttpStatusCode.Forbidden)]
    [InlineData("sprk_regardingipfamily", false, "Email", HttpStatusCode.Forbidden)]
    [InlineData("sprk_regardingipright", false, "Email", HttpStatusCode.Forbidden)]
    [InlineData(null, true, "Message", HttpStatusCode.OK)]
    [InlineData(null, true, "Email", HttpStatusCode.OK)]
    public async Task Send_InheritingFromACommunicationFiledUnderAnIpRecord_Is403_AndUnderAMatterOnly_IsSent(
        string? ipColumn, bool underAMatter, string type, HttpStatusCode expected)
    {
        var source = Guid.NewGuid();
        var matter = Guid.NewGuid();
        VisibleCommunication(source, regardingMatter: underAMatter ? matter : null, alsoReturned: ipColumn is null
            ? null
            : new Dictionary<string, object?> { [$"_{ipColumn}_value"] = Guid.NewGuid().ToString() });
        AppOnlyCommunication(source);
        _host.Probe.Grant(MatterSet, matter, AccessRights.Read | AccessRights.AppendTo);

        var response = await _host.SendAsync(Request(HttpMethod.Post, "/api/communications/send",
            SendBody(type: type, inheritFrom: source)));

        if (expected == HttpStatusCode.OK && type == "Email")
        {
            response.StatusCode.Should().Be(expected, await response.Content.ReadAsStringAsync());
            _host.EmailSender.Sent.Should().ContainSingle();
            return;
        }

        await ShouldAnswerTheSend(response, expected);
        if (expected == HttpStatusCode.Forbidden)
        {
            var unknown = await _host.SendAsync(Request(HttpMethod.Post, "/api/communications/send",
                SendBody(type: type, inheritFrom: Guid.NewGuid())));
            (await NormalizedBodyAsync(response)).Should().Be(await NormalizedBodyAsync(unknown), "the refusal names nothing");
        }
    }

    /// <summary>An IP lookup of the source that was not returned, or holds no id, is unknown: refused, never read as "not filed".</summary>
    [Theory]
    [InlineData("sprk_regardingipfamily", false)]
    [InlineData("sprk_regardingipright", false)]
    [InlineData("sprk_regardingipfamily", true)]
    [InlineData("sprk_regardingipright", true)]
    public async Task Send_InheritingFromACommunicationWhoseIpLookupIsUnreadable_Is403_AndNothingIsSent(string column, bool returned)
    {
        var source = Guid.NewGuid();
        VisibleCommunication(
            source,
            alsoReturned: returned ? new Dictionary<string, object?> { [$"_{column}_value"] = "not-an-id" } : null,
            notReturned: returned ? null : column);
        AppOnlyCommunication(source);

        var response = await _host.SendAsync(Request(HttpMethod.Post, "/api/communications/send",
            SendBody(type: "Message", inheritFrom: source)));

        await ShouldAnswerTheSend(response, HttpStatusCode.Forbidden);
    }

    [Fact]
    public async Task Send_InheritingFromACommunication_ReadsEveryRegardingColumn()
    {
        var thread = Guid.NewGuid();
        var source = Guid.NewGuid();
        VisibleThreadAnchoredTo(thread);
        VisibleCommunication(source);
        AppOnlyCommunication(source);

        await _host.SendAsync(Request(HttpMethod.Post, "/api/communications/send",
            SendBody(type: "Message", threadId: thread, inheritFrom: source)));

        var read = _host.Query.Calls.Where(c => c.Set == CommunicationSet && (c.OData ?? string.Empty).Contains("_sprk_regarding")).ToList();
        read.Should().NotBeEmpty();
        var select = read[0].OData!.Split("$select=")[1].Split('&')[0].Split(',');
        select.Should().Contain(RegardingFieldMap.All.Select(x => $"_{x.RegardingField}_value"));
        select.Should().Contain(["_sprk_regardingipright_value", "_sprk_regardingipfamily_value"]);
    }

    [Fact]
    public async Task Send_IntoAThreadWithNoRegarding_AddsNoTarget_AndIsSent()
    {
        var thread = Guid.NewGuid();
        VisibleThreadAnchoredTo(thread); // no typed regarding lookup populated

        var response = await _host.SendAsync(Request(HttpMethod.Post, "/api/communications/send",
            SendBody(type: "Message", threadId: thread)));

        response.StatusCode.Should().Be(HttpStatusCode.OK, await response.Content.ReadAsStringAsync());
        _host.Probe.Calls.Should().BeEmpty("a thread with no regarding adds no AppendTo target");
        _host.MessageSender.Sent.Should().ContainSingle();
    }

    [Fact]
    public async Task Send_IntoAThreadWithTwoRegardingLookups_ChecksTheOneTheSendFilesUnder_ThePriorityOrderAnchor()
    {
        var thread = Guid.NewGuid();
        var matter = Guid.NewGuid();
        var invoice = Guid.NewGuid();
        // ADR-024 priority: matter before invoice. The send files under the matter, so that is the record checked.
        VisibleThreadAnchoredTo(thread, ("sprk_regardinginvoice", invoice), ("sprk_regardingmatter", matter));
        _host.Probe.Grant(MatterSet, matter, AccessRights.Read | AccessRights.AppendTo);
        _host.Probe.Grant("sprk_invoices", invoice, AccessRights.Read); // no AppendTo on the invoice: irrelevant

        var response = await _host.SendAsync(Request(HttpMethod.Post, "/api/communications/send",
            SendBody(type: "Message", threadId: thread)));

        response.StatusCode.Should().Be(HttpStatusCode.OK, await response.Content.ReadAsStringAsync());
        _host.Probe.Calls.Should().Contain($"rights {MatterSet}({matter})")
            .And.NotContain($"rights sprk_invoices({invoice})");
    }

    // Fix round 4 (K3): an EMPTY associations array (not just null) is "no association": the send files under the thread's record,
    // so that record is checked.
    [Fact]
    public async Task Send_IntoARecordThreadWithAnEmptyAssociationsArray_StillChecksTheThreadsRecord_Is403WithoutAppendTo()
    {
        var thread = Guid.NewGuid();
        var matter = Guid.NewGuid();
        VisibleThreadAnchoredTo(thread, ("sprk_regardingmatter", matter));
        _host.Probe.Grant(MatterSet, matter, AccessRights.Read); // may read the matter, may not file against it

        var response = await _host.SendAsync(Request(HttpMethod.Post, "/api/communications/send",
            SendBody(type: "Message", threadId: thread, emptyAssociations: true)));

        response.StatusCode.Should().Be(HttpStatusCode.Forbidden);
        await ShouldCarryReasonCode(response, CommunicationRecordAuthorizationFilter.SendDenyReasonCode);
        _host.Probe.Calls.Should().Contain($"rights {MatterSet}({matter})");
        AssertNothingSent();
    }

    [Fact]
    public async Task Send_IntoARecordThreadWithAnEmptyAssociationsArray_AndAppendToOnItsRecord_IsSent()
    {
        var thread = Guid.NewGuid();
        var matter = Guid.NewGuid();
        VisibleThreadAnchoredTo(thread, ("sprk_regardingmatter", matter));
        _host.Probe.Grant(MatterSet, matter, AccessRights.Read | AccessRights.AppendTo);

        var response = await _host.SendAsync(Request(HttpMethod.Post, "/api/communications/send",
            SendBody(type: "Message", threadId: thread, emptyAssociations: true)));

        response.StatusCode.Should().Be(HttpStatusCode.OK, await response.Content.ReadAsStringAsync());
        _host.Probe.Calls.Should().Contain($"rights {MatterSet}({matter})");
        _host.MessageSender.Sent.Should().ContainSingle();
    }

    // A send into a conversation is checked against the record the conversation is filed under, whether or not it names a record of
    // its own. An email needs AppendTo on both records, and Read on neither.

    [Theory]
    [InlineData(AccessRights.AppendTo, HttpStatusCode.OK)]
    [InlineData(AccessRights.Read, HttpStatusCode.Forbidden)]
    [InlineData(AccessRights.None, HttpStatusCode.Forbidden)]
    public async Task Send_AnEmailIntoARecordThreadWithAnAssociationOfItsOwn_NeedsAppendToOnTheThreadsRecordToo(
        AccessRights onTheThreadsRecord, HttpStatusCode expected)
    {
        var thread = Guid.NewGuid();
        var threadMatter = Guid.NewGuid();
        var ownMatter = Guid.NewGuid();
        VisibleThreadAnchoredTo(thread, ("sprk_regardingmatter", threadMatter));
        _host.Probe.Grant(MatterSet, ownMatter, AccessRights.AppendTo);
        _host.Probe.Grant(MatterSet, threadMatter, onTheThreadsRecord);

        var response = await _host.SendAsync(Request(HttpMethod.Post, "/api/communications/send",
            SendBody(type: "Email", threadId: thread, association: ("sprk_matter", ownMatter))));

        response.StatusCode.Should().Be(expected, await response.Content.ReadAsStringAsync());
        _host.Probe.Calls.Should().Contain($"rights {MatterSet}({ownMatter})").And.Contain($"rights {MatterSet}({threadMatter})");
        if (expected == HttpStatusCode.Forbidden)
        {
            await ShouldCarryReasonCode(response, CommunicationRecordAuthorizationFilter.SendDenyReasonCode);
            AssertNothingSent();
        }
    }

    [Fact]
    public async Task Send_AnEmailIntoARecordThreadThatNamesTheThreadsOwnRecord_AsksThatRecordOnce_AndIsSent()
    {
        var thread = Guid.NewGuid();
        var matter = Guid.NewGuid();
        VisibleThreadAnchoredTo(thread, ("sprk_regardingmatter", matter));
        _host.Probe.Grant(MatterSet, matter, AccessRights.AppendTo);

        var response = await _host.SendAsync(Request(HttpMethod.Post, "/api/communications/send",
            SendBody(type: "Email", threadId: thread, association: ("sprk_matter", matter))));

        response.StatusCode.Should().Be(HttpStatusCode.OK, await response.Content.ReadAsStringAsync());
        _host.Probe.Calls.Should().ContainSingle(c => c == $"rights {MatterSet}({matter})");
    }

    [Fact]
    public async Task Send_AnEmailWithAnAssociation_IntoAThreadWithNoRegarding_AsksOnlyTheAssociation_AndIsSent()
    {
        var thread = Guid.NewGuid();
        var ownMatter = Guid.NewGuid();
        VisibleThreadAnchoredTo(thread); // filed under nothing
        _host.Probe.Grant(MatterSet, ownMatter, AccessRights.AppendTo);

        var response = await _host.SendAsync(Request(HttpMethod.Post, "/api/communications/send",
            SendBody(type: "Email", threadId: thread, association: ("sprk_matter", ownMatter))));

        response.StatusCode.Should().Be(HttpStatusCode.OK, await response.Content.ReadAsStringAsync());
        _host.Probe.Calls.Should().Equal($"rights {MatterSet}({ownMatter})");
    }

    [Fact]
    public async Task Send_AnEmailWithoutAnAssociation_IntoARecordThreadWithoutAppendToOnItsRecord_Is403_AndNothingIsSent()
    {
        var thread = Guid.NewGuid();
        var matter = Guid.NewGuid();
        VisibleThreadAnchoredTo(thread, ("sprk_regardingmatter", matter));
        _host.Probe.Grant(MatterSet, matter, AccessRights.Read);

        var response = await _host.SendAsync(Request(HttpMethod.Post, "/api/communications/send",
            SendBody(type: "Email", threadId: thread)));

        response.StatusCode.Should().Be(HttpStatusCode.Forbidden);
        await ShouldCarryReasonCode(response, CommunicationRecordAuthorizationFilter.SendDenyReasonCode);
        AssertNothingSent();
    }

    /// <summary>
    /// #4319: a Message joins the thread even when it names an association of its own, so the thread's record is always checked. The
    /// new-conversation window sends the thread together with the record it was created on (the first two cases).
    /// </summary>
    [Theory]
    [InlineData(true, AccessRights.AppendTo, HttpStatusCode.Forbidden)]
    [InlineData(true, AccessRights.Read | AccessRights.AppendTo, HttpStatusCode.OK)]
    [InlineData(false, AccessRights.AppendTo, HttpStatusCode.Forbidden)]
    [InlineData(false, AccessRights.Read, HttpStatusCode.Forbidden)]
    [InlineData(false, AccessRights.Read | AccessRights.AppendTo, HttpStatusCode.OK)]
    public async Task Send_AMessageIntoARecordThreadWithAnAssociation_NeedsReadAndAppendToOnTheThreadsRecord(
        bool associatedToTheThreadsRecord, AccessRights onTheThreadsRecord, HttpStatusCode expected)
    {
        var thread = Guid.NewGuid();
        var threadMatter = Guid.NewGuid();
        var associated = associatedToTheThreadsRecord ? threadMatter : Guid.NewGuid();
        VisibleThreadAnchoredTo(thread, ("sprk_regardingmatter", threadMatter));
        _host.Probe.Grant(MatterSet, associated, ReadAndAppendTo);
        _host.Probe.Grant(MatterSet, threadMatter, onTheThreadsRecord);

        var response = await _host.SendAsync(Request(HttpMethod.Post, "/api/communications/send",
            SendBody(type: "Message", threadId: thread, association: ("sprk_matter", associated))));

        response.StatusCode.Should().Be(expected, await response.Content.ReadAsStringAsync());
        if (expected == HttpStatusCode.Forbidden)
        {
            await ShouldCarryReasonCode(response, CommunicationRecordAuthorizationFilter.SendDenyReasonCode);
            AssertNothingSent();
        }
    }

    // ── #4641: a Message that names no thread is read through the records it is filed under ──────────────────────────────────

    private const AccessRights ReadAndAppendTo = AccessRights.Read | AccessRights.AppendTo;

    [Theory]
    [InlineData(AccessRights.AppendTo, HttpStatusCode.Forbidden)]
    [InlineData(AccessRights.Read, HttpStatusCode.Forbidden)]
    [InlineData(ReadAndAppendTo, HttpStatusCode.OK)]
    public async Task Send_AMessageNamingARecordAndNoThread_NeedsReadAndAppendToOnIt(AccessRights held, HttpStatusCode expected)
    {
        var matter = Guid.NewGuid();
        _host.Probe.Grant(MatterSet, matter, held);

        var response = await SendMessageRegarding(matter);

        await ShouldAnswerTheSend(response, expected);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Send_AMessageNamingTwoRecords_NeedsReadOnBoth_InEitherOrder(bool unreadableFirst)
    {
        var (readable, unreadable) = (Guid.NewGuid(), Guid.NewGuid());
        _host.Probe.Grant(MatterSet, readable, ReadAndAppendTo);
        _host.Probe.Grant(MatterSet, unreadable, AccessRights.AppendTo);

        var response = await SendMessageRegarding(unreadableFirst ? [unreadable, readable] : [readable, unreadable]);

        await ShouldAnswerTheSend(response, HttpStatusCode.Forbidden);
        (await response.Content.ReadAsStringAsync()).Should().NotContain(unreadable.ToString()).And.NotContain(readable.ToString());
    }

    [Theory]
    [InlineData(AccessRights.AppendTo, HttpStatusCode.Forbidden)]
    [InlineData(AccessRights.Read, HttpStatusCode.Forbidden)]
    [InlineData(ReadAndAppendTo, HttpStatusCode.OK)]
    public async Task Send_AMessageInheritingARecordAndNamingNoThread_NeedsReadAndAppendToOnIt_AndTheRefusalNamesNothing(
        AccessRights held, HttpStatusCode expected)
    {
        var source = Guid.NewGuid();
        var inherited = Guid.NewGuid();
        VisibleCommunication(source, regardingMatter: inherited);
        AppOnlyCommunication(source);
        _host.Probe.Grant(MatterSet, inherited, held);

        var response = await _host.SendAsync(Request(HttpMethod.Post, "/api/communications/send",
            SendBody(type: "Message", inheritFrom: source)));

        await ShouldAnswerTheSend(response, expected);
        if (expected == HttpStatusCode.Forbidden)
        {
            var named = Guid.NewGuid();
            _host.Probe.Grant(MatterSet, named, held);
            (await NormalizedBodyAsync(response)).Should().Be(
                await NormalizedBodyAsync(await SendMessageRegarding(named)), "one 403 for a named and an inherited record");
        }
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Send_AMessageWhoseRecordRightsAreNotAnswered_Is503TryAgain_AndNothingIsSent(bool throws)
    {
        var matter = Guid.NewGuid();
        _host.Probe.Grant(MatterSet, matter, ReadAndAppendTo);
        if (throws)
            _host.Probe.ThrowOnEveryCall = new HttpRequestException("RetrievePrincipalAccess faulted");
        else
            _host.Probe.DoNotAnswer(matter);

        var response = await SendMessageRegarding(matter);

        await ShouldBeTheAccessCheckUnavailable(response, matter);
        AssertNothingSent();
    }

    /// <summary>A missing right decides, whichever record was not answered; an unanswered one never lets the others through.</summary>
    [Theory]
    [InlineData(true, false, HttpStatusCode.Forbidden)]
    [InlineData(false, false, HttpStatusCode.Forbidden)]
    [InlineData(true, true, HttpStatusCode.ServiceUnavailable)]
    [InlineData(false, true, HttpStatusCode.ServiceUnavailable)]
    public async Task Send_AMessageNamingTwoRecords_OneOfThemNotAnswered_IsNeverSent(bool unansweredFirst, bool otherHeld, HttpStatusCode expected)
    {
        var (unanswered, other) = (Guid.NewGuid(), Guid.NewGuid());
        _host.Probe.DoNotAnswer(unanswered);
        _host.Probe.Grant(MatterSet, other, otherHeld ? ReadAndAppendTo : AccessRights.AppendTo);

        var response = await SendMessageRegarding(unansweredFirst ? [unanswered, other] : [other, unanswered]);

        response.StatusCode.Should().Be(expected, await response.Content.ReadAsStringAsync());
        AssertNothingSent();
    }

    /// <summary>A Message filed under an invoice is filed under the invoice's matter too, so the matter is asked like the invoice.</summary>
    [Theory]
    [InlineData(AccessRights.None, HttpStatusCode.Forbidden)]
    [InlineData(AccessRights.AppendTo, HttpStatusCode.Forbidden)]
    [InlineData(AccessRights.Read, HttpStatusCode.Forbidden)]
    [InlineData(ReadAndAppendTo, HttpStatusCode.OK)]
    public async Task Send_AMessageNamingARecordThatBelongsToAMatter_NeedsReadAndAppendToOnTheMatterToo(
        AccessRights heldOnTheMatter, HttpStatusCode expected)
    {
        var (invoice, matter) = InvoiceOfAMatter();
        _host.Probe.Grant(MatterSet, matter, heldOnTheMatter);

        var response = await SendMessageNaming(("sprk_invoice", invoice));

        await ShouldAnswerTheSend(response, expected);
        (await response.Content.ReadAsStringAsync()).Should().NotContain(matter.ToString());
    }

    [Theory]
    [InlineData("the matter's rights")]
    [InlineData("which matter it is")]
    public async Task Send_AMessageWhoseMatterCannotBeChecked_Is503TryAgain_AndNothingIsSent(string unanswered)
    {
        var (invoice, matter) = InvoiceOfAMatter();
        _host.Probe.Grant(MatterSet, matter, ReadAndAppendTo);
        if (unanswered == "the matter's rights")
            _host.Probe.DoNotAnswer(matter);
        else
            _host.CoreRecords.Fault = new TimeoutException("Dataverse did not answer");

        var response = await SendMessageNaming(("sprk_invoice", invoice));

        response.StatusCode.Should().Be(HttpStatusCode.ServiceUnavailable);
        (await response.Content.ReadAsStringAsync()).Should().Contain(CommunicationRecordAuthorizationFilter.AccessCheckUnavailableCode);
        AssertNothingSent();
    }

    /// <summary>An invoice the caller may not use is refused before its matter is looked up, as one that does not exist is.</summary>
    [Fact]
    public async Task Send_AMessageNamingARecordTheCallerMayNotUse_IsRefusedWithoutLookingUpItsMatter_LikeAnUnknownOne()
    {
        var (invoice, matter) = InvoiceOfAMatter();
        _host.Probe.Grant(InvoiceSet, invoice, AccessRights.AppendTo);
        _host.Probe.Grant(MatterSet, matter, ReadAndAppendTo);

        var denied = await SendMessageNaming(("sprk_invoice", invoice));
        var unknown = await SendMessageNaming(("sprk_invoice", Guid.NewGuid()));

        await ShouldAnswerTheSend(denied, HttpStatusCode.Forbidden);
        (await NormalizedBodyAsync(unknown)).Should().Be(await NormalizedBodyAsync(denied));
        _host.CoreRecords.Reads.Should().BeEmpty();
    }

    // ── A record under an IP family or right belongs to the family, which is a core record like a matter (uac-r2, 2026-12-25) ──────

    private const string FamilySet = "sprk_ipfamilies";

    /// <summary>
    /// A Message about a Task or an analysis under a family or a right is filed under the family too, so its sender needs Read and AppendTo
    /// on the family, as on the matter of a Task under a matter (the last rows).
    /// </summary>
    [Theory]
    [InlineData("sprk_event", "family", ReadAndAppendTo, HttpStatusCode.OK)]
    [InlineData("sprk_event", "family", AccessRights.Read, HttpStatusCode.Forbidden)]
    [InlineData("sprk_event", "family", AccessRights.AppendTo, HttpStatusCode.Forbidden)]
    [InlineData("sprk_event", "family", null, HttpStatusCode.ServiceUnavailable)]
    [InlineData("sprk_event", "right", ReadAndAppendTo, HttpStatusCode.OK)]
    [InlineData("sprk_event", "right", AccessRights.Read, HttpStatusCode.Forbidden)]
    [InlineData("sprk_event", "right", AccessRights.AppendTo, HttpStatusCode.Forbidden)]
    [InlineData("sprk_event", "right", null, HttpStatusCode.ServiceUnavailable)]
    [InlineData("sprk_analysis", "family", ReadAndAppendTo, HttpStatusCode.OK)]
    [InlineData("sprk_analysis", "family", AccessRights.Read, HttpStatusCode.Forbidden)]
    [InlineData("sprk_analysis", "family", AccessRights.AppendTo, HttpStatusCode.Forbidden)]
    [InlineData("sprk_analysis", "family", null, HttpStatusCode.ServiceUnavailable)]
    [InlineData("sprk_event", "matter", ReadAndAppendTo, HttpStatusCode.OK)]
    [InlineData("sprk_event", "matter", AccessRights.Read, HttpStatusCode.Forbidden)]
    [InlineData("sprk_event", "matter", AccessRights.AppendTo, HttpStatusCode.Forbidden)]
    [InlineData("sprk_event", "matter", null, HttpStatusCode.ServiceUnavailable)]
    public async Task Send_AMessageAboutARecordOfAFamily_NeedsReadAndAppendToOnTheFamily_AsOnAMatter(
        string table, string under, AccessRights? held, HttpStatusCode expected)
    {
        var (record, coreSet, core) = ARecordUnder(table, under);
        if (held is { } rights)
            _host.Probe.Grant(coreSet, core, rights);
        else
            _host.Probe.DoNotAnswer(core);

        var response = await SendMessageNaming((table, record));

        if (expected == HttpStatusCode.ServiceUnavailable)
        {
            await ShouldBeTheAccessCheckUnavailable(response, core);
            AssertNothingSent();
            return;
        }

        await ShouldAnswerTheSend(response, expected);
        _host.Probe.Calls.Should().ContainSingle(c => c == $"rights {coreSet}({core})");
        (await response.Content.ReadAsStringAsync()).Should().NotContain(core.ToString());
        _host.Shares.Verify(
            s => s.GetPrincipalRightsOrUnknownAsync(It.IsAny<Guid>(), It.IsAny<string>(), It.IsAny<Guid>(), It.IsAny<CancellationToken>()),
            Times.Never, "the route has checked every record the Message is filed under");
    }

    /// <summary>A Task of a matter and of a family: the sender needs both rights on both.</summary>
    [Theory]
    [InlineData(ReadAndAppendTo, ReadAndAppendTo, HttpStatusCode.OK)]
    [InlineData(ReadAndAppendTo, AccessRights.AppendTo, HttpStatusCode.Forbidden)]
    [InlineData(AccessRights.AppendTo, ReadAndAppendTo, HttpStatusCode.Forbidden)]
    public async Task Send_AMessageAboutATaskOfAMatterAndAFamily_NeedsBoth(
        AccessRights onTheMatter, AccessRights onTheFamily, HttpStatusCode expected)
    {
        var (task, _, family) = ARecordUnder("sprk_event", "family");
        var matter = _host.CoreRecords.MatterOf[task] = Guid.NewGuid();
        _host.Probe.Grant(MatterSet, matter, onTheMatter);
        _host.Probe.Grant(FamilySet, family, onTheFamily);

        var response = await SendMessageNaming(("sprk_event", task));

        await ShouldAnswerTheSend(response, expected);
        if (expected == HttpStatusCode.OK)
            _host.Probe.Calls.Should().Contain([$"rights {MatterSet}({matter})", $"rights {FamilySet}({family})"]);
    }

    /// <summary>
    /// A Message into the conversation of a Task whose sender does not read the Task's family, right's family or matter is itself asked
    /// about: read, it is sent; not read, it is taken back with the 403; not answered, it is taken back and may be tried again.
    /// </summary>
    [Theory]
    [InlineData("family", AccessRights.Read, HttpStatusCode.OK)]
    [InlineData("family", AccessRights.None, HttpStatusCode.Forbidden)]
    [InlineData("family", null, HttpStatusCode.ServiceUnavailable)]
    [InlineData("right", AccessRights.Read, HttpStatusCode.OK)]
    [InlineData("right", AccessRights.None, HttpStatusCode.Forbidden)]
    [InlineData("right", null, HttpStatusCode.ServiceUnavailable)]
    [InlineData("matter", AccessRights.Read, HttpStatusCode.OK)]
    [InlineData("matter", AccessRights.None, HttpStatusCode.Forbidden)]
    [InlineData("matter", null, HttpStatusCode.ServiceUnavailable)]
    public async Task Send_AMessageIntoAThreadOnATaskOfAFamily_WhoseSenderDoesNotReadTheFamily_IsAskedAbout_AsOnAMatter(
        string under, AccessRights? onTheMessage, HttpStatusCode expected)
    {
        var (thread, message) = (Guid.NewGuid(), Guid.NewGuid());
        var (task, coreSet, core) = ARecordUnder("sprk_event", under);
        VisibleThreadAnchoredTo(thread, ("sprk_regardingevent", task));
        TheMessageIs(message);
        SenderHolds(coreSet, core, AccessRights.None);
        SenderHolds("sprk_communications", message, onTheMessage);

        var response = await SendInto(thread);

        var body = await response.Content.ReadAsStringAsync();
        response.StatusCode.Should().Be(expected, body);
        VerifyTheSendersRightsWereAsked(coreSet, core, Times.Once());
        body.Should().NotContain(core.ToString()).And.NotContain(task.ToString());
        if (expected != HttpStatusCode.OK)
        {
            body.Should().Contain(expected == HttpStatusCode.Forbidden
                ? CommunicationRecordAuthorizationFilter.SendDenyReasonCode
                : Sprk.Bff.Api.Services.Communication.CommunicationService.MessageNotSavedCode);
        }

        _host.Entities.Verify(
            e => e.DeleteAsync("sprk_communication", message, It.IsAny<CancellationToken>()),
            expected == HttpStatusCode.OK ? Times.Never() : Times.Once());
    }

    /// <summary>A sender who reads the family reads the Message: nothing more is asked.</summary>
    [Fact]
    public async Task Send_AMessageIntoAThreadOnATaskOfAFamily_WhoseSenderReadsTheFamily_AsksNothingAboutTheMessage()
    {
        var (thread, message) = (Guid.NewGuid(), Guid.NewGuid());
        var (task, _, family) = ARecordUnder("sprk_event", "family");
        VisibleThreadAnchoredTo(thread, ("sprk_regardingevent", task));
        TheMessageIs(message);
        SenderHolds(FamilySet, family, AccessRights.Read);
        SenderHolds("sprk_communications", message, AccessRights.None);

        await ShouldAnswerTheSend(await SendInto(thread), HttpStatusCode.OK);

        VerifyTheSendersRightsWereAsked("sprk_communications", message, Times.Never());
    }

    /// <summary>A Task or an analysis its sender may use, and the core record it belongs to.</summary>
    private (Guid Record, string CoreSet, Guid Core) ARecordUnder(string table, string under)
    {
        var (record, core) = (Guid.NewGuid(), Guid.NewGuid());
        (under == "matter" ? _host.CoreRecords.MatterOf : _host.CoreRecords.IpFamilyOf)[record] = core;
        if (under == "right")
            _host.CoreRecords.IpRightOf[record] = Guid.NewGuid();
        _host.Probe.Grant(table == "sprk_event" ? "sprk_events" : "sprk_analysises", record, ReadAndAppendTo);
        return (record, under == "matter" ? MatterSet : FamilySet, core);
    }

    // ── #4654: a Message into a conversation on an invoice is filed under the invoice's matter too, which its sender need not hold ──

    /// <summary>A member of the invoice without its matter may reply, as long as they can read the filed Message.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)] // as the new-conversation window sends it: with the conversation's own record
    public async Task Send_AMessageIntoAThreadOnAnInvoice_WhoseSenderDoesNotReadTheMatterButReadsTheMessage_IsSent(bool namesTheThreadsRecord)
    {
        var (thread, invoice, matter, message) = AThreadOnAnInvoiceOfAMatter();
        SenderHolds("sprk_matters", matter, AccessRights.None);
        SenderHolds("sprk_communications", message, AccessRights.Read);

        var response = await SendInto(thread, namesTheThreadsRecord ? ("sprk_invoice", invoice) : null);

        await ShouldAnswerTheSend(response, HttpStatusCode.OK);
        VerifyTheSendersRightsWereAsked("sprk_communications", message, Times.Once());
        _host.Entities.Verify(e => e.DeleteAsync(It.IsAny<string>(), It.IsAny<Guid>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    /// <summary>A sender who cannot read the filed Message, or for whom that is not answered: nothing of the send is left.</summary>
    [Theory]
    [InlineData(AccessRights.None, AccessRights.None, HttpStatusCode.Forbidden)]
    [InlineData(AccessRights.AppendTo, AccessRights.None, HttpStatusCode.Forbidden)]
    [InlineData(AccessRights.None, null, HttpStatusCode.ServiceUnavailable)]
    [InlineData(null, AccessRights.None, HttpStatusCode.ServiceUnavailable)] // the matter was not answered: a retry can succeed
    [InlineData(null, null, HttpStatusCode.ServiceUnavailable)]
    public async Task Send_AMessageIntoAThreadOnAnInvoice_WhoseSenderCannotReadTheMessage_IsTakenBack_AndNamesNoRecord(
        AccessRights? onTheMatter, AccessRights? onTheMessage, HttpStatusCode expected)
    {
        var (thread, invoice, matter, message) = AThreadOnAnInvoiceOfAMatter();
        SenderHolds("sprk_matters", matter, onTheMatter);
        SenderHolds("sprk_communications", message, onTheMessage);

        var response = await SendInto(thread);

        var body = await response.Content.ReadAsStringAsync();
        response.StatusCode.Should().Be(expected, body);
        body.Should().Contain(expected == HttpStatusCode.Forbidden
            ? CommunicationRecordAuthorizationFilter.SendDenyReasonCode
            : Sprk.Bff.Api.Services.Communication.CommunicationService.MessageNotSavedCode);
        body.Should().NotContain(matter.ToString()).And.NotContain(invoice.ToString()).And.NotContain(message.ToString());
        _host.Entities.Verify(e => e.DeleteAsync("sprk_communication", message, It.IsAny<CancellationToken>()), Times.Once);
        _host.Entities.Verify(
            e => e.CreateAsync(It.Is<DataverseEntity>(x => x.LogicalName != "sprk_communication"), It.IsAny<CancellationToken>()),
            Times.Never, "no participant row or notification is written for a Message that is taken back");
        _host.Rung.Evaluations.Should().Be(0);
        _host.SubmittedJobs.Should().BeEmpty();
    }

    /// <summary>The Message is asked about after its join, which is what shares it with the conversation's readers.</summary>
    [Fact]
    public async Task Send_AMessageIntoAThreadOnAnInvoice_IsAskedAboutAfterItJoinedTheThread()
    {
        var (thread, _, matter, message) = AThreadOnAnInvoiceOfAMatter();
        SenderHolds("sprk_matters", matter, AccessRights.None);
        var joined = false;
        _host.Entities
            .Setup(e => e.UpdateAsync("sprk_communication", message,
                It.Is<Dictionary<string, object>>(f => f.ContainsKey("sprk_communicationthread")), It.IsAny<CancellationToken>()))
            .Callback(() => joined = true).Returns(Task.CompletedTask);
        _host.Shares
            .Setup(x => x.GetPrincipalRightsOrUnknownAsync(It.IsAny<Guid>(), "sprk_communications", message, It.IsAny<CancellationToken>()))
            .ReturnsAsync(() => joined ? AccessRights.Read : AccessRights.None);

        var response = await SendInto(thread);

        response.StatusCode.Should().Be(HttpStatusCode.OK, await response.Content.ReadAsStringAsync());
        VerifyTheSendersRightsWereAsked("sprk_communications", message, Times.Once());
    }

    /// <summary>A Message whose join failed was shared with nobody, so "no" may not last: the sender is told to try again.</summary>
    [Fact]
    public async Task Send_AMessageIntoAThreadOnAnInvoice_WhoseJoinFails_IsTakenBack_AndMayBeTriedAgain()
    {
        var (thread, _, matter, message) = AThreadOnAnInvoiceOfAMatter();
        SenderHolds("sprk_matters", matter, AccessRights.None);
        SenderHolds("sprk_communications", message, AccessRights.None);
        _host.Entities
            .Setup(e => e.UpdateAsync("sprk_communication", message, It.IsAny<Dictionary<string, object>>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new TimeoutException("Dataverse did not answer"));

        var response = await SendInto(thread);

        response.StatusCode.Should().Be(HttpStatusCode.ServiceUnavailable, await response.Content.ReadAsStringAsync());
        _host.Entities.Verify(e => e.DeleteAsync("sprk_communication", message, It.IsAny<CancellationToken>()), Times.Once);
    }

    /// <summary>
    /// A conversation on a contact files nothing under the contact, so a Message there that names a record its sender reads needs no
    /// further check.
    /// </summary>
    [Fact]
    public async Task Send_AMessageIntoAThreadOnAContact_NamingARecordItsSenderReads_AsksNothingAboutTheMessage()
    {
        var (thread, contact, matter, message) = (Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid());
        VisibleThreadAnchoredTo(thread, ("sprk_regardingperson", contact));
        _host.Probe.Grant("contacts", contact, ReadAndAppendTo);
        _host.Probe.Grant(MatterSet, matter, ReadAndAppendTo);
        TheMessageIs(message);
        SenderHolds("sprk_communications", message, AccessRights.None);

        var response = await SendInto(thread, ("sprk_matter", matter));

        response.StatusCode.Should().Be(HttpStatusCode.OK, await response.Content.ReadAsStringAsync());
        VerifyTheSendersRightsWereAsked("sprk_communications", message, Times.Never());
    }

    /// <summary>A Message that names a record and joins a Direct conversation its sender cannot read it in: the same 403.</summary>
    [Fact]
    public async Task Send_AMessageNamingARecord_IntoADirectThread_WhoseSenderCannotReadIt_Is403()
    {
        var (thread, matter, message) = (Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid());
        VisibleThreadAnchoredTo(thread);
        _host.Probe.Grant(MatterSet, matter, ReadAndAppendTo);
        TheMessageIs(message);
        SenderHolds("sprk_communications", message, AccessRights.None);

        var response = await SendInto(thread, ("sprk_matter", matter));

        response.StatusCode.Should().Be(HttpStatusCode.Forbidden, await response.Content.ReadAsStringAsync());
        _host.Entities.Verify(e => e.DeleteAsync("sprk_communication", message, It.IsAny<CancellationToken>()), Times.Once);
    }

    /// <summary>
    /// A new Message on an invoice of a work assignment that also copies a matter from another communication joins the matter's
    /// conversation, not the invoice's, so the work assignment is still asked about before the send (#4641).
    /// </summary>
    [Fact]
    public async Task Send_ANewMessageOnAnInvoiceOfAWorkAssignment_ThatCopiesAMatter_NeedsRightsOnTheWorkAssignment()
    {
        var (invoice, source, matter) = (Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid());
        _host.CoreRecords.WorkAssignmentOf[invoice] = Guid.NewGuid();
        _host.Probe.Grant(InvoiceSet, invoice, ReadAndAppendTo);
        _host.Probe.Grant(MatterSet, matter, ReadAndAppendTo);
        VisibleCommunication(source, regardingMatter: matter);
        AppOnlyCommunication(source);

        var response = await _host.SendAsync(Request(HttpMethod.Post, "/api/communications/send",
            SendBody(type: "Message", association: ("sprk_invoice", invoice), inheritFrom: source)));

        await ShouldAnswerTheSend(response, HttpStatusCode.Forbidden);
        AssertNothingSent();
    }

    /// <summary>A record is its table and its id: a matter with the invoice's id is still asked about.</summary>
    [Fact]
    public async Task Send_AMessageIntoAThreadOnAnInvoice_WhoseMatterHasTheSameId_IsStillCheckedForTheMatter()
    {
        var (thread, invoice, _, message) = AThreadOnAnInvoiceOfAMatter();
        _host.CoreRecords.MatterOf[invoice] = invoice;
        SenderHolds("sprk_matters", invoice, AccessRights.None);
        SenderHolds("sprk_communications", message, AccessRights.None);

        var response = await SendInto(thread, ("sprk_invoice", invoice));

        response.StatusCode.Should().Be(HttpStatusCode.Forbidden, await response.Content.ReadAsStringAsync());
        _host.Entities.Verify(e => e.DeleteAsync("sprk_communication", message, It.IsAny<CancellationToken>()), Times.Once);
    }

    /// <summary>A sender who reads the matter reads the Message: nothing is asked after the join.</summary>
    [Fact]
    public async Task Send_AMessageIntoAThreadOnAnInvoice_WhoseSenderReadsTheMatter_AsksNothingAboutTheMessage()
    {
        var (thread, _, matter, message) = AThreadOnAnInvoiceOfAMatter();
        SenderHolds("sprk_matters", matter, AccessRights.Read);
        SenderHolds("sprk_communications", message, AccessRights.None);

        var response = await SendInto(thread);

        await ShouldAnswerTheSend(response, HttpStatusCode.OK);
        VerifyTheSendersRightsWereAsked("sprk_matters", matter, Times.Once());
        VerifyTheSendersRightsWereAsked("sprk_communications", message, Times.Never());
    }

    /// <summary>A conversation on a matter has no other core record, so the route's own check of the matter is the only one.</summary>
    [Fact]
    public async Task Send_AMessageIntoAThreadOnAMatter_AsksNothingAfterTheRoutesCheck()
    {
        var (thread, matter) = (Guid.NewGuid(), Guid.NewGuid());
        VisibleThreadAnchoredTo(thread, ("sprk_regardingmatter", matter));
        _host.Probe.Grant(MatterSet, matter, ReadAndAppendTo);

        await ShouldAnswerTheSend(await SendInto(thread), HttpStatusCode.OK);

        _host.Probe.Calls.Where(c => c.Contains(matter.ToString())).Should().ContainSingle();
        _host.Shares.Verify(
            s => s.GetPrincipalRightsOrUnknownAsync(It.IsAny<Guid>(), It.IsAny<string>(), It.IsAny<Guid>(), It.IsAny<CancellationToken>()),
            Times.Never);
    }

    /// <summary>A Message that names a record besides the conversation needs Read and AppendTo on it before anything is sent.</summary>
    [Theory]
    [InlineData(AccessRights.None, HttpStatusCode.Forbidden)]
    [InlineData(AccessRights.AppendTo, HttpStatusCode.Forbidden)]
    [InlineData(AccessRights.Read, HttpStatusCode.Forbidden)]
    [InlineData(ReadAndAppendTo, HttpStatusCode.OK)]
    public async Task Send_AMessageIntoAThreadThatNamesAnotherRecord_NeedsReadAndAppendToOnItBeforeTheSend(
        AccessRights held, HttpStatusCode expected)
    {
        var (thread, threadMatter, other) = (Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid());
        VisibleThreadAnchoredTo(thread, ("sprk_regardingmatter", threadMatter));
        _host.Probe.Grant(MatterSet, threadMatter, ReadAndAppendTo);
        _host.Probe.Grant(MatterSet, other, held);

        var response = await SendInto(thread, ("sprk_matter", other));

        await ShouldAnswerTheSend(response, expected);
        if (expected == HttpStatusCode.Forbidden)
            AssertNothingSent();
    }

    /// <summary>The conversation is on another record than the one the Message names: its sender must read the filed Message.</summary>
    [Fact]
    public async Task Send_AMessageIntoAThreadOnAnotherRecordThanItNames_WhoseSenderCannotReadTheMessage_IsTakenBack()
    {
        var (thread, _, _, message) = AThreadOnAnInvoiceOfAMatter();
        var named = Guid.NewGuid();
        _host.Probe.Grant(MatterSet, named, ReadAndAppendTo);
        SenderHolds("sprk_communications", message, AccessRights.None);

        var response = await SendInto(thread, ("sprk_matter", named));

        response.StatusCode.Should().Be(HttpStatusCode.Forbidden, await response.Content.ReadAsStringAsync());
        _host.Entities.Verify(e => e.DeleteAsync("sprk_communication", message, It.IsAny<CancellationToken>()), Times.Once);
    }

    /// <summary>
    /// A new Message on an invoice that belongs to a work assignment only joins the invoice's own conversation, so the same rule holds
    /// for it as for a reply there (one on an invoice of a matter joins the matter's: #4641 above).
    /// </summary>
    [Theory]
    [InlineData(AccessRights.None, AccessRights.Read, HttpStatusCode.OK)]
    [InlineData(AccessRights.Read, AccessRights.None, HttpStatusCode.OK)]
    [InlineData(AccessRights.None, AccessRights.None, HttpStatusCode.Forbidden)]
    [InlineData(AccessRights.None, null, HttpStatusCode.ServiceUnavailable)]
    public async Task Send_ANewMessageOnAnInvoiceOfAWorkAssignment_NeedsItsSenderToReadTheMessage(
        AccessRights? onTheWorkAssignment, AccessRights? onTheMessage, HttpStatusCode expected)
    {
        var (invoice, workAssignment, message) = (Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid());
        _host.CoreRecords.WorkAssignmentOf[invoice] = workAssignment;
        _host.Probe.Grant(InvoiceSet, invoice, ReadAndAppendTo);
        TheMessageIs(message);
        _host.Entities
            .Setup(e => e.RetrieveAsync("sprk_communication", message, It.IsAny<string[]>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new DataverseEntity("sprk_communication", message)
            {
                ["sprk_regardinginvoice"] = new EntityReference("sprk_invoice", invoice),
                ["sprk_regardingworkassignment"] = new EntityReference("sprk_workassignment", workAssignment),
            });
        SenderHolds("sprk_workassignments", workAssignment, onTheWorkAssignment);
        SenderHolds("sprk_communications", message, onTheMessage);

        var response = await _host.SendAsync(Request(HttpMethod.Post, "/api/communications/send",
            SendBody(type: "Message", association: ("sprk_invoice", invoice))));

        response.StatusCode.Should().Be(expected, await response.Content.ReadAsStringAsync());
        _host.Entities.Verify(
            e => e.DeleteAsync("sprk_communication", message, It.IsAny<CancellationToken>()),
            expected == HttpStatusCode.OK ? Times.Never() : Times.Once());
        _host.Entities.Verify(
            e => e.CreateAsync(
                It.Is<DataverseEntity>(x => x.LogicalName == "sprk_communicationthread" && x.Contains("sprk_regardinginvoice")
                    && !x.Contains("sprk_regardingworkassignment")),
                It.IsAny<CancellationToken>()),
            Times.Once, "the Message joins the invoice's own conversation");
    }

    /// <summary>A derivation that is not answered fails the send before anything is stored, as it did.</summary>
    [Fact]
    public async Task Send_AMessageIntoAThreadWhoseMatterCannotBeDerived_IsNotSent()
    {
        var (thread, _, _, _) = AThreadOnAnInvoiceOfAMatter();
        _host.CoreRecords.Fault = new TimeoutException("Dataverse did not answer");

        var response = await SendInto(thread);

        response.StatusCode.Should().Be(HttpStatusCode.BadGateway);
        AssertNothingSent();
    }

    [Fact]
    public async Task Send_AnEmailIntoAThreadOnARecordThatBelongsToAMatter_AsksNothingAboutTheMatterOrTheEmail()
    {
        var (thread, _, matter, _) = AThreadOnAnInvoiceOfAMatter();

        var response = await _host.SendAsync(Request(HttpMethod.Post, "/api/communications/send",
            SendBody(type: "Email", threadId: thread)));

        response.StatusCode.Should().Be(HttpStatusCode.OK, await response.Content.ReadAsStringAsync());
        _host.Probe.Calls.Should().NotContain(c => c.Contains(matter.ToString()));
        VerifyTheSendersRightsWereAsked("sprk_matters", matter, Times.Never());
    }

    private (Guid Thread, Guid Invoice, Guid Matter, Guid Message) AThreadOnAnInvoiceOfAMatter()
    {
        var (thread, message, (invoice, matter)) = (Guid.NewGuid(), Guid.NewGuid(), InvoiceOfAMatter());
        VisibleThreadAnchoredTo(thread, ("sprk_regardinginvoice", invoice));
        TheMessageIs(message);
        return (thread, invoice, matter, message);
    }

    /// <summary>The id the Message is stored under.</summary>
    private void TheMessageIs(Guid message) =>
        _host.Entities
            .Setup(e => e.CreateAsync(It.Is<DataverseEntity>(x => x.LogicalName == "sprk_communication"), It.IsAny<CancellationToken>()))
            .ReturnsAsync(message);

    /// <summary>What Dataverse answers about the sender's rights on one record; <c>null</c> is "not answered".</summary>
    private void SenderHolds(string entitySet, Guid record, AccessRights? rights) =>
        _host.Shares
            .Setup(s => s.GetPrincipalRightsOrUnknownAsync(It.IsAny<Guid>(), entitySet, record, It.IsAny<CancellationToken>()))
            .ReturnsAsync(rights);

    private void VerifyTheSendersRightsWereAsked(string entitySet, Guid record, Times times) =>
        _host.Shares.Verify(
            s => s.GetPrincipalRightsOrUnknownAsync(It.IsAny<Guid>(), entitySet, record, It.IsAny<CancellationToken>()), times);

    private Task<HttpResponseMessage> SendInto(Guid thread, (string Type, Guid Id)? association = null) =>
        _host.SendAsync(Request(HttpMethod.Post, "/api/communications/send",
            SendBody(type: "Message", threadId: thread, association: association)));

    /// <summary>Unchanged by #4641: an email names an invoice with AppendTo on the invoice alone.</summary>
    [Fact]
    public async Task Send_AnEmailNamingARecordThatBelongsToAMatter_AsksNothingAboutTheMatter()
    {
        var (invoice, matter) = InvoiceOfAMatter();
        _host.Probe.Grant(InvoiceSet, invoice, AccessRights.AppendTo);

        var response = await _host.SendAsync(Request(HttpMethod.Post, "/api/communications/send", SendBody(association: ("sprk_invoice", invoice))));

        response.StatusCode.Should().Be(HttpStatusCode.OK, await response.Content.ReadAsStringAsync());
        _host.Probe.Calls.Should().NotContain(c => c.Contains(matter.ToString()));
    }

    private const string InvoiceSet = "sprk_invoices";

    private (Guid Invoice, Guid Matter) InvoiceOfAMatter()
    {
        var (invoice, matter) = (Guid.NewGuid(), Guid.NewGuid());
        _host.CoreRecords.MatterOf[invoice] = matter;
        _host.Probe.Grant(InvoiceSet, invoice, ReadAndAppendTo);
        return (invoice, matter);
    }

    /// <summary>Unchanged by #4641: a Message with no record asks nothing, and an email needs AppendTo only.</summary>
    [Fact]
    public async Task Send_AMessageWithNoRecordAndNoThread_AsksNoRights()
    {
        var response = await _host.SendAsync(Request(HttpMethod.Post, "/api/communications/send", SendBody(type: "Message")));

        response.StatusCode.Should().NotBe(HttpStatusCode.Forbidden);
        (await response.Content.ReadAsStringAsync()).Should().NotContain(CommunicationRecordAuthorizationFilter.AccessCheckUnavailableCode);
        _host.Probe.Calls.Should().BeEmpty();
    }

    [Theory]
    [InlineData("/api/communications/send")]
    [InlineData("/api/communications/send-bulk")]
    public async Task Send_AnEmailNamingARecordItsSenderCannotRead_IsSentWithAppendToAlone(string route)
    {
        var matter = Guid.NewGuid();
        _host.Probe.Grant(MatterSet, matter, AccessRights.AppendTo);

        var response = await _host.SendAsync(Request(HttpMethod.Post, route,
            route.EndsWith("bulk", StringComparison.Ordinal)
                ? BulkBody(association: ("sprk_matter", matter))
                : SendBody(association: ("sprk_matter", matter))));

        response.StatusCode.Should().Be(HttpStatusCode.OK, await response.Content.ReadAsStringAsync());
        _host.EmailSender.Sent.Should().NotBeEmpty();
    }

    private Task<HttpResponseMessage> SendMessageRegarding(params Guid[] matters) =>
        SendMessageNaming(matters.Select(id => ("sprk_matter", id)).ToArray());

    private Task<HttpResponseMessage> SendMessageNaming(params (string Type, Guid Id)[] records)
    {
        var body = System.Text.Json.Nodes.JsonNode.Parse(JsonSerializer.Serialize(SendBody(type: "Message")))!.AsObject();
        body["associations"] = JsonSerializer.SerializeToNode(records.Select(r => new { entityType = r.Type, entityId = r.Id }));
        return _host.SendAsync(Request(HttpMethod.Post, "/api/communications/send", body));
    }

    /// <summary>#4504: the route answers a Message before its enrichment and notification, which it queues with ids and flags only.</summary>
    [Fact]
    public async Task Send_AMessage_QueuesTheWorkAfterTheSend_WithNoTextOrAddressInTheJob()
    {
        var matter = Guid.NewGuid();
        _host.Probe.Grant(MatterSet, matter, ReadAndAppendTo);

        var response = await SendMessageRegarding(matter);

        await ShouldAnswerTheSend(response, HttpStatusCode.OK);
        var job = _host.SubmittedJobs.Should().ContainSingle(j => j.JobType == Sprk.Bff.Api.Services.Communication.CommunicationPostSendJobHandler.JobTypeName).Which;
        var payload = job.Payload!.RootElement.GetRawText();
        payload.Should().Contain("\"Message\":{");
        payload.Should().NotContain("Please see attached").And.NotContain("recipient@outside.com").And.NotContain("Re: the matter");
    }

    private async Task ShouldAnswerTheSend(HttpResponseMessage response, HttpStatusCode expected)
    {
        response.StatusCode.Should().Be(expected, await response.Content.ReadAsStringAsync());
        if (expected == HttpStatusCode.OK)
        {
            _host.MessageSender.Sent.Should().ContainSingle();
            return;
        }

        await ShouldCarryReasonCode(response, CommunicationRecordAuthorizationFilter.SendDenyReasonCode);
        AssertNothingSent();
    }

    private static async Task ShouldBeTheAccessCheckUnavailable(HttpResponseMessage response, Guid record)
    {
        var body = await response.Content.ReadAsStringAsync();
        response.StatusCode.Should().Be(HttpStatusCode.ServiceUnavailable, body);
        body.Should().Contain(CommunicationRecordAuthorizationFilter.AccessCheckUnavailableCode)
            .And.Contain("Try again in a moment.").And.NotContain(record.ToString());
    }

    [Fact]
    public async Task Send_151Attachments_GetsTodays400_BeforeAnyRightsQuery()
    {
        var ids = Enumerable.Range(0, 151).Select(_ => Guid.NewGuid().ToString()).ToArray();

        var response = await _host.SendAsync(Request(HttpMethod.Post, "/api/communications/send", SendBody(attachments: ids)));

        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await response.Content.ReadAsStringAsync()).Should().Contain("ATTACHMENT_LIMIT_EXCEEDED");
        _host.Access.DocumentCalls.Should().BeEmpty();
        _host.Probe.Calls.Should().BeEmpty();
        AssertNothingSent();
    }

    [Theory]
    [InlineData("SharedMailbox")]
    [InlineData("User")]
    public async Task Send_AnAuthorizedEmail_IsSentAsToday_WithItsAttachment(string sendMode)
    {
        var document = Guid.NewGuid();
        var matter = Guid.NewGuid();
        await _host.SeedAttachmentAsync(document, "b!drive-161", "item-ok");
        _host.Access.GrantDocument(document, AccessRights.Read);
        _host.Probe.Grant(MatterSet, matter, AccessRights.Read | AccessRights.AppendTo);

        var response = await _host.SendAsync(Request(HttpMethod.Post, "/api/communications/send",
            SendBody(sendMode: sendMode, attachments: new[] { document.ToString() }, association: ("sprk_matter", matter))));

        response.StatusCode.Should().Be(HttpStatusCode.OK, await response.Content.ReadAsStringAsync());
        _host.EmailSender.Sent.Should().ContainSingle().Which.Attachments.Should().ContainSingle();
        _host.Downloads.Should().ContainSingle();
    }

    [Fact]
    public async Task Send_AnAuthorizedMessage_IntoAVisibleThread_InheritingFromAVisibleCommunication_IsSentAsToday()
    {
        var thread = Guid.NewGuid();
        var source = Guid.NewGuid();
        var matter = Guid.NewGuid();
        VisibleThreadAnchoredTo(thread);
        VisibleCommunication(source, regardingMatter: matter);
        AppOnlyCommunication(source);
        _host.Probe.Grant(MatterSet, matter, AccessRights.Read | AccessRights.AppendTo);

        var response = await _host.SendAsync(Request(HttpMethod.Post, "/api/communications/send",
            SendBody(type: "Message", threadId: thread, inheritFrom: source)));

        response.StatusCode.Should().Be(HttpStatusCode.OK, await response.Content.ReadAsStringAsync());
        _host.MessageSender.Sent.Should().ContainSingle();
    }

    [Fact]
    public async Task SendBulk_AnUnreadableAttachment_Is403ForTheWholeRequest_AndAnUnknownOneGetsTheSameAnswer()
    {
        var denied = Guid.NewGuid();
        await _host.SeedAttachmentAsync(denied, "b!drive-161", "item-bulk");

        var deniedResponse = await _host.SendAsync(Request(HttpMethod.Post, "/api/communications/send-bulk",
            BulkBody(attachments: new[] { denied.ToString() })));
        var unknownResponse = await _host.SendAsync(Request(HttpMethod.Post, "/api/communications/send-bulk",
            BulkBody(attachments: new[] { Guid.NewGuid().ToString() })));

        deniedResponse.StatusCode.Should().Be(HttpStatusCode.Forbidden, "a deny is one 403, never a 207 with per-recipient failures");
        await ShouldCarryReasonCode(deniedResponse, CommunicationRecordAuthorizationFilter.SendBulkDenyReasonCode);
        (await NormalizedBodyAsync(unknownResponse)).Should().Be(await NormalizedBodyAsync(deniedResponse));
        AssertNothingSent();
    }

    [Fact]
    public async Task SendBulk_AnAssociationWithoutAppendTo_Is403_AndNothingIsSent()
    {
        var matter = Guid.NewGuid();
        _host.Probe.Grant(MatterSet, matter, AccessRights.Read);

        var response = await _host.SendAsync(Request(HttpMethod.Post, "/api/communications/send-bulk",
            BulkBody(association: ("sprk_matter", matter))));

        response.StatusCode.Should().Be(HttpStatusCode.Forbidden);
        AssertNothingSent();
    }

    /// <summary>#4898: on every row of a bulk send, the related record's name and number follow the sender's own rights on it.</summary>
    [Theory]
    [InlineData(AccessRights.AppendTo, false)]
    [InlineData(AccessRights.Read | AccessRights.AppendTo, true)]
    public async Task SendBulk_TheRelatedRecordsNameAndNumber_FollowTheSendersRightsOnIt(AccessRights held, bool named)
    {
        var matter = Guid.NewGuid();
        _host.Probe.Grant(MatterSet, matter, held);
        _host.CommunicationData.Setup(c => c.QueryRecordTypeRefAsync("sprk_matter", It.IsAny<CancellationToken>()))
            .ReturnsAsync(new DataverseEntity("sprk_recordtype_ref", Guid.NewGuid())
            {
                ["sprk_recorddisplayname"] = "Matter",
                [Spaarke.Dataverse.RegardingRecordType.RecordNumberFieldColumn] = "sprk_matternumber",
            });
        _host.Entities.Setup(e => e.RetrieveAsync("sprk_matter", matter, It.IsAny<string[]>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new DataverseEntity("sprk_matter", matter) { ["sprk_mattername"] = "Acme Corp", ["sprk_matternumber"] = "MAT-1" });
        var rows = new List<DataverseEntity>();
        _host.Entities.Setup(e => e.CreateAsync(It.Is<DataverseEntity>(x => x.LogicalName == "sprk_communication"), It.IsAny<CancellationToken>()))
            .Callback<DataverseEntity, CancellationToken>((row, _) => rows.Add(row))
            .ReturnsAsync(() => Guid.NewGuid());

        var response = await _host.SendAsync(Request(HttpMethod.Post, "/api/communications/send-bulk",
            BulkBody(association: ("sprk_matter", matter))));

        response.StatusCode.Should().Be(HttpStatusCode.OK, await response.Content.ReadAsStringAsync());
        rows.Should().HaveCount(2).And.OnlyContain(row => row.Contains("sprk_regardingrecordtype"));
        rows.Select(row => row.GetAttributeValue<string>("sprk_regardingrecordname") ?? "").Should().OnlyContain(n => n == (named ? "Acme Corp" : ""));
        rows.Select(row => row.GetAttributeValue<string>("sprk_regardingrecordnumber") ?? "").Should().OnlyContain(n => n == (named ? "MAT-1" : ""));
    }

    [Fact]
    public async Task SendBulk_AnAuthorizedCaller_SendsToEveryRecipientAsToday()
    {
        var document = Guid.NewGuid();
        await _host.SeedAttachmentAsync(document, "b!drive-161", "item-bulk-ok");
        _host.Access.GrantDocument(document, AccessRights.Read);

        var response = await _host.SendAsync(Request(HttpMethod.Post, "/api/communications/send-bulk",
            BulkBody(attachments: new[] { document.ToString() })));

        response.StatusCode.Should().Be(HttpStatusCode.OK, await response.Content.ReadAsStringAsync());
        _host.EmailSender.Sent.Should().HaveCount(2);
    }

    // =============================================================================================
    // POST /template/render — Read on the regarding record, a readable template, the merge read AS THE CALLER
    // =============================================================================================

    [Fact]
    public async Task TemplateRender_ARegardingRecordTheCallerCannotRead_Is403WithNoTraceOfIt_AndAnUnknownOneGetsTheSameAnswer()
    {
        var template = Guid.NewGuid();
        var matter = Guid.NewGuid();
        _host.Query.Visible("templates", template);
        _host.Query.Visible(MatterSet, matter, """{ "sprk_mattername": "CANARY-161-SECRET" }""");
        _host.Entities.Setup(e => e.RetrieveMultipleAsync(It.IsAny<QueryExpression>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new EntityCollection(new List<DataverseEntity>
            {
                new("sprk_matter", matter) { ["sprk_mattername"] = "CANARY-161-SECRET" },
            }));

        var denied = await _host.SendAsync(Request(HttpMethod.Post, "/api/communications/template/render",
            new { templateId = template, regardingEntityType = "sprk_matter", regardingRecordId = matter }));
        var unknown = await _host.SendAsync(Request(HttpMethod.Post, "/api/communications/template/render",
            new { templateId = template, regardingEntityType = "sprk_matter", regardingRecordId = Guid.NewGuid() }));

        denied.StatusCode.Should().Be(HttpStatusCode.Forbidden);
        await ShouldCarryReasonCode(denied, CommunicationRecordAuthorizationFilter.TemplateRenderDenyReasonCode);
        (await denied.Content.ReadAsStringAsync()).Should().NotContain("CANARY-161-SECRET");
        (await NormalizedBodyAsync(unknown)).Should().Be(await NormalizedBodyAsync(denied));
        _host.Templates.VerifyNoOtherCalls();
    }

    [Fact]
    public async Task TemplateRender_ATypeOutsideTheCatalogue_Is400BeforeAnyDataverseCall()
    {
        var response = await _host.SendAsync(Request(HttpMethod.Post, "/api/communications/template/render",
            new { templateId = Guid.NewGuid(), regardingEntityType = "systemuser", regardingRecordId = Guid.NewGuid() }));

        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await response.Content.ReadAsStringAsync()).Should().Contain("VALIDATION_ERROR");
        AssertNoDataverseCallAtAll("an unsupported type is a 400 decided from the body alone");
        _host.Templates.VerifyNoOtherCalls();
    }

    [Fact]
    public async Task TemplateRender_ATemplateTheCallerCannotRead_GetsExactlyWhatANonExistentTemplateGets()
    {
        var template = Guid.NewGuid();

        var denied = await _host.SendAsync(Request(HttpMethod.Post, "/api/communications/template/render", new { templateId = template }));
        _host.Templates.VerifyNoOtherCalls();

        // The handler's own answer for a template that does not exist (readable to the caller, gone for the app).
        _host.Query.Visible("templates", template);
        _host.Templates
            .Setup(t => t.FetchAndRenderAsync(template, It.IsAny<Dictionary<string, object?>>(), It.IsAny<string?>(), It.IsAny<string>(), It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(EmailTemplateResult.Fail($"Email template not found: {template}"));
        var absent = await _host.SendAsync(Request(HttpMethod.Post, "/api/communications/template/render", new { templateId = template }));

        denied.StatusCode.Should().Be(HttpStatusCode.NotFound);
        (await NormalizedBodyAsync(denied)).Should().Be(await NormalizedBodyAsync(absent));
    }

    [Fact]
    public async Task TemplateRender_AuthorizedCaller_ReadsTheRegardingAsTheCaller_NeverThroughTheAppOnlyService()
    {
        var template = Guid.NewGuid();
        var matter = Guid.NewGuid();
        _host.Query.Visible("templates", template);
        _host.Query.Visible(MatterSet, matter, """{ "sprk_mattername": "Acme v Widgets" }""");
        _host.Probe.Grant(MatterSet, matter, AccessRights.Read);
        Dictionary<string, object?>? variables = null;
        _host.Templates
            .Setup(t => t.FetchAndRenderAsync(template, It.IsAny<Dictionary<string, object?>>(), It.IsAny<string?>(), It.IsAny<string>(), It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .Callback<Guid, Dictionary<string, object?>, string?, string, string, CancellationToken>((_, vars, _, _, _, _) => variables = vars)
            .ReturnsAsync(EmailTemplateResult.Ok("Re: Acme v Widgets", "<p>body</p>", isHtml: true));

        var response = await _host.SendAsync(Request(HttpMethod.Post, "/api/communications/template/render",
            new { templateId = template, regardingEntityType = "sprk_matter", regardingRecordId = matter }));

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        variables!["sprk_mattername"].Should().Be("Acme v Widgets");
        _host.Query.Calls.Should().Contain(c => c.Set == MatterSet && c.Caller == CallerSystemUserId);
        AssertNoAppOnlyDataverseCall("the regarding record is read as the caller, never through IGenericEntityService");
    }

    [Theory]
    [InlineData("the merge read faults")]
    [InlineData("no bearer token")]
    [InlineData("unresolved caller")]
    public async Task TemplateRender_AFaultOrAMissingCallerContext_IsANon2xx_AndNothingIsRendered(string fault)
    {
        var template = Guid.NewGuid();
        var matter = Guid.NewGuid();
        _host.Query.Visible("templates", template);
        _host.Query.Visible(MatterSet, matter, """{ "sprk_mattername": "Acme v Widgets" }""");
        _host.Probe.Grant(MatterSet, matter, AccessRights.Read);
        switch (fault)
        {
            case "the merge read faults": _host.Query.ThrowOnSet = MatterSet; break;
            case "unresolved caller":
                _host.Callers.Setup(r => r.ResolveAsync(It.IsAny<System.Security.Claims.ClaimsPrincipal?>(), It.IsAny<CancellationToken>()))
                    .ReturnsAsync(CallerSystemUserResolution.Unresolved("no-matching-systemuser"));
                break;
        }

        var response = await _host.SendAsync(Request(HttpMethod.Post, "/api/communications/template/render",
            new { templateId = template, regardingEntityType = "sprk_matter", regardingRecordId = matter },
            withToken: fault != "no bearer token"));

        ((int)response.StatusCode).Should().BeGreaterThanOrEqualTo(400);
        _host.Templates.VerifyNoOtherCalls();
    }

    [Fact]
    public async Task TemplateRender_WithNoRegarding_RendersAsToday()
    {
        var template = Guid.NewGuid();
        _host.Query.Visible("templates", template);
        _host.Templates
            .Setup(t => t.FetchAndRenderAsync(template, It.IsAny<Dictionary<string, object?>>(), It.IsAny<string?>(), It.IsAny<string>(), It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(EmailTemplateResult.Ok("Subject", "<p>Body</p>", isHtml: true));

        var response = await _host.SendAsync(Request(HttpMethod.Post, "/api/communications/template/render", new { templateId = template }));

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        _host.Probe.Calls.Should().BeEmpty("there is no regarding record to authorize");
    }

    // =============================================================================================
    // Filter reach and order, through the REAL mappers — and fail closed on every seam
    // =============================================================================================

    public static readonly TheoryData<string> AllRecordGatedRoutes = new()
    {
        "send", "send-bulk", "template/render", "archive", "suggest-associations", "confirm-affinity",
        "threads", "create-task", "proposals/apply", "proposals/dismiss", "proposals/create-task/apply",
        "proposals/undo", "tasks/undo", "accounts/verify", "threads/rename", "threads/pin", "threads/deactivate",
        "message/deactivate", "filing",
    };

    [Theory]
    [MemberData(nameof(AllRecordGatedRoutes))]
    public async Task EveryRoute_ACallerWithNoRights_IsDenied_AndNothingDownstreamRuns(string route)
    {
        // Nothing visible, nothing granted, no privilege held.
        var response = await _host.SendAsync(RouteRequest(route, Guid.NewGuid()));

        AssertDenied(route, response, await response.Content.ReadAsStringAsync());
        AssertNothingDownstream();
    }

    [Theory]
    [MemberData(nameof(AllRecordGatedRoutes))]
    public async Task EveryRoute_ACallerWithNoOidClaim_IsStoppedByTheIdentityPreconditionFirst(string route)
    {
        if (route is "template/render")
        {
            return; // never carried the identity filter (app-level route); the record gate alone denies it (above)
        }

        var response = await _host.SendAsync(RouteRequest(route, Guid.NewGuid(), withOid: false));

        response.StatusCode.Should().Be(HttpStatusCode.Forbidden);
        await ShouldCarryReasonCode(response, "COMMUNICATION_NOT_AUTHORIZED");
        _host.Probe.Calls.Should().BeEmpty("the identity precondition runs before the record gate");
        _host.Query.Calls.Should().BeEmpty();
    }

    /// <summary>Every record-gated route × every id-independent fault (ADR-003: each one denies, for every route).</summary>
    public static IEnumerable<object[]> FailClosedCases() =>
        AllRecordGatedRoutes
            .Select(row => (string)row[0])
            .SelectMany(route => new[] { "no bearer token", "unresolved caller", "seam throws" }
                .Select(fault => new object[] { route, fault }));

    [Theory]
    [MemberData(nameof(FailClosedCases))]
    public async Task EveryRoute_FailsClosed_TheSameWayWhetherOrNotTheRecordExists(string route, string fault)
    {
        var existing = Guid.NewGuid();
        AuthorizeFully(route, existing);
        ApplyFault(fault);

        var withRecord = await _host.SendAsync(RouteRequest(route, existing, withToken: fault != "no bearer token"));
        var withRecordBody = await withRecord.Content.ReadAsStringAsync();
        if (route == "threads" && fault == "seam throws")
            withRecord.StatusCode.Should().Be(HttpStatusCode.ServiceUnavailable, "#4641: rights that are not answered are never a 403");
        else
            AssertDenied(route, withRecord, withRecordBody, failClosed: true);
        AssertNothingDownstream();

        var unknown = Guid.NewGuid();
        var withoutRecord = await _host.SendAsync(RouteRequest(route, unknown, withToken: fault != "no bearer token"));
        (await NormalizedBodyAsync(withoutRecord)).Should().Be(
            (await NormalizedBodyAsync(withRecord)).Replace(existing.ToString(), unknown.ToString()));
    }

    // =============================================================================================
    // Request builders and route tables
    // =============================================================================================

    private static object SendBody(
        string type = "Email",
        string sendMode = "SharedMailbox",
        string[]? attachments = null,
        Guid? threadId = null,
        Guid? inheritFrom = null,
        (string Type, Guid Id)? association = null,
        bool emptyAssociations = false) => new
        {
            to = new[] { "recipient@outside.com" },
            subject = "Re: the matter",
            body = "<p>Please see attached.</p>",
            communicationType = type,
            sendMode,
            attachmentDocumentIds = attachments,
            threadId,
            inheritRegardingFromCommunicationId = inheritFrom,
            associations = association is { } a
                ? new object[] { new { entityType = a.Type, entityId = a.Id } }
                : emptyAssociations ? Array.Empty<object>() : null,
        };

    // =============================================================================================
    // Task 188 round 4b (F1-2): send attachments go through THE external document narrowing
    // =============================================================================================

    private const int RestrictedPermission = 100000002;
    private const int OpenThreadPrivacy = 100000000;

    /// <summary>A Standard document with no link and no parent: visible to every caller.</summary>
    private Guid VisibleAttachmentDocument() => _host.World.Document(Guid.NewGuid());

    /// <summary>
    /// Arranges a must-fire case and returns the attachment's document. The caller is a systemuser flagged external unless
    /// the case states a lookup fault (which counts as external).
    /// </summary>
    private Guid ArrangeHiddenAttachment(string @case)
    {
        _host.Identity.Setup(i => i.IsExternalAsync(It.IsAny<Guid>(), It.IsAny<CancellationToken>())).ReturnsAsync(true);
        switch (@case)
        {
            case "own-restricted":
                return _host.World.Document(Guid.NewGuid(), permission: RestrictedPermission);
            case "internal-only-communication":
                var communication = Guid.NewGuid();
                var thread = Guid.NewGuid();
                _host.World.Thread(thread, OpenThreadPrivacy);
                _host.World.Communication(communication, internalOnly: true, thread);
                return _host.World.Document(Guid.NewGuid(), communication: communication);
            case "restricted-parent":
                return _host.World.Document(Guid.NewGuid(), parent: _host.World.Document(Guid.NewGuid(), permission: RestrictedPermission));
            case "narrowing-fault":
                _host.World.Faults["sprk_documents"] = System.Net.HttpStatusCode.ServiceUnavailable;
                return VisibleAttachmentDocument();
            case "lookup-fault":
                _host.Identity.Setup(i => i.IsExternalAsync(It.IsAny<Guid>(), It.IsAny<CancellationToken>()))
                    .ThrowsAsync(new InvalidOperationException("simulated external-flag read failure (test)"));
                return _host.World.Document(Guid.NewGuid(), permission: RestrictedPermission);
            default:
                throw new ArgumentOutOfRangeException(nameof(@case), @case, null);
        }
    }

    [Theory(DisplayName = "Task 188 r4b F1-2: send — an attachment the narrowing hides is the send's 403 for a caller who is not an internal systemuser; nothing is sent or downloaded")]
    [InlineData("own-restricted")]
    [InlineData("internal-only-communication")]
    [InlineData("restricted-parent")]
    [InlineData("narrowing-fault")]
    [InlineData("lookup-fault")]
    public async Task Send_ExternalCaller_HiddenAttachment_Is403_LikeAnUnreadableOne(string @case)
    {
        var document = ArrangeHiddenAttachment(@case);
        var matter = Guid.NewGuid();
        await _host.SeedAttachmentAsync(document, "b!drive-161", "item-r4b");
        _host.Access.GrantDocument(document, AccessRights.Read);
        _host.Probe.Grant(MatterSet, matter, AccessRights.Read | AccessRights.AppendTo);

        var response = await _host.SendAsync(Request(HttpMethod.Post, "/api/communications/send",
            SendBody(attachments: new[] { document.ToString() }, association: ("sprk_matter", matter))));

        response.StatusCode.Should().Be(HttpStatusCode.Forbidden);
        await ShouldCarryReasonCode(response, CommunicationRecordAuthorizationFilter.SendDenyReasonCode);
        AssertNothingSent();
        _host.Downloads.Should().BeEmpty();
        _host.World.Calls.Should().Be(1, "ONE narrowing call over every attachment of the send");
    }

    [Fact(DisplayName = "Task 188 r4b F1-2: send-bulk — a hidden attachment is the one 403 for the whole request")]
    public async Task SendBulk_ExternalCaller_HiddenAttachment_Is403ForTheWholeRequest()
    {
        var document = ArrangeHiddenAttachment("own-restricted");
        await _host.SeedAttachmentAsync(document, "b!drive-161", "item-r4b-bulk");
        _host.Access.GrantDocument(document, AccessRights.Read);

        var response = await _host.SendAsync(Request(HttpMethod.Post, "/api/communications/send-bulk",
            BulkBody(attachments: new[] { document.ToString() })));

        response.StatusCode.Should().Be(HttpStatusCode.Forbidden);
        await ShouldCarryReasonCode(response, CommunicationRecordAuthorizationFilter.SendBulkDenyReasonCode);
        AssertNothingSent();
    }

    [Fact(DisplayName = "Task 188 r4b F1-2: must not fire — an external caller sends a VISIBLE attachment as today")]
    public async Task Send_ExternalCaller_VisibleAttachment_IsSentAsToday()
    {
        _host.Identity.Setup(i => i.IsExternalAsync(It.IsAny<Guid>(), It.IsAny<CancellationToken>())).ReturnsAsync(true);
        var document = VisibleAttachmentDocument();
        var matter = Guid.NewGuid();
        await _host.SeedAttachmentAsync(document, "b!drive-161", "item-r4b-ok");
        _host.Access.GrantDocument(document, AccessRights.Read);
        _host.Probe.Grant(MatterSet, matter, AccessRights.Read | AccessRights.AppendTo);

        var response = await _host.SendAsync(Request(HttpMethod.Post, "/api/communications/send",
            SendBody(attachments: new[] { document.ToString() }, association: ("sprk_matter", matter))));

        response.StatusCode.Should().Be(HttpStatusCode.OK, await response.Content.ReadAsStringAsync());
        _host.EmailSender.Sent.Should().ContainSingle();
        _host.World.Calls.Should().Be(1);
    }

    [Fact(DisplayName = "Task 188 r4b F1-2: must not fire — an internal caller sends a Restricted attachment with no narrowing call and no app-only read")]
    public async Task Send_InternalCaller_RestrictedAttachment_IsNotNarrowed()
    {
        var document = _host.World.Document(Guid.NewGuid(), permission: RestrictedPermission);
        var matter = Guid.NewGuid();
        await _host.SeedAttachmentAsync(document, "b!drive-161", "item-r4b-internal");
        _host.Access.GrantDocument(document, AccessRights.Read);
        _host.Probe.Grant(MatterSet, matter, AccessRights.Read | AccessRights.AppendTo);

        var response = await _host.SendAsync(Request(HttpMethod.Post, "/api/communications/send",
            SendBody(attachments: new[] { document.ToString() }, association: ("sprk_matter", matter))));

        response.StatusCode.Should().Be(HttpStatusCode.OK, await response.Content.ReadAsStringAsync());
        _host.World.Calls.Should().Be(0);
        _host.World.AllReads.Should().BeEmpty();
    }

    private static object BulkBody(string[]? attachments = null, (string Type, Guid Id)? association = null) => new
    {
        subject = "Quarterly update",
        body = "<p>Update.</p>",
        recipients = new[] { new { to = "one@outside.com" }, new { to = "two@outside.com" } },
        attachmentDocumentIds = attachments,
        associations = association is { } a ? new[] { new { entityType = a.Type, entityId = a.Id } } : null,
    };

    private static HttpRequestMessage RouteRequest(string route, Guid id, bool withToken = true, bool withOid = true)
    {
        HttpRequestMessage Post(string url, object? body = null) => Request(HttpMethod.Post, url, body, withToken, withOid);

        return route switch
        {
            "send" => Post("/api/communications/send", SendBody(attachments: new[] { id.ToString() })),
            "send-bulk" => Post("/api/communications/send-bulk", BulkBody(attachments: new[] { id.ToString() })),
            "template/render" => Post("/api/communications/template/render", new { templateId = id, regardingEntityType = "sprk_matter", regardingRecordId = id }),
            "archive" => Post($"/api/communications/{id}/archive"),
            "suggest-associations" => Post($"/api/communications/{id}/suggest-associations"),
            "confirm-affinity" => Post($"/api/communications/{id}/confirm-affinity", new { targetEntityType = "sprk_matter", targetRecordId = id.ToString() }),
            "threads" => Post("/api/communications/threads", new { regardingEntityType = "sprk_matter", regardingRecordId = id }),
            "create-task" => Post($"/api/communications/{id}/create-task", AdHocBody(id)),
            "proposals/apply" => Post($"/api/communications/proposals/{id}/apply", new { }),
            "proposals/dismiss" => Post($"/api/communications/proposals/{id}/dismiss"),
            "proposals/create-task/apply" => Post($"/api/communications/proposals/{id}/create-task/apply", new { }),
            "proposals/undo" => Post($"/api/communications/proposals/{id}/undo"),
            "tasks/undo" => Post($"/api/communications/{id}/tasks/{Guid.NewGuid()}/undo"),
            "accounts/verify" => Post($"/api/communications/accounts/{id}/verify"),
            "threads/rename" => Post($"/api/communications/threads/{id}/rename", new { name = "Renamed" }),
            "threads/pin" => Request(HttpMethod.Patch, $"/api/communications/threads/{id}/pin", new { pinned = true }, withToken, withOid),
            "threads/deactivate" => Request(HttpMethod.Delete, $"/api/communications/threads/{id}", null, withToken, withOid),
            "message/deactivate" => Request(HttpMethod.Delete, $"/api/communications/{id}", null, withToken, withOid),
            "filing" => Request(HttpMethod.Patch, $"/api/communications/{id}/filing", FilingBody, withToken, withOid),
            _ => throw new ArgumentOutOfRangeException(nameof(route), route, null),
        };
    }

    /// <summary>Every right the route asks for, on the record the request names — so only the injected fault can deny.</summary>
    private void AuthorizeFully(string route, Guid id)
    {
        switch (route)
        {
            case "suggest-associations":
            case "archive":
                VisibleCommunication(id);
                AppOnlyCommunication(id);
                GrantArchiveRights(id);
                break;
            case "confirm-affinity":
                VisibleCommunication(id, regardingMatter: id);
                AppOnlyCommunication(id);
                _host.Probe.Grant(CommunicationSet, id, AccessRights.Read | AccessRights.Write);
                break;
            case "proposals/dismiss":
                var communication = Guid.NewGuid();
                ProposalRow(id, communication, Guid.NewGuid(), createTask: false);
                VisibleCommunication(communication);
                OpenProposal(id);
                break;
            case "create-task":
                VisibleCommunication(id);
                GrantTaskRights(id);
                break;
            case "threads":
                _host.Probe.Grant(MatterSet, id, AccessRights.Read | AccessRights.AppendTo);
                _host.Query.Visible(MatterSet, id, """{ "sprk_mattername": "Acme" }""");
                break;
            case "accounts/verify":
                _host.Probe.Grant(AccountSet, id, AccessRights.Read | AccessRights.Write);
                Account(id);
                break;
            case "send":
                _host.Access.GrantDocument(id, AccessRights.Read);
                break;
            case "template/render":
                _host.Query.Visible("templates", id);
                _host.Query.Visible(MatterSet, id, """{ "sprk_mattername": "Acme" }""");
                _host.Probe.Grant(MatterSet, id, AccessRights.Read);
                break;
            case "send-bulk":
                _host.Access.GrantDocument(id, AccessRights.Read);
                break;
            case "proposals/apply":
            case "proposals/undo":
            case "proposals/create-task/apply":
                var proposalCommunication = Guid.NewGuid();
                var target = Guid.NewGuid();
                ProposalRow(id, proposalCommunication, target, createTask: route == "proposals/create-task/apply");
                VisibleCommunication(proposalCommunication);
                GrantTaskRights(target);
                OpenProposal(id);
                break;
            case "tasks/undo":
                VisibleCommunication(id);
                break;
            case "threads/rename":
            case "threads/pin":
            case "threads/deactivate":
                _host.Query.Visible(ThreadSet, id);
                _host.Probe.Grant(ThreadSet, id, AccessRights.Read | AccessRights.Write);
                break;
            case "message/deactivate":
            case "filing":
                VisibleCommunication(id);
                _host.Probe.Grant(CommunicationSet, id, AccessRights.Read | AccessRights.Write);
                break;
        }
    }

    private void ApplyFault(string fault)
    {
        switch (fault)
        {
            case "unresolved caller":
                _host.Callers.Setup(r => r.ResolveAsync(It.IsAny<System.Security.Claims.ClaimsPrincipal?>(), It.IsAny<CancellationToken>()))
                    .ReturnsAsync(CallerSystemUserResolution.Unresolved("no-matching-systemuser"));
                break;
            case "seam throws":
                // Every caller-scoped seam the routes use faults: the impersonated reads (communication, thread,
                // template), the RetrievePrincipalAccess / privilege probe, and the document decision's data source.
                _host.Probe.ThrowOnEveryCall = new HttpRequestException("RetrievePrincipalAccess faulted");
                _host.Query.ThrowOnEverySet = true;
                _host.Access.ThrowOnEveryCall = new HttpRequestException("access data faulted");
                break;
        }
    }

    private static void AssertDenied(string route, HttpResponseMessage response, string body, bool failClosed = false)
    {
        switch (route)
        {
            case "confirm-affinity":
                response.StatusCode.Should().Be(HttpStatusCode.OK);
                body.Should().Be("{\"recordedSignals\":0}");
                break;
            case "archive" or "suggest-associations" or "create-task" or "tasks/undo":
                response.StatusCode.Should().Be(HttpStatusCode.NotFound, body);
                body.Should().Contain("COMMUNICATION_NOT_FOUND");
                break;
            case "proposals/apply" or "proposals/dismiss" or "proposals/create-task/apply" or "proposals/undo":
                response.StatusCode.Should().Be(HttpStatusCode.NotFound, body);
                body.Should().Contain("PROPOSAL_NOT_FOUND");
                break;
            case "accounts/verify":
                response.StatusCode.Should().Be(HttpStatusCode.NotFound, body);
                body.Should().Contain("ACCOUNT_NOT_FOUND");
                break;
            case "template/render" when failClosed:
                ((int)response.StatusCode).Should().BeOneOf(new[] { 403, 404 }, body);
                break;
            default:
                response.StatusCode.Should().Be(HttpStatusCode.Forbidden, body);
                break;
        }
    }

    private void AssertNothingSent()
    {
        _host.EmailSender.Sent.Should().BeEmpty("SendAsync must not run");
        _host.MessageSender.Sent.Should().BeEmpty("SendAsync must not run");
        _host.Downloads.Should().BeEmpty("no SPE download");
        _host.Documents.Verify(d => d.GetDocumentAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()), Times.Never);
        _host.Entities.Verify(e => e.CreateAsync(It.IsAny<DataverseEntity>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    private void AssertNothingDownstream()
    {
        AssertNothingSent();
        _host.Entities.Verify(e => e.UpdateAsync(It.IsAny<string>(), It.IsAny<Guid>(), It.IsAny<Dictionary<string, object>>(), It.IsAny<CancellationToken>()), Times.Never);
        _host.Rung.Evaluations.Should().Be(0, "the Association Engine must not run");
        _host.Templates.VerifyNoOtherCalls();
        _host.Graph.Verify(g => g.ForApp(), Times.Never);
        AssertNoImpersonatedWrite();
    }

    // =============================================================================================
    // Helpers
    // =============================================================================================

    private void VisibleCommunication(
        Guid id, bool internalOnly = false, Guid? regardingMatter = null,
        IReadOnlyDictionary<string, object?>? alsoReturned = null, string? notReturned = null)
    {
        var columns = new Dictionary<string, object?>
        {
            ["sprk_communicationid"] = id.ToString(),
            ["sprk_isinternalonly"] = internalOnly,
            ["sprk_privilegeclassification"] = 100000000,
        };
        // Fix round 3e: every selected regarding lookup is returned, an unset one as an explicit null.
        foreach (var field in RegardingFieldMap.FilingRegardingFields.Where(f => f != notReturned))
            columns[$"_{field}_value"] = null;
        if (regardingMatter is { } matter)
        {
            columns["_sprk_regardingmatter_value"] = matter.ToString();
        }

        foreach (var (column, value) in alsoReturned ?? new Dictionary<string, object?>())
            columns[column] = value;

        _host.Query.Visible(CommunicationSet, id, JsonSerializer.Serialize(columns));
    }

    /// <summary>The app-only (BFF identity) view of the communication — what the handlers read after the gate.</summary>
    private void AppOnlyCommunication(Guid id, string from = "client@outside.com", string subject = "Re: the matter")
    {
        var record = new DataverseEntity("sprk_communication", id)
        {
            ["sprk_subject"] = subject,
            ["sprk_from"] = from,
            ["sprk_to"] = "caller@contoso.com",
            ["sprk_body"] = subject,
            ["sprk_bodyformat"] = new OptionSetValue(100000000),
            ["sprk_direction"] = new OptionSetValue(100000000),
        };
        _host.Entities.Setup(e => e.RetrieveAsync("sprk_communication", id, It.IsAny<string[]>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(record);
    }

    private void GrantArchiveRights(Guid id)
    {
        _host.Probe.Grant(CommunicationSet, id, AccessRights.Read | AccessRights.AppendTo);
        _host.Probe.Hold(CommunicationRecordAuthorizationFilter.CreateDocumentPrivilege);
    }

    private void GrantTaskRights(Guid matter)
    {
        _host.Probe.Grant(MatterSet, matter, AccessRights.Read | AccessRights.AppendTo);
        _host.Probe.Hold(CommunicationRecordAuthorizationFilter.CreateEventPrivilege);
    }

    private static object AdHocBody(Guid regarding, string regardingEntity = "sprk_matter", Guid? assignedTo = null) => new
    {
        subject = "File the reply brief",
        regardingEntity,
        regardingRecordId = regarding,
        assignedTo,
    };

    private void ProposalRow(
        Guid reviewLogId, Guid communication, Guid matter, bool createTask, int action = ReviewActionProposed, string? suggestion = null,
        string? targetField = null)
    {
        var row = new DataverseEntity("sprk_emailreviewlog", reviewLogId)
        {
            ["sprk_communication"] = new EntityReference("sprk_communication", communication),
            ["sprk_targetentity"] = "sprk_matter",
            ["sprk_targetrecordid"] = matter.ToString(),
            ["sprk_targetfield"] = targetField ?? (createTask ? "__create_task__:reply-brief" : "sprk_description"),
            ["sprk_action"] = new OptionSetValue(action),
            ["sprk_aisuggestion"] = suggestion ?? (createTask
                ? """{"subject":"File the reply brief","citation":{"quotedText":"reply brief"}}"""
                : """{"proposedValue":"x"}"""),
        };
        _host.Entities.Setup(e => e.RetrieveAsync("sprk_emailreviewlog", reviewLogId, It.IsAny<string[]>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(row);
    }

    /// <summary>The still-open walk finds this proposal as the open Proposed row for its key.</summary>
    private void OpenProposal(Guid reviewLogId)
    {
        _host.Entities.Setup(e => e.RetrieveMultipleAsync(
                It.Is<QueryExpression>(q => q.EntityName == "sprk_emailreviewlog"), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new EntityCollection(new List<DataverseEntity>
            {
                new("sprk_emailreviewlog", reviewLogId) { ["sprk_action"] = new OptionSetValue(ReviewActionProposed) },
            }));
    }

    /// <summary>The apply-time allow-list: <paramref name="field"/> on <paramref name="entity"/> is an enabled Text entry.</summary>
    private void AllowListedTextField(string entity, string field)
    {
        var recordTypeRef = Guid.NewGuid();
        _host.Entities.Setup(e => e.RetrieveMultipleAsync(
                It.Is<QueryExpression>(q => q.EntityName == "sprk_recordtype_ref"), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new EntityCollection(new List<DataverseEntity> { new("sprk_recordtype_ref", recordTypeRef) }));
        _host.Entities.Setup(e => e.RetrieveMultipleAsync(
                It.Is<QueryExpression>(q => q.EntityName == "sprk_emailupdatefield"), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new EntityCollection(new List<DataverseEntity>
            {
                new("sprk_emailupdatefield", Guid.NewGuid()) { ["sprk_fieldtype"] = new OptionSetValue(100000000) /* Text */ },
            }));
    }

    private void Account(Guid id)
    {
        _host.Entities.Setup(e => e.RetrieveAsync("sprk_communicationaccount", id, It.IsAny<string[]>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new DataverseEntity("sprk_communicationaccount", id)
            {
                ["sprk_emailaddress"] = "shared@contoso.com",
                ["sprk_name"] = "Shared mailbox",
                ["sprk_sendenabled"] = false,
                ["sprk_receiveenabled"] = false,
            });
    }

    private void ScriptTwoConflictingMatters(Guid readable, Guid hidden)
    {
        foreach (var target in new[] { readable, hidden })
        {
            _host.Rung.Matches.Add(new RungMatch
            {
                Rung = RungKind.ExplicitReference,
                RegardingFieldName = "sprk_regardingmatter",
                Target = new EntityReference("sprk_matter", target),
                Confidence = 0.95,
                Provenance = $"explicit reference to matter {target}",
            });
        }

        // A structural signal whose provenance names the hidden candidate: it must not survive the trim.
        _host.Rung.Matches.Add(new RungMatch
        {
            Rung = RungKind.ExplicitReference,
            Category = "deadline",
            Confidence = 0.6,
            Provenance = $"deadline clause linked to {hidden}",
        });
    }

    private void UserCanRead(Guid matter, string name) =>
        _host.UserClient
            .Setup(u => u.GetAsync(It.Is<string>(p => p.StartsWith($"{MatterSet}({matter})")), It.IsAny<CancellationToken>()))
            .ReturnsAsync(DataverseUserResponse.Ok(200, JsonDocument.Parse(JsonSerializer.Serialize(new { sprk_mattername = name })).RootElement));

    private void UserCannotRead(Guid matter) =>
        _host.UserClient
            .Setup(u => u.GetAsync(It.Is<string>(p => p.StartsWith($"{MatterSet}({matter})")), It.IsAny<CancellationToken>()))
            .ReturnsAsync(DataverseUserResponse.Fail(403, DataverseUserClientErrorCodes.AccessDenied, "denied"));

    private static HttpRequestMessage ThreadWriteRequest(string route, Guid threadId) => route switch
    {
        "rename" => Request(HttpMethod.Post, $"/api/communications/threads/{threadId}/rename", new { name = "Renamed" }),
        "pin" => Request(HttpMethod.Patch, $"/api/communications/threads/{threadId}/pin", new { pinned = true }),
        _ => Request(HttpMethod.Delete, $"/api/communications/threads/{threadId}"),
    };

    private void AssertNoAppOnlyDataverseCall(string because) =>
        _host.Entities.Invocations.Should().BeEmpty(because);

    private void AssertNoImpersonatedWrite() =>
        _host.FieldMapping.Invocations.Should().BeEmpty("no record is written as the caller on a deny");

    /// <summary>
    /// Not one Dataverse round trip of any kind: the caller-resolution lookup (an app-only systemuser query), the
    /// identity resolver, rights and privilege probes, impersonated and delegated reads, the document decision's data
    /// source, app-only reads and writes, and the impersonated write.
    /// </summary>
    private void AssertNoDataverseCallAtAll(string because)
    {
        _host.Callers.Invocations.Should().BeEmpty(because + " (not even the caller-resolution lookup)");
        _host.CommunicationData.Invocations.Should().BeEmpty(because);
        _host.Identity.Invocations.Should().BeEmpty(because);
        _host.Probe.Calls.Should().BeEmpty(because);
        _host.Query.Calls.Should().BeEmpty(because);
        _host.UserClient.Invocations.Should().BeEmpty(because);
        _host.Access.DocumentCalls.Should().BeEmpty(because);
        AssertNoAppOnlyDataverseCall(because);
        AssertNoImpersonatedWrite();
    }

    private void AssertNoCreate(string logicalName) =>
        _host.Entities.Verify(
            e => e.CreateAsync(It.Is<DataverseEntity>(x => x.LogicalName == logicalName), It.IsAny<CancellationToken>()),
            Times.Never, $"no {logicalName} may be created on a deny");

    internal static async Task ShouldCarryReasonCode(HttpResponseMessage response, string reasonCode)
    {
        var json = await response.Content.ReadFromJsonAsync<JsonElement>();
        json.GetProperty("reasonCode").GetString().Should().Be(reasonCode);
    }
}
