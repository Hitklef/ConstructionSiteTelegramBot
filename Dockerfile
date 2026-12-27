# syntax=docker/dockerfile:1
# IBK.Bots.Host production image (ARCHITECTURE §6): multi-stage, Debian-based ASP.NET runtime,
# non-root (uid 10001), data on the /data volume, Claude Code login on the /claude volume.
# Runtime tools of the Expenses module (part 02): Tesseract (ukr/rus/eng/osd),
# ImageMagick, Node.js + the Claude Code CLI.
# Build:  docker build -t ibk-bots:local .
# On the server it is built from a checkout (deploy/runbook.md §3.1). Size target ≤ 500 MB.

ARG DOTNET_VERSION=10.0

# ---------- build ----------
FROM mcr.microsoft.com/dotnet/sdk:${DOTNET_VERSION} AS build
WORKDIR /source

# Restore first with only the files restore needs, so the package layer is cached between builds. Every project
# of src/ is listed: NuGet *skips* a referenced project whose file is missing without failing, and the publish
# below then stops on NETSDK1004 for each one — DockerfileTests keeps this list equal to the projects on disk.
# .editorconfig, Directory.Build.targets and build/ are part of the build too: the analyzers read the first
# (the migrations are generated code there, and without it the publish fails on them), the raw-SQL check is the
# second and reads the third. global.json is deliberately not copied — it pins the owner's feature band, and the
# image builds with whatever 10.0 SDK the base image carries.
COPY .editorconfig Directory.Build.props Directory.Build.targets Directory.Packages.props construction-site-bot.slnx ./
COPY build/ build/
COPY src/Modules/IBK.Bots.Admin.Infrastructure/IBK.Bots.Admin.Infrastructure.csproj src/Modules/IBK.Bots.Admin.Infrastructure/
COPY src/Modules/IBK.Bots.Expenses.Application/IBK.Bots.Expenses.Application.csproj src/Modules/IBK.Bots.Expenses.Application/
COPY src/Modules/IBK.Bots.Expenses.Infrastructure/IBK.Bots.Expenses.Infrastructure.csproj src/Modules/IBK.Bots.Expenses.Infrastructure/
COPY src/Modules/IBK.Bots.Materials.Application/IBK.Bots.Materials.Application.csproj src/Modules/IBK.Bots.Materials.Application/
COPY src/Modules/IBK.Bots.Materials.Domain/IBK.Bots.Materials.Domain.csproj src/Modules/IBK.Bots.Materials.Domain/
COPY src/Modules/IBK.Bots.Materials.Infrastructure/IBK.Bots.Materials.Infrastructure.csproj src/Modules/IBK.Bots.Materials.Infrastructure/
COPY src/Modules/IBK.Bots.Office.Application/IBK.Bots.Office.Application.csproj src/Modules/IBK.Bots.Office.Application/
COPY src/Modules/IBK.Bots.Office.Infrastructure/IBK.Bots.Office.Infrastructure.csproj src/Modules/IBK.Bots.Office.Infrastructure/
COPY src/Modules/IBK.Bots.Staffing.Application/IBK.Bots.Staffing.Application.csproj src/Modules/IBK.Bots.Staffing.Application/
COPY src/Modules/IBK.Bots.Staffing.Domain/IBK.Bots.Staffing.Domain.csproj src/Modules/IBK.Bots.Staffing.Domain/
COPY src/Modules/IBK.Bots.Staffing.Infrastructure/IBK.Bots.Staffing.Infrastructure.csproj src/Modules/IBK.Bots.Staffing.Infrastructure/
COPY src/Platform/IBK.Bots.Ai/IBK.Bots.Ai.csproj src/Platform/IBK.Bots.Ai/
COPY src/Platform/IBK.Bots.Core.Abstractions/IBK.Bots.Core.Abstractions.csproj src/Platform/IBK.Bots.Core.Abstractions/
COPY src/Platform/IBK.Bots.Core.Data/IBK.Bots.Core.Data.csproj src/Platform/IBK.Bots.Core.Data/
COPY src/Platform/IBK.Bots.Core/IBK.Bots.Core.csproj src/Platform/IBK.Bots.Core/
COPY src/Platform/IBK.Bots.Host/IBK.Bots.Host.csproj src/Platform/IBK.Bots.Host/
COPY src/Platform/IBK.Bots.MiniApp/IBK.Bots.MiniApp.csproj src/Platform/IBK.Bots.MiniApp/
COPY src/Platform/IBK.Bots.Reporting/IBK.Bots.Reporting.csproj src/Platform/IBK.Bots.Reporting/
COPY src/Platform/IBK.Bots.Telegram/IBK.Bots.Telegram.csproj src/Platform/IBK.Bots.Telegram/
RUN dotnet restore src/Platform/IBK.Bots.Host/IBK.Bots.Host.csproj \
    --runtime linux-x64 \
    -p:PublishReadyToRun=true

# Then the sources; framework-dependent publish with ReadyToRun (startup speed, R10) and no native apphost.
COPY src/ src/
RUN dotnet publish src/Platform/IBK.Bots.Host/IBK.Bots.Host.csproj \
    --configuration Release \
    --runtime linux-x64 \
    --self-contained false \
    --no-restore \
    --output /app \
    -p:PublishReadyToRun=true \
    -p:UseAppHost=false

# ---------- runtime ----------
FROM mcr.microsoft.com/dotnet/aspnet:${DOTNET_VERSION} AS runtime

# ca-certificates: Telegram/Google TLS; curl: compose healthcheck probe; tzdata: Europe/Kyiv display time;
# git, nodejs, npm: the Claude Code CLI (AI extraction); tesseract-ocr + ukr/rus/eng/osd, imagemagick: receipt OCR
# postgresql-client-17 from the PGDG repository: pg_dump for the nightly
# backup job (part 21) and psql for the runbook — the server version must match the db container (part 04).
RUN apt-get update \
    && apt-get install -y --no-install-recommends ca-certificates curl gnupg tzdata git nodejs npm \
        tesseract-ocr tesseract-ocr-eng tesseract-ocr-rus tesseract-ocr-ukr tesseract-ocr-osd imagemagick \
    && install -d /usr/share/postgresql-common/pgdg \
    && curl -fsSL https://www.postgresql.org/media/keys/ACCC4CF8.asc -o /usr/share/postgresql-common/pgdg/apt.postgresql.org.asc \
    && echo "deb [signed-by=/usr/share/postgresql-common/pgdg/apt.postgresql.org.asc] https://apt.postgresql.org/pub/repos/apt $(. /etc/os-release && echo $VERSION_CODENAME)-pgdg main" > /etc/apt/sources.list.d/pgdg.list \
    && apt-get update \
    && apt-get install -y --no-install-recommends postgresql-client-17 \
    && npm install -g @anthropic-ai/claude-code \
    && npm cache clean --force \
    && rm -rf /var/lib/apt/lists/* /root/.npm \
    # The image ships a user "app" (uid 1654); the platform standardises on uid 10001 (plan/01 §7).
    && groupmod --gid 10001 app \
    && usermod --uid 10001 --gid 10001 app \
    # /data: platform runtime files — the photo buffer of part 12 (inbox), the subfolders that
    # remain (tables, logs, Claude Code work dir) and the vision pipeline's scratch folder (part 11,
    # Ai:Vision:WorkDirectory) are created here so that a fresh named volume starts with them.
    && mkdir -p /data/inbox /data/tables /data/logs /data/claude-workdir /data/tmp /claude \
    && chown -R app:app /data /claude /home/app

# ImageMagick resource policy (plan/11 §4, SECURITY §4): memory, disk, area and time caps, no delegates, only the image
# formats a phone produces — a PostScript payload dressed as a JPEG is refused by ImageMagick itself.
COPY deploy/imagemagick-policy.xml /etc/ImageMagick-6/policy.xml

ENV DOTNET_SYSTEM_GLOBALIZATION_INVARIANT=false \
    ASPNETCORE_ENVIRONMENT=Production \
    ASPNETCORE_HTTP_PORTS=8080 \
    TZ=Europe/Kyiv \
    # Claude Code: login lives on the /claude volume, no auto-update, no non-essential traffic.
    # Application paths inside the container come from appsettings.Production.json (Ai, Modules:Expenses, Logging:File).
    CLAUDE_CONFIG_DIR=/claude \
    DISABLE_AUTOUPDATER=1 \
    CLAUDE_CODE_DISABLE_NONESSENTIAL_TRAFFIC=1

# What the image is (part 21): the version ("1.0.47"), the commit and when it was built,
# passed as build arguments; a build without them says "local". Help shows them to every person and the Host's first log
# line names them, so a deployment can be seen arriving; the labels say the same to `docker inspect`, and the source
# label ties the GHCR package to its repository. Declared this late so the tool layer above stays cached.
ARG IBK_VERSION=local
ARG IBK_REVISION=local
ARG IBK_BUILT_AT=
ENV IBK_VERSION=${IBK_VERSION} \
    IBK_REVISION=${IBK_REVISION} \
    IBK_BUILT_AT=${IBK_BUILT_AT}
LABEL org.opencontainers.image.source="https://github.com/Hitklef/construction-site-bot" \
      org.opencontainers.image.version="${IBK_VERSION}" \
      org.opencontainers.image.revision="${IBK_REVISION}" \
      org.opencontainers.image.created="${IBK_BUILT_AT}"

WORKDIR /app
COPY --from=build --chown=app:app /app .

# Runtime files (photo buffer, report files, backups) and the Claude Code login are volumes, never image layers.
VOLUME /data
VOLUME /claude

USER app
EXPOSE 8080

ENTRYPOINT ["dotnet", "IBK.Bots.Host.dll"]
