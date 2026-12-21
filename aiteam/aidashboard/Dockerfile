FROM node:22-alpine AS client
WORKDIR /client
COPY aiteam/aidashboard/package.json aiteam/aidashboard/package-lock.json aiteam/aidashboard/vite.config.js aiteam/aidashboard/index.html ./
COPY aiteam/aidashboard/js/ ./js/
COPY aiteam/aidashboard/css/ ./css/
RUN npm ci
RUN npm run build

FROM mcr.microsoft.com/dotnet/sdk:11.0 AS build
WORKDIR /src/aidashboard
COPY aiteam/aidashboard/NuGet.config ./
COPY aiteam/aidashboard/aidashboard.csproj ./
RUN --mount=type=secret,id=nuget_username,env=NUGET_USERNAME \
    --mount=type=secret,id=nuget_token,env=NUGET_TOKEN \
    dotnet restore aidashboard.csproj

COPY aiteam/aidashboard/ ./
COPY aiteam/shared/ /src/shared/
ARG APP_VERSION=dev
RUN dotnet publish aidashboard.csproj --configuration Release --no-restore --output /app/publish -p:InformationalVersion=$APP_VERSION -p:IncludeSourceRevisionInInformationalVersion=false

FROM mcr.microsoft.com/dotnet/aspnet:11.0
ARG APP_VERSION=dev
ENV APP_VERSION=$APP_VERSION
WORKDIR /app
COPY --from=build /app/publish/ .
COPY --from=client /client/dist/ ./wwwroot/
EXPOSE 8080
# Data Protection key ring for the auth cookie; mounted as a volume so logins survive restarts.
ENV DataProtection__KeysPath=/app/keys
RUN mkdir -p /app/keys && chown app:app /app/keys
USER app
ENTRYPOINT ["dotnet", "/app/aidashboard.dll"]
