using System.Security.Claims;
using System.Text.Json.Nodes;
using FluentAssertions;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Moq;
using Spaarke.Core.Auth;
using Sprk.Bff.Api.Api.Rules;
using Sprk.Bff.Api.Services.Ai.Context;
using Sprk.Bff.Api.Services.Identity;
using Sprk.Bff.Api.Services.Rules.Evaluation;
using Sprk.Bff.Api.Services.Rules.Execution.Outcomes.Fields;
using Xunit;

namespace Sprk.Bff.Api.Tests.Api.Rules;

/// <summary>
/// spaarke-rules-engine-r1 task 422 (uac-r2 K1): the accept route's internal-caller filter (<see cref="RulesEndpoints.RequireInternalCallerAsync"/>) over
/// the one externality definition, and the answer an acceptance's result maps to (<see cref="RulesEndpoints.HeldChangeAcceptResult"/>). The record
/// filters and the real service are exercised end to end in <c>tests/integration/auth/Rules/HeldChangeAcceptAuthTests.cs</c>.
/// </summary>
public sealed class RulesFieldOutcomesEndpointsTests
{
    private static readonly Guid Person = Guid.Parse("42200000-0000-4000-8000-000000000001");
    private static readonly Guid HeldChange = Guid.Parse("42200000-0000-4000-8000-0000000000c1");
    private static readonly Guid Target = Guid.Parse("42200000-0000-4000-8000-0000000000e1");

    private readonly Mock<ICallerSystemUserResolver> _callers = new(MockBehavior.Strict);
    private readonly Mock<ISystemUserIdentityResolver> _identities = new(MockBehavior.Strict);

    // ── Filter 1: internal callers only ──

    [Fact(DisplayName = "422 K1: an internal user passes the filter, and their systemuserid is published for the handler")]
    public async Task InternalUser_Passes_AndIsPublished()
    {
        Resolves(Person);
        _identities.Setup(i => i.IsExternalAsync(Person, It.IsAny<CancellationToken>())).ReturnsAsync(false);

        var (result, nextCalled, http) = await RunFilterAsync();

        nextCalled.Should().BeTrue();
        result.Should().Be("next");
        http.Items[RulesEndpoints.HeldChangeAcceptorItemKey].Should().Be(Person);
    }

    [Fact(DisplayName = "422 K1: an external (sprk_isexternal) systemuser is refused with 403 internal_callers_only, before any record check")]
    public async Task FlaggedExternalUser_Is403()
    {
        Resolves(Person);
        _identities.Setup(i => i.IsExternalAsync(Person, It.IsAny<CancellationToken>())).ReturnsAsync(true);

        var (result, nextCalled, http) = await RunFilterAsync();

        nextCalled.Should().BeFalse();
        (await ReasonCodeOf(result, StatusCodes.Status403Forbidden)).Should().Be(RulesEndpoints.InternalCallersOnlyReasonCode);
        http.Items.ContainsKey(RulesEndpoints.HeldChangeAcceptorItemKey).Should().BeFalse();
    }

    [Fact(DisplayName = "422 K1: a contact (no active systemuser for the token's oid) is refused with 403 internal_callers_only")]
    public async Task Contact_Is403()
    {
        _callers.Setup(c => c.ResolveAsync(It.IsAny<ClaimsPrincipal?>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(CallerSystemUserResolution.Unresolved("no-matching-systemuser"));

        var (result, nextCalled, _) = await RunFilterAsync();

        nextCalled.Should().BeFalse();
        (await ReasonCodeOf(result, StatusCodes.Status403Forbidden)).Should().Be(RulesEndpoints.InternalCallersOnlyReasonCode);
    }

    public static TheoryData<string> Faults() => new() { "lookup-failed", "resolver-timeout", "flag-read-fault" };

    [Theory(DisplayName = "422 K1 (fail closed): a fault or timeout deciding who the caller is refuses with 403, never passes")]
    [MemberData(nameof(Faults))]
    public async Task ExternalityFault_FailsClosed(string fault)
    {
        switch (fault)
        {
            case "lookup-failed":
                _callers.Setup(c => c.ResolveAsync(It.IsAny<ClaimsPrincipal?>(), It.IsAny<CancellationToken>()))
                    .ReturnsAsync(CallerSystemUserResolution.Unresolved(CallerExternality.LookupFailedReason));
                break;
            case "resolver-timeout":
                _callers.Setup(c => c.ResolveAsync(It.IsAny<ClaimsPrincipal?>(), It.IsAny<CancellationToken>()))
                    .ThrowsAsync(new TaskCanceledException("the lookup timed out"));
                break;
            default:
                Resolves(Person);
                _identities.Setup(i => i.IsExternalAsync(Person, It.IsAny<CancellationToken>())).ThrowsAsync(new TimeoutException("flag read"));
                break;
        }

        var (result, nextCalled, http) = await RunFilterAsync();

        nextCalled.Should().BeFalse();
        (await ReasonCodeOf(result, StatusCodes.Status403Forbidden)).Should().Be(AuthorizationResult.SystemFailureReasonCode);
        http.Items.ContainsKey(RulesEndpoints.HeldChangeAcceptorItemKey).Should().BeFalse();
    }

    // ── The answer for an acceptance's result ──

    [Fact(DisplayName = "422 D-422-10: a readable row that is not a held change, not the engine's alone, or for another row is one 409 not_acceptable, byte for byte")]
    public async Task NotAcceptable_IsOne409_ThatNeverSaysWhich()
    {
        var notHeld = await BodyOf(new FieldWriteResult(FieldWriteOutcome.Refused, AcceptHeldChangeService.NotAHeldChangeCode, string.Empty));
        var anotherRow = await BodyOf(new FieldWriteResult(FieldWriteOutcome.Refused, AcceptHeldChangeService.HeldChangeTargetMismatchCode, "sprk_finalduedate"));
        var notIntact = await BodyOf(new FieldWriteResult(FieldWriteOutcome.Refused, AcceptHeldChangeService.HeldChangeNotIntactCode, string.Empty));

        notHeld.Status.Should().Be(StatusCodes.Status409Conflict);
        JsonNode.Parse(notHeld.Body)!["errorCode"]!.GetValue<string>().Should().Be(RulesEndpoints.HeldChangeNotAcceptableCode);
        anotherRow.Should().Be(notHeld);
        notIntact.Should().Be(notHeld);
        anotherRow.Body.Should().NotContain(Target.ToString()).And.NotContain(HeldChange.ToString()).And.NotContain("sprk_finalduedate")
            .And.NotContain("mismatch").And.NotContain("intact");
    }

    [Fact(DisplayName = "422: a held change that vanished after the filters is the filters' uniform 404")]
    public async Task VanishedAfterTheFilters_IsTheUniform404()
    {
        var absent = await BodyOf(new FieldWriteResult(FieldWriteOutcome.NotFound, null, string.Empty));

        absent.Status.Should().Be(StatusCodes.Status404NotFound);
        absent.Body.Should().Contain("sdap.access.deny.record_unavailable");
    }

    [Theory(DisplayName = "422: a closed or stale held change is a 409 carrying its code")]
    [InlineData(AcceptHeldChangeService.HeldChangeClosedCode)]
    [InlineData(AcceptHeldChangeService.HeldChangeStaleCode)]
    public async Task ClosedOrStale_Is409(string code)
    {
        var answer = await BodyOf(new FieldWriteResult(FieldWriteOutcome.Refused, code, "sprk_finalduedate"));

        answer.Status.Should().Be(StatusCodes.Status409Conflict);
        JsonNode.Parse(answer.Body)!["errorCode"]!.GetValue<string>().Should().Be(code);
    }

    [Fact(DisplayName = "422: a written acceptance is 200 with the held change, the row and the field (no value)")]
    public async Task Written_Is200()
    {
        var answer = await BodyOf(new FieldWriteResult(FieldWriteOutcome.Written, null, "sprk_finalduedate"));

        answer.Status.Should().Be(StatusCodes.Status200OK);
        var body = JsonNode.Parse(answer.Body)!;
        body["heldChangeId"]!.GetValue<Guid>().Should().Be(HeldChange);
        body["targetId"]!.GetValue<Guid>().Should().Be(Target);
        body["field"]!.GetValue<string>().Should().Be("sprk_finalduedate");
        body.AsObject().ContainsKey("note").Should().BeFalse("task 405n: a note is there only when there is one");
    }

    [Fact(DisplayName = "405n: a renewal date accepted while the comparison does not decide carries the comparison's code as a note")]
    public async Task WrittenWithANote_Is200()
    {
        var answer = await BodyOf(new FieldWriteResult(FieldWriteOutcome.Written, null, "sprk_duedate") { Note = RenewalItemCodes.OutOfDate });

        answer.Status.Should().Be(StatusCodes.Status200OK);
        JsonNode.Parse(answer.Body)!["note"]!.GetValue<string>().Should().Be("rules.renewal.item_out_of_date");
    }

    [Fact(DisplayName = "405n: a renewal date whose comparison is not available is a 503 with its own code, and says nothing of being out of date")]
    public async Task RenewalUnavailable_Is503()
    {
        var answer = await BodyOf(new FieldWriteResult(FieldWriteOutcome.Refused, RenewalItemCodes.Unavailable, "sprk_duedate"));

        answer.Status.Should().Be(StatusCodes.Status503ServiceUnavailable);
        var body = JsonNode.Parse(answer.Body)!;
        body["errorCode"]!.GetValue<string>().Should().Be("rules.renewal.unavailable");
        body["detail"]!.GetValue<string>().Should().Be(RenewalItemCodes.UnavailableText).And.NotContain("out of date");
    }

    [Theory(DisplayName = "405d: a renewal date that is out of date, or whose right was reinstated after its period, is a 409 with its own code and text, and names the item with its version now")]
    [InlineData("rules.renewal.item_out_of_date", "enter the date by hand")]
    [InlineData("rules.renewal.held_item_not_needed", "was reinstated after this renewal period")]
    [InlineData("rules.renewal.outcome_cannot_tell", "Ask an administrator to check the renewal's records.")]
    [InlineData("rules.renewal.source_action_deleted", "the Action it came from was deleted")]
    public async Task RenewalNotTaken_Is409(string code, string says)
    {
        var answer = await BodyOf(new FieldWriteResult(FieldWriteOutcome.Refused, code, "sprk_duedate")
        {
            Now = new HeldChangeNow(HeldChange, "Annuity 4", "12", new DateOnly(2027, 3, 1)),
        });

        answer.Status.Should().Be(StatusCodes.Status409Conflict);
        var body = JsonNode.Parse(answer.Body)!;
        body["errorCode"]!.GetValue<string>().Should().Be(code);
        body["detail"]!.GetValue<string>().Should().Contain(says).And.NotContain("settled").And.NotContainEquivalentOf("missed");
        body["detail"]!.GetValue<string>().Contains("The next calculation", StringComparison.Ordinal).Should().Be(code == "rules.renewal.item_out_of_date");
        answer.Body.Should().Contain("Annuity 4").And.Contain(HeldChange.ToString("D"));
    }

    [Fact(DisplayName = "405h must-fire: a held change that is not verified is a 422 with its code and a text that says so and whom to ask; no reason, field or value")]
    public async Task NotVerified_Is422_InPlainWords()
    {
        var answer = await BodyOf(new FieldWriteResult(FieldWriteOutcome.Refused, "rules.exec.seal_refused", "sprk_finalduedate"));

        answer.Status.Should().Be(StatusCodes.Status422UnprocessableEntity);
        var body = JsonNode.Parse(answer.Body)!;
        body["errorCode"]!.GetValue<string>().Should().Be("rules.exec.seal_refused");
        body["detail"]!.GetValue<string>().Should().Be(
            "This held change cannot be applied: the rules engine cannot use the Task, because its record is not verified. Ask the rules administrator.");
        answer.Body.Should().NotContain("sprk_finalduedate").And.NotContain("mismatch").And.NotContainEquivalentOf("missed");
    }

    [Fact(DisplayName = "405ad: a held date that waits because of a record it is about is a 422 with its code and the general text; it names no record")]
    public async Task HeldSecureWaiting_Is422_AndNamesNothing()
    {
        var answer = await BodyOf(new FieldWriteResult(FieldWriteOutcome.Refused, "rules.field.held_secure_waiting", "sprk_duedate"));

        answer.Status.Should().Be(StatusCodes.Status422UnprocessableEntity);
        var body = JsonNode.Parse(answer.Body)!;
        body["errorCode"]!.GetValue<string>().Should().Be("rules.field.held_secure_waiting");
        body["detail"]!.GetValue<string>().Should().Be("This held change cannot be applied to the record.");
        body.AsObject().Select(p => p.Key).Should().BeSubsetOf(["type", "title", "status", "detail", "errorCode", "traceId"]);
    }

    private void Resolves(Guid systemUserId) =>
        _callers.Setup(c => c.ResolveAsync(It.IsAny<ClaimsPrincipal?>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(CallerSystemUserResolution.Resolved(systemUserId.ToString("D")));

    private async Task<(object? Result, bool NextCalled, HttpContext Http)> RunFilterAsync()
    {
        var services = new ServiceCollection().AddLogging()
            .AddSingleton(_callers.Object)
            .AddSingleton(_identities.Object)
            .BuildServiceProvider();
        var http = new DefaultHttpContext
        {
            RequestServices = services,
            User = new ClaimsPrincipal(new ClaimsIdentity([new Claim("oid", Guid.NewGuid().ToString())], "Test")),
        };
        var nextCalled = false;
        var result = await RulesEndpoints.RequireInternalCallerAsync(new DefaultEndpointFilterInvocationContext(http), _ =>
        {
            nextCalled = true;
            return ValueTask.FromResult<object?>("next");
        });
        return (result, nextCalled, http);
    }

    private static async Task<string> ReasonCodeOf(object? result, int status)
    {
        var (actual, body) = await ExecuteAsync(result.Should().BeAssignableTo<IResult>().Subject, "trace-1");
        actual.Should().Be(status);
        return JsonNode.Parse(body)!["reasonCode"]!.GetValue<string>();
    }

    private static async Task<(int Status, string Body)> BodyOf(FieldWriteResult result)
    {
        var http = Context("trace-1");
        return await ExecuteAsync(RulesEndpoints.HeldChangeAcceptResult(result, HeldChange, Target, http), "trace-1");
    }

    private static DefaultHttpContext Context(string traceId) => new()
    {
        RequestServices = new ServiceCollection().AddLogging().BuildServiceProvider(),
        TraceIdentifier = traceId,
    };

    private static async Task<(int Status, string Body)> ExecuteAsync(IResult result, string traceId)
    {
        var http = Context(traceId);
        http.Response.Body = new MemoryStream();
        await result.ExecuteAsync(http);
        http.Response.Body.Position = 0;
        return (http.Response.StatusCode, await new StreamReader(http.Response.Body).ReadToEndAsync());
    }
}
