# Stage 1: Restore & publish .NET 11 API
FROM mcr.microsoft.com/dotnet/sdk:11.0 AS build
WORKDIR /src

COPY global.json DsRail.slnx ./
COPY src/DsRail.Domain/DsRail.Domain.csproj src/DsRail.Domain/
COPY src/DsRail.Application/DsRail.Application.csproj src/DsRail.Application/
COPY src/DsRail.Infrastructure/DsRail.Infrastructure.csproj src/DsRail.Infrastructure/
COPY src/DsRail.Api/DsRail.Api.csproj src/DsRail.Api/

RUN dotnet restore src/DsRail.Api/DsRail.Api.csproj

COPY src/ src/
COPY data/marmaray.json data/marmaray.json

RUN dotnet publish src/DsRail.Api/DsRail.Api.csproj \
    -c Release \
    -o /app/publish \
    --no-restore

# Stage 2: Minimal ASP.NET Core 11 runtime image
FROM mcr.microsoft.com/dotnet/aspnet:11.0 AS runtime

RUN apt-get update \
    && apt-get install -y --no-install-recommends curl \
    && rm -rf /var/lib/apt/lists/*

WORKDIR /app
COPY --from=build /app/publish ./

ENV DOTNET_EnableDiagnostics=0

EXPOSE 8080

HEALTHCHECK --interval=10s --timeout=3s --start-period=15s --retries=6 \
    CMD curl -fsS http://127.0.0.1:8080/health/ready || exit 1

USER $APP_UID
ENTRYPOINT ["dotnet", "DsRail.Api.dll"]
