using FluentAssertions;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Sprk.Bff.Api.Api.Rules;
using Sprk.Bff.Api.Services.Rules.Closures;
using Sprk.Bff.Api.Services.Rules.Evaluation;
using Xunit;

namespace Sprk.Bff.Api.Tests.Services.Rules.Closures;

/// <summary>
/// spaarke-rules-engine-r1 task 408b-2: every closing route hands the list to the service, which refuses it (<see cref="ListCloseTests"/>), instead of closing without a word about it.
/// </summary>
public sealed class LeaveOutClosureTests
{
    private static DefaultHttpContext Http()
    {
        var http = new DefaultHttpContext { RequestServices = new ServiceCollection().BuildServiceProvider() };
        http.Items[RulesEndpoints.CloserItemKey] = Guid.NewGuid();
        return http;
    }

    private static Task<IResult> Ask(string route, IReadOnlyList<LeaveOutRequest>? leaveOut)
    {
        var id = Guid.NewGuid();
        return route switch
        {
            "close" => RulesEndpoints.CloseTask(id, new TaskCloseRequest("Completed", Guid.NewGuid(), null, leaveOut), Http(), CancellationToken.None),
            "confirm" => RulesEndpoints.ConfirmTask(id, new TaskConfirmRequest(Guid.NewGuid(), null, leaveOut), Http(), CancellationToken.None),
            _ => RulesEndpoints.CloseTasksInBulk(
                new TaskBulkCloseRequest([new TaskBulkCloseItem(id, "Completed", Guid.NewGuid(), null), new TaskBulkCloseItem(Guid.NewGuid(), "Completed", Guid.NewGuid(), null, leaveOut)]),
                Http(), Options.Create(new ClosureOptions()), CancellationToken.None),
        };
    }

    [Theory(DisplayName = "408b-2: no route decides on a list itself: whatever it names, the request goes to the service, which this host does not have")]
    [InlineData("close")]
    [InlineData("bulk")]
    [InlineData("confirm")]
    public async Task AList_GoesToTheService(string route)
    {
        foreach (var list in new IReadOnlyList<LeaveOutRequest>?[] { [new LeaveOutRequest("task", "2027-01-01")], [null!], [], null })
        {
            var problem = (await Ask(route, list)).Should().BeOfType<ProblemHttpResult>().Subject;
            (problem.StatusCode, problem.ProblemDetails.Extensions["errorCode"]).Should().Be((503, ClosureCodes.NotConfigured));
        }
    }
}
