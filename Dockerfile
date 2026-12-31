# syntax=docker/dockerfile:1
# Multi-stage build: the SDK never reaches the runtime image.

# ---------- build ----------
FROM mcr.microsoft.com/dotnet/sdk:11.0 AS build
WORKDIR /src

# Restore first, on its own layer: package restore is cached until a csproj changes.
COPY FinCore.sln Directory.Build.props ./
COPY src/FinCore.Domain/FinCore.Domain.csproj src/FinCore.Domain/
COPY src/FinCore.Infrastructure/FinCore.Infrastructure.csproj src/FinCore.Infrastructure/
COPY src/FinCore.Migrations.PostgreSql/FinCore.Migrations.PostgreSql.csproj src/FinCore.Migrations.PostgreSql/
COPY src/FinCore.Api/FinCore.Api.csproj src/FinCore.Api/
COPY tests/FinCore.Tests/FinCore.Tests.csproj tests/FinCore.Tests/
RUN dotnet restore src/FinCore.Api/FinCore.Api.csproj

# Then the code.
COPY . .
RUN dotnet publish src/FinCore.Api/FinCore.Api.csproj -c Release --no-restore -o /app/publish /p:UseAppHost=false

# ---------- runtime ----------
FROM mcr.microsoft.com/dotnet/aspnet:11.0 AS runtime
WORKDIR /app

# Run as a non-root user: a container escape should not land as root.
# The .NET 11 runtime image already ships an `app` user and group, so creating them again
# aborts the build with "name already in use"; create them only where they are missing.
RUN if ! id -g app >/dev/null 2>&1; then groupadd --gid 64198 app; fi \
 && if ! id -u app >/dev/null 2>&1; then useradd --uid 64198 --gid app --create-home app; fi

ENV ASPNETCORE_URLS=http://+:8080 \
    ASPNETCORE_ENVIRONMENT=Production \
    DOTNET_RUNNING_IN_CONTAINER=true \
    DOTNET_NOLOGO=true

COPY --from=build --chown=app:app /app/publish .

USER app
EXPOSE 8080

HEALTHCHECK --interval=30s --timeout=3s --start-period=20s --retries=3 \
  CMD ["dotnet", "--info"]

ENTRYPOINT ["dotnet", "FinCore.Api.dll"]
