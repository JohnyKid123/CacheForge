FROM mcr.microsoft.com/dotnet/sdk:10.0 AS build
WORKDIR /src

COPY CacheForge.sln Directory.Build.props global.json ./
COPY src/CacheForge.Domain/CacheForge.Domain.csproj src/CacheForge.Domain/
COPY src/CacheForge.Application/CacheForge.Application.csproj src/CacheForge.Application/
COPY src/CacheForge.Infrastructure/CacheForge.Infrastructure.csproj src/CacheForge.Infrastructure/
COPY src/CacheForge.Api/CacheForge.Api.csproj src/CacheForge.Api/
COPY tests/CacheForge.UnitTests/CacheForge.UnitTests.csproj tests/CacheForge.UnitTests/
COPY tests/CacheForge.IntegrationTests/CacheForge.IntegrationTests.csproj tests/CacheForge.IntegrationTests/

RUN dotnet restore CacheForge.sln

COPY . .
RUN dotnet publish src/CacheForge.Api/CacheForge.Api.csproj -c Release -o /app/publish --no-restore

FROM mcr.microsoft.com/dotnet/aspnet:10.0 AS runtime
WORKDIR /app
USER root
RUN mkdir -p /data && chown -R app:app /data
COPY --from=build /app/publish .
ENV ASPNETCORE_URLS=http://+:8080
ENV CacheForge__L2__Provider=Sqlite
ENV CacheForge__L2__SqlitePath=/data/cacheforge.db
EXPOSE 8080
VOLUME ["/data"]
USER app
ENTRYPOINT ["dotnet", "CacheForge.Api.dll"]
