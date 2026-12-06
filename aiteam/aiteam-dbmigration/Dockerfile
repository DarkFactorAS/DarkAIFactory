FROM mcr.microsoft.com/dotnet/sdk:10.0 AS build
WORKDIR /src
COPY aiteam/aiteam-dbmigration/NuGet.config ./
COPY aiteam/aiteam-dbmigration/src/aiteam-dbmigration/aiteam-dbmigration.csproj src/aiteam-dbmigration/
RUN --mount=type=secret,id=nuget_username,env=NUGET_USERNAME \
    --mount=type=secret,id=nuget_token,env=NUGET_TOKEN \
    dotnet restore src/aiteam-dbmigration/aiteam-dbmigration.csproj
COPY aiteam/aiteam-dbmigration/src/aiteam-dbmigration/ src/aiteam-dbmigration/
# The csproj includes ../../../config/appsettings.*.json (resolves to /config here)
COPY aiteam/config/ /config/
RUN dotnet publish src/aiteam-dbmigration/aiteam-dbmigration.csproj --configuration Release --no-restore --output /app/publish

FROM mcr.microsoft.com/dotnet/aspnet:10.0
WORKDIR /app
COPY --from=build /app/publish/ .
USER app
ENTRYPOINT ["dotnet", "/app/aiteam-dbmigration.dll"]
