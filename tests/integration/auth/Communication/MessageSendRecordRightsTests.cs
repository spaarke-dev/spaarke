using System.Security.Claims;
using System.ServiceModel;
using System.Text.Json;
using FluentAssertions;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Xrm.Sdk;
using Moq;
using Spaarke.Dataverse;
using Sprk.Bff.Api.Api.Filters;
using Sprk.Bff.Api.Infrastructure.Dataverse;
using Sprk.Bff.Api.Infrastructure.ExternalAccess;
using Sprk.Bff.Api.Services.Ai.Context;
using Sprk.Bff.Api.Services.Communication;
using Sprk.Bff.Api.Services.Communication.Access;
using Sprk.Bff.Api.Services.Communication.Engine;
using Sprk.Bff.Api.Services.Communication.Models;
using Sprk.Bff.Api.Services.Identity;
using Sprk.Bff.Api.Tests.Api.Communication;
using Xunit;

namespace Sprk.Bff.Api.Tests.Auth.Communication;

/// <summary>
/// Which record rights a send needs (#4319, #4641, #4654), asked of
/// <see cref="CommunicationRecordAuthorizationFilter.AuthorizeSendAsCallerAsync"/> directly: the REAL gate, thread read service, access
/// filter and core-record resolver, substituted only at the Dataverse seams. That the gate is attached to the route, and what the route then
/// sends, is <c>CommunicationRecordAuthorizationContractTests</c>' subject.
/// </summary>
/// <remarks>
/// These rules are repeated here, without a host, because the nightly mutation run leaves the contract tests out (each boots the API,
/// <c>scripts/ci/run-stryker.sh</c>): without this class a broken rule in the filter is reported as untested (#1821).
/// </remarks>
[Trait("Category", "Security")]
public sealed class MessageSendRecordRightsTests
{
    private const string CommunicationSet = "sprk_communications";
    private const string ThreadSet = "sprk_communicationthreads";
    private const string MatterSet = "sprk_matters";
    private const string InvoiceSet = "sprk_invoices";
    private const string WorkAssignmentSet = "sprk_workassignments";
    private const string EventSet = "sprk_events";
    private const string FamilySet = "sprk_ipfamilies";
    private const AccessRights ReadAndAppendTo = AccessRights.Read | AccessRights.AppendTo;
    private const int RecordDoesNotExist = unchecked((int)0x80040217);

    private readonly FakeImpersonatedQuery _query = new();
    private readonly RecordingProbe _probe = new();
    private readonly ScriptedCoreRecords _coreRecords = new();
    private readonly WarningLog _log = new();
    private bool _coreRecordResolverRegistered = true;
    private HttpContext? _http;

    // ── A Message that names no thread: Read and AppendTo on every record it is filed under ──

    [Theory]
    [InlineData(AccessRights.None, false)]
    [InlineData(AccessRights.Read, false)]
    [InlineData(AccessRights.AppendTo, false)]
    [InlineData(ReadAndAppendTo, true)]
    public async Task AMessageNamingARecord_NeedsReadAndAppendToOnIt(AccessRights held, bool allowed)
    {
        var matter = Held(MatterSet, held);

        ShouldBe(await SendAsync(Message(("sprk_matter", matter))), allowed);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task AMessageNamingTwoRecords_NeedsBothRightsOnBoth(bool missingOnTheFirst)
    {
        var (readable, unreadable) = (Held(MatterSet, ReadAndAppendTo), Held(MatterSet, AccessRights.AppendTo));
        var (first, second) = missingOnTheFirst ? (unreadable, readable) : (readable, unreadable);

        ShouldBe(await SendAsync(Message(("sprk_matter", first), ("sprk_matter", second))), allowed: false);
    }

    [Fact]
    public async Task AnEmailNamingARecord_NeedsAppendToOnly()
    {
        var matter = Held(MatterSet, AccessRights.AppendTo);

        ShouldBe(await SendAsync(Email(("sprk_matter", matter))), allowed: true);
    }

    [Fact]
    public async Task AnEmailNamingTwoRecords_NeedsAppendToOnBoth()
    {
        var (fileable, readOnly) = (Held(MatterSet, AccessRights.AppendTo), Held(MatterSet, AccessRights.Read));

        ShouldBe(await SendAsync(Email(("sprk_matter", fileable), ("sprk_matter", readOnly))), allowed: false);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task AMessageWithNoRecord_AsksNothing(bool emptyList)
    {
        var access = await SendAsync(Message() with { Associations = emptyList ? [] : null });

        ShouldBe(access, allowed: true);
        _probe.Calls.Should().BeEmpty();
        _coreRecords.Reads.Should().BeEmpty();
    }

    // ── The answers are kept for the send, which names the record only to a sender who may read it (#4898) ──

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task TheRightsAnsweredOnEveryRecord_AreKeptForTheSend(bool message)
    {
        var (first, second) = (Held(MatterSet, ReadAndAppendTo), Held(MatterSet, ReadAndAppendTo | AccessRights.Write));
        (string, Guid)[] records = [("sprk_matter", first), ("sprk_matter", second)];

        ShouldBe(await SendAsync(message ? Message(records) : Email(records)), allowed: true);

        CommunicationRecordAuthorizationFilter.RightsAnsweredFor(_http!, MatterSet, first).Should().Be(ReadAndAppendTo);
        CommunicationRecordAuthorizationFilter.RightsAnsweredFor(_http!, MatterSet, second).Should().Be(ReadAndAppendTo | AccessRights.Write);
        CommunicationRecordAuthorizationFilter.RightsAnsweredFor(_http!, MatterSet, Guid.NewGuid()).Should().BeNull("it was not asked");
    }

    [Fact]
    public async Task AnEmail_WithFewerAnswersThanRecords_IsRefused_AndKeepsNone()
    {
        var (first, second) = (Held(MatterSet, AccessRights.AppendTo), Held(MatterSet, AccessRights.AppendTo));
        _probe.LeaveOutTheLastAnswer = true;

        ShouldBe(await SendAsync(Email(("sprk_matter", first), ("sprk_matter", second))), allowed: false);

        CommunicationRecordAuthorizationFilter.RightsAnsweredFor(_http!, MatterSet, first).Should().BeNull();
    }

    // ── A right that was not answered is the 503, never a 403 and never allowed ──

    [Fact]
    public async Task ARightThatWasNotAnswered_IsTheTryAgain503_AndIsLogged()
    {
        var matter = Held(MatterSet, ReadAndAppendTo);
        _probe.DoNotAnswer(matter);

        var access = await SendAsync(Message(("sprk_matter", matter)));

        ShouldBeNotAnswered(access);
        access.Exception!.Title.Should().Be("Access could not be checked");
        access.Detail.Should().Be(
            "Nothing was sent or created: your access to the record could not be checked right now. Try again in a moment.");
        _log.Lines.Should().ContainSingle(l => l.Contains("was not answered; nothing is written (503)"));
    }

    [Fact]
    public async Task ARightsQuestionThatFaults_IsThe503_AndTheLogNamesTheTableAsked()
    {
        var matter = Held(MatterSet, ReadAndAppendTo);
        _probe.ThrowOnEveryCall = new HttpRequestException("RetrievePrincipalAccess faulted");

        ShouldBeNotAnswered(await SendAsync(Message(("sprk_matter", matter))));

        _log.Lines.Should().ContainSingle(l => l.Contains($"rights on {MatterSet} faulted"));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task AMissingRight_DecidesOverOneThatWasNotAnswered(bool unansweredFirst)
    {
        var (unanswered, missing) = (Guid.NewGuid(), Held(MatterSet, AccessRights.AppendTo));
        _probe.DoNotAnswer(unanswered);
        var (first, second) = unansweredFirst ? (unanswered, missing) : (missing, unanswered);

        ShouldBe(await SendAsync(Message(("sprk_matter", first), ("sprk_matter", second))), allowed: false);
    }

    // ── The core record of the first association (an invoice's matter) ──

    [Theory]
    [InlineData(AccessRights.AppendTo, false)]
    [InlineData(ReadAndAppendTo, true)]
    public async Task AMessageNamingAnInvoiceOfAMatter_NeedsBothRightsOnTheMatterToo(AccessRights onTheMatter, bool allowed)
    {
        var invoice = Held(InvoiceSet, ReadAndAppendTo);
        _coreRecords.MatterOf[invoice] = Held(MatterSet, onTheMatter);

        ShouldBe(await SendAsync(Message(("sprk_invoice", invoice))), allowed);
    }

    /// <summary>The IP family is no table a caller may name, so it is addressed by the core-record step itself.</summary>
    [Theory]
    [InlineData(AccessRights.AppendTo, false)]
    [InlineData(ReadAndAppendTo, true)]
    public async Task AMessageNamingATaskOfAFamily_NeedsBothRightsOnTheFamilyToo(AccessRights onTheFamily, bool allowed)
    {
        var task = Held(EventSet, ReadAndAppendTo);
        var family = _coreRecords.IpFamilyOf[task] = Held(FamilySet, onTheFamily);

        ShouldBe(await SendAsync(Message(("sprk_event", task))), allowed);

        _probe.Calls.Should().Contain($"rights {FamilySet}({family})");
    }

    [Fact]
    public async Task ARecordTheCallerMayNotUse_IsRefusedBeforeItsCoreRecordIsLookedUp()
    {
        var invoice = Held(InvoiceSet, AccessRights.AppendTo);
        _coreRecords.MatterOf[invoice] = Held(MatterSet, ReadAndAppendTo);

        ShouldBe(await SendAsync(Message(("sprk_invoice", invoice))), allowed: false);

        _coreRecords.Reads.Should().BeEmpty();
    }

    /// <summary>A core record that can never be derived is the 403; one that was not answered this time is the 503.</summary>
    [Fact]
    public async Task ARecordWhoseCoreRecordCanNeverBeDerived_IsThe403()
    {
        var invoice = Held(InvoiceSet, ReadAndAppendTo);
        _coreRecords.Fault = new FaultException<OrganizationServiceFault>(
            new OrganizationServiceFault { ErrorCode = RecordDoesNotExist, Message = "sprk_invoice Does Not Exist" }, "Does Not Exist");

        ShouldBe(await SendAsync(Message(("sprk_invoice", invoice))), allowed: false);
    }

    [Fact]
    public async Task ARecordWhoseCoreRecordWasNotAnswered_IsThe503()
    {
        var invoice = Held(InvoiceSet, ReadAndAppendTo);
        _coreRecords.Fault = new TimeoutException("Dataverse did not answer");

        ShouldBeNotAnswered(await SendAsync(Message(("sprk_invoice", invoice))));
    }

    [Fact]
    public async Task ACoreRecordLookupThatFaults_IsThe503_AndTheLogNamesTheCheck()
    {
        var invoice = Held(InvoiceSet, ReadAndAppendTo);
        _coreRecordResolverRegistered = false;

        ShouldBeNotAnswered(await SendAsync(Message(("sprk_invoice", invoice))));

        _log.Lines.Should().ContainSingle(l => l.Contains("core record of the first association faulted"));
    }

    // ── #4654: the core record is not asked when the Message joins the named record's own thread ──

    /// <summary>An invoice comes before its work assignment, so the Message joins the invoice's thread and its members may write in it.</summary>
    [Fact]
    public async Task AMessageNamingAnInvoiceOfAWorkAssignment_AsksNothingOnTheWorkAssignment()
    {
        var invoice = Held(InvoiceSet, ReadAndAppendTo);
        _coreRecords.WorkAssignmentOf[invoice] = Guid.NewGuid();

        ShouldBe(await SendAsync(Message(("sprk_invoice", invoice))), allowed: true);

        _probe.Calls.Should().NotContain(c => c.Contains(WorkAssignmentSet));
    }

    /// <summary>One record that comes first (here the matter) is enough for the Message to join another thread.</summary>
    [Fact]
    public async Task AMessageNamingAnInvoiceOfAMatterAndAWorkAssignment_NeedsTheWorkAssignmentToo()
    {
        var invoice = Held(InvoiceSet, ReadAndAppendTo);
        _coreRecords.MatterOf[invoice] = Held(MatterSet, ReadAndAppendTo);
        _coreRecords.WorkAssignmentOf[invoice] = Held(WorkAssignmentSet, AccessRights.AppendTo);

        ShouldBe(await SendAsync(Message(("sprk_invoice", invoice))), allowed: false);
    }

    /// <summary>A record copied from another communication may come first, so with one the work assignment is asked.</summary>
    [Theory]
    [InlineData(AccessRights.None, false)]
    [InlineData(ReadAndAppendTo, true)]
    public async Task AMessageThatAlsoCopiesARecord_NeedsTheWorkAssignmentToo(AccessRights onTheWorkAssignment, bool allowed)
    {
        var invoice = Held(InvoiceSet, ReadAndAppendTo);
        _coreRecords.WorkAssignmentOf[invoice] = Held(WorkAssignmentSet, onTheWorkAssignment);
        var source = VisibleCommunication(("sprk_regardingmatter", Held(MatterSet, ReadAndAppendTo)));

        ShouldBe(await SendAsync(Message(("sprk_invoice", invoice)) with { InheritRegardingFromCommunicationId = source }), allowed);
    }

    // ── Records copied from another communication ──

    [Theory]
    [InlineData(AccessRights.AppendTo, false)]
    [InlineData(ReadAndAppendTo, true)]
    public async Task AMessageThatCopiesARecord_NeedsBothRightsOnIt_AndTheReadSelectsEveryFilingLookup(AccessRights held, bool allowed)
    {
        var matter = Held(MatterSet, held);
        var source = VisibleCommunication(("sprk_regardingmatter", matter));

        ShouldBe(await SendAsync(Message() with { InheritRegardingFromCommunicationId = source }), allowed);

        _probe.Calls.Should().Equal($"rights {MatterSet}({matter})");
        var select = _query.Calls.Single(c => c.Set == CommunicationSet).OData!.Split("$select=")[1].Split('&')[0].Split(',');
        select.Should().Contain(RegardingFieldMap.FilingRegardingFields.Select(field => $"_{field}_value"));
    }

    /// <summary>The send cannot address an IP right or family as a copied record (until #4023): the route's 403, not a fault.</summary>
    [Theory]
    [InlineData("sprk_regardingipright")]
    [InlineData("sprk_regardingipfamily")]
    public async Task AMessageThatCopiesAnIpRecord_IsThe403(string column)
    {
        var source = VisibleCommunication((column, Guid.NewGuid()));

        ShouldBe(await SendAsync(Message() with { InheritRegardingFromCommunicationId = source }), allowed: false);

        _probe.Calls.Should().BeEmpty();
    }

    // ── A send into a thread ──

    [Theory]
    [InlineData(AccessRights.None, false)]
    [InlineData(AccessRights.Read, false)]
    [InlineData(AccessRights.AppendTo, false)]
    [InlineData(ReadAndAppendTo, true)]
    public async Task AMessageIntoARecordsThread_NeedsBothRightsOnThatRecord(AccessRights held, bool allowed)
    {
        var thread = VisibleThreadOn(Held(MatterSet, held));

        ShouldBe(await SendAsync(Message() with { ThreadId = thread }), allowed);
    }

    [Theory]
    [InlineData(ReadAndAppendTo, ReadAndAppendTo, true)]
    [InlineData(ReadAndAppendTo, AccessRights.AppendTo, false)]
    [InlineData(ReadAndAppendTo, AccessRights.None, false)]
    [InlineData(AccessRights.AppendTo, ReadAndAppendTo, false)]
    [InlineData(AccessRights.None, ReadAndAppendTo, false)]
    public async Task AMessageIntoARecordsThread_ThatNamesAnotherRecord_NeedsBothRightsOnBoth(
        AccessRights onTheThreadsRecord, AccessRights onTheNamedRecord, bool allowed)
    {
        var thread = VisibleThreadOn(Held(MatterSet, onTheThreadsRecord));
        var named = Held(MatterSet, onTheNamedRecord);

        ShouldBe(await SendAsync(Message(("sprk_matter", named)) with { ThreadId = thread }), allowed);
    }

    /// <summary>The core record is not asked for a Message into a thread: a member of the thread's record may reply without it.</summary>
    [Fact]
    public async Task AMessageIntoAnInvoicesThread_DoesNotLookUpTheInvoicesMatter()
    {
        var invoice = Held(InvoiceSet, ReadAndAppendTo);
        _coreRecords.MatterOf[invoice] = Guid.NewGuid();
        var thread = VisibleThreadOn(invoice, "sprk_regardinginvoice");

        ShouldBe(await SendAsync(Message(("sprk_invoice", invoice)) with { ThreadId = thread }), allowed: true);

        _coreRecords.Reads.Should().BeEmpty();
    }

    [Theory]
    [InlineData(false, AccessRights.AppendTo, true)]
    [InlineData(false, AccessRights.Read, false)]
    [InlineData(true, AccessRights.AppendTo, true)]
    [InlineData(true, AccessRights.Read, false)]
    public async Task AnEmailIntoARecordsThread_WithNoRecordOfItsOwn_NeedsAppendToOnTheThreadsRecord(
        bool emptyList, AccessRights held, bool allowed)
    {
        var thread = VisibleThreadOn(Held(MatterSet, held));

        ShouldBe(await SendAsync(Email() with { ThreadId = thread, Associations = emptyList ? [] : null }), allowed);
    }

    [Theory]
    [InlineData(AccessRights.AppendTo, AccessRights.AppendTo, true)]
    [InlineData(AccessRights.Read, AccessRights.AppendTo, false)]
    [InlineData(AccessRights.None, AccessRights.AppendTo, false)]
    [InlineData(AccessRights.AppendTo, AccessRights.Read, false)]
    public async Task AnEmailIntoARecordsThread_WithARecordOfItsOwn_NeedsAppendToOnBoth(
        AccessRights onTheThreadsRecord, AccessRights onTheNamedRecord, bool allowed)
    {
        var threadsRecord = Held(MatterSet, onTheThreadsRecord);
        var thread = VisibleThreadOn(threadsRecord);
        var named = Held(MatterSet, onTheNamedRecord);

        ShouldBe(await SendAsync(Email(("sprk_matter", named)) with { ThreadId = thread }), allowed);

        _probe.Calls.Should().BeEquivalentTo([$"rights {MatterSet}({named})", $"rights {MatterSet}({threadsRecord})"]);
    }

    // ── Arrangement ──

    private Guid Held(string entitySet, AccessRights rights)
    {
        var id = Guid.NewGuid();
        _probe.Grant(entitySet, id, rights);
        return id;
    }

    private static SendCommunicationRequest Message(params (string Type, Guid Id)[] records) =>
        Email(records) with { CommunicationType = CommunicationType.Message };

    private static SendCommunicationRequest Email(params (string Type, Guid Id)[] records) => new()
    {
        To = ["someone@example.com"],
        Subject = "Subject",
        Body = "Body",
        CommunicationType = CommunicationType.Email,
        Associations = records.Length == 0
            ? null
            : records.Select(r => new CommunicationAssociation { EntityType = r.Type, EntityId = r.Id }).ToArray(),
    };

    /// <summary>A thread the caller sees, filed under <paramref name="record"/>; every other regarding lookup is an explicit null.</summary>
    private Guid VisibleThreadOn(Guid record, string column = "sprk_regardingmatter")
    {
        var thread = Guid.NewGuid();
        var row = RegardingFieldMap.ThreadRegardingColumns.ToDictionary(
            field => $"_{field}_value", field => field == column ? (object?)record.ToString() : null);
        row["sprk_communicationthreadid"] = thread.ToString();
        _query.Visible(ThreadSet, thread, JsonSerializer.Serialize(row));
        return thread;
    }

    /// <summary>A communication the caller sees, filed under <paramref name="filing"/> only.</summary>
    private Guid VisibleCommunication((string Column, Guid Id) filing)
    {
        var communication = Guid.NewGuid();
        var row = RegardingFieldMap.FilingRegardingFields.ToDictionary(
            field => $"_{field}_value", field => field == filing.Column ? (object?)filing.Id.ToString() : null);
        row["sprk_communicationid"] = communication.ToString();
        row["sprk_isinternalonly"] = false;
        row["sprk_privilegeclassification"] = 100000000;
        _query.Visible(CommunicationSet, communication, JsonSerializer.Serialize(row));
        return communication;
    }

    private Task<CommunicationSendAccess> SendAsync(SendCommunicationRequest request)
    {
        var callers = new Mock<ICallerSystemUserResolver>();
        callers.Setup(r => r.ResolveAsync(It.IsAny<ClaimsPrincipal?>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(CallerSystemUserResolution.Resolved(Guid.NewGuid().ToString("D")));
        var identity = new Mock<ISystemUserIdentityResolver>();
        identity.Setup(i => i.IsExternalAsync(It.IsAny<Guid>(), It.IsAny<CancellationToken>())).ReturnsAsync(false);

        var services = new ServiceCollection()
            .AddSingleton<ILogger<CommunicationRecordAuthorizationFilter>>(_log)
            .AddSingleton(callers.Object)
            .AddSingleton<CallerRecordAccessProbe>(_probe)
            .AddSingleton(new CommunicationThreadReadService(
                _query, new CommunicationAccessFilter(NullLogger<CommunicationAccessFilter>.Instance), callers.Object, identity.Object,
                NullLogger<CommunicationThreadReadService>.Instance));
        if (_coreRecordResolverRegistered)
            services.AddSingleton(_coreRecords.Resolver());

        var http = new DefaultHttpContext
        {
            RequestServices = services.BuildServiceProvider(),
            User = new ClaimsPrincipal(new ClaimsIdentity(
                [new Claim("oid", Guid.NewGuid().ToString()), new Claim("scp", "user_impersonation")], "Test")),
        };
        http.Request.Headers.Authorization = "Bearer caller-token";
        _http = http;
        return CommunicationRecordAuthorizationFilter.AuthorizeSendAsCallerAsync(http, request, CancellationToken.None);
    }

    private static void ShouldBe(CommunicationSendAccess access, bool allowed)
    {
        access.IsAllowed.Should().Be(allowed);
        if (allowed)
            return;
        access.Status.Should().Be(StatusCodes.Status403Forbidden);
        access.ReasonCode.Should().Be(CommunicationRecordAuthorizationFilter.SendDenyReasonCode);
    }

    private static void ShouldBeNotAnswered(CommunicationSendAccess access)
    {
        access.IsAllowed.Should().BeFalse();
        access.Status.Should().Be(StatusCodes.Status503ServiceUnavailable);
        access.ReasonCode.Should().Be(CommunicationRecordAuthorizationFilter.AccessCheckUnavailableCode);
    }

    private sealed class WarningLog : ILogger<CommunicationRecordAuthorizationFilter>
    {
        public List<string> Lines { get; } = [];

        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(
            LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
        {
            if (logLevel == LogLevel.Warning)
                Lines.Add(formatter(state, exception));
        }
    }
}
