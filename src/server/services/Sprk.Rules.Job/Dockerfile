# Sprk.Rules.Job: the rules engine's own Container Apps Job (spaarke-rules-engine-r1 piece 414b, ADR-052).
# Build context is the REPO ROOT:  docker build -f src/server/services/Sprk.Rules.Job/Dockerfile .
# The runtime image has no shell, no package manager and a non-root user. Change a tag and its digest together.

FROM mcr.microsoft.com/dotnet/sdk:10.0.405-noble@sha256:75e4e163eab3277548a21815b44d3ac4aef3ecfd86150ab7543ba9074555dc2e AS build
WORKDIR /repo
COPY global.json Directory.Build.props ./
COPY src/server/shared/Spaarke.Rules/ src/server/shared/Spaarke.Rules/
COPY src/server/services/Sprk.Rules.Job/ src/server/services/Sprk.Rules.Job/
RUN dotnet publish src/server/services/Sprk.Rules.Job/Sprk.Rules.Job.csproj -c Release -o /app --nologo

FROM mcr.microsoft.com/dotnet/runtime:10.0.16-noble-chiseled@sha256:4b36d20ce5c8478d4510d9c122decdbc449b9265784cf0c5d2f7955aefead3d0
WORKDIR /app
COPY --from=build /app ./
USER $APP_UID
ENTRYPOINT ["dotnet", "Sprk.Rules.Job.dll"]
