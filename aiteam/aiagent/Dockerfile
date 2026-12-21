# Shared base: .NET SDK 11 (default) and the latest .NET 10.0 SDK, Node, Python, Claude Code CLI and Copilot CLI.
FROM mcr.microsoft.com/dotnet/sdk:11.0 AS base
RUN apt-get update \
    && apt-get install --yes --no-install-recommends bash ca-certificates curl git nodejs npm python3 python3-pip \
    && npm install --global --no-fund --no-audit @anthropic-ai/claude-code \
    && npm cache clean --force \
    && curl --fail --silent --show-error --location https://gh.io/copilot-install --output /tmp/copilot-install \
    && bash /tmp/copilot-install \
    && rm /tmp/copilot-install \
    && rm -rf /var/lib/apt/lists/*
RUN curl --fail -sSL https://dot.net/v1/dotnet-install.sh --output /tmp/dotnet-install.sh \
    && bash /tmp/dotnet-install.sh --channel 10.0 --install-dir /usr/share/dotnet --skip-non-versioned-files \
    && rm /tmp/dotnet-install.sh
ENV DISABLE_AUTOUPDATER=1 \
    CLAUDE_CODE_DISABLE_NONESSENTIAL_TRAFFIC=1 \
    CLAUDE_CONFIG_DIR=/claude-config \
    DOTNET_ROLL_FORWARD=Major

FROM mcr.microsoft.com/dotnet/sdk:11.0 AS build
WORKDIR /src
COPY aiteam/aiagent/NuGet.config ./
COPY aiteam/aiagent/src/AiAgent/AiAgent.csproj src/AiAgent/
RUN --mount=type=secret,id=nuget_username,env=NUGET_USERNAME \
    --mount=type=secret,id=nuget_token,env=NUGET_TOKEN \
    dotnet restore src/AiAgent/AiAgent.csproj
COPY aiteam/aiagent/src/AiAgent/ src/AiAgent/
COPY aiteam/config/ /config/
COPY aiteam/shared/CapabilityBuiltInRules.cs aiteam/shared/TaskStore.cs aiteam/shared/AppVersion.cs /shared/
ARG APP_VERSION=dev
RUN dotnet publish src/AiAgent/AiAgent.csproj --configuration Release --no-restore --output /app/publish \
    -p:InformationalVersion=$APP_VERSION -p:IncludeSourceRevisionInInformationalVersion=false

FROM base AS agent-runtime
ARG APP_VERSION=dev
ENV APP_VERSION=$APP_VERSION
WORKDIR /app
COPY --from=build /app/publish/ .
RUN mkdir -p /workspaces /claude-config && chown app:app /workspaces /claude-config
USER app
ENTRYPOINT ["dotnet", "/app/AiAgent.dll"]

# Runner: executes CLIs in the shared workspace; never receives the database configuration.
FROM agent-runtime AS runner
USER root
RUN rm -rf /app/Config
USER app

# Orchestrator (default last target).
FROM agent-runtime AS orchestrator
