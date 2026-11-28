# ═══════════════════════════════════════════════════════════════
# GnOuGo.Flow.Server — Multi-stage Dockerfile
#
#   Stage 1 (node)   : Build ClientApp (React + Vite → wwwroot)
#   Stage 2 (sdk)    : Restore + publish .NET app
#   Stage 3 (runtime): Final GnOuGo image
#
# Build (from repo root):
#   docker build -t gnougo-flow -f src/GnOuGo.Flow.Server/Dockerfile .
#
# Run:
#   docker run -p 5300:5300 gnougo-flow
# ═══════════════════════════════════════════════════════════════

# ──────────────────────────────────────────────
# Stage 1: Build the React ClientApp
# ──────────────────────────────────────────────
FROM --platform=$BUILDPLATFORM node:24-alpine AS clientapp

ENV PNPM_HOME="/pnpm"
ENV PATH="$PNPM_HOME:$PATH"
RUN corepack enable

WORKDIR /workspace
COPY package.json pnpm-lock.yaml pnpm-workspace.yaml ./
COPY src/GnOuGo.Flow.Server/ClientApp/package.json src/GnOuGo.Flow.Server/ClientApp/
RUN pnpm --dir src/GnOuGo.Flow.Server/ClientApp install --frozen-lockfile

COPY src/GnOuGo.Flow.Server/ClientApp/ src/GnOuGo.Flow.Server/ClientApp/
RUN pnpm --dir src/GnOuGo.Flow.Server/ClientApp build
# vite outDir: '../wwwroot' → output lands in /workspace/src/GnOuGo.Flow.Server/wwwroot

# ──────────────────────────────────────────────
# Stage 2: Build & publish the .NET application
# ──────────────────────────────────────────────
# Use --platform=$BUILDPLATFORM to run the SDK natively on the build host.
# The publish output is framework-dependent (pure IL) — no RID needed.
# This avoids QEMU emulation which can crash during dotnet build.
FROM --platform=$BUILDPLATFORM mcr.microsoft.com/dotnet/sdk:11.0.100 AS build

WORKDIR /src

# Copy global.json for SDK version pinning
COPY global.json ./
COPY build/ build/

# Copy scripts used by local metadata generation; Docker publish skips this target.
COPY scripts/ scripts/

# Copy csproj files for layer caching (server and all transitive dependencies)
COPY src/GnOuGo.Flow.Server/GnOuGo.Flow.Server.csproj src/GnOuGo.Flow.Server/
COPY src/GnOuGo.Flow.Core/GnOuGo.Flow.Core.csproj     src/GnOuGo.Flow.Core/
COPY src/GnOuGo.Flow.Integrations/GnOuGo.Flow.Integrations.csproj src/GnOuGo.Flow.Integrations/
COPY src/GnOuGo.Files.Core/GnOuGo.Files.Core.csproj src/GnOuGo.Files.Core/
COPY src/GnOuGo.Flow.Persistence/GnOuGo.Flow.Persistence.csproj src/GnOuGo.Flow.Persistence/
COPY src/GnOuGo.GithubCopilot.Core/GnOuGo.GithubCopilot.Core.csproj src/GnOuGo.GithubCopilot.Core/
COPY src/GnOuGo.Flow.Copilot/GnOuGo.Flow.Copilot.csproj src/GnOuGo.Flow.Copilot/
COPY src/GnOuGo.Flow.Planning/GnOuGo.Flow.Planning.csproj src/GnOuGo.Flow.Planning/
COPY src/GnOuGo.KeyVault.Core/GnOuGo.KeyVault.Core.csproj src/GnOuGo.KeyVault.Core/
COPY src/GnOuGo.Workspace/GnOuGo.Workspace.csproj src/GnOuGo.Workspace/
COPY src/GnOuGo.AI.Core/GnOuGo.AI.Core.csproj         src/GnOuGo.AI.Core/
COPY src/GnOuGo.Auth.Core/GnOuGo.Auth.Core.csproj     src/GnOuGo.Auth.Core/
COPY src/GnOuGo.Mcp.Core/GnOuGo.Mcp.Core.csproj       src/GnOuGo.Mcp.Core/

RUN dotnet restore src/GnOuGo.Flow.Server/GnOuGo.Flow.Server.csproj

# Copy full source
COPY src/GnOuGo.Flow.Server/ src/GnOuGo.Flow.Server/
COPY src/GnOuGo.Flow.Core/   src/GnOuGo.Flow.Core/
COPY src/GnOuGo.Flow.Integrations/ src/GnOuGo.Flow.Integrations/
COPY src/GnOuGo.Files.Core/ src/GnOuGo.Files.Core/
COPY src/GnOuGo.Flow.Persistence/ src/GnOuGo.Flow.Persistence/
COPY src/GnOuGo.GithubCopilot.Core/ src/GnOuGo.GithubCopilot.Core/
COPY src/GnOuGo.Flow.Copilot/ src/GnOuGo.Flow.Copilot/
COPY src/GnOuGo.Flow.Planning/ src/GnOuGo.Flow.Planning/
COPY src/GnOuGo.KeyVault.Core/ src/GnOuGo.KeyVault.Core/
COPY src/GnOuGo.Workspace/ src/GnOuGo.Workspace/
COPY src/GnOuGo.AI.Core/     src/GnOuGo.AI.Core/
COPY src/GnOuGo.Auth.Core/   src/GnOuGo.Auth.Core/
COPY src/GnOuGo.Mcp.Core/     src/GnOuGo.Mcp.Core/

# Copy pre-built wwwroot from the Node stage
COPY --from=clientapp /workspace/src/GnOuGo.Flow.Server/wwwroot src/GnOuGo.Flow.Server/wwwroot/

# Publish (skip ClientApp build — already done in stage 1)
RUN dotnet publish src/GnOuGo.Flow.Server/GnOuGo.Flow.Server.csproj \
    -c Release \
    -o /app/publish \
    -p:SkipClientBuild=true \
    -p:SkipModelMetadataGeneration=true \
    --no-restore

# ──────────────────────────────────────────────
# Stage 3: Final runtime image
# ──────────────────────────────────────────────
FROM mcr.microsoft.com/dotnet/aspnet:11.0.0 AS runtime

WORKDIR /app

# Copy published output
COPY --from=build /app/publish ./

EXPOSE 5300

HEALTHCHECK --interval=30s --timeout=5s --start-period=10s --retries=3 \
    CMD ["dotnet", "--list-runtimes", "||", "exit", "1"]

ENV ASPNETCORE_ENVIRONMENT=Production \
    URLS=http://+:5300 \
    ASPNETCORE_HTTP_PORTS=""

ENTRYPOINT ["dotnet", "GnOuGo.Flow.Server.dll"]
