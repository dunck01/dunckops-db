FROM mcr.microsoft.com/dotnet/sdk:10.0 AS build
WORKDIR /src
COPY ["DunckOps.DockerAgent.csproj", "./"]
RUN dotnet restore "DunckOps.DockerAgent.csproj"
COPY . .
RUN dotnet publish "DunckOps.DockerAgent.csproj" -c Release -o /app/publish

FROM docker.io/library/docker:27.5.1-cli AS docker-cli
FROM mcr.microsoft.com/dotnet/aspnet:10.0 AS final
ARG APP_VERSION=unknown
ARG REGISTRY_OWNER=dunck01
ENV DUNCKOPS_REGISTRY_OWNER=${REGISTRY_OWNER}
WORKDIR /app
RUN apt-get update \
    && apt-get install -y --no-install-recommends wget curl bash ca-certificates \
    && rm -rf /var/lib/apt/lists/*
COPY --from=build /app/publish .
COPY --from=docker-cli /usr/local/bin/docker /usr/local/bin/docker
COPY --from=docker-cli /usr/local/libexec/docker/cli-plugins/docker-compose /usr/local/libexec/docker/cli-plugins/docker-compose
COPY update-runner.sh /app/update-runner.sh
LABEL org.opencontainers.image.version=${APP_VERSION}
LABEL io.dunckops.agent-maintenance-protocol="1"
EXPOSE 8080
ENTRYPOINT ["dotnet", "DunckOps.DockerAgent.dll"]
