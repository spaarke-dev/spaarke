using System.Net;
using System.Net.Http.Json;
using FluentAssertions;
using Sprk.Bff.Api.Models;
using Sprk.Bff.Api.Models.Office;
using Sprk.Bff.Api.Tests.Shared.Office;
using Sprk.Bff.Api.Tests.TestInfrastructure.SharedHost;
using Xunit;

namespace Sprk.Bff.Api.Tests.Api.Office;

/// <summary>
/// spaarke-intake-pipeline-r1 FR-06b (task 011): <c>sprk_processingjob</c> now holds two kinds of record, an Office save
/// and an intake pipeline run (<c>sprk_jobtype</c> = Intake run). The Office job-status read must never return an intake
/// run, even to the user who started the request that the run belongs to.
/// </summary>
/// <remarks>
/// The two clones below are byte-identical copies of a row the real save wrote, so each carries the caller as its creator
/// and would pass <c>JobOwnershipFilter</c>. The only difference is <c>sprk_jobtype</c>. The Office clone is the control:
/// it proves the arrangement would serve the row, so the 404 for the intake clone is the job-type rule and nothing else.
/// </remarks>
public class OfficeJobStatusIntakeRunContractTests(OfficeVersionSaveSharedHost fixture)
    : SharedHostTest<OfficeVersionSaveSharedHost>(fixture), IClassFixture<OfficeVersionSaveSharedHost>
{
    private static readonly byte[] Docx = MinimalDocx.Create("intake run isolation");

    [Fact]
    public async Task JobStatus_ForAnIntakeRunTheCallerCreated_ReturnsNotFound_WhileTheSameCallersOfficeJobIsServed()
    {
        var world = Fixture.UseNewWorld();
        var client = Fixture.CreateClient();

        var saved = await client.PostAsJsonAsync("/api/office/save", OfficeVersionSaveWorld.NewDocumentSave("Brief.docx", Docx));
        saved.StatusCode.Should().Be(HttpStatusCode.Accepted, await saved.Content.ReadAsStringAsync());
        var saveResponse = (await saved.Content.ReadFromJsonAsync<SaveResponse>())!;

        var officeJobId = world.CloneJobRowAsAnotherProcessWouldSeeIt(saveResponse.JobId!.Value);
        var intakeRunId = world.CloneJobRowAsAnotherProcessWouldSeeIt(saveResponse.JobId!.Value);
        world.JobRows[intakeRunId]["JobType"] = (int)ProcessingJobType.IntakeRun;

        var office = await client.GetAsync($"/api/office/jobs/{officeJobId}");
        var intake = await client.GetAsync($"/api/office/jobs/{intakeRunId}");

        office.StatusCode.Should().Be(HttpStatusCode.OK, "the control: this caller owns the cloned Office job");
        intake.StatusCode.Should().Be(HttpStatusCode.NotFound,
            "an intake run is not an Office job, whoever created it (FR-06b)");
    }

    [Fact(DisplayName = "405an (uac-r2 2026-12-26): the job status and its stream never show a mark of the rules engine, not even to the person it names")]
    public async Task JobStatus_ForADeletionMark_IsRefused()
    {
        var world = Fixture.UseNewWorld();
        var client = Fixture.CreateClient();
        var saved = await client.PostAsJsonAsync("/api/office/save", OfficeVersionSaveWorld.NewDocumentSave("Brief.docx", Docx));
        var saveResponse = (await saved.Content.ReadFromJsonAsync<SaveResponse>())!;
        var mark = Sprk.Bff.Api.Services.Rules.Evaluation.RunRecorder.DeletionMarkRequest(
            new Sprk.Bff.Api.Services.Rules.Evaluation.ActionDeletionMark(Guid.NewGuid(), Guid.NewGuid(), 1, [], Guid.NewGuid(), NodaTime.Instant.FromUtc(2026, 12, 26, 9, 0)),
            ofPeriod: false, Guid.NewGuid()).Target;
        var id = world.CloneJobRowAsAnotherProcessWouldSeeIt(saveResponse.JobId!.Value);
        var row = world.JobRows[id];
        row["JobType"] = (int)ProcessingJobType.RulesEvaluation;
        row["Result"] = mark["sprk_result"]; // the mark's own document names no Office creator, and the row has no sprk_initiatedby
        row.Remove("InitiatedBy");
        row.Remove("InitiatedByOid");

        foreach (var route in new[] { $"/api/office/jobs/{id}", $"/api/office/jobs/{id}/stream" })
        {
            var answer = await client.GetAsync(route);
            answer.StatusCode.Should().Be(HttpStatusCode.Forbidden, "no creator is recorded on it, so it is nobody's Office job");
            (await answer.Content.ReadAsStringAsync()).Should().NotContain("deletedBy").And.NotContain("sprk_").And.NotContain("rules.action");
        }
    }
}
