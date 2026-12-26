FROM mcr.microsoft.com/dotnet/sdk:11.0 AS build
WORKDIR /src
COPY aiteam/aiteam-dbmigration/NuGet.config ./
COPY aiteam/aiteam-dbmigration/src/aiteam-dbmigration/aiteam-dbmigration.csproj src/aiteam-dbmigration/
RUN --mount=type=secret,id=nuget_username,env=NUGET_USERNAME \
    --mount=type=secret,id=nuget_token,env=NUGET_TOKEN \
    dotnet restore src/aiteam-dbmigration/aiteam-dbmigration.csproj
COPY aiteam/aiteam-dbmigration/src/aiteam-dbmigration/ src/aiteam-dbmigration/
# The csproj includes ../../../config/appsettings.*.json (resolves to /config here)
COPY aiteam/config/ /config/
COPY aiteam/shared/AppVersion.cs /shared/AppVersion.cs
ARG APP_VERSION=dev
RUN dotnet publish src/aiteam-dbmigration/aiteam-dbmigration.csproj --configuration Release --no-restore --output /app/publish \
    -p:InformationalVersion=$APP_VERSION -p:IncludeSourceRevisionInInformationalVersion=false

FROM mcr.microsoft.com/dotnet/aspnet:11.0
ARG APP_VERSION=dev
ENV APP_VERSION=$APP_VERSION
WORKDIR /app
COPY --from=build /app/publish/ .
USER app
ENTRYPOINT ["dotnet", "/app/aiteam-dbmigration.dll"]
