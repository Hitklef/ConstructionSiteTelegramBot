# Construction Site Bot

A Telegram bot for construction sites. Foremen use it to record expenses, staffing and materials;
the office reviews the data and gets reports.

## What it is for

One bot and one database instead of scattered messages, spreadsheets and paper delivery notes.

| Module | What it does |
|---|---|
| Expenses | Expenses entered as text or read from a photo of a receipt |
| Staffing | Daily headcount per site |
| Materials | Resource sheets, material requests, delivery notes |
| Office | Review and approval for office staff |
| Admin | People, roles, sites, reminders, settings, logs |

It also has reports, a Telegram Mini App, file storage on Google Drive and nightly backups.
The interface is available in Ukrainian, English and Russian.

## How it is built

A modular monolith on .NET 10 with PostgreSQL 17.

- `src/Platform/` — the shared platform; the application is `IBK.Bots.Host`
- `src/Modules/` — the modules
- `tests/` — tests
- `deploy/` — Docker Compose, Caddy, scripts and the runbook

Receipts and delivery notes are read with Tesseract, ImageMagick and the Claude Code CLI. When recognition is
enabled, the document text and, where needed, its images are sent to Anthropic.

## Run it locally

You need Docker with Compose. The first run does not need a bot token.

```bash
git clone <repository-url> ibk-bots
cd ibk-bots
cp deploy/.env.local.example deploy/.env
docker compose -f deploy/docker-compose.yml -f deploy/docker-compose.override.yml up --build -d
curl http://127.0.0.1:8080/readyz
```

`/readyz` answers 200 once the database is migrated and the application is ready.

To try it in Telegram, create a separate test bot with @BotFather and set these in `deploy/.env`:

```dotenv
Bots__Instances__main__Enabled=true
Bots__Instances__main__Token=<test-bot-token>
Bots__Instances__main__MonitoringChatId=-1
Seed__FirstAdmin__FullName=<your-name>
Seed__FirstAdmin__Phone=<+380...>
Seed__FirstAdmin__TelegramUserId=<your-telegram-id>
```

Apply the change and send the bot `/start`:

```bash
docker compose -f deploy/docker-compose.yml -f deploy/docker-compose.override.yml up -d
```

To stop everything (adding `--volumes` also deletes the data):

```bash
docker compose -f deploy/docker-compose.yml -f deploy/docker-compose.override.yml down
```

## Configuration

Settings are read in this order, later ones win: `appsettings.json`, `appsettings.{Environment}.json`,
`appsettings.{Environment}.Local.json` (git-ignored), environment variables (`Section__Key`), command line.
Templates: [.env.example](.env.example) and
[appsettings.Local.example.json](src/Platform/IBK.Bots.Host/appsettings.Local.example.json).
If a required value is missing, the application stops and names the key.

## Build and test

You need the .NET SDK 10.0.300 or a later 10.0 feature band, and Docker for the database tests.

```bash
dotnet restore construction-site-bot.slnx
dotnet format construction-site-bot.slnx --verify-no-changes --no-restore
dotnet build construction-site-bot.slnx -c Release --no-restore
dotnet test construction-site-bot.slnx -c Release --no-build
```

Without Docker the database tests are skipped.

## Database migrations

Migrations are applied on every start. Commit a new migration together with the model change:

```bash
dotnet tool restore
# core schema
dotnet dotnet-ef migrations add <Name> --project src/Platform/IBK.Bots.Core.Data --startup-project src/Platform/IBK.Bots.Host --context CoreDbContext
# a module schema, for example Materials
dotnet dotnet-ef migrations add <Name> --project src/Modules/IBK.Bots.Materials.Infrastructure --context MaterialsDbContext
```

## Deploy

You need a Linux server with Docker Compose.

```bash
sudo mkdir -p /opt/ibk-bots/secrets
sudo chown -R "$USER" /opt/ibk-bots
git clone <repository-url> /opt/ibk-bots/src
cd /opt/ibk-bots
cp src/deploy/docker-compose.yml src/deploy/docker-compose.build.yml src/deploy/Caddyfile .
cp -r src/deploy/db .
cp src/.env.example .env
chmod 600 .env
```

In `.env`, replace every `<...>` value, set `IBK_IMAGE=ibk-bots:local`, `Backup__Key` and the three
`Seed__FirstAdmin__*` values. If there is no monitoring group yet, set
`Bots__Instances__main__MonitoringChatId=-1`. Then build and start:

```bash
docker compose -f docker-compose.yml -f docker-compose.build.yml build app
docker compose up -d
docker compose exec app curl -fsS http://127.0.0.1:8080/readyz
```

The [runbook](deploy/runbook.md) (in Ukrainian) covers the Mini App, Google Drive, backups, restoring and updates.

## Secrets

Never commit `.env`, `appsettings.*.Local.json` or the `secrets/` directory. Keep `Backup__Key` somewhere other than
the server: without it, encrypted backups cannot be restored.
