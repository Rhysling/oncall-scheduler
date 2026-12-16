# One image: the SvelteKit static build served by the ASP.NET API, with Litestream backing up SQLite.
# Build on Fly's remote builder with `fly deploy` (no local Docker needed).

# --- 1. Web UI (static SPA) ---
FROM node:24-slim AS web
WORKDIR /web
COPY web/package.json web/package-lock.json ./
RUN npm ci
COPY web/ ./
# The footer's version (see deploy.ps1). Declared after npm ci so a new version doesn't redo the install.
ARG APP_VERSION=""
ARG APP_COMMIT=""
RUN npm run build

# --- 2. API ---
FROM mcr.microsoft.com/dotnet/sdk:11.0 AS api
WORKDIR /src
COPY OnCallScheduler.slnx ./
COPY src/ src/
RUN dotnet publish src/OnCall.Api -c Release -r linux-x64 --no-self-contained -o /app

# --- 3. Litestream ---
FROM debian:bookworm-slim AS litestream
ARG LITESTREAM_VERSION=0.5.19
ADD https://github.com/benbjohnson/litestream/releases/download/v${LITESTREAM_VERSION}/litestream-${LITESTREAM_VERSION}-linux-x86_64.tar.gz /tmp/litestream.tar.gz
RUN tar -xzf /tmp/litestream.tar.gz -C /usr/local/bin litestream

# --- Runtime ---
FROM mcr.microsoft.com/dotnet/aspnet:11.0
WORKDIR /app
COPY --from=api /app ./
COPY --from=web /web/build ./wwwroot
COPY --from=litestream /usr/local/bin/litestream /usr/local/bin/litestream
COPY deploy/litestream.yml /etc/litestream.yml
COPY deploy/start.sh /start.sh
RUN chmod +x /start.sh

# The Fly volume at /data is owned by root, so the app runs as root inside its own VM.
USER root
ENV ASPNETCORE_HTTP_PORTS=8080
EXPOSE 8080
CMD ["/start.sh"]
