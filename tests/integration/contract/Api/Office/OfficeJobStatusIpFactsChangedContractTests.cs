using System.Net;
using System.Net.Http.Json;
using FluentAssertions;
using Sprk.Bff.Api.Models;
using Sprk.Bff.Api.Models.Office;
using Sprk.Bff.Api.Tests.Shared.Office;
using Xunit;

namespace Sprk.Bff.Api.Tests.Api.Office;

/// <summary>
/// spaarke-ip-module-r1 (PCT filing date, slice 3): an IP change request is a <c>sprk_processingjob</c> row of job type 10, not an Office job. The
/// Office job status, its stream and the save's idempotency check never answer with one.
/// </summary>
/// <remarks>As in <see cref="OfficeJobStatusIntakeRunContractTests"/>: the row is a copy of one the real save wrote, so only its job type can keep it out,
/// and the copy with the Office job type is the control.</remarks>
public class OfficeJobStatusIpFactsChangedContractTests
{
    private static readonly byte[] Docx = MinimalDocx.Create("ip change request isolation");

    [Theory]
    [InlineData("")]
    [InlineData("/stream")]
    public async Task TheStatusAndItsStream_OfAnIpChangeRequest_AreNotFound(string route)
    {
        var world = new OfficeVersionSaveWorld();
        using var factory = new OfficeVersionSaveTestWebAppFactory(world);
        var client = factory.CreateClient();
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
        var world = new OfficeVersionSaveWorld();
        var request = OfficeVersionSaveWorld.NewDocumentSave("Brief.docx", Docx);
        using (var first = new OfficeVersionSaveTestWebAppFactory(world))
            (await first.CreateClient().PostAsJsonAsync("/api/office/save", request)).StatusCode.Should().Be(HttpStatusCode.Accepted);
        var (rowId, row) = world.JobRows.Should().ContainSingle().Subject;

        using (var control = new OfficeVersionSaveTestWebAppFactory(world))
            (await control.CreateClient().PostAsJsonAsync("/api/office/save", request)).StatusCode.Should().Be(HttpStatusCode.OK, "the control: a duplicate of the Office job");

        row["JobType"] = (int)ProcessingJobType.IpFactsChanged;
        using var repeat = new OfficeVersionSaveTestWebAppFactory(world);
        var answer = await repeat.CreateClient().PostAsJsonAsync("/api/office/save", request);

        // The save goes on as a new one, to the check of the file's name, which the first save has taken.
        answer.StatusCode.Should().Be(HttpStatusCode.Conflict);
        (await answer.Content.ReadAsStringAsync()).Should().Contain("OFFICE_020").And.NotContain(rowId.ToString("D"));
        world.JobRows.Should().HaveCount(2, "it has a job of its own");
    }
}
