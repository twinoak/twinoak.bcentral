# The hub image (P4-03): one multi-arch image for the box (linux/arm64) and the internet hub
# (linux/amd64). Three stages: node builds the app, the .NET SDK builds the hub, the ASP.NET
# runtime serves both. Build from the repository root:
#
#   docker build -t bcentral-hub:dev -f hub/Dockerfile .
#   docker buildx build --platform linux/amd64,linux/arm64 -f hub/Dockerfile .
#
# Base images are pinned by digest (docs/security.md); the tag each digest was taken from is
# in the comment next to it, and Dependabot proposes the moves (.github/dependabot.yml).

# ---- the app: Vite build at base "/", where the hub serves it ----
# The major is the one in .node-version, which CI's setup-node reads too (P5-22; box/check.sh
# compares them).
# node:26-bookworm-slim
FROM --platform=$BUILDPLATFORM node:26-bookworm-slim@sha256:c54438ba7af5c051f986abcbd084d07111a0c442343f3c27941806a4dddcb57c AS app
WORKDIR /src/app
COPY app/package.json app/package-lock.json ./
RUN npm ci --no-audit --no-fund
COPY contract/ /src/contract/
COPY app/ ./
ARG VERSION=0.0.0-dev
ARG GIT_SHA=unknown
ENV GITHUB_SHA=$GIT_SHA
RUN npm run build \
 && printf '%s' "$VERSION" > dist/version.txt

# ---- the hub: the SDK restores and publishes for the target architecture ----------------------
# mcr.microsoft.com/dotnet/sdk:10.0
FROM --platform=$BUILDPLATFORM mcr.microsoft.com/dotnet/sdk:10.0@sha256:aff8e56307cc2389d1b07d60a2d9512402361d445be6e24630e1edf89ae50bcd AS hub
ARG TARGETARCH
ARG VERSION=0.0.0-dev
WORKDIR /src/hub
COPY hub/global.json hub/Directory.Build.props hub/.editorconfig hub/BCentral.Hub.sln ./
COPY hub/BCentral.Hub.Core/BCentral.Hub.Core.csproj BCentral.Hub.Core/
COPY hub/BCentral.Hub/BCentral.Hub.csproj BCentral.Hub/
RUN dotnet restore BCentral.Hub/BCentral.Hub.csproj -a $TARGETARCH
COPY hub/BCentral.Hub.Core/ BCentral.Hub.Core/
COPY hub/BCentral.Hub/ BCentral.Hub/
RUN dotnet publish BCentral.Hub/BCentral.Hub.csproj -a $TARGETARCH -c Release --no-restore \
      -p:Version=$VERSION -p:UseAppHost=false -o /out

# ---- the runtime: non-root, /data for the store, /contract and /app read-only -----------------
# mcr.microsoft.com/dotnet/aspnet:10.0
FROM mcr.microsoft.com/dotnet/aspnet:10.0@sha256:446dbac5f41166b69462c29c109999b5bfc893993c4fe112cfe4a25e953272c5 AS runtime
ARG VERSION=0.0.0-dev
LABEL org.opencontainers.image.title="BCentral hub" \
      org.opencontainers.image.source="https://github.com/twinoak/twinoak.bcentral" \
      org.opencontainers.image.licenses="MIT" \
      org.opencontainers.image.version="$VERSION"
RUN groupadd --system --gid 10001 bcentral \
 && useradd --system --uid 10001 --gid bcentral --home /data --shell /usr/sbin/nologin bcentral \
 && mkdir -p /data && chown bcentral:bcentral /data
COPY --from=hub /out /hub
COPY --from=app /src/app/dist /app
COPY contract/journal.schema.json contract/sync-api.openapi.yaml contract/sync-protocol.md contract/text-protocol.md /contract/
COPY contract/examples/ /contract/examples/
WORKDIR /hub
USER bcentral
VOLUME ["/data"]
EXPOSE 8080
# The aspnet image already listens on 8080 (ASPNETCORE_HTTP_PORTS); Caddy or the box's proxy
# terminates TLS in front.
ENV BCENTRAL_DATA=/data \
    BCENTRAL_CONTRACT=/contract \
    BCENTRAL_APP=/app \
    DOTNET_EnableDiagnostics=0
HEALTHCHECK --interval=30s --timeout=5s --start-period=10s --retries=3 \
  CMD ["dotnet", "bcentral.dll", "identity"]
ENTRYPOINT ["dotnet", "bcentral.dll"]
CMD ["serve"]
