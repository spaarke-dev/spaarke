using FluentAssertions;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Sprk.Bff.Api.Api;
using Sprk.Bff.Api.Infrastructure.Dataverse;
using Sprk.Bff.Api.Infrastructure.ExternalAccess;
using Sprk.Bff.Api.Services.RecordCreation;
using Sprk.Bff.Api.Tests.Integration.DataMutation.RouteBudgets;
using Sprk.Bff.Api.Tests.Integration.DataMutation.Signals;
using Xunit;

namespace Sprk.Bff.Api.Tests.Integration.DataMutation.RecordOwnership;

/// <summary>
/// bff-performance-r1 task 003 (spec FR-08, P8): the call-count budgets of the two Create wizards' record creates, <c>POST
/// /api/v1/child-records/sprk_matter</c> and <c>/sprk_document</c>. Each drives the REAL handler (<see cref="ChildRecordEndpoints.CreateAsync"/>)
/// over the REAL <see cref="RecordCreationService"/> and the REAL transient <see cref="DataverseUserClient"/> of the four-action world
/// (<see cref="BuildFourActionWorld"/>): every Dataverse call is counted at the boundary that world fakes (<see cref="RouteCallProfile"/>),
/// then held against the route's entry in <c>route-call-budgets.json</c>.
/// </summary>
/// <remarks>
/// What is counted is the calls the create makes through the seams this harness fakes, not the live call count of a deployed environment;
/// the budget is the guard that a change cannot add a call or read one table's metadata twice without the reviewer seeing the
/// baseline edit. The create is the pipeline owned by field-mapping-server-write-path-r1; this project only guards its counts.
/// </remarks>
public sealed partial class SecureChildOwnershipAiToolTests
{
    private static readonly Guid BudgetMatterType = Guid.Parse("a2460000-0000-4000-8000-0000000000c1");
    private static readonly Guid BudgetPracticeArea = Guid.Parse("a2460000-0000-4000-8000-0000000000c2");

    /// <summary>One create on the route, counted from the first call the route makes.</summary>
    private async Task<RouteCallProfile> RouteCreateProfiledAsync(string table, Dictionary<string, object?> body)
    {
        var w = BuildFourActionWorld();
        w.Profile.Clear(); // the world's own arrangement is not the request
        new HttpContextAccessor().HttpContext = w.Http;
        // A matter or project asks for an inferred mapping source, which resolves the host's caller-access probe (a singleton in
        // production): the world's request services hold none, so the world's own counted probe answers for it.
        w.Http.RequestServices = new WithProbe(w.Http.RequestServices, w.Probe);
        var services = w.Http.RequestServices;

        var result = await ChildRecordEndpoints.CreateAsync(
            table, Payload(body),
            services.GetRequiredService<IDataverseUserClient>(),
            services.GetRequiredService<RecordCreationService>(),
            w.Http, NullLogger<Program>.Instance, CancellationToken.None);

        Status(result).Should().Be(StatusCodes.Status201Created, $"the budget is of a create that succeeds: {Detail(result)}");
        _appCreates.Should().ContainSingle(c => c.Table == table, "the route's one app-only create");
        return w.Profile;
    }

    /// <summary>The world's request services plus the caller-access probe.</summary>
    private sealed class WithProbe(IServiceProvider inner, CallerRecordAccessProbe probe) : IServiceProvider
    {
        public object? GetService(Type serviceType) =>
            serviceType == typeof(CallerRecordAccessProbe) ? probe : inner.GetService(serviceType);
    }

    [Fact]
    public async Task MatterCreate_ThroughTheChildRecordsRoute_StaysWithinItsCallBudget()
    {
        var profile = await RouteCreateProfiledAsync("sprk_matter", new()
        {
            ["sprk_mattername"] = "Acme v. Widget",
            ["sprk_MatterType@odata.bind"] = $"/sprk_mattertype_refs({BudgetMatterType:D})",
            ["sprk_PracticeArea@odata.bind"] = $"/sprk_practicearea_refs({BudgetPracticeArea:D})",
        });

        RouteCallBudgets.AssertWithinBaseline("matter-create", profile);
    }

    [Fact]
    public async Task DocumentCreate_ThroughTheChildRecordsRoute_StaysWithinItsCallBudget()
    {
        var profile = await RouteCreateProfiledAsync("sprk_document", new()
        {
            ["sprk_documentname"] = "brief.pdf",
            ["sprk_Matter@odata.bind"] = $"/sprk_matters({OrdinaryMatter:D})",
        });

        RouteCallBudgets.AssertWithinBaseline("document-create", profile);
    }
}
