using System;
using System.Net;
using System.Net.Http;
using System.Net.Http.Json;
using System.Threading;
using System.Threading.Tasks;
using FluentAssertions;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Moq;
using Sprk.Bff.Api.Models.Office;
using Sprk.Bff.Api.Services.Office;
using Sprk.Bff.Api.Tests.TestInfrastructure.SharedHost;
using Xunit;

namespace Sprk.Bff.Api.Tests.Api.Office;

/// <summary>
/// Authorization contract tests for the Office endpoints (Task 073).
/// Proves the endpoint filters wired in <c>OfficeEndpoints.cs</c> actually gate the
/// endpoints: <c>OfficeAuthFilter</c> (baseline authentication) rejects unauthenticated
/// callers with 401, and <c>JobOwnershipFilter</c> (job-scoped) rejects a caller who does
/// not own the job with 403 while admitting the owner with 200.
/// </summary>
public class OfficeEndpointAuthorizationContractTests
    : SharedHostTest<OfficeJobOwnershipSharedHost>, IClassFixture<OfficeJobOwnershipSharedHost>
{
    // bff-test-host-sharing-r1 task 025: one host for the class. A test about job ownership takes the IOfficeService mock for
    // the rest of the test (Fixture.UseOfficeServiceMock()); a test that does not, runs on the host's own IOfficeService.
    private readonly OfficeJobOwnershipSharedHost _factory;

    public OfficeEndpointAuthorizationContractTests(OfficeJobOwnershipSharedHost factory)
        : base(factory)
    {
        _factory = factory;
    }

    [Fact]
    public async Task Get_OfficeMatterTypes_WhenUnauthenticated_Returns401()
    {
        var client = _factory.CreateClient();
        using var request = new HttpRequestMessage(HttpMethod.Get, "/api/office/search/matter-types");
        request.Headers.Add("X-Test-Unauthenticated", "true");

        var response = await client.SendAsync(request);

        response.StatusCode.Should().Be(HttpStatusCode.Unauthorized);
    }

    [Fact]
    public async Task Post_OfficeSave_WhenUnauthenticated_Returns401()
    {
        var client = _factory.CreateClient();
        using var request = new HttpRequestMessage(HttpMethod.Post, "/api/office/save")
        {
            Content = JsonContent.Create(new SaveRequest
            {
                ContentType = SaveContentType.Email,
                Email = new EmailMetadata { Subject = "Test", SenderEmail = "sender@test.com" }
            })
        };
        request.Headers.Add("X-Test-Unauthenticated", "true");

        var response = await client.SendAsync(request);

        response.StatusCode.Should().Be(HttpStatusCode.Unauthorized);
    }

    [Fact]
    public async Task Get_OfficeJobStatus_WhenCallerIsNotOwner_Returns403()
    {
        var jobId = Guid.NewGuid();
        var officeService = _factory.UseOfficeServiceMock();

        // JobOwnershipFilter resolves the job via the (jobId, ct) overload to check ownership.
        // Owner differs from the TestAuthHandler caller ("test-user-oid") -> must be rejected.
        officeService
            .Setup(s => s.GetJobStatusAsync(jobId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(BuildJob(jobId, createdBy: "a-different-owner-oid"));

        var client = _factory.CreateClient();

        var response = await client.GetAsync($"/api/office/jobs/{jobId}");

        response.StatusCode.Should().Be(HttpStatusCode.Forbidden);
    }

    [Fact]
    public async Task Get_OfficeJobStatus_WhenCallerIsOwner_Returns200()
    {
        var jobId = Guid.NewGuid();
        var officeService = _factory.UseOfficeServiceMock();

        // Ownership-check overload: owner matches the caller "test-user-oid".
        officeService
            .Setup(s => s.GetJobStatusAsync(jobId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(BuildJob(jobId, createdBy: "test-user-oid"));

        // Handler overload: returns the job to the authorized caller.
        officeService
            .Setup(s => s.GetJobStatusAsync(jobId, It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(BuildJob(jobId, createdBy: "test-user-oid"));

        var client = _factory.CreateClient();

        var response = await client.GetAsync($"/api/office/jobs/{jobId}");

        response.StatusCode.Should().Be(HttpStatusCode.OK);
    }

    // ---------------------------------------------------------------------------------------------
    // spaarkeai-word-add-in-r1 task 067 (finding F5) — the fail-OPEN.
    //
    // JobOwnershipFilter guarded with `!string.IsNullOrEmpty(jobStatus.CreatedBy) && <mismatch>`, so a job
    // that records NO owner satisfied the guard and was served to anyone. That is not a hypothetical state:
    // it is exactly what the Dataverse fallback produced, because no creator was ever persisted and the
    // fallback mapper set no CreatedBy. Once the in-memory entry was evicted — a restart, or simply a second
    // instance — every job in the system was readable by any authenticated caller.
    //
    // ADR-017: "MUST NOT expose status without authorization checks." A check that skips itself when the
    // data it checks is absent does not satisfy that; it reads as protection while providing none.
    // These two cases are the whole point of the task, so they are stated as their own criteria.
    // ---------------------------------------------------------------------------------------------

    [Theory]
    [InlineData(null)]      // Dataverse fallback: creator never persisted, never mapped.
    [InlineData("")]        // Defensive: an empty string must not read as "no owner recorded, so allow".
    [InlineData("   ")]     // Whitespace must not slip past a bare IsNullOrEmpty guard either.
    public async Task Get_OfficeJobStatus_WhenJobRecordsNoOwner_IsRefused(string? unownedValue)
    {
        var jobId = Guid.NewGuid();
        var officeService = _factory.UseOfficeServiceMock();

        // The filter resolves the job through the (jobId, ct) overload — the one that deliberately carries
        // no caller, so the filter sees the raw record. With no recorded owner there is nothing to compare
        // the caller against, so the ONLY safe answer is refusal.
        officeService
            .Setup(s => s.GetJobStatusAsync(jobId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(BuildJob(jobId, createdBy: unownedValue));

        // Deliberately also satisfy the handler overload. If the filter were to admit the caller, the
        // request would succeed end to end — which is what makes the fail-open exploitable rather than
        // merely untidy, and what makes a 200 here a genuine RED rather than an incidental one.
        officeService
            .Setup(s => s.GetJobStatusAsync(jobId, It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(BuildJob(jobId, createdBy: unownedValue));

        var client = _factory.CreateClient();

        var response = await client.GetAsync($"/api/office/jobs/{jobId}");

        response.StatusCode.Should().NotBe(
            HttpStatusCode.OK,
            "a job whose owner was never recorded must not be disclosed to an arbitrary authenticated caller (ADR-017)");
        response.StatusCode.Should().Be(HttpStatusCode.Forbidden);
    }

    /// <summary>
    /// The retired production test-job backdoor (task 067). <c>OfficeService.GetJobStatusAsync</c> used to
    /// answer the hard-coded id <c>00000000-0000-0000-0000-000000000001</c> with a fabricated
    /// <c>Running</c> status — in production, to any authenticated caller, stamping
    /// <c>CreatedBy = userId</c> so the caller always "owned" it. This exercises the REAL
    /// <see cref="IOfficeService"/> (the base factory does not mock it), so it fails if the backdoor
    /// is ever reintroduced.
    /// </summary>
    [Fact]
    public async Task Get_OfficeJobStatus_ForRetiredTestJobId_IsNotServedFabricatedStatus()
    {
        var client = _factory.CreateClient();

        var response = await client.GetAsync("/api/office/jobs/00000000-0000-0000-0000-000000000001");

        response.StatusCode.Should().NotBe(
            HttpStatusCode.OK,
            "the hard-coded test job must not serve fabricated status from a production code path");
        response.StatusCode.Should().Be(HttpStatusCode.NotFound);
    }

    private static JobStatusResponse BuildJob(Guid jobId, string? createdBy) => new()
    {
        JobId = jobId,
        Status = JobStatus.Running,
        JobType = JobType.EmailSave,
        CreatedAt = DateTimeOffset.UtcNow,
        CreatedBy = createdBy
    };
}

/// <summary>
/// Office test host that replaces <see cref="IOfficeService"/> with a mock so job-ownership
/// authorization (<c>JobOwnershipFilter</c>) can be exercised deterministically without a
/// real job store. Inherits all configuration (test auth, in-memory cache, disabled rate
/// limiting) from <see cref="OfficeTestWebAppFactory"/>.
/// </summary>
/// <remarks>
/// Two modes. <c>new OfficeJobOwnershipTestWebAppFactory()</c> is one host per test with the mock always registered (a consumer
/// outside this class, <c>OfficeEndpointsContractTests</c>, builds it that way). <see cref="OfficeJobOwnershipSharedHost"/> is the
/// shared-host mode (bff-test-host-sharing-r1 task 025): one host for a test class that derives from
/// <c>SharedHostTest&lt;TFixture&gt;</c>, where the mock is an override: <see cref="UseOfficeServiceMock"/> makes it the
/// <see cref="IOfficeService"/> for the rest of the test, and until then the host serves the registered one, as the plain
/// <see cref="OfficeTestWebAppFactory"/> host did for the tests that did not swap it.
/// </remarks>
public class OfficeJobOwnershipTestWebAppFactory : OfficeTestWebAppFactory
{
    // Per-test mode: always set (to the mock). Shared-host mode: a slot the fixture unsets before every test.
    private Slot<IOfficeService> _officeService = new();

    public OfficeJobOwnershipTestWebAppFactory()
    {
        _officeService.Set(OfficeServiceMock.Object);
    }

    public Mock<IOfficeService> OfficeServiceMock { get; } = new(MockBehavior.Loose);

    /// <summary>
    /// Shared-host mode: registers with <paramref name="sharedHost"/> the resets of what a test writes to this host (the base
    /// factory's: ownership double, caches) and of this factory's: the mock, emptied of setups, and the override, unset (the
    /// host serves the registered <see cref="IOfficeService"/>). Call it from the derived constructor, before the host is built.
    /// </summary>
    protected void EnableJobOwnershipSharedHost(SharedHostFixture sharedHost)
    {
        EnableSharedHost(sharedHost);
        _officeService = sharedHost.CreateSlot<IOfficeService>();
        sharedHost.Register(OfficeServiceMock.Reset);
    }

    /// <summary>
    /// Makes <see cref="OfficeServiceMock"/> the <see cref="IOfficeService"/> for the rest of the current test (a shared host
    /// serves the registered one until a test calls this; the next test starts without it) and returns it.
    /// </summary>
    public Mock<IOfficeService> UseOfficeServiceMock()
    {
        _officeService.Set(OfficeServiceMock.Object);
        return OfficeServiceMock;
    }

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        base.ConfigureWebHost(builder);

        builder.ConfigureTestServices(services =>
        {
            // What IOfficeService resolved to without the swap, read from the registration in place when this runs.
            var registered = Registered<IOfficeService>(services);

            services.RemoveAll<IOfficeService>();
            services.AddScoped<IOfficeService>(sp => _officeService.IsSet ? _officeService.Current : registered(sp));
        });
    }

    /// <summary>Builds <typeparamref name="T"/> as the last registration of it in <paramref name="services"/> would.</summary>
    private static Func<IServiceProvider, T> Registered<T>(IServiceCollection services)
        where T : class
    {
        var descriptor = services.Last(d => d.ServiceType == typeof(T));
        if (descriptor.ImplementationFactory is { } factory)
        {
            return sp => (T)factory(sp);
        }

        if (descriptor.ImplementationInstance is { } instance)
        {
            return _ => (T)instance;
        }

        var implementation = descriptor.ImplementationType ?? typeof(T);
        return sp => (T)ActivatorUtilities.CreateInstance(sp, implementation);
    }
}

/// <summary>
/// bff-test-host-sharing-r1 task 025: <see cref="OfficeJobOwnershipTestWebAppFactory"/> in its shared-host mode, as the class
/// fixture of a test class that derives from <c>SharedHostTest&lt;TFixture&gt;</c> (copy
/// <c>OfficeEndpointAuthorizationContractTests</c>). A test that is about job ownership calls
/// <see cref="OfficeJobOwnershipTestWebAppFactory.UseOfficeServiceMock"/>; every other test runs on the host's own
/// <see cref="IOfficeService"/>.
/// </summary>
public sealed class OfficeJobOwnershipSharedHost : OfficeJobOwnershipTestWebAppFactory, ISharedHostFixture
{
    public OfficeJobOwnershipSharedHost()
    {
        SharedHost = new SharedHostFixture(GetType());
        EnableJobOwnershipSharedHost(SharedHost);
    }

    /// <summary>The reset registry and overlap guard.</summary>
    public SharedHostFixture SharedHost { get; }
}
