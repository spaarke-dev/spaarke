# -----------------------------------------------------------------------------
# Sprk.Onboarding.Job — the data-onboarding pipeline host
# (spaarke-data-onboarding-r1 task 017; FR-29, FR-01; design 9.1 and 9.4).
#
# Runtime model:
#   ONE Container Apps Job per stamp (infrastructure/bicep, task 018). Each execution runs ONE pipeline stage
#   chosen by the container arguments (`--stage <name> --batch <guid>`), then exits: 0 success, 1 stage or start
#   failure, 2 usage error. Stages are separate and re-runnable. The job runs as its OWN user-assigned managed
#   identity (AZURE_CLIENT_ID), app-only: Dataverse, the staging storage account, AcrPull. Never references
#   Sprk.Bff.Api (ADR-052); calls BFF batch routes over HTTP as its own identity (task 018 grants the audience).
#   No secrets, no connection strings, no SAS (ADR-028).
#
# What is in the image:
#   - The .NET 10 ASP.NET Core runtime (framework-dependent publish, linux-x64). The shared ASP.NET framework is
#     here because the Azure Monitor OpenTelemetry distro (the version the control plane pins) needs it; the job
#     itself has no web host and listens on no port.
#   - The published job and its NuGet dependencies, nothing else.
#
# Attack surface = the .NET runtime + those assemblies. The job reads staged customer data, so: non-root user,
# no shell entrypoint, no listening port, and the build context is an allowlist (Dockerfile.dockerignore).
# Deliberately absent: the .NET SDK (build stage only, discarded), tests, any BFF code (ADR-052: never a
# reference to Sprk.Bff.Api), curl/wget, secrets of any kind.
#
# Size: ceiling 300 MB compressed, enforced by the CI size step
# (.github/workflows/build-onboarding-job-image.yml, MAX_COMPRESSED_MB). It is a runaway guard; tighten it from
# the first measured size, which this task could not take (no Docker on the authoring machine).
# Scan posture: Trivy gate on fixable HIGH/CRITICAL in the OS layer AND the NuGet packages, in CI before any push.
#
# Build context: the REPO ROOT (the job references src/server/shared/Spaarke.Dataverse and compiles a file of
# src/server/shared/Contracts):
#   docker build -f src/server/services/Sprk.Onboarding.Job/Dockerfile .
# A file the project needs from outside its folder stands in three places: the .csproj, a COPY here, and
# Dockerfile.dockerignore. Enforced by tests/Spaarke.ArchTests/OnboardingJobImageContextGuardTests.cs.
# -----------------------------------------------------------------------------

# Stage 1: publish. SDK 10.0 (Azure Linux 3.0); multi-arch index digest, verified 2026-12-07. Bump the tag AND the
# digest together, never the tag alone.
FROM mcr.microsoft.com/dotnet/sdk:10.0-azurelinux3.0@sha256:577d01f70234ffe041751559dde3fdaffb5b8859d70d97a3d7863f77875f4c13 AS build

WORKDIR /src

# Restore first (cache layer): only the project files and the repo-wide build props.
COPY global.json Directory.Build.props .editorconfig ./
COPY src/server/shared/Spaarke.Dataverse/Spaarke.Dataverse.csproj src/server/shared/Spaarke.Dataverse/
COPY src/server/services/Sprk.Onboarding.Job/Sprk.Onboarding.Job.csproj src/server/services/Sprk.Onboarding.Job/
RUN dotnet restore src/server/services/Sprk.Onboarding.Job/Sprk.Onboarding.Job.csproj -r linux-x64

COPY src/server/shared/Contracts/ImportBatchSignalContract.cs src/server/shared/Contracts/
COPY src/server/shared/Spaarke.Dataverse/ src/server/shared/Spaarke.Dataverse/
COPY src/server/services/Sprk.Onboarding.Job/ src/server/services/Sprk.Onboarding.Job/
RUN dotnet publish src/server/services/Sprk.Onboarding.Job/Sprk.Onboarding.Job.csproj \
        -c Release -r linux-x64 --self-contained false --no-restore -p:UseAppHost=false -o /out

# Stage 2: runtime. ASP.NET 10.0 (Azure Linux 3.0); multi-arch index digest, verified 2026-12-07. Same bump rule.
FROM mcr.microsoft.com/dotnet/aspnet:10.0-azurelinux3.0@sha256:299040d3d7dca44ba533c2942f3e2352d20f131483bccab3c74eab77c5c59730

# HOME=/tmp: the non-root user needs no home directory. Telemetry opt-out and invariant globalization keep the
# runtime from probing the network or ICU at start.
ENV HOME=/tmp \
    DOTNET_CLI_TELEMETRY_OPTOUT=1 \
    DOTNET_NOLOGO=1 \
    DOTNET_SYSTEM_GLOBALIZATION_INVARIANT=1

WORKDIR /app
COPY --from=build /out/ /app/

# Non-root (numeric: no passwd entry needed).
USER 10001:10001

# Arguments are appended by the job definition: `--stage <name> [--batch <guid>] [--correlation-id <id>]`.
ENTRYPOINT ["dotnet", "/app/Sprk.Onboarding.Job.dll"]
