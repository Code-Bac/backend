# ── Build stage ────────────────────────────────────────────────────
FROM mcr.microsoft.com/dotnet/sdk:10.0-alpine AS build
WORKDIR /src

# Restore first (layer-cached while .cs files change).
COPY CodeBac.slnx ./
COPY src/CodeBac.Domain/CodeBac.Domain.csproj src/CodeBac.Domain/
COPY src/CodeBac.Application/CodeBac.Application.csproj src/CodeBac.Application/
COPY src/CodeBac.Infrastructure/CodeBac.Infrastructure.csproj src/CodeBac.Infrastructure/
COPY src/CodeBac.WebApi/CodeBac.WebApi.csproj src/CodeBac.WebApi/
RUN dotnet restore src/CodeBac.WebApi/CodeBac.WebApi.csproj

COPY src/ src/
RUN dotnet publish src/CodeBac.WebApi/CodeBac.WebApi.csproj \
    -c Release \
    -o /app/publish \
    /p:UseAppHost=false

# ── Runtime stage ──────────────────────────────────────────────────
FROM mcr.microsoft.com/dotnet/aspnet:10.0-alpine AS runtime

# Arabic content needs globalization/ICU (and correct timezone data).
RUN apk add --no-cache icu-libs tzdata

WORKDIR /app

ENV ASPNETCORE_URLS=http://+:8080 \
    ASPNETCORE_ENVIRONMENT=Production \
    DOTNET_SYSTEM_GLOBALIZATION_INVARIANT=false

EXPOSE 8080

COPY --from=build /app/publish .

# Run as the built-in unprivileged runtime user (UID 1654 in aspnet:10.0-alpine).
USER app

HEALTHCHECK --interval=30s --timeout=5s --start-period=15s --retries=3 \
    CMD wget -q -O /dev/null http://127.0.0.1:8080/health || exit 1

ENTRYPOINT ["dotnet", "CodeBac.WebApi.dll"]
