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
/// spaarke-ip-module-r1 (PCT filing date, slice 3): an IP change request is a <c>sprk_processingjob</c> row of job type 10, not an Office job. The
/// Office job status, its stream and the save's idempotency check never answer with one.
/// </summary>
/// <remarks>As in <see cref="OfficeJobStatusIntakeRunContractTests"/>: the row is a copy of one the real save wrote, so only its job type can keep it out,
/// and the copy with the Office job type is the control.</remarks>
public class OfficeJobStatusIpFactsChangedContractTests(OfficeVersionSaveSharedHost fixture)
    : SharedHostTest<OfficeVersionSaveSharedHost>(fixture), IClassFixture<OfficeVersionSaveSharedHost>
{
    private static readonly byte[] Docx = MinimalDocx.Create("ip change request isolation");

    [Theory]
    [InlineData("")]
    [InlineData("/stream")]
    public async Task TheStatusAndItsStream_OfAnIpChangeRequest_AreNotFound(string route)
    {
        var world = Fixture.UseNewWorld();
        var client = Fixture.CreateClient();
        var saved = await client.PostAsJsonAsync("/api/office/save", OfficeVersionSaveWorld.NewDocumentSave("Brief.docx", Docx));
        var jobId = (await saved.Content.ReadFromJsonAsync<SaveResponse>())!.JobId!.Value;
        var office = world.CloneJobRowAsAnotherProcessWouldSeeIt(jobId);
        var ip = world.CloneJobRowAsAnotherProcessWouldSeeIt(jobId);
        world.JobRows[ip]["JobType"] = (int)ProcessingJobType.IpFactsChanged;

        (await client.GetAsync($"/api/office/jobs/{office}{route}")).StatusCode.Should().Be(HttpStatusCode.OK, "the control: this caller's Office job");
        (await client.GetAsync($"/api/office/jobs/{ip}{route}")).StatusCode.Should().Be(HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task ARepeatedSave_IsNoDuplicateOfAnIpChangeRequest_WithTheSameKey()
    {
        var world = Fixture.UseNewWorld();
        var request = OfficeVersionSaveWorld.NewDocumentSave("Brief.docx", Docx);
        (await SaveAsync(request, "first")).StatusCode.Should().Be(HttpStatusCode.Accepted);
        var (rowId, row) = world.JobRows.Should().ContainSingle().Subject;

        (await SaveAsync(request, "control")).StatusCode.Should().Be(HttpStatusCode.OK, "the control: a duplicate of the Office job");

        row["JobType"] = (int)ProcessingJobType.IpFactsChanged;
        var answer = await SaveAsync(request, "repeat");

        // The save goes on as a new one, to the check of the file's name, which the first save has taken.
        answer.StatusCode.Should().Be(HttpStatusCode.Conflict);
        (await answer.Content.ReadAsStringAsync()).Should().Contain("OFFICE_020").And.NotContain(rowId.ToString("D"));
        world.JobRows.Should().HaveCount(2, "it has a job of its own");
    }

    /// <summary>The header names the stored response only (the job's key comes from the body), so with a key of its own a repeated request is
    /// not answered from that store: the job row decides.</summary>
    private async Task<HttpResponseMessage> SaveAsync(SaveRequest request, string responseKey)
    {
        var client = Fixture.CreateClient();
        client.DefaultRequestHeaders.Add("X-Idempotency-Key", responseKey);
        return await client.PostAsJsonAsync("/api/office/save", request);
    }
}
