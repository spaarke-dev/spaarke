using System.Reflection;
using FluentAssertions;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Query;
using Moq;
using Spaarke.Dataverse;
using Sprk.Bff.Api.Infrastructure.Dataverse;
using Sprk.Bff.Api.Services.Ip;
using Sprk.Bff.Api.Services.Ip.Engine;
using Xunit;

namespace Sprk.Bff.Api.Tests.Integration.DataMutation.Ip;

/// <summary>
/// DEF-40 (c) (uac-r2, 2026-12-22): a <see cref="TaskCanceledException"/> at each boundary call of the three typed changes, one call at a time (each
/// call the change makes to the caller's client, the caller's access probe and the application's entity service, in the order it makes them).
/// </summary>
public partial class IpStoredStatusCheckTests
{
    private static readonly Guid OtherFilingType = Guid.Parse("0d400000-0000-4000-8000-0000000000d6");

    /// <summary>Counts every call to a boundary and throws at the chosen one.</summary>
    private sealed class Boundary
    {
        public List<string> Calls { get; } = [];
        public int ThrowAt { get; init; } = -1;
        public CancellationTokenSource? Caller { get; init; }

        public void Tick(string call)
        {
            Calls.Add(call);
            if (Calls.Count - 1 != ThrowAt)
                return;
            Caller?.Cancel();
            throw new TaskCanceledException("scripted: the call timed out");
        }
    }

    /// <summary>A boundary interface that ticks before each call reaches the double.</summary>
    public class Ticking<T> : DispatchProxy where T : class
    {
        private T _inner = null!;
        private Action<string> _tick = null!;

        public static T Over(T inner, Action<string> tick)
        {
            var proxy = Create<T, Ticking<T>>();
            (((Ticking<T>)(object)proxy)._inner, ((Ticking<T>)(object)proxy)._tick) = (inner, tick);
            return proxy;
        }

        protected override object? Invoke(MethodInfo? method, object?[]? args)
        {
            _tick($"{method!.Name} {args?.OfType<string>().FirstOrDefault()?.Split('?')[0]}");
            try
            {
                return method.Invoke(_inner, args);
            }
            catch (TargetInvocationException ex)
            {
                throw ex.InnerException!;
            }
        }
    }

    /// <summary>The busiest permitted change on each route, over an active right (or, for a stage change, the Closed one it reopens).</summary>
    private async Task<IResult> Busiest(string route, Boundary boundary, CancellationToken ct)
    {
        var caller = Ticking<IDataverseUserClient>.Over(_caller, boundary.Tick);
        _probe.Setup(p => p.GetCallerRightsForRecordsOrUnknownAsync(Token, It.IsAny<IReadOnlyList<(string, Guid)>>(), It.IsAny<CancellationToken>()))
            .Returns(() =>
            {
                boundary.Tick("probe");
                return Task.FromResult<IReadOnlyList<AccessRights?>>([_rights]);
            });
        _probe.Setup(p => p.GetCallerRightsForAuthorizationGateOrUnknownAsync(Token, "sprk_iprights", RightId, It.IsAny<CancellationToken>()))
            .Returns(() =>
            {
                boundary.Tick("probe");
                return Task.FromResult<AccessRights?>(_rights);
            });
        if (route != StageRoute)
            (Stored[StageValue], Stored[LifecycleValue], Stored[ReasonValue]) = (Filed.ToString("D"), Pending, null);
        _caller.Rows[$"sprk_ipfilingtype_refs({OtherFilingType:D})"] = new(_caller.Rows[$"sprk_ipfilingtype_refs({FilingType:D})"]);
        if (route == BaseDateRoute)
        {
            var action = new Entity("sprk_event", IpCreatingActionWriter.ActionIdOf(RightId, IpCreatingTrigger.Created, IpCreatingActionRaiser.FilingCode))
            {
                ["createdby"] = new EntityReference("systemuser", Me),
                ["sprk_regardingipright"] = new EntityReference("sprk_ipright", RightId),
                ["sprk_eventtypecode"] = "ASSET.FILING.RECORDED",
                ["versionnumber"] = 3L,
            };
            _application.Setup(a => a.RetrieveMultipleAsync(It.IsAny<QueryExpression>(), It.IsAny<CancellationToken>()))
                .ReturnsAsync((QueryExpression q, CancellationToken _) =>
                    new EntityCollection(q.Criteria.Conditions.Any(c => c.Values.Contains(action.Id)) ? [action] : []));
            _ = new IpJobRows(_application, Me);
        }

        var application = Ticking<IGenericEntityService>.Over(_application.Object, boundary.Tick);
        var access = new IpBaseDateChange.WriteAccess(_probe.Object, Token);
        return route switch
        {
            StageRoute => await IpStageChange.ApplyAsync(RightId, Json(new { sprk_stageid = Granted }), caller, application, access, _log, "trace", ct),
            KeyFieldRoute => await IpKeyFieldChange.ApplyAsync("sprk_ipright", RightId, Json(new { sprk_officeid = OtherOffice, sprk_filingtypeid = OtherFilingType }),
                caller, application, IpJobRows.Configuration, _log, "trace", ct),
            _ => await IpBaseDateChange.ApplyAsync(RightId, Json(new { sprk_filingdate = "2026-04-01", sprk_nationalphaseentrydate = (string?)null }),
                caller, application, IpJobRows.Configuration, access, _log, "trace", ct),
        };
    }

    /// <summary>The reads that are part of no check of their own (the right, its links, and the lists of children, classes and designs on it): a call
    /// that gets no answer there ends the request with that fault, before any write.</summary>
    private static readonly string[] ReadsThatEndTheRequest =
    [
        $"GetAsync {RightPath}", "GetAsync sprk_iprightlinks", "GetAsync sprk_iprights", "GetAsync sprk_iptrademarkclasses", "GetAsync sprk_ipdesignitems",
    ];

    /// <summary>What a scripted cancellation at each call of the route's busiest change comes to, one fresh world per call.</summary>
    private static async Task<List<(string Call, IResult? Answer, Exception? Thrown, int Writes)>> CancelledAtEachCall(string route, bool byTheCaller)
    {
        var allowed = new Boundary();
        (await new IpStoredStatusCheckTests().Busiest(route, allowed, CancellationToken.None)).Should().BeOfType<NoContent>("the change itself is permitted");

        var outcomes = new List<(string, IResult?, Exception?, int)>();
        for (var i = 0; i < allowed.Calls.Count; i++)
        {
            var world = new IpStoredStatusCheckTests();
            using var request = new CancellationTokenSource();
            try
            {
                var answer = await world.Busiest(route, new Boundary { ThrowAt = i, Caller = byTheCaller ? request : null }, request.Token);
                outcomes.Add((allowed.Calls[i], answer, null, world.Writes));
            }
            catch (Exception ex)
            {
                outcomes.Add((allowed.Calls[i], null, ex, world.Writes));
            }
        }

        return outcomes;
    }

    [Theory]
    [InlineData(StageRoute, 19)]
    [InlineData(KeyFieldRoute, 33)]
    [InlineData(BaseDateRoute, 14)]
    public async Task ACallThatTimesOut_IsARefusal_AndNothingIsWritten(string route, int calls)
    {
        var outcomes = await CancelledAtEachCall(route, byTheCaller: false);

        outcomes.Should().HaveCount(calls, "every read and the write of the route are swept");
        foreach (var (call, answer, thrown, writes) in outcomes)
        {
            writes.Should().Be(0, call);
            if (ReadsThatEndTheRequest.Contains(call))
            {
                thrown.Should().BeOfType<TaskCanceledException>(call);
                continue;
            }

            thrown.Should().BeNull(call);
            var problem = answer.Should().BeOfType<ProblemHttpResult>(call).Subject;
            problem.StatusCode.Should().BeGreaterThanOrEqualTo(400, call);
            var isTheWrite = call.StartsWith("PatchAsync", StringComparison.Ordinal) || call.StartsWith("Update", StringComparison.Ordinal)
                                                                                    || call.StartsWith("Execute", StringComparison.Ordinal);
            if (isTheWrite)
                problem.ProblemDetails.Detail.Should().Be("The change could not be confirmed. Reload the record to see whether it was saved before trying again.", call);
            else
                problem.ProblemDetails.Detail.Should().Contain("nothing was changed", call);
            (Equals(problem.ProblemDetails.Extensions["errorCode"], IpErrorCodes.SaveNotConfirmed)).Should().Be(isTheWrite, call);
        }
    }

    [Theory]
    [MemberData(nameof(Routes))]
    public async Task ACancellationTheCallerCaused_IsRethrown_AtEveryCallThatCarriesTheirToken_AndNothingIsWritten(string route)
    {
        foreach (var (call, answer, thrown, writes) in await CancelledAtEachCall(route, byTheCaller: true))
        {
            if (route == StageRoute && call.StartsWith("Update", StringComparison.Ordinal))
            {
                // The stage route's write does not carry it (the raise and the log follow the write): a cancelled call there is a fault of its own.
                thrown.Should().BeNull(call);
                answer.Should().BeOfType<ProblemHttpResult>(call).Which.ProblemDetails.Detail.Should().Contain("could not be confirmed", call);
                writes.Should().Be(0, call);
                continue;
            }

            answer.Should().BeNull(call);
            thrown.Should().BeAssignableTo<OperationCanceledException>(call);
            writes.Should().Be(0, call);
        }
    }
}
