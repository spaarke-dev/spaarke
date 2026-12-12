// -----------------------------------------------------------------------------
// ArtifactManifestVerifierTests.cs
//
// L2 CONTROL-PLANE unit tests for ArtifactManifestVerifier (task 132, Wave
// G-3). Proves the real Azure.Storage.Blobs SDK download + JSON-parse + gate-
// verification path via the SAME <see cref="ArmSdkTestFakes.NewBlobContainerClient"/>
// fake-transport helper task 123's ArmDeploymentRunnerTests.cs already
// authored for the SAME `provisioning-artifacts` container (CLAUDE.md §11 —
// extend, don't duplicate the fake-transport plumbing). ADR-038 path #1.
// -----------------------------------------------------------------------------

using System.Net;
using Azure;
using FluentAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Sprk.Provisioning.ControlPlane.Handlers.BffDeploy;
using Xunit;

namespace Sprk.Provisioning.ControlPlane.Tests.Handlers;

public sealed class ArtifactManifestVerifierTests
{
    private static BffDeployOptions NewOptions() => new()
    {
        ProvisioningArtifactsContainerUri = "https://faketest.blob.core.windows.net/provisioning-artifacts",
        ArtifactManifestBlobName = "latest.json",
    };

    private static string AllGreenManifestJson(string buildId = "2026.08.19-1", string artifactBlobName = "bff-api-2026.08.19-1.zip") =>
        $$"""
        {
          "buildId": "{{buildId}}",
          "sha": "abc123def456",
          "sizeBytes": 44500000,
          "publishedAt": "2026-08-19T12:00:00Z",
          "artifactBlobName": "{{artifactBlobName}}",
          "gates": {
            "r3AnalyzersAsErrors": "Passed",
            "godClassRatchet": "Passed",
            "archTests": "Passed",
            "namingConformance": "Passed",
            "graphAppRoleParity": "Skipped"
          }
        }
        """;

    // ---------- T1 verified happy path ----------

    [Fact]
    public async Task VerifyAsync_AllGatesGreen_NoRequestedBuildId_ReturnsVerified()
    {
        var handler = ArmSdkTestFakes.NewHandler(request =>
        {
            request.RequestUri!.AbsolutePath.Should().EndWith("/latest.json");
            return ArmSdkTestFakes.JsonResponse(HttpStatusCode.OK, AllGreenManifestJson());
        });

        var verifier = new ArtifactManifestVerifier(
            ArmSdkTestFakes.NewBlobContainerClient(handler),
            Options.Create(NewOptions()),
            NullLogger<ArtifactManifestVerifier>.Instance);

        var result = await verifier.VerifyAsync(new ArtifactManifestVerificationRequest(null), CancellationToken.None);

        var verified = result.Should().BeOfType<ArtifactManifestVerificationResult.Verified>().Subject;
        verified.Manifest.BuildId.Should().Be("2026.08.19-1");
        verified.Manifest.ArtifactBlobName.Should().Be("bff-api-2026.08.19-1.zip");
        verified.Manifest.SizeBytes.Should().Be(44500000L);
        verified.Manifest.Gates["graphAppRoleParity"].Should().Be("Skipped");
    }

    // ---------- P3 the requiredAncestors map (uac-r2 ruling 5) ----------

    [Fact]
    public async Task VerifyAsync_RequiredAncestorsMap_IsParsed_AndAMalformedEntryIsLeftOut()
    {
        var json = AllGreenManifestJson().TrimEnd().TrimEnd('}') + """
              ,
              "requiredAncestors": {
                "placement-job-3786": { "sha": "e92d5898167646344595fe9b430612a83c5fd1d5", "isAncestor": true },
                "not-in-build": { "sha": "0123456789012345678901234567890123456789", "isAncestor": false },
                "string-flag": { "sha": "0123456789012345678901234567890123456789", "isAncestor": "true" },
                "no-sha": { "isAncestor": true }
              }
            }
            """;
        var verifier = new ArtifactManifestVerifier(
            ArmSdkTestFakes.NewBlobContainerClient(ArmSdkTestFakes.NewHandler(_ => ArmSdkTestFakes.JsonResponse(HttpStatusCode.OK, json))),
            Options.Create(NewOptions()),
            NullLogger<ArtifactManifestVerifier>.Instance);

        var result = await verifier.VerifyAsync(new ArtifactManifestVerificationRequest(null), CancellationToken.None);

        var manifest = result.Should().BeOfType<ArtifactManifestVerificationResult.Verified>().Subject.Manifest;
        manifest.Sha.Should().Be("abc123def456");
        manifest.RequiredAncestors.Should().NotBeNull();
        manifest.RequiredAncestors!.Keys.Should().BeEquivalentTo(["placement-job-3786", "not-in-build"],
            "an entry without a string sha and a boolean isAncestor reads as missing, never as an ancestor");
        manifest.RequiredAncestors["placement-job-3786"].Should().Be(
            new Sprk.Provisioning.ControlPlane.Models.BffRequiredAncestor("e92d5898167646344595fe9b430612a83c5fd1d5", true));
        manifest.RequiredAncestors["not-in-build"].IsAncestor.Should().BeFalse();
    }

    [Fact]
    public async Task VerifyAsync_NoRequiredAncestorsMap_IsVerified_WithANullMap()
    {
        // A build published before P3: never an error in H9 — H11c refuses at its own gate.
        var verifier = new ArtifactManifestVerifier(
            ArmSdkTestFakes.NewBlobContainerClient(ArmSdkTestFakes.NewHandler(_ =>
                ArmSdkTestFakes.JsonResponse(HttpStatusCode.OK, AllGreenManifestJson()))),
            Options.Create(NewOptions()),
            NullLogger<ArtifactManifestVerifier>.Instance);

        var result = await verifier.VerifyAsync(new ArtifactManifestVerificationRequest(null), CancellationToken.None);

        result.Should().BeOfType<ArtifactManifestVerificationResult.Verified>().Subject.Manifest.RequiredAncestors.Should().BeNull();
    }

    // ---------- T2 manifest blob not found ----------

    [Fact]
    public async Task VerifyAsync_ManifestNotFound_ReturnsRejected()
    {
        var handler = ArmSdkTestFakes.NewHandler(_ =>
            ArmSdkTestFakes.JsonResponse(HttpStatusCode.NotFound, ArmSdkTestFakes.ArmErrorBody("BlobNotFound", "not found")));

        var verifier = new ArtifactManifestVerifier(
            ArmSdkTestFakes.NewBlobContainerClient(handler),
            Options.Create(NewOptions()),
            NullLogger<ArtifactManifestVerifier>.Instance);

        var result = await verifier.VerifyAsync(new ArtifactManifestVerificationRequest(null), CancellationToken.None);

        var rejected = result.Should().BeOfType<ArtifactManifestVerificationResult.Rejected>().Subject;
        rejected.Diagnostic.Should().Contain("not found");
    }

    // ---------- T3 malformed manifest ----------

    [Fact]
    public async Task VerifyAsync_MalformedJson_ReturnsRejected()
    {
        var handler = ArmSdkTestFakes.NewHandler(_ =>
            ArmSdkTestFakes.JsonResponse(HttpStatusCode.OK, "{ this is not valid json"));

        var verifier = new ArtifactManifestVerifier(
            ArmSdkTestFakes.NewBlobContainerClient(handler),
            Options.Create(NewOptions()),
            NullLogger<ArtifactManifestVerifier>.Instance);

        var result = await verifier.VerifyAsync(new ArtifactManifestVerificationRequest(null), CancellationToken.None);

        result.Should().BeOfType<ArtifactManifestVerificationResult.Rejected>();
    }

    // ---------- T4 missing gate key ----------

    [Fact]
    public async Task VerifyAsync_MissingGateKey_ReturnsRejected()
    {
        var json = """
            {
              "buildId": "2026.08.19-1",
              "sha": "abc123",
              "sizeBytes": 44500000,
              "artifactBlobName": "bff-api-2026.08.19-1.zip",
              "gates": {
                "r3AnalyzersAsErrors": "Passed",
                "godClassRatchet": "Passed",
                "archTests": "Passed",
                "namingConformance": "Passed"
              }
            }
            """;
        var handler = ArmSdkTestFakes.NewHandler(_ => ArmSdkTestFakes.JsonResponse(HttpStatusCode.OK, json));

        var verifier = new ArtifactManifestVerifier(
            ArmSdkTestFakes.NewBlobContainerClient(handler),
            Options.Create(NewOptions()),
            NullLogger<ArtifactManifestVerifier>.Instance);

        var result = await verifier.VerifyAsync(new ArtifactManifestVerificationRequest(null), CancellationToken.None);

        var rejected = result.Should().BeOfType<ArtifactManifestVerificationResult.Rejected>().Subject;
        rejected.Diagnostic.Should().Contain("graphAppRoleParity");
    }

    // ---------- T5 red gate ----------

    [Fact]
    public async Task VerifyAsync_RedGate_ReturnsRejected_HardBlock()
    {
        var json = """
            {
              "buildId": "2026.08.19-1",
              "sha": "abc123",
              "sizeBytes": 44500000,
              "artifactBlobName": "bff-api-2026.08.19-1.zip",
              "gates": {
                "r3AnalyzersAsErrors": "Passed",
                "godClassRatchet": "Passed",
                "archTests": "Failed",
                "namingConformance": "Passed",
                "graphAppRoleParity": "Skipped"
              }
            }
            """;
        var handler = ArmSdkTestFakes.NewHandler(_ => ArmSdkTestFakes.JsonResponse(HttpStatusCode.OK, json));

        var verifier = new ArtifactManifestVerifier(
            ArmSdkTestFakes.NewBlobContainerClient(handler),
            Options.Create(NewOptions()),
            NullLogger<ArtifactManifestVerifier>.Instance);

        var result = await verifier.VerifyAsync(new ArtifactManifestVerificationRequest(null), CancellationToken.None);

        var rejected = result.Should().BeOfType<ArtifactManifestVerificationResult.Rejected>().Subject;
        rejected.Diagnostic.Should().Contain("archTests");
        rejected.Diagnostic.Should().Contain("RED gate");
    }

    // ---------- T6 requested buildId mismatch ----------

    [Fact]
    public async Task VerifyAsync_RequestedBuildIdMismatch_ReturnsRejected()
    {
        var handler = ArmSdkTestFakes.NewHandler(_ =>
            ArmSdkTestFakes.JsonResponse(HttpStatusCode.OK, AllGreenManifestJson(buildId: "2026.08.19-1")));

        var verifier = new ArtifactManifestVerifier(
            ArmSdkTestFakes.NewBlobContainerClient(handler),
            Options.Create(NewOptions()),
            NullLogger<ArtifactManifestVerifier>.Instance);

        var result = await verifier.VerifyAsync(new ArtifactManifestVerificationRequest("2026.08.18-3"), CancellationToken.None);

        var rejected = result.Should().BeOfType<ArtifactManifestVerificationResult.Rejected>().Subject;
        rejected.Diagnostic.Should().Contain("2026.08.18-3");
        rejected.Diagnostic.Should().Contain("2026.08.19-1");
    }

    // ---------- T7 requested buildId matches ----------

    [Fact]
    public async Task VerifyAsync_RequestedBuildIdMatches_ReturnsVerified()
    {
        var handler = ArmSdkTestFakes.NewHandler(_ =>
            ArmSdkTestFakes.JsonResponse(HttpStatusCode.OK, AllGreenManifestJson(buildId: "2026.08.19-1")));

        var verifier = new ArtifactManifestVerifier(
            ArmSdkTestFakes.NewBlobContainerClient(handler),
            Options.Create(NewOptions()),
            NullLogger<ArtifactManifestVerifier>.Instance);

        var result = await verifier.VerifyAsync(new ArtifactManifestVerificationRequest("2026.08.19-1"), CancellationToken.None);

        result.Should().BeOfType<ArtifactManifestVerificationResult.Verified>();
    }

    // ---------- T8 infra fault propagates (not swallowed as Rejected) ----------

    [Fact]
    public async Task VerifyAsync_ServerError_ThrowsRequestFailedException()
    {
        var handler = ArmSdkTestFakes.NewHandler(_ =>
            ArmSdkTestFakes.JsonResponse(HttpStatusCode.InternalServerError, ArmSdkTestFakes.ArmErrorBody("InternalError", "boom")));

        var verifier = new ArtifactManifestVerifier(
            ArmSdkTestFakes.NewBlobContainerClient(handler),
            Options.Create(NewOptions()),
            NullLogger<ArtifactManifestVerifier>.Instance);

        var act = async () => await verifier.VerifyAsync(new ArtifactManifestVerificationRequest(null), CancellationToken.None);

        await act.Should().ThrowAsync<RequestFailedException>(
            "a 500 is an infrastructure fault, not a domain Rejected — the handler's outer try/catch classifies it Resumable");
    }
}
