using FluentAssertions;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using Sprk.Bff.Api.Api;
using Sprk.Bff.Api.Infrastructure.Dataverse;
using Sprk.Bff.Api.Services.Dataverse;
using Sprk.Bff.Api.Services.RecordCreation;
using Sprk.Bff.Api.Services.Signals;
using Sprk.Bff.Api.Services.Signals.Actions;
using Xunit;
using Commit = Sprk.Bff.Api.Tests.Integration.DataMutation.Signals.DecisionCommitServiceTests;

namespace Sprk.Bff.Api.Tests.Integration.DataMutation.RecordOwnership;

/// <summary>
/// Create-latency design 2026-12-07, item 2: a record create on the child-records route OUTSIDE a decision commit opens an access
/// window of its own (<see cref="DecisionAccessWindow.OpenForCreate"/>), which answers the create's checks before its one write and
/// is closed at that write. Driven through the REAL handler (<see cref="ChildRecordEndpoints.CreateAsync"/>) over the REAL transient
/// <see cref="DataverseUserClient"/> of the four-action world (<see cref="BuildFourActionWorld"/>), with only its wire answered.
/// </summary>
/// <remarks>
/// The rule that nothing after the write reads through the window is enforced by construction and pinned by the ArchTest
/// <c>PostCreateNoCallerAccessGuardTests</c> (part 3); these tests pin the behaviour: the window serves the pre-write checks, is
/// gone at the write, and a create inside a commit opens no second window (serving or suspended).
/// </remarks>
public sealed partial class SecureChildOwnershipAiToolTests
{
    /// <summary>A To Do filed under the four-action world's ordinary matter, as the Add To Do executor's route create sends it.</summary>
    private static Dictionary<string, object?> RouteTodoOnTheMatter() => new()
    {
        ["sprk_name"] = "Chase the revision",
        ["sprk_duedate"] = "2026-10-20",
        ["sprk_assignedto@odata.bind"] = $"/contacts({PfAssignee:D})",
        ["sprk_regardingmatter@odata.bind"] = $"/sprk_matters({OrdinaryMatter:D})",
        ["sprk_regardingrecordid"] = OrdinaryMatter.ToString("D"),
        [$"{OwnedChildWrite.RegardingRecordTypeNavigationPropertyOf("sprk_todo")}@odata.bind"] = $"/sprk_recordtype_refs({Commit.TypeMatter:D})",
    };


    /// <summary>What one route create saw: each caller GET that reached Dataverse with whether a window was serving when it was
    /// asked, the window that served (if any), and the window (if any) the request held at the one write.</summary>
    private sealed record RouteCreateRun(
        IResult Result, IReadOnlyList<(string Path, bool WindowServing)> Gets, DecisionAccessWindow? Served, DecisionAccessWindow? AtWrite)
    {
        /// <summary>The GETs of the create's checks (the window is opened after the caller's own WhoAmI).</summary>
        public IReadOnlyList<(string Path, bool WindowServing)> Checks =>
            Gets.Where(g => !g.Path.StartsWith("WhoAmI", StringComparison.Ordinal)).ToList();
    }

    private async Task<RouteCreateRun> RouteCreateTodoAsync(FourActionWorld w)
    {
        var gets = new List<(string Path, bool WindowServing)>();
        DecisionAccessWindow? served = null;
        w.User.GetOverride = path =>
        {
            var window = DecisionAccessWindow.Of(w.Http);
            lock (gets)
            {
                gets.Add((path, window is not null));
                served ??= window;
            }

            return null; // answered by the scripted caller's Dataverse, as before
        };
        DecisionAccessWindow? atWrite = null;
        var writes = 0;
        _onAppCreate = (_, _, _) =>
        {
            writes++;
            atWrite = DecisionAccessWindow.Of(w.Http);
        };

        new HttpContextAccessor().HttpContext = w.Http;
        var services = w.Http.RequestServices;
        var result = await ChildRecordEndpoints.CreateAsync(
            "sprk_todo", Payload(RouteTodoOnTheMatter()),
            services.GetRequiredService<IDataverseUserClient>(),
            services.GetRequiredService<RecordCreationService>(),
            w.Http, NullLogger<Program>.Instance, CancellationToken.None);

        writes.Should().Be(1, "the route create writes its record once");
        return new RouteCreateRun(result, gets, served, atWrite);
    }

    /// <summary>The caller's record-access question about the four-action world's ordinary matter, as the route's checks ask it.</summary>
    private static string RightsOnTheMatter() =>
        $"systemusers({Commit.Caller:D})/Microsoft.Dynamics.CRM.RetrievePrincipalAccess(Target=@p1)?@p1={{\"@odata.id\":\"sprk_matters({OrdinaryMatter:D})\"}}";

    /// <summary>
    /// Item 2: a route create outside a commit runs every check before its write inside an access window of its own, keyed to the
    /// caller, and asks the same questions as the create without one (the request's <c>Items</c> refuse the window: the create as
    /// before item 2). A question asked twice through the route's caller client while the window is open reaches Dataverse once.
    /// </summary>
    /// <remarks>This To Do's checks ask no question twice, so the saving shows only where checks repeat (the measured matter create:
    /// the supplied-value and merged-row checks over the same lookups); the repeat is asked directly here.</remarks>
    [Fact]
    public async Task CreateLatency_RouteCreate_ItsOwnWindowAnswersThePreWriteChecks()
    {
        var with = await RouteCreateTodoAsync(BuildFourActionWorld());
        var without = await RouteCreateTodoAsync(BuildFourActionWorld(withoutAccessWindow: true));

        Status(with.Result).Should().Be(StatusCodes.Status201Created);
        Status(without.Result).Should().Be(StatusCodes.Status201Created);
        with.Checks.Should().Contain(g => g.Path == RightsOnTheMatter(), "the create checks the caller's access to the matter it files under");
        with.Checks.Should().OnlyContain(g => g.WindowServing, "every check before the write runs inside the create's own window");
        without.Gets.Should().OnlyContain(g => !g.WindowServing);
        with.Gets.Select(g => g.Path).Should().Equal(without.Gets.Select(g => g.Path),
            "the window changes how often a question reaches Dataverse, never which questions are asked");

        // The window the route opened answers a repeated question from what it kept.
        var w = BuildFourActionWorld();
        var asked = 0;
        w.User.GetOverride = path =>
        {
            if (path == RightsOnTheMatter())
                Interlocked.Increment(ref asked);
            return null;
        };
        new HttpContextAccessor().HttpContext = w.Http; // the caller client reads its request (and bearer) from the accessor
        var user = w.Http.RequestServices.GetRequiredService<IDataverseUserClient>();
        using var window = await ChildRecordEndpoints.OpenCreateAccessWindowAsync(user, w.Http, NullLogger<Program>.Instance, CancellationToken.None);
        window.Should().NotBeNull().And.BeSameAs(DecisionAccessWindow.Of(w.Http));
        var view = window!.CallerClient(user);

        var first = await view.GetAsync(RightsOnTheMatter(), CancellationToken.None);
        var second = await view.GetAsync(RightsOnTheMatter(), CancellationToken.None);

        first.IsSuccess.Should().BeTrue();
        second.IsSuccess.Should().BeTrue();
        second.StatusCode.Should().Be(first.StatusCode);
        asked.Should().Be(1, "the second ask is answered by the window");
    }

    /// <summary>
    /// Item 2: the create's window answers nothing from the write on, not only once the route returns. At the one write the request
    /// holds no window; the window that served the checks then sends a repeated question to Dataverse; and nothing is left in the
    /// request.
    /// </summary>
    [Fact]
    public async Task CreateLatency_RouteCreate_ItsWindowIsClosedAtTheWrite()
    {
        var w = BuildFourActionWorld();

        var run = await RouteCreateTodoAsync(w);

        Status(run.Result).Should().Be(StatusCodes.Status201Created);
        run.Served.Should().NotBeNull("a window of the create's own served its checks");
        run.AtWrite.Should().BeNull("the create closes its window before its one write");
        DecisionAccessWindow.Of(w.Http).Should().BeNull("the route leaves no window behind");
        w.Http.Items.Values.OfType<DecisionAccessWindow>().Should().BeEmpty("the closed window is removed from the request");

        var askedAfter = 0;
        w.User.GetOverride = path =>
        {
            if (path == RightsOnTheMatter())
                Interlocked.Increment(ref askedAfter);
            return null;
        };
        new HttpContextAccessor().HttpContext = w.Http;
        var view = run.Served!.CallerClient(w.Http.RequestServices.GetRequiredService<IDataverseUserClient>());
        await view.GetAsync(RightsOnTheMatter(), CancellationToken.None);
        await view.GetAsync(RightsOnTheMatter(), CancellationToken.None);
        askedAfter.Should().Be(2, "a closed window keeps nothing and answers nothing: every ask reaches Dataverse");
    }


    /// <summary>
    /// Item 2 (uac-r2 condition): a create inside a decision commit's SERVING window opens no second window — it is answered by the
    /// commit's window, which the create does not close (the commit owns it).
    /// </summary>
    [Fact]
    public async Task CreateLatency_RouteCreateInsideACommitsWindow_OpensNoSecondWindow_AndLeavesTheCommitsOpen()
    {
        var w = BuildFourActionWorld();
        using var commitWindow = DecisionAccessWindow.Open(w.Http, Commit.Caller);

        var run = await RouteCreateTodoAsync(w);

        Status(run.Result).Should().Be(StatusCodes.Status201Created);
        run.AtWrite.Should().BeSameAs(commitWindow, "inside a commit the only window is the commit's, and the create does not close it");
        DecisionAccessWindow.Of(w.Http).Should().BeSameAs(commitWindow, "the commit's window is still the request's after the create");
    }

    /// <summary>
    /// Item 2 (uac-r2 condition): a create inside a commit step whose window is SUSPENDED (an executor that is not a child create)
    /// opens no window over it: every caller read goes to the wire, and the commit's window stays in the request, suspended.
    /// </summary>
    [Fact]
    public async Task CreateLatency_RouteCreateInsideASuspendedCommitStep_OpensNoWindow()
    {
        var w = BuildFourActionWorld();
        using var commitWindow = DecisionAccessWindow.Open(w.Http, Commit.Caller);
        commitWindow.BeginStep(Mock.Of<IDecisionActionExecutor>());

        var run = await RouteCreateTodoAsync(w);

        Status(run.Result).Should().Be(StatusCodes.Status201Created);
        run.Gets.Should().NotBeEmpty().And.OnlyContain(g => !g.WindowServing, "no window serves inside a suspended step");
        run.AtWrite.Should().BeNull();
        w.Http.Items.Values.OfType<DecisionAccessWindow>().Should().ContainSingle()
            .Which.Should().BeSameAs(commitWindow, "the suspended commit window is never replaced by a create's own");
    }

    /// <summary>
    /// Item 2: the same off switch (<c>Signals:DecisionAccessWindow:Enabled=false</c>) turns the create's own window off: every
    /// check goes to Dataverse, with the same questions and the same outcome.
    /// </summary>
    [Fact]
    public async Task CreateLatency_RouteCreate_TheOffSwitchOpensNoWindow()
    {
        var on = await RouteCreateTodoAsync(BuildFourActionWorld());
        var off = await RouteCreateTodoAsync(BuildFourActionWorld(windowSwitch: "false"));

        Status(off.Result).Should().Be(StatusCodes.Status201Created);
        off.Served.Should().BeNull("the switch is off");
        off.Gets.Should().OnlyContain(g => !g.WindowServing);
        off.Gets.Select(g => g.Path).Should().Equal(on.Gets.Select(g => g.Path));
    }
}
