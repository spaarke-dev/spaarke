// DATA-MUTATION: spaarke_send_email is the one irreversible write of the email tools: one send per retry key, an outcome-unknown attempt is never
// resent (the email sender's sendOutcome "Unknown" decides, not the status), a definite refusal or a failure that provably sent nothing stores
// nothing, and nothing the user wrote reaches a log (spaarkeai-mcp-bff-api-r2 task 040; spec FR-12, NFR-05, NFR-06; D-040-1, D-040-2; ADR-015,
// ADR-045). KEEP path: data-mutation.
//
// WHAT RUNS: the tool's RunAsync over the REAL send authorization (CommunicationRecordAuthorizationFilter.AuthorizeSendAsCallerAsync), the REAL
// McpIdempotency over the host's in-memory ITenantCache double (InMemoryTenantCache: atomic set-if-absent as in #3231, cleared per test), the REAL CommunicationService.SendAsync and the REAL matter-document
// read, on the send route's contract host (EmailToolsWorld over CommunicationRecordAuthorizationHost). Substituted, as in that host (ADR-038
// module boundaries): the channel sender (EmailSender records what would go out; no Graph), the access data sources and the matter's documents.
// A case that needs the service to fail (a 4xx refusal, a 5xx, a transport fault, a call held in flight) sets EmailToolsWorld.SendThrough; the
// others send through the real service and read what the email channel was asked to send. The fail-closed case passes a throwing ITenantCache
// straight to SendEmailTool.RunAsync.

using System.Text.Json;
using FluentAssertions;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using ModelContextProtocol;
using ModelContextProtocol.Protocol;
using Spaarke.Dataverse;
using Sprk.Bff.Api.Api.Filters;
using Sprk.Bff.Api.Api.Mcp;
using Sprk.Bff.Api.Api.Mcp.LegalOperations.Email;
using Sprk.Bff.Api.Configuration;
using Sprk.Bff.Api.Infrastructure.Cache;
using Sprk.Bff.Api.Infrastructure.Exceptions;
using Sprk.Bff.Api.Services.Communication.Channels;
using Sprk.Bff.Api.Services.Communication.Models;
using Sprk.Bff.Api.Tests.Api.Communication;
using Sprk.Bff.Api.Tests.Integration.Auth.Mcp.Email;
using Xunit;

namespace Sprk.Bff.Api.Tests.Integration.DataMutation.Mcp.Email;

public sealed partial class SendEmailToolTests : IClassFixture<CommunicationRecordAuthorizationHost>
{
    private static readonly Guid Matter = Guid.Parse("04004004-0400-4400-8400-0000000000e1");
    private static readonly Guid MatterDocument = Guid.Parse("04004004-0400-4400-8400-0000000000e2");
    private static readonly Guid SecondMatterDocument = Guid.Parse("04004004-0400-4400-8400-0000000000e3");
    private static readonly Guid SentId = Guid.Parse("04004004-0400-4400-8400-0000000000e4");

    /// <summary>
    /// What a send through the real service answers here: this host has no SharePoint Embedded to archive to, so the service reports the
    /// copy as not saved, and the tool must say so (task 090).
    /// </summary>
    private const string SentUnfiled = SendEmailTool.SentText + " " + SendEmailTool.FilingIncompleteText;

    private const string ReplayedUnfiled = SendEmailTool.ReplayedText + " " + SendEmailTool.FilingIncompleteText;

    private readonly EmailToolsWorld _world;

    public SendEmailToolTests(CommunicationRecordAuthorizationHost host)
    {
        _world = new EmailToolsWorld(host);
        // The caller may read the matter and file an email to it (the shared send authorization).
        _world.CallerMay(Matter, AccessRights.Read | AccessRights.AppendTo);
    }

    // ---- 0. sent, but not fully filed (FR-12) ------------------------------------------------------------------------------------

    [Theory]
    [InlineData("archive: see the server log, reference corr-1", null)]
    [InlineData(null, "attachment records: see the server log, reference corr-1")]
    [InlineData(null, null)]
    public async Task SendEmail_WhatTheServiceCouldNotFile_IsSaidOnTheSendAndOnItsReplay_WithoutTheServicesText(string? archival, string? attachments)
    {
        _world.SendThrough = (_, _, _) => Task.FromResult(new SendCommunicationResponse
        {
            CommunicationId = SentId,
            GraphMessageId = "graph-090",
            Status = CommunicationStatus.Send,
            SentAt = new DateTimeOffset(2026, 12, 30, 9, 0, 0, TimeSpan.Zero),
            From = "shared@firm.test",
            ArchivalWarning = archival,
            AttachmentRecordWarning = attachments,
        });
        var arguments = Arguments();
        var incomplete = archival is not null || attachments is not null;

        var first = await _world.SendAsync(_world.CallerContext(), arguments);
        var replay = await _world.SendAsync(_world.CallerContext(), arguments);

        _world.SendCalls.Should().Be(1);
        foreach (var (result, text) in new[] { (first, SendEmailTool.SentText), (replay, SendEmailTool.ReplayedText) })
        {
            result.IsError.Should().NotBe(true, "the email went out");
            CommunicationIdOf(result).Should().Be(SentId.ToString("D"));
            TextOf(result).Should().Be(incomplete ? $"{text} {SendEmailTool.FilingIncompleteText}" : text);
            var flagged = JsonSerializer.SerializeToElement(result.StructuredContent).TryGetProperty("filingIncomplete", out var flag);
            flagged.Should().Be(incomplete, "absent when the email was filed");
            (flagged && flag.GetBoolean()).Should().Be(incomplete);
            Serialized(result).Should().NotContain("server log");
        }
    }

    // ---- 1. one send per key ---------------------------------------------------------------------------------------------------

    [Fact]
    public async Task SendEmail_SecondCallWithTheSameKeyAndPayload_ReplaysTheFirstResultAndSendsNothingMore()
    {
        var arguments = Arguments();

        var first = await _world.SendAsync(_world.CallerContext(), arguments);
        var second = await _world.SendAsync(_world.CallerContext(), arguments);

        first.IsError.Should().NotBe(true, Serialized(first));
        TextOf(first).Should().Be(SentUnfiled);
        var communicationId = CommunicationIdOf(first);
        Guid.TryParse(communicationId, out var parsed).Should().BeTrue("the first send returns the communication id");
        parsed.Should().NotBeEmpty();
        _world.Host.EmailSender.Sent.Should().ContainSingle("the first call sent the email");

        second.IsError.Should().NotBe(true, Serialized(second));
        TextOf(second).Should().Be(ReplayedUnfiled);
        CommunicationIdOf(second).Should().Be(communicationId, "the replay returns the first result");
        _world.SendCalls.Should().Be(1, "the replay never reached the service");
        _world.Host.EmailSender.Sent.Should().ContainSingle("nothing was sent again");

        var stored = await StoredAsync(KeyOf(arguments));
        stored.Should().NotBeNull();
        stored!.OutcomeUnknown.Should().BeFalse();
        stored.CommunicationId.Should().Be(parsed, "the key keeps the send's communication id");
    }

    // ---- 2. an outcome-unknown attempt is never sent again -------------------------------------------------------------------------

    // A 408 (or any status) the email sender marks "Unknown" may have been delivered by Graph: before the review fix the tool read only
    // the status, so a 408 was a definite refusal, stored nothing, and the retry sent a second email.
    public static TheoryData<string> UnknownOutcomes => new()
    {
        "a 502 problem", "a 500 problem", "a Graph 408 marked Unknown", "a 400 marked Unknown as JSON", "the service's wrapped post-send fault",
    };

    [Theory]
    [MemberData(nameof(UnknownOutcomes))]
    public async Task SendEmail_AnOutcomeUnknownAttempt_IsAnUnknownOutcomeError_AndAReplayIsTheSameErrorWithoutASecondSend(string failure)
    {
        var (thrown, expectedStatus) = failure switch
        {
            "a 502 problem" => (new SdapProblemException("GRAPH_SEND_FAILED", "Graph send failed", "upstream", 502), 502),
            "a 500 problem" => (new SdapProblemException("INTERNAL", "Internal error", "boom", 500), 500),
            "a Graph 408 marked Unknown" => (GraphSendFailed(408, "Unknown"), StatusCodes.Status500InternalServerError),
            "a 400 marked Unknown as JSON" => (GraphSendFailed(400, JsonSerializer.SerializeToElement("Unknown")), StatusCodes.Status500InternalServerError),
            // CommunicationService.SendAsync wraps any fault from its send step onward as a 500 GRAPH_SEND_FAILED with no sendOutcome.
            _ => (new SdapProblemException("GRAPH_SEND_FAILED", "Email Send Failed", "Unexpected error: connection reset", 500), 500),
        };
        _world.SendThrough = (_, _, _) => throw thrown;
        var arguments = Arguments();

        var first = await _world.SendAsync(_world.CallerContext(), arguments);
        var replay = await _world.SendAsync(_world.CallerContext(), arguments);

        var (code, status, message) = ErrorOf(first);
        code.Should().Be(SendEmailTool.OutcomeUnknownReasonCode).And.Be("mcp.email_outcome_unknown");
        status.Should().Be(expectedStatus);
        message.Should().Be(SendEmailTool.OutcomeUnknownMessage);
        _world.SendCalls.Should().Be(1);

        ErrorOf(replay).Should().Be((code, status, message), "the replay of an unknown outcome is the same error");
        _world.SendCalls.Should().Be(1, "the service is NOT entered again for the same key");
        _world.Host.EmailSender.Sent.Should().BeEmpty();

        var stored = await StoredAsync(KeyOf(arguments));
        stored.Should().NotBeNull("an outcome-unknown attempt is kept under the key");
        stored!.OutcomeUnknown.Should().BeTrue();
        stored.Status.Should().Be(expectedStatus);
        stored.CommunicationId.Should().BeNull();
        stored.IsPending.Should().BeFalse("the attempt's own entry replaced the pending one");
    }

    // ---- 2b. a failure that provably sent nothing stores nothing -----------------------------------------------------------------
    // Before the review fix every failure that was not a 4xx status (a raw exception, a "NotSent" 5xx) was kept as "may have been sent",
    // which blocked the key for 24 hours though nothing went out.

    public static TheoryData<string> NotSentFailures => new()
    {
        "a 500 marked NotSent", "a raw fault before the send", "a cancellation before the send",
    };

    [Theory]
    [MemberData(nameof(NotSentFailures))]
    public async Task SendEmail_AFailureThatProvablySentNothing_IsNotSent503_StoresNothing_AndTheSameKeySendsLater(string failure)
    {
        Exception thrown = failure switch
        {
            // EmailChannelSender: the request never left (no token, an open circuit, a refused connect).
            "a 500 marked NotSent" => GraphSendFailed(500, "NotSent"),
            // CommunicationService.SendAsync: only a step before the send (validation, attachment downloads) lets a raw exception out.
            "a raw fault before the send" => new HttpRequestException("attachment download failed"),
            _ => new OperationCanceledException("attachment download cancelled"),
        };
        _world.SendThrough = (_, _, _) => throw thrown;
        var arguments = Arguments();

        var failed = await _world.SendAsync(_world.CallerContext(), arguments);

        var (code, status, _) = ErrorOf(failed);
        (code, status).Should().Be((SendEmailTool.NotSentReasonCode, SendEmailTool.NotSentStatus));
        code.Should().Be("mcp.email_not_sent");
        (await StoredAsync(KeyOf(arguments))).Should().BeNull("nothing went out, so the key is free (the pending entry was removed)");

        _world.SendThrough = null;
        var retried = await _world.SendAsync(_world.CallerContext(), arguments);

        TextOf(retried).Should().Be(SentUnfiled, "the same key sends: it was never blocked as 'may have been sent'");
        _world.SendCalls.Should().Be(2);
        _world.Host.EmailSender.Sent.Should().ContainSingle();
    }

    [Fact]
    public async Task SendEmail_AGraphRefusalMarkedNotSent_IsReturnedWithItsCodeAndStatus_StoresNothing_AndTheSameKeySendsLater()
    {
        _world.SendThrough = (_, _, _) => throw GraphSendFailed(429, "NotSent", "The email was not sent: the mail service refused it. Reference: c-1");
        var arguments = Arguments();

        var refused = await _world.SendAsync(_world.CallerContext(), arguments);

        ErrorOf(refused).Should().Be(("GRAPH_SEND_FAILED", StatusCodes.Status429TooManyRequests, "The email was not sent: the mail service refused it. Reference: c-1"));
        (await StoredAsync(KeyOf(arguments))).Should().BeNull();
        _world.SendThrough = null;
        TextOf(await _world.SendAsync(_world.CallerContext(), arguments)).Should().Be(SentUnfiled);
        _world.Host.EmailSender.Sent.Should().ContainSingle();
    }

    // ---- 3. a definite 4xx refusal stores nothing -------------------------------------------------------------------------------

    [Fact]
    public async Task SendEmail_AnEmptyToList_IsTheServicesValidationError400_StoresNothing_AndACorrectedCallWithTheSameKeySends()
    {
        var arguments = Arguments();
        arguments["to"] = Array.Empty<string>();

        var refused = await _world.SendAsync(_world.CallerContext(), arguments);

        var (code, status, _) = ErrorOf(refused);
        (code, status).Should().Be(("VALIDATION_ERROR", StatusCodes.Status400BadRequest));
        _world.SendCalls.Should().Be(1, "the refusal came from the service itself");
        _world.Host.EmailSender.Sent.Should().BeEmpty();
        (await StoredAsync(KeyOf(arguments))).Should().BeNull("a definite refusal keeps nothing under the key");

        arguments["to"] = new[] { "recipient@outside.com" };
        var corrected = await _world.SendAsync(_world.CallerContext(), arguments);

        corrected.IsError.Should().NotBe(true, Serialized(corrected));
        TextOf(corrected).Should().Be(SentUnfiled, "the same key is free after a refusal");
        _world.Host.EmailSender.Sent.Should().ContainSingle();
        (await StoredAsync(KeyOf(arguments)))!.OutcomeUnknown.Should().BeFalse();
    }

    [Theory]
    [InlineData(400)]
    [InlineData(409)]
    [InlineData(429)]
    [InlineData(499)]
    public async Task SendEmail_AFourXxRefusalOfTheService_IsReturnedWithItsCodeAndStatus_StoresNothing_AndALaterCallSends(int refusalStatus)
    {
        _world.SendThrough = (_, _, _) => throw new SdapProblemException("DAILY_SEND_LIMIT_REACHED", "Limit", "The mailbox is full for today.", refusalStatus);
        var arguments = Arguments();

        var refused = await _world.SendAsync(_world.CallerContext(), arguments);

        var (code, status, message) = ErrorOf(refused);
        (code, status, message).Should().Be(("DAILY_SEND_LIMIT_REACHED", refusalStatus, "The mailbox is full for today."));
        (await StoredAsync(KeyOf(arguments))).Should().BeNull();

        // The service now accepts: the same key, the same payload, sends (nothing was kept, and the lock was released).
        _world.SendThrough = null;
        var retried = await _world.SendAsync(_world.CallerContext(), arguments);

        retried.IsError.Should().NotBe(true, Serialized(retried));
        TextOf(retried).Should().Be(SentUnfiled);
        _world.SendCalls.Should().Be(2);
        _world.Host.EmailSender.Sent.Should().ContainSingle();
    }

    // ---- 4. the same key with a different payload --------------------------------------------------------------------------------

    [Fact]
    public async Task SendEmail_TheSameKeyWithAnotherSubject_IsKeyReused409_AndNothingIsSent()
    {
        var arguments = Arguments();
        var first = await _world.SendAsync(_world.CallerContext(), arguments);
        first.IsError.Should().NotBe(true, Serialized(first));
        _world.Host.EmailSender.Sent.Should().ContainSingle();

        arguments["subject"] = "Re: another subject entirely";
        var changed = await _world.SendAsync(_world.CallerContext(), arguments);

        var (code, status, _) = ErrorOf(changed);
        (code, status).Should().Be((McpIdempotency.KeyReusedReasonCode, StatusCodes.Status409Conflict));
        code.Should().Be("mcp.idempotency_key_reused");
        _world.SendCalls.Should().Be(1);
        _world.Host.EmailSender.Sent.Should().ContainSingle("the changed call sent nothing");
    }

    [Fact]
    public async Task SendEmail_TheSameKeyWithAnotherAttachmentSet_IsKeyReused409_AndNothingIsSent()
    {
        await _world.DocumentOfMatterAsync(MatterDocument, Matter);
        await _world.DocumentOfMatterAsync(SecondMatterDocument, Matter, "second.pdf");
        _world.SendThrough = (_, _, _) => Task.FromResult(SentResponse());
        var key = NewKey();

        var first = await _world.SendAsync(_world.CallerContext(), EmailToolsWorld.SendArguments(Matter, key, [MatterDocument]));
        var changed = await _world.SendAsync(_world.CallerContext(), EmailToolsWorld.SendArguments(Matter, key, [MatterDocument, SecondMatterDocument]));

        first.IsError.Should().NotBe(true, Serialized(first));
        var (code, status, _) = ErrorOf(changed);
        (code, status).Should().Be((McpIdempotency.KeyReusedReasonCode, StatusCodes.Status409Conflict));
        _world.SendCalls.Should().Be(1, "the service was entered once, for the first attachment set");
        _world.SendRequests.Single().AttachmentDocumentIds.Should().Equal(MatterDocument.ToString("D"));
    }

    [Fact]
    public async Task SendEmail_TheSameKeyWithTheSameAttachmentsInAnotherOrder_IsTheSamePayload_AndReplays()
    {
        // Control (must-not-fire): the fingerprint sorts the attachment ids, so a reordered list is not a different request.
        await _world.DocumentOfMatterAsync(MatterDocument, Matter);
        await _world.DocumentOfMatterAsync(SecondMatterDocument, Matter, "second.pdf");
        _world.SendThrough = (_, _, _) => Task.FromResult(SentResponse());
        var key = NewKey();

        await _world.SendAsync(_world.CallerContext(), EmailToolsWorld.SendArguments(Matter, key, [MatterDocument, SecondMatterDocument]));
        var reordered = await _world.SendAsync(_world.CallerContext(), EmailToolsWorld.SendArguments(Matter, key, [SecondMatterDocument, MatterDocument]));

        reordered.IsError.Should().NotBe(true, Serialized(reordered));
        TextOf(reordered).Should().Be(SendEmailTool.ReplayedText);
        _world.SendCalls.Should().Be(1);
    }

    // ---- 5. two overlapping calls send once --------------------------------------------------------------------------------------

    [Fact]
    public async Task SendEmail_ACallWhileTheFirstWithTheSameKeyIsInFlight_IsInProgress409_AndTheFirstSendsOnce()
    {
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var service = _world.Host.Services.GetRequiredService<Sprk.Bff.Api.Services.Communication.CommunicationService>();
        _world.SendThrough = async (request, context, token) =>
        {
            entered.TrySetResult();
            await release.Task;
            return await service.SendAsync(request, context, token);
        };
        var arguments = Arguments();

        var callA = _world.SendAsync(_world.CallerContext(), arguments);
        await entered.Task.WaitAsync(TimeSpan.FromSeconds(30));
        var callB = await _world.SendAsync(_world.CallerContext(), arguments);

        var (code, status, _) = ErrorOf(callB);
        (code, status).Should().Be((McpIdempotency.KeyInProgressReasonCode, StatusCodes.Status409Conflict));
        code.Should().Be("mcp.idempotency_in_progress");
        _world.SendCalls.Should().Be(1, "the second call never reached the service");
        _world.Host.EmailSender.Sent.Should().BeEmpty("A is held inside the seam");

        release.SetResult();
        var resultA = await callA;

        resultA.IsError.Should().NotBe(true, Serialized(resultA));
        TextOf(resultA).Should().Be(SentUnfiled);
        _world.SendCalls.Should().Be(1);
        _world.Host.EmailSender.Sent.Should().ContainSingle("A sent, once");

        // After A finished the key answers with A's result (and the lock is released).
        var later = await _world.SendAsync(_world.CallerContext(), arguments);
        TextOf(later).Should().Be(ReplayedUnfiled);
        CommunicationIdOf(later).Should().Be(CommunicationIdOf(resultA));
        _world.Host.EmailSender.Sent.Should().ContainSingle();
    }

    // ---- 6. fail closed ----------------------------------------------------------------------------------------------------------

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task SendEmail_ACacheThatFailsOnReadOrLock_IsUnavailable503_AndNothingIsSent(bool readFails)
    {
        var sends = 0;
        var cache = new FaultingCache(readFails);

        var result = await SendEmailTool.RunAsync(
            ArgumentsOf(Arguments()),
            _world.CallerContext(),
            cache,
            (_, _, _) =>
            {
                sends++;
                return Task.FromResult(SentResponse());
            },
            _world.Host.Documents.Object,
            _world.Logs.CreateLogger(nameof(SendEmailTool)),
            CancellationToken.None);

        var (code, status, _) = ErrorOf(result);
        (code, status).Should().Be((McpIdempotency.UnavailableReasonCode, StatusCodes.Status503ServiceUnavailable));
        code.Should().Be("mcp.idempotency_unavailable");
        sends.Should().Be(0, "a key that cannot be reserved sends nothing");
        cache.WriteCalls.Should().Be(0, "nothing was stored");
        _world.Host.EmailSender.Sent.Should().BeEmpty();
    }

    // ---- 6b. #3534: the early replay covers finished attempts only --------------------------------------------------------------
    // A retry of a finished attempt is answered before the shared send authorization (it ran first, so an outcome-unknown attempt's retry
    // could answer 403 and invite a second send under a new key). Anything else still goes down the full path.

    [Fact]
    public async Task SendEmail_ARetryOfAnOutcomeUnknownAttempt_AfterTheCallerLostAccess_ReplaysOutcomeUnknown_WithoutAuthorization()
    {
        _world.SendThrough = (_, _, _) => throw new SdapProblemException("GRAPH_SEND_FAILED", "Graph send failed", "upstream", 502);
        var arguments = Arguments();
        var first = await _world.SendAsync(_world.CallerContext(), arguments);
        ErrorOf(first).ReasonCode.Should().Be(SendEmailTool.OutcomeUnknownReasonCode);
        _world.CallerMay(Matter, AccessRights.Read); // the shared authorization would now refuse (no AppendTo)
        _world.Host.Probe.Calls.Clear();

        var retry = await _world.SendAsync(_world.CallerContext(), arguments);

        ErrorOf(retry).Should().Be(ErrorOf(first), "the retry replays the attempt's own answer, not the authorization's 403");
        ErrorOf(retry).ReasonCode.Should().Be("mcp.email_outcome_unknown");
        _world.Host.Probe.Calls.Should().BeEmpty("the replay does not run the shared authorization");
        _world.SendCalls.Should().Be(1);
    }

    [Fact]
    public async Task SendEmail_TheSameKeyWithAnotherSubject_StillRunsTheAuthorization_AndIsKeyReused409()
    {
        var arguments = Arguments();
        var first = await _world.SendAsync(_world.CallerContext(), arguments);
        first.IsError.Should().NotBe(true, Serialized(first));
        _world.Host.Probe.Calls.Clear();

        arguments["subject"] = "Re: another subject entirely";
        var changed = await _world.SendAsync(_world.CallerContext(), arguments);

        ErrorOf(changed).ReasonCode.Should().Be(McpIdempotency.KeyReusedReasonCode);
        _world.Host.Probe.Calls.Should().NotBeEmpty("a different payload is not replayed early: it goes through the authorization");
        _world.SendCalls.Should().Be(1);
    }

    [Fact]
    public async Task SendEmail_APendingEntryUnderTheKey_GoesDownTheFullPath_ThroughTheAuthorization()
    {
        var arguments = Arguments();
        SendEmailTool.TryReadArguments(ArgumentsOf(arguments), _world.CallerContext(), out var input, out _).Should().BeTrue();
        var http = _world.CallerContext();
        await _world.Host.Services.GetRequiredService<ITenantCache>().SetAsync(
            McpIdempotency.TenantOf(http), SendEmailTool.RetryResource, McpIdempotency.RetryIdOf(http, KeyOf(arguments)), McpIdempotency.CacheVersion,
            SendEmailTool.RetryEntry.PendingOf(SendEmailTool.FingerprintOf(input)), McpIdempotency.RetryWindow);
        _world.CallerMay(Matter, AccessRights.Read); // the shared authorization refuses (no AppendTo)

        var result = await _world.SendAsync(_world.CallerContext(), arguments);

        var (code, status, _) = ErrorOf(result);
        (code, status).Should().Be((CommunicationRecordAuthorizationFilter.SendDenyReasonCode, StatusCodes.Status403Forbidden),
            "a pending entry is not replayed early: its call may still be running, so the full path (and its lock) decides");
        _world.Host.Probe.Calls.Should().NotBeEmpty();
        _world.SendCalls.Should().Be(0);
    }

    [Fact]
    public async Task SendEmail_TheEarlyRetryKeyReadFaults_ContinuesThroughTheAuthorization_AndSends()
    {
        var cache = new FirstReadFaultsCache(_world.Host.Services.GetRequiredService<ITenantCache>());
        _world.Cache = cache;

        var result = await _world.SendAsync(_world.CallerContext(), Arguments());

        result.IsError.Should().NotBe(true, Serialized(result));
        TextOf(result).Should().Be(SentUnfiled);
        cache.ReadFaults.Should().Be(1, "only the early read faulted; RunOnceAsync's own reads succeeded");
        _world.Host.Probe.Calls.Should().NotBeEmpty("the call went on through the shared authorization");
        _world.SendCalls.Should().Be(1);
    }

    // ---- 7. no matter: refused before anything is read ---------------------------------------------------------------------------

    public static TheoryData<string> NoMatterCases => new() { "regardingId missing", "regardingEntityType missing", "regardingEntityType wrong" };

    [Theory]
    [MemberData(nameof(NoMatterCases))]
    public async Task SendEmail_WithoutAMatter_IsRefused400_BeforeAnyProbeDocumentReadOrSend(string scenario)
    {
        await _world.DocumentOfMatterAsync(MatterDocument, Matter);
        _world.Host.Documents.Invocations.Clear();
        _world.Host.Access.DocumentCalls.Clear();
        _world.Host.Probe.Calls.Clear();
        var arguments = EmailToolsWorld.SendArguments(Matter, NewKey(), [MatterDocument]);
        switch (scenario)
        {
            case "regardingId missing":
                arguments.Remove("regardingId");
                break;
            case "regardingEntityType missing":
                arguments.Remove("regardingEntityType");
                break;
            default:
                arguments["regardingEntityType"] = "sprk_project";
                break;
        }

        var result = await _world.SendAsync(_world.CallerContext(), arguments);

        var (_, status, _) = ErrorOf(result);
        status.Should().Be(StatusCodes.Status400BadRequest);
        _world.Host.Probe.Calls.Should().BeEmpty("no access probe");
        _world.Host.Documents.Invocations.Should().BeEmpty("no document read");
        _world.Host.Access.DocumentCalls.Should().BeEmpty();
        _world.SendCalls.Should().Be(0);
        _world.Host.EmailSender.Sent.Should().BeEmpty();
        (await StoredAsync(KeyOf(arguments))).Should().BeNull();
    }

    // ---- 8. refusals of the real service ------------------------------------------------------------------------------------------
    // Not expressed: a DISABLED sender. The tool always sends SendMode.SharedMailbox, which resolves the sender from the approved-senders
    // list (no enabled-systemuser check; that is the send-as-user path's RequireEnabledSenderAsync, which this tool never takes), and a
    // disabled caller is refused earlier, by the shared send authorization (SendEmailToolAuthTests). The unresolvable sender is expressed.

    [Fact]
    public async Task SendEmail_WhenNoSenderIsConfigured_IsTheServicesNoDefaultSender400_AndNothingIsSent()
    {
        var options = _world.Host.Services.GetRequiredService<Microsoft.Extensions.Options.IOptions<CommunicationOptions>>().Value;
        var (senders, defaultMailbox) = (options.ApprovedSenders, options.DefaultMailbox);
        options.ApprovedSenders = [];
        options.DefaultMailbox = null;
        try
        {
            var arguments = Arguments();

            var result = await _world.SendAsync(_world.CallerContext(), arguments);

            var (code, status, _) = ErrorOf(result);
            (code, status).Should().Be(("NO_DEFAULT_SENDER", StatusCodes.Status400BadRequest));
            _world.SendCalls.Should().Be(1);
            _world.Host.EmailSender.Sent.Should().BeEmpty();
            (await StoredAsync(KeyOf(arguments))).Should().BeNull("a refusal keeps nothing");
        }
        finally
        {
            options.ApprovedSenders = senders;
            options.DefaultMailbox = defaultMailbox;
        }
    }

    [Fact]
    public async Task SendEmail_AnEmptySubject_IsTheServicesValidationError400_AndNothingIsSent()
    {
        var arguments = Arguments();
        arguments["subject"] = string.Empty;

        var result = await _world.SendAsync(_world.CallerContext(), arguments);

        var (code, status, message) = ErrorOf(result);
        (code, status).Should().Be(("VALIDATION_ERROR", StatusCodes.Status400BadRequest));
        message.Should().Be("Subject is required.");
        _world.Host.EmailSender.Sent.Should().BeEmpty();
        (await StoredAsync(KeyOf(arguments))).Should().BeNull();
    }

    // ---- 9. what reaches the send seam ---------------------------------------------------------------------------------------------

    [Fact]
    public async Task SendEmail_TheRequestAtTheSeam_CarriesTheMatterAssociationArchiveSharedMailboxAttachmentsAndTheTraceId()
    {
        await _world.DocumentOfMatterAsync(MatterDocument, Matter);
        await _world.DocumentOfMatterAsync(SecondMatterDocument, Matter, "second.pdf");
        _world.SendThrough = (_, _, _) => Task.FromResult(SentResponse());
        var http = _world.CallerContext();
        http.TraceIdentifier = "trace-040-case-9";

        var result = await _world.SendAsync(http, EmailToolsWorld.SendArguments(Matter, NewKey(), [MatterDocument, SecondMatterDocument]));

        result.IsError.Should().NotBe(true, Serialized(result));
        var request = _world.SendRequests.Should().ContainSingle().Subject;
        request.Associations.Should().ContainSingle().Which.Should().BeEquivalentTo(
            new CommunicationAssociation { EntityType = "sprk_matter", EntityId = Matter });
        request.ArchiveToSpe.Should().BeTrue();
        request.SendMode.Should().Be(SendMode.SharedMailbox);
        request.CommunicationType.Should().Be(CommunicationType.Email);
        request.AttachmentDocumentIds.Should().Equal(MatterDocument.ToString("D"), SecondMatterDocument.ToString("D"));
        request.CorrelationId.Should().Be("trace-040-case-9").And.Be(http.TraceIdentifier);
        request.To.Should().Equal("recipient@outside.com");
        request.Cc.Should().Equal("copy@outside.com");
    }

    [Fact]
    public async Task SendEmail_ThroughTheRealService_HandsTheEmailChannelTheMatterFiledRequestFromTheSharedMailbox()
    {
        var http = _world.CallerContext();
        http.TraceIdentifier = "trace-040-real-send";

        var result = await _world.SendAsync(http, Arguments());

        result.IsError.Should().NotBe(true, Serialized(result));
        var channel = _world.Host.EmailSender.Sent.Should().ContainSingle().Subject;
        channel.FromAddress.Should().Be("noreply@contoso.com");
        channel.UserMode.Should().BeFalse("the shared mailbox, never the caller's own");
        channel.CorrelationId.Should().Be("trace-040-real-send");
        channel.Communication.To.Should().Equal("recipient@outside.com");
        channel.Communication.Associations.Should().ContainSingle().Which.EntityId.Should().Be(Matter);
    }

    // ---- 10. logs carry no address, subject or body ---------------------------------------------------------------------------------

    private const string SecretTo = "zq-recipient-7731@leakcheck.example";
    private const string SecretCc = "zq-copy-7731@leakcheck.example";
    private const string SecretSubject = "ZQ-SUBJECT-7731 confidential merger";
    private const string SecretBody = "<p>ZQ-BODY-7731 undisclosed terms</p>";

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task SendEmail_WhatTheToolLogs_CarriesNoAddressSubjectBodyOrKey_ForASendAndAnUnknownOutcome(bool outcomeUnknown)
    {
        var logger = new RecordingLogger();
        var key = "zq-key-7731-" + NewKey();
        var arguments = Arguments(key);
        arguments["to"] = new[] { SecretTo };
        arguments["cc"] = new[] { SecretCc };
        arguments["subject"] = SecretSubject;
        arguments["body"] = SecretBody;
        var service = _world.Host.Services.GetRequiredService<Sprk.Bff.Api.Services.Communication.CommunicationService>();

        var result = await SendEmailTool.RunAsync(
            ArgumentsOf(arguments),
            _world.CallerContext(),
            _world.Host.Services.GetRequiredService<ITenantCache>(),
            (request, context, token) => outcomeUnknown
                // The fault's own text names the recipient and subject, as a Graph or transport message can; the service wraps a fault
                // of its send step so (GRAPH_SEND_FAILED, 500, the inner message in the detail).
                ? throw new SdapProblemException(
                    "GRAPH_SEND_FAILED", "Email Send Failed", $"Unexpected error: POST failed for {SecretTo} / {SecretSubject}: {SecretBody}", 500)
                : service.SendAsync(request, context, token),
            _world.Host.Documents.Object,
            logger,
            CancellationToken.None);
        // And the replay, which logs again.
        var replay = await SendEmailTool.RunAsync(
            ArgumentsOf(arguments),
            _world.CallerContext(),
            _world.Host.Services.GetRequiredService<ITenantCache>(),
            (request, context, token) => service.SendAsync(request, context, token),
            _world.Host.Documents.Object,
            logger,
            CancellationToken.None);

        (result.IsError == true).Should().Be(outcomeUnknown, Serialized(result));
        (replay.IsError == true).Should().Be(outcomeUnknown);
        _world.Host.EmailSender.Sent.Should().HaveCount(outcomeUnknown ? 0 : 1);

        // Must-fire control: the capture sees the tool's own lines (counts and outcome), or the absence below proves nothing.
        var everything = logger.Everything;
        logger.Entries.Should().NotBeEmpty();
        everything.Should().Contain(SendEmailTool.ToolName).And.Contain("recipient(s)");
        if (outcomeUnknown)
        {
            everything.Should().Contain("SdapProblemException", "the warning names the fault's type, never its text");
            everything.Should().Contain(SendEmailTool.OutcomeUnknownReasonCode);
        }

        foreach (var secret in new[] { SecretTo, SecretCc, "leakcheck", SecretSubject, "ZQ-SUBJECT-7731", SecretBody, "ZQ-BODY-7731", key, "zq-key-7731" })
        {
            everything.Should().NotContain(secret);
        }
    }

    // ---- helpers ---------------------------------------------------------------------------------------------------------------------

    private static string NewKey() => Guid.NewGuid().ToString("N");

    /// <summary>A send's arguments with a fresh retry key (one per test).</summary>
    private static Dictionary<string, object?> Arguments(string? key = null) => EmailToolsWorld.SendArguments(Matter, key ?? NewKey());

    private static string KeyOf(Dictionary<string, object?> arguments) => (string)arguments["idempotencyKey"]!;

    private static Dictionary<string, JsonElement> ArgumentsOf(object arguments) =>
        JsonSerializer.Deserialize<Dictionary<string, JsonElement>>(JsonSerializer.Serialize(arguments))!;

    private static string Serialized(CallToolResult result) => JsonSerializer.Serialize(result, McpJsonUtilities.DefaultOptions);

    private static string TextOf(CallToolResult result) => result.Content.OfType<TextContentBlock>().Single().Text;

    private static string? CommunicationIdOf(CallToolResult result) =>
        result.StructuredContent!.Value.GetProperty("communicationId").GetString();

    private static (string ReasonCode, int Status, string Message) ErrorOf(CallToolResult result)
    {
        result.IsError.Should().BeTrue(Serialized(result));
        var body = result.StructuredContent!.Value;
        return (body.GetProperty("reasonCode").GetString()!, body.GetProperty("status").GetInt32(), body.GetProperty("message").GetString()!);
    }

    /// <summary>
    /// The <c>GRAPH_SEND_FAILED</c> problem <see cref="EmailChannelSender"/> throws, with its <c>sendOutcome</c> (a string, as the sender
    /// stores it, or a JSON element).
    /// </summary>
    private static SdapProblemException GraphSendFailed(int status, object sendOutcome, string detail = "The mail service did not confirm that the email was sent.") =>
        new("GRAPH_SEND_FAILED", "Email Send Failed", detail, status,
            new Dictionary<string, object> { ["correlationId"] = "c", [EmailChannelSender.SendOutcomeExtension] = sendOutcome });

    private static SendCommunicationResponse SentResponse() => new()
    {
        CommunicationId = SentId,
        GraphMessageId = "graph-040",
        Status = CommunicationStatus.Send,
        SentAt = new DateTimeOffset(2026, 12, 1, 9, 0, 0, TimeSpan.Zero),
        From = "shared@firm.test",
    };

    /// <summary>What the retry key holds for the caller's call with <paramref name="key"/>, read from the same cache the tool uses.</summary>
    private async Task<SendEmailTool.RetryEntry?> StoredAsync(string key)
    {
        var http = _world.CallerContext();
        return await _world.Host.Services.GetRequiredService<ITenantCache>().GetAsync<SendEmailTool.RetryEntry>(
            McpIdempotency.TenantOf(http), SendEmailTool.RetryResource, McpIdempotency.RetryIdOf(http, key), McpIdempotency.CacheVersion);
    }

    /// <summary>A cache that is down: the key's lock, store and unlock throw; the read throws when <c>throwOnRead</c>, else finds nothing.</summary>
    private sealed class FaultingCache(bool throwOnRead) : ITenantCache
    {
        public int WriteCalls { get; private set; }

        public Task<T?> GetAsync<T>(string tenantId, string resource, string id, int version, string cacheInstance = "default", CancellationToken ct = default) =>
            throwOnRead ? throw new InvalidOperationException("cache read fault") : Task.FromResult<T?>(default);

        public Task SetAsync<T>(string tenantId, string resource, string id, int version, T value, TimeSpan? ttl = null, string cacheInstance = "default", CancellationToken ct = default)
        {
            WriteCalls++;
            throw new InvalidOperationException("cache write fault");
        }

        public Task RemoveAsync(string tenantId, string resource, string id, int version, string cacheInstance = "default", CancellationToken ct = default) =>
            throw new InvalidOperationException("cache fault");

        public Task<T> GetOrCreateAsync<T>(string tenantId, string resource, string id, int version, Func<CancellationToken, Task<T>> factory, TimeSpan? ttl = null, string cacheInstance = "default", CancellationToken ct = default) =>
            throw new InvalidOperationException("cache fault");

        public Task<bool> TrySetIfAbsentAsync<T>(string tenantId, string resource, string id, int version, T value, TimeSpan ttl, string cacheInstance = "default", CancellationToken ct = default) =>
            throw new InvalidOperationException("cache lock fault");

        public Task<bool> RemoveIfValueAsync<T>(string tenantId, string resource, string id, int version, T expected, string cacheInstance = "default", CancellationToken ct = default) =>
            throw new InvalidOperationException("cache unlock fault");
    }

    /// <summary>The real cache whose FIRST read faults (the tool's early retry-key read); everything after it is the real cache.</summary>
    private sealed class FirstReadFaultsCache(ITenantCache inner) : ITenantCache
    {
        private int _reads;

        public int ReadFaults { get; private set; }

        public Task<T?> GetAsync<T>(string tenantId, string resource, string id, int version, string cacheInstance = "default", CancellationToken ct = default)
        {
            if (Interlocked.Increment(ref _reads) == 1)
            {
                ReadFaults++;
                throw new InvalidOperationException("cache read fault");
            }

            return inner.GetAsync<T>(tenantId, resource, id, version, cacheInstance, ct);
        }

        public Task SetAsync<T>(string tenantId, string resource, string id, int version, T value, TimeSpan? ttl = null, string cacheInstance = "default", CancellationToken ct = default) =>
            inner.SetAsync(tenantId, resource, id, version, value, ttl, cacheInstance, ct);

        public Task RemoveAsync(string tenantId, string resource, string id, int version, string cacheInstance = "default", CancellationToken ct = default) =>
            inner.RemoveAsync(tenantId, resource, id, version, cacheInstance, ct);

        public Task<T> GetOrCreateAsync<T>(string tenantId, string resource, string id, int version, Func<CancellationToken, Task<T>> factory, TimeSpan? ttl = null, string cacheInstance = "default", CancellationToken ct = default) =>
            inner.GetOrCreateAsync(tenantId, resource, id, version, factory, ttl, cacheInstance, ct);

        public Task<bool> TrySetIfAbsentAsync<T>(string tenantId, string resource, string id, int version, T value, TimeSpan ttl, string cacheInstance = "default", CancellationToken ct = default) =>
            inner.TrySetIfAbsentAsync(tenantId, resource, id, version, value, ttl, cacheInstance, ct);

        public Task<bool> RemoveIfValueAsync<T>(string tenantId, string resource, string id, int version, T expected, string cacheInstance = "default", CancellationToken ct = default) =>
            inner.RemoveIfValueAsync(tenantId, resource, id, version, expected, cacheInstance, ct);
    }

    /// <summary>Records every log call: the formatted message, each structured state value, and the exception with its text.</summary>
    private sealed class RecordingLogger : ILogger
    {
        private readonly List<string> _entries = [];

        public IReadOnlyList<string> Entries
        {
            get
            {
                lock (_entries)
                {
                    return _entries.ToArray();
                }
            }
        }

        public string Everything => string.Join("\n", Entries);

        public IDisposable? BeginScope<TState>(TState state)
            where TState : notnull
        {
            lock (_entries)
            {
                _entries.Add("scope: " + state);
            }

            return null;
        }

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
        {
            var line = $"{logLevel}: {formatter(state, exception)}";
            if (state is IEnumerable<KeyValuePair<string, object?>> values)
            {
                line += " | state " + string.Join("; ", values.Select(v => $"{v.Key}={v.Value}"));
            }

            if (exception is not null)
            {
                line += " | exception " + exception;
            }

            lock (_entries)
            {
                _entries.Add(line);
            }
        }
    }
}
