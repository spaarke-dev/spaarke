// KEEP path classification (ADR-038 §2 + tests/CLAUDE.md):
//   - Category: `security-auth`
//   - Path:     `tests/integration/auth/Documents/**`
//   - Justification: spaarkeai-mcp-bff-api-r3 task 022 — the server-side save of a staged file writes as the application after
//     deciding as the CALLER. Each test pins a refusal that must happen before any Graph or Dataverse write: no caller, another
//     caller's or another tenant's draft, a record the caller cannot read, a record the caller may not add content to, and a
//     rights probe that cannot answer. Uses the data-mutation suite's composition (StagedSaveRig): module-boundary doubles only.

using FluentAssertions;
using Spaarke.Dataverse;
using Sprk.Bff.Api.Services.Documents;
using Sprk.Bff.Api.Tests.DataMutation.DocumentContainer;
using Xunit;
using Relocation = Sprk.Bff.Api.Tests.DataMutation.DocumentContainer.DocumentContainerRelocatorTests;

namespace Sprk.Bff.Api.Tests.Auth.Documents;

public class StagedDocumentPersistServiceAuthTests
{
    private static readonly string OtherTenant = "22c00000-0000-4000-8000-0000000000cc";

    [Theory]
    [InlineData("", StagedSaveRig.Tenant)]
    [InlineData("not-a-guid", StagedSaveRig.Tenant)]
    [InlineData(null, "")]
    [InlineData(null, "not-a-guid")]
    public async Task SaveAsync_WithoutACallerOidOrTenant_IsRefusedBeforeAnyGraphOrDataverseCall(string? oid, string tenant)
    {
        var rig = new StagedSaveRig();

        var result = await rig.SaveAsync(rig.Request(oid: oid ?? Relocation.Creator, tenant: tenant));

        result.Should().Be(new StagedDocumentSaveResult(null, StagedDocumentSaveCodes.CallerRequired));
        rig.Probe.RightsCalls.Should().BeEmpty();
        rig.AssertNothingWritten();
    }

    [Fact]
    public async Task SaveAsync_ARequestWithNoSignedInCaller_IsRefusedBeforeAnyCall()
    {
        var rig = new StagedSaveRig();
        var anonymous = rig.Http();
        anonymous.User = new System.Security.Claims.ClaimsPrincipal(new System.Security.Claims.ClaimsIdentity());

        var result = await rig.SaveAsync(rig.Request(), anonymous);

        result.Should().Be(new StagedDocumentSaveResult(null, StagedDocumentSaveCodes.CallerRequired));
        rig.Probe.RightsCalls.Should().BeEmpty();
        rig.AssertNothingWritten();
    }

    [Fact]
    public async Task SaveAsync_AnotherCallersDraft_IsRefused_AndNothingIsRead()
    {
        var rig = new StagedSaveRig();

        var result = await rig.SaveAsync(rig.Request(oid: Relocation.OtherPersonObjectId.ToString("D")));

        result.Should().Be(new StagedDocumentSaveResult(null, StagedDocumentSaveCodes.CallerRequired));
        rig.Probe.RightsCalls.Should().BeEmpty();
        rig.AssertNothingWritten();
    }

    [Fact]
    public async Task SaveAsync_ADraftOfAnotherTenant_IsRefused_AndNothingIsRead()
    {
        var rig = new StagedSaveRig();

        var result = await rig.SaveAsync(rig.Request(tenant: OtherTenant));

        result.Should().Be(new StagedDocumentSaveResult(null, StagedDocumentSaveCodes.CallerRequired));
        rig.Probe.RightsCalls.Should().BeEmpty();
        rig.AssertNothingWritten();
    }

    [Fact]
    public async Task SaveAsync_ARecordTheCallerCannotRead_IsTheUniformNotFound_AndNothingIsUploadedOrCreated()
    {
        // No rights on this record: the caller's token cannot read it (it does not exist, or it is another tenant's record).
        var rig = new StagedSaveRig();
        var unreadable = Guid.Parse("22d00000-0000-4000-8000-0000000000d1");

        var result = await rig.SaveAsync(rig.Request(record: unreadable));

        result.Should().Be(new StagedDocumentSaveResult(null, StagedDocumentSaveCodes.RecordNotFound));
        rig.Probe.RightsCalls.Should().ContainSingle().Which.Should().Be(("sprk_matters", unreadable, true));
        rig.AssertNothingWritten();
    }

    [Fact]
    public async Task SaveAsync_ARecordTheCallerCanReadButNotAddContentTo_IsRefused_AndNothingIsUploadedOrCreated()
    {
        var rig = new StagedSaveRig();
        rig.Probe.Grant("sprk_matters", Relocation.PlainMatter, AccessRights.Read | AccessRights.Write);

        var result = await rig.SaveAsync(rig.Request());

        result.Should().Be(new StagedDocumentSaveResult(null, StagedDocumentSaveCodes.RecordAccessDenied));
        rig.AssertNothingWritten();
    }

    [Fact]
    public async Task SaveAsync_WithoutTheCallersBearerToken_IsTheUniformNotFound()
    {
        var rig = new StagedSaveRig();

        var result = await rig.SaveAsync(rig.Request(), rig.Http(withToken: false));

        result.Should().Be(new StagedDocumentSaveResult(null, StagedDocumentSaveCodes.RecordNotFound));
        rig.AssertNothingWritten();
    }

    [Fact]
    public async Task SaveAsync_WhenTheRightsProbeFaults_FailsClosedAsNotFound()
    {
        var rig = new StagedSaveRig();
        rig.Probe.ThrowOnEveryCall = new HttpRequestException("Dataverse unavailable");

        var result = await rig.SaveAsync(rig.Request());

        result.Should().Be(new StagedDocumentSaveResult(null, StagedDocumentSaveCodes.RecordNotFound));
        rig.AssertNothingWritten();
    }
}
