using System.Net;
using System.Net.Http.Headers;
using System.Text.Json.Nodes;
using FluentAssertions;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Spaarke.Core.Auth;
using Spaarke.Core.Auth.Rules;
using Spaarke.Dataverse;
using Sprk.Bff.Api.Api.Filters;
using Sprk.Bff.Api.Infrastructure.Errors;
using Sprk.Bff.Api.Infrastructure.ExternalAccess;
using Sprk.Bff.Api.Tests.Api.Finance;
using Xunit;

namespace Sprk.Bff.Api.Tests.Api.Filters;

/// <summary>
/// <see cref="FinanceDenial.UniformNotFoundForRecord"/> (ebilling-r1 task 123, inverted in fix round 1): exactly two deny reasons keep their 403
/// <c>reasonCode</c> (<c>internal_callers_only</c> and <c>system_failure</c>); EVERY other deny reason is the uniform 404, so a reason the mode
/// does not list can never expose itself. The REAL filter over test routes (the upload route is the only production route in this mode).
/// </summary>
public sealed class FinanceUniformNotFoundForRecordTests
{
    private static readonly Guid RecordId = Guid.Parse("0a123000-0000-4000-8000-000000000001");
    private const string Set = "sprk_invoices";

    [Fact(DisplayName = "123 fix round 1 (inverted, must fire): a deny reason that is neither a step-0 refusal nor a system failure (a table privilege not held) is the uniform 404, never its own 403")]
    public async Task AnyOtherReason_IsTheUniform404()
    {
        await using var host = await Host.StartAsync(StepZeroCallerKind.FlagFalse);

        var response = await host.SendAsync("/privilege/", RecordId);

        response.StatusCode.Should().Be(HttpStatusCode.NotFound);
        (await ReasonCodeAsync(response)).Should().Be(FinanceAuthorizationFilter.RecordUnavailableReasonCode);
        host.HandlerCalls.Should().Be(0);
    }

    [Fact(DisplayName = "123 (must fire): no rights on the record is the uniform 404")]
    public async Task NoRights_IsTheUniform404()
    {
        await using var host = await Host.StartAsync(StepZeroCallerKind.FlagFalse);

        var response = await host.SendAsync("/record/", RecordId);

        response.StatusCode.Should().Be(HttpStatusCode.NotFound);
        (await ReasonCodeAsync(response)).Should().Be(FinanceAuthorizationFilter.RecordUnavailableReasonCode);
    }

    [Fact(DisplayName = "123 (the other direction, must fire): a system failure (the target declaration threw) keeps its 403 system_failure")]
    public async Task SystemFailure_Is403()
    {
        await using var host = await Host.StartAsync(StepZeroCallerKind.FlagFalse);

        var response = await host.SendAsync("/throws/", RecordId);

        response.StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await ReasonCodeAsync(response)).Should().Be(FinanceAuthorizationFilter.SystemFailureReasonCode);
        host.HandlerCalls.Should().Be(0);
    }

    [Theory(DisplayName = "123 (the other direction, must fire): a step-0 refusal keeps its 403 internal_callers_only, a step-0 fault its 403 system_failure")]
    [InlineData(StepZeroCallerKind.FlagTrue, FinanceAuthorizationFilter.InternalCallersOnlyReasonCode)]
    [InlineData(StepZeroCallerKind.NoSystemUserRow, FinanceAuthorizationFilter.InternalCallersOnlyReasonCode)]
    [InlineData(StepZeroCallerKind.FlagReadFault, FinanceAuthorizationFilter.SystemFailureReasonCode)]
    public async Task StepZero_Is403(StepZeroCallerKind kind, string reasonCode)
    {
        await using var host = await Host.StartAsync(kind);
        host.Access.Grant(Set, RecordId, AccessRights.Read);

        var response = await host.SendAsync("/record/", RecordId);

        response.StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await ReasonCodeAsync(response)).Should().Be(reasonCode);
        host.HandlerCalls.Should().Be(0);
    }

    [Fact(DisplayName = "123 (must not fire): the caller with the rights reaches the handler")]
    public async Task Allowed_ReachesTheHandler()
    {
        await using var host = await Host.StartAsync(StepZeroCallerKind.FlagFalse);
        host.Access.Grant(Set, RecordId, AccessRights.Read);

        var response = await host.SendAsync("/record/", RecordId);

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        host.HandlerCalls.Should().Be(1);
    }

    [Theory(DisplayName = "#4351 / #4489 (must fire): a question Dataverse did not answer is never a missing right; each mode renders it its own way and the handler does not run")]
    [InlineData(FinanceDenial.Forbidden, "/record/", HttpStatusCode.Forbidden, FinanceAuthorizationFilter.SystemFailureReasonCode)]
    [InlineData(FinanceDenial.Forbidden, "/privilege/", HttpStatusCode.Forbidden, FinanceAuthorizationFilter.SystemFailureReasonCode)]
    [InlineData(FinanceDenial.Forbidden, "/document/", HttpStatusCode.Forbidden, FinanceAuthorizationFilter.SystemFailureReasonCode)]
    [InlineData(FinanceDenial.UniformNotFoundForRecord, "/document/", HttpStatusCode.Forbidden, FinanceAuthorizationFilter.SystemFailureReasonCode)]
    [InlineData(FinanceDenial.UniformNotFound, "/document/", HttpStatusCode.NotFound, FinanceAuthorizationFilter.RecordUnavailableReasonCode)]
    [InlineData(FinanceDenial.UniformNotFoundFailClosed, "/document/", HttpStatusCode.ServiceUnavailable, null)]
    [InlineData(FinanceDenial.UniformNotFoundForRecord, "/record/", HttpStatusCode.Forbidden, FinanceAuthorizationFilter.SystemFailureReasonCode)]
    [InlineData(FinanceDenial.UniformNotFoundForRecord, "/privilege/", HttpStatusCode.Forbidden, FinanceAuthorizationFilter.SystemFailureReasonCode)]
    [InlineData(FinanceDenial.UniformNotFound, "/record/", HttpStatusCode.NotFound, FinanceAuthorizationFilter.RecordUnavailableReasonCode)]
    [InlineData(FinanceDenial.UniformNotFound, "/privilege/", HttpStatusCode.NotFound, FinanceAuthorizationFilter.RecordUnavailableReasonCode)]
    [InlineData(FinanceDenial.UniformNotFoundFailClosed, "/record/", HttpStatusCode.ServiceUnavailable, null)]
    [InlineData(FinanceDenial.UniformNotFoundFailClosed, "/privilege/", HttpStatusCode.ServiceUnavailable, null)]
    public async Task AnUnansweredQuestion_IsASystemFailure_InEveryMode(FinanceDenial denial, string route, HttpStatusCode status, string? reasonCode)
    {
        await using var host = await Host.StartAsync(StepZeroCallerKind.FlagFalse, denial, CallerPrivilegeAnswer.Faulted);
        host.Access.Fault(Set, RecordId);
        host.Access.Fault("sprk_documents", RecordId);

        var response = await host.SendAsync(route, RecordId);

        response.StatusCode.Should().Be(status);
        (await ReasonCodeAsync(response)).Should().Be(reasonCode);
        if (reasonCode == FinanceAuthorizationFilter.SystemFailureReasonCode)
        {
            JsonNode.Parse(await response.Content.ReadAsStringAsync())!["detail"]!.GetValue<string>().Should().Be(ProblemDetailsHelper.SystemFailureDetail);
        }

        host.HandlerCalls.Should().Be(0);
    }

    [Fact(DisplayName = "#4489 (must fire): in the for-record mode the 403 of an unanswered question is the same answer for an existing, a missing and an unreadable record")]
    public async Task AnUnansweredRecordQuestion_DoesNotTellWhetherTheRecordExists()
    {
        await using var host = await Host.StartAsync(StepZeroCallerKind.FlagFalse);
        var (existing, missing, unreadable) = (Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid());
        host.Access.Grant(Set, existing, AccessRights.Read | AccessRights.Write);
        host.Access.Grant(Set, unreadable, AccessRights.None);

        var answers = new List<string>();
        foreach (var id in new[] { existing, missing, unreadable })
        {
            host.Access.Fault(Set, id);
            var response = await host.SendAsync("/write/", id);
            response.StatusCode.Should().Be(HttpStatusCode.Forbidden);
            var body = JsonNode.Parse(await response.Content.ReadAsStringAsync())!.AsObject();
            body.Remove("traceId");
            answers.Add(body.ToJsonString());
        }

        answers.Distinct().Should().ContainSingle();
        answers[0].Should().Contain(FinanceAuthorizationFilter.SystemFailureReasonCode);
        host.HandlerCalls.Should().Be(0);
    }

    [Fact(DisplayName = "#4489 (uac-r2, known limit): a complete no for a missing and for an unreadable record gives the same status, code and body, on a write check too")]
    public async Task ACompleteNo_MissingAndUnreadable_AreTheSameAnswer()
    {
        // The other half: when the rights question fails and the read probe answers, the real source gives a complete "no" for both
        // (AccessCacheFaultCachingTests.FinanceRecordCheck_AMissingAndAnUnreadableRecord_AreTheSameNo_WhenTheRightsQuestionFails).
        await using var host = await Host.StartAsync(StepZeroCallerKind.FlagFalse);
        var (missing, unreadable) = (Guid.NewGuid(), Guid.NewGuid());
        host.Access.Grant(Set, unreadable, AccessRights.None);

        var bodies = new List<string>();
        foreach (var id in new[] { missing, unreadable })
        {
            var response = await host.SendAsync("/write/", id);
            response.StatusCode.Should().Be(HttpStatusCode.NotFound);
            var body = JsonNode.Parse(await response.Content.ReadAsStringAsync())!.AsObject();
            body.Remove("traceId");
            body.Remove("correlationId"); // the id of the request, not of the record
            bodies.Add(body.ToJsonString());
        }

        bodies.Distinct().Should().ContainSingle().Which.Should().Contain(FinanceAuthorizationFilter.RecordUnavailableReasonCode);
        host.HandlerCalls.Should().Be(0);
    }

    [Theory(DisplayName = "#4489 (uac-r2): AnswerIncomplete is false by default and on every allow, so it can never be read as a grant")]
    [InlineData(true, false, false)]
    [InlineData(true, true, false)]
    [InlineData(false, false, false)]
    [InlineData(false, true, true)]
    public void AnswerIncomplete_OnlyExplainsADeny(bool allowed, bool set, bool expected)
    {
        new AuthorizationResult { IsAllowed = allowed, ReasonCode = "r", RuleName = "n", AnswerIncomplete = set }.AnswerIncomplete.Should().Be(expected);
        new AuthorizationResult { IsAllowed = false, ReasonCode = "r", RuleName = "n" }.AnswerIncomplete.Should().BeFalse();
    }

    [Theory(DisplayName = "#4351 / #4489 (must not fire): in the default mode an answered 'no' keeps the reason of the missing right")]
    [InlineData("/record/", FinanceAuthorizationFilter.InsufficientRightsReasonCode)]
    [InlineData("/document/", FinanceAuthorizationFilter.InsufficientRightsReasonCode)]
    [InlineData("/privilege/", FinanceAuthorizationFilter.InsufficientPrivilegeReasonCode)]
    public async Task AnAnsweredNo_KeepsItsReason_InTheDefaultMode(string route, string reasonCode)
    {
        await using var host = await Host.StartAsync(StepZeroCallerKind.FlagFalse, FinanceDenial.Forbidden);

        var response = await host.SendAsync(route, RecordId);

        response.StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await ReasonCodeAsync(response)).Should().Be(reasonCode);
        host.HandlerCalls.Should().Be(0);
    }

    [Theory(DisplayName = "#4351 (must not fire): the caller's own cancellation during a check is a cancellation, not a system failure; a timeout is a system failure")]
    [InlineData(FinanceCheckPath.Record)]
    [InlineData(FinanceCheckPath.Document)] // the shared service answers a cancelled read as a system failure; the filter tells the two apart
    public async Task TheCallersCancellation_IsNotASystemFailure(FinanceCheckPath path)
    {
        using var cts = new CancellationTokenSource();
        cts.Cancel();

        var cancelled = () => DecideAsync(new OperationCanceledException(cts.Token), cts.Token);
        await cancelled.Should().ThrowAsync<OperationCanceledException>();

        (await DecideAsync(new TaskCanceledException("simulated timeout"), CancellationToken.None))
            .Should().Be(FinanceAuthorizationFilter.SystemFailureReasonCode);

        Task<string?> DecideAsync(Exception thrown, CancellationToken ct)
        {
            var access = new FinanceEndpointsAuthorizationContractTests.RecordingAccessDataSource { ThrowOnEveryCall = thrown };
            var authorization = new AuthorizationService(access, [], NullLogger<AuthorizationService>.Instance);
            var http = new DefaultHttpContext { RequestServices = new ServiceCollection().BuildServiceProvider() };
            http.Request.Headers.Authorization = "Bearer caller-token";
            return FinanceAuthorizationFilter.DecideDeclaredChecksAsync(
                authorization, http, Guid.NewGuid().ToString(), FinanceAuthorizationTargets.Authorize(new FinanceAuthorizationCheck
                {
                    Path = path,
                    EntitySetName = Set,
                    RecordId = RecordId,
                    Operation = "finance.read",
                    Source = "test",
                }), ct);
        }
    }

    private static async Task<string?> ReasonCodeAsync(HttpResponseMessage response) =>
        JsonNode.Parse(await response.Content.ReadAsStringAsync())?["reasonCode"]?.GetValue<string>();

    /// <summary>A probe that gives every table-privilege question the one stated answer.</summary>
    private sealed class StatedPrivilegeProbe(CallerPrivilegeAnswer answer) : CallerRecordAccessProbe(
        new HttpClient(), new ConfigurationBuilder().Build(), NullLogger<CallerRecordAccessProbe>.Instance)
    {
        public override Task<CallerPrivilegeAnswer> CallerPrivilegeAnswerAsync(string? callerBearerToken, string privilegeName, CancellationToken ct = default) =>
            Task.FromResult(answer);
    }

    private sealed class Host : IAsyncDisposable
    {
        private WebApplication _app = null!;
        private HttpClient _client = null!;
        private int _handlerCalls;

        public FinanceEndpointsAuthorizationContractTests.RecordingAccessDataSource Access { get; } = new();
        public int HandlerCalls => _handlerCalls;

        public static async Task<Host> StartAsync(
            StepZeroCallerKind kind, FinanceDenial denial = FinanceDenial.UniformNotFoundForRecord,
            CallerPrivilegeAnswer privilege = CallerPrivilegeAnswer.NotHeld)
        {
            var host = new Host();
            var builder = WebApplication.CreateBuilder(new WebApplicationOptions { EnvironmentName = "Testing" });
            builder.Logging.ClearProviders();
            builder.Services
                .AddAuthentication(o =>
                {
                    o.DefaultAuthenticateScheme = FinanceAuthzTestAuthHandler.SchemeName;
                    o.DefaultChallengeScheme = FinanceAuthzTestAuthHandler.SchemeName;
                })
                .AddScheme<AuthenticationSchemeOptions, FinanceAuthzTestAuthHandler>(FinanceAuthzTestAuthHandler.SchemeName, _ => { });
            builder.Services.AddAuthorization();
            builder.Services.AddSingleton<IAccessDataSource>(host.Access);
            builder.Services.AddScoped<IAuthorizationRule, OperationAccessRule>();
            builder.Services.AddScoped<AuthorizationService>();
            builder.Services.AddSingleton<CallerRecordAccessProbe>(new StatedPrivilegeProbe(privilege));
            StatedCaller.Register(builder.Services, kind);

            builder.WebHost.UseTestServer();
            host._app = builder.Build();
            host._app.UseRouting();
            host._app.UseAuthentication();
            host._app.UseAuthorization();

            var group = host._app.MapGroup("/t").RequireAuthorization().RequireInternalFinanceCaller();
            group.MapGet("/record/{id:guid}", host.Handle).AddFinanceAuthorizationFilter(
                ctx => Check(ctx, FinanceCheckPath.Record, "finance.read"), denial);
            group.MapGet("/document/{id:guid}", host.Handle).AddFinanceAuthorizationFilter(
                ctx => Check(ctx, FinanceCheckPath.Document, "finance.read"), denial);
            group.MapGet("/write/{id:guid}", host.Handle).AddFinanceAuthorizationFilter(
                ctx => Check(ctx, FinanceCheckPath.Record, "ebilling.invoice.decide"), denial);
            group.MapGet("/privilege/{id:guid}", host.Handle).AddFinanceAuthorizationFilter(
                ctx => Check(ctx, FinanceCheckPath.Privilege, "prvCreatesprk_Invoice"), denial);
            group.MapGet("/throws/{id:guid}", host.Handle).AddFinanceAuthorizationFilter(
                _ => throw new InvalidOperationException("declaration fault"), denial);

            await host._app.StartAsync();
            host._client = host._app.GetTestClient();
            return host;
        }

        private static FinanceAuthorizationTargets Check(EndpointFilterInvocationContext context, FinanceCheckPath path, string operation) =>
            FinanceAuthorizationTargets.Authorize(new FinanceAuthorizationCheck
            {
                Path = path,
                EntitySetName = Set,
                RecordId = Guid.Parse(context.HttpContext.Request.RouteValues["id"]!.ToString()!),
                Operation = operation,
                Source = "route.id",
            });

        public Task<HttpResponseMessage> SendAsync(string prefix, Guid id)
        {
            var request = new HttpRequestMessage(HttpMethod.Get, "/t" + prefix + id);
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", "caller-token");
            request.Headers.Add(FinanceAuthzTestAuthHandler.CallerHeader, "present");
            return _client.SendAsync(request);
        }

        private IResult Handle(Guid id)
        {
            Interlocked.Increment(ref _handlerCalls);
            return Results.Ok();
        }

        public async ValueTask DisposeAsync()
        {
            _client?.Dispose();
            if (_app is not null)
            {
                await _app.StopAsync();
                await _app.DisposeAsync();
            }
        }
    }
}
