using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using FluentAssertions;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Query;
using Moq;
using Spaarke.Dataverse;
using Spaarke.Scheduling;
using Sprk.Bff.Api.Api.Admin.Models;
using Sprk.Bff.Api.Infrastructure.Dataverse;
using Sprk.Bff.Api.Services.Communication;
using Sprk.Bff.Api.Tests.Api.Admin;
using Xunit;

namespace Sprk.Bff.Api.Tests.Auth.Admin;

/// <summary>
/// spaarkeai-word-add-in-r1 task 158 part 2C2 (uac-r2 M8): <c>POST /api/admin/jobs/email-document-filing-alignment/runs</c> — the
/// email-document backfill pass, report or apply. Only an administrator starts it (the group's SystemAdmin policy); every request
/// rule is checked before the job's lease is taken, a missing or unknown mode is a report (which writes nothing), and a refused
/// request starts no run.
/// </summary>
/// <remarks>
/// Real host (<see cref="AdminJobsTestFixture"/>: the real SystemAdmin policy, the real scheduler host, registry and in-memory run
/// store, the real <see cref="EmailDocumentFilingAlignmentJob"/>). Only the Dataverse boundary is doubled
/// (<see cref="EmailDocumentFilingRunHostFixture"/>): the listing is empty, so a started run covers no communication and writes
/// nothing — the run's own behaviour is pinned in <c>EmailDocumentFilingAlignmentJobManualRunTests</c>.
/// </remarks>
[Trait("status", "new")]
public sealed class EmailDocumentFilingRunRouteTests : IClassFixture<EmailDocumentFilingRunHostFixture>
{
    private const string Route = "/api/admin/jobs/email-document-filing-alignment/runs";
    private const string JobId = EmailDocumentFilingAlignmentJob.JobIdConstant;

    private readonly EmailDocumentFilingRunHostFixture _fixture;

    public EmailDocumentFilingRunRouteTests(EmailDocumentFilingRunHostFixture fixture)
    {
        _fixture = fixture;
    }

    private int Runs() => _fixture.Store.RunRecords.Count(r => r.JobId == JobId);

    private async Task<JsonElement> RunResultAsync(HttpResponseMessage response)
    {
        response.StatusCode.Should().Be(HttpStatusCode.Accepted, await response.Content.ReadAsStringAsync());
        var trigger = await response.Content.ReadFromJsonAsync<TriggerResponse>();
        trigger!.RunId.Should().NotBeEmpty();
        response.Headers.Location!.ToString().Should().Be($"{Route}/{trigger.RunId}");
        var run = await _fixture.CompletedRunAsync(trigger.RunId);
        run.JobId.Should().Be(JobId);
        run.Trigger.Should().Be(JobRunTrigger.ManualAdmin);
        return JsonDocument.Parse(run.Result!.ResultJson!).RootElement.Clone();
    }

    // =====================================================================================
    // Who may start a run
    // =====================================================================================

    [Fact]
    public async Task AnUnauthenticatedCaller_Gets401_AndNoRunStarts()
    {
        using var client = _fixture.CreateUnauthenticatedClient();
        var before = Runs();

        var response = await client.PostAsJsonAsync(Route, new { mode = "apply" });

        response.StatusCode.Should().Be(HttpStatusCode.Unauthorized);
        Runs().Should().Be(before);
    }

    [Fact]
    public async Task AnAuthenticatedNonAdministrator_Gets403_AndNoRunStarts()
    {
        using var client = _fixture.CreateNonAdminClient();
        var before = Runs();

        var response = await client.PostAsJsonAsync(Route, new { mode = "apply" });

        response.StatusCode.Should().Be(HttpStatusCode.Forbidden);
        Runs().Should().Be(before);
    }

    // =====================================================================================
    // What an administrator's request starts
    // =====================================================================================

    [Fact]
    public async Task AnAdministrator_Gets202WithTheRunId_AndTheRunIsAManualReport()
    {
        using var client = _fixture.CreateAdminClient();

        var json = await RunResultAsync(await client.PostAsJsonAsync(Route, new { mode = "report" }));

        json.GetProperty("manual").GetBoolean().Should().BeTrue();
        json.GetProperty("mode").GetString().Should().Be("report");
        json.GetProperty("passComplete").GetBoolean().Should().BeTrue("the doubled listing is empty");
        json.GetProperty("examined").GetInt32().Should().Be(0);
        _fixture.Writes.Should().BeEmpty("report mode writes nothing");
    }

    [Theory]
    [InlineData("{}")]
    [InlineData("{\"mode\":null}")]
    [InlineData("{\"mode\":\"dry-run\"}")]
    [InlineData("{\"mode\":\"\"}")]
    [InlineData("{\"mode\":\"APPLYING\"}")]
    public async Task AMissingOrUnknownMode_RunsAsReport(string body)
    {
        using var client = _fixture.CreateAdminClient();

        var json = await RunResultAsync(
            await client.PostAsync(Route, new StringContent(body, System.Text.Encoding.UTF8, "application/json")));

        json.GetProperty("mode").GetString().Should().Be("report");
    }

    [Fact]
    public async Task AnEmptyBody_RunsAsReport()
    {
        using var client = _fixture.CreateAdminClient();

        var json = await RunResultAsync(await client.PostAsync(Route, new ByteArrayContent([])));

        json.GetProperty("mode").GetString().Should().Be("report");
    }

    [Fact]
    public async Task TheWordApply_RunsAsApply_AndAfterIdIsPassedThrough()
    {
        using var client = _fixture.CreateAdminClient();
        var afterId = Guid.Parse("15415415-0000-4000-8000-0000000d0001");

        var json = await RunResultAsync(await client.PostAsJsonAsync(Route, new { mode = "Apply", afterId = afterId.ToString("D") }));

        json.GetProperty("mode").GetString().Should().Be("apply");
        json.GetProperty("afterId").GetGuid().Should().Be(afterId);
        _fixture.Listings.Should().Contain(q => q.Criteria.Conditions.Any(c =>
            c.AttributeName == "sprk_communicationid" && c.Operator == ConditionOperator.GreaterThan && (Guid)c.Values.Single() == afterId));
    }

    [Fact]
    public async Task TheRunsOutcome_IsReadFromTheExistingStatusRoute()
    {
        using var client = _fixture.CreateAdminClient();
        var json = await RunResultAsync(await client.PostAsJsonAsync(Route, new { mode = "report" }));
        json.GetProperty("mode").GetString().Should().Be("report");

        var status = await client.GetAsync($"/api/admin/jobs/{JobId}/status");

        status.StatusCode.Should().Be(HttpStatusCode.OK);
        var detail = await status.Content.ReadFromJsonAsync<JobStatusDetail>();
        detail!.RecentRuns.Should().Contain(r => r.Trigger == "ManualAdmin" && r.ResultJson != null && r.ResultJson.Contains("\"manual\":true"));
    }

    // =====================================================================================
    // Refusals start no run
    // =====================================================================================

    [Theory]
    [InlineData("not json", EmailDocumentFilingRunReason.BodyInvalid)]
    [InlineData("null", EmailDocumentFilingRunReason.BodyInvalid)]
    [InlineData("[]", EmailDocumentFilingRunReason.BodyInvalid)]
    [InlineData("\"a string\"", EmailDocumentFilingRunReason.BodyInvalid)]
    [InlineData("{\"mode\":\"report\",\"afterId\":\"not-a-guid\"}", EmailDocumentFilingRunReason.AfterIdInvalid)]
    [InlineData("{\"mode\":\"report\",\"afterId\":\"00000000-0000-0000-0000-000000000000\"}", EmailDocumentFilingRunReason.AfterIdInvalid)]
    public async Task ARefusedRequest_Gets400WithItsReasonCode_AndStartsNoRun(string body, string reasonCode)
    {
        using var client = _fixture.CreateAdminClient();
        var before = Runs();

        var response = await client.PostAsync(Route, new StringContent(body, System.Text.Encoding.UTF8, "application/json"));
        var text = await response.Content.ReadAsStringAsync();

        response.StatusCode.Should().Be(HttpStatusCode.BadRequest, text);
        RecordRepairPassTriggerAuthTests.ReasonCode(text).Should().Be(reasonCode);
        text.Should().NotContain("Exception").And.NotContain("   at ");
        Runs().Should().Be(before, "a refused request starts no run");
    }

    [Fact]
    public async Task WhileTheJobsLeaseIsHeld_TheRouteAnswers409_AndStartsNoRun()
    {
        using var client = _fixture.CreateAdminClient();
        var lease = _fixture.Services.GetRequiredService<IScheduledJobLease>();
        var grant = await lease.TryAcquireAsync(JobId, occurrenceUtc: null, TimeSpan.FromMinutes(5), CancellationToken.None);
        grant.Status.Should().Be(ScheduledJobLeaseStatus.Granted);
        var before = Runs();

        try
        {
            var response = await client.PostAsJsonAsync(Route, new { mode = "report" });

            response.StatusCode.Should().Be(HttpStatusCode.Conflict);
            Runs().Should().Be(before);
        }
        finally
        {
            await lease.ReleaseAsync(JobId, grant.Token!, CancellationToken.None);
        }
    }

    [Fact]
    public async Task AStartedRun_IsLoggedOnce_WithTheCallersObjectId_TheRunIdAndTheMode()
    {
        using var client = _fixture.CreateAdminClient();

        var response = await client.PostAsJsonAsync(Route, new { mode = "report" });

        response.StatusCode.Should().Be(HttpStatusCode.Accepted);
        var trigger = await response.Content.ReadFromJsonAsync<TriggerResponse>();
        var entry = _fixture.Logs.Entries
            .Where(e => e.Message.StartsWith("Email-document filing run started", StringComparison.Ordinal) && Equals(e.Properties["RunId"], trigger!.RunId))
            .Should().ContainSingle().Subject;
        entry.Level.Should().Be(LogLevel.Information);
        entry.Properties["Oid"].Should().Be("test-admin-jobs-user-id");
        entry.Properties["Mode"].Should().Be("report");
        entry.Message.Should().NotContain("admin-token");
        await _fixture.CompletedRunAsync(trigger!.RunId);
    }
}

/// <summary>Part 2C2: with the emergency stop on (<c>EmailDocumentFilingAlignment:WritesEnabled</c> = false) an apply request is
/// refused and starts no run; a report still starts.</summary>
[Trait("status", "new")]
public sealed class EmailDocumentFilingRunWritesDisabledTests : IClassFixture<EmailDocumentFilingRunWritesDisabledHostFixture>
{
    private const string Route = "/api/admin/jobs/email-document-filing-alignment/runs";

    private readonly EmailDocumentFilingRunWritesDisabledHostFixture _fixture;

    public EmailDocumentFilingRunWritesDisabledTests(EmailDocumentFilingRunWritesDisabledHostFixture fixture)
    {
        _fixture = fixture;
    }

    [Fact]
    public async Task AnApplyRequest_Gets409WritesDisabled_AndStartsNoRun_AReportStillStarts()
    {
        using var client = _fixture.CreateAdminClient();

        var apply = await client.PostAsJsonAsync(Route, new { mode = "apply" });
        var text = await apply.Content.ReadAsStringAsync();

        apply.StatusCode.Should().Be(HttpStatusCode.Conflict, text);
        RecordRepairPassTriggerAuthTests.ReasonCode(text).Should().Be(EmailDocumentFilingRunReason.WritesDisabled);
        _fixture.Store.RunRecords.Should().NotContain(r => r.JobId == EmailDocumentFilingAlignmentJob.JobIdConstant);

        var report = await client.PostAsJsonAsync(Route, new { mode = "report" });
        report.StatusCode.Should().Be(HttpStatusCode.Accepted);
        var trigger = await report.Content.ReadFromJsonAsync<TriggerResponse>();
        await _fixture.CompletedRunAsync(trigger!.RunId);
    }
}

/// <summary>Part 2C2: the admin-jobs host with its Dataverse boundary doubled — the email listing is empty (every query is recorded in
/// <see cref="Listings"/>) and no write is possible (<see cref="Writes"/> stays empty).</summary>
public class EmailDocumentFilingRunHostFixture : AdminJobsTestFixture
{
    public CapturingLogs Logs { get; } = new();

    public List<QueryExpression> Listings { get; } = [];

    public List<string> Writes { get; } = [];

    /// <summary>#3876: the write switch fails closed, so this host turns writes on; a host of the switch sets another value
    /// (<see langword="null"/>: the key is absent).</summary>
    protected virtual string? WritesEnabled => "true";

    /// <summary>The report's reads are doubled; the registration test turns that off to prove the real composition resolves.</summary>
    protected virtual bool DoubleEnrichment => true;

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        base.ConfigureWebHost(builder);

        builder.ConfigureLogging(logging => logging.AddProvider(Logs));
        if (WritesEnabled is { } enabled)
        {
            builder.ConfigureAppConfiguration((_, config) => config.AddInMemoryCollection(new Dictionary<string, string?>
            {
                [EmailDocumentFilingAlignmentJob.WritesEnabledKey] = enabled,
            }));
        }

        builder.ConfigureTestServices(services =>
        {
            var entities = new Mock<IGenericEntityService>();
            entities.Setup(e => e.RetrieveMultipleAsync(It.IsAny<QueryExpression>(), It.IsAny<CancellationToken>()))
                .Callback((QueryExpression query, CancellationToken _) =>
                {
                    lock (Listings)
                    {
                        Listings.Add(query);
                    }
                })
                .ReturnsAsync(new EntityCollection());
            entities.Setup(e => e.UpdateAsync(It.IsAny<string>(), It.IsAny<Guid>(), It.IsAny<Dictionary<string, object>>(), It.IsAny<CancellationToken>()))
                .Callback((string table, Guid id, Dictionary<string, object> _, CancellationToken _) => Writes.Add($"{table} {id}"));
            services.RemoveAll<IGenericEntityService>();
            services.AddSingleton(entities.Object);

            // The report's reads (external grants, containers, Access Permission) are not what this host proves.
            if (!DoubleEnrichment)
                return;

            services.RemoveAll<EmailDocumentBackfillEnrichment>();
            services.AddScoped(_ => new EmailDocumentBackfillEnrichment(
                new EmailDocumentEnrichmentSources(
                    (_, _, _) => Task.FromResult(false),
                    (_, _) => Task.FromResult<Guid?>(null),
                    (_, _) => Task.FromResult(false),
                    (_, _, _) => Task.FromResult(new ContainerDecision(ContainerDecisionOutcome.Unresolved, null)),
                    (_, _, _) => Task.FromResult<int?>(null)),
                Microsoft.Extensions.Logging.Abstractions.NullLogger<EmailDocumentBackfillEnrichment>.Instance));
        });
    }

    /// <summary>The run's record once the job has finished (the trigger returns before it does).</summary>
    public async Task<InMemoryBackgroundJobStore.RunRecord> CompletedRunAsync(Guid runId)
    {
        var deadline = DateTime.UtcNow.AddSeconds(10);
        while (DateTime.UtcNow < deadline)
        {
            if (Store.RunRecords.FirstOrDefault(r => r.RunId == runId && r.CompletedAtUtc is not null) is { } done)
                return done;

            await Task.Delay(25);
        }

        throw new TimeoutException($"Test: run {runId} did not finish.");
    }
}

/// <summary>Part 2C2: the same host with the emergency stop on.</summary>
public sealed class EmailDocumentFilingRunWritesDisabledHostFixture : EmailDocumentFilingRunHostFixture
{
    protected override string? WritesEnabled => "false";
}

/// <summary>#3876: the same host with the write switch absent — writes are off (fail closed).</summary>
public sealed class EmailDocumentFilingRunWritesAbsentHostFixture : EmailDocumentFilingRunHostFixture
{
    protected override string? WritesEnabled => null;
}

/// <summary>#3876 (K10): with the write switch absent an apply request is refused like an explicit false; a report still starts.
/// Before the fix an absent switch let the apply start.</summary>
[Trait("status", "new")]
public sealed class EmailDocumentFilingRunWritesAbsentTests : IClassFixture<EmailDocumentFilingRunWritesAbsentHostFixture>
{
    private const string Route = "/api/admin/jobs/email-document-filing-alignment/runs";

    private readonly EmailDocumentFilingRunWritesAbsentHostFixture _fixture;

    public EmailDocumentFilingRunWritesAbsentTests(EmailDocumentFilingRunWritesAbsentHostFixture fixture)
    {
        _fixture = fixture;
    }

    [Fact]
    public async Task AnApplyRequest_WithTheSwitchAbsent_Gets409WritesDisabled_AndStartsNoRun()
    {
        using var client = _fixture.CreateAdminClient();

        var apply = await client.PostAsJsonAsync(Route, new { mode = "apply" });
        var text = await apply.Content.ReadAsStringAsync();

        apply.StatusCode.Should().Be(HttpStatusCode.Conflict, text);
        RecordRepairPassTriggerAuthTests.ReasonCode(text).Should().Be(EmailDocumentFilingRunReason.WritesDisabled);
        _fixture.Store.RunRecords.Should().NotContain(r => r.JobId == EmailDocumentFilingAlignmentJob.JobIdConstant);
    }
}

/// <summary>Part 2C2: the same host with the REAL enrichment registration.</summary>
public sealed class EmailDocumentFilingRunRealEnrichmentHostFixture : EmailDocumentFilingRunHostFixture
{
    protected override bool DoubleEnrichment => false;
}

/// <summary>Part 2C2: the manual run resolves its report reads from the host as composed (a missing registration would fail only at
/// the first run).</summary>
[Trait("status", "new")]
public sealed class EmailDocumentFilingRunRegistrationTests : IClassFixture<EmailDocumentFilingRunRealEnrichmentHostFixture>
{
    private readonly EmailDocumentFilingRunRealEnrichmentHostFixture _fixture;

    public EmailDocumentFilingRunRegistrationTests(EmailDocumentFilingRunRealEnrichmentHostFixture fixture)
    {
        _fixture = fixture;
    }

    [Fact]
    public async Task AReportRun_OnTheRealHostComposition_ResolvesItsReadsAndCompletes()
    {
        using var client = _fixture.CreateAdminClient();

        var response = await client.PostAsJsonAsync("/api/admin/jobs/email-document-filing-alignment/runs", new { mode = "report" });
        response.StatusCode.Should().Be(HttpStatusCode.Accepted);
        var trigger = await response.Content.ReadFromJsonAsync<TriggerResponse>();
        var run = await _fixture.CompletedRunAsync(trigger!.RunId);
        run.Result!.Success.Should().BeTrue(run.Result.ErrorMessage);
    }
}
